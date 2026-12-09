using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Services.Auth;
namespace Salon.Tests;
public sealed class StaffPinTests : IDisposable
{
    private const string Pin = "1357";
    private const string NewPin = "2468";
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonStaffPinTests", Guid.NewGuid().ToString("N"));
    [Theory(DisplayName = "STF-05: owner sets any PIN, manager helpers only, helpers none, inactive actor refused")]
    [InlineData("owner", "helper", true, true)]
    [InlineData("owner", "manager", true, true)]
    [InlineData("owner", "owner", true, true)]
    [InlineData("manager", "helper", true, true)]
    [InlineData("manager", "manager", true, false)]
    [InlineData("manager", "owner", true, false)]
    [InlineData("helper", "helper", true, false)]
    [InlineData("helper", "manager", true, false)]
    [InlineData("helper", "owner", true, false)]
    [InlineData("manager", "helper", false, false)]
    public void STF05_RoleMatrix(string actorRole, string targetRole, bool active, bool allowed)
    {
        var decision = StaffPinPolicy.Evaluate(
            Guid.NewGuid(), actorRole, active, Guid.NewGuid(), targetRole, "1234");
        Assert.Equal(allowed, decision.Allowed);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
        Assert.DoesNotContain("1234", decision.ToString());
    }
    [Fact(DisplayName = "STF-05: missing actor/target fails closed and PIN is exactly 4 to 8 ASCII digits")]
    public void STF05_MissingActorsAndPinBoundary()
    {
        var id = Guid.NewGuid();
        Assert.False(StaffPinPolicy.Evaluate(Guid.Empty, "manager", true, id, "helper", "1234").Allowed);
        Assert.False(StaffPinPolicy.Evaluate(id, null, true, id, "helper", "1234").Allowed);
        Assert.False(StaffPinPolicy.Evaluate(id, "manager", true, Guid.Empty, null, "1234").Allowed);
        Assert.False(StaffPinPolicy.Evaluate(id, "manager", true, id, "helper", null).Allowed);
        Assert.False(StaffPinPolicy.Evaluate(id, "manager", true, id, "helper", "123").Allowed);
        Assert.False(StaffPinPolicy.Evaluate(id, "manager", true, id, "helper", "123456789").Allowed);
        Assert.False(StaffPinPolicy.Evaluate(id, "manager", true, id, "helper", "12a4").Allowed);
        Assert.False(StaffPinPolicy.Evaluate(id, "manager", true, id, "helper", " 1234").Allowed);
        Assert.True(StaffPinPolicy.Evaluate(id, "manager", true, id, "helper", "1234").Allowed);
        Assert.True(StaffPinPolicy.Evaluate(id, "manager", true, id, "helper", "12345678").Allowed);
    }
    [Fact(DisplayName = "STF-05 SEC-07 SEC-04: local set/reset bcrypts the PIN, resets lockout and audits actor and target only")]
    public void STF05_SEC07_LocalEffectAndAudit()
    {
        var manager = Guid.NewGuid(); var helper = Guid.NewGuid();
        using var db = Open();
        SeedStaff(db, manager, "manager", "Manager Name", "4210100000002");
        SeedStaff(db, helper, "helper", "Helper Name", "4210100000003", pinHash: null);
        SeedLock(db, helper, 5, Now.AddMinutes(5));
        var service = new StaffPinAdminService(db, new FixedTimeProvider(Now));
        var set = service.SetPin(manager, helper, Pin);
        Assert.Equal("set", set.Operation);
        var stored = Private(db, helper);
        Assert.NotNull(stored.PinHash);
        Assert.True(BCrypt.Net.BCrypt.Verify(Pin, stored.PinHash));
        Assert.NotEqual(Pin, stored.PinHash);
        Assert.Equal(0, stored.PinFailedCount);
        Assert.Null(stored.PinLockedUntil);
        Assert.Equal(0, LockCount(db, helper));
        var reset = service.SetPin(manager, helper, NewPin);
        Assert.Equal("reset", reset.Operation);
        stored = Private(db, helper);
        Assert.True(BCrypt.Net.BCrypt.Verify(NewPin, stored.PinHash));
        Assert.False(BCrypt.Net.BCrypt.Verify(Pin, stored.PinHash));
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var audit = context.Database.SqlQueryRaw<AuditRow>(
            "select actor_staff_id as ActorStaffId, target_staff_id as TargetStaffId, operation as Operation from staff_pin_audit order by rowid;").ToList();
        Assert.Equal(2, audit.Count);
        Assert.All(audit, row =>
        {
            Assert.Equal(manager, row.ActorStaffId);
            Assert.Equal(helper, row.TargetStaffId);
        });
        Assert.Equal(new[] { "set", "reset" }, audit.Select(row => row.Operation));
        var auditText = string.Join("|", audit.Select(row => $"{row.ActorStaffId}{row.TargetStaffId}{row.Operation}"));
        Assert.DoesNotContain(Pin, auditText);
        Assert.DoesNotContain(stored.PinHash!, auditText);
        Assert.DoesNotContain(Pin, set.ToString());
        Assert.DoesNotContain(NewPin, reset.ToString());
        Assert.DoesNotContain(stored.PinHash!, reset.ToString());
    }
    [Fact(DisplayName = "STF-05 R5-10: inactive or departed staff cannot receive a PIN")]
    public void STF05_R5_10_InactiveTarget_IsRefused()
    {
        var id = Guid.NewGuid();
        Assert.False(StaffPinPolicy.Evaluate(id, "owner", true, Guid.NewGuid(), "helper", "1234",
            targetActive: false).Allowed);
        var manager = Guid.NewGuid(); var helper = Guid.NewGuid();
        using var db = Open();
        SeedStaff(db, manager, "manager", "Manager Name", "4210100000002");
        SeedStaff(db, helper, "helper", "Helper Name", "4210100000003", pinHash: null,
            active: false, leftOn: new DateOnly(2026, 2, 1));
        var service = new StaffPinAdminService(db, new FixedTimeProvider(Now));
        Assert.Throws<StaffPinAuthorizationException>(() => service.SetPin(manager, helper, Pin));
        Assert.Null(Private(db, helper).PinHash);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Empty(context.Outbox);
    }

