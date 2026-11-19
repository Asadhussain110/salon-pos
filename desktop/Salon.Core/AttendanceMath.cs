namespace Salon.Core;

public sealed record StaffSchedule(
    int Weekday, bool IsOff, TimeOnly? ExpectedArrival, TimeOnly? ExpectedDeparture, int GraceMinutes);

/// <summary>An append-only punch. Kind is exactly "in" or "out", as in attendance_logs.</summary>
public sealed record AttendancePunch(Guid StaffId, string Kind, DateTimeOffset AtUtc,
    string Method = "pin", string? Note = null);

public sealed record AttendanceDay(
    DateOnly WorkDate, string Status,
    DateTimeOffset? CheckInUtc, DateTimeOffset? CheckOutUtc,
    int? LateMinutes, bool? IsLate, int? OvertimeMinutes, decimal? HoursWorked,
    bool MissingCheckout);

/// <summary>ATT-03/08/09/12 pure mirror of 02 rpt_attendance. No payroll data or IO.</summary>
public static class AttendanceMath
{
    private static readonly TimeSpan KarachiOffset = TimeSpan.FromHours(5);

    public static IReadOnlyList<AttendanceDay> Report(
        Guid staffId, DateOnly from, DateOnly to, DateOnly karachiToday,
        IEnumerable<AttendancePunch> punches,
        IReadOnlyDictionary<int, StaffSchedule> schedules,
        IReadOnlySet<DateOnly>? leaveDates = null)
    {
        if (to < from) throw new ArgumentException("Report end cannot precede start", nameof(to));
        ArgumentNullException.ThrowIfNull(punches);
        ArgumentNullException.ThrowIfNull(schedules);
        foreach (var schedule in schedules.Values)
        {
            ArgumentNullException.ThrowIfNull(schedule);
            if (schedule.Weekday is < 0 or > 6 || schedule.GraceMinutes < 0)
                throw new ArgumentException("Schedule weekday/grace is outside the SQL constraint range");
        }
        foreach (var punch in punches)
        {
            if (punch.Kind is not ("in" or "out")) throw new ArgumentException("Punch kind must be in or out");
            if (punch.Method == "manual" && string.IsNullOrWhiteSpace(punch.Note))
                throw new ArgumentException("Manual attendance requires a note");
        }

        var pairs = PairPunches(punches.Where(p => p.StaffId == staffId).OrderBy(p => p.AtUtc));
        var firstPairs = pairs.GroupBy(p => KarachiDate(p.CheckInUtc))
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.CheckInUtc).First());
        var days = new List<AttendanceDay>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            schedules.TryGetValue((int)date.DayOfWeek, out var schedule);
            firstPairs.TryGetValue(date, out var foundPair);
            (DateTimeOffset CheckInUtc, DateTimeOffset? CheckOutUtc)? pair = foundPair == default ? null : foundPair;
            var status = schedule?.IsOff == true ? "off"
                : leaveDates?.Contains(date) == true ? "leave"
                : pair is not null ? "present"
                : date < karachiToday ? "absent" : "not_in_yet";

            int? late = null, overtime = null;
            bool? isLate = null;
            decimal? hours = null;
            if (pair is not null && schedule?.ExpectedArrival is { } arrival)
            {
                var checkIn = pair.Value.CheckInUtc;
                var signed = (int)Math.Floor((checkIn - ToUtc(date, arrival)).TotalMinutes);
                late = Math.Max(0, signed);
                isLate = signed > schedule.GraceMinutes; // SQL compares signed (unclamped) minutes with grace
            }
            if (pair is { CheckOutUtc: { } checkOut })
            {
                if (schedule?.ExpectedDeparture is { } departure)
                {
                    var departureDate = schedule.ExpectedArrival is { } start && departure < start ? date.AddDays(1) : date;
                    overtime = Math.Max(0, (int)Math.Floor((checkOut - ToUtc(departureDate, departure)).TotalMinutes));
                }
                hours = decimal.Round((decimal)(checkOut - pair.Value.CheckInUtc).TotalSeconds / 3600m, 2,
                    MidpointRounding.AwayFromZero);
            }
            days.Add(new AttendanceDay(date, status, pair?.CheckInUtc, pair?.CheckOutUtc,
                late, isLate, overtime, hours, pair is { CheckOutUtc: null }));
        }
        return days;
    }

    /// <summary>SQL lead(kind) pairing: only an immediately following out pairs with an in.</summary>
    private static IEnumerable<(DateTimeOffset CheckInUtc, DateTimeOffset? CheckOutUtc)> PairPunches(
        IEnumerable<AttendancePunch> ordered)
    {
        var rows = ordered.ToArray();
        for (var i = 0; i < rows.Length; i++)
            if (rows[i].Kind == "in")
                yield return (rows[i].AtUtc,
                    i + 1 < rows.Length && rows[i + 1].Kind == "out" ? rows[i + 1].AtUtc : null);
    }

    public static DateOnly KarachiDate(DateTimeOffset utc) => DateOnly.FromDateTime(utc.Add(KarachiOffset).DateTime);
    private static DateTimeOffset ToUtc(DateOnly date, TimeOnly wall) =>
        new(date.ToDateTime(wall, DateTimeKind.Unspecified).Subtract(KarachiOffset), TimeSpan.Zero);
}
