// layer: proxy | responsibility: parses vpn:// and WireGuard URIs into a sing-box outbound with coverage checks
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Wizard.Launcher;

// Превращает конфиг пользователя (URI провайдера или WireGuard .conf) в outbound sing-box.
// Сами протоколы не реализуем — их несёт sing-box, здесь только разбор и проверка.
public static class VpnLink
{
    public static bool TryBuild(string? type, string? text, ProxySettings? socks, out JsonObject? outbound, out string? error)
    {
        outbound = null;
        error = null;
        var normalized = EgressTypes.Normalize(type);
        if (normalized == EgressTypes.Direct)
            return true;

        if (normalized == EgressTypes.Socks5)
        {
            if (socks == null || string.IsNullOrWhiteSpace(socks.Host) || socks.Port is <= 0 or > 65535)
            {
                error = "Для SOCKS5 нужны host и port.";
                return false;
            }

            outbound = new JsonObject
            {
                ["type"] = "socks",
                ["server"] = socks.Host.Trim(),
                ["server_port"] = socks.Port,
                ["version"] = "5"
            };
            if (!string.IsNullOrWhiteSpace(socks.Username))
                outbound["username"] = socks.Username;
            if (!string.IsNullOrEmpty(socks.Password))
                outbound["password"] = socks.Password;
            return true;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            error = $"Для {normalized} нужен конфиг.";
            return false;
        }

        var value = text.Trim();
        var expectedPrefix = normalized switch
        {
            EgressTypes.Vless => "vless://",
            EgressTypes.Vmess => "vmess://",
            EgressTypes.Trojan => "trojan://",
            EgressTypes.Shadowsocks => "ss://",
            EgressTypes.Hysteria2 => "hysteria2://",
            _ => null
        };

        if (normalized == EgressTypes.Wireguard)
        {
            if (!value.Contains("[Interface]", StringComparison.OrdinalIgnoreCase))
            {
                error = "Ожидался WireGuard-конфиг ([Interface] ...).";
                return false;
            }
            return TryWireguard(value, out outbound, out error);
        }

        if (expectedPrefix != null)
        {
            var alias = normalized == EgressTypes.Hysteria2 && value.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase);
            if (!value.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) && !alias)
            {
                error = $"Ожидался {normalized}-конфиг ({expectedPrefix} ...).";
                return false;
            }
        }

        if (normalized == EgressTypes.Vmess)
            return TryVmess(value, out outbound, out error);

        // Shadowsocks разбираем сами: легаси-форма base64(method:pass@host:port) не проходит Uri.
        Uri? uri = null;
        if (normalized != EgressTypes.Shadowsocks
            && !Uri.TryCreate(value, UriKind.Absolute, out uri))
        {
            error = $"Ожидался {normalized}-конфиг.";
            return false;
        }

        try
        {
            if (normalized == EgressTypes.Shadowsocks)
                return TryShadowsocks(value, out outbound, out error);

            switch (normalized)
            {
                case EgressTypes.Vless: return TryVless(uri!, out outbound, out error);
                case EgressTypes.Trojan: return TryTrojan(uri!, out outbound, out error);
                case EgressTypes.Hysteria2: return TryHysteria2(uri!, out outbound, out error);
                case EgressTypes.Vmess: return TryVmess(value, out outbound, out error);
                default: return false;
            }
        }
        catch (Exception ex) when (ex is FormatException or UriFormatException or ArgumentException)
        {
            error = "Не удалось разобрать конфиг: " + ex.Message;
            return false;
        }
    }

    public static bool TryBuild(string? text, out JsonObject? outbound, out string? error)
    {
        outbound = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "VPN-конфиг пуст.";
            return false;
        }

        var value = text.Trim();
        if (value.Contains("[Interface]", StringComparison.OrdinalIgnoreCase))
            return TryWireguard(value, out outbound, out error);

        var isShadowsocks = value.StartsWith("ss://", StringComparison.OrdinalIgnoreCase);
        Uri? uri = null;
        if (!isShadowsocks && !Uri.TryCreate(value, UriKind.Absolute, out uri))
        {
            error = "Нужен URI (vless://, vmess://, trojan://, ss://, hysteria2://) или WireGuard .conf.";
            return false;
        }

        try
        {
            if (isShadowsocks)
                return TryShadowsocks(value, out outbound, out error);

            switch (uri!.Scheme.ToLowerInvariant())
            {
                case "vless": return TryVless(uri, out outbound, out error);
                case "trojan": return TryTrojan(uri, out outbound, out error);
                case "hysteria2" or "hy2": return TryHysteria2(uri, out outbound, out error);
                case "vmess": return TryVmess(value, out outbound, out error);
                default:
                    error = $"Протокол {uri.Scheme} не поддерживается.";
                    return false;
            }
        }
        catch (Exception ex) when (ex is FormatException or UriFormatException or ArgumentException)
        {
            error = "Не удалось разобрать конфиг: " + ex.Message;
            return false;
        }
    }

    private static bool TryVless(Uri uri, out JsonObject? outbound, out string? error)
    {
        outbound = null;
        error = null;
        var uuid = uri.UserInfo;
        var host = uri.Host;
        if (string.IsNullOrWhiteSpace(uuid) || string.IsNullOrWhiteSpace(host) || uri.Port <= 0)
        {
            error = "Во VLESS-ссылке нет UUID или адреса.";
            return false;
        }

        var q = Query(uri);
        // Явный security всегда главнее. Без него явные TLS-признаки означают TLS
        // (pbk — Reality), иначе открытый текст; host — признак только на 443.
        var security = q.GetValueOrDefault("security");
        if (string.IsNullOrWhiteSpace(security))
        {
            if (q.ContainsKey("pbk"))
                security = "reality";
            else if (q.ContainsKey("sni") || q.ContainsKey("flow") || q.ContainsKey("alpn")
                || q.ContainsKey("fp") || q.ContainsKey("allowInsecure") || q.ContainsKey("insecure")
                || (q.ContainsKey("host") && uri.Port == 443))
                security = "tls";
        }
        JsonObject? tls = null;
        if (security is "tls" or "reality")
        {
            tls = new JsonObject { ["enabled"] = true };
            var sni = q.GetValueOrDefault("sni") ?? q.GetValueOrDefault("host");
            if (!string.IsNullOrWhiteSpace(sni))
                tls["server_name"] = sni;
        }

        if (security == "reality")
        {
            var pbk = q.GetValueOrDefault("pbk");
            if (string.IsNullOrWhiteSpace(pbk))
            {
                error = "В Reality-ссылке нет pbk.";
                return false;
            }

            tls!["utls"] = new JsonObject
            {
                ["enabled"] = true,
                ["fingerprint"] = q.GetValueOrDefault("fp") ?? "chrome"
            };
            tls["reality"] = new JsonObject
            {
                ["enabled"] = true,
                ["public_key"] = pbk,
                ["short_id"] = q.GetValueOrDefault("sid") ?? ""
            };
        }

        if (tls != null && (q.GetValueOrDefault("allowInsecure") == "1" || q.GetValueOrDefault("insecure") == "1"))
            tls["insecure"] = true;

        outbound = new JsonObject
        {
            ["type"] = "vless",
            ["server"] = host,
            ["server_port"] = uri.Port,
            ["uuid"] = Uri.UnescapeDataString(uuid)
        };
        if (tls != null)
            outbound["tls"] = tls;

        var flow = q.GetValueOrDefault("flow");
        if (!string.IsNullOrWhiteSpace(flow) && security is "tls" or "reality")
            outbound["flow"] = flow;

        AddTransport(outbound, q);
        return true;
    }

    private static bool TryTrojan(Uri uri, out JsonObject? outbound, out string? error)
    {
        outbound = null;
        error = null;
        if (string.IsNullOrWhiteSpace(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host) || uri.Port <= 0)
        {
            error = "В Trojan-ссылке нет пароля или адреса.";
            return false;
        }

        var q = Query(uri);
        // Trojan практически всегда TLS: отключает его только точный security=none.
        // Отсутствие, пустое значение и незнакомые токены сохраняют прежнее поведение (TLS).
        var security = q.GetValueOrDefault("security");
        var tlsDisabled = string.Equals(security, "none", StringComparison.OrdinalIgnoreCase);
        JsonObject? tls = null;
        if (!tlsDisabled)
        {
            tls = new JsonObject { ["enabled"] = true };
            var sni = q.GetValueOrDefault("sni") ?? q.GetValueOrDefault("host");
            if (!string.IsNullOrWhiteSpace(sni))
                tls["server_name"] = sni;
            if (q.GetValueOrDefault("allowInsecure") == "1" || q.GetValueOrDefault("insecure") == "1")
                tls["insecure"] = true;

            // reality с pbk — как у vless: utls и reality-блок.
            if (string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase))
            {
                var pbk = q.GetValueOrDefault("pbk");
                if (string.IsNullOrWhiteSpace(pbk))
                {
                    error = "В Reality-ссылке нет pbk.";
                    return false;
                }

                tls["utls"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["fingerprint"] = q.GetValueOrDefault("fp") ?? "chrome"
                };
                tls["reality"] = new JsonObject
                {
                    ["enabled"] = true,
                    ["public_key"] = pbk,
                    ["short_id"] = q.GetValueOrDefault("sid") ?? ""
                };
            }
        }

        outbound = new JsonObject
        {
            ["type"] = "trojan",
            ["server"] = uri.Host,
            ["server_port"] = uri.Port,
            ["password"] = Uri.UnescapeDataString(uri.UserInfo)
        };
        if (tls != null)
            outbound["tls"] = tls;
        AddTransport(outbound, q);
        return true;
    }

    private static bool TryShadowsocks(string value, out JsonObject? outbound, out string? error)
    {
        outbound = null;
        error = null;

        var rest = value["ss://".Length..];

        // #fragment отбрасываем до разбора — он не часть authority.
        var hash = rest.IndexOf('#');
        if (hash >= 0)
            rest = rest[..hash];

        var mark = rest.IndexOf('?');
        var queryText = mark >= 0 ? rest[(mark + 1)..] : "";
        var authority = (mark >= 0 ? rest[..mark] : rest).Trim();

        // SIP002 разрешает путь '/' перед ?plugin — путь не часть authority.
        // '@' в base64 нет, поэтому ищем '/' только после последнего '@'
        // и не трогаем незакодированный '/' внутри userinfo.
        var lastAt = authority.LastIndexOf('@');
        if (lastAt >= 0)
        {
            var slash = authority.IndexOf('/', lastAt + 1);
            if (slash >= 0)
                authority = authority[..slash];
        }

        // Легаси-форма: base64(method:password@host:port) целиком, без внешнего '@'.
        // Принимаем декодирование только если в результате есть '@': иначе случайный
        // «успешный» base64 мусора увёл бы обычный SIP002-разбор в сторону.
        string? decodedAuthority;
        if (lastAt < 0)
        {
            // Завершающий '/' — путь, но он же может дополнять длину base64 до
            // кратной 4 и давать «успешный» мусор. Поэтому для легаси сначала
            // пробуем без пути и принимаем только результат с '@'.
            decodedAuthority = null;
            if (authority.EndsWith('/'))
            {
                var trimmed = authority.TrimEnd('/');
                var retry = DecodeBase64(trimmed);
                if (retry != null && retry.Contains('@'))
                {
                    authority = trimmed;
                    decodedAuthority = retry;
                }
            }

            // Иначе — исходная строка (base64 сам может кончаться на '/').
            decodedAuthority ??= DecodeBase64(authority);
            if (decodedAuthority != null && !decodedAuthority.Contains('@'))
                decodedAuthority = null;
        }
        else
        {
            decodedAuthority = DecodeBase64(authority);
        }

        var body = decodedAuthority != null && decodedAuthority.Contains('@') ? decodedAuthority : authority;

        // В base64 нет '@', поэтому последний '@' отделяет userinfo от host:port в обеих формах.
        var at = body.LastIndexOf('@');
        if (at <= 0)
        {
            error = "Ожидался shadowsocks-конфиг.";
            return false;
        }

        var hostPort = body[(at + 1)..].TrimEnd('/');
        var colon = hostPort.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(hostPort[(colon + 1)..], out var port) || port is <= 0 or > 65535)
        {
            error = "В Shadowsocks-ссылке нет адреса.";
            return false;
        }

        var host = hostPort[..colon].Trim().Trim('[', ']');
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "В Shadowsocks-ссылке нет адреса.";
            return false;
        }

        // Формат userinfo: base64(method:password) либо method:password.
        // '/' внутри userinfo не кодируется и не должен уводить остаток в path.
        var raw = Uri.UnescapeDataString(body[..at]);
        var decoded = DecodeBase64(raw) ?? raw;
        // Метод шифра не содержит ':' — делим по первому, иначе пароль с ':' ломает метод.
        var cut = decoded.IndexOf(':');
        var method = cut > 0 ? decoded[..cut].ToLowerInvariant() : "";
        // Пустой пароль допустим только для нешифрованного none.
        if (cut <= 0 || (cut + 1 >= decoded.Length && method != "none"))
        {
            error = "В Shadowsocks-ссылке нет method:password.";
            return false;
        }

        outbound = new JsonObject
        {
            ["type"] = "shadowsocks",
            ["server"] = host,
            ["server_port"] = port,
            ["method"] = method,
            ["password"] = decoded[(cut + 1)..]
        };

        // SIP002: plugin=obfs-local;obfs=http;obfs-host=… — плагин и его опции едут в outbound (E18).
        var pluginText = Query(queryText).GetValueOrDefault("plugin");
        if (!string.IsNullOrWhiteSpace(pluginText))
        {
            var parts = pluginText.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 0)
            {
                // sing-box знает только obfs-local; simple-obfs — то же самое под клиентским именем.
                outbound["plugin"] = parts[0].Equals("simple-obfs", StringComparison.OrdinalIgnoreCase)
                    ? "obfs-local"
                    : parts[0];
                if (parts.Length > 1)
                    outbound["plugin_opts"] = string.Join(';', parts.Skip(1));
            }
        }

        return true;
    }

    private static bool TryHysteria2(Uri uri, out JsonObject? outbound, out string? error)
    {
        outbound = null;
        error = null;
        if (string.IsNullOrWhiteSpace(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host) || uri.Port <= 0)
        {
            error = "В Hysteria2-ссылке нет пароля или адреса.";
            return false;
        }

        var q = Query(uri);
        var tls = new JsonObject { ["enabled"] = true };
        var sni = q.GetValueOrDefault("sni");
        if (!string.IsNullOrWhiteSpace(sni))
            tls["server_name"] = sni;
        if (q.GetValueOrDefault("insecure") == "1" || q.GetValueOrDefault("allowInsecure") == "1")
            tls["insecure"] = true;

        outbound = new JsonObject
        {
            ["type"] = "hysteria2",
            ["server"] = uri.Host,
            ["server_port"] = uri.Port,
            ["password"] = Uri.UnescapeDataString(uri.UserInfo),
            ["tls"] = tls
        };

        var obfs = q.GetValueOrDefault("obfs");
        if (!string.IsNullOrWhiteSpace(obfs))
        {
            // sing-box зовёт поле password; в ссылках встречаются kebab, camel и snake варианты.
            // Пустые значения пропускаем, иначе пустой kebab затеняет заполненный алиас.
            var obfsPassword = new[] { "obfs-password", "obfsPassword", "obfs_password" }
                .Select(key => q.GetValueOrDefault(key))
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            if (obfsPassword == null)
            {
                error = "В hysteria2-ссылке obfs без obfs-password.";
                return false;
            }
            outbound["obfs"] = new JsonObject { ["type"] = obfs, ["password"] = obfsPassword };
        }
        return true;
    }

    private static bool TryVmess(string value, out JsonObject? outbound, out string? error)
    {
        outbound = null;
        error = null;
        var payload = value["vmess://".Length..];
        var json = DecodeBase64(payload);
        if (json == null)
        {
            error = "VMess-ссылка не base64.";
            return false;
        }

        var node = JsonNode.Parse(json) as JsonObject;
        var add = NodeText(node?["add"]);
        var id = NodeText(node?["id"]);
        var portText = NodeText(node?["port"]);
        if (string.IsNullOrWhiteSpace(add) || string.IsNullOrWhiteSpace(id)
            || !int.TryParse(portText, out var port) || port is <= 0 or > 65535)
        {
            error = "В VMess-ссылке нет add/id/port.";
            return false;
        }

        var result = new JsonObject
        {
            ["type"] = "vmess",
            ["server"] = add,
            ["server_port"] = port,
            ["uuid"] = id,
            ["security"] = NodeText(node?["scy"]) ?? "auto"
        };

        var aidText = NodeText(node?["aid"]);
        if (int.TryParse(aidText, out var alterId) && alterId != 0)
            result["alter_id"] = alterId;

        var net = NodeText(node?["net"])?.ToLowerInvariant();
        if (net == "ws")
        {
            var ws = new JsonObject { ["type"] = "ws" };
            var path = NodeText(node?["path"]);
            if (!string.IsNullOrWhiteSpace(path))
                ws["path"] = path;
            var host = NodeText(node?["host"]);
            if (!string.IsNullOrWhiteSpace(host))
                ws["headers"] = new JsonObject { ["Host"] = host };
            result["transport"] = ws;
        }
        else if (net == "grpc")
        {
            result["transport"] = new JsonObject
            {
                ["type"] = "grpc",
                ["service_name"] = NodeText(node?["path"]) ?? ""
            };
        }
        else if (net is "h2" or "http" or "httpupgrade")
        {
            var http = new JsonObject { ["type"] = net == "httpupgrade" ? "httpupgrade" : "http" };
            var path = NodeText(node?["path"]);
            if (!string.IsNullOrWhiteSpace(path))
                http["path"] = path;
            var host = NodeText(node?["host"]);
            if (!string.IsNullOrWhiteSpace(host))
                http["host"] = host;
            result["transport"] = http;
        }

        if (NodeText(node?["tls"]) == "tls")
        {
            var tls = new JsonObject { ["enabled"] = true };
            var sni = NodeText(node?["sni"]) ?? NodeText(node?["host"]);
            if (!string.IsNullOrWhiteSpace(sni))
                tls["server_name"] = sni;
            result["tls"] = tls;
        }

        outbound = result;
        return true;
    }

    private static bool TryWireguard(string text, out JsonObject? outbound, out string? error)
    {
        outbound = null;
        error = null;
        string? privateKey = null, publicKey = null, endpoint = null, psk = null;
        var addresses = new List<string>();
        var allowedValues = new List<string>();
        var dnsServers = new List<string>();
        var badAddress = false;
        var amneziaValues = new List<string>();
        var section = "";
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            // wg-quick срезает комментарий от первого '#' до конца строки; иначе он попадал
            // и в разбор AllowedIPs, и в JSON sing-box как часть префикса.
            var hash = raw.IndexOf('#');
            var line = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('['))
            {
                section = line.Trim('[', ']').ToLowerInvariant();
                continue;
            }

            var cut = line.IndexOf('=');
            if (cut <= 0)
                continue;
            var key = line[..cut].Trim().ToLowerInvariant();
            var val = line[(cut + 1)..].Trim();
            // AmneziaWG несёт свои ключи обфускации; sing-box 1.14.4 их не понимает.
            if (key is "jc" or "jmin" or "jmax" or "s1" or "s2" or "s3" or "s4"
                or "h1" or "h2" or "h3" or "h4"
                or "i1" or "i2" or "i3" or "i4" or "i5"
                or "headerprotectionkey" or "contentpaddingaddition"
                or "rekeyaftertime" or "maxhandshakeattempts"
                or "randomtrailers" or "disablecookies")
                amneziaValues.Add(val);
            switch (section, key)
            {
                case ("interface", "address"):
                    // Address может повторяться строками и быть списком через запятую — берём все.
                    foreach (var item in val.Split(','))
                    {
                        var entry = item.Trim();
                        if (entry.Length == 0)
                            continue;
                        if (TryNormalizeAddress(entry, out var normalized))
                            addresses.Add(normalized);
                        else
                            badAddress = true;
                    }
                    break;
                case ("interface", "privatekey"): privateKey = val; break;
                case ("interface", "dns"):
                    foreach (var item in val.Split(','))
                    {
                        var dns = item.Trim();
                        if (dns.Length > 0)
                            dnsServers.Add(dns);
                    }
                    break;
                case ("peer", "publickey"): publicKey = val; break;
                case ("peer", "endpoint"): endpoint = val; break;
                case ("peer", "presharedkey"): psk = val; break;
                case ("peer", "allowedips"):
                    // AllowedIPs может быть несколькими строками (dual-stack 0.0.0.0/0 + ::/0).
                    foreach (var item in val.Split(','))
                    {
                        var value = item.Trim();
                        if (value.Length > 0)
                            allowedValues.Add(value);
                    }
                    break;
            }
        }

        if (amneziaValues.Any(value => !IsZeroOrEmpty(value)))
        {
            error = "AmneziaWG не поддерживается установленным sing-box — нужен обычный WireGuard-конфиг.";
            return false;
        }

        if (badAddress)
        {
            error = "Address WireGuard должен быть в виде ip/префикс (например 10.7.0.2/32).";
            return false;
        }

        if (addresses.Count == 0 || privateKey == null || publicKey == null || endpoint == null)
        {
            error = "В WireGuard-конфиге нужны Address, PrivateKey, Peer PublicKey и Endpoint.";
            return false;
        }

        if (!IsWireguardKey(privateKey) || !IsWireguardKey(publicKey) || (psk != null && !IsWireguardKey(psk)))
        {
            error = "Ключи WireGuard должны быть base64 и декодироваться в 32 байта.";
            return false;
        }
        var colon = endpoint.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(endpoint[(colon + 1)..], out var port) || port is <= 0 or > 65535)
        {
            error = "Endpoint WireGuard должен быть host:port.";
            return false;
        }

        if (allowedValues.Count == 0)
            allowedValues.Add("0.0.0.0/0");

        // Сервер обязан попадать в AllowedIPs, иначе игра пойдёт мимо туннеля (E17).
        // Domain endpoints cannot be checked by CIDR — require a full-tunnel AllowedIPs.
        var endpointHost = endpoint[..colon].Trim('[', ']');
        var coverage = WireGuardRoutes.Covers(allowedValues, endpointHost);
        if (coverage == WireGuardCoverage.NotCovered
            || (coverage == WireGuardCoverage.Unknown && !HasFullTunnel(allowedValues)))
        {
            error = coverage == WireGuardCoverage.Unknown
                ? "Endpoint — домен: AllowedIPs должен включать 0.0.0.0/0 или ::/0, иначе трафик уйдёт мимо туннеля."
                : "AllowedIPs не включает адрес сервера — игровой трафик пойдёт мимо туннеля.";
            return false;
        }

        var allowedIps = new JsonArray();
        foreach (var value in allowedValues)
            allowedIps.Add(value);

        var peer = new JsonObject
        {
            ["address"] = endpointHost,
            ["port"] = port,
            ["public_key"] = publicKey,
            ["allowed_ips"] = allowedIps
        };
        if (psk != null)
            peer["pre_shared_key"] = psk;

        var addressArray = new JsonArray();
        foreach (var entry in addresses)
            addressArray.Add(entry);

        outbound = new JsonObject
        {
            ["type"] = "wireguard",
            ["tag"] = "vpn",
            ["address"] = addressArray,
            ["private_key"] = privateKey,
            ["peers"] = new JsonArray(peer)
        };
        if (dnsServers.Count > 0)
        {
            var dns = new JsonArray();
            foreach (var server in dnsServers)
                dns.Add(server);
            // Consumed by SingBoxRunner into the top-level dns block (not a WG field).
            outbound["wizard_dns"] = dns;
        }
        return true;
    }

    private static bool HasFullTunnel(IEnumerable<string> allowedIps) =>
        allowedIps.Any(value =>
        {
            var text = value.Trim().Trim('[', ']');
            return text is "0.0.0.0/0" or "::/0";
        });

    // Выключенный механизм: пусто, 0, 0-0, off. Всё прочее — включённый AmneziaWG.
    private static bool IsZeroOrEmpty(string value)
    {
        var text = value.Trim();
        return text.Length == 0
            || text == "0"
            || text == "0-0"
            || text.Equals("off", StringComparison.OrdinalIgnoreCase)
            || (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number == 0);
    }

    // Address обязан быть ip/префикс: скобки снимаем, семейство и ширину проверяем.
    private static bool TryNormalizeAddress(string entry, out string normalized)
    {
        normalized = "";
        var slash = entry.IndexOf('/');
        if (slash <= 0)
            return false;

        var addressText = entry[..slash].Trim().Trim('[', ']');
        var prefixText = entry[(slash + 1)..].Trim();
        if (prefixText.Contains('/'))
            return false;
        if (addressText.Contains('%'))
            return false;
        if (!IPAddress.TryParse(addressText, out var address))
            return false;
        // netip (sing-box) не принимает сокращённый IPv4 вида 1.2.3.
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && addressText.Split('.').Length != 4)
            return false;

        var width = address.GetAddressBytes().Length * 8;
        if (!int.TryParse(prefixText, out var prefix) || prefix is < 0 || prefix > width)
            return false;

        normalized = address + "/" + prefix;
        return true;
    }

    private static bool IsWireguardKey(string value)
    {
        try
        {
            return Convert.FromBase64String(value).Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static void AddTransport(JsonObject outbound, Dictionary<string, string> query)
    {
        var transport = query.GetValueOrDefault("type")?.ToLowerInvariant();
        if (transport == "ws")
        {
            var ws = new JsonObject { ["type"] = "ws" };
            if (query.TryGetValue("path", out var path))
                ws["path"] = path;
            if (query.TryGetValue("host", out var host))
                ws["headers"] = new JsonObject { ["Host"] = host };
            outbound["transport"] = ws;
        }
        else if (transport == "grpc")
        {
            outbound["transport"] = new JsonObject
            {
                ["type"] = "grpc",
                ["service_name"] = query.GetValueOrDefault("serviceName") ?? ""
            };
        }
        else if (transport == "http"
            || (transport == "tcp" && query.GetValueOrDefault("headerType")?.Equals("http", StringComparison.OrdinalIgnoreCase) == true))
        {
            var http = new JsonObject { ["type"] = "http" };
            if (query.TryGetValue("path", out var path))
                http["path"] = path;
            if (query.TryGetValue("host", out var host))
                http["host"] = host;
            outbound["transport"] = http;
        }
        else if (transport == "httpupgrade")
        {
            var upgrade = new JsonObject { ["type"] = "httpupgrade" };
            if (query.TryGetValue("path", out var path))
                upgrade["path"] = path;
            if (query.TryGetValue("host", out var host))
                upgrade["host"] = host;
            outbound["transport"] = upgrade;
        }
    }

    private static Dictionary<string, string> Query(Uri uri) => Query(uri.Query.TrimStart('?'));

    private static Dictionary<string, string> Query(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var cut = pair.IndexOf('=');
            if (cut <= 0)
                continue;
            result[Uri.UnescapeDataString(pair[..cut])] = Uri.UnescapeDataString(pair[(cut + 1)..]);
        }

        return result;
    }

    // JSON-значение как строка: строки и числа (vmess-экспорт бывает и тем, и другим).
    private static string? NodeText(JsonNode? node)
    {
        if (node is null)
            return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
            return text;
        return node.ToString();
    }

    private static string? DecodeBase64(string value)
    {
        try
        {
            var text = value.Replace('-', '+').Replace('_', '/');
            text = (text.Length % 4) switch
            {
                2 => text + "==",
                3 => text + "=",
                _ => text
            };
            return Encoding.UTF8.GetString(Convert.FromBase64String(text));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

internal enum WireGuardCoverage
{
    Covered,
    NotCovered,
    Unknown
}

// Покрытие AllowedIPs для адреса сервера: без него конфиг выглядит рабочим, а трафик идёт мимо (E17).
internal static class WireGuardRoutes
{
    public static WireGuardCoverage Covers(IEnumerable<string> allowedIps, string endpointHost)
    {
        if (!IPAddress.TryParse(endpointHost.Trim('[', ']'), out var endpoint))
            return WireGuardCoverage.Unknown; // домен не резолвим при сборке

        var parsedAny = false;
        foreach (var entry in allowedIps)
        {
            // Скобки вокруг IPv6 встречаются в копипасте; маске они только мешают.
            var text = entry.Trim().Trim('[', ']');
            if (text.Length == 0)
                continue;

            var slash = text.IndexOf('/');
            var addressText = slash >= 0 ? text[..slash] : text;
            if (!IPAddress.TryParse(addressText, out var network))
                continue;
            if (network.AddressFamily != endpoint.AddressFamily)
                continue;

            var width = network.GetAddressBytes().Length * 8;
            var prefix = width;
            if (slash >= 0 && (!int.TryParse(text[(slash + 1)..], out prefix) || prefix is < 0 || prefix > width))
                continue;

            parsedAny = true;
            if (InNetwork(endpoint, network, prefix))
                return WireGuardCoverage.Covered;
        }

        return parsedAny ? WireGuardCoverage.NotCovered : WireGuardCoverage.Unknown;
    }

    private static bool InNetwork(IPAddress address, IPAddress network, int prefix)
    {
        var a = address.GetAddressBytes();
        var n = network.GetAddressBytes();
        var full = prefix / 8;
        for (var i = 0; i < full; i++)
        {
            if (a[i] != n[i])
                return false;
        }

        var rest = prefix % 8;
        if (rest == 0)
            return true;
        var mask = (byte)(0xFF << (8 - rest));
        return (a[full] & mask) == (n[full] & mask);
    }
}
