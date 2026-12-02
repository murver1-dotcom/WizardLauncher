// layer: frontend | responsibility: web UI — API client, state, every tab renderer and the event wiring
const HWID_RE = /^[0-9a-f]{64}$/i;
const API_TIMEOUT_MS = 15000;

const api = (path, options) => {
  const headers = new Headers(options?.headers);
  headers.set("X-Wizard-Token", window.__WIZARD_TOKEN || "");
  // Таймаут по умолчанию — 15 секунд. Долгие операции (первый запуск сервера:
  // скачивание движка и контента) передают timeoutMs: 0 и ждут без обрыва.
  const timeoutMs = options?.timeoutMs ?? API_TIMEOUT_MS;
  const control = new AbortController();
  const timer = timeoutMs > 0 ? setTimeout(() => control.abort(), timeoutMs) : null;
  return fetch("/v1" + path, { ...options, headers, signal: control.signal })
    .finally(() => { if (timer) clearTimeout(timer); })
    .then(async (res) => {
      const text = await res.text();
      let body = null;
      if (text) {
        try { body = JSON.parse(text); }
        catch { body = { message: "Сервер ответил не в JSON. Попробуйте позже." }; }
      }
      if (!res.ok) {
        const error = new Error(body?.message || res.statusText || "Запрос не удался.");
        error.code = body?.error;
        error.status = res.status;
        throw error;
      }
      return body;
    })
    .catch((err) => {
      if (err?.name === "AbortError") throw new Error("Сервер не отвечает (таймаут " + Math.round(timeoutMs / 1000) + " секунд).");
      if (err instanceof TypeError) throw new Error("Не удалось соединиться с сервером.");
      throw err;
    });
};

const state = {
  view: "home",
  profiles: [],
  hubs: [],
  servers: [],
  sessions: [],
  favs: new Set(),
  networks: [],
  info: null,
  lastServersAt: 0,
  selected: localStorage.getItem("wizard-profile"),
  picked: null,
  form: null,
  adding: false,
  query: "",
  note: "",
  accountError: "",
  cardErrors: {},
  expandedCards: new Set(),
  tokenOpen: new Set(),
  keyOpen: new Set(),
  details: {},
  egress: {},
  filter: { hub: "", hideEmpty: false, lang: "", region: "", rp: "", hideAdult: false, favs: false, network: "", group: "" }
};
let detailHost = null;

const $ = (id) => document.getElementById(id);
const nav = [
  ["home", "Дом", "M4 11 12 4l8 7M6 10v9h12v-9"],
  ["servers", "Серверы", "M5 7h14M5 12h14M5 17h14"],
  ["accounts", "Аккаунты", "M12 12a3.5 3.5 0 1 0-3.5-3.5A3.5 3.5 0 0 0 12 12M6 19a6 6 0 0 1 12 0"],
  ["hubs", "Хабы", "M12 3v5M12 16v5M3 12h5M16 12h5"],
  ["patcher", "Патчер", "M12 3l7 3v5c0 4.5-3 7.6-7 9-4-1.4-7-4.5-7-9V6l7-3z"],
  ["settings", "Настройки", "M12 8a4 4 0 1 0 4 4 4 4 0 0 0-4-4M12 3v2M12 19v2M3 12h2M19 12h2"]
];
// Иконки, которых нет в nav (экраны вне меню — код остаётся).
const sideIcons = {
  graph: "M12 3a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4M5 13.5a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4M19 13.5a2.2 2.2 0 1 0 0 4.4 2.2 2.2 0 0 0 0-4.4M10.9 7.2 6.3 13.6M13.1 7.2l4.6 6.4M7.3 15.8h9.4",
  plugins: "M9 3v4M15 3v4M7 7h10v3a5 5 0 0 1-10 0V7zM12 15v6"
};

function toast(text) {
  const el = $("toast");
  el.textContent = text;
  el.style.display = "block";
  clearTimeout(toast._t);
  toast._t = setTimeout(() => { el.style.display = "none"; }, 4200);
}

function svg(path) {
  const node = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  node.setAttribute("viewBox", "0 0 24 24");
  const shape = document.createElementNS("http://www.w3.org/2000/svg", "path");
  shape.setAttribute("d", path);
  node.append(shape);
  return node;
}

function typeName(type) {
  return { guest: "Гость", wizard: "Визард", alt_hub: "Альт-хаб", multiverse: "Multiverse" }[type] || type;
}

function egressName(type) {
  return {
    direct: "напрямую",
    socks5: "через прокси",
    wireguard: "через WireGuard",
    vless: "через VLESS",
    vmess: "через VMess",
    trojan: "через Trojan",
    shadowsocks: "через Shadowsocks",
    hysteria2: "через Hysteria2"
  }[type] || "через VPN";
}

function launcherName(profile) {
  if (profile.type === "wizard") return "Wizards";
  if (profile.type === "multiverse") return "Multiverse";
  if (profile.type === "alt_hub") {
    try { return new URL(profile.authUrl).host; }
    catch { return "свой auth"; }
  }
  return "—";
}

function online(profile) {
  if (profile.type === "guest") return Boolean(profile.username);
  if (profile.type === "multiverse") return profile.hasMvKey;
  return profile.tokenValid;
}

function selectedProfile() {
  return state.profiles.find((p) => p.id === state.selected) || null;
}

function disabledHubs() {
  try { return new Set(JSON.parse(localStorage.getItem("wizard-hubs-off") || "[]")); }
  catch { return new Set(); }
}

function hubEnabled(hub) {
  return !disabledHubs().has(hub.id);
}

function setHubEnabled(id, enabled) {
  const off = disabledHubs();
  if (enabled) off.delete(id);
  else off.add(id);
  localStorage.setItem("wizard-hubs-off", JSON.stringify([...off]));
}

function loadList(key) {
  try { return JSON.parse(localStorage.getItem(key) || "[]"); }
  catch { return []; }
}

function hubAnswers(hub) {
  return !hub.lastError;
}

function listedHub(hub) {
  return hubEnabled(hub) && hubAnswers(hub);
}

function enabledHubNames() {
  return new Set(state.hubs.filter(listedHub).map((hub) => hub.name.toLowerCase()));
}

function visibleServers() {
  const names = enabledHubNames();
  return state.servers.filter((server) => (server.hubs || []).some((name) => names.has(String(name).toLowerCase())));
}

function nameHit(server, query) {
  return serverTitle(server).toLowerCase().includes(query) || String(server.address || "").toLowerCase().includes(query);
}

function serversWord(count) {
  const mod10 = count % 10;
  const mod100 = count % 100;
  if (mod10 === 1 && mod100 !== 11) return "сервер";
  if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return "сервера";
  return "серверов";
}

function narrowedServers() {
  const { hub, hideEmpty, lang, region, rp, hideAdult } = state.filter;
  const query = state.query.trim().toLowerCase();
  let rows = visibleServers();
  const steps = [];
  const take = (label, next) => {
    steps.push({ label, before: rows.length, after: next.length });
    rows = next;
  };
  if (query) take("имя «" + state.query.trim() + "»", rows.filter((server) => nameHit(server, query)));
  if (state.filter.favs) take("избранное", rows.filter((server) => isFav(server.address)));
  if (state.filter.network) take("сеть «" + state.filter.network + "»", rows.filter((server) => networkOf(server.address) === state.filter.network));
  if (hub) take("хаб " + hub, rows.filter((server) => (server.hubs || []).some((item) => String(item).toLowerCase() === hub.toLowerCase())));
  if (lang) take("язык " + (langNames[lang] || lang), rows.filter((server) => hasTag(server, "lang:", lang)));
  if (region) {
    const want = canonRegion(region);
    take("регион " + (regionChoiceLabel(want) || want), rows.filter((server) => {
      const tags = (server.tags || []).map((tag) => String(tag).toLowerCase());
      return tags.some((tag) => {
        if (!tag.startsWith("region:")) return false;
        return canonRegion(tag.slice(7).split("-")[0]) === want;
      });
    }));
  }
  if (rp) take("RP " + (rpNames[rp] || rp), rows.filter((server) => hasTag(server, "rp:", rp)));
  const scoped = rows.length;
  if (hideAdult) take("скрыть 18+", rows.filter((server) => !(server.tags || []).some((tag) => String(tag).toLowerCase() === "18+")));
  if (hideEmpty) {
    const next = rows.filter((server) => Number(server.players) > 0);
    const label = rows.length && !next.length
      ? "«Скрыть пустые» убрало " + rows.length + " " + serversWord(rows.length) + (hub ? " хаба " + hub : "") + ": у " + (rows.length === 1 ? "него" : "них") + " 0 игроков"
      : "скрыть пустые";
    take(label, next);
  }
  return { rows, steps, scoped };
}

function hasTag(server, prefix, code) {
  return (server.tags || []).some((tag) => {
    const value = String(tag).toLowerCase();
    return value.startsWith(prefix) && value.slice(prefix.length).split("-")[0] === code;
  });
}

const langNames = {
  ru: "Русский", en: "English", uk: "Українська", pt: "Português", de: "Deutsch",
  fr: "Français", es: "Español", pl: "Polski", tr: "Türkçe", zh: "中文", ja: "日本語", ko: "한국어"
};
// Hub region:* tags collapse into a small allowlist (flag + short code). No raw ISO/lang leftovers.
const regionCanon = {
  eu: "eu", eu_w: "eu", eu_e: "eu",
  us: "us", us_e: "us", us_w: "us", us_c: "us",
  na: "us", am_n_w: "us", am_n_c: "us", am_n_e: "us",
  am_c: "ca",
  sa: "sa", am_s_s: "sa", am_s_e: "sa", am_s_w: "sa",
  af: "af", af_n: "af", af_c: "af", af_s: "af",
  me: "me",
  as: "as", as_n: "as", as_se: "as", as_e: "as",
  ind: "in", in: "in",
  oce: "oce", oc: "oce",
  ru: "ru", ua: "ua"
};
const regionDisplay = {
  eu: { label: "EU", iso: "eu" },
  us: { label: "US", iso: "us" },
  ca: { label: "CA", iso: "ca" },
  sa: { label: "SA", iso: "br" },
  af: { label: "AF", iso: "za" },
  me: { label: "ME", iso: "sa" },
  as: { label: "AS", iso: "cn" },
  in: { label: "IN", iso: "in" },
  oce: { label: "OCE", iso: "au" },
  ru: { label: "RU", iso: "ru" },
  ua: { label: "UA", iso: "ua" }
};
// Language tag → ISO country for a real flag image (WebView often draws emoji flags as "US"/"EN" text).
const langToIso = {
  ru: "ru", en: "gb", uk: "ua", de: "de", fr: "fr", es: "es",
  pl: "pl", pt: "br", tr: "tr", zh: "cn", ja: "jp", ko: "kr"
};
const rpNames = { none: "NRP", low: "LRP", med: "MRP", high: "HRP" };
const FACE_SMILES = ["🙂", "😊", "😎", "🤓", "😇", "🤠", "😺", "🦊"];

function canonRegion(code) {
  return regionCanon[String(code || "").toLowerCase()] || null;
}

function regionChoiceLabel(id) {
  const row = regionDisplay[id];
  return row ? row.label : null;
}

function flagImg(iso, title) {
  const code = String(iso || "").trim().toLowerCase();
  if (!/^[a-z]{2}$/.test(code) && code !== "eu") return null;
  const img = document.createElement("img");
  img.className = "flag-img";
  img.alt = (title || code).toUpperCase();
  img.title = img.alt;
  img.width = 16;
  img.height = 12;
  img.decoding = "async";
  img.loading = "lazy";
  img.src = "https://flagcdn.com/w40/" + code + ".png";
  img.addEventListener("error", () => {
    const fallback = document.createElement("span");
    fallback.className = "flag-fallback";
    fallback.textContent = img.alt;
    img.replaceWith(fallback);
  });
  return img;
}

function appendFlagLabel(host, iso, label) {
  const img = flagImg(iso, label);
  // Flag image only — never dump a long country name ("United States") as text.
  // Short codes (US/EU/RU) stay as a tiny caption next to the flag.
  const caption = String(label || "").trim();
  const short = caption.length > 0 && caption.length <= 3;
  if (img) {
    host.append(img);
    if (short) host.append(document.createTextNode(" " + caption));
    return;
  }
  host.append(document.createTextNode(short ? caption : (iso || caption || "")));
}

function appendCountryFlag(host, countryCode, countryName) {
  const code = String(countryCode || "").trim().toLowerCase();
  const title = countryName || (code ? code.toUpperCase() : "");
  const img = code ? flagImg(code, title) : null;
  if (img) {
    host.append(img);
    return true;
  }
  if (title) {
    host.append(document.createTextNode(title));
    return true;
  }
  return false;
}

function tagChoices(prefix, names, allLabel) {
  const found = new Map();
  const isRegion = prefix === "region:";
  for (const server of visibleServers()) {
    for (const tag of server.tags || []) {
      const value = String(tag).toLowerCase();
      if (!value.startsWith(prefix)) continue;
      let code = value.slice(prefix.length).split("-")[0];
      if (!code) continue;
      if (isRegion) {
        const id = canonRegion(code);
        const label = regionChoiceLabel(id);
        if (!id || !label) continue;
        found.set(id, label);
        continue;
      }
      found.set(code, names[code] || code);
    }
  }
  const options = [...found.entries()]
    .sort((a, b) => a[1].localeCompare(b[1], "en"))
    .map(([code, text]) => [code, text]);
  return [["", allLabel], ...options];
}

function iconPath(id) {
  const item = nav.find((entry) => entry[0] === id);
  if (item) return item[2];
  return sideIcons[id] || "M5 12h14";
}

function rememberRecent(address) {
  const recent = [address, ...loadList("wizard-recent").filter((item) => item !== address)].slice(0, 12);
  localStorage.setItem("wizard-recent", JSON.stringify(recent));
}

function isFav(address) {
  const key = serverKey(address);
  for (const item of state.favs) {
    if (serverKey(item) === key) return true;
  }
  return false;
}

function setFavs(addresses) {
  const next = new Set();
  for (const item of addresses || []) {
    const key = serverKey(item);
    if (key) next.add(key);
  }
  state.favs = next;
}

function toggleFav(address) {
  const key = serverKey(address);
  if (!key) return;
  const on = !isFav(key);
  if (on) state.favs.add(key);
  else {
    for (const item of [...state.favs]) {
      if (serverKey(item) === key) state.favs.delete(item);
    }
  }
  if ($("server-rows")) paintServerRows();
  else renderStage();
  api("/favorites", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ address: key })
  }).then((data) => {
    setFavs(data.addresses);
    if ($("server-rows")) paintServerRows();
  }).catch((err) => {
    if (on) state.favs.delete(key);
    else state.favs.add(key);
    if ($("server-rows")) paintServerRows();
    else renderStage();
    toast(err.message);
  });
}

async function refreshFavs() {
  const data = await api("/favorites");
  setFavs(data.addresses);
}

async function refreshNetworks() {
  try {
    const res = await fetch("/networks.json");
    if (res.ok) {
      const data = await res.json();
      state.networks = Array.isArray(data.networks) ? data.networks : [];
    }
  } catch {
    // Нет файла сетей — кнопка «Похожие» просто не показывается.
  }
}

function networkOf(address) {
  const key = serverKey(address);
  const server = state.servers.find((item) => serverKey(item.address) === key);
  const hay = [
    address,
    server?.name,
    server?.address,
    ...(server?.hubs || []),
    ...(server?.tags || [])
  ].filter(Boolean).join(" ").toLowerCase();
  for (const group of state.networks) {
    if ((group.servers || []).some((item) => serverKey(item) === key))
      return group.name || group.id || "";
    const aliases = group.aliases || [];
    if (aliases.some((alias) => hay.includes(String(alias).toLowerCase())))
      return group.name || group.id || "";
  }
  return "";
}

let swapTimer = 0;
let searchTimer = 0;
function selectTab(name) {
  closeAsk();
  clearTimeout(searchTimer); // не даём «хвосту» поиска перекинуть на другую вкладку
  if (name === state.view) return;
  const stage = $("stage");
  stage.classList.add("swap");
  clearTimeout(swapTimer);
  swapTimer = setTimeout(() => {
    state.view = name;
    document.body.dataset.view = name;
    state.adding = false;
    renderTopbar();
    renderStage();
    requestAnimationFrame(() => stage.classList.remove("swap"));
  }, 160);
}

let musicPlayer = null;
function ensureMusicPlayer() {
  const host = $("music-player");
  if (!host || !window.WizardMusic) return null;
  if (!musicPlayer) {
    musicPlayer = window.WizardMusic.mountMusicPlayer(host);
    // Token is injected by the host before/with first paint; retry once if catalogue is empty.
    const load = () => musicPlayer.refresh().then((n) => {
      if (n === 0 && !window.__WIZARD_TOKEN) {
        setTimeout(() => musicPlayer.refresh().catch(() => {}), 250);
      }
    }).catch(() => {});
    load();
  }
  return musicPlayer;
}

function renderTopbar() {
  ensureMusicPlayer();
  ensureBrand();
  const tabs = $("tabs");
  tabs.replaceChildren();
  for (const [id, label] of nav) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "tab" + (state.view === id ? " on" : "");
    button.append(document.createTextNode(label));
    button.onclick = () => selectTab(id);
    tabs.append(button);
  }
  const status = $("status");
  if (!status) return;
  status.replaceChildren();
  const profile = selectedProfile();
  const name = profile?.username || (profile ? typeName(profile.type) : "");
  if (!name) return;
  const who = document.createElement("span");
  who.className = "who-name";
  who.textContent = name;
  status.append(who);
}

function ensureBrand() {
  const brand = $("brand");
  if (!brand || brand.querySelector(".brand-video")) return;
  const logo = document.createElement("video");
  logo.className = "brand-video";
  logo.src = "cosmos.mp4";
  logo.autoplay = true;
  logo.muted = true;
  logo.loop = true;
  logo.defaultMuted = true;
  logo.playsInline = true;
  logo.controls = false;
  logo.setAttribute("playsinline", "");
  logo.addEventListener("error", () => { logo.remove(); });
  brand.replaceChildren(logo);
}

function renderStage() {
  document.body.dataset.view = state.view;
  teardownGraph();
  detailHost = null;
  const stage = $("stage");
  stage.replaceChildren();
  if (state.view === "home") stage.append(renderHome());
  else if (state.view === "graph") stage.append(renderGraph());
  else {
    const card = document.createElement("section");
    card.className = "card";
    if (state.view === "servers") renderServers(card);
    else if (state.view === "accounts") renderAccounts(card);
    else if (state.view === "hubs") renderHubs(card);
    else if (state.view === "patcher") renderPatcher(card);
    else renderSettings(card);
    stage.append(card);
  }
}

function homeQuickAddress() {
  const recent = loadList("wizard-recent");
  if (recent[0]) return recent[0];
  const fav = [...state.favs][0];
  return fav || "";
}

function homeQuickServer(address) {
  if (!address) return null;
  const key = serverKey(address);
  return state.servers.find((s) => serverKey(s.address) === key)
    || { address, name: address };
}

function renderHome() {
  const wrap = document.createElement("div");
  wrap.className = "home";

  const hero = document.createElement("div");
  hero.className = "hero";
  const video = document.createElement("video");
  video.className = "cosmos";
  video.src = "cosmos.mp4";
  video.autoplay = true;
  video.muted = true;
  video.loop = true;
  video.defaultMuted = true;
  video.playsInline = true;
  video.controls = false;
  video.setAttribute("playsinline", "");
  video.addEventListener("error", () => { video.remove(); });
  hero.append(video);

  const reduced = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  if (!reduced) {
    const onMove = (event) => {
      const box = hero.getBoundingClientRect();
      const cx = box.left + box.width / 2;
      const cy = box.top + box.height / 2;
      const dx = Math.max(-1, Math.min(1, (event.clientX - cx) / Math.max(box.width, 1)));
      const dy = Math.max(-1, Math.min(1, (event.clientY - cy) / Math.max(box.height, 1)));
      video.style.transform = "translate(" + (dx * 6) + "px," + (dy * 4) + "px)";
    };
    wrap.addEventListener("pointermove", onMove);
    wrap.addEventListener("pointerleave", () => { video.style.transform = ""; });
  }
  wrap.addEventListener("dragstart", (event) => event.preventDefault());
  wrap.append(hero, buildServerSearch());
  return wrap;
}

