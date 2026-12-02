// layer: backend | responsibility: music folder scan — prefer <exe>/music, else LocalAppData music
namespace Wizard.Launcher;

/// <summary>
/// Drop-in audio library. Prefers &lt;exe&gt;/music (portable ship), else %LOCALAPPDATA%\WizardLauncher\music.
/// </summary>
public static class MusicLibrary
{
    private static readonly HashSet<string> Ext = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".ogg", ".m4a", ".flac", ".opus", ".aac"
    };

    public static string Root(string dataDirectory)
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "music");
        if (Directory.Exists(beside))
            return beside;
        var root = Path.Combine(dataDirectory, "music");
        Directory.CreateDirectory(root);
        return root;
    }

    public static IReadOnlyList<object> List(string dataDirectory)
    {
        var root = Root(dataDirectory);
        Directory.CreateDirectory(root);
        var list = new List<object>();
        foreach (var file in Directory.EnumerateFiles(root)
                     .Where(f => Ext.Contains(Path.GetExtension(f)))
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            var id = ToId(name);
            list.Add(new
            {
                id,
                title = Path.GetFileNameWithoutExtension(name),
                fileName = name,
                src = "/v1/music/file?id=" + Uri.EscapeDataString(id)
            });
        }

        return list;
    }

    public static string? ResolvePath(string dataDirectory, string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;
        var root = Root(dataDirectory);
        if (!Directory.Exists(root))
            return null;
        foreach (var file in Directory.EnumerateFiles(root))
        {
            if (!Ext.Contains(Path.GetExtension(file)))
                continue;
            if (string.Equals(ToId(Path.GetFileName(file)), id, StringComparison.Ordinal))
                return file;
        }

        return null;
    }

    public static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".ogg" => "audio/ogg",
        ".m4a" => "audio/mp4",
        ".flac" => "audio/flac",
        ".opus" => "audio/opus",
        ".aac" => "audio/aac",
        _ => "application/octet-stream"
    };

    private static string ToId(string fileName)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(fileName);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
