using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;

namespace Salon.ViewModels;

public sealed record CheckoutSaveResult(Guid BillId, string BillNo, decimal Total, bool AlreadySaved)
{
    public bool DrawerFailed { get; init; }
}

public sealed class CheckoutSaveException(string message, IReadOnlyList<string>? blockers = null)
    : InvalidOperationException(message)
{
    public IReadOnlyList<string> Blockers { get; } = blockers ?? [];
}

/// <summary>ADR-003/014: one durable number allocation, then one atomic sale per cart revision.</summary>
public sealed class CheckoutSaveService(LocalDatabase database, TimeProvider? clock = null, DrawerService? drawer = null,
    Func<bool>? canSave = null)
{
    public CheckoutSaveResult Save(CheckoutPaymentViewModel checkout, Guid actorStaffId,
        bool isSharing = false, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(checkout);
        if (actorStaffId == Guid.Empty) throw new CheckoutSaveException("An acting staff member is required.");
        try
        {
            var cleanNote = CleanNote(note);
            var cart = checkout.Snapshot;
            var payments = checkout.Payments;
            var existing = database.ReadForWrite(() =>
            {
                using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
                // An already charged credit sale can now be at the limit.
                var device = RequireActor(context, actorStaffId);
                if (Find(context, cart.CheckoutId, cleanNote, actorStaffId, device) is { } saved) return saved;
                RequireReady(checkout.ReadyToSave(isSharing));
                CustomerInsert(context, cart.CustomerId);
                return null;
            });
            if (existing != null) return existing;
            // ADR-003 allocates only after preflight.
            var billNo = BillNumberCounter.Next(database,
                (context, device) => RequireActor(context, actorStaffId, device), clock);
            Guid savedId;
            decimal total;
            using (var session = LocalWriteSession.Begin(database, actorStaffId))
            {
                var db = session.Context;
                var identity = RequireActor(db, actorStaffId);
                if (Find(db, cart.CheckoutId, cleanNote, actorStaffId, identity) is { } raced) return raced;
                if (!billNo.StartsWith(identity.BillPrefix + "-", StringComparison.Ordinal))
                    throw new CheckoutSaveException("Checkout device changed.");
                RequireReady(checkout.ReadyToSave(isSharing, id => LocalCreditLookup.Find(db, id),
                    () => LocalTaxSettings.Read(db)));
                if (!ReferenceEquals(cart, checkout.Snapshot) || !payments.SequenceEqual(checkout.Payments))
                    throw new CheckoutSaveException("Checkout changed while saving.");
                var customer = cart.CustomerId is Guid id
                    ? db.Customers.AsNoTracking().SingleOrDefault(c => c.Id == id && c.IsActive)
                        ?? throw new CheckoutSaveException("The selected customer is unavailable.")
                    : null;
                var now = (clock ?? TimeProvider.System).GetUtcNow().ToUniversalTime();
                var bill = new Bill(cart.CheckoutId, billNo, identity.BranchId, identity.DeviceId, cart.CustomerId,
                    customer?.FullName, customer?.Phone, cart.Subtotal, Type(cart.BillDiscountType),
                    cart.BillDiscountValue, cart.BillDiscountAmount, cart.TaxAmount, cart.Total,
                    "completed", null, null, null, cleanNote, now, actorStaffId, default);
                Stage(session, bill, cart, payments);
                session.Commit();
                savedId = bill.Id;
                total = bill.Total;
            }
            return new(savedId, billNo, total, false)
            {
                DrawerFailed = drawer is not null && payments.Any(payment => payment.Method == "cash" && payment.Amount > 0)
                    && !drawer.OpenAfterCash(),
            };
        }
        catch (LocalWriteBusyException)
        {
            throw new CheckoutSaveException("Sync is busy. Retry checkout.", ["sync_busy"]);
        }
        catch (Exception error) when (error is DbUpdateException or SqliteException or DeviceIdentityException
                                      or BillValidationException or OverflowException)
        {
            throw new CheckoutSaveException("Bill could not be saved on this PC.");
        }
    }

    internal static OutboxMessage? PendingInsert(SalonDbContext db, string table, Guid id)
    {
        var matches = db.Outbox.AsNoTracking().Where(row => row.Table == table && row.Op == "insert" &&
            row.RecordId == id && row.Status != "done").Take(2).ToList();
        if (matches.Count > 1) throw new CheckoutSaveException("Duplicate pending inserts. Ask the owner to check sync.");
        return matches.SingleOrDefault();
    }

    private static Guid? CustomerInsert(SalonDbContext db, Guid? customerId)
    {
        if (customerId is not Guid id) return null;
        var parent = PendingInsert(db, "customers", id);
        if (parent?.Status == "dead")
            throw new CheckoutSaveException("Resolve the customer sync error before saving this bill.");
        return parent?.Id;
    }

    private static void Stage(LocalWriteSession session, Bill bill, CartSnapshot cart, IReadOnlyList<PaymentLine> payments)
    {
        var parent = session.Add(bill, "bills", "insert", bill.Id, CustomerInsert(session.Context, bill.CustomerId));
        var lines = new List<LineResult>();
        foreach (var line in cart.Lines)
        {
            var item = new BillItem(UuidV7.NewGuid(), bill.Id, bill.BranchId, bill.DeviceId,
                line.ItemType, line.ServiceId, CheckoutBarcode.ResolveProductId(session.Context, line), line.PackageId, line.Description,
                line.Quantity, line.UnitPrice, Type(line.DiscountType), line.DiscountValue,
                line.DiscountAmount, line.LineTotal, line.StaffId, 0m, 0m, 0m, bill.CreatedAt, bill.CreatedBy, default);
            var result = BillMath.ComputeLine(item.Description, item.Quantity, item.UnitPrice, line.DiscountType, item.DiscountValue);
            if (result.DiscountAmount != item.DiscountAmount || result.LineTotal != item.LineTotal ||
                item.LineTotal > MaxMoney || item.DiscountAmount > MaxMoney)
                throw new CheckoutSaveException("Bill line failed validation.");
            lines.Add(result);
            session.Add(item, "bill_items", "insert", item.Id, parent.Id);
        }
        var totals = BillMath.ComputeTotals(lines, cart.BillDiscountType, bill.DiscountValue, cart.TaxRatePct);
        if (totals != new BillTotals(bill.Subtotal, cart.BillDiscountType, bill.DiscountValue,
                bill.DiscountAmount, bill.TaxAmount, bill.Total) || bill.Subtotal > MaxMoney || bill.Total > MaxMoney)
            throw new CheckoutSaveException("Bill totals failed validation.");
        var attributed = new List<PaymentInput>();
        foreach (var line in payments)
        {
            var payment = new BillPayment(UuidV7.NewGuid(), bill.Id, bill.BranchId, bill.DeviceId,
                line.Method, line.Amount, line.Reference, bill.CreatedAt, bill.CreatedBy, default);
            attributed.Add(new PaymentInput(payment.Method, payment.Amount));
            session.Add(payment, "bill_payments", "insert", payment.Id, parent.Id);
        }
        BillMath.ValidatePayments(bill.Total, attributed);
    }

    private const decimal MaxMoney = 9999999999.99m; // SQL numeric(12,2)
    private static void RequireReady(CheckoutReadiness readiness)
    {
        if (!readiness.IsReady) throw new CheckoutSaveException("Checkout is not ready to save.", readiness.Blockers);
    }
    private DeviceIdentity RequireActor(SalonDbContext db, Guid actor, DeviceIdentity? identity = null)
    {
        if (canSave?.Invoke() == false) throw new CheckoutSaveException("Saving bills is unavailable in this licence state.");
        identity ??= DeviceIdentityStore.GetRequired(db);
        CheckoutActor.Require(db, actor, identity.BranchId);
        return identity;
    }

    private static CheckoutSaveResult? Find(SalonDbContext context, Guid billId, string? note,
        Guid actor, DeviceIdentity identity)
    {
        var bill = context.Bills.AsNoTracking().SingleOrDefault(row => row.Id == billId);
        if (bill is null) return null;
        if (bill.CreatedBy != actor || bill.BranchId != identity.BranchId || bill.DeviceId != identity.DeviceId)
            throw new CheckoutSaveException("This checkout belongs to another session.");
        if (bill.Note != note)
            throw new CheckoutSaveException("Bill already saved. Start a new cart to change the note.");
        return new(bill.Id, bill.BillNo, bill.Total, true);
    }
    private static string Type(DiscountType type) => type switch
    {
        DiscountType.None => "none", DiscountType.Percent => "percent",
        DiscountType.Amount => "amount", _ => throw new CheckoutSaveException("Bill discount type is invalid."),
    };
    private static string? CleanNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var text = new string(note.Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (text.Length > 500) throw new CheckoutSaveException("Bill note is too long.");
        return text.Length == 0 ? null : text;
    }
}
