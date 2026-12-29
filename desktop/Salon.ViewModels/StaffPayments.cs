using Salon.Data;
using Salon.Sync;

namespace Salon.ViewModels;

public sealed partial class ExpenseViewModel
{
    private static void CheckPayee(SalonDbContext db, Guid branch, Guid staff, string method)
    {
        if (!Method(method) || !db.StaffFor(branch).Any(s => s.Id == staff))
            throw new Refusal("Choose an active staff member and payment method.");
    }

    public bool Advance(Guid staff, decimal amount, string method) => Write((tx, pc, role, at) =>
    {
        if (role == "helper") throw new Refusal("Manager or owner required.");
        CheckAmount(amount);
        CheckPayee(tx.Context, pc.BranchId, staff, method);
        if (method == "cash") Drawer(tx.Context, pc.BranchId, at);
        var id = UuidV7.NewGuid();
        tx.Add(new StaffAdvance(id, staff, pc.BranchId, pc.DeviceId, amount, method, null, at, actor, default),
            "staff_advances", "insert", id, Parent(tx.Context, "staff", staff));
    });

    // ADR-002: keep an unresolved instruction for the database lifetime, never in the outbox.
    private sealed class PaySlot { public PayOrder? Pending; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LocalDatabase, PaySlot> PaySlots = new();
    private PaySlot Slot => PaySlots.GetOrCreateValue(database);
    internal PayOrder? ResumePayment()
    {
        var order = Volatile.Read(ref Slot.Pending);
        if (order == null || order.Actor != actor) return null;
        return order;
    }

    public sealed class PayOrder
    {
        private readonly Func<ExpenseViewModel, PayOrder, IActorSessionProvider, ISalonRestClient, CancellationToken, Task<bool>> submit;
        private readonly ExpenseViewModel origin;
        internal Guid Actor { get; }
        private int busy;
        public bool Attempted { get; internal set; }
        internal PayOrder(ExpenseViewModel origin, Guid actor,
            Func<ExpenseViewModel, PayOrder, IActorSessionProvider, ISalonRestClient, CancellationToken, Task<bool>> submit) =>
            (this.origin, Actor, this.submit) = (origin, actor, submit);

        public Task<bool> SubmitAsync(IActorSessionProvider sessions, ISalonRestClient rest,
            CancellationToken token = default) => SubmitAs(origin, sessions, rest, token);

        internal async Task<bool> SubmitAs(ExpenseViewModel current, IActorSessionProvider sessions,
            ISalonRestClient rest, CancellationToken token = default)
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return false;
            try { return await submit(current, this, sessions, rest, token); }
            finally { Volatile.Write(ref busy, 0); }
        }
    }

    public PayOrder Payment(Guid staff, string kind, decimal gross, decimal deducted, string method,
        DateOnly? periodFrom = null, DateOnly? periodTo = null)
    {
        var id = UuidV7.NewGuid();
        (DeviceIdentity Pc, DateTimeOffset At, Guid? Till)? sent = null;
        return new PayOrder(this, actor, async (current, order, sessions, rest, token) =>
        {
            var previousAttempt = order.Attempted;
            try
            {
                if (!current.CanPay(actor) || !current.Read((_, _, role) => new[] { role == "owner" }).SingleOrDefault())
                    throw new Refusal("Owner write access required.");
                var session = await sessions.GetSessionAsync(actor, token);
                if (session?.ActorStaffId != actor) throw new Refusal("Sign in online as owner.");
                var (pc, at, till) = database.ReadForWrite(() =>
                {
                    using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
                    var (device, role) = current.Require(db);
                    if (role != "owner" || !current.CanPay(actor)) throw new Refusal("Owner write access required.");
                    CheckPayee(db, device.BranchId, staff, method);
                    CheckAmount(gross);
                    if (deducted != 0) CheckAmount(deducted);
                    if (kind is not ("salary" or "commission" or "bonus") || deducted > gross || periodFrom > periodTo)
                        throw new Refusal("Check the payment kind, period and deduction.");
                    var now = clock.GetUtcNow();
                    var stamp = sent?.At ?? now.AddTicks(-(now.Ticks % 10));
                    Guid? drawer = method == "cash" && gross > deducted ? Drawer(db, device.BranchId, stamp) : null;
                    if (sent is { } old && (old.Pc != device || old.Till != drawer))
                        throw new Refusal("Device or drawer changed. Reconcile before paying again.");
                    return (device, stamp, drawer);
                });
                var net = gross - deducted;
                var body = OutboxPayload.Serialize(new { Id = id, StaffId = staff, pc.BranchId, pc.DeviceId,
                    Kind = kind, PeriodFrom = periodFrom, PeriodTo = periodTo, GrossAmount = gross,
                    AdvanceDeducted = deducted, NetPaid = net, Method = method, CreatedBy = actor, CreatedAt = at });
                if (Interlocked.CompareExchange(ref Slot.Pending, order, null) is { } other && other != order)
                    throw new Refusal("An owner must reconcile a previous payment first.");
                sent = (pc, at, till);
                order.Attempted = true;
                await rest.PushInsertsAsync("salary_payments", [body], session, token);
                if (till is Guid drawer) LocalCashPayments.Record(database, drawer, net, at, actor, id);
                Interlocked.CompareExchange(ref Slot.Pending, null, order);
                current.Error = null;
                return true;
            }
            catch (Refusal e) { current.Error = e.Message; }
            catch (SalonRestException e) when (!previousAttempt && e.Table == "salary_payments" &&
                e.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict or
                    System.Net.HttpStatusCode.Forbidden &&
                (e.PostgresCode is "P0001" or "42501" || e.PostgresCode?.StartsWith("22", StringComparison.Ordinal) == true ||
                    e.PostgresCode?.StartsWith("23", StringComparison.Ordinal) == true))
            {
                order.Attempted = false;
                Interlocked.CompareExchange(ref Slot.Pending, null, order);
                current.Error = "Payment rejected. Check the entries and outstanding advance.";
            }
            catch (Exception) { current.Error = "Payment unconfirmed. Retry this same payment or reconcile before starting another."; }
            return false;
        });
    }

    private bool CanPay(Guid owner) => actor == owner && canWrite();
}
