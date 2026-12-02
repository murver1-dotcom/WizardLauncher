// layer: game | responsibility: engine and content download, signature check and unpack; also ZipExtract
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NSec.Cryptography;

namespace Wizard.Launcher;

public static class EngineSignature
{
    public static readonly string[] PublicKeys = [KnownUrls.WizardsEnginePublicKeyPem];

    public static bool VerifyAny(byte[] data, string signatureHex)
    {
        byte[] signature;
        try
        {
            signature = Convert.FromHexString(signatureHex);
        }
        catch (FormatException)
        {
            return false;
        }

        foreach (var pem in PublicKeys)
        {
            var key = PublicKey.Import(
                SignatureAlgorithm.Ed25519,
                System.Text.Encoding.ASCII.GetBytes(pem),
                KeyBlobFormat.PkixPublicKeyText);
            if (SignatureAlgorithm.Ed25519.Verify(key, data, signature))
                return true;
        }

        return false;
    }
}

public sealed class ContentCache
{
    private readonly HttpClient _http;
    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Гейт на каждый файл контента: два окна одного сервера не должны
    // одновременно создавать один и тот же .partial (IO-гонка, видна в логе).
    private readonly Dictionary<string, SemaphoreSlim> _contentGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _contentGateLock = new();
    public string Root => _root;

    public ContentCache(HttpClient http, string dataDirectory)
    {
        _http = http;
        _root = dataDirectory;
        Directory.CreateDirectory(Path.Combine(_root, "engines"));
        Directory.CreateDirectory(Path.Combine(_root, "content"));
        Directory.CreateDirectory(Path.Combine(_root, "profiles"));
    }

