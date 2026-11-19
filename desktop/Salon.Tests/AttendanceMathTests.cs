using Salon.Core;

namespace Salon.Tests;

/// <summary>Serializable shape of SQL rpt_attendance, plus explicit missing-checkout projection.</summary>
public sealed record SqlAttendanceRow(
    Guid StaffId, string FullName, DateOnly WorkDate, string Status,
    DateTimeOffset? CheckIn, DateTimeOffset? CheckOut,
    int? LateMinutes, bool? IsLate, int? OvertimeMinutes, decimal? HoursWorked);

public class AttendanceMathTests
{
    internal static readonly Guid StaffId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    internal static DateTimeOffset Utc(int day, int hour, int minute) =>
        new(2026, 11, day, hour, minute, 0, TimeSpan.Zero);

    internal static AttendancePunch In(int day, int hour, int minute, string method = "pin") =>
        new(StaffId, "in", Utc(day, hour, minute), method);

    internal static AttendancePunch Out(int day, int hour, int minute) => new(StaffId, "out", Utc(day, hour, minute));

    internal static IReadOnlyDictionary<int, StaffSchedule> E5Schedules() => new Dictionary<int, StaffSchedule>
    {
        [0] = new(0, false, new(22, 0), new(6, 0), 10),
        [1] = new(1, false, new(10, 0), new(19, 0), 10),
        [2] = new(2, false, new(10, 0), new(19, 0), 10),
        [3] = new(3, false, new(10, 0), new(19, 0), 10),
        [4] = new(4, false, new(10, 0), new(19, 0), 10),
        [5] = new(5, true, null, null, 10),
        [6] = new(6, false, new(11, 0), new(19, 0), 10),
    };

    internal static AttendancePunch[] E5Punches() =>
    [
        In(2, 5, 5), Out(2, 14, 15),
        In(3, 5, 25), Out(3, 14, 0),
        In(7, 6, 10), Out(7, 14, 30),
        In(8, 17, 15), Out(9, 1, 30),
    ];

    internal static List<AttendanceDay> Golden(bool includeNight = true, Guid? staffId = null)
    {
        var subject = staffId ?? StaffId;
        var punches = E5Punches().Where((_, i) => includeNight || i < 6).Select(p => p with { StaffId = subject });
        return AttendanceMath.Report(subject, new(2026, 11, 2), new(2026, 11, 8),
            new(2026, 11, 18), punches, E5Schedules(), new HashSet<DateOnly> { new(2026, 11, 4) }).ToList();
    }

    [Fact(DisplayName = "ATT-08/ATT-12: golden E5 equals hand-calculated report")]
    public void ATT12_Golden_E5()
    {
        var rows = Golden();
        Assert.Equal(7, rows.Count);
        AssertDay(rows[0], "present", 5, false, 15, 9.17m);
        AssertDay(rows[1], "present", 25, true, 0, 8.58m);
        AssertDay(rows[2], "leave", null, null, null, null);
        AssertDay(rows[3], "absent", null, null, null, null);
        AssertDay(rows[4], "off", null, null, null, null);
        AssertDay(rows[5], "present", 10, false, 30, 8.33m);
        AssertDay(rows[6], "present", 15, true, 30, 8.25m);
        Assert.Equal(new DateTimeOffset(2026, 11, 8, 17, 15, 0, TimeSpan.Zero), rows[6].CheckInUtc);
        Assert.Equal(new DateTimeOffset(2026, 11, 9, 1, 30, 0, TimeSpan.Zero), rows[6].CheckOutUtc);
        Assert.Equal(40, rows.Where(r => r.IsLate == true).Sum(r => r.LateMinutes));
        Assert.Equal(75, rows.Sum(r => r.OvertimeMinutes));
    }

    private static void AssertDay(AttendanceDay row, string status, int? late, bool? isLate,
        int? overtime, decimal? hours)
    {
        Assert.Equal(status, row.Status);
        Assert.Equal(late, row.LateMinutes);
        Assert.Equal(isLate, row.IsLate);
        Assert.Equal(overtime, row.OvertimeMinutes);
        Assert.Equal(hours, row.HoursWorked);
        if (row.CheckInUtc is null) Assert.False(row.MissingCheckout);
    }

