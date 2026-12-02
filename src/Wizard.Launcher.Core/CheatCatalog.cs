// layer: game | responsibility: cheat folder scan, file hashes and the settings sidecar
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wizard.Launcher;

/// <summary>
/// Один DLL в папке читов. Ничего не загружает — только описывает файл.
/// <see cref="Contract"/> и <see cref="MinEngine"/> пока заполняются пустыми: их читает
/// проверка совместимости в 6.7, поэтому поля держим в паспорте уже сейчас.
/// </summary>
public sealed record CheatEntry(
    string Id,
    string Name,
    string FileName,
    string FullPath,
    long Size,
    string? Version,
    string Sha256,
    bool Signed,
    bool HasContract,
    string? Contract,
    string? MinEngine,
    string State = "unpinned",
    string PackageRoot = "",
    string PackageKind = "managed",
    bool Trusted = false);

/// <summary>
/// Один чит как пакет: один файл или папка с cheat.json. Root — где искать зависимости,
/// Kind — стандарт загрузки, Trusted — первый ли это производитель (обход гейта C6).
/// </summary>
public sealed record CheatPackage(
    string Id,
    string EntryPath,
    string Root,
    string Kind,
    bool Trusted,
    string? MinEngine)
{
    public static CheatPackage FromSingleFile(string path, bool? trusted = null)
    {
        var full = Path.GetFullPath(path);
        return new CheatPackage(
            Path.GetFileNameWithoutExtension(full),
            full,
            Path.GetDirectoryName(full)!,
            "managed",
            trusted ?? IsFirstPartyName(Path.GetFileNameWithoutExtension(full)),
            null);
    }

    public static bool IsFirstPartyName(string name) =>
        name.StartsWith("Wizard.", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("wizard-", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Настройки патчера: мастер-флаг, показ и выбор следующего запуска, эталонные хеши.
/// Пины живут здесь, а не в профиле: файл один на установку, профилей много.
/// </summary>
public sealed record CheatSettings(
    string? Selected,
    IReadOnlyList<string> Enabled,
    bool Master = true,
    IReadOnlyDictionary<string, string>? Pins = null);

/// <summary>
/// Папка читов и её сайдкары. Список — единственный источник правды о том, что можно включить:
/// файлы в папке, ничего из реестра и ничего из localStorage.
/// </summary>
public sealed class CheatCatalog
{
    private const int Version = 2;

    private readonly string _folder;
    private readonly string _settingsPath;
    private readonly object _lock = new();

    // Гейт по файлу настроек, общий на процесс: миграцию на чтении запускают и родитель,
    // и дочерний процесс, и HTTP-поток — через разные экземпляры каталога.
    private static readonly ConcurrentDictionary<string, Mutex> SettingsGates = new(StringComparer.OrdinalIgnoreCase);

    public CheatCatalog(string folder, string settingsPath)
    {
        _folder = folder;
        _settingsPath = settingsPath;
    }

    public string Folder => _folder;

    /// <summary>Куда писать диагностику чтения настроек (в дочернем процессе — patcher.log).</summary>
    public Action<string>? Log { get; set; }

    // Папка создаётся при первом обращении: пустая папка — валидное состояние, ошибка — нет.
    // pins = null значит «эталонов нет», поэтому каждый файл честно получает State = "unpinned".
    // Вызывающий, которому важен State, обязан передать settings.Pins (LaunchPlan, /patcher/dlls);
    // остальные (select, enabled, open-folder) State не читают.
    public List<CheatEntry> Scan(IReadOnlyDictionary<string, string>? pins = null)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_folder);
            var list = new List<CheatEntry>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Порядок перебора фиксирован по имени файла: при совпадении id побеждает первый,
            // и назначенный суффикс не «переезжает» между сканами.
            var files = Directory.EnumerateFiles(_folder, "*.dll")
                .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p, StringComparer.Ordinal);

            foreach (var path in files)
            {
                // Один нечитаемый файл (занят игрой, антивирус, недокачан) не должен валить весь список.
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length == 0)
                        continue;

                    // Зависимости чужих модулей (Cypher → 0Harmony) лежат рядом, но это не читы:
                    // попадание в список и LoadFrom до Main роняет GameController.
                    var depName = Path.GetFileNameWithoutExtension(info.Name);
                    if (depName.Equals("0Harmony", StringComparison.OrdinalIgnoreCase)
                        || depName.Equals("HarmonyLib", StringComparison.OrdinalIgnoreCase)
                        || depName.Equals("cimgui", StringComparison.OrdinalIgnoreCase)
                        || depName.Equals("ImGuiImpl", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var hash = Hash(path);
                    var version = ReadVersion(path);
                    var sidecar = ReadSidecar(path, hash, version);
                    var id = sidecar?.Id ?? Slug(Path.GetFileNameWithoutExtension(path));
                    var name = sidecar?.Name ?? Path.GetFileNameWithoutExtension(path);

                    // Slug теряет различия («a b.dll» и «a-b.dll» дают один id): разводим суффиксом,
                    // иначе два файла делят один пин и один тумблер.
                    if (!used.Add(id))
                    {
                        var baseId = id;
                        for (var suffix = 2; !used.Add(id = $"{baseId}-{suffix}"); suffix++)
                        {
                            // Пустое тело: счётчик в заголовке цикла.
                        }

                        Log?.Invoke($"cheat {info.Name}: id «{baseId}» уже занят — назначен «{id}»");
                    }

                    var (signed, hasContract) = ReadPeFlags(path);
                    list.Add(new CheatEntry(
                        id,
                        name,
                        info.Name,
                        info.FullName,
                        info.Length,
                        version,
                        hash,
                        signed,
                        hasContract,
                        sidecar?.Contract,
                        sidecar?.MinEngine,
                        StateOf(pins, id, hash),
                        "",
                        "managed",
                        CheatPackage.IsFirstPartyName(id)
                        || CheatPackage.IsFirstPartyName(Path.GetFileNameWithoutExtension(info.Name))));
                }
                catch (Exception)
                {
                    // Файл пропускается до следующего обновления списка.
                }
            }

            // Папка становится пакетом только при явном cheat.json: авто-детект папки без
            // манифеста executил бы чужой код без согласия пользователя (C6).
            var dirs = Directory.EnumerateDirectories(_folder)
                .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p, StringComparer.Ordinal);
            foreach (var dirPath in dirs)
            {
                var manifestPath = Path.Combine(dirPath, "cheat.json");
                if (!File.Exists(manifestPath))
                    continue;

                PackageManifest? manifest;
                try
                {
                    manifest = JsonSerializer.Deserialize<PackageManifest>(
                        File.ReadAllText(manifestPath), JsonOpts.Api);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or JsonException or ArgumentException)
                {
                    Log?.Invoke($"cheat {Path.GetFileName(dirPath)}: битый cheat.json — папка пропущена ({ex.Message})");
                    continue;
                }

                if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id)
                    || string.IsNullOrWhiteSpace(manifest.Entry))
                    continue;

                var rootFull = Path.GetFullPath(dirPath);
                var entryPath = Path.GetFullPath(Path.Combine(rootFull, manifest.Entry));
                var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                    ? rootFull
                    : rootFull + Path.DirectorySeparatorChar;
                if (!entryPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(entryPath))
                {
                    Log?.Invoke($"cheat {manifest.Id}: нет файла {manifest.Entry}");
                    continue;
                }

                // Симлинк/джанкшн внутри папки не должен увести резолв наружу.
                try
                {
                    var target = new FileInfo(entryPath).ResolveLinkTarget(returnFinalTarget: true);
                    if (target is not null)
                    {
                        var resolved = Path.GetFullPath(target.FullName);
                        if (!resolved.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        {
                            Log?.Invoke($"cheat {manifest.Id}: файл вне папки пакета");
                            continue;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log?.Invoke($"cheat {manifest.Id}: файл вне папки пакета ({ex.Message})");
                    continue;
                }

                var id = manifest.Id;
                if (!used.Add(id))
                {
                    var baseId = id;
                    for (var suffix = 2; !used.Add(id = $"{baseId}-{suffix}"); suffix++)
                    {
                        // Пустое тело: счётчик в заголовке цикла.
                    }

                    Log?.Invoke($"cheat {Path.GetFileName(entryPath)}: id «{baseId}» уже занят — назначен «{id}»");
                }

                var info = new FileInfo(entryPath);
                var hash = Hash(entryPath);
                list.Add(new CheatEntry(
                    id,
                    string.IsNullOrWhiteSpace(manifest.Name) ? id : manifest.Name,
                    Path.GetFileName(entryPath),
                    entryPath,
                    info.Length,
                    null,
                    hash,
                    false,
                    false,
                    null,
                    manifest.MinEngine,
                    StateOf(pins, id, hash),
                    rootFull,
                    string.IsNullOrWhiteSpace(manifest.Kind) ? "managed" : manifest.Kind,
                    IsTrusted(manifest, entryPath)));
            }

            list.Sort((a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
            return list;
        }
    }

    public CheatSettings Load()
    {
        lock (_lock)
        {
            var missing = !File.Exists(_settingsPath);
            StoredSettings? stored = null;
            var unreadable = false;
            try
            {
                if (!missing)
                    stored = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(_settingsPath), JsonOpts.Api);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                // Битый файл не переписываем и не перепиновываем: эталонов нет — всё честно «unpinned».
                unreadable = true;
                Log?.Invoke($"patcher.json не читается: {ex.Message}");
            }

            var version = stored?.Version ?? 1;

            // Пины на чтение появляются только там, где их заведомо не может быть: файла нет
            // или он v1. У v2 пины — ровно записанное, включая пустой набор; у битого — ничего.
            IReadOnlyDictionary<string, string> pins;
            if (missing || (!unreadable && version < 2))
                pins = CurrentPins();
            else if (unreadable)
                pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            else
                pins = stored?.Pins is { } map
                    ? new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var settings = new CheatSettings(
                string.IsNullOrWhiteSpace(stored?.Selected) ? null : stored!.Selected,
                stored?.Enabled ?? [],
                stored?.Master ?? true,
                pins);

            if (unreadable)
                BackupUnreadable();
            else if (missing || version < 2)
            {
                // Пишем под гейтом: второй контекст увидит уже готовый v2 и не станет писать.
                var gate = SettingsGate();
                var owned = false;
                try
                {
                    try
                    {
                        owned = gate.WaitOne(TimeSpan.FromSeconds(5));
                    }
                    catch (AbandonedMutexException)
                    {
                        // Владелец умер, не отпустив гейт: он наш, пишем.
                        owned = true;
                    }

                    if (owned)
                        TrySave(settings);
                }
                finally
                {
                    if (owned)
                        gate.ReleaseMutex();
                }
            }

            return settings;
        }
    }

    public void Save(CheatSettings settings)
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var payload = JsonSerializer.Serialize(
                new StoredSettings(
                    Version,
                    settings.Master,
                    settings.Selected,
                    [.. settings.Enabled],
                    settings.Pins is null ? null : new Dictionary<string, string>(settings.Pins, StringComparer.OrdinalIgnoreCase)),
                JsonOpts.Api);

            // Свой tmp на каждую запись: проигравший гонку не удалит чужой файл.
            var tmp = _settingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, payload);
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        File.Move(tmp, _settingsPath, true);
                        return;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Другой контекст мог занять целевой файл — короткая пауза и ещё раз.
                        if (attempt >= 2)
                            throw;
                        if (!File.Exists(tmp))
                            File.WriteAllText(tmp, payload);
                        Thread.Sleep(20);
                    }
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Осиротевший tmp не критичен.
                }
            }
        }
    }

    /// <summary>
    /// Атомарная правка настроек: чтение, изменение и запись под одним замком.
    /// Без неё два параллельных обработчика читают одно состояние и теряют запись друг друга.
    /// </summary>
    public CheatSettings Update(Func<CheatSettings, CheatSettings> mutate) => Update(mutate, out _);

    /// <summary>То же, но сообщает, записался ли файл настроек.</summary>
    public CheatSettings Update(Func<CheatSettings, CheatSettings> mutate, out bool saved)
    {
        lock (_lock)
        {
            // Load/Save берут тот же замок реентерабельно на этом же потоке.
            var next = mutate(Load());
            saved = TrySave(next);
            return next;
        }
    }

    /// <summary>Перепиновать один файл: эталоном становится его текущий хеш.</summary>
    public CheatSettings Pin(CheatSettings settings, string id)
    {
        var entry = Scan().FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        var pins = new Dictionary<string, string>(
            settings.Pins ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        if (entry is not null)
            pins[entry.Id] = entry.Sha256;
        return settings with { Pins = pins };
    }

    /// <summary>Убирает из выбора и из пинов то, чего больше нет в папке.</summary>
    public CheatSettings Prune(CheatSettings settings, IReadOnlyCollection<CheatEntry> entries)
    {
        var ids = entries.Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var enabled = settings.Enabled.Where(ids.Contains).ToList();
        var selected = settings.Selected is not null && ids.Contains(settings.Selected) ? settings.Selected : null;
        // Пин исчезнувшего файла не нужен, а пин занятого (скан его пропустил) — нужен.
        var pins = settings.Pins?
            .Where(pair => ids.Contains(pair.Key) || ExistsOnDisk(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        return settings with { Selected = selected, Enabled = enabled, Pins = pins };
    }

    /// <summary>
    /// Есть ли в папке файл с таким id. Смотрит имена и сайдкары и не открывает сами DLL,
    /// поэтому переживает файл, занятый игрой или антивирусом.
    /// </summary>
    private bool ExistsOnDisk(string id)
    {
        try
        {
            if (!Directory.Exists(_folder))
                return false;

            foreach (var path in Directory.EnumerateFiles(_folder, "*.dll"))
            {
                if (string.Equals(Slug(Path.GetFileNameWithoutExtension(path)), id, StringComparison.OrdinalIgnoreCase))
                    return true;

                var sidecar = path + ".cheat.json";
                try
                {
                    if (!File.Exists(sidecar))
                        continue;
                    var parsed = JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(sidecar), JsonOpts.Api);
                    if (parsed is not null && string.Equals(parsed.Id, id, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch
                {
                    // Битая пара «файл-сайдкар» — считаем, что файла нет.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Папка не читается целиком — пины не трогаем.
            return true;
        }

        return false;
    }

    /// <summary>Один чит по id. Сканирует папку заново: id — не имя файла.</summary>
    public CheatEntry? Find(string? id)    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        return Scan().FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Путь по id с проверкой, что резолв не ушёл из папки читов. Симлинк/джанкшн внутри папки
    /// разрешается до конечной цели: граница папки важнее, ссылка наружу считается выходом.
    /// </summary>
    public string? Resolve(string? id)
    {
        var entry = Find(id);
        if (entry is null)
            return null;

        // GetFullPath сохраняет хвостовой разделитель — срезаем его, иначе префикс не совпадёт.
        var root = Path.GetFullPath(_folder);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
            root += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(entry.FullPath);

        try
        {
            var target = new FileInfo(full).ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null)
                full = Path.GetFullPath(target.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ссылку не разрешить — проверяем исходный путь, как обычный файл.
        }

        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>Пакет по id: тот же резолв, но с корнем папки и стандартом загрузки.</summary>
    public CheatPackage? ResolvePackage(string? id)
    {
        var entry = Find(id);
        if (entry is null)
            return null;

        var path = Resolve(id);
        if (path is null)
            return null;

        return new CheatPackage(
            entry.Id,
            path,
            entry.PackageRoot.Length > 0 ? entry.PackageRoot : Path.GetDirectoryName(path)!,
            entry.PackageKind,
            entry.Trusted,
            entry.MinEngine);
    }

    private Dictionary<string, string> CurrentPins()
    {
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Scan())
            pins[entry.Id] = entry.Sha256;
        return pins;
    }

    public bool TrySave(CheatSettings settings)
    {
        try
        {
            Save(settings);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Файл настроек не записался — значения всё равно уходят в память.
            Log?.Invoke($"patcher.json не записался: {ex.Message}");
            return false;
        }
    }

    private Mutex SettingsGate() => SettingsGates.GetOrAdd(_settingsPath, static path =>
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..16];
        return new Mutex(initiallyOwned: false, "Local\\wizard-patcher-" + hash);
    });

    // Битый файл оставляем как есть, но копируем рядом: его содержимое ещё может пригодиться.
    private void BackupUnreadable()
    {
        try
        {
            File.Copy(_settingsPath, _settingsPath + ".bak", true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Копия не критична.
        }
    }

    private sealed record StoredSettings(
        int? Version,
        bool? Master,
        string? Selected,
        List<string>? Enabled,
        Dictionary<string, string>? Pins);

    private sealed record Sidecar(
        string Id,
        string Name,
        string? Version,
        string? Sha256,
        string? Contract,
        string? MinEngine);

    /// <summary>Манифест папки-пакета: id, имя, главный DLL и стандарт загрузки.</summary>
    private sealed record PackageManifest(
        string Id,
        string Name,
        string Entry,
        string? Kind = "managed",
        bool Trusted = false,
        string? MinEngine = null);

    private static bool IsTrusted(PackageManifest manifest, string entryPath) =>
        manifest.Trusted
        || CheatPackage.IsFirstPartyName(manifest.Id)
        || CheatPackage.IsFirstPartyName(Path.GetFileNameWithoutExtension(entryPath));

    private Sidecar? ReadSidecar(string path, string sha256, string? version)
    {
        var sidecar = path + ".cheat.json";
        try
        {
            if (File.Exists(sidecar))
            {
                var parsed = JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(sidecar), JsonOpts.Api);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.Id))
                    return parsed;
            }
        }
        catch
        {
            // Битый сайдкар — перезапишем ниже.
        }

        // Сайдкар пишется один раз на новый файл и служит для стабильного id, имени и паспорта файла.
        try
        {
            var fresh = new Sidecar(
                Slug(Path.GetFileNameWithoutExtension(path)),
                Path.GetFileNameWithoutExtension(path),
                version,
                sha256,
                null,
                null);
            File.WriteAllText(sidecar, JsonSerializer.Serialize(fresh, JsonOpts.Api));
            return fresh;
        }
        catch
        {
            return null;
        }
    }

    private static string Slug(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '-');

        var slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "cheat" : slug;
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string StateOf(IReadOnlyDictionary<string, string>? pins, string id, string hash)
    {
        // Эталон больше не гейт: файл без пина грузится так же, как закреплённый.
        // State остаётся подсказкой в UI и строкой в логе, а не блокировкой запуска.
        if (pins is null || !pins.TryGetValue(id, out var pin))
            return "ok";
        return string.Equals(pin, hash, StringComparison.OrdinalIgnoreCase) ? "ok" : "changed";
    }

    /// <summary>Текущий хеш файла — тот же, что считает скан.</summary>
    public static string HashOf(string path) => Hash(path);

    private static string? ReadVersion(string path)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(path).FileVersion;
        }
        catch
        {
            return null;
        }
    }

    // Один проход по PE: есть ли таблица сертификатов и есть ли в метаданных наш интерфейс.
    private static (bool Signed, bool HasContract) ReadPeFlags(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            var signed = pe.PEHeaders.PEHeader?.CertificateTableDirectory.Size > 0;

            if (!pe.HasMetadata)
                return (signed, false);

            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                foreach (var implHandle in type.GetInterfaceImplementations())
                {
                    var impl = reader.GetInterfaceImplementation(implHandle);
                    if (NameOf(reader, impl.Interface) == "IWizardPlugin")
                        return (signed, true);
                }
            }

            return (signed, false);
        }
        catch
        {
            return (false, false);
        }
    }

    private static string? NameOf(MetadataReader reader, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.TypeReference => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)handle).Name),
        HandleKind.TypeDefinition => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)handle).Name),
        _ => null
    };
}
