using Npgsql;
using Salon.Core;

namespace Salon.Tests;

[Collection("Salon harness")]
public class AttendanceSqlParityTests
{
    [Fact(DisplayName = "ATT-08/ATT-12/REP-08: E5 local math exactly matches real SQL rpt_attendance")]
    public void ATT12_E5_real_SQL_parity()
    {
        TestDb.InTx((conn, tx) =>
        {
            var staffId = SeededHelperId(conn, tx);
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            using (var joined = new NpgsqlCommand("update public.staff set joined_on = '2026-01-01' where id = @s", conn, tx))
            {
                joined.Parameters.AddWithValue("s", staffId);
                joined.ExecuteNonQuery();
            }
            Authenticate(conn, tx);
            using (var claims = new NpgsqlCommand("select current_setting('request.jwt.claims',true), auth.uid(), public.is_mgr()", conn, tx))
            using (var check = claims.ExecuteReader())
            {
                Assert.True(check.Read());
                Assert.False(check.IsDBNull(1));
                Assert.True(check.GetBoolean(2));
            }
            SeedSchedules(conn, tx, staffId);
            using (var leave = new NpgsqlCommand("insert into public.staff_leaves (staff_id,leave_date,kind,note) values (@s,'2026-11-04','leave','E5')", conn, tx))
            {
                leave.Parameters.AddWithValue("s", staffId);
                leave.ExecuteNonQuery();
            }
            var punches = AttendanceMathTests.E5Punches();
            SeedPunches(conn, tx, staffId, branch, punches);
            Authenticate(conn, tx);

            using var query = new NpgsqlCommand(@"select staff_id,full_name,work_date,status,check_in,check_out,
                late_minutes,is_late,overtime_minutes,hours_worked
                from public.rpt_attendance('2026-11-02'::date,'2026-11-08'::date,@s)", conn, tx);
            query.Parameters.AddWithValue("s", staffId);
            using var reader = query.ExecuteReader();
            var actual = new List<SqlAttendanceRow>();
            while (reader.Read())
                actual.Add(new SqlAttendanceRow(reader.GetGuid(0), reader.GetString(1),
                    DateOnly.FromDateTime(reader.GetDateTime(2)), reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetDateTime(4),
                    reader.IsDBNull(5) ? null : reader.GetDateTime(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetBoolean(7),
                    reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.IsDBNull(9) ? null : reader.GetDecimal(9)));
            reader.Close();
            var local = AttendanceMathTests.Golden(staffId: staffId);
            Assert.Equal(local.Count, actual.Count);
            foreach (var (expected, sql) in local.Zip(actual))
            {
                Assert.Equal(staffId, sql.StaffId);
                Assert.Equal(expected.WorkDate, sql.WorkDate);
                Assert.Equal(expected.Status, sql.Status);
                Assert.Equal(expected.CheckInUtc, sql.CheckIn);
                Assert.Equal(expected.CheckOutUtc, sql.CheckOut);
                Assert.Equal(expected.LateMinutes, sql.LateMinutes);
                Assert.Equal(expected.IsLate, sql.IsLate);
                Assert.Equal(expected.OvertimeMinutes, sql.OvertimeMinutes);
                Assert.Equal(expected.HoursWorked, sql.HoursWorked);
            }
        });
    }

    [Fact(DisplayName = "ATT-03/ATT-09/ATT-12: consecutive open punches and first-pair semantics match SQL")]
    public void ATT12_Consecutive_in_and_missing_checkout_parity()
    {
        TestDb.InTx((conn, tx) =>
        {
            var staffId = SeededHelperId(conn, tx);
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            using (var joined = new NpgsqlCommand("update public.staff set joined_on = '2026-01-01' where id = @s", conn, tx))
            {
                joined.Parameters.AddWithValue("s", staffId);
                joined.ExecuteNonQuery();
            }
            SeedSchedules(conn, tx, staffId);
            var punches = new[] {
                AttendanceMathTests.In(2, 5, 5), AttendanceMathTests.In(2, 5, 20), AttendanceMathTests.Out(2, 14, 10),
                AttendanceMathTests.In(3, 5, 5), AttendanceMathTests.Out(3, 14, 0),
                AttendanceMathTests.In(3, 8, 0), AttendanceMathTests.Out(3, 15, 0)
            };
            SeedPunches(conn, tx, staffId, branch, punches);
            Authenticate(conn, tx);
            var local = AttendanceMath.Report(staffId, new(2026, 11, 2), new(2026, 11, 3), new(2026, 11, 18),
                punches.Select(p => p with { StaffId = staffId }), AttendanceMathTests.E5Schedules());
            using var query = new NpgsqlCommand("select work_date,check_in,check_out,late_minutes,is_late,overtime_minutes,hours_worked from public.rpt_attendance('2026-11-02'::date,'2026-11-03'::date,@s)", conn, tx);
            query.Parameters.AddWithValue("s", staffId);
            using var reader = query.ExecuteReader();
            for (var i = 0; i < local.Count; i++)
            {
                Assert.True(reader.Read());
                Assert.Equal(local[i].WorkDate, DateOnly.FromDateTime(reader.GetDateTime(0)));
                Assert.Equal(local[i].CheckInUtc, reader.GetDateTime(1));
                Assert.Equal(local[i].CheckOutUtc, reader.IsDBNull(2) ? null : reader.GetDateTime(2));
                Assert.Equal(local[i].LateMinutes, reader.IsDBNull(3) ? null : reader.GetInt32(3));
                Assert.Equal(local[i].IsLate, reader.IsDBNull(4) ? null : reader.GetBoolean(4));
                Assert.Equal(local[i].OvertimeMinutes, reader.IsDBNull(5) ? null : reader.GetInt32(5));
                Assert.Equal(local[i].HoursWorked, reader.IsDBNull(6) ? null : reader.GetDecimal(6));
            }
            Assert.False(reader.Read());
            Assert.True(local[0].MissingCheckout); // consecutive 'in' is unmatched by SQL
        });
    }

    [Fact(DisplayName = "ATT-12: sparse schedules preserve SQL null fields and hours exactly")]
    public void ATT12_Sparse_schedule_real_SQL_parity()
    {
        TestDb.InTx((conn, tx) =>
        {
            var staffId = SeededHelperId(conn, tx);
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            using (var joined = new NpgsqlCommand("update public.staff set joined_on = '2026-01-01' where id = @s", conn, tx))
            {
                joined.Parameters.AddWithValue("s", staffId);
                joined.ExecuteNonQuery();
            }
            var sparse = AttendanceMathTests.E5Schedules().Where(p => p.Key != 1)
                .ToDictionary(p => p.Key, p => p.Value);
            SeedSchedules(conn, tx, staffId, sparse);
            var punches = new[] { AttendanceMathTests.In(2, 5, 5), AttendanceMathTests.Out(2, 14, 15) };
            SeedPunches(conn, tx, staffId, branch, punches);
            Authenticate(conn, tx);
            var local = AttendanceMath.Report(staffId, new(2026, 11, 2), new(2026, 11, 2), new(2026, 11, 18),
                punches.Select(p => p with { StaffId = staffId }), sparse).Single();
            using var query = new NpgsqlCommand("select late_minutes,is_late,overtime_minutes,hours_worked from public.rpt_attendance('2026-11-02'::date,'2026-11-02'::date,@s)", conn, tx);
            query.Parameters.AddWithValue("s", staffId);
            using var reader = query.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(punches[0].AtUtc, local.CheckInUtc);
            Assert.Equal(punches[1].AtUtc, local.CheckOutUtc);
            Assert.Equal(local.LateMinutes, reader.IsDBNull(0) ? null : reader.GetInt32(0));
            Assert.Equal(local.IsLate, reader.IsDBNull(1) ? null : reader.GetBoolean(1));
            Assert.Equal(local.OvertimeMinutes, reader.IsDBNull(2) ? null : reader.GetInt32(2));
            Assert.Equal(local.HoursWorked, reader.GetDecimal(3));
            Assert.Null(local.LateMinutes);
            Assert.Null(local.OvertimeMinutes);
            Assert.Equal(9.17m, local.HoursWorked);
        });
    }

    [Fact(DisplayName = "ATT-12: absent departure schedule preserves SQL overtime null and hours")]
    public void ATT12_Missing_departure_real_SQL_parity()
    {
        TestDb.InTx((conn, tx) =>
        {
            var staffId = SeededHelperId(conn, tx);
            var branch = Guid.Parse(TestDb.MainBranchIdAsync(conn, tx).GetAwaiter().GetResult());
            using (var joined = new NpgsqlCommand("update public.staff set joined_on = '2026-01-01' where id = @s", conn, tx))
            {
                joined.Parameters.AddWithValue("s", staffId);
                joined.ExecuteNonQuery();
            }
            var schedules = new Dictionary<int, StaffSchedule> { [1] = new(1, false, new(10, 0), null, 10) };
            SeedSchedules(conn, tx, staffId, schedules);
            var punches = new[] { AttendanceMathTests.In(2, 5, 5), AttendanceMathTests.Out(2, 14, 15) };
            SeedPunches(conn, tx, staffId, branch, punches);
            Authenticate(conn, tx);
            var local = AttendanceMath.Report(staffId, new(2026, 11, 2), new(2026, 11, 2), new(2026, 11, 18),
                punches.Select(p => p with { StaffId = staffId }), schedules).Single();
            using var query = new NpgsqlCommand("select late_minutes,is_late,overtime_minutes,hours_worked from public.rpt_attendance('2026-11-02'::date,'2026-11-02'::date,@s)", conn, tx);
            query.Parameters.AddWithValue("s", staffId);
            using var reader = query.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(5, local.LateMinutes);
            Assert.False(local.IsLate);
            Assert.Null(local.OvertimeMinutes);
            Assert.Equal(5, reader.GetInt32(0));
            Assert.False(reader.GetBoolean(1));
            Assert.True(reader.IsDBNull(2));
            Assert.Equal(local.HoursWorked, reader.GetDecimal(3));
            Assert.Equal(9.17m, local.HoursWorked);
        });
    }

    private static void Authenticate(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        using var cmd = new NpgsqlCommand("set local role authenticated; set local \"request.jwt.claims\" = '{\"sub\":\"11111111-0000-0000-0000-000000000001\",\"role\":\"authenticated\"}'", conn, tx);
        cmd.ExecuteNonQuery();
    }

    private static void SeedSchedules(NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid staffId, IReadOnlyDictionary<int, StaffSchedule>? schedules = null)
    {
        foreach (var item in (schedules ?? AttendanceMathTests.E5Schedules()).Values)
        {
            using var cmd = new NpgsqlCommand("insert into public.staff_schedule (staff_id,weekday,is_off,expected_arrival,expected_departure,grace_minutes) values (@s,@w,@off,@arr,@dep,@g)", conn, tx);
            cmd.Parameters.AddWithValue("s", staffId);
            cmd.Parameters.AddWithValue("w", (short)item.Weekday);
            cmd.Parameters.AddWithValue("off", item.IsOff);
            cmd.Parameters.Add("arr", NpgsqlTypes.NpgsqlDbType.Time).Value = item.ExpectedArrival.HasValue ? item.ExpectedArrival.Value.ToTimeSpan() : DBNull.Value;
            cmd.Parameters.Add("dep", NpgsqlTypes.NpgsqlDbType.Time).Value = item.ExpectedDeparture.HasValue ? item.ExpectedDeparture.Value.ToTimeSpan() : DBNull.Value;
            cmd.Parameters.AddWithValue("g", item.GraceMinutes);
            cmd.ExecuteNonQuery();
        }
    }

    private static void SeedPunches(NpgsqlConnection conn, NpgsqlTransaction tx, Guid staffId, Guid branch,
        IEnumerable<AttendancePunch> punches)
    {
        foreach (var punch in punches)
        {
            using var cmd = new NpgsqlCommand("insert into public.attendance_logs (staff_id,branch_id,device_id,kind,method,created_at) values (@s,@b,@d,@k,'pin',@at)", conn, tx);
            cmd.Parameters.AddWithValue("s", staffId);
            cmd.Parameters.AddWithValue("b", branch);
            cmd.Parameters.AddWithValue("d", Guid.Parse(TestDb.DeviceD1));
            cmd.Parameters.AddWithValue("k", punch.Kind);
            cmd.Parameters.AddWithValue("at", punch.AtUtc);
            cmd.ExecuteNonQuery();
        }
    }

    private static Guid SeededHelperId(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        using var cmd = new NpgsqlCommand("select id from public.staff where full_name = 'Sana Ali'", conn, tx);
        return (Guid)cmd.ExecuteScalar()!;
    }
}
