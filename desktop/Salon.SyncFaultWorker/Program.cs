using Salon.Data;
using Salon.Sync;

if (args.Length != 5) return 2;
var point = args[0];
using var db = LocalDatabase.Open(args[1], args[2], new XorProtector());
var actor = Guid.Parse(args[3]);
var sessions = new ChildSessions(new ActorSession(actor, args[4]));
if (point == "business-outbox")
{
    using var write = LocalWriteSession.Begin(db, actor);
    write.Fault = _ => ChildSignal.Halt(point);
    var id = Guid.NewGuid();
    write.Add(new ServiceCategory(id, "External kill", 0, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
        "service_categories", "insert", id);
    write.Commit();
    return 3;
}
if (point == "pull-mid-page")
{
    using var http = new HttpClient();
    var rows = 0;
    var pull = new PullWorker(db, sessions, new SalonRestClient(new Uri("http://127.0.0.1:3001/"), http))
    {
        Fault = step =>
        {
            if (step == "row:bill_items:synced_at" && ++rows == 2) ChildSignal.Halt(point);
        },
    };
    await pull.PullAsync();
    return 4;
}
using var client = point == "mid-send" ? new HttpClient(new MidSendHandler(point)) : new HttpClient();
ISalonRestClient rest = new SalonRestClient(new Uri("http://127.0.0.1:3001/"), client);
if (point is "before-send" or "after-send") rest = new BoundaryClient(rest, point);
await new OutboxPushWorker(db, sessions, rest).PushPendingAsync();
return 5;

static class ChildSignal
{
    public static void Halt(string point)
    {
        Console.WriteLine("READY:" + point);
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    }
}

sealed class XorProtector : ILocalKeyProtector
{
    public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
    public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
}

sealed class ChildSessions(ActorSession session) : ISyncDownSessionProvider
{
    public ValueTask<ActorSession?> GetSessionAsync(Guid actor, CancellationToken cancellationToken) =>
        ValueTask.FromResult<ActorSession?>(actor == session.ActorStaffId ? session : null);
    public ValueTask<ActorSession?> GetSyncDownSessionAsync(CancellationToken cancellationToken) => ValueTask.FromResult<ActorSession?>(session);
    public ValueTask<ActorSession?> RefreshSessionAsync(Guid actor, CancellationToken cancellationToken) => ValueTask.FromResult<ActorSession?>(null);
}

sealed class MidSendHandler(string point) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        InnerHandler ??= new HttpClientHandler();
        var pending = base.SendAsync(request, cancellationToken);
        ChildSignal.Halt(point);
        return await pending;
    }
}

sealed class BoundaryClient(ISalonRestClient inner, string point) : ISalonRestClient
{
    public async Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken)
    {
        if (point == "before-send") ChildSignal.Halt(point);
        await inner.PushInsertsAsync(table, payloads, session, cancellationToken);
        if (point == "after-send") ChildSignal.Halt(point);
    }
    public Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session, CancellationToken cancellationToken) => inner.PushUpdateAsync(table, id, payload, session, cancellationToken);
    public Task<string> FetchRowAsync(string table, Guid id, ActorSession session, CancellationToken cancellationToken) => inner.FetchRowAsync(table, id, session, cancellationToken);
    public Task<string> FetchConflictRowAsync(string table, string key, string value, ActorSession session, CancellationToken cancellationToken) => inner.FetchConflictRowAsync(table, key, value, session, cancellationToken);
}
