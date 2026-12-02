// layer: backend | responsibility: Ss14Uris address parsing and Compatibility (auth mode, engine type) rules
namespace Wizard.Launcher;

public static class Ss14Uris
{
    public static Uri Parse(string address)
    {
        var text = address.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "ss14://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("ss14" or "ss14s")
            || string.IsNullOrWhiteSpace(uri.Host))
            throw new ApiException(400, "bad_request", "Адрес должен быть ss14:// или ss14s://.");
        return uri;
    }

    public static Uri ApiBase(Uri serverAddress)
    {
        var builder = new UriBuilder(serverAddress)
        {
            Scheme = serverAddress.Scheme == "ss14s" ? Uri.UriSchemeHttps : Uri.UriSchemeHttp
        };
        if (serverAddress.IsDefaultPort && serverAddress.Scheme == "ss14")
            builder.Port = 1212;
        if (!builder.Path.EndsWith('/'))
            builder.Path += "/";
        return builder.Uri;
    }

    public static Uri Info(string address) => new(ApiBase(Parse(address)), "info");

    /// <summary>True for loopback game hosts (local Content.Server) — no egress / CDN engine.</summary>
    public static bool IsLoopback(string address)
    {
        try
        {
            var host = Parse(address).Host;
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                   || host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                   || host.Equals("::1", StringComparison.OrdinalIgnoreCase);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    public static bool IsLoopbackConnect(string? connectAddress)
    {
        if (string.IsNullOrWhiteSpace(connectAddress))
            return false;
        return connectAddress.StartsWith("udp://127.0.0.1", StringComparison.OrdinalIgnoreCase)
               || connectAddress.StartsWith("udp://localhost", StringComparison.OrdinalIgnoreCase)
               || connectAddress.StartsWith("udp://[::1]", StringComparison.OrdinalIgnoreCase);
    }

    public static string ConnectAddress(GameServerInfo info, Uri serverAddress)
    {
        if (!string.IsNullOrWhiteSpace(info.ConnectAddress))
            return info.ConnectAddress;
        var api = ApiBase(serverAddress);
        return $"udp://{api.Host}:{api.Port}";
    }
}

public static class Compatibility
{
    public static bool IsMultiverse(string? engineVersion, string? engineType) =>
        string.Equals(engineType, "Multiverse", StringComparison.OrdinalIgnoreCase)
        || (engineVersion?.StartsWith("mv-", StringComparison.OrdinalIgnoreCase) ?? false);

    public static (bool Ok, string? Reason) Check(Profile profile, GameServerInfo info, DateTimeOffset now)
    {
        var mode = info.AuthMode;
        if (mode is not ("Optional" or "Required" or "Disabled"))
            return (false, "Сервер прислал неизвестный режим входа.");

        var multiverse = IsMultiverse(info.EngineVersion, info.EngineType);
        return profile.Type switch
        {
            ProfileTypes.Guest => Guest(mode),
            ProfileTypes.Wizard or ProfileTypes.AltHub => Account(profile, mode, multiverse, now),
            ProfileTypes.Multiverse => Key(profile, mode, multiverse),
            _ => (false, "Неизвестный тип профиля.")
        };
    }

    private static (bool Ok, string? Reason) Guest(string mode)
    {
        if (mode == "Required")
            return (false, "Сервер пускает только с аккаунтом. Гостевой ник сюда не подойдёт.");
        return (true, null);
    }

    private static (bool Ok, string? Reason) Account(Profile profile, string mode, bool multiverse, DateTimeOffset now)
    {
        if (multiverse && mode != "Disabled")
            return (false, "Это сервер Multiverse: он принимает ключ, а не токен Wizards.");
        if (mode == "Disabled")
            return (true, null);
        if (!profile.TokenValid(now))
            return (false, "Сначала войдите в аккаунт. Пароль после входа не хранится, нужен живой токен.");
        return (true, null);
    }

    private static (bool Ok, string? Reason) Key(Profile profile, string mode, bool multiverse)
    {
        if (!multiverse)
        {
            if (mode == "Disabled")
                return (true, null);
            return (false, "Этот сервер ждёт токен своего auth, а не ключ Multiverse.");
        }

        if (mode == "Disabled")
            return (true, null);
        if (!profile.HasMvKey)
            return (false, "Сначала создайте ключ Multiverse на этом профиле.");
        if (string.IsNullOrWhiteSpace(profile.Username))
            return (false, "У ключа Multiverse должен быть ник.");
        return (true, null);
    }
}