function buildServerSearch() {
  const wrap = document.createElement("div");
  wrap.className = "search-wrap";
  const field = document.createElement("div");
  field.className = "search-field";
  const icon = document.createElement("span");
  icon.className = "q-icon";
  icon.textContent = "⌕";
  const input = document.createElement("input");
  input.id = "q";
  input.placeholder = "Поиск сервера";
  input.setAttribute("aria-label", "Поиск сервера");
  input.setAttribute("autocomplete", "off");
  input.value = state.query;
  const suggest = document.createElement("div");
  suggest.className = "search-suggest";
  suggest.id = "search-suggest";
  suggest.setAttribute("role", "listbox");
  suggest.hidden = true;
  const syncClear = () => { clear.hidden = !input.value; };
  input.oninput = () => {
    state.query = input.value;
    syncClear();
    clearTimeout(searchTimer);
    searchTimer = setTimeout(() => {
      paintSearchSuggest(suggest);
      if (state.view === "servers") paintServerRows();
    }, 120);
  };
  input.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
      event.preventDefault();
      clearTimeout(searchTimer);
      state.query = "";
      input.value = "";
      syncClear();
      paintSearchSuggest(suggest);
      if (state.view === "servers") paintServerRows();
      return;
    }
    if (event.key !== "Enter") return;
    const name = input.value.trim();
    if (!name) return;
    event.preventDefault();
    clearTimeout(searchTimer);
    setNameFilter(name);
  });
  const clear = document.createElement("button");
  clear.type = "button";
  clear.className = "clear";
  clear.textContent = "×";
  clear.onclick = () => {
    clearTimeout(searchTimer);
    state.query = "";
    input.value = "";
    syncClear();
    paintSearchSuggest(suggest);
    if (state.view === "servers") paintServerRows();
    else if (state.view === "home") input.focus();
  };
  syncClear();
  field.append(icon, input, clear);
  wrap.append(field, suggest);
  paintSearchSuggest(suggest);
  return wrap;
}

function paintSearchSuggest(root) {
  if (!root) root = $("search-suggest");
  if (!root) return;
  const query = state.query.trim().toLowerCase();
  root.replaceChildren();
  if (!query) {
    root.hidden = true;
    return;
  }
  const matches = visibleServers().filter((server) =>
    serverTitle(server).toLowerCase().includes(query) || String(server.address || "").toLowerCase().includes(query));
  root.hidden = false;
  if (!matches.length) {
    const empty = document.createElement("div");
    empty.className = "search-suggest-empty";
    empty.textContent = state.servers.length ? "Нет такого имени." : "Список ещё грузится.";
    root.append(empty);
    return;
  }
  for (const server of matches.slice(0, 8)) {
    const item = document.createElement("button");
    item.type = "button";
    item.className = "search-suggest-item";
    item.setAttribute("role", "option");
    const name = document.createElement("span");
    name.className = "search-suggest-name";
    name.textContent = serverTitle(server);
    const meta = document.createElement("span");
    meta.className = "search-suggest-meta";
    meta.textContent = (server.players ?? 0) + (server.maxPlayers ? " / " + server.maxPlayers : "");
    item.append(name, meta);
    item.onclick = () => {
      state.query = serverTitle(server);
      state.picked = server.address;
      const input = $("q");
      if (input) input.value = state.query;
      if (state.view === "servers") {
        paintSearchSuggest(root);
        paintServerRows();
      } else {
        selectTab("servers");
      }
      inspect(server.address);
    };
    root.append(item);
  }
}

function plural(n, forms) {
  const n10 = n % 10;
  const n100 = n % 100;
  if (n10 === 1 && n100 !== 11) return forms[0];
  if (n10 >= 2 && n10 <= 4 && (n100 < 10 || n100 >= 20)) return forms[1];
  return forms[2];
}

function cardHead(_path, title, caption) {
  const head = document.createElement("header");
  head.className = "page-head";
  const heading = document.createElement("h1");
  heading.textContent = title;
  head.append(heading);
  if (caption) {
    const sub = document.createElement("p");
    sub.textContent = caption;
    head.append(sub);
  }
  return head;
}

function formatBytes(value) {
  if (!Number.isFinite(value) || value < 0) return "?";
  if (value < 1024) return value + " Б";
  if (value < 1024 * 1024) return (value / 1024).toFixed(1) + " КиБ";
  return (value / (1024 * 1024)).toFixed(1) + " МиБ";
}

// Тумблер — это переключатель, а не кнопка: роль, состояние и имя обязательны,
// иначе экранный диктор читает только подсказку и не знает, включено ли что-то.
function makeSwitch(label, on) {
  const el = document.createElement("button");
  el.type = "button";
  el.className = "switch" + (on ? " on" : "");
  el.setAttribute("role", "switch");
  el.setAttribute("aria-checked", on ? "true" : "false");
  el.setAttribute("aria-label", label);
  const knob = document.createElement("i");
  knob.setAttribute("aria-hidden", "true");
  el.append(knob);
  return el;
}

function setSwitch(el, on) {
  el.classList.toggle("on", !!on);
  el.setAttribute("aria-checked", on ? "true" : "false");
}

let patcherGen = 0;

function renderPatcher(view) {
  const gen = ++patcherGen;
  const profile = selectedProfile();
  view.append(cardHead(iconPath("patcher"), "Патчер"));

  const box = document.createElement("div");
  box.className = "patcher";
  view.append(box);

  const chosen = () => profile?.cheats || [];
  const patcherProfiles = () => (state.profiles || []).filter((p) => p.patcher !== false);

  // Объединение активных id по всем аккаунтам с патчем (для строки «активно»).
  const activeCheatIds = () => {
    const ids = new Set();
    for (const p of patcherProfiles()) {
      for (const id of p.cheats || []) ids.add(id);
    }
    return [...ids];
  };

  // Добавить id ко всем (union) — не затирая другие DLL.
  const addCheatToPatcherProfiles = async (id) => {
    const targets = patcherProfiles();
    let n = 0;
    for (const p of targets) {
      const next = [...new Set([...(p.cheats || []), id])];
      const updated = await api("/profiles/" + p.id, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ cheats: next })
      });
      Object.assign(p, updated);
      n++;
    }
    return n;
  };

  // Убрать только этот id; остальные остаются.
  const removeCheatFromPatcherProfiles = async (id) => {
    const targets = patcherProfiles();
    let n = 0;
    for (const p of targets) {
      const next = (p.cheats || []).filter((x) => x !== id);
      const updated = await api("/profiles/" + p.id, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ cheats: next })
      });
      Object.assign(p, updated);
      n++;
    }
    return n;
  };

  const paint = (data) => {
    if (gen !== patcherGen) return;
    box.replaceChildren();

    // Мастер-флаг — своя строка: он глушит всё разом и профиль не трогает.
    const master = document.createElement("div");
    master.className = "patcher-master";
    const mtext = document.createElement("div");
    mtext.className = "patcher-master-text";
    const mlabel = document.createElement("span");
    mlabel.className = "field-label";
    mlabel.id = "patcher-master-label";
    mlabel.textContent = "Все читы";
    const mhint = document.createElement("span");
    mhint.className = "sub";
    mhint.id = "patcher-master-hint";
    mhint.textContent = data.master ? "читы включены" : "читы заглушены";
    const mswitch = makeSwitch("Все читы", data.master);
    mswitch.title = "Глушит все читы разом, выбор профилей не меняется";
    mswitch.setAttribute("aria-describedby", "patcher-master-hint");
    mswitch.onclick = () => {
      mswitch.disabled = true;
      api("/patcher/master", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ enabled: !data.master })
      }).then((next) => {
        data.master = next.master;
        paint(data);
        toast(next.saved === false
          ? "Не сохранено: файл настроек недоступен."
          : next.master ? "Читы разглушены." : "Все читы заглушены.");
      }).catch((err) => toast(err.message))
        .finally(() => { if (mswitch.isConnected) mswitch.disabled = false; });
    };
    mtext.append(mlabel, mhint);
    master.append(mtext, mswitch);
    box.append(master);

    if (!data.master) {
      const muted = document.createElement("div");
      muted.className = "patcher-note warn";
      muted.textContent = "Все читы заглушены: в окно ничего не инжектится, ни один профиль.";
      box.append(muted);
    }

    // Сторонний код executable только по явному флагу профиля (C6).
    const third = document.createElement("div");
    third.className = "patcher-master";
    const thirdText = document.createElement("div");
    thirdText.className = "patcher-master-text";
    const thirdLabel = document.createElement("span");
    thirdLabel.className = "field-label";
    thirdLabel.textContent = "Сторонние DLL";
    const thirdHint = document.createElement("span");
    thirdHint.className = "sub";
    thirdHint.id = "patcher-thirdparty-hint";
    thirdHint.textContent = profile
      ? "Исполняет чужой код — используйте только в изолированной VM"
      : "Выберите профиль, чтобы изменить флаг";
    const thirdSwitch = makeSwitch("Разрешить сторонние DLL", !!profile?.allowThirdParty);
    thirdSwitch.title = "Разрешить выполнение пакетов без метки Wizard.*";
    thirdSwitch.setAttribute("aria-describedby", "patcher-thirdparty-hint");
    thirdSwitch.disabled = !profile;
    thirdSwitch.onclick = async () => {
      if (!profile) return;
      const enabled = !profile.allowThirdParty;
      thirdSwitch.disabled = true;
      try {
        const updated = await api("/profiles/" + profile.id, {
          method: "PATCH",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ allowThirdParty: enabled })
        });
        Object.assign(profile, updated);
        toast(enabled
          ? "Сторонние DLL разрешены для этого профиля."
          : "Сторонние DLL запрещены.");
        load();
      } catch (err) {
        toast(err.message);
        load();
      }
    };
    thirdText.append(thirdLabel, thirdHint);
    third.append(thirdText, thirdSwitch);
    box.append(third);

    const row = document.createElement("div");
    row.className = "patcher-row";
    // Строка добавляется в бокс сразу: детали и чип целостности ниже встанут под неё,
    // а не над пикером, который они описывают.
    box.append(row);

    if (data.broken) {
      const broken = document.createElement("div");
      broken.className = "patcher-note bad";
      broken.textContent = "Папка читов недоступна: " + data.broken;
      row.append(broken);
    } else if (!data.entries.length) {
      const empty = document.createElement("div");
      empty.className = "sub";
      empty.textContent = "В папке пусто. Положите .dll и нажмите «Обновить».";
      row.append(empty);
    } else {
      const field = document.createElement("div");
      field.className = "patcher-field";
      const flabel = document.createElement("label");
      flabel.className = "field-label patcher-field-label";
      flabel.htmlFor = "patcher-file";
      flabel.textContent = "Файл";
      const select = document.createElement("select");
      select.id = "patcher-file";
      select.setAttribute("aria-label", "Файл чита");
      for (const entry of data.entries) {
        const option = document.createElement("option");
        option.value = entry.id;
        // Папка-пакет показывается как пакет: имя, стандарт и главный файл, а не 23 DLL.
        option.textContent = entry.packageRoot
          ? entry.name + " · " + (entry.packageKind || "managed") + " · " + entry.fileName
              + (entry.trusted === false ? " · сторонний" : "")
          : entry.fileName;
        select.append(option);
      }
      // Если у профиля уже включён DLL — сразу показываем его, а не «первый в папке».
      const activeCheat = chosen().find((id) => data.entries.some((e) => e.id === id));
      const initialId = (activeCheat && data.entries.some((e) => e.id === activeCheat))
        ? activeCheat
        : (data.selected && data.entries.some((e) => e.id === data.selected)
          ? data.selected
          : data.entries[0].id);
      select.value = initialId;
      field.append(flabel, select);
      row.append(field);

      const current = () => data.entries.find((e) => e.id === select.value) || null;
      const on = () => {
        // Инжект «включён», если хотя бы у одного профиля с патчем есть этот id.
        return patcherProfiles().some((p) => (p.cheats || []).includes(select.value));
      };
      const entry = current();
      // Запуск берёт любой файл из папки: пин и изменённый хеш больше не блокируют.
      const blocked = !entry;
      const off = !data.master;
      const verb = on() ? "Выключить" : "Включить";
      const patcherCount = patcherProfiles().length;

      const toggle = makeSwitch("Инжект: " + (entry?.fileName || "файл"), on());
      toggle.title = !data.master
        ? verb + " инжект — все читы заглушены, в окно не попадёт"
        : patcherCount === 0
          ? "Нет аккаунтов с патчем"
          : verb + " инжект во все окна аккаунтов с патчем (" + patcherCount + ")";
      toggle.disabled = blocked || !data.master || patcherCount === 0;
      toggle.setAttribute("aria-describedby", "patcher-integrity");
      toggle.onclick = async () => {
        if (!entry) return;
        const wasOn = on();
        toggle.disabled = true;
        try {
          const n = wasOn
            ? await removeCheatFromPatcherProfiles(entry.id)
            : await addCheatToPatcherProfiles(entry.id);
          if (!wasOn)
            await api("/patcher/select", {
              method: "POST",
              headers: { "Content-Type": "application/json" },
              body: JSON.stringify({ id: entry.id })
            }).then((next) => { data.selected = next.selected; }).catch(() => {});
          paint(data);
          const caveat = !data.master
            ? " — но все читы заглушены, в окно не попадёт"
            : "";
          toast(wasOn
            ? "Инжект выключен у " + n + " акк. с патчем: " + entry.fileName
            : "Инжект добавлен у " + n + " акк. с патчем: " + entry.fileName + caveat);
        } catch (err) {
          toast(err.message);
          load();
        } finally {
          if (toggle.isConnected) toggle.disabled = false;
        }
      };
      row.append(toggle);

      const withCheat = patcherProfiles().filter((p) => (p.cheats || []).includes(select.value)).length;
      if (patcherCount > 1 && withCheat > 0 && withCheat < patcherCount) {
        const spread = document.createElement("div");
        spread.className = "patcher-note warn";
        spread.textContent = "Сейчас у " + withCheat + " из " + patcherCount
          + " акк. с патчем — включите инжект ещё раз, чтобы выровнять все окна.";
        box.append(spread);
      }

      const activeIds = activeCheatIds();
      if (activeIds.length) {
        const active = document.createElement("div");
        active.className = "patcher-note";
        const names = activeIds.map((id) => {
          const e = data.entries.find((x) => x.id === id);
          return e ? e.fileName : id;
        });
        active.textContent = "Активно: " + names.join(", ");
        box.append(active);
      }

      row.classList.toggle("muted", off);

      // Select только подсвечивает файл в UI — не затирает другие включённые DLL.
      select.onchange = async () => {
        const nextId = select.value;
        try {
          const next = await api("/patcher/select", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ id: nextId })
          });
          data.selected = next.selected;
          paint(data);
        } catch (err) {
          select.value = data.selected || data.entries[0].id;
          toast(err.message);
          load();
        }
      };

      const details = document.createElement("div");
      details.className = "patcher-details" + (off ? " muted" : "");
      if (entry) {
        const parts = [
          formatBytes(entry.size),
          entry.version ? "v" + entry.version : "без версии",
          entry.sha256.slice(0, 16) + "…"
        ];
        details.textContent = parts.join(" · ") + " · ";
        const unsigned = document.createElement("b");
        unsigned.textContent = entry.signed ? "подписана" : "не подписана";
        details.append(unsigned);
        if (entry.packageRoot) {
          details.append(" · пакет: " + (entry.packageKind || "managed") + " · " + entry.fileName);
        }
        if (!entry.hasContract) {
          details.append(" · без контракта: ModuleInitializer / Attach / либо GameClient (Cypher)");
        }
        if (entry.trusted === false) {
          const foreign = document.createElement("span");
          foreign.className = "chip";
          foreign.textContent = "сторонний";
          foreign.title = "Без AllowThirdParty этот пакет не будет загружен";
          details.append(" · ", foreign);
        }
      }
      box.append(details);

      const integrity = document.createElement("div");
      integrity.className = "patcher-integrity" + (off ? " muted" : "");
      integrity.id = "patcher-integrity";
      if (entry) {
        const chip = document.createElement("span");
        chip.className = "chip state-" + entry.state;
        const glyph = document.createElement("b");
        glyph.className = "chip-glyph";
        glyph.setAttribute("aria-hidden", "true");
        glyph.textContent = entry.state === "ok" ? "✓" : entry.state === "changed" ? "!" : "✕";
        chip.append(glyph, entry.state === "ok"
          ? "цела"
          : entry.state === "changed"
            ? "изменён"
            : "не закреплён");
        integrity.append(chip);

        // Изменённый файл всё равно грузится: предупреждение информативное,
        // а «Перепиновать» просто обновляет эталон для паспорта файла.
        if (entry.state === "changed") {
          const skip = document.createElement("span");
          skip.className = "patcher-note warn";
          skip.textContent = "Файл изменён после закрепления — запуск всё равно возьмёт его. «Перепиновать» обновит эталон.";
          integrity.append(skip);
        }

        if (entry.state !== "ok") {
          const repin = document.createElement("button");
          repin.type = "button";
          repin.className = "tiny ghost";
          repin.textContent = entry.state === "changed" ? "Перепиновать" : "Закрепить";
          repin.onclick = () => {
            repin.disabled = true;
            api("/patcher/pin", {
              method: "POST",
              headers: { "Content-Type": "application/json" },
              body: JSON.stringify({ id: entry.id })
            }).then((next) => {
              toast(next.saved === false
                ? "Не сохранено: файл настроек недоступен."
                : "Эталон обновлён: " + entry.fileName);
              load();
            }).catch((err) => toast(err.message))
              .finally(() => { if (repin.isConnected) repin.disabled = false; });
          };
          integrity.append(repin);
        }
      }
      box.append(integrity);
    }

    if (data.missingAssets?.length) {
      const warn = document.createElement("div");
      warn.className = "patcher-note warn";
      warn.textContent = "Не хватает файлов лаунчера: " + data.missingAssets.join(", ");
      box.append(warn);
    }

    if (profile && !profile.patcher) {
      const off = document.createElement("div");
      off.className = "patcher-note warn";
      off.textContent = "У профиля выключен патч: ни HWID, ни читы в окно не попадут.";
      box.append(off);
    }

    const actions = document.createElement("div");
    actions.className = "patcher-actions";

    const open = document.createElement("button");
    open.type = "button";
    open.className = "tiny ghost";
    open.textContent = "Открыть папку";
    open.onclick = () => {
      api("/patcher/open-folder", { method: "POST" })
        .then(() => load())
        .catch((err) => toast(err.message));
    };
    actions.append(open);

    const folderInput = document.createElement("input");
    folderInput.className = "field";
    folderInput.type = "text";
    folderInput.placeholder = "Папка читов";
    folderInput.setAttribute("aria-label", "Папка внутри папки читов");
    actions.append(folderInput);

    const addFolder = document.createElement("button");
    addFolder.type = "button";
    addFolder.className = "tiny ghost";
    addFolder.textContent = "Добавить папку как чит";
    addFolder.title = "Папка должна лежать внутри папки читов; создаёт cheat.json с главным DLL";
    addFolder.onclick = async () => {
      const path = folderInput.value.trim();
      if (!path) { toast("Укажите имя папки внутри папки читов."); return; }
      addFolder.disabled = true;
      try {
        const next = await api("/patcher/add-folder", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ path: path.trim() })
        });
        toast("Пакет добавлен: " + next.id + " · " + next.entry);
        load();
      } catch (err) {
        toast(err.message);
      } finally {
        if (addFolder.isConnected) addFolder.disabled = false;
      }
    };
    actions.append(addFolder);

    const refresh = document.createElement("button");
    refresh.type = "button";
    refresh.className = "tiny ghost";
    refresh.textContent = "Обновить";
    refresh.onclick = () => load();
    actions.append(refresh);

    box.append(actions);

    if (data.running) {
      const hint = document.createElement("div");
      hint.className = "patcher-note warn";
      hint.textContent = "Игра уже запущена: изменение применится при следующем запуске.";
      box.append(hint);
    }

    const foot = document.createElement("div");
    foot.className = "sub";
    const ready = data.entries.filter((e) => e.state === "ok").length;
    if (profile && !profile.patcher) {
      foot.textContent = "Патч профиля выключен.";
    } else if (!data.master) {
      foot.textContent = "Все читы заглушены.";
    } else if (data.entries.length) {
      foot.textContent = data.entries.length + " · " + ready + " к инжекту";
    } else {
      foot.textContent = "Папка пуста";
    }
    box.append(foot);
  };

    const load = () => {
      // Перерисовка могла сменить вкладку: бокс уже не в документе — не трогаем осиротевшее дерево.
      if (gen !== patcherGen) return;
      api("/patcher/dlls")
        .then(async (data) => {
          // Разовая проверка статики лаунчера: пропавший файл иначе ломает экран молча.
          data.missingAssets = await api("/health")
            .then((health) => health.webAssets?.missing || [])
            .catch(() => []);
          paint(data);
        })
        .catch((err) => {
          box.replaceChildren();
          const fail = document.createElement("div");
          fail.className = "sub";
          fail.textContent = "Не удалось прочитать папку: " + err.message;
          box.append(fail);
        });
  };

  load();
  window.addEventListener("focus", load, { once: true });
}

