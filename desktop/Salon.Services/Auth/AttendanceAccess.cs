namespace Salon.Services.Auth;

public sealed record AttendanceAccessDecision(
    bool PinPunchAllowed, bool PinLoginAllowed, bool AddFingerprintVisible, string Reason)
{
    public override string ToString() =>
        $"AttendanceAccessDecision {{ PinPunchAllowed = {PinPunchAllowed}, PinLoginAllowed = {PinLoginAllowed}, AddFingerprintVisible = {AddFingerprintVisible} }}";
}

/// <summary>ATT-01/ATT-04/ATT-06: attendance method separation; POS PIN login is a separate function.</summary>
public static class AttendanceAccess
{
    public static AttendanceAccessDecision Evaluate(string? attendanceMode, bool fingerprintEnabled)
    {
        var mode = attendanceMode?.Trim().ToLowerInvariant();
        if (mode == "pin")
            return new AttendanceAccessDecision(true, true, false,
                "PIN attendance is enabled; PIN login to the POS remains available.");
        if (mode == "fingerprint")
            return new AttendanceAccessDecision(false, true, fingerprintEnabled,
                fingerprintEnabled
                    ? "PIN punching is disabled in fingerprint attendance mode; PIN login remains available."
                    : "PIN punching is disabled in fingerprint attendance mode; the vendor has not enabled fingerprint enrolment.");
        return new AttendanceAccessDecision(false, true, false,
            "The salon attendance method is not recognised; PIN punching and fingerprint enrolment are disabled.");
    }
}