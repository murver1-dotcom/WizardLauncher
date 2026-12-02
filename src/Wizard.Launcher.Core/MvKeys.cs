// layer: backend | responsibility: multiverse key pair and JWT creation
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wizard.Launcher;

public static class MvKeys
{
    public static (string PublicPem, string PrivatePem) Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportSubjectPublicKeyInfoPem(), key.ExportECPrivateKeyPem());
    }

    public static string CreateJwt(string publicPem, string privatePem, string username, string serverPublicKey, string authHash)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privatePem);
        var now = DateTimeOffset.UtcNow;
        var header = Base64Url("{\"alg\":\"ES256\",\"typ\":\"JWT\"}"u8);
        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["exp"] = now.AddMinutes(90).ToUnixTimeSeconds(),
            ["nbf"] = now.AddMinutes(-90).ToUnixTimeSeconds(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["aud"] = serverPublicKey,
            ["preferredUserName"] = username,
            ["authhash"] = authHash
        }, JsonOpts.Api);
        var payload = Base64Url(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = Encoding.ASCII.GetBytes(header + "." + payload);
        var signature = key.SignData(signingInput, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return header + "." + payload + "." + Base64Url(signature);
    }

    public static (string AuthHash, string SharedSecret) SharedSecret(string serverPublicKeyBase64)
    {
        byte[] serverKey;
        try
        {
            serverKey = Convert.FromBase64String(serverPublicKeyBase64);
        }
        catch (FormatException)
        {
            throw new ApiException(409, "incompatible", "У сервера некорректный публичный ключ auth.");
        }

        if (serverKey.Length != 32)
            throw new ApiException(409, "incompatible", "Публичный ключ сервера не похож на ключ Multiverse.");

        var secret = RandomNumberGenerator.GetBytes(32);
        var hash = SHA256.HashData([.. secret, .. serverKey]);
        return (Base64Url(hash), Convert.ToBase64String(secret));
    }

    public static bool VerifyJwt(string publicPem, string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length != 3)
            return false;
        using var key = ECDsa.Create();
        key.ImportFromPem(publicPem);
        var data = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        byte[] sig;
        try
        {
            sig = FromBase64Url(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }

        return key.VerifyData(data, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private static string Base64Url(ReadOnlySpan<byte> data)
    {
        var text = Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return text;
    }

    private static byte[] FromBase64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }

        return Convert.FromBase64String(padded);
    }
}