    public async Task<string> PrepareEngineAsync(GameServerInfo info, Guid profileId, Action<string> progress, CancellationToken cancellationToken, HttpClient? http = null)
    {
        // Локальная сборка движка (дев-сервер): годится только для своей версии.
        // Чужой сервер объявит свою — тогда идём в манифесты, иначе падает проверка IL.
        var local = Environment.GetEnvironmentVariable("WIZARD_ENGINE_DIR");
        if (!string.IsNullOrWhiteSpace(local) && Directory.Exists(local)
            && (string.IsNullOrWhiteSpace(info.EngineVersion) || LocalEngineMatches(local, info.EngineVersion)))
            return await PrepareLocalEngineAsync(local, profileId, progress, cancellationToken);

        // Dev servers advertise engine_version=local-dev — CDN has no such build.
        // Prefer WIZARD_ENGINE_DIR, else Content.Client / Robust.Client beside the live server exe.
        if (string.Equals(info.EngineVersion, "local-dev", StringComparison.OrdinalIgnoreCase))
        {
            var discovered = DiscoverLocalDevEngine();
            if (discovered != null)
            {
                progress("Беру локальный движок…");
                return await PrepareLocalEngineAsync(discovered, profileId, progress, cancellationToken);
            }

            throw new ApiException(409, "engine_missing",
                "Dev-сервер (local-dev): задай WIZARD_ENGINE_DIR на папку с Robust.Client.dll (обычно bin\\Content.Client).");
        }

        if (string.IsNullOrWhiteSpace(info.EngineVersion))
            throw new ApiException(409, "engine_missing", "Сервер не сообщил версию движка.");

        progress("Ищу сборку движка…");
        var build = await FindBuildAsync(info.EngineVersion, cancellationToken, http);
        if (build.Insecure)
            throw new ApiException(409, "engine_insecure", "Эта версия движка помечена как небезопасная.");

        var cacheDir = Path.Combine(_root, "engines", Safe(build.Version));
        var stampPath = cacheDir + ".sha256";
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var expected = build.Sha256?.Trim();
            var ready = Directory.Exists(cacheDir)
                        && File.Exists(stampPath)
                        && (expected == null || File.ReadAllText(stampPath).Trim().Equals(expected, StringComparison.OrdinalIgnoreCase));
            if (!ready)
            {
                // Official SS14.Launcher already has engines\{version}.zip — reuse before CDN.
                var foreignZip = ForeignLauncherCache.FindEngineZip(build.Version);
                if (foreignZip != null)
                {
                    progress("Беру движок из кэша официального лаунчера…");
                    try
                    {
                        var bytes = await File.ReadAllBytesAsync(foreignZip, cancellationToken);
                        var hash = Convert.ToHexString(SHA256.HashData(bytes));
                        var hashOk = expected == null || hash.Equals(expected, StringComparison.OrdinalIgnoreCase);
                        var allowUnsigned = Environment.GetEnvironmentVariable("WIZARD_ENGINE_ALLOW_UNSIGNED") == "1";
                        var multiverseBuild = hashOk && build.Version.StartsWith("mv-", StringComparison.OrdinalIgnoreCase);
                        // Same sha256 as wizards manifest → trust without re-checking CDN signature.
                        var trusted = hashOk && (expected != null
                                                 || EngineSignature.VerifyAny(bytes, build.Signature)
                                                 || (multiverseBuild && allowUnsigned));
                        if (trusted)
                        {
                            if (Directory.Exists(cacheDir))
                                Directory.Delete(cacheDir, recursive: true);
                            ZipExtract.Extract(foreignZip, cacheDir);
                            await File.WriteAllTextAsync(stampPath, hash, cancellationToken);
                            ready = true;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        progress($"Чужой движок не подошёл ({ex.GetType().Name}), качаю…");
                        ready = false;
                    }
                }
            }

            if (!ready)
            {
                progress("Скачиваю движок…");
                var zipPath = cacheDir + ".zip";
                try
                {
                    var hash = await DownloadAsync(build.Url, zipPath, progress, "движок", cancellationToken, http);
                    if (expected != null && !hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
                        throw new ApiException(502, "engine_signature", "Хеш архива движка не совпал с манифестом.");

                    var hashMatchesManifest = expected != null && hash.Equals(expected, StringComparison.OrdinalIgnoreCase);
                    var multiverseBuild = hashMatchesManifest && build.Version.StartsWith("mv-", StringComparison.OrdinalIgnoreCase);
                    var allowUnsigned = Environment.GetEnvironmentVariable("WIZARD_ENGINE_ALLOW_UNSIGNED") == "1";
                    var bytes = await File.ReadAllBytesAsync(zipPath, cancellationToken);
                    if (!EngineSignature.VerifyAny(bytes, build.Signature)
                        && !(multiverseBuild && allowUnsigned))
                        throw new ApiException(502, "engine_signature",
                            multiverseBuild
                                ? "Подпись mv-движка не совпала — для обхода нужен WIZARD_ENGINE_ALLOW_UNSIGNED=1."
                                : "Подпись архива движка не совпала с известным ключом лаунчера.");

                    if (Directory.Exists(cacheDir))
                        Directory.Delete(cacheDir, recursive: true);
                    ZipExtract.Extract(zipPath, cacheDir);
                    await File.WriteAllTextAsync(stampPath, hash, cancellationToken);
                    File.Delete(zipPath);
                }
                catch
                {
                    // Сетевой сбой или несовпавший хеш/подпись: не оставляем недокачанный
                    // .partial и забракованный .zip. Готовый каталог (ready) не трогаем.
                    TryDelete(zipPath);
                    TryDelete(zipPath + ".partial");
                    throw;
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        var profileDir = Path.Combine(_root, "profiles", profileId.ToString("N"), "engine", Safe(build.Version));
        progress("Готовлю папку профиля…");
        CopyEngine(cacheDir, profileDir);
        return profileDir;
    }

    public async Task<string?> PrepareContentAsync(GameServerInfo info, Uri serverAddress, Action<string> progress, CancellationToken cancellationToken, HttpClient? http = null)
    {
        if (info.Acz)
            throw new ApiException(409, "server_acz", "Сервер использует ACZ и не отдаёт клиент: нужен его собственный лаунчер.");

        // Dev local-servers: prefer pack client.zip (or :8000 served by LocalServerHost) over a dead CDN URL.
        // Never reuse a URL-hash cache of http://127.0.0.1:8000/client.zip when the server advertises no hash —
        // that zip is often a stale leftover and fails Robust IL verify against the live Content.Client.
        if (string.Equals(info.EngineVersion, "local-dev", StringComparison.OrdinalIgnoreCase)
            || Ss14Uris.IsLoopback(serverAddress.ToString()))
        {
            foreach (var pack in EnumerateLocalServerPacks())
                LocalServerHost.EnsurePackClientZip(pack);

            var localZip = FindLocalDevClientZip(info.DownloadUrl);
            if (localZip != null)
            {
                progress("Беру локальный client.zip…");
                return localZip;
            }

            // Local/loopback must not fall through to another pack's zip or a random CDN cache.
            throw new ApiException(409, "client_zip_missing",
                "У локальной сборки нет client.zip рядом с Content.Server (нужен Assemblies+Resources). Slim-релиз GitHub его не кладёт — нужен fat publish (WIZARD_INCLUDE_LARGE_CLIENT_ZIP=1) или client.zip в local-servers\\<пак>.");
        }

        // Already downloaded in Wizard AppData / older install, or official content.db.
        if (TryReuseLocalContentZip(info, progress, out var cachedZip))
            return cachedZip;
        if (TryImportForeignContent(info, progress, out var foreignPath))
            return foreignPath;

        // Приватные CDN (Robust.Cdn) отдают архив клиента по 401: он закрыт Basic-авторизацией,
        // а дельта-скачивание по манифесту — нет. Поэтому манифест идёт первым, если сервер его объявил.
        if (HasManifest(info))
        {
            try
            {
                return await PrepareContentFromManifestAsync(info, progress, cancellationToken, http);
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or JsonException
                                           or InvalidDataException or EndOfStreamException)
            {
                // Манифест мог не отдаться (старый CDN, обрыв): пробуем обычный архив.
                progress("Манифест не сработал, пробую архив клиента…");
                LogFile.Append(Path.Combine(_root, "content-download.log"),
                    $"{DateTimeOffset.UtcNow:u} манифест {info.ManifestUrl} -> {ex.GetType().Name}: {ex.Message}{Environment.NewLine}");
            }
        }

        var url = info.DownloadUrl;
        if (string.IsNullOrWhiteSpace(url))
            url = new Uri(Ss14Uris.ApiBase(serverAddress), "client.zip").ToString();

        var name = string.IsNullOrWhiteSpace(info.Hash) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url))) : info.Hash.Trim();
        var path = Path.Combine(_root, "content", Safe(name) + ".zip");
        if (File.Exists(path) && IsUsableZip(path, info.Hash))
            return path;

        if (TryImportForeignContent(info, progress, out var foreignZipPath) && File.Exists(foreignZipPath))
            return foreignZipPath;

        // Гейт на конкретный файл: параллельный запуск двух окон одного сервера
        // ждёт завершения чужой скачки, а не гоняется за одним .partial.
        SemaphoreSlim gate;
        lock (_contentGateLock)
        {
            if (!_contentGates.TryGetValue(path, out var existing))
            {
                existing = new SemaphoreSlim(1, 1);
                _contentGates[path] = existing;
            }

            gate = existing;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            // Пока мы ждали, другой запрос мог уже скачать этот же архив.
            if (File.Exists(path) && IsUsableZip(path, info.Hash))
                return path;

            progress("Скачиваю клиент…");
            try
            {
                var hash = await DownloadAsync(url, path, progress, "клиент", cancellationToken, http);
                if (!string.IsNullOrWhiteSpace(info.Hash) && !hash.Equals(info.Hash.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new ApiException(502, "content_hash", "Хеш архива клиента не совпал с /info.");
                // Без хеша от сервера любой 200 (в т.ч. HTML-ошибка) считался бы успехом.
                if (string.IsNullOrWhiteSpace(info.Hash) && !IsZip(path))
                    throw new ApiException(502, "download_failed", "Сервер отдал не архив клиента.");
            }
            catch
            {
                // Сбой сети или несовпавший хеш: не оставляем битый или недокачанный архив.
                TryDelete(path);
                TryDelete(path + ".partial");
                throw;
            }
        }
        finally
        {
            gate.Release();
        }

        return path;
    }

    private static readonly System.Text.Encoding ManifestEncoding = new System.Text.UTF8Encoding(false);

    private static bool HasManifest(GameServerInfo info) =>
        !string.IsNullOrWhiteSpace(info.ManifestUrl)
        && !string.IsNullOrWhiteSpace(info.ManifestDownloadUrl)
        && !string.IsNullOrWhiteSpace(info.ManifestHash);

    // Дельта-скачивание по манифесту: только нужные блобы одним POST, каждый сверяется BLAKE2b.
    // Результат складываем в обычный zip — загрузчик монтирует контент тем же путём.
    private async Task<string> PrepareContentFromManifestAsync(GameServerInfo info, Action<string> progress,
        CancellationToken cancellationToken, HttpClient? http)
    {
        var client = http ?? _http;
        var manifestHash = info.ManifestHash!.Trim().ToUpperInvariant();
        var path = Path.Combine(_root, "content", Safe(manifestHash) + ".zip");
        if (File.Exists(path) && IsZip(path))
            return path;
        if (TryImportForeignContent(info, progress, out var imported) && IsZip(imported))
            return imported;

        SemaphoreSlim gate;
        lock (_contentGateLock)
        {
            if (!_contentGates.TryGetValue(path, out var existing))
            {
                existing = new SemaphoreSlim(1, 1);
                _contentGates[path] = existing;
            }

            gate = existing;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(path) && IsZip(path))
                return path;

            progress("Скачиваю манифест…");
            var (manifestBytes, contentClient) = await FetchManifestFastestAsync(
                client, info.ManifestUrl!, progress, cancellationToken);

            var actual = Convert.ToHexString(NSec.Cryptography.HashAlgorithm.Blake2b_256.Hash(manifestBytes));
            if (!actual.Equals(manifestHash, StringComparison.OrdinalIgnoreCase))
                throw new ApiException(502, "content_hash", "Хеш манифеста клиента не совпал с /info.");

            var entries = ReadManifest(manifestBytes);
            await CheckDownloadProtocolAsync(contentClient, info.ManifestDownloadUrl!, cancellationToken);

            // Качаем в папку, а не прямо в zip: обрыв не обнуляет прогресс, а следующий
            // запуск добирает только отсутствующие файлы. Zip собираем в конце локально.
            var work = Path.Combine(_root, "content", Safe(manifestHash) + ".parts");
            Directory.CreateDirectory(work);
            var partial = path + ".partial";
            progress("Скачиваю клиент…");
            try
            {
                var attempt = 0;
                // Near the end, one multi-file POST can hang the whole stream (runtime: 3-file
                // batch idle for full ReadTimeout, then retry same 3). Fall back to 1-file
                // sequential downloads on the same client that won the manifest race.
                var batchSize = 16;
                while (true)
                {
                    var missing = MissingIndexes(entries, work);
                    if (missing.Count == 0)
                        break;

                    attempt++;
                    try
                    {
                        var meter = new TransferMeter(progress, "клиент", missing.Count);

                        // Tail/stragglers: finish one-by-one with live progress, no idle abort,
                        // and unlimited reconnect (completed files stay in .parts).
                        if (missing.Count <= 32)
                        {
                            batchSize = 1;
                            progress($"Докачиваю остаток: {missing.Count} файл(ов)…");
                            for (var i = 0; i < missing.Count; i++)
                            {
                                await DownloadStragglerFileAsync(
                                    contentClient, info.ManifestDownloadUrl!, entries, missing[i], work,
                                    ordinal: i + 1, totalLeft: missing.Count, progress, cancellationToken);
                            }

                            // Re-scan; do not assume every part landed.
                            continue;
                        }

                        // Несколько потоков параллельно: CDN отдаёт по файлу за раз,
                        // и один поток упирается в задержку сети на каждом файле.
                        // Замер на этом CDN: 1 поток ~200 КБ/с, 8 ~680, 16 ~740.
                        // Общая очередь сама балансирует: кто освободился, тот берёт следующий файл.
                        var queue = new System.Collections.Concurrent.ConcurrentQueue<int>(missing);
                        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => DownloadWorkerAsync(
                            contentClient, info.ManifestDownloadUrl!, entries, queue, work,
                            onFile: meter.OnFile,
                            cancellationToken, batchSize,
                            onBytesDelta: meter.OnBytesDelta)));
                        break;
                    }
                    catch (Exception ex) when (IsTransient(ex) && !cancellationToken.IsCancellationRequested)
                    {
                        // CDN рвёт TLS и соединение: повтор доберёт только недостающее.
                        // Пока есть прогресс, попытки не кончаются.
                        var left = MissingIndexes(entries, work).Count;
                        if (left < missing.Count)
                            attempt = 1;
                        if (left > 0 && left <= 32)
                            batchSize = 1;
                        if (attempt >= 5)
                            throw;
                        progress($"Загрузка оборвалась ({ex.GetType().Name}), повторяю… осталось {left}");
                        LogFile.Append(Path.Combine(_root, "content-download.log"),
                            $"{DateTimeOffset.UtcNow:u} клиент обрыв attempt={attempt} left={left}: {ex.Message}{Environment.NewLine}");
                        await Task.Delay(attempt == 1 ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(5), cancellationToken);
                    }
                }

                progress("Собираю архив…");
                TryDelete(partial);
                await ZipPartsAsync(work, entries, partial, cancellationToken);
                if (!IsZip(partial))
                    throw new ApiException(502, "download_failed", "Сервер отдал не архив клиента.");
                File.Move(partial, path, overwrite: true);
                TryDeleteDirectory(work);
            }
            catch
            {
                TryDelete(partial);
                throw;
            }

            return path;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or IOException or EndOfStreamException or TaskCanceledException
        || (ex is ApiException { Code: "download_failed" });

    // When the session hands an egress client, stay on it for the whole content fetch.
    // Racing the shared direct client leaked the home IP to the CDN (audit HIGH #1).
    private async Task<(byte[] Bytes, HttpClient Client)> FetchManifestFastestAsync(HttpClient exit,
        string url, Action<string> progress, CancellationToken cancellationToken)
    {
        var client = exit;
        var bytes = await FetchManifestAsync(client, url, progress, cancellationToken);
        LogFile.Append(Path.Combine(_root, "content-download.log"),
            $"{DateTimeOffset.UtcNow:u} манифест маршрут={(ReferenceEquals(client, _http) ? "напрямую" : "выход профиля")}{Environment.NewLine}");
        return (bytes, client);
    }

    private async Task<byte[]> FetchManifestAsync(HttpClient client, string url, Action<string> progress,
        CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                using var response = await client.GetAsync(url, timeout.Token);
                LogFile.Append(Path.Combine(_root, "content-download.log"),
                    $"{DateTimeOffset.UtcNow:u} манифест {url} -> {(int)response.StatusCode}{Environment.NewLine}");
                if (!response.IsSuccessStatusCode)
                    throw new ApiException(502, "download_failed", $"Сервер не отдал манифест: {(int)response.StatusCode}.");
                return await response.Content.ReadAsByteArrayAsync(timeout.Token);
            }
            catch (Exception ex) when (IsTransient(ex) && !cancellationToken.IsCancellationRequested)
            {
                last = ex;
                if (attempt == 3)
                    break;
                progress("Манифест оборвался, повторяю…");
                await Task.Delay(attempt == 1 ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(5), cancellationToken);
            }
        }

        throw new ApiException(502, "download_failed", $"Не удалось скачать манифест: {last?.Message}");
    }

