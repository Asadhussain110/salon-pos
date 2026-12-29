using Microsoft.EntityFrameworkCore;
using Salon.Core;
using CoreSchedule = Salon.Core.StaffSchedule;

namespace Salon.Data;

public sealed record CustomerDue(
    Guid CustomerId, string FullName, string Phone, decimal Dues, decimal? CreditLimit, DateTimeOffset? LastBillAt);

public sealed record CustomerOpenBill(
    Guid BillId, string BillNo, DateTimeOffset CreatedAt, decimal Total, decimal Balance);

public sealed record TillExpectedResult(decimal ExpectedCash, bool IsEstimate);

/// <summary>
/// D4 offline mirrors. These are read-only projections of the replicated tables and deliberately
/// reproduce the server ledger maths (1100 receivable) and the Slice-1 till/attendance maths.
/// </summary>
public static class LocalMirrors
{
    private sealed record Adjustment(Guid CustomerId, Guid? BillId, Guid BranchId, decimal Amount);
    private static IQueryable<Adjustment> Adjustments(SalonDbContext db) =>
        db.Database.SqlQueryRaw<Adjustment>("""
            select customer_id CustomerId, bill_id BillId, branch_id BranchId, amount Amount from receivable_writeoffs
            union all
            select customer_id, bill_id, branch_id, amount from dues_snapshot d
            where source='dues_adjustments' and not exists(select 1 from receivable_writeoffs w where w.id=d.id)
            """);

    public static IReadOnlyList<CustomerDue> CustomerDues(
        LocalDatabase database, string? search = null, bool onlyWithDues = true)
    {
        ArgumentNullException.ThrowIfNull(database);
        using var context = database.CreateMirrorContext();

        return CustomerDues(context, search, onlyWithDues);
    }

    public static IReadOnlyList<CustomerDue> CustomerDues(
        SalonDbContext context, string? search = null, bool onlyWithDues = true, Guid? branch = null)
    {
        var bills = context.Bills.AsNoTracking().Where(x => branch == null || x.BranchId == branch)
            .Select(row => new { row.Id, row.CustomerId, row.Status, row.TaxAmount, row.DiscountAmount, row.CreatedAt })
            .ToList().Where(row => row.CustomerId is not null).ToList();
        var items = context.BillItems.AsNoTracking()
            .Select(row => new { row.BillId, row.Quantity, row.UnitPrice, row.DiscountAmount }).ToList();
        var payments = context.BillPayments.AsNoTracking().Where(row => row.Method != "credit")
            .Select(row => new { row.BillId, row.Amount }).ToList();
        // Attribute linked settlements to the bill, including legacy receipts taken elsewhere.
        var branchBills = context.Bills.Where(b => b.BranchId == branch).Select(b => (Guid?)b.Id);
        var receipts = context.ReceivablePayments.AsNoTracking().Where(x => branch == null ||
            (x.BillId == null ? x.BranchId == branch : branchBills.Contains(x.BillId)))
            .Select(row => new { row.CustomerId, row.Amount }).ToList();
        var writeoffs = Adjustments(context).Where(x => branch == null ||
            (x.BillId == null ? x.BranchId == branch : branchBills.Contains(x.BillId)))
            .Select(row => new { row.CustomerId, row.Amount }).ToList();
        var customers = context.Customers.AsNoTracking()
            .Select(row => new { row.Id, row.FullName, row.Phone, row.CreditLimit }).ToList();

        var arByBill = ArByBill(bills.Select(row => new BillRow(row.Id, row.Status, row.TaxAmount, row.DiscountAmount)).ToList(),
            items.Select(row => new ItemRow(row.BillId, row.Quantity, row.UnitPrice, row.DiscountAmount)).ToList(),
            payments.Select(row => new PaymentRow(row.BillId, row.Amount)).ToList());
        var dues = customers.ToDictionary(row => row.Id, _ => 0m);
        var lastBill = new Dictionary<Guid, DateTimeOffset?>();
        foreach (var bill in bills)
        {
            if (bill.Status != "completed") continue;
            var customerId = bill.CustomerId!.Value;
            if (dues.ContainsKey(customerId)) dues[customerId] += arByBill[bill.Id];
            lastBill[customerId] = lastBill.TryGetValue(customerId, out var current) && current >= bill.CreatedAt
                ? current
                : bill.CreatedAt;
        }
        // A mid-pull mirror can hold a receipt/writeoff whose customer row has not arrived yet;
        // skip it rather than crash - the next pull brings the customer and the balance self-heals.
        foreach (var receipt in receipts)
            if (dues.ContainsKey(receipt.CustomerId)) dues[receipt.CustomerId] -= receipt.Amount;
        foreach (var writeoff in writeoffs)
            if (dues.ContainsKey(writeoff.CustomerId)) dues[writeoff.CustomerId] -= writeoff.Amount;

        var rows = customers.Select(customer => new CustomerDue(customer.Id, customer.FullName, customer.Phone,
            dues[customer.Id], customer.CreditLimit, lastBill.GetValueOrDefault(customer.Id)));
        if (onlyWithDues) rows = rows.Where(row => row.Dues > 0);
        if (!string.IsNullOrEmpty(search))
            rows = rows.Where(row => row.FullName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                     row.Phone.Contains(search, StringComparison.Ordinal));
        return rows.OrderByDescending(row => row.Dues).ThenBy(row => row.FullName, StringComparer.Ordinal).ToList();
    }