function buildCheatControlPanel() {
  const wrap = document.createElement("div");
  wrap.className = "cheat-control";
  wrap.append(sectionLabel("УПРАВЛЕНИЕ ЧИТОМ"));

  const status = document.createElement("div");
  status.className = "sub cheat-control-status";
  status.textContent = "Выбери окно с Melee…";

  const select = document.createElement("select");
  select.className = "field";
  select.setAttribute("aria-label", "Окно клиента");

  const eye = document.createElement("select");
  eye.className = "field";
  eye.setAttribute("aria-label", "Eye layer");
  [
    [0, "Eye off"],
    [1, "Eye soft"],
    [2, "Eye mid"],
    [3, "Eye far"]
  ].forEach(([value, label]) => {
    const opt = document.createElement("option");
    opt.value = String(value);
    opt.textContent = label;
    eye.append(opt);
  });

  let painting = false;
  const meleeSw = makeSwitch("Melee", false);
  const espSw = makeSwitch("ESP", false);
  const detailsSw = makeSwitch("ESP details", false);
  const faceSw = makeSwitch("Face target", true);
  const aimSw = makeSwitch("Aim assist", false);
  const silentSw = makeSwitch("Silent aim", false);
  const slipSw = makeSwitch("Auto walk on slip", true);

  const paint = (snap) => {
    painting = true;
    setSwitch(meleeSw, !!snap.meleeArmed);
    setSwitch(espSw, !!snap.espEnabled);
    setSwitch(detailsSw, !!snap.espDetails);
    setSwitch(faceSw, snap.faceTarget !== false);
    setSwitch(aimSw, !!snap.aimAssist);
    setSwitch(silentSw, !!snap.silentAim);
    setSwitch(slipSw, snap.autoSlipWalk !== false);
    eye.value = String(Math.max(0, Math.min(3, Number(snap.eyeLayer) || 0)));
    status.textContent = "range " + Math.round(snap.espRange || 0)
      + " · Eye L" + (snap.eyeLayer ?? 0)
      + " · " + (snap.meleeArmed ? "melee" : "idle")
      + (snap.silentAim ? " · silent" : snap.aimAssist ? " · aim" : "")
      + (snap.autoSlipWalk !== false ? " · slip-walk" : "");
    painting = false;
  };

  const selected = () => {
    const [profileId, processId] = (select.value || "").split("|");
    if (!profileId || !processId) return null;
    return { profileId, processId: Number(processId) };
  };

  const push = async (body) => {
    const sel = selected();
    if (!sel) {
      status.textContent = "Выбери окно.";
      return;
    }
    try {
      const snap = await api("/cheat/control", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ ...sel, ...body })
      });
      paint(snap);
    } catch (err) {
      status.textContent = err.message || "Не удалось.";
    }
  };

  const pull = async () => {
    const sel = selected();
    if (!sel) {
      status.textContent = "Выбери окно.";
      return;
    }
    try {
      const snap = await api("/cheat/control?" + new URLSearchParams(sel).toString());
      paint(snap);
    } catch (err) {
      status.textContent = err.message || "Pipe недоступен.";
    }
  };

  const refreshSessions = async () => {
    try {
      const sessions = await api("/sessions");
      const prev = select.value;
      select.replaceChildren();
      const blank = document.createElement("option");
      blank.value = "";
      blank.textContent = "Окно…";
      select.append(blank);
      for (const s of sessions || []) {
        const opt = document.createElement("option");
        opt.value = s.profileId + "|" + s.processId;
        const profile = (state.profiles || []).find((p) => p.id === s.profileId);
        opt.textContent = (profile?.username || s.profileId.slice(0, 8)) + " · pid " + s.processId;
        select.append(opt);
      }
      if (prev && [...select.options].some((o) => o.value === prev)) select.value = prev;
    } catch (err) {
      status.textContent = err.message || "Нет сессий.";
    }
  };

  const bindSwitch = (el, key) => {
    el.onclick = () => {
      if (painting) return;
      const next = !el.classList.contains("on");
      setSwitch(el, next);
      const body = {};
      body[key] = next;
      push(body);
    };
  };
  bindSwitch(meleeSw, "meleeArmed");
  bindSwitch(espSw, "espEnabled");
  bindSwitch(detailsSw, "espDetails");
  bindSwitch(faceSw, "faceTarget");
  bindSwitch(aimSw, "aimAssist");
  bindSwitch(silentSw, "silentAim");
  bindSwitch(slipSw, "autoSlipWalk");
  eye.onchange = () => {
    if (!painting) push({ eyeLayer: Number(eye.value) });
  };
  select.onchange = () => pull();

  const head = document.createElement("div");
  head.className = "cheat-control-head";
  const refresh = document.createElement("button");
  refresh.type = "button";
  refresh.className = "tiny ghost";
  refresh.textContent = "Обновить";
  refresh.onclick = () => refreshSessions().then(pull);
  head.append(select, refresh);

  const rows = document.createElement("div");
  rows.className = "cheat-control-rows";
  const row = (label, control) => {
    const el = document.createElement("div");
    el.className = "setting";
    const title = document.createElement("span");
    title.textContent = label;
    el.append(title, control);
    return el;
  };
  rows.append(
    row("Melee armed", meleeSw),
    row("ESP", espSw),
    row("ESP details", detailsSw),
    row("Face target", faceSw),
    row("Aim assist", aimSw),
    row("Silent aim", silentSw),
    row("Walk on slip", slipSw),
    row("Eye range", eye)
  );

  wrap.append(head, rows, status);
  refreshSessions();
  return wrap;
}

function buildBotsPanel() {
  const wrap = document.createElement("div");
  wrap.className = "bots-panel";
  const title = document.createElement("div");
  title.className = "section-label";
  title.textContent = "БОТЫ / CORE AI";
  const status = document.createElement("div");
  status.className = "sub";
  status.textContent = "Оркестрация профилей по сценарию idle.";
  const profile = document.createElement("select");
  profile.className = "field";
  const address = document.createElement("input");
  address.className = "field";
  address.placeholder = "ss14://127.0.0.1:1212";
  address.value = "ss14://127.0.0.1:1212";
  const reports = document.createElement("div");
  reports.className = "sub";
  const fillProfiles = () => {
    profile.replaceChildren();
    for (const p of state.profiles || []) {
      const opt = document.createElement("option");
      opt.value = p.id;
      opt.textContent = p.username || p.id.slice(0, 8);
      profile.append(opt);
    }
  };
  const refresh = async () => {
    fillProfiles();
    try {
      const list = await api("/bots/reports");
      if (!list?.length) {
        reports.textContent = "Отчётов пока нет.";
        return;
      }
      reports.textContent = list.slice(0, 8).map((r) =>
        (r.username || r.profileId.slice(0, 8)) + ": " + r.status
        + " · " + Math.round((r.totalMs || 0) / 1000) + "s"
        + (r.lastError ? " · " + r.lastError : "")
      ).join("\n");
      reports.style.whiteSpace = "pre-wrap";
    } catch (err) {
      reports.textContent = err.message || "Нет отчётов.";
    }
  };
  const actions = document.createElement("div");
  actions.className = "actions";
  const start = document.createElement("button");
  start.type = "button";
  start.className = "tiny";
  start.textContent = "Старт";
  start.onclick = async () => {
    try {
      await api("/bots/start", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ profileId: profile.value, address: address.value.trim(), scenario: "idle" })
      });
      toast("Бот запущен.");
      await refresh();
    } catch (err) {
      toast(err.message || "Не удалось.");
    }
  };
  const stop = document.createElement("button");
  stop.type = "button";
  stop.className = "tiny ghost";
  stop.textContent = "Стоп";
  stop.onclick = async () => {
    try {
      await api("/bots/stop", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ profileId: profile.value })
      });
      toast("Бот остановлен.");
      await refresh();
    } catch (err) {
      toast(err.message || "Не удалось.");
    }
  };
  actions.append(start, stop);
  wrap.append(title, status, profile, address, actions, reports);
  refresh();
  return wrap;
}

function renderServers(view) {
  view.classList.add("servers-view");
  const left = document.createElement("div");
  left.className = "servers-left";
  left.append(cardHead(iconPath("servers"), "Серверы"));
  const search = buildServerSearch();
  search.classList.add("search-wrap-servers");
  const filters = document.createElement("div");
  filters.className = "filters";
  filters.append(
    hubMenu(),
    choiceField("Язык", "lang", tagChoices("lang:", langNames, "Все языки")),
    choiceField("Регион", "region", tagChoices("region:", regionDisplay, "Все регионы")),
    choiceField("RP", "rp", [["", "Любой"], ...Object.entries(rpNames)]),
    emptySwitch(),
    adultSwitch(),
    favChip()
  );
  if (state.filter.network) {
    const netChip = document.createElement("button");
    netChip.type = "button";
    netChip.className = "chip chip-toggle on";
    netChip.textContent = state.filter.network + " ×";
    netChip.onclick = () => {
      state.filter.network = "";
      renderStage();
    };
    filters.append(netChip);
  }
  const note = document.createElement("div");
  note.id = "compat";
  note.className = "sub launch-note" + (state.note ? " on" : "");
  note.textContent = state.note;
  const sessions = document.createElement("div");
  sessions.id = "sessions";
  sessions.className = "row";
  const shown = document.createElement("div");
  shown.id = "shown";
  shown.className = "sub foot-row";
  const shownText = document.createElement("span");
  shownText.id = "shown-text";
  const refresh = document.createElement("button");
  refresh.type = "button";
  refresh.className = "tiny ghost";
  refresh.textContent = "⟳ Обновить";
  refresh.onclick = async () => {
    refresh.disabled = true;
    refresh.textContent = "Обновляю…";
    try {
      await refreshServers();
    } catch (err) {
      toast(err.message);
    } finally {
      refresh.disabled = false;
      refresh.textContent = "⟳ Обновить";
    }
  };
  shown.append(shownText, refresh);
  const list = document.createElement("div");
  list.id = "server-rows";
  list.className = "grow card-grid";
  const direct = buildDirectIpBar();
  left.append(search, direct, filters, sessions, note, list, shown);
  const detail = document.createElement("aside");
  detail.className = "server-detail";
  view.append(left, detail);
  detailHost = detail;
  paintSessions(sessions);
  paintServerRows(list);
  paintServerDetail(detail);
}

function normalizePlayAddress(raw) {
  let text = String(raw || "").trim();
  if (!text) return "";
  if (!/^[a-z][a-z0-9+.-]*:\/\//i.test(text))
    text = "ss14://" + text;
  return text;
}

function buildDirectIpBar() {
  const wrap = document.createElement("div");
  wrap.className = "direct-ip";
  const field = document.createElement("div");
  field.className = "search-field direct-ip-field";
  const input = document.createElement("input");
  input.type = "text";
  input.placeholder = "IP или ss14://host:1212 — зайти по адресу";
  input.autocomplete = "off";
  input.spellcheck = false;
  input.value = localStorage.getItem("wizard-direct-ip") || "";
  const go = document.createElement("button");
  go.type = "button";
  go.className = "tiny";
  go.textContent = "Зайти";
  go.title = "Выбрать аккаунт и зайти по этому адресу (VPN аккаунта как обычно)";
  const run = () => {
    const address = normalizePlayAddress(input.value);
    if (!address) {
      toast("Введите IP или ss14://адрес.");
      input.focus();
      return;
    }
    try {
      const u = new URL(address);
      if (u.protocol !== "ss14:" && u.protocol !== "ss14s:")
        throw new Error("нужен ss14://");
      if (!u.hostname)
        throw new Error("нет хоста");
    } catch {
      toast("Адрес не разобран. Пример: 203.0.113.5 или ss14://host:1212");
      return;
    }
    localStorage.setItem("wizard-direct-ip", input.value.trim());
    openLaunch(address, { title: "Каким аккаунтом зайти" });
  };
  go.onclick = run;
  input.addEventListener("keydown", (ev) => {
    if (ev.key === "Enter") {
      ev.preventDefault();
      run();
    }
  });
  field.append(input, go);
  wrap.append(field);
  return wrap;
}

function hubMenu() {
  const options = [["", "Все хабы"]];
  for (const hub of state.hubs.filter(listedHub)) options.push([hub.name, hub.name]);
  return choiceField("Хаб", "hub", options);
}

function favChip() {
  // Filter control — not the same glyph as add/remove stars on rows.
  const chip = document.createElement("button");
  chip.type = "button";
  chip.className = "chip chip-toggle chip-fav-filter" + (state.filter.favs ? " on" : "");
  chip.setAttribute("aria-pressed", state.filter.favs ? "true" : "false");
  chip.title = state.filter.favs ? "Показаны только избранные" : "Показать избранные";
  const mark = document.createElement("span");
  mark.className = "fav-filter-mark";
  mark.setAttribute("aria-hidden", "true");
  mark.textContent = "◈";
  chip.append(mark, document.createTextNode(" Избранное"));
  chip.onclick = () => {
    state.filter.favs = !state.filter.favs;
    renderStage();
  };
  return chip;
}

function starIcon(filled) {
  const node = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  node.setAttribute("viewBox", "0 0 24 24");
  node.setAttribute("aria-hidden", "true");
  node.classList.add("star-icon");
  const shape = document.createElementNS("http://www.w3.org/2000/svg", "path");
  shape.setAttribute("d", "M12 3.2l2.4 4.9 5.4.8-3.9 3.8.9 5.4L12 15.6 7.2 18.1l.9-5.4L4.2 8.9l5.4-.8z");
  if (filled) {
    shape.setAttribute("fill", "currentColor");
    shape.setAttribute("stroke", "none");
  } else {
    shape.setAttribute("fill", "none");
    shape.setAttribute("stroke", "currentColor");
    shape.setAttribute("stroke-width", "1.6");
    shape.setAttribute("stroke-linejoin", "round");
  }
  node.append(shape);
  return node;
}

function favToggleButton(address, opts = {}) {
  const on = isFav(address);
  const button = document.createElement("button");
  button.type = "button";
  button.className = "star-btn" + (on ? " on" : " add") + (opts.tiny === false ? "" : " tiny ghost");
  button.title = on ? "Убрать из избранного" : "Добавить в избранное";
  button.setAttribute("aria-label", button.title);
  button.append(starIcon(on));
  if (opts.label) button.append(document.createTextNode(on ? " В избранном" : " В избранное"));
  button.onclick = (event) => {
    event.stopPropagation();
    toggleFav(address);
    if (opts.after) opts.after();
    else if ($("server-rows")) paintServerRows();
    else renderStage();
  };
  return button;
}

function paintChoiceLabel(host, key, value, text) {
  host.replaceChildren();
  if (!value) {
    host.append(document.createTextNode(text));
    return;
  }
  if (key === "region") {
    const iso = regionDisplay[value]?.iso;
    appendFlagLabel(host, iso, text);
    return;
  }
  if (key === "lang") {
    appendFlagLabel(host, langToIso[value] || value, text);
    return;
  }
  host.append(document.createTextNode(text));
}

function choiceField(label, key, options) {
  if (!options.some(([value]) => value === state.filter[key])) state.filter[key] = "";
  const field = document.createElement("label");
  field.className = "picker";
  field.append(document.createTextNode(label));
  const menu = document.createElement("div");
  menu.className = "menu";
  const current = options.find(([value]) => value === state.filter[key]) || options[0];
  const button = document.createElement("button");
  button.type = "button";
  button.className = "menu-btn";
  paintChoiceLabel(button, key, current[0], current[1]);
  const list = document.createElement("div");
  list.className = "menu-list";
  for (const [value, text] of options) {
    const item = document.createElement("button");
    item.type = "button";
    paintChoiceLabel(item, key, value, text);
    if (value === state.filter[key]) item.className = "on";
    item.addEventListener("pointerdown", (event) => {
      event.preventDefault();
      event.stopPropagation();
      state.filter[key] = value;
      paintChoiceLabel(button, key, value, text);
      for (const child of list.children) child.classList.toggle("on", child === item);
      menu.classList.remove("open");
      paintServerRows();
    });
    list.append(item);
  }
  button.addEventListener("pointerdown", (event) => {
    event.preventDefault();
    event.stopPropagation();
    const open = !menu.classList.contains("open");
    document.querySelectorAll(".menu.open").forEach((el) => el.classList.remove("open"));
    if (open) menu.classList.add("open");
  });
  menu.append(button, list);
  field.append(menu);
  return field;
}

function emptySwitch() {
  const field = document.createElement("label");
  field.className = "picker";
  const caption = document.createElement("span");
  caption.className = "picker-label";
  caption.textContent = "Скрыть пустые";
  const toggle = makeSwitch("Скрыть пустые", state.filter.hideEmpty);
  toggle.onclick = () => {
    state.filter.hideEmpty = !state.filter.hideEmpty;
    setSwitch(toggle, state.filter.hideEmpty);
    paintServerRows();
  };
  field.append(caption, toggle);
  return field;
}

function adultSwitch() {
  const field = document.createElement("label");
  field.className = "picker";
  const caption = document.createElement("span");
  caption.className = "picker-label";
  caption.textContent = "Скрыть 18+";
  const toggle = makeSwitch("Скрыть 18+", state.filter.hideAdult);
  toggle.onclick = () => {
    state.filter.hideAdult = !state.filter.hideAdult;
    setSwitch(toggle, state.filter.hideAdult);
    paintServerRows();
  };
  field.append(caption, toggle);
  return field;
}

function paintServerRows(root) {
  if (!root) root = $("server-rows");
  if (!root) return;
  root.replaceChildren();
  const view = narrowedServers();
  paintShown(view, root.parentElement);
  if (!view.rows.length) {
    const empty = document.createElement("div");
    empty.className = "sub";
    if (!state.servers.length) empty.textContent = "Список ещё грузится.";
    else {
      const killer = view.steps.find((step) => step.before > 0 && step.after === 0);
      empty.textContent = killer ? "Список пуст: " + killer.label + "." : "Под этот выбор ничего нет.";
    }
    root.append(empty);
    return;
  }
  for (const server of view.rows) root.append(serverRow(server, isFav(server.address), false));
  const picked = root.querySelector(".server.on");
  if (picked) picked.scrollIntoView({ block: "nearest" });
}

// Футер: «Показано X из Y · Обновлено N сек назад»
function paintShown(view, scope) {
  if (!view) view = narrowedServers();
  const target = (scope && scope.querySelector("#shown-text"))
    || document.getElementById("shown-text")
    || $("shown");
  if (!target) return;
  const age = state.lastServersAt
    ? " · Обновлено " + Math.max(0, Math.round((Date.now() - state.lastServersAt) / 1000)) + " сек назад"
    : "";
  target.textContent = "Показано " + view.rows.length + " из " + view.scoped + age;
}

function fmtElapsed(from) {
  const ms = Date.now() - new Date(from).getTime();
  if (!Number.isFinite(ms) || ms < 0) return "";
  const total = Math.floor(ms / 1000);
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  const pad = (n) => String(n).padStart(2, "0");
  return h > 0 ? h + ":" + pad(m) + ":" + pad(s) : m + ":" + pad(s);
}

function paintServerDetail(host) {
  host = host || detailHost;
  if (!host) return;
  host.replaceChildren();
  const server = state.servers.find((item) => serverKey(item.address) === serverKey(state.picked));
  if (!server) {
    const empty = document.createElement("div");
    empty.className = "sub detail-empty";
    empty.textContent = "Выберите сервер — карточка появится здесь.";
    host.append(empty);
    return;
  }
  const info = state.info && serverKey(state.info.address) === serverKey(server.address) ? state.info : null;

  const heading = document.createElement("div");
  heading.className = "detail-heading";
  heading.append(serverMark(server));
  const title = document.createElement("h2");
  title.className = "detail-title";
  title.textContent = displayServerTitle(server);
  heading.append(title);

  const addr = document.createElement("button");
  addr.type = "button";
  addr.className = "detail-addr";
  addr.textContent = server.address;
  addr.title = "Скопировать адрес";
  addr.onclick = async () => {
    try {
      await navigator.clipboard.writeText(server.address);
      toast("Адрес скопирован.");
    } catch {
      toast("Не вышло скопировать: " + server.address);
    }
  };

  const stats = document.createElement("div");
  stats.className = "detail-stats";
  const players = document.createElement("span");
  players.className = "chip players";
  players.textContent = (server.players ?? 0) + (server.maxPlayers ? " / " + server.maxPlayers : "");
  stats.append(players);
  if (server.roundStartedAt) {
    const round = document.createElement("span");
    round.className = "chip";
    round.textContent = "раунд " + fmtElapsed(server.roundStartedAt);
    stats.append(round);
  }
  const auth = document.createElement("span");
  auth.className = "chip";
  auth.textContent = info ? "вход: " + String(info.authMode || "?").toLowerCase() : "вход …";
  stats.append(auth);

  const tags = document.createElement("div");
  tags.className = "detail-chips";
  for (const chip of serverChips(server)) tags.append(chip);

  const meta = document.createElement("div");
  meta.className = "sub";
  const bits = [(server.hubs || []).join(", "), server.engineType || server.engine].filter(Boolean);
  meta.textContent = bits.join(" · ");

  host.append(heading, addr, stats, tags, meta);

  if (info && info.description) {
    const desc = document.createElement("div");
    desc.className = "detail-desc";
    desc.textContent = info.description;
    host.append(desc);
  }

  if (info && info.links && Object.keys(info.links).length) {
    const links = document.createElement("div");
    links.className = "detail-links";
    for (const [label, url] of Object.entries(info.links)) {
      const link = document.createElement("button");
      link.type = "button";
      link.className = "tiny ghost";
      link.textContent = label.includes("discord") || label.toLowerCase().includes("дс") ? "◈ " + label : label;
      link.onclick = () => window.open(url, "_blank");
      links.append(link);
    }
    host.append(links);
  }

  const actions = document.createElement("div");
  actions.className = "detail-actions";
  const sel = selectedProfile();
  const mode = String(info?.authMode || server.authMode || "").trim().toLowerCase();
  // Exact "required" only — do not match substrings, and only hard-block when NO account can log in.
  const needsAuth = mode === "required";
  const canAuth = (profile) => profile && profile.type !== "guest" && online(profile);
  const anyCanAuth = state.profiles.some(canAuth);
  const blocked = needsAuth && !anyCanAuth;
  const launch = document.createElement("button");
  launch.type = "button";
  launch.className = "launch primary";
  launch.textContent = "Запустить →";
  launch.disabled = !!blocked;
  launch.onclick = () => openLaunch(server.address);
  const fav = favToggleButton(server.address, {
    label: true,
    after: () => {
      paintServerDetail();
      if ($("server-rows")) paintServerRows();
    }
  });
  actions.append(launch, fav);
  host.append(actions);

  if (blocked) {
    const hint = document.createElement("div");
    hint.className = "gate-hint";
    hint.textContent = "Сервер требует вход — сначала войдите в аккаунт на вкладке «Аккаунты».";
    host.append(hint);
  } else if (needsAuth && sel && !canAuth(sel) && anyCanAuth) {
    const hint = document.createElement("div");
    hint.className = "gate-hint soft";
    hint.textContent = "Для этого сервера нужен вошедший аккаунт — при запуске выберите его в списке.";
    host.append(hint);
  }

  const net = networkOf(server.address);
  if (net) {
    const sim = document.createElement("button");
    sim.type = "button";
    sim.className = "tiny ghost detail-similar";
    sim.textContent = "Похожие: " + net;
    sim.onclick = () => {
      state.filter.network = net;
      renderStage();
      toast("Показаны серверы сети «" + net + "».");
    };
    host.append(sim);
  }
}

function serverRow(server, favorite, search) {
  const button = document.createElement("div");
  button.className = "server" + (state.picked === server.address ? " on" : "");
  const top = document.createElement("div");
  top.className = "server-top";
  const text = document.createElement("div");
  text.className = "server-name";
  const name = document.createElement("div");
  name.className = "nick";
  name.textContent = displayServerTitle(server);
  const meta = document.createElement("div");
  meta.className = "meta";
  const bits = [(server.hubs || []).join(", "), server.engineType || server.engine].filter(Boolean);
  meta.textContent = bits.join(" · ");
  text.append(name, meta);
  top.append(serverMark(server), text);
  const star = favToggleButton(server.address);
  const foot = document.createElement("div");
  foot.className = "server-foot";
  const chips = document.createElement("div");
  chips.className = "server-chips";
  for (const chip of serverChips(server)) chips.append(chip);
  foot.append(chips);
  if (search) {
    top.append(star);
    button.append(top, foot);
    button.onclick = () => setNameFilter(serverTitle(server));
    return button;
  }
  top.append(star);
  const launch = document.createElement("button");
  launch.type = "button";
  launch.className = "tiny launch";
  launch.textContent = "Запустить";
  launch.onclick = (event) => {
    event.stopPropagation();
    openLaunch(server.address);
  };
  foot.append(launch);
  button.append(top, foot);
  button.onclick = () => {
    state.picked = server.address;
    if ($("server-rows")) paintServerRows();
    else renderStage();
    inspect(server.address);
  };
  return button;
}

// чипы карточки: флаг+язык, регион, RP, 18+, игроки
function serverChips(server) {
  const chips = [];
  const add = (fill, cls) => {
    const chip = document.createElement("span");
    chip.className = "chip" + (cls ? " " + cls : "");
    if (typeof fill === "function") fill(chip);
    else chip.textContent = fill;
    chips.push(chip);
  };
  const tags = (server.tags || []).map((tag) => String(tag).toLowerCase());
  for (const tag of tags) {
    if (tag.startsWith("lang:")) {
      const code = tag.slice(5).split("-")[0];
      const iso = langToIso[code] || (/^[a-z]{2}$/.test(code) ? code : "");
      add((chip) => appendFlagLabel(chip, iso, code.toUpperCase()), "chip-lang");
    } else if (tag.startsWith("region:")) {
      const id = canonRegion(tag.slice(7).split("-")[0]);
      const row = regionDisplay[id];
      if (row) add((chip) => appendFlagLabel(chip, row.iso, row.label), "chip-region");
    } else if (tag.startsWith("rp:")) {
      const level = tag.slice(3);
      add(rpNames[level] || level, "chip-rp chip-rp-" + level);
    } else if (tag === "18+") {
      add("18+", "nsfw");
    }
  }
  add(String(server.players ?? 0) + (server.maxPlayers ? " / " + server.maxPlayers : ""), "players");
  return chips;
}

function serverTitle(server) {
  const name = cleanText(server.name);
  return name || cleanText(server.address) || "сервер";
}

function displayServerTitle(server) {
  // Keep the list readable: drop a leading emoji used as the avatar face.
  return serverTitle(server).replace(/^\s*\p{Extended_Pictographic}(?:\uFE0F|\u200D\p{Extended_Pictographic})*\s*/u, "");
}

function cleanText(value) {
  let text = "";
  for (const char of String(value || "")) {
    const code = char.codePointAt(0);
    if (code < 32) continue;
    text += char;
  }
  return text;
}

function safeInitial(value, fallback) {
  const first = Array.from(cleanText(value).replace(/^\s*\[.*?\]\s*/g, ""))[0];
  return first ? first.toLocaleUpperCase("ru") : fallback;
}

function pickServerEmoji(title) {
  const raw = String(title || "");
  // Prefer emoji after optional [TAG] prefixes, then any emoji in the name.
  const stripped = raw.replace(/^\s*(\[[^\]]*\]\s*)+/u, "");
  const near = stripped.match(/\p{Extended_Pictographic}(?:\uFE0F|\u200D\p{Extended_Pictographic})*/u);
  if (near) return near[0];
  const any = raw.match(/\p{Extended_Pictographic}(?:\uFE0F|\u200D\p{Extended_Pictographic})*/u);
  return any ? any[0] : "";
}

