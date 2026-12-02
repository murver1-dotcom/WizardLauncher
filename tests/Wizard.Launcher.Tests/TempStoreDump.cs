// layer: test | responsibility: dumps the local profile store to a temp file for inspection
using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class TempStoreDump
{
    [Fact]
    public void Dump()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WizardLauncher");
        var store = new ProfileStore(dir);
        var lines = new List<string>();
        foreach (var p in store.Profiles)
        {
            lines.Add($"profile {p.Id:N} type={p.Type} egress={p.EgressType} vpnEnabled={p.VpnEnabled} proxy={p.Proxy?.Type}:{Mask(p.Proxy?.Host)}:{p.Proxy?.Port}");
            if (!string.IsNullOrEmpty(p.VpnConfig))
                lines.Add("  config=" + Mask(p.VpnConfig));
        }

        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "wizard-profiles-dump.txt"), lines);
    }

    private static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        // маскируем userinfo и длинные base64/ключи
        var at = text.IndexOf('@');
        if (at > 0 && text.Contains("://"))
        {
            var scheme = text[..(text.IndexOf("://", StringComparison.Ordinal) + 3)];
            var user = text[scheme.Length..at];
            var rest = text[at..];
            if (user.Length > 6)
                user = user[..6] + "…";
            text = scheme + user + rest;
        }

        var eq = text.IndexOf("privatekey", StringComparison.OrdinalIgnoreCase);
        if (eq >= 0)
            text = text[..(eq + 12)] + "=<masked>";
        return text;
    }
}
