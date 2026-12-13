using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;
namespace Salon.Tests;

public sealed class CheckoutStaffTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SalonPos63StaffTests", Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "BIL-06: active branch staff directory follows owner-all/manager-helper membership")]
    public void BIL06_StaffDirectory_ActiveBranchOnly()
    {
        using var db = Open();
        var branch = Guid.NewGuid();
        var other = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.Branches.AddRange(
                new Branch(branch, "Main", null, null, true, Now, Now),
                new Branch(other, "Other", null, null, true, Now, Now));
            var owner = new Staff(Guid.NewGuid(), null, "Owner", "owner", null, null, new DateOnly(2026, 1, 1), null, true, Now, Now);
            var helper = new Staff(Guid.NewGuid(), null, "Helper", "helper", null, null, new DateOnly(2026, 1, 1), null, true, Now, Now);
            var otherHelper = new Staff(Guid.NewGuid(), null, "Other Helper", "helper", null, null, new DateOnly(2026, 1, 1), null, true, Now, Now);
            var inactive = new Staff(Guid.NewGuid(), null, "Inactive", "helper", null, null, new DateOnly(2026, 1, 1), null, false, Now, Now);
            context.Staff.AddRange(owner, helper, otherHelper, inactive);
            context.StaffBranches.AddRange(
                new StaffBranch(helper.Id, branch),
                new StaffBranch(otherHelper.Id, other),
                new StaffBranch(inactive.Id, branch));
            context.SaveChanges();
        }
        var staff = new LocalCheckoutStaff(db).ActiveForBranch(branch);
        Assert.Equal(["Helper", "Owner"], staff.Select(person => person.FullName));
        Assert.DoesNotContain(staff, person => person.FullName is "Other Helper" or "Inactive");
    }

    private LocalDatabase Open([System.Runtime.CompilerServices.CallerMemberName] string name = "") =>
        LocalDatabase.Open(Path.Combine(_dir, name + ".db"), Path.Combine(_dir, name + ".key"), new XorProtector());
    private static SalonDbContext Context(LocalDatabase db) => new(db.CreateContextOptions<SalonDbContext>());
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
}
