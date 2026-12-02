// layer: game | responsibility: reuse engines/content already downloaded by the official SS14 launcher
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace Wizard.Launcher;

/// <summary>
/// Reads the official SS14.Launcher data dirs so a player who already joined a server
/// there can launch the same build from Wizard without re-downloading.
/// Engines: %APPDATA%\Space Station 14\launcher\engines\{version}.zip
/// Content: %LOCALAPPDATA%\Space Station 14\launcher\content.db (ContentVersion.Hash = manifest_hash)
/// </summary>
public static class ForeignLauncherCache
{
    // Match SS14.Launcher ContentCompressionScheme.
    private const int CompressionNone = 0;
    private const int CompressionDeflate = 1;
    private const int CompressionZStd = 2;

    /// <summary>Path to official engine zip for this version, or null.</summary>
    public static string? FindEngineZip(string engineVersion)
    {
        if (string.IsNullOrWhiteSpace(engineVersion))
            return null;
        var name = engineVersion.Trim() + ".zip";
        foreach (var dir in EngineDirs())
        {
            var path = Path.Combine(dir, name);
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                return path;
        }

        return null;
    }

    /// <summary>
    /// If the official content.db already has this build, export it to <paramref name="destinationZip"/>.
    /// Matches ManifestHash (blake2 ContentVersion.Hash), client Hash (ZipHash), or ForkId+Version.
    /// </summary>
    public static bool TryExportContent(GameServerInfo info, string destinationZip, Action<string>? progress = null)
    {
        foreach (var db in ContentDbPaths())
        {
            if (!File.Exists(db))
                continue;
            try
            {
                if (TryExportFromDb(db, info, destinationZip, progress))
                    return true;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                progress?.Invoke($"Р§СѓР¶РѕР№ РєСЌС€ {Path.GetFileName(db)}: {ex.Message}");
            }
        }

        return false;
    }

