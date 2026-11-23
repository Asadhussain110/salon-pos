using Microsoft.Data.Sqlite;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

[Collection("Salon harness")]
public sealed class PullWorkerHarnessTests : IDisposable
{
    private readonly SyncTestHost _host = new();
    private static readonly Uri RestUri = new("http://127.0.0.1:3001/");

    [Fact(DisplayName = "SYN-06/SYN-08: real PostgREST rebuilds an empty PC and mirrors match server dues/till")]
    public async Task SYN06_SYN08_RealPostgREST_EmptyPcRebuildAndMirrorParity()
    {
        var owner = await OwnerAsync(); var bill = UuidV7.NewGuid(); var item = UuidV7.NewGuid();
        var cash = UuidV7.NewGuid(); var credit = UuidV7.NewGuid(); var till = UuidV7.NewGuid(); var customer = await ScalarGuid("select id from public.customers where phone='03211234567';");
        var supplier = UuidV7.NewGuid(); var purchase = UuidV7.NewGuid(); var payable = UuidV7.NewGuid();
        try
        {
            await Execute("""
                insert into public.service_categories(name,sort_order,is_active,updated_at) select 'P33-'||g,g,true,'2026-11-22T00:00:00+00:00' from generate_series(1,1000) g;
                insert into public.staff_schedule(staff_id,weekday,updated_at) values(@actor,0,'2026-11-22T00:00:00+00:00'),(@actor,1,'2026-11-22T00:00:00+00:00');
                insert into public.suppliers(id,name) values(@supplier,'P33 pull supplier');
                insert into public.purchases(id,branch_id,device_id,supplier_id,total_amount,created_by) values(@purchase,@branch,@device,@supplier,100,@actor);
                insert into public.payable_payments(id,purchase_id,branch_id,device_id,amount,method,created_by) values(@payable,@purchase,@branch,@device,40,'bank_transfer',@actor);
                insert into public.till_sessions(id,branch_id,device_id,opened_at,opened_by,opening_cash) values(@till,@branch,@device,now()-interval '1 hour',@actor,500);
                insert into public.bills(id,bill_no,branch_id,device_id,customer_id,subtotal,total,created_by) values(@bill,@number,@branch,@device,@customer,200,200,@actor);
                insert into public.bill_items(id,bill_id,branch_id,device_id,item_type,description,quantity,unit_price,line_total,created_by) values(@item,@bill,@branch,@device,'custom','Pull fixture',1,200,200,@actor);
                insert into public.bill_payments(id,bill_id,branch_id,device_id,method,amount,created_by) values(@cash,@bill,@branch,@device,'cash',150,@actor),(@credit,@bill,@branch,@device,'credit',50,@actor);
                """, ("till", till), ("bill", bill), ("item", item), ("cash", cash), ("credit", credit), ("customer", customer),
                ("number", "P33-" + Guid.NewGuid().ToString("N")), ("branch", owner.BranchId), ("device", owner.DeviceId), ("actor", owner.StaffId),
                ("supplier", supplier), ("purchase", purchase), ("payable", payable));
            using var db = _host.OpenInitialized("real-rebuild"); using var http = new HttpClient();
            var sessions = (FakeActorSessions)new FakeActorSessions().Add(owner.StaffId, owner.Token).UseSyncDown(owner.StaffId);
            var rest = new SalonRestClient(RestUri, http);
            var worker = new PullWorker(db, sessions, rest);
            await worker.PullAsync(); Assert.Null(worker.FailureKind);
            foreach (var table in OutboxTables.Replicated)
                Assert.Equal(await CountServer(table), Scalar(db, $"select count(*) from \"{table}\";"));
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            { Assert.Equal(200m, context.Bills.Single(row => row.Id == bill).Total); Assert.Equal(6, context.Staff.Count()); }
            var session = new ActorSession(owner.StaffId, owner.Token);
            var first = Assert.Single(await rest.PullPageAsync(new PullPageRequest("branches", "updated_at", null, null, null, ["id"], 1), session, default));
            using var firstJson = JsonDocument.Parse(first); var root = firstJson.RootElement;
            var second = Assert.Single(await rest.PullPageAsync(new PullPageRequest("branches", "updated_at", null,
                root.GetProperty("updated_at").GetDateTimeOffset().ToString("O"), root.GetProperty("id").GetString(), ["id"], 1), session, default));
            Assert.NotEqual(first, second);
            Assert.Equal(1001L, Scalar(db, "select count(*) from service_categories;"));
            var compositeFirst = Assert.Single(await rest.PullPageAsync(new PullPageRequest("staff_schedule", "updated_at", null, null, null, ["staff_id", "weekday"], 1), session, default));
            using var compositeJson = JsonDocument.Parse(compositeFirst); var composite = compositeJson.RootElement;
            var compositeSecond = Assert.Single(await rest.PullPageAsync(new PullPageRequest("staff_schedule", "updated_at", null,
                composite.GetProperty("updated_at").GetDateTimeOffset().ToString("O"), composite.GetProperty("staff_id").GetString() + "|" + composite.GetProperty("weekday").GetInt16(), ["staff_id", "weekday"], 1), session, default));
            Assert.NotEqual(compositeFirst, compositeSecond);
            var due = Assert.Single(LocalMirrors.CustomerDues(db), row => row.CustomerId == customer);
            Assert.Equal(await ServerDues(customer), due.Dues);
            Assert.Equal(await ServerTill(till), LocalMirrors.TillExpected(db, till).ExpectedCash);
            var firstCursors = Scalar(db, "select count(*) from pull_cursors;");
            await Execute("update public.bills set status='void',voided_at=now(),voided_by=@actor,void_reason='pull void probe' where id=@bill;", ("bill", bill), ("actor", owner.StaffId));
            await worker.PullAsync();
            Assert.Null(worker.FailureKind); Assert.Equal(firstCursors + 1, Scalar(db, "select count(*) from pull_cursors;"));
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>())) Assert.Equal("void", context.Bills.Single(row => row.Id == bill).Status);
            var voidRow = Assert.Single(await rest.PullPageAsync(new PullPageRequest("bills", "voided_at", null, null, null, ["id"], 1), session, default));
            using var voidJson = JsonDocument.Parse(voidRow); Assert.Equal(bill, voidJson.RootElement.GetProperty("id").GetGuid());
            await worker.PullAsync(); Assert.Null(worker.FailureKind); // Third complete pull: nothing is stuck.
            using var final = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.Equal(1, final.Purchases.Count(row => row.Id == purchase));
            Assert.Equal(1, final.PayablePayments.Count(row => row.Id == payable));
        }
        finally
        {
            await Execute("""
                delete from public.journal_lines where entry_id in (select id from public.journal_entries where bill_id=@bill);
                delete from public.journal_entries where bill_id=@bill; delete from public.bill_payments where bill_id=@bill;
                delete from public.journal_entries where source_type='payable_payment' and source_id=@payable;
                delete from public.payable_payments where id=@payable; delete from public.purchases where id=@purchase; delete from public.suppliers where id=@supplier;
                delete from public.bill_items where bill_id=@bill; delete from public.bills where id=@bill; delete from public.till_sessions where id=@till;
                delete from public.staff_schedule where staff_id=@actor; delete from public.service_categories where name like 'P33-%';
                """, ("bill", bill), ("till", till), ("actor", owner.StaffId), ("supplier", supplier), ("purchase", purchase), ("payable", payable));
        }
    }

    private static async Task<(Guid StaffId, Guid BranchId, Guid DeviceId, string Token)> OwnerAsync()
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select (select id from public.staff where auth_user_id='11111111-0000-0000-0000-000000000001'),(select id from public.branches where name='Main Branch'),'dddddddd-0000-0000-0000-000000000001'::uuid,public.test_jwt('11111111-0000-0000-0000-000000000001','authenticated',null)::text;", connection);
        await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync()); return (reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3));
    }
    private static Task<decimal> ServerDues(Guid customer) => ServerScalar("select dues from public.customer_dues_list(true,null) where customer_id=@id;", customer);
    private static Task<decimal> ServerTill(Guid till) => ServerScalar("select public.till_expected(@id);", till);
    private static async Task<decimal> ServerScalar(string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var tx = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("set local role authenticated; set local \"request.jwt.claims\" = '{\"sub\":\"11111111-0000-0000-0000-000000000001\",\"role\":\"authenticated\"}'; " + sql, connection, tx);
        command.Parameters.AddWithValue("id", id); return (decimal)(await command.ExecuteScalarAsync())!;
    }
    private static async Task<long> CountServer(string table) => (long)(await Scalar($"select count(*) from public.\"{table}\";"))!;
    private static Task<Guid> ScalarGuid(string sql) => Scalar(sql).ContinueWith(task => (Guid)task.Result!);
    private static Task<decimal> ScalarDecimal(string sql, params (string, object)[] args) => Scalar(sql, args).ContinueWith(task => (decimal)task.Result!);
    private static async Task<object?> Scalar(string sql, params (string, object)[] args)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value); return await command.ExecuteScalarAsync();
    }
    private static Task Execute(string sql, params (string, object)[] args) => Scalar(sql, args);
    private static long Scalar(LocalDatabase db, string sql) { using var command = db.Connection.CreateCommand(); command.CommandText = sql; return (long)command.ExecuteScalar()!; }
    public void Dispose() => _host.Dispose();
}