function smileForKey(key) {
  const text = String(key || "");
  let h = 0;
  for (let i = 0; i < text.length; i++) h = (h * 31 + text.charCodeAt(i)) >>> 0;
  return FACE_SMILES[h % FACE_SMILES.length];
}

function serverMark(server) {
  const mark = document.createElement("span");
  mark.className = "icon mark-face";
  const title = serverTitle(server || {});
  mark.title = title;
  const emoji = pickServerEmoji(title);
  if (emoji) {
    mark.textContent = emoji;
    return mark;
  }
  const region = (server?.tags || []).map((tag) => String(tag).toLowerCase()).find((tag) => tag.startsWith("region:"));
  if (region) {
    const row = regionDisplay[canonRegion(region.slice(7).split("-")[0])];
    const img = row && flagImg(row.iso, row.label);
    if (img) {
      mark.append(img);
      return mark;
    }
  }
  const lang = (server?.tags || []).map((tag) => String(tag).toLowerCase()).find((tag) => tag.startsWith("lang:"));
  if (lang) {
    const code = lang.slice(5).split("-")[0];
    const img = flagImg(langToIso[code] || code, code.toUpperCase());
    if (img) {
      mark.append(img);
      return mark;
    }
  }
  mark.textContent = smileForKey(title);
  return mark;
}

function setNameFilter(name) {
  state.query = name;
  const input = $("q");
  if (input) input.value = name;
  if (state.view === "servers") renderStage();
  else selectTab("servers");
}

let knownSessionIds = new Set();
let sessionDeathPrimed = false;

function paintSessions(root) {
  if (!root) root = $("sessions");
  if (!root) return;

  // Перерисовка раз в 3 с не должна ни терять фокус на «Стоп», ни пересоздавать живой регион.
  const alive = new Set(state.sessions.map((s) => s.windowId));
  for (const el of [...root.children])
    if (!alive.has(el.dataset.window)) el.remove();

  if (!state.sessions.length) {
    root.replaceChildren();
    return;
  }

  for (const session of state.sessions) {
    const profile = state.profiles.find((p) => p.id === session.profileId);
    const name = profile?.username || "окно";
    let block = root.querySelector('.session[data-window="' + session.windowId + '"]');
    if (!block) {
      block = document.createElement("div");
      block.className = "session";
      block.dataset.window = session.windowId;
      block.dataset.address = session.address || "";
      block.dataset.profile = session.profileId || "";
      block.setAttribute("role", "group");
      block.setAttribute("aria-label", name + ", состояние патча");
      const head = document.createElement("div");
      head.className = "session-head";
      const button = document.createElement("button");
      button.type = "button";
      button.className = "tiny";
      button.textContent = name + " · фокус";
      button.onclick = async () => {
        const result = await api("/sessions/" + session.windowId + "/focus", { method: "POST" });
        if (!result.focused) toast("Окно ещё не появилось.");
      };
      const restart = document.createElement("button");
      restart.type = "button";
      restart.className = "tiny ghost";
      restart.textContent = "Перезапустить";
      restart.onclick = async () => {
        const address = session.address;
        const profileId = session.profileId;
        try {
          await api("/sessions/" + session.windowId, { method: "DELETE" });
        } catch (_) { /* already gone */ }
        await launchOne(profileId, address);
        await refreshSessions();
      };
      const stop = document.createElement("button");
      stop.type = "button";
      stop.className = "tiny ghost push";
      stop.textContent = "Стоп";
      stop.setAttribute("aria-label", "Остановить окно " + name);
      stop.onclick = async () => {
        await api("/sessions/" + session.windowId, { method: "DELETE" });
        await refreshProfiles();
        await refreshSessions();
      };
      head.append(button, restart, stop);
      const line = document.createElement("span");
      line.className = "patch-status";
      block.append(head, line);
      root.append(block);
    }

    const line = block.querySelector(".patch-status");
    renderPatchLine(line, patchStatus(session.patch), session.windowId);
  }
}

function altHubs() {
  return state.hubs.filter((hub) => hub.alt);
}

function showAccountError(text) {
  state.accountError = text || "";
  const el = $("account-error");
  if (!el) return;
  el.hidden = !state.accountError;
  el.textContent = state.accountError;
}

function showCardError(id, text) {
  state.cardErrors[id] = text || "";
  const el = $("card-error-" + id);
  if (!el) return;
  el.hidden = !state.cardErrors[id];
  el.textContent = state.cardErrors[id];
}

function typeCode(type) {
  return type === "alt_hub" ? "alt-hub" : (type || "");
}

function registerHref(profile) {
  const auth = String(profile.authUrl || "").toLowerCase();
  if (auth.includes("auth.simplestation.org"))
    return "https://account.simplestation.org/Identity/Account/Register";
  return "https://account.spacestation14.com/Identity/Account/Register";
}

function renderAccounts(view) {
  view.append(cardHead(iconPath("accounts"), "Аккаунты"));
  const top = document.createElement("div");
  top.className = "row";
  const add = document.createElement("button");
  add.type = "button";
  add.className = "tiny";
  add.textContent = "Добавить аккаунт";
  add.onclick = () => {
    state.adding = !state.adding;
    renderStage();
  };
  top.append(add);
  view.append(top);
  api("/egress/system").then((sys) => {
    if (!sys.active) return;
    const warn = document.createElement("div");
    warn.className = "sub";
    warn.style.color = "var(--warn)";
    warn.textContent = "Системный VPN активен (" + sys.interfaces.join(", ") + ") — он общий для всех окон. Для разных IP нужны выходы в профилях.";
    view.append(warn);
  }).catch(() => {});
  const groups = [...new Set(state.profiles.flatMap((profile) => profile.groups || []))];
  if (groups.length) {
    const groupRow = document.createElement("div");
    groupRow.className = "filters";
    for (const group of groups) {
      const chip = document.createElement("button");
      chip.type = "button";
      chip.className = "chip chip-toggle" + (state.filter.group === group ? " on" : "");
      chip.textContent = state.filter.group === group ? "● " + group + " ×" : group;
      chip.onclick = () => {
        state.filter.group = state.filter.group === group ? "" : group;
        renderStage();
      };
      groupRow.append(chip);
    }
    if (state.filter.group) {
      const launch = document.createElement("button");
      launch.type = "button";
      launch.className = "tiny";
      launch.textContent = "Запустить группу";
      launch.onclick = () => launchGroup(state.filter.group).catch((err) => toast(err.message));
      groupRow.append(launch);
    }
    view.append(groupRow);
  }
  const problem = document.createElement("div");
  problem.id = "account-error";
  problem.className = "sub";
  problem.hidden = !state.accountError;
  problem.textContent = state.accountError || "";
  view.append(problem);
  if (state.adding) {
    const kinds = document.createElement("div");
    kinds.className = "kinds";
    const actions = [["guest", "Гость"], ["wizard", "Визард"]];
    for (const hub of altHubs()) actions.push(["alt_hub", hub.name, hub.authUrl]);
    actions.push(["multiverse", "Ключ Multiverse"]);
    for (const [type, label, authUrl] of actions) {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "tiny";
      button.textContent = label;
      button.onclick = () => create(type, null, authUrl).catch((err) => showAccountError(err.message));
      kinds.append(button);
    }
    if (state.adding === "guest") {
      const nick = document.createElement("input");
      nick.placeholder = "Ник гостя, пусто — случайный";
      const make = document.createElement("button");
      make.type = "button";
      make.className = "tiny";
      make.textContent = "Создать гостя";
      make.onclick = () => create("guest", nick.value).catch((err) => showAccountError(err.message));
      kinds.append(nick, make);
    }
    view.append(kinds);

    const reg = document.createElement("div");
    reg.className = "account-register";
    const regTitle = document.createElement("div");
    regTitle.className = "sub";
    regTitle.textContent = "Регистрация на включённых хабах (откроется в браузере, затем войди в карточке):";
    reg.append(regTitle);
    const hubs = state.hubs.filter((h) => hubEnabled(h) && (h.registerUrl || h.authUrl));
    if (!hubs.length) {
      const empty = document.createElement("div");
      empty.className = "sub";
      empty.textContent = "Нет хабов с registerUrl — включи хаб на вкладке Хабы.";
      reg.append(empty);
    } else {
      const row = document.createElement("div");
      row.className = "row";
      for (const hub of hubs) {
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "tiny ghost";
        btn.textContent = hub.name || "хаб";
        btn.onclick = () => {
          const url = hub.registerUrl
            || (hub.authUrl ? String(hub.authUrl).replace(/\/?$/, "/") + "../Identity/Account/Register" : "");
          if (url) window.open(url, "_blank");
          else toast("У хаба нет ссылки регистрации.");
        };
        row.append(btn);
      }
      reg.append(row);
    }
    view.append(reg);
  }
  const list = document.createElement("div");
  list.className = "grow account-grid";
  const visible = state.filter.group
    ? state.profiles.filter((profile) => (profile.groups || []).includes(state.filter.group))
    : state.profiles;
  for (const profile of visible) list.append(accountCard(profile));
  const count = document.createElement("div");
  count.className = "count";
  const online = state.profiles.filter((profile) => profile.tokenValid).length;
  count.textContent = countLabel(state.profiles.length) + " · ● " + online + " из " + state.profiles.length + " в сети";
  view.append(list, count);
}

function countLabel(n) {
  const mod10 = n % 10;
  const mod100 = n % 100;
  const word = mod100 >= 11 && mod100 <= 14 ? "аккаунтов"
    : mod10 === 1 ? "аккаунт"
    : mod10 >= 2 && mod10 <= 4 ? "аккаунта"
    : "аккаунтов";
  return "Всего: " + n + " " + word;
}

// ---------- Карточка аккаунта ----------

function flagEmoji(code) {
  const letters = String(code || "").trim().toUpperCase();
  if (!/^[A-Z]{2}$/.test(letters)) return "";
  return String.fromCodePoint(...[...letters].map((ch) => 0x1f1e6 + ch.charCodeAt(0) - 65));
}

function hwidShort(value) {
  return value ? value.slice(0, 12) + "…" : "нет HWID";
}

function tokenBadge(profile) {
  let ok = false;
  let text = "Нет токена";
  if (profile.type === "multiverse") { ok = profile.hasMvKey; text = ok ? "Вошёл" : "Нет ключа"; }
  else if (profile.type === "guest") { ok = Boolean(profile.username); text = ok ? "Вошёл" : "Нет ника"; }
  else if (profile.type === "wizard" || profile.type === "alt_hub") { ok = profile.tokenValid; text = ok ? "Вошёл" : "Нет токена"; }
  const badge = document.createElement("span");
  badge.className = "badge " + (ok ? "ok" : "off");
  badge.textContent = text;
  return badge;
}

function proxyLineText(proxy, check) {
  const code = String(check?.countryCode || "").toLowerCase();
  const flag = check?.flag && !/^[A-Z]{2}$/.test(String(check.flag).trim())
    ? check.flag
    : "";
  const country = check?.country || (code ? code.toUpperCase() : "");
  const where = [flag, country].filter(Boolean).join(" ").trim() || (code ? code.toUpperCase() : "");
  const latency = check && Number.isFinite(Number(check.latencyMs)) ? Number(check.latencyMs) + " ms" : "";
  return [where, proxy?.host, latency].filter(Boolean).join(" · ");
}

function paintProxyLine(host, proxy, check) {
  host.replaceChildren();
  const code = String(check?.countryCode || "").trim().toLowerCase();
  const country = check?.country || "";
  if (!appendCountryFlag(host, code, country) && country)
    host.append(document.createTextNode(country));
  const bits = [proxy?.host];
  if (check && Number.isFinite(Number(check.latencyMs))) bits.push(Number(check.latencyMs) + " ms");
  const tail = bits.filter(Boolean).join(" · ");
  if (tail) host.append(document.createTextNode((host.childNodes.length ? " · " : "") + tail));
  if (!host.childNodes.length) host.textContent = "—";
}

async function loadProfileDetail(id) {
  delete state.details[id];
  const detail = await api("/profiles/" + id);
  state.details[id] = detail;
  return detail;
}

function paintCardHwid(id) {
  const el = document.getElementById("hwid-" + id);
  if (el) el.textContent = hwidShort(state.details[id]?.hwid || "");
}

function accountCard(profile) {
  const open = state.expandedCards.has(profile.id);
  const card = document.createElement("article");
  card.className = "account-card" + (profile.id === state.selected ? " on" : "");
  card.append(accountTop(profile, open));
  if (open) {
    card.append(accountGroups(profile));
    card.append(accountBody(profile));
  }
  return card;
}

function accountGroups(profile) {
  const row = document.createElement("div");
  row.className = "group-edit";
  const chips = document.createElement("div");
  chips.className = "group-chips";
  for (const group of profile.groups || []) {
    const chip = document.createElement("button");
    chip.type = "button";
    chip.className = "chip";
    chip.textContent = group + " ×";
    chip.title = "Убрать из группы";
    chip.onclick = (event) => {
      event.stopPropagation();
      saveGroups(profile, (profile.groups || []).filter((item) => item !== group));
    };
    chips.append(chip);
  }
  const input = document.createElement("input");
  input.className = "group-input";
  input.placeholder = "+ группа (Enter)";
  input.onkeydown = (event) => {
    if (event.key !== "Enter") return;
    event.preventDefault();
    const value = input.value.trim();
    if (!value) return;
    const next = [...(profile.groups || [])];
    if (!next.includes(value) && next.length < 8) next.push(value);
    saveGroups(profile, next);
  };
  row.append(chips, input);
  return row;
}

async function saveGroups(profile, groups) {
  try {
    const updated = await api("/profiles/" + profile.id, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ groups })
    });
    Object.assign(profile, updated);
    renderStage();
  } catch (err) {
    toast(err.message);
  }
}

