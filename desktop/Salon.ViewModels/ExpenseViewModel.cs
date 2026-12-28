using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public sealed class ExpenseViewModel(LocalDatabase database, Guid actor, TimeProvider clock, Func<bool> canWrite)
{
    public string? Error { get; private set; }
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
        db.Database.SqlQueryRaw<Category>("select id, code, name from local_expense_categories");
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
        var id = UuidV7.NewGuid();
        tx.Context.Database.ExecuteSql($"""
            insert into local_expense_categories(id,code,name,actor_staff_id,device_id,branch_id)
            values ({id},{code},{name.Trim()},{actor},{pc.DeviceId},{pc.BranchId})
            """);
        // D4 forbids general ledger replication. Only this typed insert leaves the PC.
        var payload = OutboxPayload.Serialize(new { Id = id, Code = code, Name = name.Trim(), Type = "expense",
            IsSystem = false, CreatedAt = at });
        tx.Context.Outbox.Add(new(0, UuidV7.NewGuid(), "ledger_accounts", "insert", id, payload,
            actor, null, "pending", 0, null, null, null, at));
    });

    private static Guid? Parent(SalonDbContext db, string table, Guid id)
    {
        var parent = CheckoutSaveService.PendingInsert(db, table, id);
        if (parent?.Status == "dead") throw new Refusal("Resolve the parent sync error first.");
        return parent?.Id;
    }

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
            Guid? dependency = null;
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
