using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

[Collection("Salon harness")]
public sealed class SyncFaultInjectionTests : IDisposable
{
    private static readonly Uri RestUri = new("http://127.0.0.1:3001/");
    private readonly SyncTestHost _host = new();

    [Theory(DisplayName = "SYN-01/SYN-02/SYN-03/SYN-04/SYN-06/SYN-09: restart and drain after eight sync kill points")]
    [InlineData("before-send", 3601)]
    [InlineData("after-send", 3602)]
    [InlineData("mid-batch", 3603)]
    [InlineData("between-remap-steps", 3604)]
    [InlineData("business-outbox", 3605)]
    [InlineData("pull-mid-page", 3606)]
    [InlineData("pull-between-pages", 3607)]
    [InlineData("pull-before-cursor", 3608)]
    public async Task SYN03_KillPoints_RestartSameFile_DrainExactlyOnce(string point, int seed)
    {
        var owner = await OwnerAsync(); var fixture = Sale(point, seed); var name = "kill-" + point;
        try
        {
            if (point == "between-remap-steps") await Execute("insert into public.customers(id,phone,full_name,credit_allowed) values(@id,@phone,'Canonical',true);", ("id", fixture.CanonicalId), ("phone", fixture.Phone));
            if (point == "pull-between-pages") await Execute("insert into public.service_categories(name,sort_order,is_active,updated_at) select @marker||'-'||g,g,true,now() from generate_series(1,1001) g;", ("marker", fixture.Marker));
            var db = _host.OpenInitialized(name);
            try
            {
                if (point == "business-outbox") InjectBusinessOutboxFault(db, owner.StaffId);
                else SeedSale(db, owner, fixture);
                if (point.StartsWith("pull", StringComparison.Ordinal)) { await DrainPush(db, owner); await InjectPullFault(db, owner, point); }
                else if (point != "business-outbox") await InjectPushFault(db, owner, fixture, point);
                db.Dispose(); db = _host.Reopen(name);
                if (point == "business-outbox")
                {
                    using var rolledBack = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
                    Assert.Empty(rolledBack.ServiceCategories); Assert.Empty(rolledBack.Outbox); SeedSale(db, owner, fixture);
                }
                await DrainPush(db, owner); var pages = await DrainPull(db, owner);
                if (point == "pull-between-pages") Assert.Contains(pages, page => page.Table == "service_categories" && page.AfterKey is not null);
                await AssertSyncInvariants(db, fixture);
            }
            finally { db.Dispose(); }
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with point={point}, seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { await Cleanup(fixture); }
    }

    [Fact(DisplayName = "SYN-02/SYN-03: duplicate bill, items and payment sends have one effect after restart")]
    public async Task SYN02_DuplicateSends_OneEffect()
    {
        const int seed = 3610; var owner = await OwnerAsync(); var fixture = Sale("duplicate", seed); var db = _host.OpenInitialized("duplicate");
        try
        {
            SeedSale(db, owner, fixture);
            using var http = new HttpClient(); var rest = new SalonRestClient(RestUri, http); var session = Session(owner);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
                for (var repeat = 0; repeat < 2; repeat++)
                    foreach (var table in new[] { "customers", "bills", "bill_items", "bill_payments" })
                        await rest.PushInsertsAsync(table, context.Outbox.AsNoTracking().Where(row => row.Table == table).OrderBy(row => row.Seq).Select(row => row.Payload).ToArray(), session, default);
            db.Dispose(); db = _host.Reopen("duplicate"); await DrainPush(db, owner); await DrainPull(db, owner);
            await AssertSyncInvariants(db, fixture);
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with point=duplicate, seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { db.Dispose(); await Cleanup(fixture); }
    }

    private static async Task InjectPushFault(LocalDatabase db, Owner owner, SaleFixture fixture, string point)
    {
        if (point == "between-remap-steps")
        {
            using var http = new HttpClient(); var rest = new SalonRestClient(RestUri, http);
            var json = await rest.FetchConflictRowAsync("customers", "phone", fixture.Phone, Session(owner), default);
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            var seq = context.Outbox.Single(row => row.RecordId == fixture.CustomerId).Seq;
            Assert.Throws<ProcessKillException>(() => ConflictIdRemapper.Remap(db, seq, "customers", fixture.CustomerId, json,
                step => { if (step == "outbox") throw new ProcessKillException(point); }));
            return;
        }
        using var client = new HttpClient(); var inner = new SalonRestClient(RestUri, client);
        var worker = new OutboxPushWorker(db, Sessions(owner), new FaultingPushClient(inner, point));
        await Assert.ThrowsAsync<ProcessKillException>(() => worker.PushPendingAsync());
        using var recovered = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Contains(recovered.Outbox.AsNoTracking(), row => row.Status == "inflight");
    }

    private static async Task DrainPush(LocalDatabase db, Owner owner)
    {
        using var http = new HttpClient(); var rest = new SalonRestClient(RestUri, http);
        using var before = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var pending = before.Outbox.AsNoTracking().Count(row => row.Status != "done");
        var sent = await new OutboxPushWorker(db, Sessions(owner), rest).PushPendingAsync();
        Assert.Equal(pending, sent);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.All(context.Outbox.AsNoTracking(), row => Assert.Equal("done", row.Status));
    }

    private static async Task<IReadOnlyList<PullPageRequest>> DrainPull(LocalDatabase db, Owner owner)
    {
        using var http = new HttpClient(); var recording = new RecordingPullClient(new SalonRestClient(RestUri, http));
        var pull = new PullWorker(db, Sessions(owner), recording); await pull.PullAsync(); Assert.Null(pull.FailureKind);
        return recording.Pages;
    }

    private static async Task AssertSyncInvariants(LocalDatabase db, SaleFixture fixture)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.All(context.Outbox.AsNoTracking(), row => Assert.Equal("done", row.Status));
        Assert.Equal(fixture.Total, context.Bills.Single(row => row.Id == fixture.BillId).Total);
        Assert.Equal(fixture.ItemIds.Length, context.BillItems.Count(row => row.BillId == fixture.BillId));
        Assert.Equal(1, context.BillPayments.Count(row => row.BillId == fixture.BillId));
        Assert.Equal(1, context.Customers.Count(row => row.Phone == fixture.Phone));
        if (fixture.CanonicalId != Guid.Empty)
            Assert.All(context.Outbox.AsNoTracking(), row =>
            {
                Assert.DoesNotContain(fixture.CustomerId.ToString(), row.Payload, StringComparison.OrdinalIgnoreCase);
                Assert.NotEqual(fixture.CustomerId, row.RecordId);
            });
        Assert.Equal(await Scalar("select count(*) from public.service_categories where name like @marker||'-%';", ("marker", fixture.Marker)),
            context.ServiceCategories.Count(row => row.Name.StartsWith(fixture.Marker + "-")));
        Assert.Equal(1L, await Scalar("select count(*) from public.bills where id=@id;", ("id", fixture.BillId)));
        Assert.Equal((long)fixture.ItemIds.Length, await Scalar("select count(*) from public.bill_items where bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(1L, await Scalar("select count(*) from public.bill_payments where bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(1L, await Scalar("select count(*) from public.customers where phone=@phone;", ("phone", fixture.Phone)));
        Assert.Equal((long)fixture.ItemIds.Length + 1, await Scalar("select count(*) from public.journal_entries where bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(2L * (fixture.ItemIds.Length + 1), await Scalar("select count(*) from public.journal_lines l join public.journal_entries e on e.id=l.entry_id where e.bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(fixture.Total, await DecimalScalar("select coalesce(sum(l.debit-l.credit),0) from public.journal_lines l join public.journal_entries e on e.id=l.entry_id join public.ledger_accounts a on a.id=l.account_id where e.bill_id=@id and a.code='1000';", ("id", fixture.BillId)));
        Assert.Equal(0m, await DecimalScalar("select coalesce(sum(l.debit-l.credit),0) from public.journal_lines l join public.journal_entries e on e.id=l.entry_id where e.bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(0L, await Scalar("select (select count(*) from public.bills b left join public.customers c on c.id=b.customer_id where b.id=@id and c.id is null)+(select count(*) from public.bill_items i left join public.bills b on b.id=i.bill_id where i.bill_id=@id and b.id is null)+(select count(*) from public.bill_payments p left join public.bills b on b.id=p.bill_id where p.bill_id=@id and b.id is null);", ("id", fixture.BillId)));
        using (var check = db.Connection.CreateCommand()) { check.CommandText = "pragma foreign_key_check;"; using var fkReader = check.ExecuteReader(); Assert.False(fkReader.Read()); }
        await AssertServerMirror(context, fixture);
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var transaction = await connection.BeginTransactionAsync();
        await using var trial = new NpgsqlCommand("set local role authenticated; set local \"request.jwt.claims\" = '{\"sub\":\"11111111-0000-0000-0000-000000000001\",\"role\":\"authenticated\"}'; select coalesce(sum(debit),0),coalesce(sum(credit),0) from public.rpt_trial_balance();", connection, transaction);
        await using var reader = await trial.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync()); Assert.Equal(reader.GetDecimal(0), reader.GetDecimal(1));
    }

    private static async Task AssertServerMirror(SalonDbContext context, SaleFixture fixture)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select customer_id,bill_no,total from public.bills where id=@bill; select id,unit_price,line_total from public.bill_items where bill_id=@bill order by id; select amount from public.bill_payments where bill_id=@bill;", connection);
        command.Parameters.AddWithValue("bill", fixture.BillId); await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync());
        var bill = context.Bills.Single(row => row.Id == fixture.BillId); var canonical = fixture.CanonicalId == Guid.Empty ? fixture.CustomerId : fixture.CanonicalId;
        Assert.Equal(canonical, reader.GetGuid(0)); Assert.Equal(canonical, bill.CustomerId); Assert.Equal(bill.BillNo, reader.GetString(1)); Assert.Equal(bill.Total, reader.GetDecimal(2));
        Assert.True(await reader.NextResultAsync()); var items = context.BillItems.Where(row => row.BillId == fixture.BillId).ToDictionary(row => row.Id);
        while (await reader.ReadAsync())
        {
            var item = items[reader.GetGuid(0)]; Assert.Equal(item.UnitPrice, reader.GetDecimal(1)); Assert.Equal(item.LineTotal, reader.GetDecimal(2));
        }
        Assert.True(await reader.NextResultAsync()); Assert.True(await reader.ReadAsync());
        Assert.Equal(context.BillPayments.Single(row => row.BillId == fixture.BillId).Amount, reader.GetDecimal(0));
    }

    private static void InjectBusinessOutboxFault(LocalDatabase db, Guid actor)
    {
        using var write = LocalWriteSession.Begin(db, actor); var id = UuidV7.NewGuid(); var now = DateTimeOffset.UtcNow;
        write.Add(new ServiceCategory(id, "Rollback", 0, true, now, now), "service_categories", "insert", id);
        write.Context.Outbox.Add(new OutboxMessage(0, UuidV7.NewGuid(), "branches", "insert", UuidV7.NewGuid(), "{}", actor, null, "invalid", 0, null, null, null, now));
        var error = Assert.Throws<DbUpdateException>(() => write.Commit());
        var sqlite = Assert.IsType<SqliteException>(error.InnerException); Assert.Equal(19, sqlite.SqliteErrorCode);
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Empty(verify.ServiceCategories); Assert.Empty(verify.Outbox);
    }

    private static void SeedSale(LocalDatabase db, Owner owner, SaleFixture fixture)
    {
        var now = fixture.Now; var customer = new Customer(fixture.CustomerId, fixture.Phone, "Fault", null, null, null, true, null, true, owner.DeviceId, owner.StaffId, now, now);
        var bill = new Bill(fixture.BillId, fixture.BillNo, owner.BranchId, owner.DeviceId, fixture.CustomerId, null, null, fixture.Total, "none", 0, 0, 0, fixture.Total, "completed", null, null, null, null, now, owner.StaffId, now);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.AddRange(new Staff(owner.StaffId, null, "Owner", "owner", null, null, DateOnly.FromDateTime(now.Date), null, true, now, now), new Branch(owner.BranchId, "Main", null, null, true, now, now), new Device(owner.DeviceId, owner.BranchId, "PC", "S36", "windows", true, false, now, now), customer, bill);
        var customerRow = OutboxMessage.Create("customers", "insert", customer.Id, OutboxPayload.Serialize(customer), owner.StaffId);
        var billRow = OutboxMessage.Create("bills", "insert", bill.Id, OutboxPayload.Serialize(bill), owner.StaffId, customerRow.Id); context.Outbox.AddRange(customerRow, billRow);
        foreach (var id in fixture.ItemIds)
        {
            var item = new BillItem(id, bill.Id, owner.BranchId, owner.DeviceId, "custom", null, null, null, "Fault line", 1, fixture.Total / fixture.ItemIds.Length, "none", 0, 0, fixture.Total / fixture.ItemIds.Length, null, 0, 0, 0, now, owner.StaffId, now);
            context.Add(item); context.Outbox.Add(OutboxMessage.Create("bill_items", "insert", id, OutboxPayload.Serialize(item), owner.StaffId, billRow.Id));
        }
        var payment = new BillPayment(fixture.PaymentId, bill.Id, owner.BranchId, owner.DeviceId, "cash", fixture.Total, null, now, owner.StaffId, now);
        context.Add(payment); context.Outbox.Add(OutboxMessage.Create("bill_payments", "insert", payment.Id, OutboxPayload.Serialize(payment), owner.StaffId, billRow.Id)); context.SaveChanges();
    }

    private static SaleFixture Sale(string point, int seed)
    {
        var random = new Random(seed); var count = point is "mid-batch" or "duplicate" or "pull-mid-page" ? 2 : 1;
        return new SaleFixture(UuidV7.NewGuid(), point == "between-remap-steps" ? UuidV7.NewGuid() : Guid.Empty, UuidV7.NewGuid(),
            Enumerable.Range(0, count).Select(_ => UuidV7.NewGuid()).ToArray(), UuidV7.NewGuid(), "036" + random.Next(10000000, 99999999),
            "S36-" + random.Next(100000, 999999), "F" + seed, new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero).AddSeconds(seed), 100m);
    }

    private static async Task InjectPullFault(LocalDatabase db, Owner owner, string point)
    {
        using var http = new HttpClient(); var rest = new SalonRestClient(RestUri, http); var rows = 0;
        var target = point switch
        {
            "pull-mid-page" => "row:bill_items:synced_at",
            "pull-between-pages" => "page:service_categories:updated_at",
            _ => "cursor:bill_payments:synced_at",
        };
        var pull = new PullWorker(db, Sessions(owner), rest)
        {
            Fault = step => { if (step == target && (!target.StartsWith("row:", StringComparison.Ordinal) || ++rows == 2)) throw new ProcessKillException(point); },
        };
        await Assert.ThrowsAsync<ProcessKillException>(() => pull.PullAsync());
        var parts = target.Split(':'); using var cursor = db.Connection.CreateCommand();
        cursor.CommandText = "select count(*) from pull_cursors where table_name=$table and cursor_column=$column;";
        cursor.Parameters.AddWithValue("$table", parts[1]); cursor.Parameters.AddWithValue("$column", parts[2]);
        Assert.Equal(point == "pull-between-pages" ? 1L : 0L, (long)cursor.ExecuteScalar()!);
    }

    private static FakeActorSessions Sessions(Owner owner) => (FakeActorSessions)new FakeActorSessions().Add(owner.StaffId, owner.Token).UseSyncDown(owner.StaffId);
    private static ActorSession Session(Owner owner) => new(owner.StaffId, owner.Token);

    private static async Task<Owner> OwnerAsync()
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select (select id from public.staff where auth_user_id='11111111-0000-0000-0000-000000000001'),(select id from public.branches where name='Main Branch'),'dddddddd-0000-0000-0000-000000000001'::uuid,public.test_jwt('11111111-0000-0000-0000-000000000001','authenticated',null)::text;", connection);
        await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync()); return new Owner(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3));
    }

