// layer: test | responsibility: hwid mask and log rotation

using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

public sealed class LogTests : IDisposable
{
    private readonly string _dir;

    public LogTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception) { }
    }

    [Fact]
    public void Hwid_mask_is_short_and_keeps_a_stable_prefix()
    {
        var full = Hwid.Generate();

        var masked = SecretMask.Hwid(full);

        Assert.NotEqual(full, masked);
        Assert.Equal(9, masked.Length);
        Assert.StartsWith(full[..8], masked);
        Assert.Equal(masked, SecretMask.Hwid(full));
        Assert.Equal("", SecretMask.Hwid(null));
    }

    [Fact]
    public void Log_rotates_at_limit_keeping_three()
    {
        var path = Path.Combine(_dir, "patcher.log");
        const long limit = 500;
        var line = new string('x', 100) + "\n";

        for (var i = 0; i < 40; i++)
            LogFile.Append(path, $"{i:D2} {line}", limit);

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(path + ".1"));
        Assert.True(File.Exists(path + ".2"));
        Assert.True(File.Exists(path + ".3"));
        Assert.False(File.Exists(path + ".4"));

        // Самый свежий номер ушёл в актуальный файл, старые — в .1 (строки настоящие, а не просто «x»).
        Assert.Contains("39", File.ReadAllLines(path)[^1]);
        Assert.Matches(@"^\d{2} x{100}$", File.ReadAllLines(path + ".1")[0]);
        Assert.True(new FileInfo(path).Length < limit * 2);
    }

    [Fact]
    public void Log_append_survives_a_file_held_for_reading_and_writing()
    {
        // Редактор держит файл с FileShare.ReadWrite: Move (ротация) падает, Append — нет.
        var path = Path.Combine(_dir, "held.log");
        File.WriteAllText(path, new string('x', 600));

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            LogFile.Append(path, "fresh\n", limit: 500);

        Assert.Contains("fresh", File.ReadAllText(path));
    }

    [Fact]
    public void Log_keeps_the_line_until_the_file_can_be_written()
    {
        // Файл занят так, что не пишется вовсе: строка ждёт в памяти и уходит со следующим Append.
        var path = Path.Combine(_dir, "busy.log");
        using (new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read))
            LogFile.Append(path, "kept\n");

        LogFile.Append(path, "next\n");

        var text = File.ReadAllText(path);
        Assert.Contains("kept", text);
        Assert.Contains("next", text);
    }

    [Fact]
    public async Task Log_parallel_appends_do_not_lose_lines()
    {
        // Два окна пишут в один файл: замок держит и запись, и ротацию.
        var path = Path.Combine(_dir, "parallel.log");
        await Task.WhenAll(Enumerable.Range(0, 2).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
                LogFile.Append(path, $"{worker}:{i}\n", long.MaxValue);
        })));

        var lines = File.ReadAllLines(path);
        Assert.Equal(400, lines.Length);
    }

    [Fact]
    public void Log_append_creates_the_directory()
    {
        var path = Path.Combine(_dir, "nested", "launcher.log");

        LogFile.Append(path, "hello\n");

        Assert.Contains("hello", File.ReadAllText(path));
    }
}
