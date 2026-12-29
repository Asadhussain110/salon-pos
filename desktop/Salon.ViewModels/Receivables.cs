using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public sealed partial class ExpenseViewModel
{
    public sealed record Due(Guid CustomerId, string Name, decimal Amount, int? AgeDays, string? Reminder)
    {
        public override string ToString() => "Customer dues";
    }

    public IReadOnlyList<Due> Dues(string? search = null, bool hasDues = true) => Collections(search, hasDues).Customers;

    internal (IReadOnlyList<Due> Customers, ILookup<Guid, CustomerOpenBill> Bills) Collections(string? search, bool hasDues)
    {
        ILookup<Guid, CustomerOpenBill> bills = Array.Empty<CustomerOpenBill>().ToLookup(x => x.BillId);
        var customers = Read((db, branch, _) =>
        {
            bills = LocalMirrors.BillBalances(db, null, branch).Where(x => !hasDues || x.Bill.Balance > 0)
                .ToLookup(x => x.Customer, x => x.Bill);
            return BuildDues(db, bills, search, hasDues);
        });
        return (customers, bills);
    }

    private Due[] BuildDues(SalonDbContext db, ILookup<Guid, CustomerOpenBill> bills, string? search, bool hasDues)
    {
        var today = AttendanceMath.KarachiDate(clock.GetUtcNow());
        return db.Customers.Select(c => new { c.Id, c.FullName, c.Phone }).AsEnumerable()
            .Where(c => string.IsNullOrEmpty(search) || c.FullName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || c.Phone.Contains(search, StringComparison.Ordinal))
            .Select(row =>
        {
            var open = bills[row.Id];
            var amount = open.Sum(x => x.Balance);
            int? age = null;
            string? url = null;
            if (amount > 0)
            {
                if (open.FirstOrDefault(x => x.Balance > 0) is { CreatedAt: var date })
                    age = Math.Max(0, today.DayNumber - AttendanceMath.KarachiDate(date).DayNumber);
                try
                {
                    url = Normalization.WhatsAppUrl(row.Phone,
                        $"Hello {row.FullName}, your outstanding balance is PKR {MoneyFormatter.Format(amount)}.");
                }
                catch (NormalizationException) { url = null; }
            }
            return new Due(row.Id, row.FullName, amount, age, url);
        }).Where(x => !hasDues || x.Amount > 0)
            .OrderByDescending(x => x.Amount).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();
    }

    public IReadOnlyList<CustomerOpenBill> DueBills(Guid customer, bool hasDues = true) =>
        Read((db, branch, _) => LocalMirrors.BillBalances(db, customer, branch)
            .Select(x => x.Bill).Where(x => !hasDues || x.Balance > 0).ToArray());

    private static Guid Drawer(SalonDbContext db, Guid branch, DateTimeOffset at)
    {
        var open = TillViewModel.Current(db, branch);
        if (open == null || open.OpenedAt > at) throw new Refusal("Open the till before handling cash.");
        return open.Id;
    }

    public bool Receive(Guid bill, decimal amount, string method) => Settle(bill, amount, method, null);
    public bool WriteOff(Guid bill, decimal amount, string reason) => Settle(bill, amount, null, reason);

    private bool Settle(Guid bill, decimal amount, string? method, string? reason) => Write((tx, pc, role, at) =>
    {
        if (method == null)
        {
            if (role != "owner" || reason == null || !Valid(reason)) throw new Refusal("Owner and reason required.");
        }
        else if (!Method(method)) throw new Refusal("Select a payment method.");
        CheckAmount(amount);
        var db = tx.Context;
        if (method == "cash") Drawer(db, pc.BranchId, at);
        var balances = LocalMirrors.BillBalances(db, null, pc.BranchId);
        var (customer, row) = balances.SingleOrDefault(x => x.Bill.BillId == bill);
        if (row == null || amount > row.Balance || amount > balances.Where(x => x.Customer == customer).Sum(x => x.Bill.Balance))
            throw new Refusal("Check the outstanding balance.");
        var id = UuidV7.NewGuid();
        var parent = Parent(db, "bills", bill);
        if (method == null)
            tx.Add(new ReceivableWriteoff(id, customer, bill, pc.BranchId, pc.DeviceId, amount, reason!.Trim(),
                at, actor, default), "receivable_writeoffs", "insert", id, parent);
        else
            tx.Add(new ReceivablePayment(id, customer, bill, pc.BranchId, pc.DeviceId, method, amount,
                null, null, at, actor, default), "receivable_payments", "insert", id, parent);
    });
}
