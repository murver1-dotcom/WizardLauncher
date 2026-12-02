// layer: proxy | responsibility: internal exit probe that fills ProxyStatus and attaches its signature
using System.Text.Json;

namespace Wizard.Launcher;

// Единая точка проверки выхода: карточка, IP-эндпоинт и черновик проверяются одинаково (E23),
// а результат всегда несёт подпись своего выхода (E7).
internal static class EgressProbe
{
    public static async Task<ProxyStatus> CheckAsync(Profile profile, string dataDirectory, CancellationToken ct)
    {
        var status = await ProbeAsync(profile, dataDirectory, ct);
        status.Signature = EgressSignature.Of(profile);
        return status;
    }

    // Черновик не сохраняется: проверяем временную копию профиля.
    public static async Task<ProxyStatus> CheckDraftAsync(Profile draft, string dataDirectory, CancellationToken ct)
    {
        var status = await ProbeAsync(draft, dataDirectory, ct);
        status.Signature = EgressSignature.Of(draft);
        return status;
    }

    private static async Task<ProxyStatus> ProbeAsync(Profile profile, string dataDirectory, CancellationToken ct)
    {
        if (SessionTeardown.NeedsTunnel(profile))
        {
            if (!VpnLink.TryBuild(profile.EgressType, profile.VpnConfig, profile.Proxy, out var outbound, out var error)
                || outbound == null)
                throw new ApiException(400, "vpn_invalid", error ?? "Некорректный VPN-конфиг.");

            await using var runner = await SingBoxRunner.StartAsync(profile.Id, outbound, dataDirectory, _ => { }, ct);
            return await ProxyTester.TestAsync(new ProxySettings
            {
                Type = "socks5",
                Host = "127.0.0.1",
                Port = runner.Port,
                // Инбаунд требует логин: без пары проверка падает на SOCKS-рукопожатии.
                Username = runner.UserName,
                Password = runner.Password,
                Enabled = true
            }, ct);
        }

        return await ProxyTester.TestEgressAsync(profile.Proxy, ct);
    }
}

// Разбор чернового egress-пейлоада по тем же правилам, что и SetEgress, без записи в стор.
internal static class EgressDraft
{
    public static Profile Apply(JsonElement json)
    {
        // UI шлёт { egress: {...} }, как и PATCH профиля; принимаем и голый объект.
        if (json.ValueKind == JsonValueKind.Object && !json.TryGetProperty("type", out _)
            && json.TryGetProperty("egress", out var nested))
            json = nested;

        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("type", out var typeValue))
            throw new ApiException(400, "bad_request", "Нужен объект egress с полем type.");
        if (typeValue.ValueKind != JsonValueKind.String)
            throw new ApiException(400, "bad_request", "Поле type должно быть строкой.");

        var type = EgressTypes.Normalize(typeValue.GetString());
        if (!EgressTypes.All.Contains(type))
            throw new ApiException(400, "bad_request", $"Неизвестный тип выхода: {type}.");

        var draft = new Profile { EgressType = type, VpnEnabled = EgressTypes.IsTunnel(type) };
        switch (type)
        {
            case EgressTypes.Direct:
                break;

            case EgressTypes.Socks5:
                var host = ProxyTester.Str(json, "host")?.Trim();
                var port = ReadPort(json);
                if (string.IsNullOrWhiteSpace(host) || port is not (> 0 and <= 65535))
                    throw new ApiException(400, "bad_request", "Для SOCKS5 нужны host и порт.");
                draft.Proxy = new ProxySettings
                {
                    Type = "socks5",
                    Host = host,
                    Port = port,
                    Username = ProxyTester.Str(json, "username"),
                    Password = ProxyTester.Str(json, "password"),
                    Enabled = true
                };
                break;

            default:
                var config = ProxyTester.Str(json, "config")?.Trim();
                if (string.IsNullOrWhiteSpace(config))
                    throw new ApiException(400, "bad_request", "Для туннеля нужен config.");
                if (!VpnLink.TryBuild(type, config, null, out _, out var error))
                    throw new ApiException(400, "bad_request", error ?? "Некорректный VPN-конфиг.");
                draft.VpnConfig = config;
                break;
        }

        return draft;
    }

    private static int ReadPort(JsonElement json)
    {
        if (!json.TryGetProperty("port", out var value))
            return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number;
        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed) ? parsed : 0;
    }
}
