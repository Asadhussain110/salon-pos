using Salon.Services.Auth;
namespace Salon.Tests;
public sealed class AttendanceAccessTests
{
    [Theory(DisplayName = "ATT-04 ATT-01: PIN punch follows the salon method while PIN login always works")]
    [InlineData("pin", false, true, false)]
    [InlineData("pin", true, true, false)]
    [InlineData("fingerprint", true, false, true)]
    [InlineData("fingerprint", false, false, false)]
    public void ATT04_ATT01_MethodSeparationAndAddFingerprintVisibility(
        string mode, bool vendorEnabled, bool pinPunch, bool addVisible)
    {
        var gate = AttendanceAccess.Evaluate(mode, vendorEnabled);
        Assert.Equal(pinPunch, gate.PinPunchAllowed);
        Assert.True(gate.PinLoginAllowed);
        Assert.Equal(addVisible, gate.AddFingerprintVisible);
        Assert.False(string.IsNullOrWhiteSpace(gate.Reason));
        if (!pinPunch) Assert.Contains("PIN punching is disabled", gate.Reason);
    }
    [Fact(DisplayName = "ATT-04 ATT-01: an unknown local attendance method fails closed without blocking PIN login")]
    public void ATT04_UnknownMethodFailsClosed()
    {
        var gate = AttendanceAccess.Evaluate("retina", true);
        Assert.False(gate.PinPunchAllowed);
        Assert.False(gate.AddFingerprintVisible);
        Assert.True(gate.PinLoginAllowed);
        Assert.Contains("not recognised", gate.Reason);
    }
}