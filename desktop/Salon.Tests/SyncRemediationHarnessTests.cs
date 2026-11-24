using System.Net;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

[Collection("Salon harness")]
public sealed class SyncRemediationHarnessTests : IDisposable
{
    private static readonly Uri RestUri = new("http://127.0.0.1:3001/");
    private readonly SyncTestHost _host = new();

    [Theory(DisplayName = "SYN-09/SYN-05: update-row 23505 never remaps or merges pulled local rows")]
    [InlineData("customers", "phone")]
    [InlineData("products", "barcode")]
    [InlineData("service_categories", "name")]
    public async Task SYN09_SYN05_UpdateConflict_PulledRowsAndCustomerDuesAreUntouched(string table, string key)
    {
        var owner = await OwnerAsync(); var a = UuidV7.NewGuid(); var b = UuidV7.NewGuid();
        var keyA = Key(table, "A"); var keyB = Key(table, "B"); var now = DateTimeOffset.UtcNow;
        var bill = UuidV7.NewGuid(); var item = UuidV7.NewGuid(); var payment = UuidV7.NewGuid();
        try
        {
            await SeedServerPair(table, a, b, keyA, keyB);
            using var db = _host.OpenInitialized("pulled-" + table);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                AddOwner(context, owner, now);
                context.AddRange(LocalRow(table, a, keyA, "Server A", owner, now), LocalRow(table, b, keyB, "Server B", owner, now));
                if (table == "customers")
                {
                    context.AddRange(
                        new Bill(bill, "X37-" + Guid.NewGuid().ToString("N"), owner.BranchId, owner.DeviceId, a,
                            null, null, 100m, "none", 0m, 0m, 0m, 100m, "completed", null, null, null, null, now, owner.StaffId, now),
                        new BillItem(item, bill, owner.BranchId, owner.DeviceId, "custom", null, null, null,
                            "X37 due", 1m, 100m, "none", 0m, 0m, 100m, null, 0m, 0m, 0m, now, owner.StaffId, now),
                        new BillPayment(payment, bill, owner.BranchId, owner.DeviceId, "credit", 100m, null, now, owner.StaffId, now));
                }
                context.SaveChanges();
            }
            await LocalEdit(db, table, key, a, keyB);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create(table, "update", a,
                    $$"""{"id":"{{a}}","{{key}}":"{{keyB}}"}""", owner.StaffId));
                context.SaveChanges();
            }
            using var http = new HttpClient();
            var sent = await new OutboxPushWorker(db, Sessions(owner), new SalonRestClient(RestUri, http)).PushPendingAsync();

            Assert.Equal(0, sent);
            Assert.Equal(2L, Scalar(db, $"select count(*) from \"{table}\";"));
            Assert.Equal(1L, Scalar(db, $"select count(*) from \"{table}\" where lower(id)=lower('{a}');"));
            using (var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var dead = Assert.Single(verify.Outbox.AsNoTracking());
                Assert.Equal("dead", dead.Status); Assert.Equal("conflict", dead.ErrorClass);
                Assert.False(string.IsNullOrWhiteSpace(dead.ErrorMessage));
                Assert.DoesNotContain(keyA, dead.ErrorMessage); Assert.DoesNotContain(keyB, dead.ErrorMessage);
                if (table == "customers")
                {
                    Assert.Equal(a, verify.Bills.Single().CustomerId);
                    Assert.Equal(bill, verify.BillItems.Single().BillId); Assert.Equal(bill, verify.BillPayments.Single().BillId);
                    Assert.Equal(100m, LocalMirrors.CustomerDues(db).Single(row => row.CustomerId == a).Dues);
                }
            }
            Assert.Equal(keyA, await ScalarAsync<string>($"select {key} from public.{table} where id=@id;", ("id", a)));
            Assert.Equal(2L, await ScalarAsync<long>($"select count(*) from public.{table} where id in (@a,@b);", ("a", a), ("b", b)));
        }
        finally { await ExecuteAsync($"delete from public.{table} where id in (@a,@b);", ("a", a), ("b", b)); }
    }

    [Fact(DisplayName = "SYN-09/SYN-05: locally-created update conflict is terminal conflict, never a retry loop")]
    public async Task SYN09_SYN05_LocallyCreatedUpdateConflict_DiesVisiblyWithoutGrowingAttempts()
    {
        var owner = await OwnerAsync(); var a = UuidV7.NewGuid(); var b = UuidV7.NewGuid();
        var phoneA = Key("customers", "C"); var phoneB = Key("customers", "D"); var now = DateTimeOffset.UtcNow;
        try
        {
            await ExecuteAsync("insert into public.customers(id,phone,full_name) values (@id,@phone,'Server B');", ("id", b), ("phone", phoneB));
            using var db = _host.OpenInitialized("created-update-conflict");
            var customer = new Customer(a, phoneA, "Created A", null, null, null, true, null, true, owner.DeviceId, owner.StaffId, now, now);
            var insert = OutboxMessage.Create("customers", "insert", a, OutboxPayload.Serialize(customer), owner.StaffId);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            { AddOwner(context, owner, now); context.AddRange(customer, insert); context.SaveChanges(); }
            using var http = new HttpClient(); var time = new FixedTimeProvider(now);
            var worker = new OutboxPushWorker(db, Sessions(owner), new SalonRestClient(RestUri, http), time);
            Assert.Equal(1, await worker.PushPendingAsync());
            await LocalEdit(db, "customers", "phone", a, phoneB);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create("customers", "update", a,
                    $$"""{"id":"{{a}}","phone":"{{phoneB}}"}""", owner.StaffId, insert.Id));
                context.SaveChanges();
            }
            Assert.Equal(0, await worker.PushPendingAsync());
            time.Now = now.AddMinutes(10); Assert.Equal(0, await worker.PushPendingAsync());
            using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            var update = verify.Outbox.AsNoTracking().Single(row => row.Op == "update");
            Assert.Equal("dead", update.Status); Assert.Equal("conflict", update.ErrorClass); Assert.Equal(1, update.Attempts);
            Assert.Null(update.NextAttemptAt); Assert.DoesNotContain(phoneB, update.ErrorMessage);
            Assert.Equal(phoneB, verify.Customers.Single(row => row.Id == a).Phone);
            Assert.Equal(phoneA, await ScalarAsync<string>("select phone from public.customers where id=@id;", ("id", a)));
        }
        finally { await ExecuteAsync("delete from public.customers where id in (@a,@b);", ("a", a), ("b", b)); }
    }

    [Fact(DisplayName = "SYN-09/SYN-05: insert remap guard failure is dead conflict with manual-reconciliation message")]
    public async Task SYN09_SYN05_InsertRemapGuardFailure_IsTerminalVisibleConflict()
    {
        using var db = _host.OpenInitialized("guard-conflict"); var actor = Guid.NewGuid();
        var old = UuidV7.NewGuid(); var canonical = UuidV7.NewGuid(); const string phone = "03512345678";
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Customers.AddRange(Customer(old, "03500000000"), Customer(canonical, phone));
            context.Outbox.Add(OutboxMessage.Create("customers", "insert", old,
                OutboxPayload.Serialize(Customer(old, "03500000000")), actor) with { Status = "done" });
            context.Outbox.Add(OutboxMessage.Create("customers", "insert", old,
                OutboxPayload.Serialize(Customer(old, phone)), actor)); context.SaveChanges();
        }
        var rest = new RecordingRestClient
        {
            Failure = _ => new SalonRestException("customers", HttpStatusCode.Conflict, "23505", "duplicate key"),
        };
        rest.ConflictRows[("customers", "phone", phone)] = $$"""{"id":"{{canonical}}"}""";
        Assert.Equal(0, await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest).PushPendingAsync());
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var failed = verify.Outbox.AsNoTracking().Single(row => row.Status != "done" || row.ErrorClass != null);
        Assert.Equal("dead", failed.Status); Assert.Equal("conflict", failed.ErrorClass);
        Assert.Contains("manual reconciliation", failed.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, verify.Customers.Count());
    }

    [Theory(DisplayName = "SYN-05/SYN-10: invalid update dies before HTTP and valid rows behind it send")]
    [InlineData("app_state", "{\"is_locked\":true}")]
    [InlineData("bills", "{\"status\":\"void\"}")]
    public async Task SYN05_SYN10_InvalidUpdateShape_DiesWithoutBlockingQueue(string table, string payload)
    {
        var owner = await OwnerAsync(); var id = UuidV7.NewGuid(); var now = DateTimeOffset.UtcNow;
        var customer = new Customer(id, Key("customers", "Q"), "Valid behind bad row", null, null, null,
            false, null, true, owner.DeviceId, owner.StaffId, now, now);
        try
        {
            using var db = _host.OpenInitialized("bad-shape-" + table);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create(table, "update", UuidV7.NewGuid(), payload, owner.StaffId));
                context.Outbox.Add(OutboxMessage.Create("customers", "insert", id, OutboxPayload.Serialize(customer), owner.StaffId));
                context.SaveChanges();
            }
            var handler = new RequestHandler(); using var http = new HttpClient(handler);
            Assert.Equal(1, await new OutboxPushWorker(db, Sessions(owner), new SalonRestClient(RestUri, http)).PushPendingAsync());
            var request = Assert.Single(handler.Requests); Assert.Equal(HttpMethod.Post, request.Method); Assert.Equal("customers", request.Path);
            using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            var bad = verify.Outbox.AsNoTracking().Single(row => row.Op == "update");
            Assert.Equal("dead", bad.Status); Assert.Equal("validation", bad.ErrorClass); Assert.Contains("SYN-10", bad.ErrorMessage);
            Assert.Equal("done", verify.Outbox.AsNoTracking().Single(row => row.Op == "insert").Status);
            Assert.Equal(1L, await ScalarAsync<long>("select count(*) from public.customers where id=@id;", ("id", id)));
        }
        finally { await ExecuteAsync("delete from public.customers where id=@id;", ("id", id)); }
    }

    private static string Key(string table, string suffix) => table switch
    {
        "customers" => "035" + Random.Shared.Next(10000000, 99999999).ToString(),
        "products" => "X37-" + suffix + "-" + Guid.NewGuid().ToString("N"),
        _ => "X37-" + suffix + "-" + Guid.NewGuid().ToString("N"),
    };

    private static object LocalRow(string table, Guid id, string key, string name, Owner owner, DateTimeOffset now) => table switch
    {
        "customers" => new Customer(id, key, name, null, null, null, true, null, true, owner.DeviceId, owner.StaffId, now, now),
        "products" => new Product(id, key, name, null, 10m, false, 0m, true, now, now),
        _ => new ServiceCategory(id, key, 0, true, now, now),
    };

    private static Customer Customer(Guid id, string phone) =>
        new(id, phone, "Conflict", null, null, null, false, null, true, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static void AddOwner(SalonDbContext context, Owner owner, DateTimeOffset now) => context.AddRange(
        new Staff(owner.StaffId, null, "Owner", "owner", null, null, DateOnly.FromDateTime(now.Date), null, true, now, now),
        new Branch(owner.BranchId, "Main", null, null, true, now, now),
        new Device(owner.DeviceId, owner.BranchId, "PC", "D1", "windows", true, false, now, now));

    private static async Task SeedServerPair(string table, Guid a, Guid b, string keyA, string keyB)
    {
        var sql = table switch
        {
            "customers" => "insert into public.customers(id,phone,full_name,credit_allowed) values (@a,@ka,'Server A',true),(@b,@kb,'Server B',true);",
            "products" => "insert into public.products(id,barcode,name,sale_price) values (@a,@ka,'Server A',10),(@b,@kb,'Server B',10);",
            _ => "insert into public.service_categories(id,name) values (@a,@ka),(@b,@kb);",
        };
        await ExecuteAsync(sql, ("a", a), ("b", b), ("ka", keyA), ("kb", keyB));
    }

    private static async Task LocalEdit(LocalDatabase db, string table, string key, Guid id, string value)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = $"update \"{table}\" set \"{key}\"=$value where id=$id;";
        command.Parameters.AddWithValue("$value", value); command.Parameters.AddWithValue("$id", id);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private static FakeActorSessions Sessions(Owner owner) =>
        (FakeActorSessions)new FakeActorSessions().Add(owner.StaffId, owner.Token);
    private static long Scalar(LocalDatabase db, string sql)
    { using var command = db.Connection.CreateCommand(); command.CommandText = sql; return (long)command.ExecuteScalar()!; }

    private static async Task<Owner> OwnerAsync()
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select (select id from public.staff where auth_user_id='11111111-0000-0000-0000-000000000001'),(select id from public.branches where name='Main Branch'),'dddddddd-0000-0000-0000-000000000001'::uuid,public.test_jwt('11111111-0000-0000-0000-000000000001','authenticated',null)::text;", connection);
        await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync());
        return new Owner(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3));
    }

    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return (T)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("No scalar result."));
    }

    private static async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    public void Dispose() => _host.Dispose();
    private sealed record Owner(Guid StaffId, Guid BranchId, Guid DeviceId, string Token);

    private sealed class RequestHandler : DelegatingHandler
    {
        public RequestHandler() => InnerHandler = new HttpClientHandler();
        public List<(HttpMethod Method, string Path)> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath.Trim('/')));
            return base.SendAsync(request, cancellationToken);
        }
    }
}