    /// <summary>Known content Resources roots that can hydrate a slim local-server pack.</summary>
    public static IEnumerable<(string IdHint, string ResourcesDir)> DiscoverContentResources()
    {
        foreach (var candidate in ResourceRoots())
        {
            if (!Directory.Exists(candidate))
                continue;
            // Mini-repo: .../Resources with Prototypes or Textures beside RobustToolbox.
            var name = Path.GetFileName(Path.GetDirectoryName(candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? "");
            yield return (name, candidate);
        }
    }

    /// <summary>
    /// Make a local-server pack playable: pull Resources / RobustToolbox / whole ready pack
    /// from older Wizard releases, AppData, or reference checkouts.
    /// </summary>
    public static bool TryHydrateLocalPack(string packDir, string? packId = null)
    {
        var id = packId ?? Path.GetFileName(packDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        // Prefer a complete ready pack with the same id (old Wizard zip, AppData, oss).
        foreach (var (foundId, srcPack) in DiscoverLocalServerPacks())
        {
            if (!string.Equals(foundId, id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(Path.GetFullPath(srcPack), Path.GetFullPath(packDir), StringComparison.OrdinalIgnoreCase))
                continue;
            if (!PackLooksReady(srcPack))
                continue;
            LinkPackPieces(srcPack, packDir);
            if (PackLooksReady(packDir))
                return true;
        }

        TryHydrateLocalPackResources(packDir, id);
        TryHydrateRobustToolbox(packDir, id);
        return PackLooksReady(packDir) || Directory.Exists(Path.Combine(packDir, "Resources"));
    }

    /// <summary>Junction missing pack ids into <paramref name="destRoot"/>; hydrate slim packs from fat peers.</summary>
    public static int ImportMissingLocalPacks(string destRoot)
    {
        Directory.CreateDirectory(destRoot);
        var existing = new HashSet<string>(
            Directory.EnumerateDirectories(destRoot).Select(Path.GetFileName)!,
            StringComparer.OrdinalIgnoreCase);
        var imported = 0;
        foreach (var (id, src) in DiscoverLocalServerPacks())
        {
            if (string.IsNullOrWhiteSpace(id) || id.Equals("README.md", StringComparison.OrdinalIgnoreCase))
                continue;
            if (existing.Contains(id))
                continue;
            if (!HasServerExe(src))
                continue;
            var dest = Path.Combine(destRoot, id);
            if (TryLinkOrCopy(src, dest))
            {
                existing.Add(id);
                imported++;
            }
        }

        // Slim portable packs already exist as folders but lack Resources/client.zip вЂ”
        // pull pieces from AppData / peer Wizard trees so local join works with the new UI.
        foreach (var dir in Directory.EnumerateDirectories(destRoot))
        {
            var id = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(id))
                continue;
            if (TryHydrateLocalPack(dir, id))
                imported++;
        }

        return imported;
    }

    /// <summary>All Content.Server packs found on this machine (Wizard artifacts, AppData, reference).</summary>
    public static IEnumerable<(string Id, string PackDir)> DiscoverLocalServerPacks()
    {
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in LocalServerSearchRoots())
        {
            if (!Directory.Exists(root))
                continue;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var id = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(id) || id.StartsWith('_') || id.Equals("bin", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!HasServerExe(dir))
                    continue;
                var key = id + "|" + Path.GetFullPath(dir);
                if (!seenKeys.Add(key))
                    continue;
                seenIds.Add(id);
                yield return (id, dir);
            }
        }

        // Standalone mini-repos (Goob / wizards checkout) are packs themselves вЂ” not under local-servers/.
        foreach (var (id, dir) in StandaloneDevPacks())
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(dir))
                continue;
            if (!Directory.Exists(dir) || !HasServerExe(dir))
                continue;
            // Prefer an already-imported Wizard pack id over a duplicate reference checkout.
            if (seenIds.Contains(id))
                continue;
            var key = id + "|" + Path.GetFullPath(dir);
            if (!seenKeys.Add(key))
                continue;
            seenIds.Add(id);
            yield return (id, dir);
        }
    }

    /// <summary>
    /// Dev/reference Content.Server trees and optional <c>WIZARD_LOCAL_SERVER_PACKS=id=path;вЂ¦</c> overrides.
    /// Read-only sources вЂ” ImportMissingLocalPacks junctions them; never writes into the source tree.
    /// </summary>
    internal static IEnumerable<(string Id, string PackDir)> StandaloneDevPacks()
    {
        var overridePacks = Environment.GetEnvironmentVariable("WIZARD_LOCAL_SERVER_PACKS");
        if (!string.IsNullOrWhiteSpace(overridePacks))
        {
            foreach (var part in overridePacks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0 || eq >= part.Length - 1)
                    continue;
                yield return (part[..eq].Trim(), part[(eq + 1)..].Trim());
            }
        }

        foreach (var repo in WizardRepoRoots())
        {
            var refRoot = Path.GetFullPath(Path.Combine(repo, "..", "WizardLauncher-reference"));
            yield return ("goob-station", Path.Combine(refRoot, "Goob-Station"));
            yield return ("space-station-14", Path.Combine(refRoot, "space-station-14"));
        }
    }

    /// <summary>Junction or copy Resources into packDir when missing.</summary>
    public static bool TryHydrateLocalPackResources(string packDir, string? packId = null)
    {
        var dest = Path.Combine(packDir, "Resources");
        if (Directory.Exists(dest))
            return true;

        var id = packId ?? Path.GetFileName(packDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        // Ready packs first (old Wizard releases already have Resources).
        foreach (var (foundId, srcPack) in DiscoverLocalServerPacks())
        {
            if (!string.Equals(foundId, id, StringComparison.OrdinalIgnoreCase))
                continue;
            var src = Path.Combine(srcPack, "Resources");
            if (LooksLikeContentResources(src) && TryLinkOrCopy(src, dest))
                return true;
        }

        foreach (var (hint, src) in DiscoverContentResources())
        {
            if (!LooksLikeContentResources(src))
                continue;
            if (!string.IsNullOrWhiteSpace(id) && !HintMatchesPack(hint, id) && !HintMatchesPack(src, id))
                continue;
            if (TryLinkOrCopy(src, dest))
                return true;
        }

        // Fallback: any content Resources (prefer goob for gub, wizards for vanilla).
        foreach (var (hint, src) in DiscoverContentResources())
        {
            if (!LooksLikeContentResources(src))
                continue;
            if (id?.Contains("gub", StringComparison.OrdinalIgnoreCase) == true
                && !hint.Contains("Goob", StringComparison.OrdinalIgnoreCase)
                && !src.Contains("Goob", StringComparison.OrdinalIgnoreCase))
                continue;
            if (id?.Contains("vanilla", StringComparison.OrdinalIgnoreCase) == true
                && !src.Contains("space-station-14", StringComparison.OrdinalIgnoreCase)
                && !hint.Contains("wizard", StringComparison.OrdinalIgnoreCase))
                continue;
            if (TryLinkOrCopy(src, dest))
                return true;
        }

        return Directory.Exists(dest);
    }

    private static void TryHydrateRobustToolbox(string packDir, string packId)
    {
        var dest = Path.Combine(packDir, "RobustToolbox", "Resources");
        if (Directory.Exists(dest))
            return;

        foreach (var (foundId, srcPack) in DiscoverLocalServerPacks())
        {
            if (!string.Equals(foundId, packId, StringComparison.OrdinalIgnoreCase))
                continue;
            var src = Path.Combine(srcPack, "RobustToolbox", "Resources");
            if (Directory.Exists(src) && TryLinkOrCopy(src, dest))
                return;
        }

        foreach (var src in RobustToolboxResourceRoots())
        {
            if (Directory.Exists(src) && TryLinkOrCopy(src, dest))
                return;
        }
    }

    private static void LinkPackPieces(string srcPack, string destPack)
    {
        foreach (var relative in new[] { "Resources", Path.Combine("RobustToolbox", "Resources"), "client.zip", Path.Combine("bin", "Content.Client") })
        {
            var src = Path.Combine(srcPack, relative);
            var dest = Path.Combine(destPack, relative);
            if (!File.Exists(src) && !Directory.Exists(src))
                continue;
            if (File.Exists(dest) || Directory.Exists(dest))
                continue;
            if (File.Exists(src))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                try { File.Copy(src, dest, overwrite: false); }
                catch (IOException) { }
                continue;
            }

            TryLinkOrCopy(src, dest);
        }
    }

    private static bool PackLooksReady(string packDir)
    {
        if (!HasServerExe(packDir))
            return false;
        // Flat: Resources beside exe; mini-repo: Resources + RobustToolbox at pack root.
        if (Directory.Exists(Path.Combine(packDir, "Resources")))
            return true;
        if (Directory.Exists(Path.Combine(packDir, "bin", "Content.Server"))
            && Directory.Exists(Path.Combine(packDir, "Resources"))
            && Directory.Exists(Path.Combine(packDir, "RobustToolbox", "Resources")))
            return true;
        // Flat with only Resources is enough for DescribeLayout.
        var flatExe = Path.Combine(packDir, "Content.Server.exe");
        if (File.Exists(flatExe) && Directory.Exists(Path.Combine(packDir, "Resources")))
            return true;
        return false;
    }

    private static bool HasServerExe(string packDir) =>
        File.Exists(Path.Combine(packDir, "Content.Server.exe"))
        || File.Exists(Path.Combine(packDir, "Robust.Server.exe"))
        || File.Exists(Path.Combine(packDir, "bin", "Content.Server", "Content.Server.exe"))
        || File.Exists(Path.Combine(packDir, "bin", "Content.Server", "Robust.Server.exe"));

    private static bool TryExportFromDb(string dbPath, GameServerInfo info, string destinationZip, Action<string>? progress)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        using var con = new SqliteConnection(cs);
        con.Open();

        var versionId = FindVersionId(con, info);
        if (versionId is null)
            return false;

        progress?.Invoke("Р‘РµСЂСѓ РєР»РёРµРЅС‚ РёР· РєСЌС€Р° РѕС„РёС†РёР°Р»СЊРЅРѕРіРѕ Р»Р°СѓРЅС‡РµСЂР°вЂ¦");
        var partial = destinationZip + ".foreign-partial";
        TryDelete(partial);
        TryDelete(destinationZip);

        using (var zip = ZipFile.Open(partial, ZipArchiveMode.Create))
        using (var cmd = con.CreateCommand())
        using (var decompress = new ZstdDecompressor())
        {
            cmd.CommandText =
                """
                SELECT cm.Path, c.Size, c.Compression, c.Data
                FROM ContentManifest cm
                JOIN Content c ON c.Id = cm.ContentId
                WHERE cm.VersionId = $v
                ORDER BY cm.Path
                """;
            cmd.Parameters.AddWithValue("$v", versionId.Value);
            using var reader = cmd.ExecuteReader();
            var count = 0;
            while (reader.Read())
            {
                var path = reader.GetString(0).Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrWhiteSpace(path) || path.EndsWith('/'))
                    continue;
                var size = reader.GetInt32(1);
                var compression = reader.GetInt32(2);
                var data = (byte[])reader[3];
                var bytes = DecodeBlob(data, size, compression, decompress);
                var entry = zip.CreateEntry(path, CompressionLevel.Fastest);
                using var stream = entry.Open();
                stream.Write(bytes);
                count++;
            }

            if (count == 0)
            {
                TryDelete(partial);
                return false;
            }
        }

        File.Move(partial, destinationZip, overwrite: true);
        progress?.Invoke($"РљР»РёРµРЅС‚ РёР· С‡СѓР¶РѕРіРѕ РєСЌС€Р°: {Path.GetFileName(destinationZip)}");
        return File.Exists(destinationZip);
    }

    private static long? FindVersionId(SqliteConnection con, GameServerInfo info)
    {
        if (TryParseHex(info.ManifestHash, out var manifest) && manifest.Length > 0)
        {
            var id = QueryVersion(con, "SELECT Id FROM ContentVersion WHERE Hash = $h LIMIT 1", manifest);
            if (id is not null)
                return id;
        }

        if (TryParseHex(info.Hash, out var zipHash) && zipHash.Length > 0)
        {
            var id = QueryVersion(con, "SELECT Id FROM ContentVersion WHERE ZipHash = $h LIMIT 1", zipHash);
            if (id is not null)
                return id;
        }

        if (!string.IsNullOrWhiteSpace(info.ForkId) && !string.IsNullOrWhiteSpace(info.Version))
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                """
                SELECT Id FROM ContentVersion
                WHERE ForkId = $f AND ForkVersion = $v
                ORDER BY LastUsed DESC LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$f", info.ForkId.Trim());
            cmd.Parameters.AddWithValue("$v", info.Version.Trim());
            var result = cmd.ExecuteScalar();
            if (result is not null and not DBNull)
                return Convert.ToInt64(result);
        }

        return null;
    }

    private static long? QueryVersion(SqliteConnection con, string sql, byte[] hash)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.Add("$h", SqliteType.Blob).Value = hash;
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? null : Convert.ToInt64(result);
    }

    private static byte[] DecodeBlob(byte[] data, int size, int compression, ZstdDecompressor zstd)
    {
        return compression switch
        {
            CompressionNone => data.Length == size ? data : data.AsSpan(0, Math.Min(size, data.Length)).ToArray(),
            CompressionZStd => DecodeZstd(data, size, zstd),
            CompressionDeflate => DecodeDeflate(data, size),
            _ => throw new InvalidDataException($"РќРµРёР·РІРµСЃС‚РЅРѕРµ СЃР¶Р°С‚РёРµ РєРѕРЅС‚РµРЅС‚Р°: {compression}")
        };
    }

    private static byte[] DecodeZstd(byte[] data, int size, ZstdDecompressor zstd)
    {
        var dest = new byte[size];
        var written = zstd.Decompress(dest, data);
        if (written != size)
            throw new InvalidDataException($"ZStd size mismatch: {written} != {size}");
        return dest;
    }

    private static byte[] DecodeDeflate(byte[] data, int size)
    {
        using var input = new MemoryStream(data);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        var dest = new byte[size];
        var read = 0;
        while (read < size)
        {
            var n = deflate.Read(dest, read, size - read);
            if (n == 0)
                break;
            read += n;
        }

        if (read != size)
            throw new InvalidDataException($"Deflate size mismatch: {read} != {size}");
        return dest;
    }

    private static bool TryParseHex(string? hex, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(hex))
            return false;
        try
        {
            bytes = Convert.FromHexString(hex.Trim());
            return bytes.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static IEnumerable<string> EngineDirs()
    {
        foreach (var root in LauncherDataRoots())
        {
            yield return Path.Combine(root, "engines");
            // Some installs nest under launcher/
            yield return Path.Combine(root, "launcher", "engines");
        }

        // Our own previous installs / AppData engines (unpacked dirs + .zip next to them).
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "WizardLauncher", "engines");
        foreach (var artifactRoot in WizardArtifactRoots())
        {
            yield return Path.Combine(artifactRoot, "engines");
            // Portable zip keeps engines under the unpacked folder after first run only in AppData вЂ”
            // also check sibling publish outputs that might have copied engine zips.
        }
    }

    /// <summary>Wizard content zip by hash/name from AppData or older portable folders.</summary>
    public static string? FindContentZip(string hashOrName)
    {
        if (string.IsNullOrWhiteSpace(hashOrName))
            return null;
        var file = SafeFile(hashOrName.Trim()) + ".zip";
        foreach (var dir in ContentZipDirs())
        {
            var path = Path.Combine(dir, file);
            if (File.Exists(path) && new FileInfo(path).Length > 1024)
                return path;
            // Case-insensitive scan for hex hashes.
            if (!Directory.Exists(dir))
                continue;
            foreach (var candidate in Directory.EnumerateFiles(dir, "*.zip"))
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(candidate), hashOrName.Trim(),
                        StringComparison.OrdinalIgnoreCase)
                    && new FileInfo(candidate).Length > 1024)
                    return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> ContentZipDirs()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "WizardLauncher", "content");
        foreach (var root in WizardArtifactRoots())
        {
            yield return Path.Combine(root, "content");
            // Unpacked portable next to exe after user copied data вЂ” rare.
        }
    }

    private static IEnumerable<string> LocalServerSearchRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "WizardLauncher", "servers");

        foreach (var artifact in WizardArtifactRoots())
        {
            yield return Path.Combine(artifact, "local-servers");
            // Unpacked WizardLauncher-*-win-x64 folders
            if (!Directory.Exists(artifact))
                continue;
            foreach (var dir in Directory.EnumerateDirectories(artifact, "WizardLauncher-*"))
                yield return Path.Combine(dir, "local-servers");
            foreach (var dir in Directory.EnumerateDirectories(artifact, "oss-*"))
                yield return Path.Combine(dir, "local-servers");
        }

        // Repo checkout local-servers + reference Content.Server trees as packs.
        foreach (var repo in WizardRepoRoots())
        {
            yield return Path.Combine(repo, "local-servers");
            yield return Path.Combine(repo, "artifacts", "local-servers");
            yield return Path.Combine(repo, "artifacts", "oss-1.2-beta", "local-servers");
            // Dev output (bin/Debug|Release/<tfm>/local-servers) often has a full client.zip
            // while slim GitHub extracts do not вЂ” peer-copy uses this.
            var appBin = Path.Combine(repo, "src", "Wizard.Launcher.App", "bin");
            if (!Directory.Exists(appBin))
                continue;
            foreach (var config in Directory.EnumerateDirectories(appBin))
            {
                foreach (var tfm in Directory.EnumerateDirectories(config))
                    yield return Path.Combine(tfm, "local-servers");
            }
        }

        var overrideRoots = Environment.GetEnvironmentVariable("WIZARD_LOCAL_SERVER_ROOTS");
        if (!string.IsNullOrWhiteSpace(overrideRoots))
        {
            foreach (var part in overrideRoots.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                yield return part;
        }
    }

    private static IEnumerable<string> WizardArtifactRoots()
    {
        foreach (var repo in WizardRepoRoots())
            yield return Path.Combine(repo, "artifacts");
    }

    private static IEnumerable<string> WizardRepoRoots()
    {
        // Walk up from BaseDirectory (bin/Debug/netX / portable folder).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wizard.Launcher.slnx"))
                || Directory.Exists(Path.Combine(dir.FullName, "local-servers")))
                yield return dir.FullName;
        }
    }

    private static IEnumerable<string> RobustToolboxResourceRoots()
    {
        foreach (var repo in WizardRepoRoots())
        {
            yield return Path.Combine(repo, "..", "WizardLauncher-reference", "Goob-Station", "RobustToolbox", "Resources");
            yield return Path.Combine(repo, "..", "WizardLauncher-reference", "space-station-14", "RobustToolbox", "Resources");
        }
    }

    private static string SafeFile(string name)
    {
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(Path.GetInvalidFileNameChars(), chars[i]) >= 0)
                chars[i] = '_';
        }

        return new string(chars);
    }

    private static IEnumerable<string> ContentDbPaths()
    {
        foreach (var root in LauncherDataRoots())
        {
            yield return Path.Combine(root, "content.db");
            yield return Path.Combine(root, "launcher", "content.db");
        }

        // Env override for tests / custom forks.
        var overrideDb = Environment.GetEnvironmentVariable("WIZARD_FOREIGN_CONTENT_DB");
        if (!string.IsNullOrWhiteSpace(overrideDb))
            yield return overrideDb;
    }

    private static IEnumerable<string> LauncherDataRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        // Official SS14.Launcher default appdata name is "launcher".
        var names = new[] { "launcher", Environment.GetEnvironmentVariable("SS14_LAUNCHER_APPDATA_NAME") }
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var name in names)
        {
            yield return Path.Combine(local, "Space Station 14", name!);
            yield return Path.Combine(roaming, "Space Station 14", name!);
        }

        // Also scan sibling folders under Space Station 14 (fork launchers).
        foreach (var baseDir in new[] { Path.Combine(local, "Space Station 14"), Path.Combine(roaming, "Space Station 14") })
        {
            if (!Directory.Exists(baseDir))
                continue;
            foreach (var sub in Directory.EnumerateDirectories(baseDir))
                yield return sub;
        }
    }

    private static IEnumerable<string> ResourceRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "WizardLauncher", "servers", "gub-corvax-ru", "Resources");
        yield return Path.Combine(local, "WizardLauncher", "servers", "wizards-vanilla", "Resources");

        var refRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        // Prefer WizardLauncher-reference next to the repo when running from artifacts/bin.
        foreach (var go in new[]
                 {
                     Path.Combine(refRoot, "WizardLauncher-reference", "Goob-Station", "Resources"),
                     Path.Combine(refRoot, "WizardLauncher-reference", "space-station-14", "Resources"),
                     Path.Combine(Directory.GetCurrentDirectory(), "..", "WizardLauncher-reference", "Goob-Station", "Resources"),
                     Path.Combine(Directory.GetCurrentDirectory(), "..", "WizardLauncher-reference", "space-station-14", "Resources"),
                 })
        {
            yield return Path.GetFullPath(go);
        }

        var overrideRes = Environment.GetEnvironmentVariable("WIZARD_FOREIGN_RESOURCES");
        if (!string.IsNullOrWhiteSpace(overrideRes))
            yield return overrideRes;
    }

    private static bool LooksLikeContentResources(string dir) =>
        Directory.Exists(Path.Combine(dir, "Prototypes"))
        || Directory.Exists(Path.Combine(dir, "Textures"))
        || Directory.Exists(Path.Combine(dir, "Audio"));

    private static bool HintMatchesPack(string hint, string packId)
    {
        if (packId.Contains("gub", StringComparison.OrdinalIgnoreCase))
            return hint.Contains("Goob", StringComparison.OrdinalIgnoreCase)
                   || hint.Contains("gub", StringComparison.OrdinalIgnoreCase)
                   || hint.Contains("Corvax", StringComparison.OrdinalIgnoreCase);
        if (packId.Contains("vanilla", StringComparison.OrdinalIgnoreCase)
            || packId.Contains("wizard", StringComparison.OrdinalIgnoreCase))
            return hint.Contains("space-station-14", StringComparison.OrdinalIgnoreCase)
                   || hint.Contains("wizard", StringComparison.OrdinalIgnoreCase)
                   || hint.Contains("vanilla", StringComparison.OrdinalIgnoreCase);
        return hint.Contains(packId, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryLinkOrCopy(string src, string dest)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            // Junction: no admin on Windows for directory junctions.
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{dest}\" \"{src}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = System.Diagnostics.Process.Start(psi);
            proc?.WaitForExit(15_000);
            if (Directory.Exists(dest))
                return true;
        }
        catch (Exception)
        {
            // Fall through to copy.
        }

        try
        {
            if (Directory.Exists(dest))
                return true;
            CopyDirectory(src, dest);
            return Directory.Exists(dest);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void CopyDirectory(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            var target = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
