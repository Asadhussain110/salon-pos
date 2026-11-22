namespace Salon.Sync;

public sealed record PullPageRequest(
    string Table, string? CursorColumn, DateTimeOffset? Since, string? AfterCursor, string? AfterKey,
    IReadOnlyList<string> KeyColumns, int Limit = 1000);

public interface ISalonPullClient
{
    Task<IReadOnlyList<string>> PullPageAsync(PullPageRequest request, ActorSession session, CancellationToken cancellationToken);
}

public sealed record PullResult(int Applied, int Pages);
public sealed record PullOverwrite(string Table, string RecordKey, DateTimeOffset ServerUpdatedAt)
{
    public override string ToString() => $"Pull overwrite {{ Table = {Table}, RecordKey = {RecordKey}, ServerUpdatedAt = {ServerUpdatedAt:O} }}";
}