function accountTop(profile, open) {
  const top = document.createElement("div");
  top.className = "account-top";
  const mark = document.createElement("span");
  mark.className = "icon";
  mark.textContent = smileForKey(profile.id || profile.username || profile.type);
  const text = document.createElement("span");
  const nick = document.createElement("div");
  nick.className = "nick";
  nick.textContent = profile.username || "без ника";
  const meta = document.createElement("div");
  meta.className = "meta";
  const groups = (profile.groups || []).join(", ");
  meta.textContent = typeCode(profile.type) + " · " + typeName(profile.type) + (groups ? " · " + groups : "");
  text.append(nick, meta);
  const arrow = document.createElement("span");
  arrow.className = "acc-arrow";
  arrow.textContent = open ? "▾" : "▸";
  top.append(mark, text, tokenBadge(profile), arrow);
  top.onclick = () => {
    state.selected = profile.id;
    localStorage.setItem("wizard-profile", profile.id);
    if (open) state.expandedCards.delete(profile.id);
    else { state.expandedCards.add(profile.id); delete state.details[profile.id]; }
    renderTopbar();
    renderStage();
  };
  return top;
}

function accountHint(profile) {
  const hint = document.createElement("div");
  hint.className = "sub";
  if (profile.type === "wizard" || profile.type === "alt_hub") {
    hint.append("Вход через официальный auth или уже известный альт-хаб. Пароль не хранится. ");
    const link = document.createElement("a");
    link.href = registerHref(profile);
    link.target = "_blank";
    link.textContent = String(profile.authUrl || "").toLowerCase().includes("auth.simplestation.org")
      ? "Сайт регистрации Simple Station"
      : "Сайт регистрации Wizards";
    hint.append(link);
  } else if (profile.type === "guest") {
    hint.textContent = "Гость — это только ник. Отдельного гостевого токена нет.";
  } else {
    hint.textContent = "Ключ создаётся здесь и принимается серверами движка Multiverse.";
  }
  return hint;
}

function hwidBlock(profile) {
  const detail = state.details[profile.id];
  if (!detail) {
    loadProfileDetail(profile.id).then(() => paintCardHwid(profile.id)).catch(() => {});
  }
  const row = document.createElement("div");
  row.className = "hwid-row";
  const label = document.createElement("span");
  label.className = "field-label";
  label.textContent = "HWID";
  const value = document.createElement("span");
  value.className = "hwid-value" + (profile.hasHwid ? "" : " hwid-missing");
  value.id = "hwid-" + profile.id;
  value.textContent = hwidShort(detail ? detail.hwid || "" : profile.hasHwid ? "…" : "");
  const regen = document.createElement("button");
  regen.type = "button";
  regen.className = "tiny ghost push";
  regen.textContent = "Перегенерировать";
  regen.onclick = async () => {
    regen.disabled = true;
    try {
      const made = await api("/profiles/" + profile.id + "/hwid", { method: "POST" });
      state.details[profile.id] = { ...(state.details[profile.id] || {}), ...made };
      showCardError(profile.id, "");
      toast("HWID обновлён.");
      await refreshProfiles();
    } catch (err) {
      showCardError(profile.id, err.message || "Не удалось сгенерировать HWID.");
    } finally { regen.disabled = false; }
  };
  row.append(label, value, regen);
  return row;
}


function proxyBlock(profile) {
  const block = document.createElement("div");
  if (!profile.proxy) {
    block.className = "hwid-row";
    const label = document.createElement("span");
    label.className = "field-label";
    label.textContent = "Прокси не задан";
    const add = document.createElement("button");
    add.type = "button";
    add.className = "tiny push";
    add.textContent = "Добавить";
    add.onclick = () => openProfileModal(profile);
    block.append(label, add);
    return block;
  }
  block.className = "hwid-row";
  const alive = profile.proxyCheck?.alive;
  const dot = document.createElement("i");
  dot.className = "dot" + (alive === true ? " on" : alive === false ? " bad" : "");
  const text = document.createElement("span");
  text.className = "proxy-line";
  paintProxyLine(text, profile.proxy, profile.proxyCheck);
  const actions = document.createElement("div");
  actions.className = "actions push";
  const check = document.createElement("button");
  check.type = "button";
  check.className = "tiny";
  check.textContent = "Проверить";
  check.onclick = async () => {
    check.disabled = true;
    try {
      const result = await api("/profiles/" + profile.id + "/proxy/test", { method: "POST" });
      showCardError(profile.id, "");
      toast("Прокси работает: " + proxyLineText(profile.proxy, result));
      await refreshProfiles();
    } catch (err) {
      if (err.status === 409 || err.code === "no_proxy") showCardError(profile.id, "Прокси не задан на сервере.");
      else showCardError(profile.id, err.message || "Проверка не удалась.");
    } finally { check.disabled = false; }
  };
  const edit = document.createElement("button");
  edit.type = "button";
  edit.className = "tiny";
  edit.textContent = "Изменить";
  edit.onclick = () => openProfileModal(profile);
  const delProxy = document.createElement("button");
  delProxy.type = "button";
  delProxy.className = "tiny ghost";
  delProxy.textContent = "Удалить";
  delProxy.onclick = async () => {
    delProxy.disabled = true;
    try {
      await api("/profiles/" + profile.id + "/proxy", { method: "DELETE" });
      delete state.details[profile.id];
      showCardError(profile.id, "");
      toast("Прокси удалён.");
      await refreshProfiles();
    } catch (err) {
      showCardError(profile.id, err.message || "Не удалось удалить прокси.");
    } finally { delProxy.disabled = false; }
  };
  actions.append(check, edit, delProxy);
  block.append(dot, text, actions);
  if (profile.proxyCheck?.error) {
    const wrong = document.createElement("div");
    wrong.className = "sub";
    wrong.textContent = "Ошибка проверки: " + profile.proxyCheck.error;
    block.append(wrong);
  }
  return block;
}

// IP выхода профиля: через его прокси или напрямую. Нужен, чтобы доказать,
// что у каждого окна свой сетевой выход (шаг 1.3 плана).
function paintEgressLine(host, known, profile) {
  host.replaceChildren();
  if (!known) {
    host.textContent = "не проверен";
    return;
  }
  if (!known.alive) {
    host.textContent = "ошибка: " + (known.error || "нет ответа");
    return;
  }
  const bits = [];
  if (known.egressIp) bits.push(known.egressIp);
  bits.forEach((bit, i) => {
    if (i) host.append(document.createTextNode(" · "));
    host.append(document.createTextNode(bit));
  });
  const code = String(known.countryCode || "").trim().toLowerCase();
  if (code || known.country) {
    if (host.childNodes.length) host.append(document.createTextNode(" · "));
    appendCountryFlag(host, code, known.country);
  }
  const via = egressName(profile.egressType);
  if (via) host.append(document.createTextNode(" · " + via));
}

function egressBlock(profile) {
  const block = document.createElement("div");
  block.className = "hwid-row";
  const label = document.createElement("span");
  label.className = "field-label";
  label.textContent = "IP выхода";
  const value = document.createElement("span");
  value.className = "proxy-line";
  paintEgressLine(value, state.egress[profile.id], profile);
  const check = document.createElement("button");
  check.type = "button";
  check.className = "tiny push";
  check.textContent = "Проверить IP";
  check.onclick = async () => {
    check.disabled = true;
    try {
      const result = await api("/profiles/" + profile.id + "/egress");
      state.egress[profile.id] = result;
      showCardError(profile.id, "");
      paintEgressLine(value, result, profile);
      if (result.alive) {
        const where = result.countryCode || result.country || "";
        toast("IP выхода: " + [result.egressIp, where].filter(Boolean).join(" · "));
      } else showCardError(profile.id, "Не удалось проверить IP: " + (result.error || "нет ответа"));
      await refreshProfiles();
    } catch (err) {
      showCardError(profile.id, err.message || "Проверка IP не удалась.");
    } finally { check.disabled = false; }
  };
  block.append(label, value, check);
  return block;
}

function tokenButton(profile) {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "tiny" + (state.tokenOpen.has(profile.id) ? " ghost" : "");
  button.textContent = state.tokenOpen.has(profile.id)
    ? "Скрыть"
    : (profile.tokenValid ? "Аккаунт" : "Войти");
  button.onclick = () => {
    if (state.tokenOpen.has(profile.id)) state.tokenOpen.delete(profile.id);
    else state.tokenOpen.add(profile.id);
    renderStage();
  };
  return button;
}

function keyButton(profile) {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "tiny" + (state.keyOpen.has(profile.id) ? " ghost" : "");
  button.textContent = "Ключ";
  button.onclick = () => {
    if (state.keyOpen.has(profile.id)) state.keyOpen.delete(profile.id);
    else state.keyOpen.add(profile.id);
    renderStage();
  };
  return button;
}

function tokenBlock(profile) {
  const block = document.createElement("div");
  block.className = "subpanel";
  if (profile.tokenValid) {
    const text = document.createElement("div");
    text.className = "sub";
    text.textContent = "Вход выполнен. Токен хранится локально — «Выйти» удалит его из профиля.";
    const out = document.createElement("button");
    out.type = "button";
    out.className = "tiny ghost";
    out.textContent = "Выйти";
    out.onclick = async () => {
      out.disabled = true;
      try {
        await api("/profiles/" + profile.id + "/token", { method: "DELETE" });
        showCardError(profile.id, "");
        toast("Вышли из аккаунта.");
        await refreshProfiles();
      } catch (err) {
        showCardError(profile.id, err.message);
      } finally { out.disabled = false; }
    };
    block.append(text, buttonRow(out));
    return block;
  }
  const user = input("Логин");
  user.input.value = profile.username || "";
  const pass = input("Пароль", "password");
  const go = document.createElement("button");
  go.type = "button";
  go.className = "tiny";
  go.textContent = "Войти";
  go.onclick = async () => {
    go.disabled = true;
    try {
      await api("/profiles/" + profile.id + "/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          username: user.input.value,
          password: pass.input.value
        })
      });
      showCardError(profile.id, "");
      toast("Вход выполнен.");
      await refreshProfiles();
    } catch (err) {
      showCardError(profile.id, err.code === "tfa_required"
        ? "Этот аккаунт требует 2FA — войдите на сайте хаба и повторите позже."
        : err.message);
    } finally { go.disabled = false; }
  };
  block.append(user.label, user.input, pass.label, pass.input, buttonRow(go));
  return block;
}

function keyBlock(profile) {
  const block = document.createElement("div");
  block.className = "subpanel";
  if (!profile.hasMvKey) {
    const user = input("Ник ключа");
    user.input.value = profile.username || "";
    const make = document.createElement("button");
    make.type = "button";
    make.className = "tiny";
    make.textContent = "Создать ключ";
    make.onclick = async () => {
      make.disabled = true;
      try {
        await api("/profiles/" + profile.id + "/mv-key", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ username: user.input.value })
        });
        showCardError(profile.id, "");
        toast("Ключ создан.");
        await refreshProfiles();
      } catch (err) {
        showCardError(profile.id, err.message);
      } finally { make.disabled = false; }
    };
    block.append(user.label, user.input, buttonRow(make));
    return block;
  }
  const note = document.createElement("div");
  note.className = "sub";
  note.textContent = "Ключ создан. Приватный ключ API не отдаёт — сохраняйте бэкап при создании вне лаунчера.";
  const showPub = document.createElement("button");
  showPub.type = "button";
  showPub.className = "tiny";
  showPub.textContent = "Показать публичный ключ";
  const box = document.createElement("textarea");
  box.readOnly = true;
  box.hidden = true;
  showPub.onclick = async () => {
    showPub.disabled = true;
    try {
      const key = await api("/profiles/" + profile.id + "/mv-key");
      box.value = key.publicKey || "";
      box.hidden = false;
      showCardError(profile.id, "");
    } catch (err) {
      showCardError(profile.id, err.message);
    } finally { showPub.disabled = false; }
  };
  block.append(note, buttonRow(showPub), box);
  return block;
}

function patcherBlock(profile) {
  const row = document.createElement("div");
  row.className = "hwid-row";
  const label = document.createElement("span");
  label.className = "field-label";
  label.textContent = "Патч";
  const hint = document.createElement("span");
  hint.className = "sub";
  hint.textContent = profile.patcher ? "HWID и читы включены" : "окно уйдёт без патча";
  const toggle = makeSwitch("Патч: " + (profile.username || "профиль"), profile.patcher);
  toggle.classList.add("push");
  toggle.title = "Патчить HWID и инжектить читы при запуске";
  toggle.onclick = async () => {
    toggle.disabled = true;
    const next = !profile.patcher;
    try {
      const updated = await api("/profiles/" + profile.id, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ patcher: next })
      });
      Object.assign(profile, updated);
      renderStage();
      toast(next ? "Патч включён." : "Патч выключен.");
    } catch (err) {
      toast(err.message || "Не удалось сохранить патч.");
    } finally {
      // renderStage() уже перерисовал карточку — отцепленному узлу включать нечего.
      if (toggle.isConnected) toggle.disabled = false;
    }
  };
  row.append(label, hint, toggle);
  return row;
}

function accountBody(profile) {
  const body = document.createElement("div");
  body.className = "account-body";
  body.append(accountHint(profile), hwidBlock(profile), patcherBlock(profile));
  if (profile.egressType === "socks5") body.append(proxyBlock(profile));
  else {
    const editEgress = document.createElement("button");
    editEgress.type = "button";
    editEgress.className = "tiny ghost";
    editEgress.textContent = profile.vpnEnabled ? "Изменить VPN / прокси" : "Настроить прокси или VPN";
    editEgress.onclick = () => openProfileModal(profile);
    body.append(editEgress);
  }
  body.append(egressBlock(profile));

  // адрес запуска
  const recent = loadList("wizard-recent");
  const address = document.createElement("input");
  address.placeholder = "ss14://адрес сервера";
  address.value = localStorage.getItem("wizard-address-" + profile.id) || recent[0] || "";
  const launch = document.createElement("button");
  launch.type = "button";
  launch.className = "tiny";
  launch.textContent = "Запустить";
  launch.onclick = async () => {
    const target = address.value.trim();
    if (!target) {
      showCardError(profile.id, "Нужен адрес сервера.");
      return;
    }
    state.selected = profile.id;
    localStorage.setItem("wizard-profile", profile.id);
    rememberRecent(target);
    localStorage.setItem("wizard-address-" + profile.id, target);
    try {
      await launchOne(profile.id, target);
      showCardError(profile.id, "");
      await refreshProfiles();
      await refreshSessions();
    } catch (err) {
      showCardError(profile.id, err.message);
    }
  };
  const launchRow = document.createElement("div");
  launchRow.className = "field-row";
  launchRow.append(address, launch);

  // кнопки секций
  const mainButtons = document.createElement("div");
  mainButtons.className = "actions";
  if (profile.type === "wizard" || profile.type === "alt_hub") mainButtons.append(tokenButton(profile));
  if (profile.type === "multiverse") mainButtons.append(keyButton(profile));
  const del = document.createElement("button");
  del.type = "button";
  del.className = "tiny ghost";
  del.textContent = "Удалить";
  del.onclick = async () => {
    del.disabled = true;
    try {
      await api("/profiles/" + profile.id, { method: "DELETE" });
      if (state.selected === profile.id) state.selected = null;
      state.expandedCards.delete(profile.id);
      delete state.cardErrors[profile.id];
      await refreshProfiles();
      await refreshSessions();
    } catch (err) {
      showCardError(profile.id, err.message);
    } finally { del.disabled = false; }
  };
  mainButtons.append(del);
  if (state.tokenOpen.has(profile.id)) body.append(tokenBlock(profile));
  if (state.keyOpen.has(profile.id)) body.append(keyBlock(profile));

  // ник
  const nickLabel = document.createElement("span");
  nickLabel.className = "field-label";
  nickLabel.textContent = "Ник";
  const rename = document.createElement("input");
  rename.value = profile.username || "";
  rename.placeholder = "Ник";
  const saveNick = document.createElement("button");
  saveNick.type = "button";
  saveNick.className = "tiny ghost";
  saveNick.textContent = "Сохранить ник";
  saveNick.onclick = async () => {
    saveNick.disabled = true;
    try {
      await api("/profiles/" + profile.id, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username: rename.value })
      });
      showCardError(profile.id, "");
      await refreshProfiles();
    } catch (err) {
      showCardError(profile.id, err.message);
    } finally { saveNick.disabled = false; }
  };
  const random = document.createElement("button");
  random.type = "button";
  random.className = "tiny ghost";
  random.textContent = "Случайный ник";
  random.onclick = async () => {
    random.disabled = true;
    try {
      const alphabet = "abcdefghijklmnopqrstuvwxyz";
      let name = "";
      for (let i = 0; i < 8; i++) name += alphabet[Math.floor(Math.random() * alphabet.length)];
      name += Math.floor(10 + Math.random() * 89);
      await api("/profiles/" + profile.id, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username: name })
      });
      showCardError(profile.id, "");
      await refreshProfiles();
    } catch (err) {
      showCardError(profile.id, err.message);
    } finally { random.disabled = false; }
  };
  const nickRow = document.createElement("div");
  nickRow.className = "field-row";
  nickRow.append(nickLabel, rename, saveNick, random);

  const error = document.createElement("div");
  error.id = "card-error-" + profile.id;
  error.className = "sub card-error";
  error.hidden = !state.cardErrors[profile.id];
  error.textContent = state.cardErrors[profile.id] || "";

  body.append(launchRow, mainButtons, nickRow, error);
  return body;
}

// ---------- Вкладка «Граф» (canvas, своя физика, без d3) ----------

const GRAPH_COLORS = { hub: "#8FB3D3", server: "#ffffff", profile: "#9a938c", session: "#3dd68c" };
const GRAPH_TYPE_NAMES = { hub: "Хаб", server: "Сервер", profile: "Профиль", session: "Игра" };
const GRAPH_RADIUS = { hub: 7, server: 5, profile: 4, session: 5 };
// длина пружины по типу связи: hub / played / running
const GRAPH_REST = { hub: 74, played: 66, running: 52 };
const GRAPH_MIN_DIST = 18;   // минимальная дистанция между узлами, px
const GRAPH_REPEL = 2200;    // сила отталкивания k в k / d^2

let graphRun = null;

// Останавливает rAF-цикл и ResizeObserver перед сменой вкладки или перерисовкой stage.
function teardownGraph() {
  if (!graphRun) return;
  const run = graphRun;
  graphRun = null;
  run.stop();
}

function renderGraph() {
  const view = document.createElement("div");
  view.className = "graph";
  const canvas = document.createElement("canvas");
  canvas.className = "graph-canvas";
  const tools = document.createElement("div");
  tools.className = "graph-tools";
  const rebuild = document.createElement("button");
  rebuild.type = "button";
  rebuild.className = "tiny";
  rebuild.textContent = "Пересобрать";
  const reset = document.createElement("button");
  reset.type = "button";
  reset.className = "tiny ghost";
  reset.textContent = "Сброс";
  tools.append(rebuild, reset);
  const hintWrap = document.createElement("div");
  hintWrap.className = "graph-hint";
  const hint = document.createElement("span");
  hint.textContent = "Тяни узлы · колесо — зум · пустое место — панорама";
  hintWrap.append(hint);
  const empty = document.createElement("div");
  empty.className = "graph-empty";
  empty.hidden = true;
  empty.textContent = "Пока нет данных — добавь хаб или запусти игру";
  const panel = document.createElement("div");
  panel.className = "graph-panel";
  panel.hidden = true;

  view.append(canvas, tools, empty, hintWrap, panel);
  const run = graphEngine(canvas, view, hint, empty, panel);
  graphRun = run;
  rebuild.onclick = () => run.rebuild();
  reset.onclick = () => run.reset();
  return view;
}

