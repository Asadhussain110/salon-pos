using System.Text.Json;
using Microsoft.Data.Sqlite;
using Salon.Data;

namespace Salon.Sync;

/// <summary>SYN-07/D14 device sync report: counts only, in the exact /sql/02 device_sync_status columns.</summary>
public sealed record DeviceSyncStatusPayload(
    Guid DeviceId, int PendingSyncCount, DateTimeOffset? LastSyncAt, int? ClockDriftSeconds, string AppVersion);
public sealed record SyncQueueCounts(int PendingCount, int DeadCount, int ErrorCount24h)
{
    public int UnsentCount => PendingCount + DeadCount;
}

public interface IDeviceSyncStatusReporter
{
    Task ReportDeviceSyncStatusAsync(DeviceSyncStatusPayload status, ActorSession session, CancellationToken cancellationToken);
}

/// <summary>Worker-lifetime successful activity shared with the heartbeat composition.</summary>
public sealed record SyncActivitySnapshot(DateTimeOffset? LastSuccessfulPushAt, DateTimeOffset? LastSuccessfulPullAt);
public sealed class SyncActivity
{
    private readonly object _sync = new();
    private DateTimeOffset? _push, _pull;
    public DateTimeOffset? LastSuccessfulPushAt { get { lock (_sync) return _push; } }
    public DateTimeOffset? LastSuccessfulPullAt { get { lock (_sync) return _pull; } }
    public SyncActivitySnapshot Snapshot() { lock (_sync) return new SyncActivitySnapshot(_push, _pull); }
    internal void NotePush(DateTimeOffset at) { lock (_sync) _push = at; }
    internal void NotePull(DateTimeOffset at) { lock (_sync) _pull = at; }
}
public static class SyncErrorEvents
{
    public static void Record(LocalDatabase database, DateTimeOffset occurredAt, SqliteTransaction? transaction = null)
    {
        using var command = database.Connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "insert into sync_error_events(occurred_at) values($at);";
        command.Parameters.AddWithValue("$at", occurredAt);
        command.ExecuteNonQuery();
    }
}

public static class DeviceSyncStatus
{
    public static SyncQueueCounts ReadCounts(LocalDatabase database, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(database);
        using var command = database.Connection.CreateCommand();
        command.CommandText = """
            select coalesce(sum(status in ('pending','inflight')),0),
                   coalesce(sum(status='dead'),0),
                   (select count(*) from sync_error_events where julianday(occurred_at)>=julianday($cutoff))
            from outbox;
            """;
        command.Parameters.AddWithValue("$cutoff", now.AddDays(-1));
        using var reader = command.ExecuteReader();
        reader.Read(); return new SyncQueueCounts(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    /// <summary>
    /// <c>pending_sync_count</c> counts every unsent outbox row (pending, inflight and dead: none of
    /// them is on the server yet); <c>last_sync_at</c> is the latest successful push or pull, supplied
    /// by the caller. No business content, no phone numbers, no CNIC ever leave this payload.
    /// </summary>
    public static DeviceSyncStatusPayload Build(LocalDatabase database, Guid deviceId, TimeSpan? drift,
        string appVersion, DateTimeOffset? lastSuccessfulPushAt, DateTimeOffset? lastSuccessfulPullAt)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (deviceId == Guid.Empty) throw new ArgumentException("Device id is required.", nameof(deviceId));
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);
        using var command = database.Connection.CreateCommand();
        command.CommandText = "select count(*) from outbox where status in ('pending','inflight','dead');";
        var pending = Convert.ToInt32(command.ExecuteScalar() ?? 0L);
        DateTimeOffset? last = lastSuccessfulPushAt is { } push && lastSuccessfulPullAt is { } pull
            ? (push >= pull ? push : pull)
            : lastSuccessfulPushAt ?? lastSuccessfulPullAt;
        return new DeviceSyncStatusPayload(deviceId, pending, last,
            drift is null ? null : (int)Math.Round(drift.Value.TotalSeconds, MidpointRounding.AwayFromZero), appVersion);
    }

    public static string Serialize(DeviceSyncStatusPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["device_id"] = payload.DeviceId,
            ["pending_sync_count"] = payload.PendingSyncCount,
            ["last_sync_at"] = payload.LastSyncAt,
            ["clock_drift_seconds"] = payload.ClockDriftSeconds,
            ["app_version"] = payload.AppVersion,
        });
    }
}
