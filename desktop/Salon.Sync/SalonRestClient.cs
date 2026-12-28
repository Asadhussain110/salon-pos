using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Salon.Data;

namespace Salon.Sync;

public interface ISalonRestClient
{
    Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken);
    Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session, CancellationToken cancellationToken);
    Task PushRpcAsync(string function, string paramsJson, ActorSession session, CancellationToken cancellationToken);
    Task<string> FetchRowAsync(string table, Guid id, ActorSession session, CancellationToken cancellationToken);
    Task<string> FetchConflictRowAsync(string table, string businessKey, string value, ActorSession session, CancellationToken cancellationToken);
}

public sealed class SalonRestException : Exception
{
    internal static string SafeDetail(string table, string? message) =>
        table is "salary_payments" or "staff_pay" or "staff_advances"
            ? "Staff payment request failed." : SyncErrorText.Redact(message);

    public SalonRestException(string table, HttpStatusCode statusCode, string? postgresCode = null, string? serverMessage = null, bool licenseLocked = false, string operation = "Push to")
        : base($"{operation} {table} failed with HTTP {(int)statusCode} ({statusCode}): {SafeDetail(table, serverMessage)}")
    {
        Table = table;
        StatusCode = statusCode;
        PostgresCode = postgresCode;
        LicenseLocked = licenseLocked;
        SafeMessage = SafeDetail(table, serverMessage ?? $"HTTP {(int)statusCode} {statusCode}");
    }

    public string Table { get; }
    public HttpStatusCode StatusCode { get; }
    public string? PostgresCode { get; }
    public bool LicenseLocked { get; }
    public string SafeMessage { get; }
}

public sealed record PcSync(string Prefix, int? Pending);

/// <summary>D4 insert push. The base URI normally ends in /rest/v1/; the local harness uses its root.</summary>
public sealed class SalonRestClient : ISalonRestClient, ISalonPullClient, IDeviceSyncStatusReporter
{
    private readonly Uri _restBaseUri;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly string? _anonKey;

    public SalonRestClient(Uri restBaseUri, HttpClient? httpClient = null, TimeProvider? timeProvider = null, string? anonKey = null)
    {
        ArgumentNullException.ThrowIfNull(restBaseUri);
        if (!restBaseUri.IsAbsoluteUri) throw new ArgumentException("REST base URI must be absolute.", nameof(restBaseUri));
        _restBaseUri = restBaseUri.AbsoluteUri.EndsWith('/') ? restBaseUri : new Uri(restBaseUri.AbsoluteUri + "/");
        _http = httpClient ?? new HttpClient();
        _time = timeProvider ?? TimeProvider.System;
        _anonKey = anonKey;
    }

