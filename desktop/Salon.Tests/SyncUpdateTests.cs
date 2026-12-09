using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

/// <summary>SYN-07/SYN-02/SYN-04/SYN-10: 3.5 PATCH update rules, clock drift and device sync status.</summary>
public sealed class SyncUpdateTests : IDisposable
{
    private readonly SyncTestHost _host = new();
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact(DisplayName = "SYN-10: only D4-updatable tables may push updates and money updates are void/close/approve shaped")]
    public void SYN10_UpdateGuard_RejectsNonUpdatableAndMoneyShapedUpdates()
    {
        foreach (var table in new[] { "customers", "products", "services", "branches", "staff", "devices", "bills", "till_sessions" })
            Assert.True(OutboxUpdates.IsUpdatable(table), table);
        foreach (var table in new[] { "bill_items", "bill_payments", "expenses", "purchases", "till_entries", "app_state", "journal_entries", "outbox" })
            Assert.False(OutboxUpdates.IsUpdatable(table), table);

        // A bills update that is not a void-with-reason is rejected before any HTTP call.
        Assert.Throws<InvalidOperationException>(() => OutboxUpdates.Sanitize("bills", "{\"status\":\"void\",\"total\":999}"));
        // A bills update without a reason is rejected (the server requires one).
        Assert.Throws<InvalidOperationException>(() => OutboxUpdates.Sanitize("bills", "{\"status\":\"void\"}"));
        // A bills update that is not a void is rejected (money rows are only voided, never edited).
        Assert.Throws<InvalidOperationException>(() => OutboxUpdates.Sanitize("bills", "{\"status\":\"completed\",\"void_reason\":\"x\"}"));
        // A till-session update that carries only non-updatable columns is rejected.
        Assert.Throws<InvalidOperationException>(() => OutboxUpdates.Sanitize("till_sessions", "{\"branch_id\":\"" + Guid.NewGuid() + "\"}"));
        // A non-updatable table is rejected even before the payload is inspected.
        Assert.Throws<InvalidOperationException>(() => OutboxUpdates.Sanitize("app_state", "{\"salon_name\":\"x\"}"));
    }

    [Fact(DisplayName = "SYN-10: update payloads keep only allowed keys and strip server-set columns")]
    public void SYN10_UpdateSanitize_KeepsOnlyAllowedKeysAndStripsServerSet()
    {
        var sanitized = JsonDocument.Parse(OutboxUpdates.Sanitize("bills",
            "{\"id\":\"" + Guid.NewGuid() + "\",\"bill_no\":\"D1-000001\",\"total\":\"100.00\",\"status\":\"void\"," +
            "\"void_reason\":\"  wrong bill  \",\"voided_at\":\"2026-11-23T12:00:00Z\",\"voided_by\":null,\"synced_at\":\"2026-11-23T12:00:00Z\"}"));
        Assert.Equal(new[] { "status", "void_reason", "voided_at", "voided_by" }.Order(StringComparer.Ordinal),
            sanitized.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("void", sanitized.RootElement.GetProperty("status").GetString());
        Assert.Equal("  wrong bill  ", sanitized.RootElement.GetProperty("void_reason").GetString());
        Assert.DoesNotContain("total", sanitized.RootElement.EnumerateObject().Select(property => property.Name));

        var session = JsonDocument.Parse(OutboxUpdates.Sanitize("till_sessions",
            "{\"id\":\"" + Guid.NewGuid() + "\",\"branch_id\":\"" + Guid.NewGuid() + "\",\"opening_cash\":\"1000.00\"," +
            "\"closed_at\":\"2026-11-23T13:00:00Z\",\"closed_by\":null,\"closing_cash_counted\":\"900.00\"," +
            "\"closing_denominations\":null,\"approved_by\":null,\"approved_at\":null,\"note\":\"counted\",\"updated_at\":\"2026-11-23T12:00:00Z\"}"));
        Assert.Equal(new[] { "closed_at", "closed_by", "closing_cash_counted", "closing_denominations", "approved_by", "approved_at", "note" }
            .Order(StringComparer.Ordinal), session.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));

        var customer = JsonDocument.Parse(OutboxUpdates.Sanitize("customers",
            "{\"id\":\"" + Guid.NewGuid() + "\",\"phone\":\"03211234567\",\"full_name\":\"Edited Name\",\"credit_allowed\":true," +
            "\"synced_at\":\"2026-11-23T12:00:00Z\",\"updated_at\":\"2026-11-23T12:00:00Z\"}"));
        Assert.Equal(new[] { "phone", "full_name", "credit_allowed" }.Order(StringComparer.Ordinal),
            customer.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "SYN-04: updates are PATCHed by id in seq order after their dependencies")]
    public async Task SYN04_Updates_ArePatchByIdInSeqOrderAfterDependencies()
    {
        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var rest = new RecordingRestClient(); var activity = new SyncActivity();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            var insert = OutboxMessage.Create("customers", "insert", customerId,
                "{\"phone\":\"03211234567\",\"full_name\":\"First\",\"created_by\":null}", actor);
            context.Outbox.AddRange(insert,
                OutboxMessage.Create("customers", "update", customerId,
                    "{\"full_name\":\"Second\"}", actor, insert.Id),
                OutboxMessage.Create("customers", "update", customerId,
                    "{\"full_name\":\"Third\"}", actor, insert.Id));
            context.SaveChanges();
        }
        var sent = await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, new FixedTimeProvider(Now), activity: activity).PushPendingAsync();
        Assert.Equal(Now, activity.LastSuccessfulPushAt);
        Assert.Equal(3, sent);
        Assert.Single(rest.Batches); // the insert is still a POST batch
        Assert.Equal(2, rest.Updates.Count);
        Assert.All(rest.Updates, update => Assert.Equal("customers", update.Table));
        Assert.All(rest.Updates, update => Assert.Equal(customerId, update.Id));
        Assert.Equal("Second", JsonDocument.Parse(rest.Updates[0].Payload).RootElement.GetProperty("full_name").GetString());
        Assert.Equal("Third", JsonDocument.Parse(rest.Updates[1].Payload).RootElement.GetProperty("full_name").GetString());
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.All(verify.Outbox.AsNoTracking().ToList(), row => Assert.Equal("done", row.Status));

        // A dependency that is not done yet holds the update back (same rule as inserts).
        rest.Updates.Clear(); rest.Batches.Clear();
        var parentId = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            var parent = OutboxMessage.Create("customers", "insert", parentId, "{\"full_name\":\"Parent\"}", actor);
            context.Outbox.AddRange(parent,
                OutboxMessage.Create("customers", "update", parentId, "{\"full_name\":\"Held\"}", actor, parent.Id));
            context.SaveChanges();
        }
        var time = new FixedTimeProvider(Now);
        var failedActivity = new SyncActivity();
        rest.Failure = _ => new SalonRestException("customers", HttpStatusCode.ServiceUnavailable);
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, time, activity: failedActivity).PushPendingAsync();
        Assert.Null(failedActivity.LastSuccessfulPushAt); // a wholly failed round is not a successful push
        Assert.Empty(rest.Updates); // the parent insert failed; its update must not be PATCHed
        rest.Failure = null;
        time.Now = Now.AddMinutes(1); // advance past the network backoff window
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, time, activity: failedActivity).PushPendingAsync();
        Assert.Equal(Now.AddMinutes(1), failedActivity.LastSuccessfulPushAt);
        Assert.Equal("Held", JsonDocument.Parse(rest.Updates[0].Payload).RootElement.GetProperty("full_name").GetString());
    }

    [Fact(DisplayName = "SYN-02: a void that finds the bill already void is success only with the same reason")]
    public async Task SYN02_Void_AlreadyVoidSameReasonIsDone_DifferentReasonDies()
    {
        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        var billId = Guid.NewGuid();
        var rest = new RecordingRestClient();
        rest.UpdateFailure = _ => new SalonRestException("bills", HttpStatusCode.BadRequest, "P0001", "a void bill cannot be changed");
        rest.RowsById["bills:" + billId] = "{\"id\":\"" + billId + "\",\"status\":\"void\",\"void_reason\":\"wrong bill\"}";
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Outbox.Add(OutboxMessage.Create("bills", "update", billId,
                "{\"status\":\"void\",\"void_reason\":\"wrong bill\"}", actor));
            context.SaveChanges();
        }
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, new FixedTimeProvider(Now)).PushPendingAsync();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            var row = context.Outbox.AsNoTracking().Single();
            Assert.Equal("done", row.Status); // same reason: idempotent success, no new classification rule
            Assert.Single(rest.Updates);
        }

        OutboxMessage conflicting;
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            conflicting = OutboxMessage.Create("bills", "update", billId,
                "{\"status\":\"void\",\"void_reason\":\"other reason\"}", actor);
            context.Outbox.Add(conflicting);
            context.SaveChanges();
        }
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, new FixedTimeProvider(Now)).PushPendingAsync();
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var dead = verify.Outbox.AsNoTracking().Single(row => row.Id == conflicting.Id);
        Assert.Equal("dead", dead.Status);
        Assert.Equal("validation", dead.ErrorClass);
        Assert.Contains("a void bill cannot be changed", dead.ErrorMessage);
    }

    [Fact(DisplayName = "SYN-07: drift is server minus local corrected by half the round trip; bad headers are ignored")]
    public void SYN07_ClockDrift_HalfRttCorrection_MalformedAndMissingIgnored()
    {
        var sent = new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
        var received = sent.AddSeconds(10);
        // Server clock 5 minutes ahead: Date 12:05:05 measured at the midpoint 12:00:05.
        var drift = ClockDrift.FromHttpDate("Mon, 23 Nov 2026 12:05:05 GMT", sent, received);
        Assert.Equal(TimeSpan.FromMinutes(5), drift);
        // Server clock 2 minutes behind: Date 11:58:25 measured at the midpoint.
        Assert.Equal(TimeSpan.FromMinutes(-2) + TimeSpan.FromSeconds(20),
            ClockDrift.FromHttpDate("Mon, 23 Nov 2026 11:58:25 GMT", sent, received));
        // Missing or malformed header: no crash, no drift update.
        Assert.Null(ClockDrift.FromHttpDate(null, sent, received));
        Assert.Null(ClockDrift.FromHttpDate("", sent, received));
        Assert.Null(ClockDrift.FromHttpDate("not a date header", sent, received));
        Assert.Null(ClockDrift.FromHttpDate("Mon, 23 Nov 2026", sent, received));

        // The measured drift feeds the existing D2 license rules: banner over 2 minutes, manager ack over 30.
        var threeMinutes = ClockDrift.FromHttpDate("Mon, 23 Nov 2026 12:03:05 GMT", sent, received)!.Value;
        var banner = Salon.Core.LicenseStateMachine.EvaluateClockDrift(threeMinutes, "2026-11-23", null);
        Assert.True(banner.ClockDriftBanner);
        Assert.False(banner.ManagerDriftAcknowledgementRequired);
        var fortyMinutes = ClockDrift.FromHttpDate("Mon, 23 Nov 2026 12:40:05 GMT", sent, received)!.Value;
        var ack = Salon.Core.LicenseStateMachine.EvaluateClockDrift(fortyMinutes, "2026-11-23", null);
        Assert.True(ack.ClockDriftBanner);
        Assert.True(ack.ManagerDriftAcknowledgementRequired);
        var acknowledged = Salon.Core.LicenseStateMachine.EvaluateClockDrift(fortyMinutes, "2026-11-23", "2026-11-23");
        Assert.False(acknowledged.ManagerDriftAcknowledgementRequired);
        var oneMinute = ClockDrift.FromHttpDate("Mon, 23 Nov 2026 12:01:05 GMT", sent, received)!.Value;
        Assert.False(Salon.Core.LicenseStateMachine.EvaluateClockDrift(oneMinute, "2026-11-23", null).ClockDriftBanner);
    }

    [Fact(DisplayName = "SYN-07: drift is measured from a real HTTP Date header with an injectable clock")]
    public async Task SYN07_MeasureDrift_UsesDateHeaderWithInjectableClock()
    {
        var time = new FixedTimeProvider(Now);
        var serverDate = Now.AddMinutes(3);
        using var withDate = new HttpClient(new DateHeaderHandler(serverDate));
        var client = new SalonRestClient(new Uri("http://127.0.0.1:3001/"), withDate, time);
        Assert.Equal(TimeSpan.FromMinutes(3), await client.MeasureDriftAsync(CancellationToken.None));

        using var withoutDate = new HttpClient(new DateHeaderHandler(null));
        var noHeader = new SalonRestClient(new Uri("http://127.0.0.1:3001/"), withoutDate, time);
        Assert.Null(await noHeader.MeasureDriftAsync(CancellationToken.None));
    }

    [Fact(DisplayName = "SYN-07: device_sync_status payload reports counts only in the real /sql/02 columns")]
    public void SYN07_DeviceSyncStatus_PayloadIsCountsOnly()
    {
        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Outbox.AddRange(
                OutboxMessage.Create("customers", "insert", Guid.NewGuid(), "{}", actor),
                OutboxMessage.Create("products", "insert", Guid.NewGuid(), "{}", actor),
                OutboxMessage.Create("services", "insert", Guid.NewGuid(), "{}", actor));
            context.SaveChanges();
            context.Outbox.ExecuteUpdate(row => row.SetProperty(message => message.Status, "dead"));
        }
        var lastPush = Now.AddMinutes(-5);
        var lastPull = Now.AddMinutes(-2);
        var report = DeviceSyncStatus.Build(db, Guid.NewGuid(), TimeSpan.FromSeconds(90), "1.0.3-test", lastPush, lastPull);
        Assert.Equal(3, report.PendingSyncCount); // pending, inflight and dead rows are all unsent
        Assert.Equal(lastPull, report.LastSyncAt);
        Assert.Equal(90, report.ClockDriftSeconds);
        Assert.Equal("1.0.3-test", report.AppVersion);

        var payload = JsonDocument.Parse(DeviceSyncStatus.Serialize(report));
        Assert.Equal(new[] { "device_id", "pending_sync_count", "last_sync_at", "clock_drift_seconds", "app_version" }
            .Order(StringComparer.Ordinal), payload.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(3, payload.RootElement.GetProperty("pending_sync_count").GetInt32());
        Assert.Equal(90, payload.RootElement.GetProperty("clock_drift_seconds").GetInt32());
        var serialized = DeviceSyncStatus.Serialize(report);
        Assert.DoesNotContain("phone", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cnic", serialized, StringComparison.OrdinalIgnoreCase);

        var noDrift = DeviceSyncStatus.Build(db, Guid.NewGuid(), null, "1.0.3-test", null, null);
        Assert.Null(noDrift.ClockDriftSeconds);
        Assert.Null(noDrift.LastSyncAt);
        var nullPayload = JsonDocument.Parse(DeviceSyncStatus.Serialize(noDrift));
        Assert.Equal(JsonValueKind.Null, nullPayload.RootElement.GetProperty("clock_drift_seconds").ValueKind);
    }

    public void Dispose() => _host.Dispose();

    private sealed class DateHeaderHandler(DateTimeOffset? date) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (date is { } value) response.Headers.Date = value;
            return Task.FromResult(response);
        }
    }
}
