using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public sealed partial class ExpenseViewModel(LocalDatabase database, Guid actor, TimeProvider clock, Func<bool> canWrite)
{
    internal IReadOnlyList<Salon.Sync.DeadLetterEntry> Issues() =>
        Read((_, _, _) => Salon.Sync.DeadLetters.List(database, actor).ToArray());

    internal bool HandleIssue(long seq, string? note)
    {
        if (!canWrite()) return false;
        if (note == null) Salon.Sync.DeadLetters.Retry(database, seq, actor);
        else Salon.Sync.DeadLetters.Resolve(database, seq, actor, note);
        return true;
    }

    public string? Error { get; private set; }
    internal void ResetError() => Error = null;
    private sealed class Refusal(string message) : Exception(message);
    private const string Failure = "Check staff access, device and sync, then try again.";
    private static bool PayoutCode(string code) => code is "5200" or "5400" or "5500" or "5600" or "5700";
    private static bool Standard(string code) => PayoutCode(code) || code is "5100" or "5300" or "5310";
    private static bool Method(string? via) => via is "cash" or "easypaisa" or "jazzcash" or "bank_transfer" or "other";
    private static bool Valid(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256 && !value.Any(char.IsControl);

    private (DeviceIdentity Pc, string Role) Require(SalonDbContext db)
    {
        var pc = DeviceIdentityStore.GetRequired(db);
        var role = CheckoutActor.Require(db, actor, pc.BranchId);
        if (role is not ("helper" or "owner" or "manager")) throw new Refusal("Staff access required.");
        return (pc, role);
    }

    private IReadOnlyList<T> Read<T>(Func<SalonDbContext, Guid, string, T[]> read)
    {
        try
        {
            return database.ReadForWrite(() =>
            {
                using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
                var (pc, role) = Require(db);
                return read(db, pc.BranchId, role);
            });
        }
        catch (Exception) { Error = Failure; return []; }
    }

    public IReadOnlyList<Expense> Rows => Read((db, branch, role) => db.Expenses.AsNoTracking()
        .Where(e => e.BranchId == branch && (role != "helper" ||
            (e.CreatedBy == actor && e.PaymentStatus == "paid" && e.PaidVia == "cash")))
        .AsEnumerable().Where(e => role != "helper" || PayoutCode(e.AccountCode))
        .OrderByDescending(e => e.CreatedAt).ToArray());

    public sealed record Category(Guid Id, string Code, string Name);
    private static IQueryable<Category> Custom(SalonDbContext db) =>
        db.Database.SqlQueryRaw<Category>("""
            select id, code, name from local_expense_categories l
            where not exists(select 1 from expense_directory d where d.id=l.id or d.code=l.code)
               or exists(select 1 from outbox where [table]='ledger_accounts' and record_id=l.id and status!='done')
            union all
            select id, code, name from expense_directory d where active and not exists(
              select 1 from outbox o join local_expense_categories l on l.id=o.record_id
              where o.[table]='ledger_accounts' and o.status!='done' and l.code=d.code)
            """);
    public IReadOnlyList<Category> CustomCategories => Read<Category>((db, _, role) =>
        role == "helper" ? [] : Custom(db).OrderBy(x => x.Code).ToArray());

    private bool Write(Action<LocalWriteSession, DeviceIdentity, string, DateTimeOffset> insert)
    {
        try
        {
            using var tx = LocalWriteSession.Begin(database, actor);
            if (!canWrite()) throw new Refusal("Expense changes are unavailable.");
            var (pc, role) = Require(tx.Context);
            var now = clock.GetUtcNow();
            insert(tx, pc, role, now.AddTicks(-(now.Ticks % 10)));
            tx.Commit();
            Error = null;
            return true;
        }
        catch (Refusal e) { Error = e.Message; }
        catch (Exception) { Error = Failure; }
        return false;
    }

    public bool AddCategory(string code, string name) => Write((tx, pc, role, at) =>
    {
        if (role != "owner") throw new Refusal("Owner required.");
        if (!Valid(name) || code is not { Length: 4 } || code[0] != '5' || !code.All(char.IsAsciiDigit) ||
            Standard(code) || code is "5000" or "5800" or "5900" || Custom(tx.Context).Any(x => x.Code == code))
            throw new Refusal("Enter a category name and an unused 5xxx code.");
        tx.AddExpenseCategory(pc, code, name.Trim(), at);
    });

    private static Guid? Parent(SalonDbContext db, string table, Guid id)
    {
        var parent = CheckoutSaveService.PendingInsert(db, table, id);
        if (parent?.Status == "dead") throw new Refusal("Resolve the parent sync error first.");
        return parent?.Id;
    }

    public sealed record Payable(Expense Bill, decimal Remaining);

    private static IQueryable<Expense> Unpaid(SalonDbContext db, Guid branch) =>
        db.Expenses.AsNoTracking().Where(e => e.BranchId == branch && e.PaymentStatus == "unpaid");

    private static IQueryable<Payable> Balances(SalonDbContext db, IQueryable<Expense> bills) =>
        bills.Select(e => new Payable(e, e.Amount -
            db.PayablePayments.Where(p => p.ExpenseId == e.Id).Sum(p => p.Amount)));

    public IReadOnlyList<Payable> Payables => Read<Payable>((db, branch, role) =>
        role == "helper" ? [] : Balances(db, Unpaid(db, branch).OrderBy(e => e.DueDate))
            .AsEnumerable().Where(p => p.Remaining > 0).ToArray());

    public bool Pay(Guid expenseId, decimal amount, string method) => Write((tx, pc, role, at) =>
    {
        if (role == "helper" || !Method(method)) throw new Refusal("Check permission and payment method.");
        CheckAmount(amount);
        // Read after BEGIN IMMEDIATE so the previous submit's payment is visible.
        var db = tx.Context;
        var debt = Balances(db, Unpaid(db, pc.BranchId).Where(e => e.Id == expenseId)).SingleOrDefault();
        if (debt == null || amount > debt.Remaining) throw new Refusal("Check the outstanding balance.");
        if (method == "cash") Drawer(db, pc.BranchId, at);
        var id = UuidV7.NewGuid();
        tx.Add(new PayablePayment(id, expenseId, null, pc.BranchId, pc.DeviceId, amount, method,
            null, null, at, actor, default), "payable_payments", "insert", id, Parent(db, "expenses", expenseId));
    });

    private static void CheckAmount(decimal amount)
    {
        if (amount is <= 0 or >= 10000000000m || BillMath.Round2(amount) != amount)
            throw new Refusal("Enter a positive amount with up to two decimal places.");
    }

    public bool Save(string code, string description, decimal amount, string? via, DateOnly? due = null) =>
        Write((tx, pc, role, at) =>
        {
            CheckAmount(amount);
            if (!Valid(description) || (via == null ? due == null : due != null || !Method(via)))
                throw new Refusal("Enter a description and either a payment method or a due date.");
            if (role == "helper" && (!PayoutCode(code) || via != "cash"))
                throw new Refusal("Use an allowed cash payout category.");
            if (role != "owner" && code is "5300" or "5310")
                throw new Refusal("Payroll requires owner access.");
            Guid? dependency = null;
            if (via == "cash") Drawer(tx.Context, pc.BranchId, at);
            if (!Standard(code))
            {
                var category = Custom(tx.Context).SingleOrDefault(x => x.Code == code)
                    ?? throw new Refusal("Choose an expense category.");
                dependency = Parent(tx.Context, "ledger_accounts", category.Id);
            }
            var id = UuidV7.NewGuid();
            tx.Add(new Expense(id, pc.BranchId, pc.DeviceId, code, description.Trim(), amount,
                via == null ? "unpaid" : "paid", via, due, null, at, actor, default), "expenses", "insert", id, dependency);
        });
}
