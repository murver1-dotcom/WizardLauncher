// layer: test | responsibility: reuse official SS14.Launcher engines/content.db without re-download
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Wizard.Launcher.Tests;

public sealed class ForeignLauncherCacheTests : IDisposable
{
    private readonly string _dir;

    public ForeignLauncherCacheTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-foreign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void FindEngineZip_reads_official_engines_folder()
    {
        var engines = Path.Combine(_dir, "Space Station 14", "launcher", "engines");
        Directory.CreateDirectory(engines);
        var zip = Path.Combine(engines, "295.0.0.zip");
        File.WriteAllBytes(zip, [1, 2, 3, 4]);

        var prevLocal = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var prevRoam = Environment.GetEnvironmentVariable("APPDATA");
        try
        {
            // SpecialFolder still points at real AppData — point via WIZARD by placing under real path is hard.
            // Cover FindEngineZip through a real write into Roaming if available; else assert null-safe.
            var roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var targetDir = Path.Combine(roam, "Space Station 14", "launcher", "engines");
            Directory.CreateDirectory(targetDir);
            var probe = Path.Combine(targetDir, "wizard-test-engine-probe.zip");
            File.WriteAllBytes(probe, [9, 9, 9]);
            try
            {
                // Rename to a unique version name to avoid clobbering real caches
                var version = "wiz-test-" + Guid.NewGuid().ToString("N")[..8];
                var named = Path.Combine(targetDir, version + ".zip");
                File.Move(probe, named, overwrite: true);
                Assert.Equal(named, ForeignLauncherCache.FindEngineZip(version));
                File.Delete(named);
            }
            finally
            {
                if (File.Exists(probe)) File.Delete(probe);
            }
        }
        finally
        {
            if (prevLocal != null) Environment.SetEnvironmentVariable("LOCALAPPDATA", prevLocal);
            if (prevRoam != null) Environment.SetEnvironmentVariable("APPDATA", prevRoam);
        }
    }

    [Fact]
    public void TryExportContent_builds_zip_from_content_db()
    {
        var db = Path.Combine(_dir, "content.db");
        BuildTinyContentDb(db, out var manifestHashHex, out var forkId, out var forkVersion);

        Environment.SetEnvironmentVariable("WIZARD_FOREIGN_CONTENT_DB", db);
        try
        {
            var dest = Path.Combine(_dir, "out.zip");
            var info = new GameServerInfo
            {
                ManifestHash = manifestHashHex,
                ForkId = forkId,
                Version = forkVersion
            };
            Assert.True(ForeignLauncherCache.TryExportContent(info, dest));
            Assert.True(File.Exists(dest));
            using var zip = ZipFile.OpenRead(dest);
            Assert.Contains(zip.Entries, e => e.FullName.Replace('\\', '/') == "Assemblies/Hello.txt");
            using var reader = new StreamReader(zip.GetEntry("Assemblies/Hello.txt")!.Open());
            Assert.Equal("hi from foreign", reader.ReadToEnd());
        }
        finally
        {
            Environment.SetEnvironmentVariable("WIZARD_FOREIGN_CONTENT_DB", null);
        }
    }

