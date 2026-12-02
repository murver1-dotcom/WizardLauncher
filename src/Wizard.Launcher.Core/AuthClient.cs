// layer: backend | responsibility: login, refresh and token exchange against the auth server
using System.Net;
using System.Text;
using System.Text.Json;

namespace Wizard.Launcher;

public sealed record AuthLogin(string Token, string Username, Guid UserId, DateTimeOffset ExpireTime);

public interface IAuthClient
{
    Task<AuthLogin> LoginAsync(string authUrl, string username, string password, string? tfaCode, CancellationToken cancellationToken);
    Task<AuthLogin?> RefreshAsync(string authUrl, string token, CancellationToken cancellationToken, HttpClient? http = null);
    Task LogoutAsync(string authUrl, string token, CancellationToken cancellationToken);
}

public sealed class AuthClient : IAuthClient
{
    private readonly HttpClient _http;

    public AuthClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<AuthLogin> LoginAsync(string authUrl, string username, string password, string? tfaCode, CancellationToken cancellationToken)
    {
        Exception? last = null;
        foreach (var baseUrl in Candidates(authUrl))
        {
            try
            {
                var payload = JsonSerializer.Serialize(new
                {
                    username,
                    userId = (Guid?)null,
                    password,
                    tfaCode = string.IsNullOrWhiteSpace(tfaCode) ? null : tfaCode.Trim()
                }, JsonOpts.Api);
                using var response = await PostAsync(baseUrl + "api/auth/authenticate", payload, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    var ok = JsonSerializer.Deserialize<AuthResponse>(body, JsonOpts.Api)
                             ?? throw new ApiException(502, "auth_failed", "Сервер авторизации прислал пустой ответ.");
                    if (string.IsNullOrWhiteSpace(ok.Token) || ok.UserId == Guid.Empty)
                        throw new ApiException(502, "auth_failed", "Сервер авторизации прислал ответ без токена.");
                    return new AuthLogin(ok.Token, ok.Username ?? username, ok.UserId, ok.ExpireTime);
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    throw MapDeny(body);

                throw new ApiException(502, "auth_failed", $"Сервер авторизации ответил {(int)response.StatusCode}.");
            }
            catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
            {
                last = ex;
            }
        }

        throw new ApiException(502, "auth_unreachable", last?.Message is { Length: > 0 } message
            ? $"Нет соединения с сервером авторизации: {message}"
            : "Нет соединения с сервером авторизации.");
    }

    public async Task<AuthLogin?> RefreshAsync(string authUrl, string token, CancellationToken cancellationToken, HttpClient? http = null)
    {
        foreach (var baseUrl in Candidates(authUrl))
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { token }, JsonOpts.Api);
                using var response = await PostAsync(baseUrl + "api/auth/refresh", payload, cancellationToken, http);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    return null;
                if (!response.IsSuccessStatusCode)
                    throw new ApiException(502, "auth_failed", $"Не удалось обновить токен: {(int)response.StatusCode}.");

                var ok = JsonSerializer.Deserialize<RefreshResponse>(body, JsonOpts.Api)
                         ?? throw new ApiException(502, "auth_failed", "Пустой ответ refresh.");
                if (string.IsNullOrWhiteSpace(ok.NewToken))
                    return null;
                return new AuthLogin(ok.NewToken, "", Guid.Empty, ok.ExpireTime);
            }
            catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
            {
                // Try the fallback auth host when this is the Wizards auth.
            }
        }

        throw new ApiException(502, "auth_unreachable", "Не удалось обновить токен: нет соединения.");
    }

    public async Task LogoutAsync(string authUrl, string token, CancellationToken cancellationToken)
    {
        foreach (var baseUrl in Candidates(authUrl))
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { token }, JsonOpts.Api);
                using var response = await PostAsync(baseUrl + "api/auth/logout", payload, cancellationToken);
                _ = response;
                return;
            }
            catch (Exception ex) when (IsTransportFailure(ex, cancellationToken))
            {
                // The local token is still cleared by the caller.
            }
        }
    }

    private async Task<HttpResponseMessage> PostAsync(string url, string json, CancellationToken cancellationToken, HttpClient? http = null)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await (http ?? _http).PostAsync(url, content, cancellationToken);
    }

    // Таймаут HttpClient приходит как TaskCanceledException. Это недоступность сервиса, не 500.
    // Отмена самого запроса (токен вызывающего) наружу не прячем.
    private static bool IsTransportFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    private static IEnumerable<string> Candidates(string authUrl)
    {
        var primary = KnownUrls.EnsureSlash(authUrl);
        yield return primary;
        if (KnownUrls.IsWizardsAuth(primary)
            && !primary.Contains("auth.fallback.spacestation14.com", StringComparison.OrdinalIgnoreCase))
            yield return KnownUrls.WizardsAuthFallback;
    }

    private static ApiException MapDeny(string body)
    {
        AuthDeny? deny = null;
        try
        {
            deny = JsonSerializer.Deserialize<AuthDeny>(body, JsonOpts.Api);
        }
        catch (JsonException)
        {
            // Fall through to a generic denial.
        }

        var serverMessage = deny?.Errors?.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e));
        var code = deny?.Code ?? "";
        return code switch
        {
            "TfaRequired" => new ApiException(401, "tfa_required", serverMessage ?? "Нужен код двухфакторной аутентификации."),
            "TfaInvalid" => new ApiException(401, "tfa_invalid", serverMessage ?? "Неверный код двухфакторной аутентификации."),
            "InvalidCredentials" => new ApiException(401, "invalid_credentials", serverMessage ?? "Неверный логин или пароль."),
            "AccountUnconfirmed" => new ApiException(401, "account_unconfirmed", serverMessage ?? "Почта аккаунта ещё не подтверждена."),
            "AccountLocked" => new ApiException(401, "account_locked", serverMessage ?? "Аккаунт заблокирован."),
            _ => new ApiException(401, "auth_denied", serverMessage ?? "Сервер авторизации отклонил вход.")
        };
    }

    private sealed class AuthResponse
    {
        public string? Token { get; set; }
        public string? Username { get; set; }
        public Guid UserId { get; set; }
        public DateTimeOffset ExpireTime { get; set; }
    }

    private sealed class RefreshResponse
    {
        public string? NewToken { get; set; }
        public DateTimeOffset ExpireTime { get; set; }
    }

    private sealed class AuthDeny
    {
        public string[]? Errors { get; set; }
        public string? Code { get; set; }
    }
}
