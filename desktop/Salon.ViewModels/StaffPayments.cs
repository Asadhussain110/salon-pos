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

    // One immutable intent per confirmation. Retry this same intent after an uncertain response.
    public sealed class PayOrder
    {
        private readonly Func<PayOrder, IActorSessionProvider, ISalonRestClient, CancellationToken, Task<bool>> submit;
        private int busy;
        public bool Attempted { get; internal set; }
        internal PayOrder(Func<PayOrder, IActorSessionProvider, ISalonRestClient, CancellationToken, Task<bool>> submit) =>
            this.submit = submit;

        public async Task<bool> SubmitAsync(IActorSessionProvider sessions, ISalonRestClient rest,
            CancellationToken token = default)
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) return false;
            try { return await submit(this, sessions, rest, token); }
            finally { Volatile.Write(ref busy, 0); }
        }
    }

    public PayOrder Payment(Guid staff, string kind, decimal gross, decimal deducted, string method,
        DateOnly? periodFrom = null, DateOnly? periodTo = null)
    {
        var id = UuidV7.NewGuid();
        (DeviceIdentity Pc, DateTimeOffset At, Guid? Till)? sent = null;
        return new PayOrder(async (order, sessions, rest, token) =>
        {
            try
            {
                var session = await sessions.GetSessionAsync(actor, token);
                if (session?.ActorStaffId != actor) throw new Refusal("Sign in online as owner.");
                var (pc, at, till) = database.ReadForWrite(() =>
                {
                    using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
                    var (device, role) = Require(db);
                    if (role != "owner" || !canWrite()) throw new Refusal("Owner write access required.");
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
                sent = (pc, at, till);
                order.Attempted = true;
                await rest.PushInsertsAsync("salary_payments", [body], session, token);
                if (till is Guid drawer) LocalCashPayments.Record(database, drawer, net, at, actor, id);
                Error = null;
                return true;
            }
            catch (Refusal e) { Error = e.Message; }
            catch (Exception) { Error = "Payment unconfirmed. Retry this same payment or reconcile before starting another."; }
            return false;
        });
    }
}
