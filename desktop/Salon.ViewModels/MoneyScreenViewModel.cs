using System.Globalization;
using System.Windows.Input;
using Salon.Core;
using Salon.Data;
using Salon.Sync;

namespace Salon.ViewModels;

public sealed record MoneyOption(string Label, object Value)
{
    public override string ToString() => Label;
}

public sealed class MoneyField(string label, string text, MoneyOption[]? choices = null)
{
    public string Label => label;
    public string Text { get; set; } = text;
    public MoneyOption[]? Choices => choices;
    public bool Input => choices == null;
    public bool List => !Input;
    public MoneyOption? Selected { get; set; } = choices?.FirstOrDefault();
    internal T Pick<T>() => Selected?.Value is T value ? value : throw new FormatException($"Choose {Label}.");
    internal decimal Number()
    {
        if (!decimal.TryParse(Text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            || amount >= 10000000000m || BillMath.Round2(amount) != amount)
            throw new FormatException($"Check {Label}. Use up to two decimal places.");
        return amount;
    }
    internal DateOnly? Date() => Optional == null ? null :
        DateOnly.TryParseExact(Optional, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day : throw new FormatException($"Check {Label}. Use DD/MM/YYYY.");
    internal string? Optional => string.IsNullOrWhiteSpace(Text) ? null : Text.Trim();
}

public sealed partial class MoneyScreenViewModel : WindowViewModel
{
    private readonly ExpenseViewModel service;
    private readonly Func<bool> writable;
    private readonly IActorSessionProvider sessions;
    private readonly ISalonRestClient rest;
    private readonly Action<string> open;
    private readonly List<MoneyField> fields = [];
    private readonly List<string> history = [];
    private Func<Func<Task<bool>>>? prepare;
    private Func<Task<bool>>? pending;
    private bool ended, busy, uncertain;
    private string page = "";
    public MoneyScreenViewModel(ExpenseViewModel model, string role, Func<bool> allowed,
        IActorSessionProvider actors, ISalonRestClient server, Action<string> launch,
        Func<Task>? render = null, Func<bool>? connected = null)
    {
        renderLoading = render ?? (() => Task.CompletedTask);
        online = connected ?? System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable;
        service = model; writable = allowed; sessions = actors; rest = server; open = launch;
        var owner = role == "owner";
        Menu = role switch
        {
            "helper" => ["Cash payout", "Dues"],
            "manager" or "owner" => ["Expenses", "Payables", "Suppliers", "Purchases", "Pay supplier", "Dues", "Advances", "Sync issues",
                .. owner ? new[] { "Categories", "Write-off", "Salary" } : Array.Empty<string>()],
            _ => []
        };
    }

    public IReadOnlyList<string> Menu { get; }
    public IReadOnlyList<MoneyField> Fields => fields.ToArray();
    public IReadOnlyList<string> History => history.ToArray();
    public bool Empty => history.Count == 0 && Browsing && Page is not ("" or "Salary" or "Advances");
    public bool CanReview => Editing && CanWrite;
    public bool CanConfirm => Reviewing && CanWrite;
    private readonly Func<Task> renderLoading;
    private readonly Func<bool> online;
    public Task Loaded { get; private set; } = Task.CompletedTask;
    public string Availability => (online() ? "" : "Offline. Local records only. ") + (!writable() ? "Read only. Check licence and finish any open sale." :
        Page == "Salary" ? "Online only. Reconcile any interrupted payment before starting another." :
        "Branch balances are local. Sync all PCs before settling a balance.");
    public string? Message { get; private set; }
    public string Summary { get; private set; } = "";
    public bool Browsing => !ended && !busy && pending == null;
    public bool CanWrite => !ended && !busy && writable();
    public bool Editing => Browsing && prepare != null;
    public bool Reviewing => pending != null;
    public bool CanCancel => !busy && !uncertain;
    public string ConfirmText => uncertain ? "Retry same payment" : "Confirm";
    public string Page
    {
        get => page;
        set { if (Browsing && value != page && Menu.Contains(value)) { page = value; Reload(); } }
    }

    public void Activate()
    {
        if (Page.Length == 0 && Menu.Count != 0) Page = Menu[0];
    }

    public bool CanFilter => (Page is "Dues" or "Write-off") && fields.Count >= 2;
    public ICommand ApplyFilter => Command(() => {
        if (!Browsing || !CanFilter) return;
        filter = fields[0].Optional; onlyDue = fields[1].Selected?.Value as string != "All"; Reload();
    });
    public ICommand Refresh => Command(() => { if (Browsing) Reload(); });
    public ICommand Review => Command(ReviewChanges);
    public ICommand Confirm => AsyncCommand(ConfirmAsync);
    public ICommand Cancel => Command(() =>
    {
        if (!CanCancel) return;
        pending = null; Summary = ""; Message = null; Update();
    });

    internal void RefreshAccess()
    {
        if (!writable() && !busy && !uncertain) { pending = null; Summary = ""; }
        Update(nameof(CanReview)); Update(nameof(CanConfirm));
        Update(nameof(Availability)); Update(nameof(CanWrite)); Update(nameof(Editing)); Update(nameof(Reviewing)); Update(nameof(Browsing));
    }

    internal void EndSession()
    {
        ended = true; Clear(); Message = null; pending = null; Update();
    }

    private void Clear()
    {
        fields.Clear(); history.Clear(); prepare = null; Summary = "";
        Extra = null; ExtraText = null;
    }

    public ICommand? Extra { get; private set; }
    public string? ExtraText { get; private set; }
    public bool HasExtra => Extra != null;
    private void Reload(string? result = null) => Loaded = LoadAsync(result);

    private async Task LoadAsync(string? result)
    {
        if (ended || Page.Length == 0) return;
        if (Page is not ("Dues" or "Write-off")) { filter = null; onlyDue = true; }
        busy = true; Clear(); service.ResetError(); Message = "Loading…"; Update();
        try
        {
            await renderLoading();
            if (ended) return;
            switch (Page)
            {
                case "Sync issues": Issues(); break;
                case "Dues": case "Write-off": Collections(); break;
                case "Advances": case "Salary": StaffPayments(); break;
                case "Suppliers": case "Purchases": case "Pay supplier": Purchases(); break;
                case "Cash payout": case "Expenses": case "Categories": case "Payables": Expenses(); break;
            }
            if (service.Error != null) { Clear(); Message = service.Error; }
            else Message = result;
        }
        catch (Exception) { Clear(); Message = "Unable to load records. Refresh to retry."; }
        busy = false; Update();
    }

    private void ReviewChanges()
    {
        if (!CanReview) return;
        try
        {
            Summary = Page + "\n" + string.Join("\n", fields.Select(f => $"{f.Label}   {FormatReview(f)}"));
            pending = prepare!();
            Message = null;
        }
        catch (FormatException e) { Message = e.Message; }
        catch (Exception) { Message = "Check the entries and try again."; }
        Update();
    }

    public async Task ConfirmAsync()
    {
        if (pending == null || !CanWrite) return;
        busy = true; Message = "Saving…"; Update();
        try
        {
            // Let the dispatcher disable the controls before a synchronous local save or fast failure.
            await Task.Yield();
            if (ended || pending == null) return;
            var success = await pending();
            if (ended) return;
            if (success)
            {
                pending = null; uncertain = false;
                Reload(Page switch
                {
                    "Sync issues" => "Resolution recorded locally.",
                    "Salary" => "Payment confirmed.",
                    _ => "Saved locally. Check sync before paying again."
                });
                await Loaded;
            }
            else
            {
                Message = service.Error;
                if (!uncertain) pending = null;
                else Message += " Reconcile before signing out or starting another payment.";
            }
        }
        catch (Exception)
        {
            Message = "Check the result before trying again.";
            if (!uncertain) pending = null;
        }
        finally { busy = false; Update(); }
    }

    private MoneyField Input(string label, string value = "") => Add(new(label, value));
    private MoneyField Choose(string label, IEnumerable<MoneyOption> choices) => Add(new(label, "", choices.ToArray()));
    private MoneyField Options(string label, params string[] values) => Choose(label, values.Select(x => new MoneyOption(x, x)));
    private MoneyField Add(MoneyField field) { fields.Add(field); return field; }
    private MoneyField Method() => Options("Method", "cash", "easypaisa", "jazzcash", "bank_transfer", "other");
    private static string Rs(decimal value) => $"Rs {MoneyFormatter.Format(value)}";
    private static Func<Task<bool>> Local(Func<bool> save) => () => Task.FromResult(save());

    private static string FormatReview(MoneyField field)
    {
        if (field.Selected != null) return field.Selected.Label;
        if (field.Label.Contains("(PKR") && field.Optional != null) return Rs(field.Number());
        return field.Text;
    }

    private void Issues()
    {
        var choices = new List<MoneyOption>();
        foreach (var row in service.Issues())
        {
            var label = $"#{row.Seq} {row.Table} {row.Op} · {row.ErrorClass}";
            history.Add($"{label} · {row.CreatedAt:g} · {row.ActorName ?? row.ActorStaffId.ToString()} · " +
                $"{row.Attempts} attempts · {row.ServerMessage}" +
                (row.Resolved ? $" · Resolved by {row.ResolvedByActorName} · {row.ResolvedNote}" : ""));
            if (!row.Resolved && row.ErrorClass != "dependency") choices.Add(new(label, row.Seq));
        }
        var issue = Choose("Failed record", choices);
        if (choices.Count == 0) return;
        var note = Input("Resolution note (required to resolve)");
        ExtraText = "Retry selected record";
        Extra = Command(() => {
            if (!Browsing || !CanWrite) return;
            try
            {
                if (service.HandleIssue(issue.Pick<long>(), null)) Reload("Queued for retry.");
            }
            catch (Exception) { Message = "Check access and refresh the list."; Update(); }
        });
        prepare = () => {
            var seq = issue.Pick<long>();
            var reason = note.Optional ?? throw new FormatException("Enter a resolution note.");
            Summary += "\nMark resolved locally. The record will stay in the audit history.";
            return Local(() => service.HandleIssue(seq, reason));
        };
    }

    private void Expenses()
    {
        if (Page == "Categories")
        {
            var code = Input("Unused 5xxx code"); var name = Input("Category name");
            history.AddRange(service.CustomCategories.Select(c => $"{c.Code}  {c.Name}"));
            prepare = () => {
                var number = code.Text; var title = name.Text;
                return Local(() => service.AddCategory(number, title));
            };
            return;
        }
        if (Page == "Payables")
        {
            var bills = service.Payables.Select(x => new MoneyOption(
                $"{x.Bill.Description} · due {x.Bill.DueDate:dd/MM/yyyy} · {Rs(x.Remaining)} · {Karachi(x.Bill.CreatedAt)}", x.Bill.Id)).ToArray();
            history.AddRange(bills.Select(x => x.Label));
            var bill = Choose("Outstanding bill", bills);
            var part = Input("Pay (PKR)"); var via = Method();
            prepare = () => {
                var id = bill.Pick<Guid>(); var amount = part.Number(); var method = via.Pick<string>();
                return Local(() => service.Pay(id, amount, method));
            };
            return;
        }
        var helper = Page == "Cash payout";
        List<MoneyOption> codes = [new("Food", "5400"), new("Repairs", "5500"), new("Misc", "5600"),
            new("Supplies", "5700"), new("Utilities", "5200")];
        if (!helper)
        {
            codes.Add(new("Rent", "5100"));
            codes.AddRange(service.CustomCategories.Select(c => new MoneyOption($"{c.Name} ({c.Code})", c.Code)));
        }
        var category = Choose("Category", codes);
        var description = Input("Description"); var sum = Input("Amount (PKR)");
        var payment = helper ? null : Options("Payment", "cash", "easypaisa", "jazzcash", "bank_transfer", "other", "unpaid");
        var date = helper ? null : Input("Due date if unpaid (DD/MM/YYYY)");
        foreach (var e in service.Rows)
            history.Add($"{Karachi(e.CreatedAt)} · {e.Description} · {Rs(e.Amount)} · {e.PaidVia ?? $"due {e.DueDate:dd/MM/yyyy}"}");
        prepare = () => {
            var code = category.Pick<string>(); var note = description.Text; var amount = sum.Number();
            var method = payment?.Pick<string>() ?? "cash"; var due = date?.Date();
            Summary += $"\n{Rs(amount)} · {method}";
            return Local(() => service.Save(code, note, amount, method == "unpaid" ? null : method, due));
        };
    }
}