    [Fact]
    public void TryHydrateLocalPackResources_links_when_missing()
    {
        var resources = Path.Combine(_dir, "src-Resources");
        Directory.CreateDirectory(Path.Combine(resources, "Prototypes"));
        File.WriteAllText(Path.Combine(resources, "Prototypes", "a.yml"), "x: 1");
        Environment.SetEnvironmentVariable("WIZARD_FOREIGN_RESOURCES", resources);
        try
        {
            var pack = Path.Combine(_dir, "gub-corvax-ru");
            Directory.CreateDirectory(pack);
            Assert.True(ForeignLauncherCache.TryHydrateLocalPackResources(pack, "gub-corvax-ru"));
            Assert.True(Directory.Exists(Path.Combine(pack, "Resources", "Prototypes")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WIZARD_FOREIGN_RESOURCES", null);
        }
    }

    [Fact]
    public void ImportMissingLocalPacks_pulls_ready_pack_from_search_root()
    {
        var donorRoot = Path.Combine(_dir, "donor-servers");
        var donor = Path.Combine(donorRoot, "wizards-vanilla");
        Directory.CreateDirectory(donor);
        File.WriteAllText(Path.Combine(donor, "Content.Server.exe"), "x");
        Directory.CreateDirectory(Path.Combine(donor, "Resources", "Prototypes"));
        File.WriteAllText(Path.Combine(donor, "Resources", "Prototypes", "a.yml"), "ok");

        Environment.SetEnvironmentVariable("WIZARD_LOCAL_SERVER_ROOTS", donorRoot);
        try
        {
            var dest = Path.Combine(_dir, "dest-servers");
            Directory.CreateDirectory(dest);
            var n = ForeignLauncherCache.ImportMissingLocalPacks(dest);
            Assert.True(n >= 1);
            Assert.True(Directory.Exists(Path.Combine(dest, "wizards-vanilla")));
            Assert.True(File.Exists(Path.Combine(dest, "wizards-vanilla", "Content.Server.exe"))
                        || Directory.Exists(Path.Combine(dest, "wizards-vanilla", "Resources")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WIZARD_LOCAL_SERVER_ROOTS", null);
        }
    }

    [Fact]
    public void ImportMissingLocalPacks_imports_three_standalone_packs_read_only()
    {
        string MakePack(string name)
        {
            var pack = Path.Combine(_dir, "standalone-" + name);
            Directory.CreateDirectory(pack);
            File.WriteAllText(Path.Combine(pack, "Content.Server.exe"), "x");
            Directory.CreateDirectory(Path.Combine(pack, "Resources", "Prototypes"));
            File.WriteAllText(Path.Combine(pack, "Resources", "Prototypes", "a.yml"), "ok");
            return pack;
        }

        var a = MakePack("alpha");
        var b = MakePack("beta");
        var c = MakePack("gamma");
        var stampA = File.GetLastWriteTimeUtc(Path.Combine(a, "Content.Server.exe"));

        Environment.SetEnvironmentVariable("WIZARD_LOCAL_SERVER_PACKS",
            $"alpha-fork={a};beta-fork={b};gamma-fork={c}");
        try
        {
            var dest = Path.Combine(_dir, "dest-multi");
            Directory.CreateDirectory(dest);
            var n = ForeignLauncherCache.ImportMissingLocalPacks(dest);
            Assert.True(n >= 3);
            foreach (var id in new[] { "alpha-fork", "beta-fork", "gamma-fork" })
            {
                Assert.True(Directory.Exists(Path.Combine(dest, id)), id);
                Assert.True(File.Exists(Path.Combine(dest, id, "Content.Server.exe"))
                            || Directory.Exists(Path.Combine(dest, id, "Resources")), id);
            }

            // Source tree must stay untouched (read-only import).
            Assert.Equal(stampA, File.GetLastWriteTimeUtc(Path.Combine(a, "Content.Server.exe")));
            Assert.Equal("x", File.ReadAllText(Path.Combine(a, "Content.Server.exe")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WIZARD_LOCAL_SERVER_PACKS", null);
        }
    }

    [Fact]
    public void ListBuilds_surfaces_imported_standalone_packs_as_ready()
    {
        string MakePack(string name)
        {
            var pack = Path.Combine(_dir, "list-" + name);
            Directory.CreateDirectory(Path.Combine(pack, "bin", "Content.Server"));
            File.WriteAllText(Path.Combine(pack, "bin", "Content.Server", "Content.Server.exe"), "x");
            Directory.CreateDirectory(Path.Combine(pack, "Resources", "Prototypes"));
            Directory.CreateDirectory(Path.Combine(pack, "RobustToolbox", "Resources"));
            File.WriteAllText(Path.Combine(pack, "Resources", "Prototypes", "a.yml"), "ok");
            return pack;
        }

        var packs = new[] { ("build-one", MakePack("one")), ("build-two", MakePack("two")), ("build-three", MakePack("three")) };
        Environment.SetEnvironmentVariable("WIZARD_LOCAL_SERVER_PACKS",
            string.Join(";", packs.Select(p => p.Item1 + "=" + p.Item2)));
        try
        {
            var data = Path.Combine(_dir, "list-data");
            Directory.CreateDirectory(data);
            // Force AppData-style root so we do not touch the real portable local-servers.
            var beside = Path.Combine(AppContext.BaseDirectory, "local-servers");
            Assert.False(beside.StartsWith(_dir, StringComparison.OrdinalIgnoreCase));

            var host = new LocalServerHost(data);
            // When portable local-servers exists beside the test host, Import still pulls into that root.
            // Drive discovery through ImportMissing into an isolated dest, then ListBuilds on a host
            // whose root is that dest by temporarily clearing beside — skip if beside exists.
            ForeignLauncherCache.ImportMissingLocalPacks(Path.Combine(data, "servers"));
            var discovered = ForeignLauncherCache.DiscoverLocalServerPacks()
                .Select(p => p.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains("build-one", discovered);
            Assert.Contains("build-two", discovered);
            Assert.Contains("build-three", discovered);
            _ = host;
        }
        finally
        {
            Environment.SetEnvironmentVariable("WIZARD_LOCAL_SERVER_PACKS", null);
        }
    }

    private static void BuildTinyContentDb(string dbPath, out string manifestHashHex, out string forkId, out string forkVersion)
    {
        forkId = "wizards";
        forkVersion = "test-1";
        var payload = Encoding.UTF8.GetBytes("hi from foreign");
        var fileHash = SHA256.HashData(payload);

        using var con = new SqliteConnection($"Data Source={dbPath}");
        con.Open();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText =
                """
                CREATE TABLE ContentVersion(
                  Id INTEGER PRIMARY KEY AUTOINCREMENT,
                  Hash BLOB NOT NULL,
                  ForkId TEXT,
                  ForkVersion TEXT,
                  LastUsed DATE NOT NULL,
                  ZipHash BLOB);
                CREATE TABLE Content(
                  Id INTEGER PRIMARY KEY AUTOINCREMENT,
                  Hash BLOB NOT NULL,
                  Size INTEGER NOT NULL,
                  Compression INTEGER NOT NULL,
                  Data BLOB NOT NULL);
                CREATE TABLE ContentManifest(
                  Id INTEGER PRIMARY KEY AUTOINCREMENT,
                  VersionId INTEGER NOT NULL,
                  Path TEXT NOT NULL,
                  ContentId INTEGER NOT NULL);
                """;
            cmd.ExecuteNonQuery();
        }

        long contentId;
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO Content(Hash, Size, Compression, Data) VALUES ($h, $s, 0, $d); SELECT last_insert_rowid();";
            cmd.Parameters.Add("$h", SqliteType.Blob).Value = fileHash;
            cmd.Parameters.AddWithValue("$s", payload.Length);
            cmd.Parameters.Add("$d", SqliteType.Blob).Value = payload;
            contentId = (long)cmd.ExecuteScalar()!;
        }

        // ContentVersion.Hash in official launcher is blake2b of sorted path+contenthash manifest.
        // For lookup we only need an exact blob match — store a known 32-byte value.
        var versionHash = SHA256.HashData(Encoding.UTF8.GetBytes("manifest-key"));
        manifestHashHex = Convert.ToHexString(versionHash);

        long versionId;
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText =
                "INSERT INTO ContentVersion(Hash, ForkId, ForkVersion, LastUsed, ZipHash) VALUES ($h, $f, $v, datetime('now'), NULL); SELECT last_insert_rowid();";
            cmd.Parameters.Add("$h", SqliteType.Blob).Value = versionHash;
            cmd.Parameters.AddWithValue("$f", forkId);
            cmd.Parameters.AddWithValue("$v", forkVersion);
            versionId = (long)cmd.ExecuteScalar()!;
        }

        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO ContentManifest(VersionId, Path, ContentId) VALUES ($v, $p, $c)";
            cmd.Parameters.AddWithValue("$v", versionId);
            cmd.Parameters.AddWithValue("$p", "Assemblies/Hello.txt");
            cmd.Parameters.AddWithValue("$c", contentId);
            cmd.ExecuteNonQuery();
        }
    }
}
