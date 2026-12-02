// layer: ops | responsibility: append HTTP + notes into the same scan.txt the DLL writes
using System.Text;
using System.Text.Json;

namespace Wizard.ScannerHost;

public sealed class UnifiedTextLog
{
    private readonly object _gate = new();
    public string Path { get; }

    public UnifiedTextLog(string path)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
    }

    public void WriteHttp(string serverId, string address, object? status, object? info, string? statusErr, string? infoErr)
    {
        var ts = DateTimeOffset.UtcNow.ToString("O");
        var sb = new StringBuilder();
        sb.Append(ts).Append(" [http] server=").Append(serverId)
            .Append(" address=").Append(address);
        if (statusErr is not null)
            sb.Append(" status_err=").Append(JsonSerializer.Serialize(statusErr));
        if (infoErr is not null)
            sb.Append(" info_err=").Append(JsonSerializer.Serialize(infoErr));
        sb.AppendLine();
        if (status is not null)
            sb.Append(ts).Append(" [status] ").Append(JsonSerializer.Serialize(status)).AppendLine();
        if (info is not null)
            sb.Append(ts).Append(" [info] ").Append(JsonSerializer.Serialize(info)).AppendLine();
        Append(sb.ToString());
    }

    public void WriteNote(string tag, string message)
    {
        var ts = DateTimeOffset.UtcNow.ToString("O");
        Append($"{ts} [{tag}] {message}{Environment.NewLine}");
    }

    public void Append(string text)
    {
        lock (_gate)
            File.AppendAllText(Path, text, Encoding.UTF8);
    }
}