    private static List<(string Hash, string Path)> ReadManifest(byte[] bytes)
    {
        var lines = ManifestEncoding.GetString(bytes).Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd('\r') != "Robust Content Manifest 1")
            throw new ApiException(502, "download_failed", "Сервер прислал неизвестный манифест.");

        var entries = new List<(string, string)>(lines.Length);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length == 0)
                continue;
            var space = line.IndexOf(' ');
            if (space != 64 || line.Length <= space + 1)
                throw new ApiException(502, "download_failed", "Строка манифеста без хеша и пути.");
            var hash = line[..space];
            if (!hash.All(Uri.IsHexDigit))
                throw new ApiException(502, "download_failed", "В манифесте не hex-хеш.");
            entries.Add((hash.ToUpperInvariant(), line[(space + 1)..]));
        }

        if (entries.Count == 0)
            throw new ApiException(502, "download_failed", "Манифест пуст.");
        return entries;
    }

    private static async Task CheckDownloadProtocolAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Options, url);
            using var response = await client.SendAsync(request, timeout.Token);
            if (!response.Headers.TryGetValues("X-Robust-Download-Min-Protocol", out var minText)
                || !response.Headers.TryGetValues("X-Robust-Download-Max-Protocol", out var maxText))
                return; // Старый CDN без заголовков — пробуем как есть.
            if (!int.TryParse(minText.FirstOrDefault(), out var min) || !int.TryParse(maxText.FirstOrDefault(), out var max))
                return;
            if (min > 1 || max < 1)
                throw new ApiException(502, "download_failed", "Сервер не поддерживает протокол скачивания.");
        }
        catch (HttpRequestException)
        {
            // OPTIONS не обязателен: сам POST покажет, живой ли эндпоинт.
        }
    }

    // Максимальный разумный размер одного файла контента — защита от мусорного заголовка.
    private const int MaxBlobSize = 512 * 1024 * 1024;

    private static List<int> MissingIndexes(List<(string Hash, string Path)> entries, string workDir)
    {
        var missing = new List<int>();
        for (var i = 0; i < entries.Count; i++)
        {
            var name = ZipName(entries[i].Path);
            if (name is null)
                continue;
            var file = DiskPath(workDir, name);
            if (File.Exists(file) && Blake2bMatches(file, entries[i].Hash))
                continue;
            missing.Add(i);
        }

        return missing;
    }

    // Воркер общей очереди: берёт до batchSize файлов и качает их одним POST.
    // Кто освободился — берёт следующий, поэтому тяжёлый файл не держит остальных.
    private async Task DownloadWorkerAsync(HttpClient client, string url,
        List<(string Hash, string Path)> entries, System.Collections.Concurrent.ConcurrentQueue<int> queue,
        string workDir, Action onFile, CancellationToken cancellationToken, int batchSize = 16,
        Action<long>? onBytesDelta = null)
    {
        var limit = Math.Clamp(batchSize, 1, 16);
        var batch = new List<int>(limit);
        while (true)
        {
            batch.Clear();
            while (batch.Count < limit && queue.TryDequeue(out var next))
                batch.Add(next);
            if (batch.Count == 0)
                return;

            await DownloadBatchAsync(client, url, entries, batch, workDir, onFile, cancellationToken,
                idleAbort: true, onBytesDelta: onBytesDelta);
        }
    }

    // Tail path: one file, live UI/log progress, no idle CancelAfter, unlimited reconnect.
    // Completed blobs stay under .parts so a drop only re-fetches this file.
    private async Task DownloadStragglerFileAsync(
        HttpClient client, string url,
        List<(string Hash, string Path)> entries, int index, string workDir,
        int ordinal, int totalLeft, Action<string> progress, CancellationToken cancellationToken)
    {
        var entry = entries[index];
        var shortName = ShortBlobName(entry.Path);
        var attempt = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempt++;
            try
            {
                var started = DateTimeOffset.UtcNow;
                long transferred = 0;
                var lastPaint = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1);
                progress(FormatStragglerProgress(ordinal, totalLeft, shortName, 0, null, 0, attempt));

                await DownloadBatchAsync(
                    client, url, entries, [index], workDir,
                    onFile: () => { },
                    cancellationToken,
                    idleAbort: false,
                    onBlobProgress: (done, totalBytes) =>
                    {
                        transferred = done;
                        var now = DateTimeOffset.UtcNow;
                        if ((now - lastPaint).TotalMilliseconds < 250 && done < totalBytes)
                            return;
                        lastPaint = now;
                        var elapsed = Math.Max(0.001, (now - started).TotalSeconds);
                        var speed = done / elapsed;
                        progress(FormatStragglerProgress(ordinal, totalLeft, shortName, done, totalBytes, speed, attempt));
                    });

                var elapsedTotal = Math.Max(0.001, (DateTimeOffset.UtcNow - started).TotalSeconds);
                progress($"Докачал {ordinal}/{totalLeft}: {shortName} ({FormatBytes(transferred)}, попытка {attempt})");
                LogFile.Append(Path.Combine(_root, "content-download.log"),
                    $"{DateTimeOffset.UtcNow:u} straggler ok {shortName} bytes={transferred} attempt={attempt} s={elapsedTotal:0.0}{Environment.NewLine}");
                return;
            }
            catch (Exception ex) when (IsTransient(ex) && !cancellationToken.IsCancellationRequested)
            {
                progress($"Обрыв {shortName} — переподключение #{attempt} ({ex.GetType().Name})…");
                LogFile.Append(Path.Combine(_root, "content-download.log"),
                    $"{DateTimeOffset.UtcNow:u} straggler reconnect {shortName} attempt={attempt}: {ex.Message}{Environment.NewLine}");
                var delay = attempt == 1
                    ? TimeSpan.FromSeconds(2)
                    : TimeSpan.FromSeconds(Math.Min(30, attempt * 2));
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    private static string ShortBlobName(string path)
    {
        var name = path.Replace('\\', '/');
        var slash = name.LastIndexOf('/');
        return slash >= 0 ? name[(slash + 1)..] : name;
    }

    private static string FormatStragglerProgress(
        int ordinal, int totalLeft, string name, long done, long? total, double bytesPerSec, int attempt)
    {
        var body = FormatTransferProgress(
            $"остаток {ordinal}/{totalLeft}: {name}",
            filesDone: null, filesTotal: null, done, total, bytesPerSec);
        var reconnect = attempt > 1 ? $" · попытка {attempt}" : "";
        return body + reconnect;
    }

    // "Скачиваю клиент: 576/1626 · 128 МБ · 2.4 МБ/с · осталось 410 МБ"
    internal static string FormatTransferProgress(
        string label, int? filesDone, int? filesTotal, long done, long? total, double bytesPerSec)
    {
        var parts = new List<string> { $"Скачиваю {label}" };
        if (filesDone is not null && filesTotal is not null)
            parts[0] += $": {filesDone}/{filesTotal}";
        else if (total is > 0)
            parts[0] += $": {FormatBytes(done)}/{FormatBytes(total.Value)}";
        else if (done > 0)
            parts[0] += $": {FormatBytes(done)}";

        if (bytesPerSec > 0)
            parts.Add($"{FormatBytes((long)bytesPerSec)}/с");

        if (total is > 0 && done < total)
            parts.Add($"осталось {FormatBytes(total.Value - done)}");
        else if (filesDone is not null && filesTotal is not null && filesDone < filesTotal && done > 0 && filesDone > 0)
        {
            // Manifest has no sizes — estimate remaining from average bytes/file so far.
            var avg = done / (double)filesDone.Value;
            var left = (long)(avg * (filesTotal.Value - filesDone.Value));
            if (left > 0)
                parts.Add($"осталось ~{FormatBytes(left)}");
        }

        return string.Join(" · ", parts);
    }

    internal static string FormatBytes(long bytes)
    {
        // Invariant decimals so UI/tests don't flip between 50.00 and 50,00 by locale.
        if (bytes < 1024)
            return $"{bytes} Б";
        if (bytes < 1024 * 1024)
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.0} КБ", bytes / 1024.0);
        if (bytes < 1024L * 1024 * 1024)
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.00} МБ", bytes / (1024.0 * 1024.0));
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.00} ГБ", bytes / (1024.0 * 1024.0 * 1024.0));
    }

    // Shared byte/file counter for parallel CDN workers — paints throttled UI lines.
    private sealed class TransferMeter(Action<string> progress, string label, int filesTotal)
    {
        private long _bytes;
        private int _files;
        private long _lastPaintMs;
        private readonly long _startedMs = Environment.TickCount64;

        public void OnFile()
        {
            Interlocked.Increment(ref _files);
            Paint(force: true);
        }

        public void OnBytesDelta(long delta)
        {
            if (delta > 0)
                Interlocked.Add(ref _bytes, delta);
            Paint(force: false);
        }

        private void Paint(bool force)
        {
            var now = Environment.TickCount64;
            var prev = Interlocked.Read(ref _lastPaintMs);
            if (!force && now - prev < 250)
                return;
            if (Interlocked.CompareExchange(ref _lastPaintMs, now, prev) != prev && !force)
                return;

            var files = Volatile.Read(ref _files);
            var bytes = Interlocked.Read(ref _bytes);
            var speed = bytes / Math.Max(0.001, (now - _startedMs) / 1000.0);
            progress(FormatTransferProgress(label, files, filesTotal, bytes, total: null, speed));
        }
    }

    // Shared HttpClient has no Timeout (large zips). Parallel workers still use a per-chunk
    // idle abort so a dead CDN stream cannot stall Task.WhenAll forever. Stragglers pass
    // idleAbort:false — only the caller's cancellation token may stop them.
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(2);

    private static async Task ReadExactAsync(
        Stream stream, byte[] buffer, CancellationToken cancellationToken,
        bool idleAbort = true, Action<int>? onChunk = null)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            int n;
            if (idleAbort)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                idle.CancelAfter(ReadTimeout);
                n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), idle.Token);
            }
            else
            {
                n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            }

            if (n == 0)
                throw new EndOfStreamException();
            offset += n;
            onChunk?.Invoke(n);
        }
    }

    private static async Task<HttpResponseMessage> SendWithHeaderTimeoutAsync(HttpClient client,
        HttpRequestMessage request, CancellationToken cancellationToken, bool abortSlowHeaders = true)
    {
        if (!abortSlowHeaders)
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        using var header = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        header.CancelAfter(HeaderTimeout);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, header.Token);
    }

    private async Task DownloadBatchAsync(HttpClient client, string url,
        List<(string Hash, string Path)> entries, List<int> missing, string workDir, Action onFile,
        CancellationToken cancellationToken, bool idleAbort = true,
        Action<long, long>? onBlobProgress = null, Action<long>? onBytesDelta = null)
    {
        var body = new byte[missing.Count * 4];
        for (var i = 0; i < missing.Count; i++)
            BitConverter.TryWriteBytes(body.AsSpan(i * 4), missing[i]);

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("X-Robust-Download-Protocol", "1");
        request.Headers.AcceptEncoding.Add(new System.Net.Http.Headers.StringWithQualityHeaderValue("zstd"));
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

        using var response = await SendWithHeaderTimeoutAsync(client, request, cancellationToken, abortSlowHeaders: idleAbort);
        var encoding = string.Join(",", response.Content.Headers.ContentEncoding);
        LogFile.Append(Path.Combine(_root, "content-download.log"),
            $"{DateTimeOffset.UtcNow:u} клиент {url} -> {(int)response.StatusCode} файлов={missing.Count} enc={encoding} idleAbort={idleAbort}{Environment.NewLine}");
        if (!response.IsSuccessStatusCode)
            throw new ApiException(502, "download_failed", $"Не удалось скачать клиент: {(int)response.StatusCode}.");

        await using var raw = await response.Content.ReadAsStreamAsync(cancellationToken);
        Stream stream = response.Content.Headers.ContentEncoding.Any(e => e.Equals("zstd", StringComparison.OrdinalIgnoreCase))
            ? new ZstdDecompressStream(raw)
            : raw;
        await using var streamDispose = stream;
        // Буфер обязателен: заголовок файла читается по 4 байта, и без него каждый
        // такой read — отдельный syscall/вызов декомпрессора (на 15k файлов это часы).
        await using var buffered = new BufferedStream(stream, 64 * 1024);
        stream = buffered;

        var flagsBuffer = new byte[4];
        await ReadExactAsync(stream, flagsBuffer, cancellationToken, idleAbort);
        var precompressed = (BitConverter.ToInt32(flagsBuffer) & 1) != 0;

        using var decompressor = precompressed ? new ZstdDecompressor() : null;

        for (var k = 0; k < missing.Count; k++)
        {
            var header = new byte[precompressed ? 8 : 4];
            await ReadExactAsync(stream, header, cancellationToken, idleAbort);
            var size = BitConverter.ToInt32(header);
            var compressed = precompressed ? BitConverter.ToInt32(header, 4) : 0;
            if (size < 0 || size > MaxBlobSize)
                throw new ApiException(502, "download_failed", "Манифест обещает файл неверного размера.");

            var stored = precompressed && compressed > 0 ? compressed : size;
            var entry = entries[missing[k]];
            var data = new byte[stored];
            if (stored > 0)
            {
                long got = 0;
                await ReadExactAsync(stream, data, cancellationToken, idleAbort, n =>
                {
                    got += n;
                    onBlobProgress?.Invoke(got, stored);
                    onBytesDelta?.Invoke(n);
                });
            }
            else
            {
                onBlobProgress?.Invoke(0, 0);
            }

            var blob = data;
            if (precompressed && compressed > 0)
            {
                blob = new byte[size];
                if (decompressor!.Decompress(blob, data) != size)
                    throw new ApiException(502, "download_failed", "Файл распаковался не до заявленного размера.");
            }
            var hash = Convert.ToHexString(NSec.Cryptography.HashAlgorithm.Blake2b_256.Hash(blob));
            if (!hash.Equals(entry.Hash, StringComparison.OrdinalIgnoreCase))
                throw new ApiException(502, "content_hash", $"Файл {entry.Path} не совпал с манифестом.");

            var name = ZipName(entry.Path);
            if (name is null)
                continue;

            var file = DiskPath(workDir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            await File.WriteAllBytesAsync(tmp, blob, cancellationToken);
            File.Move(tmp, file, overwrite: true);
            onFile();
        }
    }

    private static Task ZipPartsAsync(string workDir, List<(string Hash, string Path)> entries,
        string destination, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            using var zip = new System.IO.Compression.ZipArchive(File.Create(destination), System.IO.Compression.ZipArchiveMode.Create);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = ZipName(entry.Path);
                if (name is null)
                    continue;
                var file = DiskPath(workDir, name);
                if (!File.Exists(file))
                    throw new ApiException(502, "download_failed", $"В загрузке нет файла {entry.Path}.");
                zip.CreateEntryFromFile(file, name, System.IO.Compression.CompressionLevel.Fastest);
            }
        }, cancellationToken);

    private static bool Blake2bMatches(string path, string expected)
    {
        try
        {
            NSec.Cryptography.IncrementalHash state = default;
            NSec.Cryptography.IncrementalHash.Initialize(NSec.Cryptography.HashAlgorithm.Blake2b_256, out state);
            var buffer = new byte[64 * 1024];
            using var stream = File.OpenRead(path);
            int read;
            while ((read = stream.Read(buffer)) > 0)
                NSec.Cryptography.IncrementalHash.Update(ref state, buffer.AsSpan(0, read));
            var hash = new byte[32];
            NSec.Cryptography.IncrementalHash.Finalize(ref state, hash);
            return Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string DiskPath(string root, string zipName) =>
        Path.Combine(root, zipName.Replace('/', Path.DirectorySeparatorChar));

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Мусор в кеше не должен валить успешный запуск.
        }
    }

    private static string? ZipName(string path)
    {
        var name = path.Replace('\\', '/').Trim();
        if (name.Length == 0 || name.StartsWith('/') || name.Contains(':'))
            return null;
        foreach (var segment in name.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return null;
        }

        return name;
    }

    private static bool IsZip(string path)
    {
        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(path);
            return archive.Entries.Count > 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsUsableZip(string path, string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
            return IsZip(path);
        try
        {
            return HashFile(path).Equals(hash.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<EngineBuild> FindBuildAsync(string version, CancellationToken cancellationToken, HttpClient? http = null)
    {
        var multiverse = version.StartsWith("mv-", StringComparison.OrdinalIgnoreCase);
        var urls = multiverse
            ? new[] { KnownUrls.MultiverseEngineManifest, KnownUrls.WizardsEngineManifest, KnownUrls.WizardsEngineManifestFallback }
            : new[] { KnownUrls.WizardsEngineManifest, KnownUrls.WizardsEngineManifestFallback, KnownUrls.MultiverseEngineManifest };

        foreach (var url in urls)
        {
            try
            {
                using var response = await (http ?? _http).GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    continue;
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var found = ServerListMerge.FindEngine(doc.RootElement, version);
                if (found != null)
                    return found;
            }
            catch (HttpRequestException)
            {
                // Try the next manifest.
            }
            catch (JsonException)
            {
                // This manifest is not the engine catalog.
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Клиент выхода отвалился по таймауту — пробуем следующее зеркало, а не 408 наружу.
            }
        }

        throw new ApiException(502, "engine_missing", $"В каталоге движков нет версии {version}.");
    }

    private async Task<string> DownloadAsync(string url, string destination, Action<string> progress, string label, CancellationToken cancellationToken, HttpClient? http = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partial = destination + ".partial";
        string? shortReason = null;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var started = DateTimeOffset.UtcNow;
                using var response = await (http ?? _http).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                LogFile.Append(Path.Combine(_root, "content-download.log"),
                    $"{started:u} {label} {url} -> {(int)response.StatusCode} len={response.Content.Headers.ContentLength} via={(http is null ? "shared" : "egress")}{Environment.NewLine}");
                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode == 404 && label == "клиент")
                        throw new ApiException(502, "download_failed", "Сервер не отдал файл клиента (404). Возможно, у сервера свой лаунчер (ACZ).");

                    throw new ApiException(502, "download_failed", $"Не удалось скачать {label}: {(int)response.StatusCode}.");
                }

                var total = response.Content.Headers.ContentLength;
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = File.Create(partial);
                using var sha = System.Security.Cryptography.SHA256.Create();
                var buffer = new byte[1024 * 128];
                long done = 0;
                var lastPaint = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1);
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    done += read;
                    var now = DateTimeOffset.UtcNow;
                    if ((now - lastPaint).TotalMilliseconds < 250 && (total is null || done < total))
                        continue;
                    lastPaint = now;
                    var speed = done / Math.Max(0.001, (now - started).TotalSeconds);
                    progress(FormatTransferProgress(label, filesDone: null, filesTotal: null, done, total, speed));
                }

                sha.TransformFinalBlock([], 0, 0);
                await output.DisposeAsync();
                File.Move(partial, destination, overwrite: true);
                return Convert.ToHexString(sha.Hash!);
            }
            catch (HttpRequestException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Раньше уходило сырым 500 «внутренняя ошибка» — типично обрыв VPN/прокси
                // на втором аккаунте к CDN вроде ccdn.reserve-station.space.
                lastError = ex;
                shortReason = "нет соединения (прокси/сеть)";
                if (attempt == 3)
                    break;
                await Task.Delay(attempt == 1 ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(5), cancellationToken);
            }
            catch (IOException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
                shortReason = "сервер оборвал соединение";
                if (attempt == 3)
                    break;
                await Task.Delay(attempt == 1 ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(5), cancellationToken);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
                shortReason = "таймаут соединения";
                if (attempt == 3)
                    break;
                await Task.Delay(attempt == 1 ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(5), cancellationToken);
            }
        }

        TryDelete(partial);

        throw new ApiException(502, "download_failed", $"Не удалось скачать {label}: {shortReason} ({lastError?.Message}). (3 попыток).");
    }

    private bool TryReuseLocalContentZip(GameServerInfo info, Action<string> progress, out string path)
    {
        path = "";
        foreach (var key in new[] { info.ManifestHash, info.Hash })
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;
            var hit = ForeignLauncherCache.FindContentZip(key);
            if (hit == null || !IsZip(hit))
                continue;
            // Copy/link into our content dir so the loader keeps a stable path.
            var dest = Path.Combine(_root, "content", Safe(key.Trim()) + ".zip");
            if (File.Exists(dest) && IsZip(dest))
            {
                path = dest;
                return true;
            }

            try
            {
                Directory.CreateDirectory(Path.Combine(_root, "content"));
                if (!string.Equals(Path.GetFullPath(hit), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    File.Copy(hit, dest, overwrite: true);
                if (IsZip(dest))
                {
                    progress("Беру клиент из старого кэша Wizard…");
                    path = dest;
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                progress($"Старый кэш Wizard: {ex.GetType().Name}");
            }
        }

        return false;
    }

    /// <summary>
    /// Export matching content from the official SS14.Launcher content.db into our content/ folder.
    /// </summary>
    private bool TryImportForeignContent(GameServerInfo info, Action<string> progress, out string path)
    {
        path = "";
        var key = !string.IsNullOrWhiteSpace(info.ManifestHash)
            ? info.ManifestHash.Trim()
            : !string.IsNullOrWhiteSpace(info.Hash)
                ? info.Hash.Trim()
                : !string.IsNullOrWhiteSpace(info.ForkId) && !string.IsNullOrWhiteSpace(info.Version)
                    ? info.ForkId.Trim() + "_" + info.Version.Trim()
                    : null;
        if (key is null)
            return false;

        path = Path.Combine(_root, "content", Safe(key) + ".zip");
        if (File.Exists(path) && IsZip(path))
            return true;

        Directory.CreateDirectory(Path.Combine(_root, "content"));
        try
        {
            if (ForeignLauncherCache.TryExportContent(info, path, progress) && IsZip(path))
                return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException)
        {
            progress($"Чужой content.db не подошёл ({ex.GetType().Name}).");
            TryDelete(path);
            TryDelete(path + ".foreign-partial");
        }

        path = "";
        return false;
    }

    // Версия локальной сборки: FileVersion Robust.Shared.dll (например 293.0.3.0).
    // Совпадение проверяем по мажору.минору — патч-часть у сборок плавает.
    private static bool LocalEngineMatches(string dir, string engineVersion)
    {
        try
        {
            // Dev servers advertise engine_version=local-dev; accept any WIZARD_ENGINE_DIR.
            if (string.Equals(engineVersion, "local-dev", StringComparison.OrdinalIgnoreCase))
                return Directory.Exists(dir);

            var shared = Path.Combine(dir, "Robust.Shared.dll");
            if (!File.Exists(shared))
                return false;

            var local = System.Diagnostics.FileVersionInfo.GetVersionInfo(shared).FileVersion;
            if (string.IsNullOrWhiteSpace(local))
                return false;

            // Exact version only (293.0.3 must not hijack a server that asks for 293.0.0 —
            // that mismatch crashes ModLoader typecheck with NRE in AssemblyTypeChecker).
            return string.Equals(NormalizeEngineVersion(local), NormalizeEngineVersion(engineVersion),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    internal static string NormalizeEngineVersion(string version)
    {
        var parts = version.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // FileVersion is often "293.0.3.0"; server /info is "293.0.0" — compare three components.
        while (parts.Length < 3)
            parts = [..parts, "0"];
        return string.Join('.', parts.Take(3));
    }

    /// <summary>
    /// Find Robust.Client next to a running Content.Server (../Content.Client) or under WIZARD_ENGINE_DIR.
    /// </summary>
    internal static string? DiscoverLocalDevEngine()
    {
        var env = Environment.GetEnvironmentVariable("WIZARD_ENGINE_DIR");
        if (!string.IsNullOrWhiteSpace(env) && HasRobustClient(env))
            return env;

        foreach (var serverDir in FindListeningServerDirs(1212))
        {
            var sibling = Path.GetFullPath(Path.Combine(serverDir, "..", "Content.Client"));
            if (HasRobustClient(sibling))
                return sibling;
            if (HasRobustClient(serverDir))
                return serverDir;
        }

        return null;
    }

    /// <summary>
    /// Pack-local client.zip for the listening local server only — never another fork's zip.
    /// </summary>
    internal static string? FindLocalDevClientZip(string? downloadUrl)
    {
        foreach (var candidate in LocalDevClientZipCandidates())
        {
            if (File.Exists(candidate) && IsZip(candidate))
                return candidate;
        }

        // download_url http://127.0.0.1:8000/client.zip — only valid when that pack's zip exists
        // and LocalServerHost is serving it; do not invent a path from the URL alone.
        _ = downloadUrl;
        return null;
    }

    private static IEnumerable<string> LocalDevClientZipCandidates()
    {
        var env = Environment.GetEnvironmentVariable("WIZARD_ENGINE_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            yield return Path.GetFullPath(Path.Combine(env, "client.zip"));
            yield return Path.GetFullPath(Path.Combine(env, "..", "..", "client.zip"));
        }

        // Only the pack that owns the running Content.Server — scanning every local-servers/*
        // previously returned wizards-vanilla.zip while joining gub-corvax-ru (wrong fork).
        foreach (var serverDir in FindListeningServerDirs(1212))
        {
            yield return Path.GetFullPath(Path.Combine(serverDir, "client.zip"));
            var packRoot = ResolveLocalPackRoot(serverDir);
            if (packRoot != null)
                yield return Path.Combine(packRoot, "client.zip");
        }
    }

    /// <summary>
    /// Map Content.Server work dir → pack root (…/pack/bin/Content.Server → …/pack).
    /// </summary>
    internal static string? ResolveLocalPackRoot(string serverDir)
    {
        if (string.IsNullOrWhiteSpace(serverDir))
            return null;
        var full = Path.GetFullPath(serverDir);
        var leaf = Path.GetFileName(full);
        var parent = Directory.GetParent(full);
        if (parent is not null
            && leaf.Equals("Content.Server", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(parent.FullName).Equals("bin", StringComparison.OrdinalIgnoreCase))
            return parent.Parent?.FullName;

        // Flat portable: exe beside Resources / client.zip.
        if (File.Exists(Path.Combine(full, "Content.Server.exe"))
            || File.Exists(Path.Combine(full, "Robust.Server.exe")))
            return full;

        return parent?.FullName;
    }

    private static IEnumerable<string> EnumerateLocalServerPacks()
    {
        // Portable slim local-servers/ beside exe + fat AppData packs (1.3.2 zip omitted client.zip).
        var roots = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "local-servers"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WizardLauncher",
                "servers"),
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
                continue;
            foreach (var pack in Directory.EnumerateDirectories(root))
            {
                var key = Path.GetFullPath(pack);
                if (!seen.Add(key))
                    continue;
                yield return pack;
            }
        }
    }

    private static bool HasRobustClient(string dir) =>
        Directory.Exists(dir) && File.Exists(Path.Combine(dir, "Robust.Client.dll"));

    private static IEnumerable<string> FindListeningServerDirs(int port)
    {
        // Best-effort: Windows netstat-style via IPGlobalProperties is heavy; use process MainModule
        // for known SS14 server names and match by open TCP listen when possible.
        foreach (var process in Process.GetProcesses())
        {
            string? path = null;
            try
            {
                var name = process.ProcessName;
                if (name.Contains("Server", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Robust", StringComparison.OrdinalIgnoreCase))
                    path = process.MainModule?.FileName;
            }
            catch (Exception)
            {
                // Access denied / exited — skip.
            }
            finally
            {
                process.Dispose();
            }

            if (string.IsNullOrWhiteSpace(path))
                continue;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
                yield return dir;
        }

        _ = port; // reserved for a tighter port→pid map later
    }

    // Дев-режим: движок берётся из папки сборки, без манифеста и подписи. Копия в temp нужна,
    // чтобы клиент не работал прямо в каталоге сборки.
    private static async Task<string> PrepareLocalEngineAsync(string source, Guid profileId,
        Action<string> progress, CancellationToken cancellationToken)
    {
        var version = "local-" + Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(source)))[..8];
        var profileDir = Path.Combine(Path.GetTempPath(), "wizard-local", profileId.ToString("N"), version);
        if (!Directory.Exists(profileDir))
        {
            progress("Копирую локальный движок…");
            await Task.Run(() => CopyEngine(source, profileDir), cancellationToken);
        }

        return profileDir;
    }

    internal static void CopyEngine(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            if (relative.StartsWith("user_data", StringComparison.OrdinalIgnoreCase))
                continue;
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try
            {
                LinkOrCopy(file, target);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && File.Exists(target))
            {
                // Второе окно / другой аккаунт: DLL уже заняты процессом — оставляем копию.
            }
        }
    }

    // Prefer hard link (same volume, no disk duplication); fall back to copy.
    private static void LinkOrCopy(string source, string destination)
    {
        if (File.Exists(destination))
        {
            try { File.Delete(destination); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }

        try
        {
            if (OperatingSystem.IsWindows() && CreateHardLink(destination, source, IntPtr.Zero))
                return;
            File.Copy(source, destination, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // CreateHardLink вернул false, File.Copy упёрся в занятый target — не валим старт.
            if (File.Exists(destination))
                return;
            throw;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    // Имя для файла/папки из внешних данных (манифест движка, /info сервера).
    // Символы вне разрешённого набора заменяются на '_', после чего запрещаются
    // сегменты "..", "." и пустые, плюс контроль GetFullPath: склейка с корнем
    // должна остаться внутри корня.
    private static string Safe(string value)
    {
        var chars = value.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_').ToArray();
        var text = new string(chars);

        var segments = text.Split('/', '\\');
        if (text.Length == 0 || segments.Any(s => s.Length == 0 || s is "." or ".."))
            return "build";

        // Страховка от traversal: даже после замены символов проверяем,
        // что абсолютный путь против произвольного корня не выходит наружу.
        var root = Path.GetFullPath(".");
        var rootWithSeparator = root[^1] == Path.DirectorySeparatorChar
            ? root
            : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, text));
        return full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) ? text : "build";
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Файл может быть занят — реиспользуемую ошибку проглатываем, бросаем исходную.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

public static class ZipExtract
{
    public static void Extract(string zipPath, string destination)
    {
        Directory.CreateDirectory(destination);
        System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, destination, overwriteFiles: true);
    }
}
