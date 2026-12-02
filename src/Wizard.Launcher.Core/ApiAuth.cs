// layer: backend | responsibility: API token issue and constant-time token compare
using System.Security.Cryptography;
using System.Text;

namespace Wizard.Launcher;

// Токен API. Генерируется при старте сервера, инжектится в WebView2
// и проверяется на сервере для каждого запроса к /v1/* (кроме /v1/health).
public static class ApiAuth
{
    public const string Header = "X-Wizard-Token";

    public static string NewToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    // Сравнение за постоянное время (constant-time), чтобы не «сливать»
    // токен по времени ответа сервера.
    public static bool Matches(string expected, string? actual)
    {
        if (string.IsNullOrEmpty(actual))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected),
            Encoding.UTF8.GetBytes(actual));
    }
}
