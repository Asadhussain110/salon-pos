using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

public sealed class OutboxPushWorkerTests : IDisposable
{
    private readonly SyncTestHost _host = new();

    [Fact(DisplayName = "SYN-04: batches are at most 50 consecutive same-table same-actor inserts")]
    public async Task SYN04_Batches_AreBoundedOrderedAndPerActor()
    {
        using var db = _host.OpenInitialized();
        var firstActor = Guid.NewGuid();
        var secondActor = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            for (var index = 0; index < 51; index++)
            {
                var id = Guid.NewGuid();
                context.Outbox.Add(OutboxMessage.Create(
                    "branches", "insert", id, $"{{\"id\":\"{id}\",\"name\":\"B{index}\"}}", firstActor));
            }
            var otherId = Guid.NewGuid();
            context.Outbox.Add(OutboxMessage.Create(
                "branches", "insert", otherId, $"{{\"id\":\"{otherId}\",\"name\":\"Other\"}}", secondActor));
            context.SaveChanges();
        }

        var sessions = new FakeActorSessions().Add(firstActor).Add(secondActor);
        var rest = new RecordingRestClient();
        var sent = await new OutboxPushWorker(db, sessions, rest).PushPendingAsync();

        Assert.Equal(52, sent);
        Assert.Equal(new[] { 50, 1, 1 }, rest.Batches.Select(batch => batch.Payloads.Count));
        Assert.All(rest.Batches, batch => Assert.Equal("branches", batch.Table));
        Assert.Equal(firstActor, rest.Batches[0].Session.ActorStaffId);
        Assert.Equal(firstActor, rest.Batches[1].Session.ActorStaffId);
        Assert.Equal(secondActor, rest.Batches[2].Session.ActorStaffId);
    }

    [Fact(DisplayName = "SYN-03/SYN-04: unavailable actors and undone dependencies do not block unrelated rows")]
    public async Task SYN03_SYN04_UnavailableActorAndDependency_AreSkipped()
    {
        using var db = _host.OpenInitialized();
        var missingActor = Guid.NewGuid();
        var availableActor = Guid.NewGuid();
        OutboxMessage parent;
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            parent = OutboxMessage.Create("branches", "insert", Guid.NewGuid(), "{}", missingActor);
            var child = OutboxMessage.Create("service_categories", "insert", Guid.NewGuid(), "{}", availableActor, parent.Id);
            var independent = OutboxMessage.Create("products", "insert", Guid.NewGuid(), "{}", availableActor);
            context.Outbox.AddRange(child, parent, independent);
            context.SaveChanges();
        }

        var sessions = new FakeActorSessions().Add(availableActor);
        var rest = new RecordingRestClient();
        var worker = new OutboxPushWorker(db, sessions, rest);
        Assert.Equal(1, await worker.PushPendingAsync());
        Assert.Equal(new[] { "products" }, rest.Batches.Select(batch => batch.Table));

        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            Assert.Equal("pending", context.Outbox.Single(row => row.Id == parent.Id).Status);
            Assert.Equal(2, context.Outbox.Count(row => row.Status == "pending"));
        }

        sessions.Add(missingActor);
        Assert.Equal(2, await worker.PushPendingAsync());
        Assert.Equal(new[] { "products", "branches", "service_categories" }, rest.Batches.Select(batch => batch.Table));
    }

    [Fact(DisplayName = "SYN-01/D1: push strips server-set fields but keeps purchase_items.unit_cost")]
    public async Task SYN01_PushPayload_OmitsOnlyServerSetColumns()
    {
        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Outbox.AddRange(
                OutboxMessage.Create("customers", "insert", Guid.NewGuid(),
                    "{\"id\":\"11111111-1111-1111-1111-111111111111\",\"phone\":\"03211234567\",\"synced_at\":\"2026-01-01T00:00:00Z\",\"unit_cost\":\"10.00\",\"commission_rate_pct\":\"5.00\",\"commission_amount\":\"2.00\"}", actor),
                OutboxMessage.Create("purchase_items", "insert", Guid.NewGuid(),
                    "{\"id\":\"22222222-2222-2222-2222-222222222222\",\"unit_cost\":\"250.50\",\"synced_at\":\"2026-01-01T00:00:00Z\",\"commission_amount\":\"2.00\"}", actor));
            context.SaveChanges();
        }

        var rest = new RecordingRestClient();
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest).PushPendingAsync();

        using var customer = JsonDocument.Parse(rest.Batches[0].Payloads.Single());
        Assert.Equal("03211234567", customer.RootElement.GetProperty("phone").GetString());
        Assert.False(customer.RootElement.TryGetProperty("synced_at", out _));
        Assert.False(customer.RootElement.TryGetProperty("unit_cost", out _));
        Assert.False(customer.RootElement.TryGetProperty("commission_rate_pct", out _));
        Assert.False(customer.RootElement.TryGetProperty("commission_amount", out _));
        using var purchase = JsonDocument.Parse(rest.Batches[1].Payloads.Single());
        Assert.Equal("250.50", purchase.RootElement.GetProperty("unit_cost").GetString());
        Assert.False(purchase.RootElement.TryGetProperty("synced_at", out _));
        Assert.False(purchase.RootElement.TryGetProperty("commission_amount", out _));
    }

    [Fact(DisplayName = "SYN-02: REST contract is POST on_conflict=id with ignore-duplicates and return=minimal")]
    public async Task SYN02_RestClient_UsesIdempotentPostContract()
    {
        var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        var client = new SalonRestClient(new Uri("http://unit.test/rest/v1/"), http);
        var session = new ActorSession(Guid.NewGuid(), "test-access-token");

        await client.PushInsertsAsync("customers", ["{\"id\":\"11111111-1111-1111-1111-111111111111\"}"], session, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("http://unit.test/rest/v1/customers?on_conflict=id", handler.Uri);
        Assert.Equal("Bearer", handler.AuthorizationScheme);
        Assert.Equal("test-access-token", handler.AuthorizationParameter);
        Assert.Contains("resolution=ignore-duplicates", handler.Prefer);
        Assert.Contains("return=minimal", handler.Prefer);
        using var body = JsonDocument.Parse(handler.Body);
        Assert.Equal(JsonValueKind.Array, body.RootElement.ValueKind);
        Assert.Single(body.RootElement.EnumerateArray());
        handler.StatusCode = HttpStatusCode.InternalServerError; handler.ResponseBody = "[]";
        var malformed = await Assert.ThrowsAsync<SalonRestException>(() => client.PushInsertsAsync("customers", ["{}"], session, CancellationToken.None));
        Assert.Equal(SyncFailureKind.Network, SyncFailureClassifier.Classify(malformed, "customers", false));
    }

    [Fact(DisplayName = "SYN-10: append-only money rows reject update and delete before any HTTP send")]
    public async Task SYN10_MoneyRows_AreInsertOnly()
    {
        var expected = new[]
        {
            "bill_items", "bill_payments", "bill_shares", "receivable_payments", "receivable_writeoffs", "expenses",
            "purchases", "purchase_items", "payable_payments", "stock_movements", "staff_advances",
            "till_entries", "attendance_logs",
        };
        Assert.Equal(expected.Order(StringComparer.Ordinal), OutboxTables.InsertOnly.Order(StringComparer.Ordinal));
        foreach (var table in expected)
        {
            Assert.Throws<ArgumentException>(() => OutboxMessage.Create(table, "update", Guid.NewGuid(), "{}", Guid.NewGuid()));
            Assert.Throws<ArgumentException>(() => OutboxMessage.Create(table, "delete", Guid.NewGuid(), "{}", Guid.NewGuid()));
        }

        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        OutboxMessage forged;
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            forged = new OutboxMessage(0, Guid.NewGuid(), "bill_payments", "update", Guid.NewGuid(), "{}", actor,
                null, "pending", 0, null, null, null, DateTimeOffset.UtcNow);
            context.Outbox.Add(forged);
            context.SaveChanges();
        }
        var rest = new RecordingRestClient();
        Assert.Equal(0, await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest).PushPendingAsync());
        Assert.Empty(rest.Batches);
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var dead = verify.Outbox.Single(row => row.Id == forged.Id);
        Assert.Equal("dead", dead.Status); Assert.Equal("validation", dead.ErrorClass);
        Assert.Contains("SYN-10", dead.ErrorMessage);
    }

    [Fact(DisplayName = "SYN-01/SEC-06: session, outbox and REST errors never render tokens, PINs, CNIC or phones")]
    public void SYN01_SEC06_SyncRenderings_ContainNoCredentialsOrPersonalData()
    {
        const string pinHash = "$2a$12$private-pin-hash";
        const string cnic = "3520212345671";
        const string phone = "03211234567";
        var session = new ActorSession(Guid.NewGuid(), "test-access-token");
        var message = OutboxMessage.Create("staff_private", "insert", Guid.NewGuid(),
            $"{{\"pin_hash\":\"{pinHash}\",\"cnic\":\"{cnic}\",\"emergency_contact\":\"{phone}\"}}", Guid.NewGuid());
        var error = new SalonRestException("customers", HttpStatusCode.BadRequest);

        foreach (var rendering in new[] { session.ToString(), message.ToString(), error.Message })
        {
            Assert.DoesNotContain("test-access-token", rendering, StringComparison.Ordinal);
            Assert.DoesNotContain(pinHash, rendering, StringComparison.Ordinal);
            Assert.DoesNotContain(cnic, rendering, StringComparison.Ordinal);
            Assert.DoesNotContain(phone, rendering, StringComparison.Ordinal);
        }
    }

    public void Dispose() => _host.Dispose();

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Uri { get; private set; }
        public string? AuthorizationScheme { get; private set; }
        public string? AuthorizationParameter { get; private set; }
        public string Prefer { get; private set; } = "";
        public string Body { get; private set; } = "";

        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.Created;
        public string ResponseBody { get; set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Uri = request.RequestUri!.AbsoluteUri;
            AuthorizationScheme = request.Headers.Authorization?.Scheme;
            AuthorizationParameter = request.Headers.Authorization?.Parameter;
            Prefer = string.Join(",", request.Headers.GetValues("Prefer"));
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(StatusCode) { Content = new StringContent(ResponseBody, Encoding.UTF8, "application/json") };
        }
    }
}

