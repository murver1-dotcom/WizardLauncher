// layer: backend | responsibility: portable launcher client for Private API session claim/heartbeat
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wizard.Launcher;

/// <summary>
/// Claims a license session (1 key = 1 HWID = 1 concurrent client) against the VDS Private API.
/// </summary>
public sealed class PrivateApiClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly string _baseUrl;

    public PrivateApiClient(string baseUrl, HttpClient? http = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
    }

    public string? SessionToken { get; private set; }

    public async Task<ClaimOutcome> ClaimAsync(string key, string hwid, CancellationToken ct = default)
    {
        using var resp = await _http.PostAsJsonAsync(
            _baseUrl + "/session/claim",
            new { key, hwid },
            Json,
            ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            try
            {
                var err = JsonSerializer.Deserialize<ErrorDto>(body, Json);
                return ClaimOutcome.Fail(err?.Error ?? resp.StatusCode.ToString());
            }
            catch
            {
                return ClaimOutcome.Fail(resp.StatusCode.ToString());
            }
        }

        var ok = JsonSerializer.Deserialize<TokenDto>(body, Json);
        if (string.IsNullOrWhiteSpace(ok?.Token))
            return ClaimOutcome.Fail("empty_token");
        SessionToken = ok.Token;
        return ClaimOutcome.Ok(ok.Token);
    }

    public async Task<bool> HeartbeatAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(SessionToken))
            return false;
        using var resp = await _http.PostAsJsonAsync(
            _baseUrl + "/session/heartbeat",
            new { token = SessionToken },
            Json,
            ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public void Dispose() => _http.Dispose();

    private sealed class TokenDto
    {
        public string? Token { get; set; }
    }

    private sealed class ErrorDto
    {
        public string? Error { get; set; }
    }
}

public sealed record ClaimOutcome(bool Success, string? Token, string? Error)
{
    public static ClaimOutcome Ok(string token) => new(true, token, null);
    public static ClaimOutcome Fail(string error) => new(false, null, error);
}