function graphEngine(canvas, host, hint, empty, panel) {
  const ctx = canvas.getContext("2d");
  const run = { dead: false };
  let raf = 0;
  let seed = Date.now() >>> 0;
  let nodes = [];
  let links = [];
  let bg = [];          // фоновые рёбра RGG — только визуальная плотность, не данные API
  let byId = new Map();
  let adj = new Map();  // соседи для hover-подсветки
  let width = 1, height = 1, dpr = 1;
  let scale = 1, tx = 0, ty = 0;
  let alpha = 0;
  let hover = null, picked = null, drag = null;
  let dirty = true;

  const sizeNow = () => {
    const rect = host.getBoundingClientRect();
    width = Math.max(1, rect.width);
    height = Math.max(1, rect.height);
    dpr = Math.min(window.devicePixelRatio || 1, 2); // DPR выше 2 не нужен: экономим кадры
    canvas.width = Math.round(width * dpr);
    canvas.height = Math.round(height * dpr);
    dirty = true;
  };
  const ro = new ResizeObserver(() => {
    sizeNow();  // позиции не сбрасываем, только размеры
    drawSoon();
  });
  ro.observe(host);
  sizeNow();

  // Детерминированный PRNG: один seed — одна раскладка.
  const mulberry32 = (s) => {
    let a = s >>> 0;
    return () => {
      a |= 0; a = (a + 0x6D2B79F5) | 0;
      let t = Math.imul(a ^ (a >>> 15), 1 | a);
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  };

  function take(json) {
    const raw = json && Array.isArray(json.nodes) ? json : { nodes: [], links: [] };
    nodes = raw.nodes.map((n) => ({
      id: String(n.id ?? ""),
      type: String(n.type ?? "profile"),
      label: cleanText(n.label || n.id || ""),
      hub: n.hub ? String(n.hub) : null,
      profile: n.profile ? String(n.profile) : null,
      x: NaN, y: NaN, vx: 0, vy: 0, fx: null, fy: null, i: 0
    }));
    const known = new Set(nodes.map((n) => n.id));
    links = (Array.isArray(raw.links) ? raw.links : [])
      .map((l) => ({
        a: String(l.source ?? ""),
        b: String(l.target ?? ""),
        kind: String(l.kind ?? ""),
        rest: GRAPH_REST[String(l.kind)] || 60
      }))
      .filter((l) => known.has(l.a) && known.has(l.b));
    byId = new Map(nodes.map((n) => [n.id, n]));
    adj = new Map();
    for (const l of links) {
      if (!adj.has(l.a)) adj.set(l.a, new Set());
      if (!adj.has(l.b)) adj.set(l.b, new Set());
      adj.get(l.a).add(l.b);
      adj.get(l.b).add(l.a);
    }
  }

  function layout(nextSeed) {
    seed = nextSeed >>> 0;
    const rnd = mulberry32(seed);
    const cx = width / 2, cy = height / 2;
    const R = Math.min(width, height) * 0.32 || 260;
    const hubs = nodes.filter((n) => n.type === "hub");
    hubs.forEach((n, i) => {
      const angle = (i / Math.max(hubs.length, 1)) * Math.PI * 2 + rnd() * 0.5;
      n.x = cx + Math.cos(angle) * R;
      n.y = cy + Math.sin(angle) * R;
    });
    const around = (base, min, max) => {
      const r = min + rnd() * (max - min);
      const a = rnd() * Math.PI * 2;
      return { x: base.x + Math.cos(a) * r, y: base.y + Math.sin(a) * r };
    };
    for (const n of nodes) {
      // порядок из API: хабы → профили → серверы → сессии, якоря уже расставлены
      if (Number.isFinite(n.x)) continue;
      const anchor = n.type === "server" && n.hub ? byId.get(n.hub)
        : n.type === "session" && n.profile ? byId.get(n.profile) : null;
      const spot = anchor
        ? around(anchor, 30, 92)
        : { x: cx + (rnd() - 0.5) * R * 0.8, y: cy + (rnd() - 0.5) * R * 0.8 };
      n.x = spot.x;
      n.y = spot.y;
    }
    nodes.forEach((n, i) => { n.i = i; n.vx = 0; n.vy = 0; });

    // RGG (random geometric graph): случайные пары ближе радиуса
    bg = [];
    const seen = new Set();
    let tries = 0;
    while (bg.length < 120 && nodes.length > 1 && tries++ < 3000) {
      const a = nodes[Math.floor(rnd() * nodes.length)];
      const b = nodes[Math.floor(rnd() * nodes.length)];
      if (a === b) continue;
      const key = a.id < b.id ? a.id + "|" + b.id : b.id + "|" + a.id;
      if (seen.has(key)) continue;
      seen.add(key);
      const dx = a.x - b.x, dy = a.y - b.y;
      if (dx * dx + dy * dy > 96 * 96) continue;
      bg.push({ a: a.id, b: b.id });
    }
  }

  function step() {
    const n = nodes.length;
    const ax = new Float64Array(n);
    const ay = new Float64Array(n);
    for (let i = 0; i < n; i++) {              // отталкивание O(n^2): k / d^2
      const a = nodes[i];
      for (let j = i + 1; j < n; j++) {
        const b = nodes[j];
        const dx = b.x - a.x, dy = b.y - a.y;
        const d2 = dx * dx + dy * dy;
        if (d2 > 40000) continue;              // дальше 200 px влияние пренебрежимо
        let f = GRAPH_REPEL / (d2 + 4);
        if (f > 24) f = 24;
        const d = Math.sqrt(d2) || 0.01;
        const fx = dx / d * f, fy = dy / d * f;
        ax[i] -= fx; ay[i] -= fy;
        ax[j] += fx; ay[j] += fy;
      }
    }
    for (const l of links) {                   // пружины: (d - rest) * сила
      const a = byId.get(l.a), b = byId.get(l.b);
      if (!a || !b) continue;
      const dx = b.x - a.x, dy = b.y - a.y;
      const d = Math.sqrt(dx * dx + dy * dy) || 0.01;
      const f = (d - l.rest) * 0.03;
      const fx = dx / d * f, fy = dy / d * f;
      ax[a.i] += fx; ay[a.i] += fy;
      ax[b.i] -= fx; ay[b.i] -= fy;
    }
    const cx = width / 2, cy = height / 2;     // слабое притяжение к центру
    for (let i = 0; i < n; i++) {
      ax[i] += (cx - nodes[i].x) * 0.02;
      ay[i] += (cy - nodes[i].y) * 0.02;
    }
    for (let i = 0; i < n; i++) {              // velocity Verlet: сила → скорость → позиция
      const nd = nodes[i];
      if (nd.fx != null) { nd.x = nd.fx; nd.y = nd.fy; nd.vx = 0; nd.vy = 0; continue; }
      nd.vx = (nd.vx + ax[i] * alpha) * 0.85;
      nd.vy = (nd.vy + ay[i] * alpha) * 0.85;
      nd.x += nd.vx;
      nd.y += nd.vy;
    }
    for (let i = 0; i < n; i++) {              // коллизии: минимальная дистанция 18 px
      const a = nodes[i];
      for (let j = i + 1; j < n; j++) {
        const b = nodes[j];
        const dx = b.x - a.x, dy = b.y - a.y;
        const d2 = dx * dx + dy * dy;
        if (d2 === 0 || d2 >= GRAPH_MIN_DIST * GRAPH_MIN_DIST) continue;
        const d = Math.sqrt(d2);
        const push = (GRAPH_MIN_DIST - d) / 2;
        const ox = dx / d * push, oy = dy / d * push;
        if (a.fx == null) { a.x -= ox; a.y -= oy; }
        if (b.fx == null) { b.x += ox; b.y += oy; }
      }
    }
    alpha *= 0.985;                            // затухание; на alpha < 0.005 цикл гаснет
  }

  function draw() {
    dirty = false;
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    if (!nodes.length) return;
    const k = scale * dpr;
    ctx.setTransform(k, 0, 0, k, tx * dpr, ty * dpr);
    const hot = new Set();
    if (hover) {
      hot.add(hover);
      for (const nb of (adj.get(hover) || [])) hot.add(nb);
    }
    ctx.strokeStyle = "rgba(255,255,255,.12)";
    ctx.lineWidth = 1 / scale;                 // толщина в мировых координатах — на экране 1px
    ctx.lineCap = "round";
    ctx.globalAlpha = hover ? 0.08 : 0.5;
    ctx.beginPath();
    for (const e of bg) {
      const a = byId.get(e.a), b = byId.get(e.b);
      if (!a || !b) continue;
      ctx.moveTo(a.x, a.y);
      ctx.lineTo(b.x, b.y);
    }
    ctx.stroke();
    ctx.globalAlpha = hover ? 0.15 : 1;
    ctx.beginPath();
    for (const l of links) {
      const a = byId.get(l.a), b = byId.get(l.b);
      if (!a || !b) continue;
      ctx.moveTo(a.x, a.y);
      ctx.lineTo(b.x, b.y);
    }
    ctx.stroke();
    if (hot.size > 1) {                        // линии к соседям при наведении толще
      ctx.globalAlpha = 1;
      ctx.lineWidth = 2.2 / scale;
      ctx.beginPath();
      for (const l of links) {
        if (!(hot.has(l.a) && hot.has(l.b))) continue;
        const a = byId.get(l.a), b = byId.get(l.b);
        ctx.moveTo(a.x, a.y);
        ctx.lineTo(b.x, b.y);
      }
      ctx.stroke();
    }
    for (const n of nodes) {
      const lit = !hover || hot.has(n.id);
      ctx.globalAlpha = lit ? 1 : 0.15;        // остальные тускнеют
      ctx.fillStyle = GRAPH_COLORS[n.type] || "#ffffff";
      const r = GRAPH_RADIUS[n.type] || 5;
      ctx.beginPath();
      ctx.arc(n.x, n.y, r, 0, Math.PI * 2);
      ctx.fill();
      if (picked === n.id) {                   // выбранный узел в кольце
        ctx.strokeStyle = "rgba(255,255,255,.85)";
        ctx.lineWidth = 1.6 / scale;
        ctx.stroke();
      }
    }
    const fs = 11 / scale;                     // подписи: хабы всегда, горячие — при наведении
    ctx.font = fs + "px 'Segoe UI', sans-serif";
    ctx.textAlign = "center";
    ctx.fillStyle = "#cfd3db";
    for (const n of nodes) {
      const named = n.type === "hub" || (!hover && picked === n.id) || (hover && hot.has(n.id));
      if (!named) continue;
      ctx.globalAlpha = hover && !hot.has(n.id) ? 0.15 : 0.9;
      const label = n.label.length > 18 ? n.label.slice(0, 17) + "…" : n.label;
      ctx.fillText(label, n.x, n.y - (GRAPH_RADIUS[n.type] || 5) - 4 / scale);
    }
    ctx.globalAlpha = 1;
  }

  function tick() {
    raf = 0;
    if (run.dead) return;
    const live = alpha >= 0.005;
    if (live) step();
    if (live || dirty) draw();
    if (live || (drag && drag.node)) schedule();
  }

  function schedule() {
    if (!raf && !run.dead) raf = requestAnimationFrame(tick);
  }

  // Одна рамка перерисовки после событий — и не больше.
  function drawSoon() {
    dirty = true;
    schedule();
  }

  function toWorld(e) {
    const rect = canvas.getBoundingClientRect();
    return {
      x: (e.clientX - rect.left - tx) / scale,
      y: (e.clientY - rect.top - ty) / scale
    };
  }

  function pickNode(w) {
    for (let i = nodes.length - 1; i >= 0; i--) {
      const n = nodes[i];
      const dx = w.x - n.x, dy = w.y - n.y;
      const r = (GRAPH_RADIUS[n.type] || 5) + 4 / scale;
      if (dx * dx + dy * dy <= r * r) return n;
    }
    return null;
  }

  canvas.addEventListener("pointerdown", (e) => {
    const w = toWorld(e);
    const node = pickNode(w);
    if (node) {
      node.fx = w.x;                           // fx/fy фиксируют узел на время drag
      node.fy = w.y;
      alpha = Math.max(alpha, 0.3);
      drag = { node, x0: e.clientX, y0: e.clientY, moved: false };
    } else {
      drag = { pin: true, x0: e.clientX, y0: e.clientY, tx0: tx, ty0: ty, moved: false };
      picked = null;
      panel.hidden = true;
    }
    try { canvas.setPointerCapture(e.pointerId); } catch { }
    drawSoon();
  });

  canvas.addEventListener("pointermove", (e) => {
    if (drag) {
      const w = toWorld(e);
      if (drag.node) {
        drag.node.fx = w.x;
        drag.node.fy = w.y;
        alpha = Math.max(alpha, 0.05);
      } else {
        tx = drag.tx0 + (e.clientX - drag.x0);
        ty = drag.ty0 + (e.clientY - drag.y0);
      }
      if (Math.abs(e.clientX - drag.x0) + Math.abs(e.clientY - drag.y0) > 3) drag.moved = true;
      drawSoon();
      return;
    }
    const node = pickNode(toWorld(e));
    const next = node ? node.id : null;
    if (next !== hover) {
      hover = next;
      canvas.style.cursor = node ? "grab" : "default";
      drawSoon();
    }
  });

  const endDrag = (e) => {
    if (!drag) return;
    if (drag.node) {
      const node = drag.node;
      node.fx = null;
      node.fy = null;
      if (!drag.moved) {                       // это был клик — открываем мини-панель
        picked = node.id;
        openGraphPanel(node, panel);
      }
      alpha = Math.max(alpha, 0.35);           // узел «доплывает» после отпускания
    }
    drag = null;
    try { canvas.releasePointerCapture(e.pointerId); } catch { }
    drawSoon();
  };
  canvas.addEventListener("pointerup", endDrag);
  canvas.addEventListener("pointercancel", endDrag);
  canvas.addEventListener("pointerleave", () => {
    if (!drag) {
      hover = null;
      canvas.style.cursor = "default";
      drawSoon();
    }
  });

  canvas.addEventListener("wheel", (e) => {
    e.preventDefault();
    const rect = canvas.getBoundingClientRect();
    const px = e.clientX - rect.left, py = e.clientY - rect.top;
    const wx = (px - tx) / scale, wy = (py - ty) / scale;
    const factor = Math.exp(-e.deltaY * 0.001); // зум к курсору, кламп 0.25..4
    scale = Math.min(4, Math.max(0.25, scale * factor));
    tx = px - wx * scale;
    ty = py - wy * scale;
    drawSoon();
  }, { passive: false });

  async function rebuild() {
    try {
      take(await api("/graph"));
    } catch (err) {
      if (!nodes.length) hint.textContent = err.message;
      // старые данные остаются — картинка не пропадает из-за одной ошибки
    }
    empty.hidden = nodes.length > 0;
    if (!nodes.length) {
      draw();
      return;
    }
    layout((Date.now()) >>> 0);                // новый seed — новая раскладка и связка
    picked = null;
    hover = null;
    panel.hidden = true;
    alpha = 1;
    drawSoon();
  }

  function reset() {
    scale = 1;
    tx = 0;
    ty = 0;
    drawSoon();
  }

  run.rebuild = rebuild;
  run.reset = reset;
  run.stop = () => {
    run.dead = true;
    if (raf) cancelAnimationFrame(raf);
  };

  void rebuild();                              // старт: грузим данные и раскладываем

  return run;
}

function openGraphPanel(node, panel) {
  panel.replaceChildren();
  const title = document.createElement("div");
  title.className = "graph-title";
  title.textContent = node.label || node.id;
  const kind = document.createElement("div");
  kind.className = "sub";
  kind.textContent = GRAPH_TYPE_NAMES[node.type] || node.type;
  panel.append(title, kind);
  const row = document.createElement("div");
  row.className = "row";
  if (node.type === "server") {
    const run = document.createElement("button");
    run.type = "button";
    run.className = "tiny";
    run.textContent = "Запустить";
    run.onclick = () => openLaunch(node.id.slice("server:".length));
    const open = document.createElement("button");
    open.type = "button";
    open.className = "tiny ghost";
    open.textContent = "Открыть";
    open.onclick = () => setNameFilter(node.label);
    row.append(run, open);
  } else if (node.type === "profile") {
    const acc = document.createElement("button");
    acc.type = "button";
    acc.className = "tiny";
    acc.textContent = "Аккаунт";
    acc.onclick = () => selectTab("accounts");
    row.append(acc);
  }
  if (row.children.length) panel.append(row);
  panel.hidden = false;
}

// ---------- Модалка профиля ----------

let profileModalKeyHandler = null;

function closeProfileModal() {
  document.querySelector(".modal-backdrop")?.remove();
  if (profileModalKeyHandler) {
    document.removeEventListener("keydown", profileModalKeyHandler);
    profileModalKeyHandler = null;
  }
}

/** Dark glass select for Account modal — avoids native white OS dropdown chrome. */
function darkSelect(options, initial, ariaLabel) {
  const wrap = document.createElement("div");
  wrap.className = "dark-select menu";
  let current = initial;
  const button = document.createElement("button");
  button.type = "button";
  button.className = "dark-select-btn";
  button.setAttribute("aria-label", ariaLabel || "Выбор");
  button.setAttribute("aria-haspopup", "listbox");
  const list = document.createElement("div");
  list.className = "dark-select-list";
  list.setAttribute("role", "listbox");
  const paint = () => {
    const hit = options.find(([value]) => value === current) || options[0];
    current = hit[0];
    button.textContent = hit[1];
    for (const child of list.children) child.classList.toggle("on", child.dataset.value === current);
  };
  for (const [value, text] of options) {
    const item = document.createElement("button");
    item.type = "button";
    item.dataset.value = value;
    item.textContent = text;
    item.setAttribute("role", "option");
    item.addEventListener("pointerdown", (event) => {
      event.preventDefault();
      event.stopPropagation();
      current = value;
      paint();
      wrap.classList.remove("open");
      wrap.dispatchEvent(new Event("change", { bubbles: true }));
    });
    list.append(item);
  }
  button.addEventListener("pointerdown", (event) => {
    event.preventDefault();
    event.stopPropagation();
    const open = !wrap.classList.contains("open");
    document.querySelectorAll(".menu.open").forEach((el) => el.classList.remove("open"));
    if (open) wrap.classList.add("open");
  });
  wrap.append(button, list);
  paint();
  Object.defineProperty(wrap, "value", {
    get() { return current; },
    set(value) { current = value; paint(); }
  });
  return wrap;
}

function openProfileModal(profile) {
  closeProfileModal();
  const id = profile.id;
  const saved = profile.proxy || null;

  const backdrop = document.createElement("div");
  backdrop.className = "modal-backdrop";
  const box = document.createElement("div");
  box.className = "modal";

  const title = document.createElement("h2");
  title.textContent = "Профиль · " + (profile.username || typeName(profile.type));

  const error = document.createElement("div");
  error.className = "sub modal-error";

  const status = document.createElement("div");
  status.className = "sub modal-status";

  const patch = (payload) => api("/profiles/" + id, {
    method: "PATCH",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(payload)
  });

  // ---- ник ----
  const nickLabel = document.createElement("label");
  nickLabel.textContent = "Ник";
  const nick = document.createElement("input");
  nick.value = profile.username || "";

  // ---- HWID ----
  const hwidLabel = document.createElement("label");
  hwidLabel.textContent = "HWID (64 hex-символа, пусто — не менять)";
  const hwidFlex = document.createElement("div");
  hwidFlex.className = "hwid-flex";
  const hwid = document.createElement("input");
  hwid.spellcheck = false;
  hwid.value = state.details[id]?.hwid || "";
  let knownHwid = hwid.value;
  if (knownHwid) hwid.dataset.touched = "1";
  hwid.addEventListener("input", () => { hwid.dataset.touched = "1"; });
  loadProfileDetail(id).then((detail) => {
    knownHwid = detail.hwid || "";
    if (!hwid.dataset.touched) hwid.value = knownHwid;
    paintCardHwid(id);
  }).catch(() => {});
  const gen = document.createElement("button");
  gen.type = "button";
  gen.className = "tiny";
  gen.textContent = "Сгенерировать";
  gen.onclick = async () => {
    gen.disabled = true;
    try {
      const made = await api("/profiles/" + id + "/hwid", { method: "POST" });
      state.details[id] = { ...(state.details[id] || {}), ...made };
      knownHwid = made.hwid || "";
      hwid.value = knownHwid;
      hwid.dataset.touched = "1";
      error.textContent = "";
      status.textContent = "HWID сгенерирован — нажмите «Сохранить», чтобы применить его к карточке.";
      await refreshProfiles();
    } catch (err) {
      error.textContent = err.message || "Не удалось сгенерировать HWID.";
    } finally { gen.disabled = false; }
  };
  hwidFlex.append(hwid, gen);

  // ---- выход в сеть ----
  const egressLabel = document.createElement("label");
  egressLabel.textContent = "Выход в сеть";
  const egressOptions = [
    ["direct", "Напрямую"], ["socks5", "SOCKS5"], ["wireguard", "WireGuard"], ["vless", "VLESS"],
    ["vmess", "VMess"], ["trojan", "Trojan"], ["shadowsocks", "Shadowsocks"], ["hysteria2", "Hysteria2"]
  ];
  const egressInitial = profile.egressType || (profile.hasVpn ? "vless" : profile.proxy ? "socks5" : "direct");
  const egressType = darkSelect(egressOptions, egressInitial, "Выход в сеть");
  const egressHint = document.createElement("div");
  egressHint.className = "sub";

  // ---- прокси ----
  const proxyTitle = document.createElement("div");
  proxyTitle.className = "sub";
  proxyTitle.textContent = "ПРОКСИ (SOCKS5, TCP+UDP)";
  const proxyLabel = document.createElement("label");
  proxyLabel.textContent = "Прокси";
  const ptype = darkSelect(
    [["http", "HTTP"], ["socks5", "SOCKS5"]],
    saved?.type === "socks5" ? "socks5" : "http",
    "Тип прокси"
  );
  const phost = input("Host");
  phost.input.value = saved?.host || "";
  phost.input.placeholder = "1.2.3.4";
  const pport = input("Порт");
  pport.input.value = saved?.port ?? "";
  pport.input.inputMode = "numeric";
  pport.input.placeholder = "1080";
  const grid2 = document.createElement("div");
  grid2.className = "grid2";
  grid2.append(phost.label, phost.input, pport.label, pport.input);
  const puser = input("Логин прокси");
  puser.input.value = saved?.username || "";
  const ppass = input("Пароль прокси", "password");
  ppass.input.placeholder = "не менять";
  const enabledRow = document.createElement("label");
  enabledRow.className = "check";
  const penable = document.createElement("input");
  penable.type = "checkbox";
  penable.checked = saved ? saved.enabled !== false : true;
  enabledRow.append(penable, document.createTextNode("Прокси включён"));

  // ---- VPN (игровой UDP; обычный прокси часто не умеет UDP) ----
  // ---- VPN ----
  const vpnTitle = document.createElement("div");
  vpnTitle.className = "sub";
  vpnTitle.textContent = "VPN (туннель, весь трафик окна)";
  const wgLabel = document.createElement("label");
  wgLabel.textContent = "VPN-конфиг: WireGuard .conf или vless/vmess/trojan/ss/hysteria2";
  const wg = document.createElement("textarea");
  wg.rows = 6;
  wg.spellcheck = false;
  wg.placeholder = "[Interface]\nPrivateKey = ...\nAddress = 10.0.0.2/32\n[Peer]\n...";
  wg.value = "";
  let knownWg = "";
  const wgRow = document.createElement("label");
  wgRow.className = "check";
  const wgEnable = document.createElement("input");
  wgEnable.type = "checkbox";
  wgEnable.checked = Boolean(state.details[id]?.vpnEnabled);
  wgRow.append(wgEnable, document.createTextNode("Игровой UDP через VPN-туннель"));
  const wgHint = document.createElement("div");
  wgHint.className = "sub";
  wgHint.textContent = "WireGuard, VLESS, VMess, Trojan, Shadowsocks, Hysteria2. Нужен sing-box (winget install SagerNet.sing-box). Сохранённый конфиг API не отдаёт — вставьте заново, чтобы заменить.";
  const vpnSaved = document.createElement("div");
  vpnSaved.className = "sub";
  vpnSaved.hidden = !state.details[id]?.hasVpn;
  vpnSaved.textContent = "Конфиг сохранён на диске (секреты в UI не подгружаются).";
  const vpnEls = [vpnTitle, wgLabel, wg, wgHint, vpnSaved];
  const proxyEls = [proxyTitle, proxyLabel, ptype, grid2, puser.label, puser.input, ppass.label, ppass.input, enabledRow];
  const paintEgress = () => {
    const type = egressType.value;
    const tunnel = !["direct", "socks5"].includes(type);
    proxyEls.forEach((el) => { el.style.display = type === "socks5" ? "" : "none"; });
    vpnEls.forEach((el) => { el.style.display = tunnel ? "" : "none"; });
    wg.placeholder = type === "wireguard"
      ? "[Interface]\nPrivateKey = ...\nAddress = 10.0.0.2/32\n[Peer]\nPublicKey = ...\nEndpoint = 1.2.3.4:51820"
      : type + "://...";
    egressHint.textContent = type === "direct"
      ? "Трафик окна идёт напрямую, с IP машины."
      : tunnel
        ? "Туннель несёт весь трафик окна: TCP и игровой UDP. Прокси при этом не используется."
        : "Прокси несёт TCP и UDP этого окна. Нужен SOCKS5 с UDP ASSOCIATE.";
  };
  egressType.addEventListener("change", paintEgress);
  paintEgress();
  loadProfileDetail(id).then((detail) => {
    wgEnable.checked = Boolean(detail.vpnEnabled);
    vpnSaved.hidden = !detail.hasVpn;
  }).catch(() => {});

  const checkText = (check) => {
    const code = String(check?.countryCode || "").toUpperCase();
    const where = [check?.country || code].filter(Boolean).join(" ");
    const latency = check && Number.isFinite(Number(check.latencyMs)) ? Number(check.latencyMs) + " ms" : "";
    return [where, check?.egressIp, latency].filter(Boolean).join(" · ") || "Прокси проверен.";
  };

  const buildProxy = () => {
    const host = phost.input.value.trim();
    const portText = pport.input.value.trim();
    if (!host && !portText && !saved) return null; // прокси не трогаем
    if (!host) throw "Адрес (host) обязателен.";
    if (!/^\d{1,5}$/.test(portText) || Number(portText) < 1 || Number(portText) > 65535)
      throw "Порт — целое число от 1 до 65535.";
    const payload = {
      type: ptype.value,
      host,
      port: Number(portText),
      username: puser.input.value.trim(),
      password: ppass.input.value,
      enabled: penable.checked
    };
    if (saved && !payload.password) delete payload.password; // пустое поле = пароль не менять
    return payload;
  };

  const test = document.createElement("button");
  test.type = "button";
  test.className = "tiny";
  test.textContent = "Проверить соединение";
  test.onclick = async () => {
    error.textContent = "";
    status.textContent = "Проверяем выбранный выход…";
    const type = egressType.value;
    let egress = { type };
    if (type === "socks5") {
      let payload = null;
      try { payload = buildProxy(); }
      catch (message) { error.textContent = message; status.textContent = ""; return; }
      if (!payload) { error.textContent = "Для SOCKS5 заполните host и порт."; status.textContent = ""; return; }
      egress = { type, ...payload };
    } else if (type !== "direct") {
      const config = wg.value.trim();
      if (!config) { error.textContent = "Вставьте конфиг выбранного протокола."; status.textContent = ""; return; }
      egress = { type, config };
    }

    test.disabled = true;
    try {
      // Черновик проверяем без сохранения: профиль не меняется до явного сохранения.
      const check = await api("/profiles/" + id + "/egress/test", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ egress }),
        timeoutMs: 0
      });
      status.textContent = checkText(check) + " (черновик — профиль не изменён)";
    } catch (err) {
      status.textContent = "";
      error.textContent = err.message || "Проверка не удалась.";
    } finally { test.disabled = false; }
  };

  // ---- плагины ----
  const pluginsLabel = document.createElement("label");
  pluginsLabel.textContent = "Плагины (для этого профиля)";
  const pluginsBlock = document.createElement("div");
  const pluginChecks = new Map();
  api("/plugins").then((plugins) => {
    if (!plugins.length) {
      const empty = document.createElement("span");
      empty.className = "sub";
      empty.textContent = "В папке плагинов ничего нет.";
      pluginsBlock.append(empty);
      return;
    }
    for (const plugin of plugins) {
      const row = document.createElement("label");
      row.className = "check";
      const box = document.createElement("input");
      box.type = "checkbox";
      box.checked = (profile.plugins || []).includes(plugin.id);
      pluginChecks.set(plugin.id, box);
      row.append(box, document.createTextNode(plugin.name + " (" + plugin.id + ")"));
      pluginsBlock.append(row);
    }
  }).catch(() => {});
  const selectedPlugins = () =>
    [...pluginChecks.entries()].filter(([, box]) => box.checked).map(([id]) => id);

  const save = document.createElement("button");
  save.type = "button";
  save.className = "tiny";
  save.textContent = "Сохранить";
  save.onclick = async () => {
    error.textContent = "";
    const nickValue = nick.value.trim();
    const hwidValue = hwid.value.trim();
    if (hwidValue && !HWID_RE.test(hwidValue)) {
      error.textContent = "HWID должен состоять из 64 hex-символов (0-9, a-f).";
      return;
    }
    const type = egressType.value;
    let egressPayload = { type };
    if (type === "socks5") {
      let payload = null;
      try { payload = buildProxy(); }
      catch (message) { error.textContent = message; return; }
      if (!payload) { error.textContent = "Для SOCKS5 заполните host и порт."; return; }
      egressPayload = { type, ...payload };
    } else if (!["direct"].includes(type)) {
      const config = wg.value.trim();
      if (!config) { error.textContent = "Вставьте конфиг для выбранного протокола."; return; }
      egressPayload = { type, config };
    }
    save.disabled = true;
    try {
      if (nickValue !== (profile.username || "")) await patch({ username: nickValue });
      if (hwidValue && hwidValue !== knownHwid) await patch({ hwid: hwidValue.toLowerCase() });
      await patch({ egress: egressPayload });
      // Проверка IP снята для прежнего выхода — не показываем её под новым (E7).
      delete state.egress[id];
      const plugins = selectedPlugins();
      if (JSON.stringify(plugins) !== JSON.stringify(profile.plugins || []))
        await patch({ plugins });
      delete state.details[id];
      closeProfileModal();
      await refreshProfiles();
      toast("Сохранено.");
    } catch (err) {
      error.textContent = err.message || "Не удалось сохранить.";
    } finally { save.disabled = false; }
  };

  const cancel = document.createElement("button");
  cancel.type = "button";
  cancel.className = "tiny ghost";
  cancel.textContent = "Отмена";
  cancel.onclick = closeProfileModal;

  const actions = document.createElement("div");
  actions.className = "actions";
  actions.append(test, save, cancel);

  box.append(
    title, error,
    nickLabel, nick,
    hwidLabel, hwidFlex,
    egressLabel, egressType, egressHint, vpnTitle,
    proxyTitle, proxyLabel, ptype, grid2, puser.label, puser.input, ppass.label, ppass.input, enabledRow,
    wgLabel, wg, wgHint,
    pluginsLabel, pluginsBlock,
    actions, status
  );

  backdrop.append(box);
  backdrop.addEventListener("pointerdown", (event) => {
    if (event.target === backdrop) closeProfileModal();
  });
  profileModalKeyHandler = (event) => {
    if (event.key === "Escape") closeProfileModal();
  };
  document.addEventListener("keydown", profileModalKeyHandler);
  document.body.append(backdrop);
  nick.focus();
}

