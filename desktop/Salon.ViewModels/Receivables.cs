using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public sealed partial class ExpenseViewModel
{
    public sealed record Due(Guid CustomerId, string Name, decimal Amount, int? AgeDays, string? Reminder)
    {
        public override string ToString() => "Customer dues";
    }

    public IReadOnlyList<Due> Dues(string? search = null, bool hasDues = true) => Read((db, branch, _) =>
    {
        var oldest = LocalMirrors.BillBalances(db, null, branch).Where(x => x.Bill.Balance > 0)
            .GroupBy(x => x.Customer).ToDictionary(g => g.Key, g => g.Min(x => x.Bill.CreatedAt));
        var today = AttendanceMath.KarachiDate(clock.GetUtcNow());
        return LocalMirrors.CustomerDues(db, search, hasDues, branch).Select(row =>
        {
            int? age = null;
            string? url = null;
            if (row.Dues > 0)
            {
                if (oldest.TryGetValue(row.CustomerId, out var date))
                    age = Math.Max(0, today.DayNumber - AttendanceMath.KarachiDate(date).DayNumber);
                try
                {
                    url = Normalization.WhatsAppUrl(row.Phone,
                        $"Hello {row.FullName}, your outstanding balance is PKR {MoneyFormatter.Format(row.Dues)}.");
                }
                catch (NormalizationException) { url = null; }
            }
            return new Due(row.CustomerId, row.FullName, row.Dues, age, url);
        }).ToArray();
    });

    internal ILookup<Guid, CustomerOpenBill> CollectionBills(bool onlyDue) =>
        Read<(Guid Customer, CustomerOpenBill Bill)>((db, branch, _) =>
            LocalMirrors.BillBalances(db, null, branch).Where(x => !onlyDue || x.Bill.Balance > 0).ToArray())
            .ToLookup(x => x.Customer, x => x.Bill);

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
        var (customer, row) = LocalMirrors.BillBalances(db, null, pc.BranchId).SingleOrDefault(x => x.Bill.BillId == bill);
        // Unallocated receipts lower the customer total without changing this bill.
        var total = LocalMirrors.CustomerDues(db, branch: pc.BranchId).SingleOrDefault(x => x.CustomerId == customer);
        if (row == null || total == null || amount > row.Balance || amount > total.Dues)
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
