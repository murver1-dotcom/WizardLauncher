// layer: proxy | responsibility: hashes the exit settings so a profile edit invalidates a stale check
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Wizard.Launcher;

// Идентичность выхода профиля: тип плюс маршрутные поля, без пароля.
// Нужна, чтобы проверка, снятая для одного выхода, не показывалась после смены на другой (E7/E23).
internal static class EgressSignature
{
    public static string Of(Profile profile)
    {
        var type = EgressTypes.Normalize(profile.EgressType);
        var material = type switch
        {
            EgressTypes.Direct => "direct",
            EgressTypes.Socks5 => string.Join('\u001f', type,
                profile.Proxy?.Host ?? "",
                profile.Proxy?.Port.ToString(CultureInfo.InvariantCulture) ?? "",
                profile.Proxy?.Username ?? ""),
            _ => string.Join('\u001f', type, profile.VpnConfig?.Trim() ?? "")
        };
        return type + "|" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
    }
}
