// layer: game | responsibility: builds the client command line and environment for one launch
namespace Wizard.Launcher;

public sealed class LaunchPlan
{
    public required Guid WindowId { get; init; }
    public required string ConnectAddress { get; init; }
    public required IReadOnlyList<string> Arguments { get; init; }
    public required Dictionary<string, string> Environment { get; init; }

    // Клиент, привязанный к выходу профиля: /info, движок и контент идут тем же путём, что игра.
    public HttpClient? EgressClient { get; set; }

    public static LaunchPlan Build(Profile profile, GameServerInfo info, string ss14Address, DateTimeOffset now,
        CheatCatalog? catalog = null, Guid? windowId = null)
    {
        // Без подменного HWID окно уйдёт с реальным — лучше не запускать вовсе.
        // Выключенный патч HWID не ставит, поэтому профилю без патча HWID не нужен.
        if (profile.Patcher && string.IsNullOrWhiteSpace(profile.Hwid))
            throw new ApiException(409, "hwid_missing",
                "У профиля нет HWID. Откройте карточку и нажмите «Перегенерировать» — без HWID окно не запускается.");
        if (profile.Patcher && !Hwid.Validate(profile.Hwid))
            throw new ApiException(409, "hwid_invalid",
                "HWID профиля повреждён: нужно ровно 64 hex-символа. Нажмите «Перегенерировать».");

        var (ok, reason) = Compatibility.Check(profile, info, now);
        if (!ok)
            throw new ApiException(409, "incompatible", reason ?? "Профиль не подходит этому серверу.");

        var parsed = Ss14Uris.Parse(ss14Address);
        var connect = Ss14Uris.ConnectAddress(info, parsed);
        var args = new List<string>
        {
            "--username", string.IsNullOrWhiteSpace(profile.Username) ? "Guest" : profile.Username,
            "--cvar", "display.compat=false",
            "--cvar", "launch.launcher=true",
            "--self-contained",
            "--launcher",
            "--connect-address", connect,
            "--ss14-address", parsed.ToString()
        };

        AddBuild(args, "download_url", info.DownloadUrl);
        AddBuild(args, "manifest_url", info.ManifestUrl);
        AddBuild(args, "manifest_download_url", info.ManifestDownloadUrl);
        AddBuild(args, "version", info.Version);
        AddBuild(args, "fork_id", info.ForkId);
        AddBuild(args, "hash", info.Hash);
        AddBuild(args, "manifest_hash", info.ManifestHash);
        AddBuild(args, "engine_version", info.EngineVersion);

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (info.AuthMode != "Disabled" && !string.IsNullOrWhiteSpace(info.AuthPublicKey))
            env["ROBUST_AUTH_PUBKEY"] = info.AuthPublicKey;

        ApplyProxyEnv(env, profile.Proxy);

        // Выключатель «Патч» у профиля: WIZARD_PATCH=0 заставляет --loader пропустить
        // HwidPatch.Apply и читы, а окно всё равно стартует.
        env["WIZARD_PATCH"] = profile.Patcher ? "1" : "0";
        if (profile.Patcher)
        {
            // HWID профиля читает HwidPatch в дочернем процессе (--loader) до вызова Main.
            env["WIZARD_HWID"] = profile.Hwid!;
            // Robust по умолчанию считает AllowHwid=true, только пока переменной нет (AuthManager.cs:34,58-61).
            env["ROBUST_AUTH_ALLOW_HWID"] = "1";
        }

        // Плагины: --loader читает список из env (шаг 2.1).
        env["WIZARD_PROFILE_ID"] = profile.Id.ToString("N");
        env["WIZARD_PROFILE_NAME"] = profile.Username;
        env["WIZARD_PLUGINS"] = string.Join(";", profile.Plugins ?? []);
        // Окно — ключ маркера: два окна одного профиля не должны делить статус.
        var window = windowId ?? Guid.NewGuid();
        env["WIZARD_WINDOW_ID"] = window.ToString("N");

        // Читы выбирает профиль; мастер-флаг патчера только глушит всё разом.
        // Выбор чистится от исчезнувших файлов, чтобы в env не уезжали мёртвые id.
        catalog ??= CheatPaths.Catalog();
        var (cheatsKept, cheatsDropped) = EnabledCheats(profile, catalog);
        env["WIZARD_CHEATS"] = string.Join(";", cheatsKept);
        // Отброшенные профилем читы: загрузчик пишет их в маркер, чтобы окно не теряло их молча.
        env["WIZARD_CHEATS_DROPPED"] = string.Join(";", cheatsDropped);
        // Гейт стороннего кода: без явного согласия профиля пакеты не исполняются.
        env["WIZARD_ALLOW_THIRD_PARTY"] = profile.AllowThirdParty ? "1" : "0";

        if (ProfileTypes.UsesAuthToken(profile.Type) && profile.TokenValid(now) && info.AuthMode != "Disabled")
        {
            env["ROBUST_AUTH_TOKEN"] = profile.Token!;
            env["ROBUST_AUTH_USERID"] = profile.UserId?.ToString() ?? "";
            env["ROBUST_AUTH_SERVER"] = KnownUrls.EnsureSlash(profile.AuthUrl ?? KnownUrls.WizardsAuth);
        }

        if (profile.Type == ProfileTypes.Multiverse
            && profile.HasMvKey
            && Compatibility.IsMultiverse(info.EngineVersion, info.EngineType)
            && info.AuthMode != "Disabled")
        {
            if (string.IsNullOrWhiteSpace(info.AuthPublicKey))
                throw new ApiException(409, "incompatible", "Сервер не прислал публичный ключ для ключа Multiverse.");

            var (authHash, shared) = MvKeys.SharedSecret(info.AuthPublicKey);
            var jwt = MvKeys.CreateJwt(profile.MvPublicKey!, profile.MvPrivateKey!, profile.Username, info.AuthPublicKey, authHash);
            env["ROBUST_USER_JWT"] = jwt;
            env["ROBUST_USER_PUBLIC_KEY"] = profile.MvPublicKey!;
            env["ROBUST_SHARED_SECRET"] = shared;
        }

        return new LaunchPlan
        {
            WindowId = window,
            ConnectAddress = connect,
            Arguments = args,
            Environment = env
        };
    }