async function renderPlugins(card) {
  card.append(cardHead(iconPath("plugins"), "Плагины"));
  const actions = document.createElement("div");
  actions.className = "actions";
  const open = document.createElement("button");
  open.type = "button";
  open.className = "tiny";
  open.textContent = "Открыть папку";
  open.onclick = async () => {
    open.disabled = true;
    try {
      await api("/plugins/open-folder", { method: "POST" });
    } catch (err) {
      toast(err.message || "Не удалось открыть папку.");
    } finally { open.disabled = false; }
  };
  const note = document.createElement("span");
  note.className = "sub";
  note.textContent = "%LOCALAPPDATA%\\WizardLauncher\\plugins";
  actions.append(open, note);
  card.append(actions);

  const list = document.createElement("div");
  list.className = "grow";
  card.append(list);

  let plugins = [];
  try {
    plugins = await api("/plugins");
  } catch (err) {
    const error = document.createElement("div");
    error.className = "sub";
    error.textContent = err.message || "Не удалось получить список плагинов.";
    list.append(error);
    return;
  }

  if (!plugins.length) {
    const empty = document.createElement("div");
    empty.className = "sub";
    empty.textContent = "Плагинов пока нет. Положите в папку <id>/plugin.json + DLL (пример: samples/HelloPlugin).";
    list.append(empty);
    return;
  }

  for (const plugin of plugins) {
    const row = document.createElement("div");
    row.className = "hwid-row";
    const name = document.createElement("span");
    name.className = "field-label";
    name.textContent = plugin.name + " · " + plugin.id;
    const info = document.createElement("span");
    info.className = "proxy-line";
    info.textContent = "v" + plugin.version + " · " + plugin.description + " · " + plugin.dllName;
    row.append(name, info);
    list.append(row);
  }
}

function hubFootText() {
  const n = state.hubs.length;
  const n10 = n % 10;
  const n100 = n % 100;
  const word = n10 === 1 && n100 !== 11 ? "хаб"
    : n10 >= 2 && n10 <= 4 && (n100 < 10 || n100 >= 20) ? "хаба"
    : "хабов";
  const servers = state.servers.length;
  const age = state.lastServersAt
    ? " · Последняя синхронизация: " + Math.max(0, Math.round((Date.now() - state.lastServersAt) / 1000)) + " сек назад"
    : "";
  return n + " " + word + " · " + servers + " " + serversWord(servers) + age;
}

function renderHubs(view) {
  view.append(cardHead(iconPath("hubs"), "Хабы"));
  const list = document.createElement("div");
  list.className = "grow";
  for (const hub of state.hubs) {
    const on = hubEnabled(hub);
    const hidden = Boolean(hub.lastError);
    const row = document.createElement("div");
    row.className = "hub" + (!on || hidden ? " off" : "");
    const mark = document.createElement("span");
    mark.className = "icon";
    mark.textContent = safeInitial(hub.name, "Х");
    const text = document.createElement("div");
    const name = document.createElement("div");
    name.className = "nick";
    name.textContent = hub.name;
    const caption = document.createElement("div");
    caption.className = "meta";
    caption.textContent = hubCaption(hub);
    caption.title = caption.textContent;
    text.append(name, caption);
    const toggle = makeSwitch("Хаб: " + hub.name, on);
    toggle.onclick = () => {
      setHubEnabled(hub.id, !on);
      renderStage();
    };
    const remove = document.createElement("button");
    remove.type = "button";
    remove.className = "tiny ghost";
    remove.textContent = "Убрать";
    remove.onclick = async () => {
      try {
        await api("/hubs/" + hub.id, { method: "DELETE" });
        await refreshHubs();
      } catch (err) {
        toast(err.message);
      }
    };
    row.append(mark, text, toggle, remove);
    list.append(row);
  }
  const url = document.createElement("input");
  url.placeholder = "https://хаб.example/";
  const add = document.createElement("button");
  add.type = "button";
  add.textContent = "Добавить хаб";
  add.onclick = async () => {
    try {
      await api("/hubs", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ url: url.value.trim() })
      });
      url.value = "";
      await refreshHubs();
      await refreshServers();
    } catch (err) {
      toast(err.message);
    }
  };
  const foot = document.createElement("div");
  foot.id = "hub-foot";
  foot.className = "sub";
  foot.textContent = hubFootText();
  const addRow = document.createElement("div");
  addRow.className = "hub-add";
  addRow.append(url, add);
  view.append(list, addRow, foot);
}

function hubCaption(hub) {
  if (hub.lastError) return "Скрыт: не ответил. " + hub.lastError;
  const url = (hub.url || "").toLowerCase();
  if (url.includes("hub.spacestation14.com")) return "Официальный список серверов Wizards";
  if (url.includes("spacestationmultiverse.com")) return "Список серверов Space Station Multiverse";
  if (url.includes("hub.simplestation.org")) return "Хаб Simple Station";
  if (url.includes("blepstation.com")) return "Хаб Blepstation";
  if (url.includes("singularity14")) return "Хаб Singularity";
  try { return new URL(hub.url).host; }
  catch { return hub.url || ""; }
}

function grade() {
  const fallback = {
    brightness: 1,
    fullscreen: false,
    autoCheck: true,
    minimizeAfterConnect: false
  };
  try {
    const raw = JSON.parse(localStorage.getItem("wizard-grade") || "{}");
    const brightness = Number(raw.brightness);
    return {
      brightness: Number.isFinite(brightness) ? brightness : fallback.brightness,
      fullscreen: raw.fullscreen === true,
      autoCheck: raw.autoCheck !== false,
      minimizeAfterConnect: raw.minimizeAfterConnect === true
    };
  } catch {
    return { ...fallback };
  }
}

function saveGrade(next) {
  localStorage.setItem("wizard-grade", JSON.stringify(next));
  applyGrade();
}

let hostChromeBound = false;

function syncHostChrome() {
  const host = window.chrome?.webview;
  if (!host) return;
  try {
    host.postMessage({
      fullscreen: grade().fullscreen === true,
      minimizeToTray: localStorage.getItem("wizard-minimize-tray") === "1"
    });
  } catch (_) { /* preview outside the host */ }
}

function bindHostChrome() {
  const host = window.chrome?.webview;
  if (!host || hostChromeBound) return;
  hostChromeBound = true;
  host.addEventListener("message", (event) => {
    let data = event?.data;
    if (typeof data === "string") {
      try { data = JSON.parse(data); } catch { data = null; }
    }
    if (!data || typeof data.fullscreen !== "boolean") return;
    if (data.fullscreen === grade().fullscreen) return;
    saveGrade({ ...grade(), fullscreen: data.fullscreen });
    if (state.view === "settings") renderStage();
  });
}

function applyGrade() {
  const current = grade();
  document.documentElement.style.setProperty("--bright", String(current.brightness));
}

function sectionLabel(text) {
  const el = document.createElement("div");
  el.className = "section-label";
  el.textContent = text;
  return el;
}

function switchRow(label, on, onChange) {
  const row = document.createElement("div");
  row.className = "setting";
  const title = document.createElement("span");
  title.textContent = label;
  const toggle = makeSwitch(label, on);
  toggle.onclick = () => {
    const next = !toggle.classList.contains("on");
    setSwitch(toggle, next);
    onChange(next);
  };
  row.append(title, toggle);
  return row;
}

function dataStatsText() {
  const n = state.profiles.length;
  const hwid = state.profiles.filter((profile) => profile.hasHwid).length;
  const proxy = state.profiles.filter((profile) => profile.proxy).length;
  return "Профили — " + countLabel(n).replace("Всего: ", "") + " · " + hwid + " HWID · " + proxy + " прокси";
}

async function checkUpdates(statusEl) {
  statusEl.textContent = "Проверяю обновления…";
  try {
    const data = await api("/version/check");
    const current = data.version || window.__WIZARD_VERSION || "1.2.0";
    window.__WIZARD_VERSION = current;
    if (data.error === "no_releases") {
      statusEl.textContent = "Релизов пока нет — сборки появятся здесь.";
      return;
    }
    if (data.error === "releases_unavailable") {
      statusEl.textContent = "Релизы недоступны.";
      return;
    }
    if (data.error && !data.latest) {
      statusEl.textContent = "Не вышло проверить: " + data.error;
      return;
    }
    if (data.updateAvailable && data.latest) {
      statusEl.replaceChildren();
      const row = document.createElement("div");
      row.className = "actions";
      const go = document.createElement("button");
      go.type = "button";
      go.className = "tiny";
      go.textContent = "Обновить до v" + data.latest;
      go.onclick = () => applyUpdate(statusEl, go);
      row.append(go);
      statusEl.append(row);
      return;
    }
    statusEl.textContent = "Актуальная версия (" + current + ").";
  } catch (err) {
    statusEl.textContent = "Не вышло проверить: " + err.message;
  }
}

async function applyUpdate(statusEl, button) {
  if (button) button.disabled = true;
  statusEl.textContent = "Запускаю обновление…";
  try {
    await api("/version/update", { method: "POST" });
  } catch (err) {
    statusEl.textContent = err.message || "Не удалось начать обновление.";
    if (button) button.disabled = false;
    return;
  }

  const started = Date.now();
  while (Date.now() - started < 40 * 60 * 1000) {
    await new Promise((r) => setTimeout(r, 500));
    let st;
    try { st = await api("/version/update"); }
    catch (_) { continue; }
    if (!st) continue;
    if (st.phase === "error") {
      statusEl.textContent = st.error || st.message || "Ошибка обновления.";
      if (button) button.disabled = false;
      return;
    }
    let line = st.message || st.phase || "Обновление…";
    if (st.phase === "downloading" && st.bytesTotal > 0) {
      const pct = Math.min(100, Math.round(100 * (st.bytesReceived || 0) / st.bytesTotal));
      line += " · " + pct + "%";
    }
    statusEl.textContent = line;
    if (st.phase === "restarting") {
      statusEl.textContent = "Перезапуск…";
      return;
    }
  }
  statusEl.textContent = "Таймаут обновления — посмотри launcher.log.";
  if (button) button.disabled = false;
}

async function maybeAutoCheckUpdates() {
  if (grade().autoCheck === false)
    return;
  try {
    const data = await api("/version/check");
    if (data?.version)
      window.__WIZARD_VERSION = data.version;
    if (data?.updateAvailable && data.latest)
      toast("Доступна v" + data.latest + " — Настройки → Обновить");
  } catch (_) { /* offline / rate limit — silent */ }
}

