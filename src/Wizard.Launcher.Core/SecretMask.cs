// layer: backend | responsibility: shortening secrets so logs never carry the full value; log rotation
namespace Wizard.Launcher;

// Маска секрета для логов: края нужны, чтобы отличать токены, середина — нет.
internal static class SecretMask
{
    public static string Token(string? token)
    {
        if (string.IsNullOrEmpty(token))
            return "";
        if (token.Length <= 10)
            return token;
        return token[..6] + "…" + token[^4..];
    }

    // HWID — стабильный идентификатор, но 64 символа в каждой строке лога не нужны.
    public static string Hwid(string? hwid)
    {
        if (string.IsNullOrEmpty(hwid))
            return "";
        if (hwid.Length <= 12)
            return hwid;
        return hwid[..8] + "…";
    }
}

// Лог с ротацией: 1 МБ на файл, три старых. Одно место на оба лога, чтобы они не разъезжались.
internal static class LogFile
{
    public const long Limit = 1024 * 1024;
    public const int Keep = 3;

    // Строки, которые не удалось записать (файл занят): уходят со следующим Append, а не теряются.
    private static readonly Dictionary<string, List<string>> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    // Один лог пишут все окна сразу: без общего замка ротация рвёт чужие поколения.
    private const string MutexName = @"Local\WizardLauncherLog";

    public static void Append(string path, string line, long limit = Limit)
    {
        using var mutex = new Mutex(false, MutexName);
        var held = false;
        try
        {
            try
            {
                held = mutex.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                // Владелец умер, не отпустив замок — владение уже наше.
                held = true;
            }

            lock (Gate)
            {
                if (!Pending.TryGetValue(path, out var pending))
                    Pending[path] = pending = [];

                pending.Add(line);
                try
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return;
                }

                // Ротация отдельно: читатель, держащий файл, ломает Move, но не Append.
                // Тогда пишем в текущий файл без ротации, а строку не теряем.
                try
                {
                    Rotate(path, limit);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Ротацию повторим на следующем вызове.
                }

                try
                {
                    File.AppendAllText(path, string.Concat(pending));
                    pending.Clear();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Файл занят целиком — строки остаются в памяти до следующего Append.
                }
            }
        }
        finally
        {
            if (held)
                mutex.ReleaseMutex();
        }
    }

    private static void Rotate(string path, long limit)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < limit)
            return;

        var oldest = path + "." + Keep;
        if (File.Exists(oldest))
            File.Delete(oldest);

        for (var i = Keep - 1; i >= 1; i--)
        {
            var from = path + "." + i;
            if (File.Exists(from))
                File.Move(from, path + "." + (i + 1), true);
        }

        File.Move(path, path + ".1", true);
    }
}
