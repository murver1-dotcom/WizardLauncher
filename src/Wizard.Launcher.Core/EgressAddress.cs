// layer: proxy | responsibility: normalises a connect address into an ss14 URI for the exit
namespace Wizard.Launcher;

// Адрес без порта у профиля с выходом раньше молча давал прямой запуск (E15).
internal static class EgressAddress
{
    private const int DefaultPort = 1212;

    public static bool TryNormalize(string connectAddress, out Uri server)
    {
        server = null!;
        var text = connectAddress?.Trim() ?? "";
        if (text.Length == 0)
            return false;
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "udp://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed))
            return false;

        if (parsed.Scheme.ToLowerInvariant() is not ("udp" or "ss14" or "ss14s"))
            return false;
        if (string.IsNullOrWhiteSpace(parsed.Host))
            return false;

        if (parsed.Port <= 0)
            parsed = new UriBuilder(parsed) { Port = DefaultPort }.Uri;

        server = parsed;
        return true;
    }
}