    private static async Task<long> Scalar(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value); return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<decimal> DecimalScalar(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value); return (decimal)(await command.ExecuteScalarAsync())!;
    }

    private static Task Execute(string sql, params (string Name, object Value)[] parameters) => Scalar(sql, parameters);
    private static Task Cleanup(SaleFixture f) => Execute("delete from public.journal_lines where entry_id in(select id from public.journal_entries where bill_id=@bill); delete from public.journal_entries where bill_id=@bill; delete from public.bill_payments where bill_id=@bill; delete from public.bill_items where bill_id=@bill; delete from public.bills where id=@bill; delete from public.customers where phone=@phone; delete from public.audit_log where new_data->>'phone'=@phone or old_data->>'phone'=@phone or new_data->>'name' like @marker||'-%' or old_data->>'name' like @marker||'-%'; delete from public.service_categories where name like @marker||'-%';", ("bill", f.BillId), ("phone", f.Phone), ("marker", f.Marker));
    public void Dispose() => _host.Dispose();

    private sealed record Owner(Guid StaffId, Guid BranchId, Guid DeviceId, string Token);
    private sealed record SaleFixture(Guid CustomerId, Guid CanonicalId, Guid BillId, Guid[] ItemIds, Guid PaymentId, string Phone, string BillNo, string Marker, DateTimeOffset Now, decimal Total)
    {
        public string Identity() => $"customer={CustomerId},canonical={CanonicalId},bill={BillId},items={string.Join(",", ItemIds)},payment={PaymentId},phone={Phone},billNo={BillNo},at={Now:O}";
    }
    private sealed class ProcessKillException(string point) : Exception("Injected process death: " + point);

    private sealed class RecordingPullClient(ISalonPullClient inner) : ISalonPullClient
    {
        public List<PullPageRequest> Pages { get; } = [];
        public async Task<IReadOnlyList<string>> PullPageAsync(PullPageRequest request, ActorSession session, CancellationToken cancellationToken)
        { Pages.Add(request); return await inner.PullPageAsync(request, session, cancellationToken); }
    }

    private sealed class FaultingPushClient(ISalonRestClient inner, string point) : ISalonRestClient
    {
        private int _sends;
        public async Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken)
        {
            _sends++; if (point == "before-send" && _sends == 1) throw new ProcessKillException(point);
            await inner.PushInsertsAsync(table, payloads, session, cancellationToken);
            if (_sends == 1 && point == "after-send" || point == "mid-batch" && payloads.Count > 1) throw new ProcessKillException(point);
        }
        public Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session, CancellationToken cancellationToken) => inner.PushUpdateAsync(table, id, payload, session, cancellationToken);
        public Task<string> FetchRowAsync(string table, Guid id, ActorSession session, CancellationToken cancellationToken) => inner.FetchRowAsync(table, id, session, cancellationToken);
        public Task<string> FetchConflictRowAsync(string table, string key, string value, ActorSession session, CancellationToken cancellationToken) => inner.FetchConflictRowAsync(table, key, value, session, cancellationToken);
    }
}
