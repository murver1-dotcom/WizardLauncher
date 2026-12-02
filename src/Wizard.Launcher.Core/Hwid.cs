// layer: game | responsibility: generates a random 64-hex HWID, unique-retries and hex conversion
using System.Security.Cryptography;

namespace Wizard.Launcher;

// HWID профиля: 32 случайных байта в виде 64 hex-символов.
public static class Hwid
{
    public const int HexLength = 64;

    public static string Generate() => ToHex(RandomNumberGenerator.GetBytes(32));

    // Уникальный HWID: коллизия с уже занятым значением — повторная попытка.
    public static string GenerateUnique(Func<string, bool> isTaken, int maxAttempts = 8)
    {
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var candidate = Generate();
            if (!isTaken(candidate))
                return candidate;
        }

        throw new ApiException(500, "hwid_failed",
            "Не удалось сгенерировать уникальный HWID: восемь попыток столкнулись с уже занятыми.");
    }

    public static string ToHex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

    public static byte[] ToBytes(string hex) => Convert.FromHexString(hex);

    public static bool Validate(string? value) =>
        value is { Length: HexLength } && value.All(IsHex);

    private static bool IsHex(char c) =>
        c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
}