internal sealed class SyncTestHost : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosSyncTests", Guid.NewGuid().ToString("N"));

    public string DatabasePath(string name) => Path.Combine(_directory, name + ".db");
    public string KeyPath(string name) => Path.Combine(_directory, name + ".key");

    public LocalDatabase OpenInitialized(string name = "sync")
    {
        var db = LocalDatabase.Open(DatabasePath(name), KeyPath(name), new FakeKeyProtector());
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Database.EnsureCreated();
        return db;
    }

    public LocalDatabase Reopen(string name = "sync") =>
        LocalDatabase.Open(DatabasePath(name), KeyPath(name), new FakeKeyProtector());

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    internal sealed class FakeKeyProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
}

internal sealed class FakeActorSessions : ISyncDownSessionProvider
{
    private readonly Dictionary<Guid, ActorSession> _sessions = new();
    private Guid? _syncDown;

    public FakeActorSessions Add(Guid actor, string token = "fake-token")
    {
        _sessions[actor] = new ActorSession(actor, token);
        return this;
    }

    public FakeActorSessions UseSyncDown(Guid actor) { _syncDown = actor; return this; }
    public int SyncDownRequests { get; private set; }
    public ValueTask<ActorSession?> GetSyncDownSessionAsync(CancellationToken cancellationToken)
    {
        SyncDownRequests++;
        return ValueTask.FromResult(_syncDown is Guid id && _sessions.TryGetValue(id, out var session) ? session : null);
    }

