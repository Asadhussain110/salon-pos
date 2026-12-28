using Salon.Data;

namespace Salon.ViewModels;

public sealed partial class ExpenseViewModel
{
    internal IReadOnlyList<MoneyOption> Payees => Read<MoneyOption>((db, branch, role) =>
        role == "helper" ? [] : db.StaffFor(branch).OrderBy(x => x.FullName).AsEnumerable()
            .Select(x => new MoneyOption($"{x.FullName} · {x.Role} · {x.Id.ToString()[^6..]}", x.Id)).ToArray());
}

public sealed partial class MoneyScreenViewModel
{
    private void StaffPayments()
    {
        var staff = Choose("Staff", service.Payees);
        if (Page == "Advances")
        {
            var sum = Input("Advance (PKR)"); var via = Method();
            prepare = () => {
                var id = staff.Pick<Guid>(); var amount = sum.Number(); var method = via.Pick<string>();
                Summary += $"\nAdvance {Rs(amount)}";
                return Local(() => service.Advance(id, amount, method));
            };
            return;
        }
        var kind = Options("Kind", "salary", "commission", "bonus");
        var gross = Input("Gross (PKR)"); var deducted = Input("Advance recovered (PKR)", "0");
        var payment = Method(); var start = Input("From (DD/MM/YYYY, optional)"); var end = Input("To (DD/MM/YYYY, optional)");
        prepare = () => {
            var amount = gross.Number(); var recovery = deducted.Number();
            if (recovery > amount) throw new FormatException("Check the advance deduction.");
            Summary += $"\nNet payment {Rs(amount - recovery)}. Verify the outstanding advance before confirming.";
            var order = service.Payment(staff.Pick<Guid>(), kind.Pick<string>(), amount, recovery,
                payment.Pick<string>(), start.Date(), end.Date());
            return async () => {
                var success = await order.SubmitAsync(sessions, rest);
                uncertain = !success && order.Attempted;
                return success;
            };
        };
    }
}