    private LocalDatabase Open() => LocalDatabase.Open(
        Path.Combine(_directory, "salon.db"), Path.Combine(_directory, "salon.key"), new XorProtector());
    private static void SeedStaff(LocalDatabase db, Guid id, string role, string name, string cnic, string? pinHash = "$2a$06$enjSUyF6UZYl9dd/PoLkOuDwUFSF8ST59y6Qt3ID3QVbaPIqJtU62",
        bool active = true, DateOnly? leftOn = null)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Staff.Add(new Staff(id, null, name, role, null, null, new DateOnly(2026, 1, 1), leftOn, active, Now, Now));
        context.StaffPrivate.Add(new StaffPrivate(id, cnic, pinHash, 3, Now.AddMinutes(5), null, null, Now));
        context.SaveChanges();
    }
    private static void SeedLock(LocalDatabase db, Guid id, int failures, DateTimeOffset until)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = "insert into pin_unlock_states (staff_id,failed_count,locked_until) values ($id,$count,$until);";
        command.Parameters.AddWithValue("$id", id.ToString().ToUpperInvariant());
        command.Parameters.AddWithValue("$count", failures);
        command.Parameters.AddWithValue("$until", until.ToString("O"));
        command.ExecuteNonQuery();
    }
    private static StaffPrivate Private(LocalDatabase db, Guid id)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        return context.StaffPrivate.AsNoTracking().Single(row => row.StaffId == id);
    }
    private static int LockCount(LocalDatabase db, Guid id)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = "select coalesce((select failed_count from pin_unlock_states where staff_id=$id),0);";
        command.Parameters.AddWithValue("$id", id.ToString().ToUpperInvariant());
        return Convert.ToInt32(command.ExecuteScalar());
    }
    private sealed record AuditRow(Guid ActorStaffId, Guid TargetStaffId, string Operation);
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] value) => value.Select(b => (byte)(b ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] value) => value.Select(b => (byte)(b ^ 0xa5)).ToArray();
    }
}