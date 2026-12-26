using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Sync;

internal static class TillAdoption
{
    public static async Task Recover(LocalDatabase store, ISalonRestClient rest, OutboxMessage open,
        ActorSession actor, CancellationToken token)
    {
        using var db = new SalonDbContext(store.CreateContextOptions<SalonDbContext>());
        var lost = db.TillSessions.AsNoTracking().Single(x => x.Id == open.RecordId);
        using var doc = JsonDocument.Parse(await rest.FetchConflictRowAsync("till_sessions", "branch_id",
            lost.BranchId.ToString(), actor, token));
        var winner = doc.RootElement;
        var id = winner.GetProperty("id").GetGuid();
        var start = winner.GetProperty("opened_at").GetDateTimeOffset();
        var closed = winner.GetProperty("closed_at");
        if (winner.GetProperty("branch_id").GetGuid() != lost.BranchId || id == lost.Id ||
            closed.ValueKind != JsonValueKind.Null && closed.GetDateTimeOffset() <= lost.OpenedAt)
            throw new HttpRequestException("Refresh the competing till session.");

        // The first push can precede the first directory pull. Never overwrite a local parent.
        var device = winner.GetProperty("device_id").GetGuid();
        var parents = new List<(Type Type, Guid Id, JsonElement Row)>();
        async Task Fetch<T>(string table, Guid key) where T : class
        {
            if (db.Find<T>(key) == null)
                parents.Add((typeof(T), key, JsonSerializer.Deserialize<JsonElement>(
                    await rest.FetchRowAsync(table, key, actor, token))));
        }
        await Fetch<Device>("devices", device);
        foreach (var key in new[] { "opened_by", "closed_by", "approved_by" }
            .Select(k => winner.GetProperty(k)).Where(v => v.ValueKind != JsonValueKind.Null).Select(v => v.GetGuid()).Distinct())
            await Fetch<Staff>("staff", key);

        token.ThrowIfCancellationRequested();
        using var tx = store.BeginPullTransaction();
        db.Database.UseTransaction(tx.Transaction);
        foreach (var parent in parents)
            if (db.Find(parent.Type, parent.Id) == null)
                PullWorker.Upsert(db.Model.FindEntityType(parent.Type)!, parent.Row, tx.Transaction);
        if (!db.Outbox.Any(x => x.RecordId == id && x.Table == "till_sessions" && x.Status != "done"))
            PullWorker.Upsert(db.Model.FindEntityType(typeof(TillSession))!, winner, tx.Transaction);

        // F2/F3 link by branch and time, never by a session_id in the payload.
        foreach (var child in db.Outbox.Where(x => x.DependsOn == open.Id && x.Table == "till_entries" &&
                     x.Status == "pending").ToArray())
        {
            var entry = db.TillEntries.Single(e => e.Id == child.RecordId);
            if (entry.CreatedAt >= start)
                db.Entry(child).Property(x => x.DependsOn).CurrentValue = null;
            else
            {
                // BIL-19: keep the original unsent row and envelope. Post exactly one correction.
                var replacement = entry with { Id = UuidV7.NewGuid(), CreatedAt = start };
                var body = JsonNode.Parse(child.Payload)!;
                body["id"] = replacement.Id;
                body["created_at"] = start;
                db.TillEntries.Add(replacement);
                db.Outbox.Add(OutboxMessage.Create("till_entries", "insert", replacement.Id,
                    body.ToJsonString(), child.ActorStaffId));
                db.Entry(child).CurrentValues.SetValues(child with { Status = "done", ErrorClass = "superseded",
                    ErrorMessage = replacement.Id.ToString() });
            }
        }
        db.SaveChanges();
        // Never apply a losing offline count/approval to someone else's session.
        db.Outbox.Where(x => x.Table == "till_sessions" && x.RecordId == lost.Id &&
            (x.Seq == open.Seq || x.Status == "pending")).ExecuteUpdate(s => s.SetProperty(x => x.Status, "done")
            .SetProperty(x => x.ErrorClass, "superseded").SetProperty(x => x.ErrorMessage, id.ToString()));
        tx.Commit();
    }
}