    // Подмена значения после --connect-address (UDP-релей меняет адрес сервера на 127.0.0.1:порт):
    // все остальные аргументы, включая пары --cvar/--build, остаются на своих местах.
    public LaunchPlan WithConnectAddress(string connectAddress)
    {
        var args = new List<string>(Arguments);
        var index = args.IndexOf("--connect-address");
        if (index >= 0 && index + 1 < args.Count)
            args[index + 1] = connectAddress;
        else
        {
            args.Add("--connect-address");
            args.Add(connectAddress);
        }

        return new LaunchPlan
        {
            WindowId = WindowId,
            ConnectAddress = connectAddress,
            Arguments = args,
            Environment = Environment,
            EgressClient = EgressClient
        };
    }

    private static (IReadOnlyList<string> Kept, IReadOnlyList<string> Dropped) EnabledCheats(
        Profile profile, CheatCatalog catalog)
    {
        if (!profile.Patcher || profile.Cheats is not { Length: > 0 } chosen)
            return ([], []);

        // Папка читов может быть подменена файлом или недоступна: запуск важнее списка читов.
        try
        {
            var settings = catalog.Load();
            if (!settings.Master)
                return ([], []);

            // В env попадает всё, что реально лежит в папке: выбор пользователя — закон.
            // Ни пин, ни изменённый хеш больше не отбрасывают чит — грузится то, что выбрано.
            // Отброшенное уезжает отдельным списком, иначе окно молча теряет чит без следа.
            var entries = catalog.Scan(settings.Pins);
            var result = new List<string>();
            var dropped = new List<string>();
            foreach (var id in chosen)
            {
                if (string.IsNullOrWhiteSpace(id))
                    continue;

                var entry = entries.FirstOrDefault(e =>
                    string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
                if (entry is null)
                {
                    dropped.Add(id + ":нет файла");
                    continue;
                }

                result.Add(entry.Id);
            }

            return (result, dropped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or System.Security.SecurityException)
        {
            return ([], chosen.Select(id => id + ":папка недоступна").ToList());
        }
    }

    private static void AddBuild(List<string> args, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        args.Add("--cvar");
        args.Add($"build.{name}={value}");
    }

    // TCP-трафик игры идёт через прокси (env-переменные); игровой UDP идёт отдельным релеем
    // (UdpRelay.StartAsync в RealSessionRunner), поэтому env тут не нужен.
    private static void ApplyProxyEnv(Dictionary<string, string> env, ProxySettings? proxy)
    {
        if (proxy is not { Enabled: true } enabled || string.IsNullOrWhiteSpace(enabled.Host))
            return;
        var url = ProxyTester.ProxyUrl(enabled);
        env["HTTP_PROXY"] = url;
        env["HTTPS_PROXY"] = url;
        env["ALL_PROXY"] = url;
        env["NO_PROXY"] = "127.0.0.1,localhost";
    }
}