    public static IReadOnlyList<CustomerOpenBill> CustomerOpenBills(LocalDatabase database, Guid customerId)
    {
        ArgumentNullException.ThrowIfNull(database);
        using var context = database.CreateMirrorContext();
        return BillBalances(context, customerId, allocate: false).Select(x => x.Bill).Where(b => b.Balance > 0).ToList();
    }

    public static IReadOnlyList<(Guid Customer, CustomerOpenBill Bill)> BillBalances(
        SalonDbContext context, Guid? customerId, Guid? branch = null, bool allocate = true)
    {
        var query = context.Bills.AsNoTracking()
            .Where(row => row.CustomerId != null && (customerId == null || row.CustomerId == customerId)
                && (branch == null || row.BranchId == branch) && row.Status == "completed");
        var bills = query.Select(row => new { row.Id, row.CustomerId, row.BranchId, row.BillNo, row.TaxAmount, row.DiscountAmount, row.Total, row.CreatedAt })
            .ToList();
        var billIds = query.Select(row => row.Id);
        var items = context.BillItems.AsNoTracking()
            .Select(row => new { row.BillId, row.Quantity, row.UnitPrice, row.DiscountAmount }).Where(row => billIds.Contains(row.BillId)).AsEnumerable()
            .Select(row => new ItemRow(row.BillId, row.Quantity, row.UnitPrice, row.DiscountAmount)).ToList();
        var payments = context.BillPayments.AsNoTracking().Where(row => row.Method != "credit")
            .Select(row => new { row.BillId, row.Amount }).Where(row => billIds.Contains(row.BillId)).AsEnumerable()
            .Select(row => new PaymentRow(row.BillId, row.Amount)).ToList();
        var credits = context.ReceivablePayments.AsNoTracking()
            .Where(row => customerId == null || row.CustomerId == customerId)
            .Select(x => new Adjustment(x.CustomerId, x.BillId, x.BranchId, x.Amount)).AsEnumerable()
            .Concat(Adjustments(context).Where(row => customerId == null || row.CustomerId == customerId))
            .ToLookup(x => x.BillId);
        var unapplied = credits[null].GroupBy(x => (x.CustomerId, x.BranchId))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount));

        var arByBill = ArByBill(
            bills.Select(row => new BillRow(row.Id, "completed", row.TaxAmount, row.DiscountAmount)).ToList(),
            items, payments);
        List<(Guid Customer, CustomerOpenBill Bill)> result = [];
        foreach (var bill in bills.OrderBy(b => b.CreatedAt).ThenBy(b => b.Id))
        {
            var key = (bill.CustomerId!.Value, bill.BranchId);
            var balance = arByBill[bill.Id] - credits[bill.Id].Sum(x => x.Amount);
            var available = unapplied.GetValueOrDefault(key);
            var applied = allocate ? Math.Min(available, Math.Max(0, balance)) : 0;
            unapplied[key] = available - applied;
            result.Add((key.Item1, new CustomerOpenBill(bill.Id, bill.BillNo, bill.CreatedAt, bill.Total, balance - applied)));
        }
        return result;
    }

    public static TillExpectedResult TillExpected(LocalDatabase database, Guid tillSessionId)
    {
        ArgumentNullException.ThrowIfNull(database);
        using var context = database.CreateMirrorContext();
        var session = context.TillSessions.AsNoTracking().SingleOrDefault(row => row.Id == tillSessionId)
            ?? throw new InvalidOperationException("Till session not found in the local mirror.");
        var end = session.ClosedAt ?? DateTimeOffset.MaxValue;
        bool InWindow(DateTimeOffset at) => at >= session.OpenedAt && at < end;

        var cashPayments = context.BillPayments.AsNoTracking()
            .Where(row => row.BranchId == session.BranchId && row.Method == "cash")
            .Select(row => new { row.BillId, row.Amount, row.CreatedAt }).ToList();
        var cashBillPayments = cashPayments.Where(row => InWindow(row.CreatedAt)).Sum(row => row.Amount);

        var voidedBills = context.Bills.AsNoTracking()
            .Where(row => row.BranchId == session.BranchId && row.Status == "void" && row.VoidedAt != null)
            .Select(row => new { row.Id, row.VoidedAt }).ToList()
            .Where(row => InWindow(row.VoidedAt!.Value))
            .Select(row => row.Id).ToHashSet();
        var cashVoidRefunds = cashPayments.Where(row => voidedBills.Contains(row.BillId)).Sum(row => row.Amount);

        var cashDues = context.ReceivablePayments.AsNoTracking()
            .Where(row => row.BranchId == session.BranchId && row.Method == "cash")
            .Select(row => new { row.Amount, row.CreatedAt }).ToList()
            .Where(row => InWindow(row.CreatedAt)).Sum(row => row.Amount);

        var tillEntries = context.TillEntries.AsNoTracking().Where(row => row.BranchId == session.BranchId)
            .Select(row => new { row.Kind, row.Amount, row.CreatedAt }).ToList()
            .Where(row => InWindow(row.CreatedAt)).ToList();
        if (tillEntries.Any(row => row.Kind is not ("owner_cash_in" or "owner_withdrawal")))
            throw new InvalidOperationException("Local till entry has a kind the server would reject.");
        var topUps = tillEntries.Where(row => row.Kind == "owner_cash_in").Sum(row => row.Amount);
        var withdrawals = tillEntries.Where(row => row.Kind == "owner_withdrawal").Sum(row => row.Amount);

        var expenses = context.Expenses.AsNoTracking()
            .Where(row => row.BranchId == session.BranchId && row.PaymentStatus == "paid" && row.PaidVia == "cash")
            .Select(row => new { row.Amount, row.CreatedAt }).ToList()
            .Where(row => InWindow(row.CreatedAt)).Sum(row => row.Amount);

        var payables = context.PayablePayments.AsNoTracking()
            .Where(row => row.BranchId == session.BranchId && row.Method == "cash")
            .Select(row => new { row.ExpenseId, row.PurchaseId, row.Amount, row.CreatedAt }).ToList()
            .Where(row => InWindow(row.CreatedAt)).ToList();
        if (payables.Any(row => (row.ExpenseId is null) == (row.PurchaseId is null)))
            throw new InvalidOperationException("Local payable payment does not match the SQL one-parent rule.");
        var expensePayables = payables.Where(row => row.ExpenseId is not null).Sum(row => row.Amount);
        var supplierPayables = payables.Where(row => row.PurchaseId is not null).Sum(row => row.Amount);

        var advances = context.StaffAdvances.AsNoTracking()
            .Where(row => row.BranchId == session.BranchId && row.Method == "cash")
            .Select(row => new { row.Amount, row.CreatedAt }).ToList()
            .Where(row => InWindow(row.CreatedAt)).Sum(row => row.Amount);

        // salary_payments stays unreplicated (D4). Only markers recorded on THIS PC are available;
        // another PC's cash pay is the documented offline divergence, so always label this an ESTIMATE.
        // FIN-07 close must use the server's authoritative till_expected, never this offline value.
        var localCashPay = LocalCashPayments.SumForSession(database, tillSessionId, session.OpenedAt, end);
        var expected = TillMath.ExpectedCash(session.OpeningCash, new TillFlows(
            CashBillPayments: cashBillPayments,
            CashDuesReceived: cashDues,
            OwnerTopUps: topUps,
            CashPayoutsExpenses: expenses + expensePayables,
            OwnerWithdrawals: withdrawals,
            CashAdvancesSalary: advances + localCashPay,
            CashSupplierPayments: supplierPayables,
            CashVoidRefunds: cashVoidRefunds));
        return new TillExpectedResult(expected, IsEstimate: true);
    }

    public static IReadOnlyList<AttendanceDay> Attendance(
        LocalDatabase database, Guid staffId, DateOnly from, DateOnly to, DateOnly karachiToday)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (to < from) throw new ArgumentException("Report end cannot precede start.", nameof(to));
        using var context = database.CreateMirrorContext();
        var staff = context.Staff.AsNoTracking().SingleOrDefault(row => row.Id == staffId)
            ?? throw new InvalidOperationException("Staff member not found in the local mirror.");
        if (!staff.IsActive) return Array.Empty<AttendanceDay>();

        var timezone = context.AppState.AsNoTracking().Where(row => row.Id == 1)
            .Select(row => row.Timezone).SingleOrDefault();
        if (timezone is not null && !string.Equals(timezone, "Asia/Karachi", StringComparison.Ordinal))
            throw new NotSupportedException(
                $"Offline attendance currently supports Asia/Karachi only (app_state.timezone='{timezone}').");

        var schedules = context.StaffSchedule.AsNoTracking().Where(row => row.StaffId == staffId)
            .Select(row => new { row.Weekday, row.IsOff, row.ExpectedArrival, row.ExpectedDeparture, row.GraceMinutes })
            .ToList()
            .ToDictionary(row => (int)row.Weekday, row => new CoreSchedule(
                row.Weekday, row.IsOff, row.ExpectedArrival, row.ExpectedDeparture, row.GraceMinutes));
        var leaves = context.StaffLeaves.AsNoTracking().Where(row => row.StaffId == staffId)
            .Select(row => row.LeaveDate).ToHashSet();
        var punches = context.AttendanceLogs.AsNoTracking().Where(row => row.StaffId == staffId)
            .Select(row => new { row.StaffId, row.Kind, row.CreatedAt, row.Method, row.Note })
            .ToList()
            // SQLite cannot ORDER BY DateTimeOffset; punch order is applied client-side.
            .OrderBy(row => row.CreatedAt)
            .Select(row => new AttendancePunch(row.StaffId, row.Kind, row.CreatedAt, row.Method, row.Note))
            .ToList();

        var start = from < staff.JoinedOn ? staff.JoinedOn : from;
        var finish = staff.LeftOn is { } leftOn && to > leftOn ? leftOn : to;
        return finish < start
            ? Array.Empty<AttendanceDay>()
            : AttendanceMath.Report(staffId, start, finish, karachiToday, punches, schedules, leaves);
    }

    private sealed record BillRow(Guid Id, string Status, decimal TaxAmount, decimal DiscountAmount);
    private sealed record ItemRow(Guid BillId, decimal Quantity, decimal UnitPrice, decimal DiscountAmount);
    private sealed record PaymentRow(Guid BillId, decimal Amount);

    private static Dictionary<Guid, decimal> ArByBill(
        IReadOnlyList<BillRow> bills, IReadOnlyList<ItemRow> items, IReadOnlyList<PaymentRow> payments)
    {
        var itemTotals = items.GroupBy(row => row.BillId).ToDictionary(group => group.Key,
            group => group.Sum(row => Round(row.Quantity * row.UnitPrice) - row.DiscountAmount));
        var paymentTotals = payments.GroupBy(row => row.BillId).ToDictionary(group => group.Key,
            group => group.Sum(row => row.Amount));
        var result = new Dictionary<Guid, decimal>();
        foreach (var bill in bills)
            result[bill.Id] = bill.Status == "void"
                ? 0m
                : bill.TaxAmount - bill.DiscountAmount
                  + itemTotals.GetValueOrDefault(bill.Id)
                  - paymentTotals.GetValueOrDefault(bill.Id);
        return result;
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