    public async Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(payloads);
        ArgumentNullException.ThrowIfNull(session);
        if (payloads.Count is < 1 or > 50) throw new ArgumentException("An insert batch must contain 1..50 rows.", nameof(payloads));
        var body = "[" + string.Join(",", payloads.Select(payload => OutboxPushPayload.Sanitize(table, payload))) + "]";
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_restBaseUri, table + "?on_conflict=id"));
        Authorize(request, session);
        request.Headers.TryAddWithoutValidation("Prefer", "resolution=ignore-duplicates,return=minimal");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string? code = null, message = null;
            try
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (json.RootElement.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String) code = codeElement.GetString();
                    if (json.RootElement.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String) message = messageElement.GetString();
                }
            }
            catch (JsonException) { }
            throw new SalonRestException(table, response.StatusCode, code, message,
                response.StatusCode == HttpStatusCode.Forbidden && await IsLicenseLockedAsync(session, cancellationToken));
        }
    }

    /// <summary>STF-05: one actor-JWT RPC call; the params object is the entire body, never batched.</summary>
    public async Task PushRpcAsync(string function, string paramsJson, ActorSession session, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(function);
        ArgumentException.ThrowIfNullOrWhiteSpace(paramsJson);
        ArgumentNullException.ThrowIfNull(session);
        if (JsonNode.Parse(paramsJson) is not JsonObject parameters)
            throw new ArgumentException("RPC params must be a JSON object.", nameof(paramsJson));
        var exactPin = parameters["p_pin"]?.GetValue<string>();
        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(_restBaseUri, "rpc/" + Uri.EscapeDataString(function)));
        Authorize(request, session);
        request.Headers.TryAddWithoutValidation("Prefer", "return=minimal");
        request.Content = new StringContent(parameters.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await ErrorAsync(StaffPinRpc.Table, response, session, cancellationToken,
                "RPC " + function, exactPin);
    }

    public async Task<string> FetchConflictRowAsync(string table, string businessKey, string value, ActorSession session, CancellationToken cancellationToken)
    {
        var till = table == "till_sessions" && businessKey == "branch_id";
        var limit = till ? "order=opened_at.desc&limit=1" : "limit=2";
        if (!till && ConflictIdRemapper.BusinessKey(table) != businessKey) throw new ArgumentException("Invalid conflict business key.", nameof(businessKey));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(_restBaseUri, $"{table}?{businessKey}=eq.{Uri.EscapeDataString(value)}&{limit}"));
        Authorize(request, session);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string? code = null, message = null;
            try
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (json.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
                    if (json.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString();
                }
            }
            catch (JsonException) { }
            throw new SalonRestException(table, response.StatusCode, code, message, operation: "Conflict lookup in");
        }
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (json.RootElement.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Conflict lookup response was not an array.");
            var rows = json.RootElement.EnumerateArray().ToArray();
            if (rows.Length != 1) throw new HttpRequestException("Conflict lookup did not return exactly one row.");
            return rows[0].GetRawText();
        }
        catch (JsonException error) { throw new HttpRequestException("Conflict lookup response was malformed JSON.", error); }
    }

    /// <summary>D4: update operations are PATCH by id. Idempotency rules live in the caller (void/till close).</summary>
    public async Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        if (id == Guid.Empty) throw new ArgumentException("Update id is required.", nameof(id));
        ArgumentNullException.ThrowIfNull(session);
        var guard = table == "till_sessions" ? TillPatch.Guard(payload) : "";
        // ADR-002: reconnect and refresh with the closing actor before sending the physical count.
        if (table == "till_sessions" && JsonNode.Parse(payload)!["closed_at"] != null)
            await TillExpectedAsync(id, session, cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Patch, new Uri(_restBaseUri, $"{table}?id=eq.{id}{guard}"));
        Authorize(request, session);
        request.Headers.TryAddWithoutValidation("Prefer", guard == "" ? "return=minimal" : "return=representation");
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await ErrorAsync(table, response, session, cancellationToken, "Update to");
        if (guard == "") return;
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (body.RootElement.ValueKind != JsonValueKind.Array || body.RootElement.GetArrayLength() > 1)
                throw new HttpRequestException("Unexpected till update response.");
            if (body.RootElement.GetArrayLength() == 0)
            {
                using var retry = new HttpRequestMessage(HttpMethod.Get,
                    new Uri(_restBaseUri, $"till_sessions?id=eq.{id}{TillPatch.ReplayTime(payload)}"));
                Authorize(retry, session);
                using var check = await _http.SendAsync(retry, cancellationToken);
                if (!check.IsSuccessStatusCode)
                    throw await ErrorAsync(table, check, session, cancellationToken, "Fetch from");
                TillPatch.CheckReplay(payload, await check.Content.ReadAsStringAsync(cancellationToken));
            }
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
        {
            throw new HttpRequestException("Invalid till update response.", error);
        }
    }

    /// <summary>Fetches exactly one server row by primary key (void idempotency comparison). No network I/O inside local transactions.</summary>
    public async Task<string> FetchRowAsync(string table, Guid id, ActorSession session, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        if (id == Guid.Empty) throw new ArgumentException("Row id is required.", nameof(id));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_restBaseUri, $"{table}?id=eq.{id}&limit=2"));
        Authorize(request, session);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await ErrorAsync(table, response, session, cancellationToken, "Fetch from");
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (json.RootElement.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Row fetch response was not an array.");
            var rows = json.RootElement.EnumerateArray().ToArray();
            if (rows.Length != 1) throw new HttpRequestException("Row fetch did not return exactly one row.");
            return rows[0].GetRawText();
        }
        catch (JsonException error) { throw new HttpRequestException("Row fetch response was malformed JSON.", error); }
    }

    /// <summary>SYN-07/D14: counts-only device sync report, upserted by device_id (/sql/04 L7).</summary>
    public async Task ReportDeviceSyncStatusAsync(DeviceSyncStatusPayload status, ActorSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(session);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_restBaseUri, "device_sync_status?on_conflict=device_id"));
        Authorize(request, session);
        request.Headers.TryAddWithoutValidation("Prefer", "resolution=merge-duplicates,return=minimal");
        request.Content = new StringContent("[" + DeviceSyncStatus.Serialize(status) + "]", Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw await ErrorAsync("device_sync_status", response, session, cancellationToken, "Report to");
    }

    /// <summary>SYN-07/D4: drift from the HTTP Date header of one probe request, corrected by half the round trip.</summary>
    public async Task<TimeSpan?> MeasureDriftAsync(CancellationToken cancellationToken)
    {
        var sentAt = _time.GetUtcNow();
        using var request = new HttpRequestMessage(HttpMethod.Head, _restBaseUri);
        using var response = await _http.SendAsync(request, cancellationToken);
        return ClockDrift.FromServerTime(response.Headers.Date, sentAt, _time.GetUtcNow());
    }

    private async Task<SalonRestException> ErrorAsync(string table, HttpResponseMessage response, ActorSession session,
        CancellationToken cancellationToken, string operation, string? exactSecret = null)
    {
        string? code = null, message = null;
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (json.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
                if (json.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString();
            }
        }
        catch (JsonException) { }
        message = SyncErrorText.RedactExact(message, exactSecret);
        return new SalonRestException(table, response.StatusCode, code, message,
            response.StatusCode == HttpStatusCode.Forbidden && await IsLicenseLockedAsync(session, cancellationToken), operation);
    }

    public async Task<IReadOnlyList<string>> PullPageAsync(PullPageRequest page, ActorSession session, CancellationToken cancellationToken)
    {
        var order = (page.CursorColumn is null ? page.KeyColumns : page.KeyColumns.Prepend(page.CursorColumn)).Select(column => column + ".asc");
        var query = new List<string> { "order=" + string.Join(",", order), "limit=" + page.Limit };
        if (page.Table == "till_session_results") query.Add("select=session_id,expected_cash,variance,reconciled_at,late_records_flag");
        if (page.CursorColumn is not null)
            query.Add(page.CursorColumn + (page.Since is null ? "=not.is.null" : "=gte." + Uri.EscapeDataString(page.Since.Value.ToString("O"))));
        if (page.AfterKey is not null)
        {
            var columns = page.CursorColumn is null ? page.KeyColumns : page.KeyColumns.Prepend(page.CursorColumn).ToArray();
            var values = page.CursorColumn is null ? page.AfterKey.Split('|') : page.AfterKey.Split('|').Prepend(page.AfterCursor!).ToArray();
            query.Add("and=(" + Keyset(columns.ToArray(), values, 0) + ")");
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_restBaseUri, page.Table + "?" + string.Join("&", query)));
        Authorize(request, session);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string? code = null, message = null;
            try
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (json.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
                    if (json.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString();
                }
            }
            catch (JsonException) { }
            throw new SalonRestException(page.Table, response.StatusCode, code, message,
                response.StatusCode == HttpStatusCode.Forbidden && await IsLicenseLockedAsync(session, cancellationToken), "Pull from");
        }
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (body.RootElement.ValueKind != JsonValueKind.Array) throw new HttpRequestException("Pull response was not a JSON array.");
            return body.RootElement.EnumerateArray().Select(row => row.GetRawText()).ToArray();
        }
        catch (JsonException error) { throw new HttpRequestException("Pull response was malformed JSON.", error); }
    }

    public async Task<decimal> TillExpectedAsync(Guid id, ActorSession session, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_restBaseUri, $"rpc/till_expected?p_session={id}"));
        Authorize(request, session);
        using var response = await _http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync("till_sessions", response, session, token, "Refresh");
        var text = (await response.Content.ReadAsStringAsync(token)).Trim();
        if (text is "" or "null")
            throw new SalonRestException("till_sessions", HttpStatusCode.Forbidden,
                licenseLocked: await IsLicenseLockedAsync(session, token));
        if (!decimal.TryParse(text, System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var amount)) throw new HttpRequestException("Till amount unavailable.");
        return amount;
    }

    public async Task<IReadOnlyList<PcSync>> BranchPcsAsync(Guid branch, ActorSession session, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_restBaseUri,
            $"devices?branch_id=eq.{branch}&platform=eq.windows&is_revoked=eq.false&order=bill_prefix" +
            "&select=bill_prefix,device_sync_status(pending_sync_count)"));
        Authorize(request, session);
        using var response = await _http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync("till_sessions", response, session, token, "Read");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return body.RootElement.EnumerateArray().Select(row =>
        {
            var status = row.GetProperty("device_sync_status");
            return new PcSync(row.GetProperty("bill_prefix").GetString()!,
                status.ValueKind == JsonValueKind.Null ? null : status.GetProperty("pending_sync_count").GetInt32());
        }).ToArray();
    }

    public async Task<(decimal Expected, decimal Variance, bool Late, DateTimeOffset At)> TillResultAsync(Guid id, ActorSession session, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(_restBaseUri, $"till_session_results?session_id=eq.{id}&select=expected_cash,variance,late_records_flag,reconciled_at"));
        Authorize(request, session);
        using var response = await _http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync("till_sessions", response, session, token, "Read");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var row = body.RootElement.EnumerateArray().Single();
        return (row.GetProperty("expected_cash").GetDecimal(), row.GetProperty("variance").GetDecimal(), row.GetProperty("late_records_flag").GetBoolean(),
            row.GetProperty("reconciled_at").GetDateTimeOffset());
    }

    private void Authorize(HttpRequestMessage request, ActorSession session)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (_anonKey is not null) request.Headers.Add("apikey", _anonKey);
    }

    private static string Keyset(string[] columns, string[] values, int index)
    {
        if (index == columns.Length - 1) return columns[index] + ".gt." + Uri.EscapeDataString(values[index]);
        return "or(" + columns[index] + ".gt." + Uri.EscapeDataString(values[index]) + ",and(" + columns[index] + ".eq." +
            Uri.EscapeDataString(values[index]) + "," + Keyset(columns, values, index + 1) + "))";
    }

    private async Task<bool> IsLicenseLockedAsync(ActorSession session, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_restBaseUri, "rpc/can_write"));
        Authorize(request, session);
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return false;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return bool.TryParse(body, out var canWrite) && !canWrite;
    }
}

internal static class OutboxPushPayload
{
    public static string Sanitize(string table, string payload)
    {
        if (JsonNode.Parse(payload) is not JsonObject row)
            throw new ArgumentException("Outbox payload must be a JSON object.", nameof(payload));
        var forbidden = row.Select(property => property.Key).Where(name =>
            name.Equals("synced_at", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("commission_", StringComparison.OrdinalIgnoreCase) ||
            (name.Equals("unit_cost", StringComparison.OrdinalIgnoreCase) && table != "purchase_items")).ToArray();
        foreach (var name in forbidden) row.Remove(name);
        return row.ToJsonString();
    }
}