function renderSettings(view) {
  view.classList.add("settings-view");
  const shell = document.createElement("div");
  shell.className = "settings-shell";
  const grid = document.createElement("div");
  grid.className = "settings-grid";
  const current = grade();

  const col1 = document.createElement("div");
  col1.className = "settings-col";
  col1.append(sectionLabel("ВНЕШНИЙ ВИД"));
  col1.append(slider("Яркость пыли", current.brightness, 0.8, 1.2, 0.02, (value) => saveGrade({ ...grade(), brightness: value })));

  col1.append(sectionLabel("ПОВЕДЕНИЕ"));
  col1.append(switchRow("На весь экран", !!current.fullscreen, (on) => {
    saveGrade({ ...grade(), fullscreen: on });
    if (window.chrome?.webview) window.chrome.webview.postMessage({ fullscreen: on });
  }));
  col1.append(switchRow("Проверять обновления", current.autoCheck !== false, (on) => saveGrade({ ...grade(), autoCheck: on })));
  col1.append(switchRow("Минимизировать окна после подключения", !!current.minimizeAfterConnect, (on) =>
    saveGrade({ ...grade(), minimizeAfterConnect: on })));

  col1.append(sectionLabel("ЛОКАЛЬНЫЙ СЕРВЕР"));
  col1.append(buildLocalServerPanel());

  const updateBanner = document.createElement("div");
  updateBanner.className = "update-banner";
  updateBanner.id = "settings-update-banner";
  updateBanner.hidden = true;
  shell.prepend(updateBanner);
  api("/version/check").then((data) => {
    if (!data?.updateAvailable || !data.latest || !updateBanner.isConnected) return;
    updateBanner.hidden = false;
    updateBanner.replaceChildren();
    const text = document.createElement("div");
    text.textContent = "Доступна v" + data.latest + " с GitHub Releases.";
    const go = document.createElement("button");
    go.type = "button";
    go.className = "tiny";
    go.textContent = "Обновить";
    go.onclick = () => applyUpdate(updateBanner, go);
    updateBanner.append(text, go);
  }).catch(() => {});

  const col2 = document.createElement("div");
  col2.className = "settings-col";
  col2.append(sectionLabel("ДАННЫЕ"));

  const dataRow = document.createElement("div");
  dataRow.className = "tune";
  const dataText = document.createElement("div");
  dataText.className = "tune-title";
  dataText.textContent = dataStatsText();
  const openFolder = document.createElement("button");
  openFolder.type = "button";
  openFolder.className = "tiny";
  openFolder.textContent = "Открыть папку";
  openFolder.onclick = async () => {
    try {
      await api("/system/open-data-folder", { method: "POST" });
      toast("Папка открыта.");
    } catch (err) {
      toast(err.message);
    }
  };
  dataRow.append(dataText, openFolder);
  col2.append(dataRow);

  const resetRow = document.createElement("div");
  resetRow.className = "tune";
  const resetWrap = document.createElement("div");
  const resetText = document.createElement("div");
  resetText.className = "tune-title";
  resetText.textContent = "Сбросить всё";
  const resetSub = document.createElement("div");
  resetSub.className = "sub";
  resetSub.textContent = "Профили и токены останутся";
  resetWrap.append(resetText, resetSub);
  const reset = document.createElement("button");
  reset.type = "button";
  reset.className = "tiny ghost";
  reset.textContent = "Сброс";
  let armed = false;
  reset.onclick = () => {
    if (!armed) {
      armed = true;
      reset.textContent = "Точно?";
      setTimeout(() => { armed = false; if (reset.isConnected) reset.textContent = "Сброс"; }, 3000);
      return;
    }
    ["wizard-grade", "wizard-hubs-off", "wizard-recent", "wizard-minimize-tray"].forEach((key) => localStorage.removeItem(key));
    armed = false;
    reset.textContent = "Сброс";
    applyGrade();
    try {
      window.chrome?.webview?.postMessage({ fullscreen: false, minimizeToTray: false });
    } catch (_) { /* preview outside the host */ }
    renderStage();
    toast("Настройки сброшены. Профили и токены остались.");
  };
  resetRow.append(resetWrap, reset);
  col2.append(resetRow);

  const trayRow = document.createElement("div");
  trayRow.className = "tune";
  const trayWrap = document.createElement("div");
  const trayTitle = document.createElement("div");
  trayTitle.className = "tune-title";
  trayTitle.textContent = "Сворачивать в трей";
  const traySub = document.createElement("div");
  traySub.className = "sub";
  traySub.textContent = "Закрытие крестиком спросит подтверждение; минимизация уходит в трей";
  trayWrap.append(trayTitle, traySub);
  const trayOn = localStorage.getItem("wizard-minimize-tray") === "1";
  const trayToggle = makeSwitch("Сворачивать в трей", trayOn);
  const postTray = (on) => {
    try {
      window.chrome?.webview?.postMessage({ minimizeToTray: on });
    } catch (_) { /* preview outside the host */ }
  };
  trayToggle.onclick = () => {
    const next = !trayToggle.classList.contains("on");
    setSwitch(trayToggle, next);
    localStorage.setItem("wizard-minimize-tray", next ? "1" : "0");
    postTray(next);
  };
  trayRow.append(trayWrap, trayToggle);
  col2.append(trayRow);

  col2.append(sectionLabel("О ПРОГРАММЕ"));
  const aboutRow = document.createElement("div");
  aboutRow.className = "tune";
  const version = document.createElement("div");
  version.className = "version-line";
  version.textContent = "Wizard …";
  api("/version")
    .then((data) => {
      window.__WIZARD_VERSION = data.version || "1.2.0";
      version.textContent = "Wizard " + String(data.version || "1.2.0");
    })
    .catch(() => { version.textContent = "Wizard 1.2"; });
  const check = document.createElement("button");
  check.type = "button";
  check.className = "tiny";
  check.textContent = "Проверить обновления";
  const status = document.createElement("div");
  status.className = "sub";
  check.onclick = () => checkUpdates(status);
  aboutRow.append(version, check);
  col2.append(aboutRow, status);
  if (grade().autoCheck !== false)
    checkUpdates(status);

  grid.append(col1, col2);
  shell.append(grid);
  view.append(shell);
}

/** Lightweight local Content.Server launcher — pick build + accounts, then auto-join. */
function buildLocalServerPanel() {
  const wrap = document.createElement("div");
  wrap.className = "local-server";

  const row = document.createElement("div");
  row.className = "tune";

  const select = document.createElement("select");
  select.className = "field";
  select.id = "local-server-build";
  const placeholder = document.createElement("option");
  placeholder.value = "";
  placeholder.textContent = "Сборка…";
  select.append(placeholder);

  const launch = document.createElement("button");
  launch.type = "button";
  launch.className = "tiny";
  launch.textContent = "Запустить";

  const stop = document.createElement("button");
  stop.type = "button";
  stop.className = "tiny ghost";
  stop.textContent = "Стоп";

  const open = document.createElement("button");
  open.type = "button";
  open.className = "tiny ghost";
  open.textContent = "Папка";

  const status = document.createElement("div");
  status.className = "sub";
  status.id = "local-server-status";

  let localAddress = "ss14://127.0.0.1:1212";

  const refresh = async () => {
    try {
      const [builds, st] = await Promise.all([
        api("/local-server/builds"),
        api("/local-server/status")
      ]);
      if (st?.address) localAddress = st.address;
      const prev = select.value;
      select.replaceChildren(placeholder.cloneNode(true));
      for (const build of builds || []) {
        const opt = document.createElement("option");
        opt.value = build.id;
        opt.textContent = build.ready
          ? (build.running ? build.name + " · запущен" : build.name)
          : build.name + " · " + (build.hint ? "не готова" : "нет exe");
        opt.title = build.hint || "";
        opt.disabled = !build.ready;
        select.append(opt);
      }
      if (prev && [...select.options].some((o) => o.value === prev)) select.value = prev;
      status.textContent = st?.running
        ? "Запущен: " + (st.id || "server") + " · " + localAddress
        : "Остановлен · " + (st?.root || "servers");
    } catch (err) {
      status.textContent = err.message || "Не удалось прочитать сборки.";
    }
  };

  launch.onclick = () => {
    const id = select.value;
    if (!id) { toast("Выберите сборку."); return; }
    openLaunch(localAddress, {
      title: "Каким аккаунтом зайти на локалку",
      beforeLaunch: async () => {
        setNote("Запуск локального сервера…");
        const st = await api("/local-server/status");
        if (st?.address) localAddress = st.address;
        // External Content.Server already answering /info — join without owning the process.
        let ready = false;
        try {
          await api("/servers/info?" + new URLSearchParams({ address: localAddress }).toString());
          ready = true;
        } catch { /* need start */ }
        if (!ready) {
          if (st?.running) {
            if (st.id && st.id !== id)
              throw new Error("Уже запущен другой билд: " + st.id + ". Сначала Стоп.");
          } else {
            const launched = await api("/local-server/launch", {
              method: "POST",
              headers: { "Content-Type": "application/json" },
              body: JSON.stringify({ id }),
              timeoutMs: 0
            });
            if (launched?.address) localAddress = launched.address;
          }
          await waitLocalServerReady(localAddress, 120000);
        }
        await refresh();
        setNote("Локалка готова — запускаю окна…");
        return localAddress;
      }
    });
  };

  stop.onclick = async () => {
    stop.disabled = true;
    try {
      await api("/local-server/stop", { method: "POST" });
      toast("Сервер остановлен.");
      await refresh();
    } catch (err) {
      toast(err.message || "Не удалось остановить.");
    } finally { stop.disabled = false; }
  };

  open.onclick = async () => {
    try {
      await api("/local-server/open-folder", { method: "POST" });
      toast("Папка servers открыта.");
      await refresh();
    } catch (err) {
      toast(err.message);
    }
  };

  const actions = document.createElement("div");
  actions.className = "actions";
  actions.append(launch, stop, open);

  row.append(select);
  wrap.append(row, actions, status);
  refresh();
  return wrap;
}

function slider(name, value, min, max, step, onChange) {
  const row = document.createElement("label");
  row.className = "setting";
  const title = document.createElement("span");
  title.textContent = name;
  const range = document.createElement("input");
  range.type = "range";
  range.min = String(min);
  range.max = String(max);
  range.step = String(step);
  range.value = String(value);
  range.oninput = () => onChange(Number(range.value));
  row.append(title, range);
  return row;
}

function input(name, type) {
  const label = document.createElement("label");
  label.textContent = name;
  const field = document.createElement("input");
  field.type = type || "text";
  field.autocomplete = "off";
  return { label, input: field };
}

function buttonRow(...buttons) {
  const row = document.createElement("div");
  row.className = "actions";
  row.append(...buttons);
  return row;
}

async function inspect(address) {
  const profile = selectedProfile();
  const query = new URLSearchParams({ address });
  if (profile) query.set("profileId", profile.id);
  try {
    const info = await api("/servers/info?" + query.toString());
    state.info = { address, ...info };
    state.note = info.compatible === false
      ? info.reason
      : "Можно входить. Режим: " + (info.authMode || "неизвестен") + (info.engineType ? ", движок " + info.engineType : "");
  } catch (err) {
    state.info = null;
    state.note = err.message;
  }
  const el = $("compat");
  if (el) {
    el.textContent = state.note;
    el.classList.toggle("on", !!state.note);
  }
  paintServerDetail();
}

function setNote(text) {
  state.note = text || "";
  const el = $("compat");
  if (el) {
    el.textContent = state.note;
    el.classList.toggle("on", !!state.note);
  }
}

function serverKey(address) {
  return String(address || "").trim().replace(/\/+$/, "").toLowerCase();
}

function closeAsk() {
  $("ask")?.remove();
}

function openLaunch(address, options) {
  closeAsk();
  let target = (address || "").trim();
  if (!target) return;
  const box = document.createElement("div");
  box.id = "ask";
  box.className = "ask";
  const title = document.createElement("div");
  title.className = "nick";
  title.textContent = options?.title || "Каким аккаунтом зайти";
  const list = document.createElement("div");
  list.className = "ask-list";
  const picked = new Set();
  if (!state.profiles.length) {
    const empty = document.createElement("div");
    empty.className = "sub";
    empty.textContent = "Сначала добавьте аккаунт.";
    list.append(empty);
  }
  for (const profile of state.profiles) {
    const row = document.createElement("label");
    row.className = "ask-row";
    const check = document.createElement("input");
    check.type = "checkbox";
    const wizardOut = profile.type === "wizard" && !profile.tokenValid;
    const busy = state.sessions.some((session) => session.profileId === profile.id && serverKey(session.address) === serverKey(target));
    check.disabled = wizardOut || busy;
    let why = "";
    if (wizardOut) why = " — без входа не запускается";
    else if (busy) why = " — уже на этом сервере";
    const text = document.createElement("span");
    text.textContent = (profile.username || typeName(profile.type)) + " · " + typeName(profile.type) + why;
    check.onchange = () => {
      if (check.checked) picked.add(profile.id);
      else picked.delete(profile.id);
    };
    row.append(check, text);
    list.append(row);
  }
  const warn = document.createElement("div");
  warn.className = "sub";
  const cancel = document.createElement("button");
  cancel.type = "button";
  cancel.className = "tiny ghost";
  cancel.textContent = "Отмена";
  cancel.onclick = closeAsk;
  const go = document.createElement("button");
  go.type = "button";
  go.className = "tiny";
  go.textContent = "Запустить";
  go.onclick = async () => {
    if (!picked.size) {
      warn.textContent = "Выберите аккаунт.";
      return;
    }
    const ids = [...picked];
    go.disabled = true;
    cancel.disabled = true;
    warn.textContent = options?.beforeLaunch ? "Поднимаю локалку…" : "";
    try {
      if (typeof options?.beforeLaunch === "function") {
        const next = await options.beforeLaunch(ids);
        if (typeof next === "string" && next.trim()) target = next.trim();
      }
      closeAsk();
      await launchAccounts(target, ids);
    } catch (err) {
      warn.textContent = err.message || "Не удалось запустить.";
      go.disabled = false;
      cancel.disabled = false;
      toast(err.message || "Не удалось запустить.");
    }
  };
  const actions = document.createElement("div");
  actions.className = "actions";
  actions.append(cancel, go);
  box.append(title, list, warn, actions);
  document.body.append(box);
}

async function waitLocalServerReady(address, timeoutMs) {
  const limit = typeof timeoutMs === "number" ? timeoutMs : 90000;
  const started = Date.now();
  let last = "";
  while (Date.now() - started < limit) {
    try {
      const st = await api("/local-server/status");
      if (st && st.running === false && st.lastError) {
        throw new Error(st.lastError);
      }
    } catch (err) {
      if (err && /DirectoryNotFound|RobustToolbox|FATL|вышел|Specified directory|mini-repo/i.test(String(err.message || ""))) {
        throw err;
      }
    }
    try {
      const query = new URLSearchParams({ address });
      await api("/servers/info?" + query.toString());
      return;
    } catch (err) {
      last = err.message || "нет ответа";
      setNote("Ждём локальный сервер… " + last);
      await new Promise((resolve) => setTimeout(resolve, 1000));
    }
  }
  throw new Error("Локальный сервер не ответил на /info за " + Math.round(limit / 1000) + " с: " + last);
}

async function launchAccounts(address, ids) {
  state.picked = address;
  rememberRecent(address);
  const errors = [];
  const local = /127\.0\.0\.1|localhost/i.test(String(address || ""));
  for (let i = 0; i < ids.length; i++) {
    const id = ids[i];
    if (i > 0) {
      // Local Content.Server hitches hard on multi-join — stagger more on loopback.
      const wait = local
        ? 2500 + Math.floor(Math.random() * 2000)
        : 300 + Math.floor(Math.random() * 1200);
      setNote("Очередь: следующее окно через " + Math.round(wait / 100) / 10 + " с…");
      await new Promise((resolve) => setTimeout(resolve, wait));
    }
    const profile = state.profiles.find((item) => item.id === id);
    const label = profile?.username || typeName(profile?.type);
    try {
      await launchOne(id, address);
    } catch (err) {
      // One retry for local "no response" races while the server hitch-catches.
      const msg = String(err?.message || "");
      if (local && /no response|не удалось подключ|Failed to establish/i.test(msg)) {
        setNote(label + ": повтор через 3 с…");
        await new Promise((resolve) => setTimeout(resolve, 3000));
        try {
          await launchOne(id, address);
          continue;
        } catch (err2) {
          errors.push(label + ": " + (err2.message || msg));
          setNote(errors.join(" "));
          continue;
        }
      }
      errors.push(label + ": " + err.message);
      setNote(errors.join(" "));
    }
  }
  await refreshProfiles();
  await refreshSessions();
  if (errors.length) setNote(errors.join(" "));
}

async function launchOne(profileId, address) {
  const gate = { done: false };
  const timer = setInterval(async () => {
    if (gate.done) return;
    try {
      const status = await api("/profiles/" + profileId + "/launch-status");
      if (gate.done) return;
      if (status.error) setNote(status.error);
      else if (status.message) setNote(status.message);
    } catch { /* the launch request reports the real error */ }
  }, 500);
  try {
    await api("/sessions", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        profileId,
        address,
        minimizeAfterConnect: grade().minimizeAfterConnect === true
      }),
      // Первый запуск сервера качает движок и контент — ждём без таймаута,
      // прогресс всё это время идёт через launch-status.
      timeoutMs: 0
    });
    toast("Окно запущено.");
  } finally {
    gate.done = true;
    clearInterval(timer);
  }
}

async function launchGroup(groupName) {
  const members = state.profiles.filter((p) => (p.groups || []).includes(groupName) && online(p));
  if (!members.length) {
    toast("В группе нет готовых аккаунтов.");
    return;
  }
  const address = homeQuickAddress() || state.picked;
  if (!address) {
    toast("Сначала выберите сервер (Дом / Серверы).");
    return;
  }
  await launchAccounts(address, members.map((p) => p.id));
}

async function create(type, username, authUrl) {
  if (type === "guest" && state.adding !== "guest") {
    state.adding = "guest";
    renderStage();
    return;
  }
  const profile = await api("/profiles", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ type, username: username || null, authUrl: authUrl || null })
  });
  showAccountError("");
  state.selected = profile.id;
  state.form = profile.id;
  state.adding = false;
  localStorage.setItem("wizard-profile", profile.id);
  await refreshProfiles();
}

async function refreshProfiles() {
  state.profiles = await api("/profiles");
  if (!state.profiles.some((p) => p.id === state.selected))
    state.selected = state.profiles[0]?.id || null;
  renderTopbar();
  if (state.view === "accounts" || state.view === "servers") renderStage();
}

async function refreshHubs() {
  state.hubs = await api("/hubs");
  if (state.view === "hubs" || state.view === "servers" || state.view === "accounts" || (state.view === "home" && state.query.trim())) renderStage();
}

async function refreshServers() {
  state.servers = await api("/servers");
  state.hubs = await api("/hubs");
  state.lastServersAt = Date.now();
  if (state.view === "hubs" || state.view === "servers" || state.view === "accounts" || (state.view === "home" && state.query.trim())) renderStage();
  else paintServerRows();
}

async function refreshSessions() {
  const prev = new Set(state.sessions.map((s) => s.windowId));
  const snapshot = state.sessions.slice();
  state.sessions = await api("/sessions");
  const next = new Set(state.sessions.map((s) => s.windowId));
  if (sessionDeathPrimed) {
    for (const id of prev) {
      if (next.has(id) || !knownSessionIds.has(id)) continue;
      const dead = snapshot.find((s) => s.windowId === id);
      const profile = state.profiles.find((p) => p.id === dead?.profileId);
      const label = profile?.username || "окно";
      toast("Окно «" + label + "» упало — нажми Перезапустить в списке сессий.");
    }
  }
  knownSessionIds = next;
  sessionDeathPrimed = true;
  paintSessions();
}

document.addEventListener("pointerdown", () => {
  document.querySelectorAll(".menu.open").forEach((el) => el.classList.remove("open"));
});

// Ctrl K / Cmd K — фокус в строку поиска (сначала переходим на Дом, если её там нет)
document.addEventListener("keydown", (event) => {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
    event.preventDefault();
    if ($("q")) $("q").focus();
    else {
      selectTab("home");
      setTimeout(() => $("q")?.focus(), 300);
    }
  }
});

applyGrade();
bindHostChrome();
syncHostChrome();
renderTopbar();
renderStage();
refreshProfiles()
  .then(refreshHubs)
  .then(refreshServers)
  .then(refreshSessions)
  .then(refreshFavs)
  .then(refreshNetworks)
  .then(maybeAutoCheckUpdates)
  .catch((err) => toast(err.message));
setInterval(() => refreshSessions().catch(() => {}), 3000);
setInterval(() => {
  if (document.getElementById("shown-text")) paintShown();
  const hubFoot = document.getElementById("hub-foot");
  if (hubFoot) hubFoot.textContent = hubFootText();
}, 5000);