    [Fact(DisplayName = "ATT-08: exact grace, tiny early arrival and future workday are not late or absent")]
    public void ATT08_Grace_and_absence_boundaries()
    {
        var rows = AttendanceMath.Report(StaffId, new(2026, 11, 2), new(2026, 11, 4),
            new(2026, 11, 4), [In(2, 5, 10), Out(2, 14, 0)], E5Schedules()).ToList();
        Assert.False(rows[0].IsLate);
        Assert.Equal("absent", rows[1].Status);
        Assert.Equal("not_in_yet", rows[2].Status);
        var early = AttendanceMath.Report(StaffId, new(2026, 11, 2), new(2026, 11, 2),
            new(2026, 11, 18), [In(2, 4, 55), Out(2, 13, 50)], E5Schedules()).Single();
        Assert.Equal(0, early.LateMinutes);
        Assert.False(early.IsLate);
        Assert.Equal(0, early.OvertimeMinutes);
        Assert.Equal(8.92m, early.HoursWorked);
    }

    [Fact(DisplayName = "ATT-03/ATT-12: multiple pairs follow SQL first pair and work-date pairing")]
    public void ATT03_Multiple_pairs_and_night_shift()
    {
        var punches = new[] { In(2, 5, 5), Out(2, 6, 0), In(2, 8, 0), Out(2, 14, 20) };
        var row = AttendanceMath.Report(StaffId, new(2026, 11, 2), new(2026, 11, 2),
            new(2026, 11, 18), punches, E5Schedules()).Single();
        Assert.Equal(punches[0].AtUtc, row.CheckInUtc);
        Assert.Equal(punches[1].AtUtc, row.CheckOutUtc);
        Assert.Equal(0, row.OvertimeMinutes);
        Assert.Equal(0.92m, row.HoursWorked);
    }

    [Fact(DisplayName = "ATT-09: missing checkout is flagged; manual punch requires a note")]
    public void ATT09_Open_and_manual_punches()
    {
        var row = AttendanceMath.Report(StaffId, new(2026, 11, 2), new(2026, 11, 2),
            new(2026, 11, 18), [In(2, 5, 5)], E5Schedules()).Single();
        Assert.True(row.MissingCheckout);
        Assert.Null(row.CheckOutUtc);
        Assert.Null(row.HoursWorked);
        var manual = In(2, 5, 5, "manual") with { Note = "missed card" };
        var closed = AttendanceMath.Report(StaffId, new(2026, 11, 2), new(2026, 11, 2),
            new(2026, 11, 18), [manual, Out(2, 14, 0)], E5Schedules()).Single();
        Assert.False(closed.MissingCheckout);
        Assert.Throws<ArgumentException>(() => AttendanceMath.Report(StaffId, new(2026, 11, 2),
            new(2026, 11, 2), new(2026, 11, 18), [In(2, 5, 5, "manual")], E5Schedules()));
    }

    [Fact(DisplayName = "ATT-12: missing schedule/departure preserves SQL nulls without losing hours")]
    public void ATT12_Sparse_schedule_behavior()
    {
        var schedules = E5Schedules().Where(pair => pair.Key != 1).ToDictionary(pair => pair.Key, pair => pair.Value);
        var missing = AttendanceMath.Report(StaffId, new(2026, 11, 2), new(2026, 11, 2), new(2026, 11, 18),
            [In(2, 5, 5), Out(2, 14, 15)], schedules).Single();
        Assert.Null(missing.LateMinutes);
        Assert.Null(missing.IsLate);
        Assert.Null(missing.OvertimeMinutes);
        Assert.Equal(9.17m, missing.HoursWorked);
        schedules[1] = new(1, false, new(10, 0), null, 10);
        var noDeparture = AttendanceMath.Report(StaffId, new(2026, 11, 2), new(2026, 11, 2), new(2026, 11, 18),
            [In(2, 5, 5), Out(2, 14, 15)], schedules).Single();
        Assert.Equal(5, noDeparture.LateMinutes);
        Assert.Null(noDeparture.OvertimeMinutes);
        Assert.Equal(9.17m, noDeparture.HoursWorked);
        Assert.Throws<ArgumentException>(() => AttendanceMath.Report(StaffId, new(2026, 11, 2), new(2026, 11, 2),
            new(2026, 11, 18), [], new Dictionary<int, StaffSchedule> { [1] = new(1, false, null, null, -1) }));
    }

    [Fact(DisplayName = "ATT-11/ATT-12: offline math exposes no payroll or salary fields")]
    public void ATT11_No_payroll_dependency() =>
        Assert.DoesNotContain(typeof(AttendanceDay).GetProperties(), p =>
            p.Name.Contains("pay", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("salary", StringComparison.OrdinalIgnoreCase));
}
