using System.Net;
using System.Net.Sockets;
using System.Text;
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
if (point == "till-adopt")
{
    db.Connection.CreateFunction("crash_here", () => { ChildSignal.Halt(point); return 0; });
    using var cmd = db.Connection.CreateCommand();
    cmd.CommandText = """
        create temp trigger crash after update on outbox when new.error_class='superseded'
        begin select crash_here(); end;
        """;
    cmd.ExecuteNonQuery();
}
using var proxy = point == "mid-send" ? new RequestObservedProxy(point) : null;
if (proxy is not null) _ = proxy.Run();
using var client = new HttpClient();
ISalonRestClient rest = new SalonRestClient(proxy?.Endpoint ?? new Uri("http://127.0.0.1:3001/"), client);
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

sealed class RequestObservedProxy(string point) : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public Uri Endpoint { get; private set; } = null!;
    public async Task Run()
    {
        _listener.Start(); Endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
        using var incoming = await _listener.AcceptTcpClientAsync(); using var outgoing = new TcpClient();
        await outgoing.ConnectAsync(IPAddress.Loopback, 3001); await using var input = incoming.GetStream(); await using var output = outgoing.GetStream();
        using var request = new MemoryStream(); var buffer = new byte[8192]; var headerEnd = -1; var bodyLength = 0;
        while (headerEnd < 0 || request.Length < headerEnd + bodyLength)
        {
            var read = await input.ReadAsync(buffer); if (read == 0) throw new EndOfStreamException("Client closed before its request completed.");
            request.Write(buffer, 0, read);
            if (headerEnd < 0)
            {
                var text = Encoding.ASCII.GetString(request.GetBuffer(), 0, (int)request.Length); var marker = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (marker >= 0)
                {
                    headerEnd = marker + 4;
                    var header = text.Split("\r\n").Single(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    bodyLength = int.Parse(header["Content-Length:".Length..]);
                }
            }
        }
        request.Position = 0; await request.CopyToAsync(output); await output.FlushAsync();
        ChildSignal.Halt(point); // full request reached the real harness; response is still in flight
    }
    public void Dispose() => _listener.Stop();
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
    public Task PushRpcAsync(string function, string paramsJson, ActorSession session, CancellationToken cancellationToken) => inner.PushRpcAsync(function, paramsJson, session, cancellationToken);
    public Task<string> FetchRowAsync(string table, Guid id, ActorSession session, CancellationToken cancellationToken) => inner.FetchRowAsync(table, id, session, cancellationToken);
    public Task<string> FetchConflictRowAsync(string table, string key, string value, ActorSession session, CancellationToken cancellationToken) => inner.FetchConflictRowAsync(table, key, value, session, cancellationToken);
}