    public int RefreshCount { get; private set; }
    public ActorSession? RefreshResult { get; set; }
    public Exception? RefreshError { get; set; }

    public ValueTask<ActorSession?> RefreshSessionAsync(Guid actorStaffId, CancellationToken cancellationToken)
    {
        RefreshCount++;
        if (RefreshError is not null) throw RefreshError;
        return ValueTask.FromResult(RefreshResult);
    }

    public int Lookups { get; private set; }
    public ValueTask<ActorSession?> GetSessionAsync(Guid actorStaffId, CancellationToken cancellationToken)
    {
        Lookups++;
        return ValueTask.FromResult(_sessions.TryGetValue(actorStaffId, out var session) ? session : null);
    }
}

internal sealed record RecordedBatch(string Table, IReadOnlyList<string> Payloads, ActorSession Session);

internal sealed class RecordingRestClient : ISalonRestClient
{
    public List<RecordedBatch> Batches { get; } = [];
    public List<(string Table, Guid Id, string Payload)> Updates { get; } = [];
    public List<(string Function, string Params, ActorSession Session)> RpcCalls { get; } = [];
    public Dictionary<(string Table, string Key, string Value), string> ConflictRows { get; } = [];
    public Dictionary<string, string> RowsById { get; } = [];
    public List<(string Table, string Key, string Value)> Fetches { get; } = [];

    public Func<RecordedBatch, Exception?>? Failure { get; set; }
    public Func<(string Table, Guid Id, string Payload), Exception?>? UpdateFailure { get; set; }
    public Func<(string Function, string Params), Exception?>? RpcFailure { get; set; }

    public Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken)
    {
        var batch = new RecordedBatch(table, payloads.ToArray(), session);
        Batches.Add(batch);
        if (Failure?.Invoke(batch) is { } error) throw error;
        return Task.CompletedTask;
    }

    public Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session, CancellationToken cancellationToken)
    {
        var update = (table, id, payload);
        Updates.Add(update);
        if (UpdateFailure?.Invoke(update) is { } error) throw error;
        return Task.CompletedTask;
    }

    public Task PushRpcAsync(string function, string paramsJson, ActorSession session, CancellationToken cancellationToken)
    {
        RpcCalls.Add((function, paramsJson, session));
        if (RpcFailure?.Invoke((function, paramsJson)) is { } error) throw error;
        return Task.CompletedTask;
    }

    public Task<string> FetchRowAsync(string table, Guid id, ActorSession session, CancellationToken cancellationToken)
    {
        if (!RowsById.TryGetValue(table + ":" + id, out var row)) throw new HttpRequestException("Missing fake server row.");
        return Task.FromResult(row);
    }

    public Task<string> FetchConflictRowAsync(string table, string businessKey, string value, ActorSession session, CancellationToken cancellationToken)
    {
        Fetches.Add((table, businessKey, value));
        if (!ConflictRows.TryGetValue((table, businessKey, value), out var row)) throw new HttpRequestException("Missing fake conflict row.");
        return Task.FromResult(row);
    }
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
