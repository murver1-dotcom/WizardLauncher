// layer: backend | responsibility: known auth, register and hub URLs plus the default hub list
namespace Wizard.Launcher;

public static class KnownUrls
{
    public const string WizardsAuth = "https://auth.spacestation14.com/";
    public const string WizardsAuthFallback = "https://auth.fallback.spacestation14.com/";
    public const string WizardsRegister = "https://account.spacestation14.com/Identity/Account/Register";
    public const string WizardsHub = "https://hub.spacestation14.com/";
    public const string MultiverseHub = "https://cdn.spacestationmultiverse.com/hub/";
    public const string SimpleStationHub = "https://hub.simplestation.org/";
    public const string BlepstationHub = "https://cdn.blepstation.com/hub/";

    public static readonly (string Url, string Name)[] DefaultHubs =
    [
        (WizardsHub, "Wizards"),
        (MultiverseHub, "Multiverse"),
        (SimpleStationHub, "Simple Station"),
        (BlepstationHub, "Blepstation")
    ];
    public const string WizardsEngineManifest = "https://robust-builds.cdn.spacestation14.com/manifest.json";
    public const string WizardsEngineManifestFallback = "https://robust-builds.fallback.cdn.spacestation14.com/manifest.json";
    public const string MultiverseEngineManifest = "https://cdn.spacestationmultiverse.com/ssmv-engine-manifest";

    public const string WizardsEnginePublicKeyPem =
        """
        -----BEGIN PUBLIC KEY-----
        MCowBQYDK2VwAyEApQ9mAhMLbmhQqRH7itgNo75S5rCSMsMXvVRmMv1d9NQ=
        -----END PUBLIC KEY-----
        """;

    public static string EnsureSlash(string url)
    {
        var trimmed = url.Trim();
        return trimmed.EndsWith('/') ? trimmed : trimmed + "/";
    }

    // Пароль к серверу авторизации уходит открытым текстом, поэтому http
    // допустим только для локальных адресов, остальным нужен https.
    public static bool IsSecureAuthUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme == "https")
            return true;
        if (uri.Scheme != "http")
            return false;
        var host = uri.Host.Trim('[', ']');
        return host is "localhost" or "127.0.0.1" or "::1";
    }

    public const string SimpleStationAuth = "https://auth.simplestation.org/";
    public const string SimpleStationRegister = "https://account.simplestation.org/Identity/Account/Register";

    public static bool IsAltHub(string hubUrl)
    {
        if (!Uri.TryCreate(hubUrl, UriKind.Absolute, out var uri))
            return false;
        if (uri.Host.Equals("hub.spacestation14.com", StringComparison.OrdinalIgnoreCase))
            return false;
        if (uri.Host.Contains("spacestationmultiverse.com", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    public static string AuthForHub(string hubUrl)
    {
        if (Uri.TryCreate(hubUrl, UriKind.Absolute, out var uri)
            && uri.Host.Equals("hub.simplestation.org", StringComparison.OrdinalIgnoreCase))
            return SimpleStationAuth;
        return WizardsAuth;
    }

    public static string RegisterForAuth(string? authUrl)
    {
        if (Uri.TryCreate(authUrl, UriKind.Absolute, out var uri)
            && uri.Host.Equals("auth.simplestation.org", StringComparison.OrdinalIgnoreCase))
            return SimpleStationRegister;
        return WizardsRegister;
    }

    public static bool IsWizardsAuth(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        return uri.Host.Equals("auth.spacestation14.com", StringComparison.OrdinalIgnoreCase)
               || uri.Host.Equals("auth.fallback.spacestation14.com", StringComparison.OrdinalIgnoreCase);
    }
}
