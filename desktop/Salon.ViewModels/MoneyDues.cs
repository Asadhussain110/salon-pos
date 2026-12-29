using Salon.Data;
using Microsoft.EntityFrameworkCore;

namespace Salon.ViewModels;

public sealed partial class ExpenseViewModel
{
    internal sealed record SalonDue(string Name, string Phone, decimal Amount);
    internal IReadOnlyList<SalonDue> SalonDues => Read((db, _, _) =>
        db.Database.SqlQueryRaw<SalonDue>("""
            select c.full_name Name,c.phone Phone,d.amount Amount from dues_snapshot d
            join customers c on c.id=d.customer_id where d.source='salon_dues' order by c.full_name
            """).ToArray());
}

public sealed partial class MoneyScreenViewModel
{
    private string? filter;
    private bool onlyDue = true;
    private sealed record Debt(ExpenseViewModel.Due Customer, CustomerOpenBill? Bill);

    private void Collections()
    {
        Input("Customer name or phone", filter ?? "");
        var scope = Options("Customer and bill filter", "Has dues", "All");
        scope.Selected = scope.Choices![onlyDue ? 0 : 1];
        List<MoneyOption> rows = [];
        var byCustomer = service.CollectionBills(onlyDue);
        foreach (var customer in service.Dues(filter, onlyDue))
        {
            var heading = $"{customer.Name} · {Rs(customer.Amount)}" +
                (customer.AgeDays is int age ? $" · oldest {age} days" : "");
            history.Add(heading);
            var bills = byCustomer[customer.CustomerId].ToArray();
            if (bills.Length == 0) rows.Add(new(heading, new Debt(customer, null)));
            foreach (var bill in bills)
            {
                var detail = $"{bill.BillNo} · {Karachi(bill.CreatedAt)} · balance {Rs(bill.Balance)}";
                history.Add($"    {detail}");
                rows.Add(new($"{heading} · {detail}", new Debt(customer, bill)));
            }
        }
        // The salon figure is informational. A branch may only collect on its own bills.
        foreach (var due in service.SalonDues.Where(d => (!onlyDue || d.Amount > 0) &&
            (filter == null || d.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || d.Phone.Contains(filter))))
            history.Add($"Salon at last sync · {due.Name} · {Rs(due.Amount)}");
        var selected = Choose("Customer and bill", rows);
        var sum = Input("Amount (PKR)");
        var reason = Page == "Write-off" ? Input("Reason for permanent write-off") : null;
        var via = reason == null ? Method() : null;
        ExtraText = "Open WhatsApp reminder";
        Extra = Command(() => {
            if (!Browsing || !CanWrite) return;
            if (selected.Selected?.Value is not Debt { Customer.Reminder: string url })
                Message = "Select a customer with dues and a valid mobile number.";
            else
            {
                try { open(url); Message = "Check the recipient and amount before sending."; }
                catch (Exception) { Message = "Unable to open reminder. Check your connection and browser."; }
            }
            Update(nameof(Message));
        });
        prepare = () => {
            var row = selected.Pick<Debt>();
            var bill = row.Bill ?? throw new FormatException("Select an outstanding bill.");
            var amount = sum.Number(); var method = via?.Pick<string>(); var note = reason?.Optional;
            if (amount > Math.Min(row.Customer.Amount, bill.Balance)) throw new FormatException("Check the outstanding amount.");
            Summary += $"\n{Rs(amount)} · bill balance after {Rs(bill.Balance - amount)}";
            if (method != null) return Local(() => service.Receive(bill.BillId, amount, method));
            if (note == null) throw new FormatException("Enter a reason before writing off dues.");
            Summary += "\nThis permanently reduces the debt without collecting money.";
            return Local(() => service.WriteOff(bill.BillId, amount, note));
        };
    }
}
