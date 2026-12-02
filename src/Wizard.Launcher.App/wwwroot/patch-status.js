// layer: frontend | responsibility: patch status line text, severity and accessible rendering
(function (root) {
  function patchStatus(patch) {
    if (!patch || patch.integrity === "unknown") return { text: "патч: неизвестно", bad: false, glyph: "" };
    // Патч выключен профилем: хуки уходят строкой <off>, а не числом 0/0.
    if (patch.hooks === "off" || patch.integrity === "off")
      return { text: "патч выключен профилем", bad: false, glyph: "" };

    const [hooked, sites] = String(patch.hooks || "0/0").split("/");
    const hole = sites && sites !== "0" && hooked !== sites;
    const queued = Number(patch.queued || 0);
    // Очередь InitMod — не загруженные читы: зелёный ноль был бы ложью (C3).
    const waiting = queued > 0 && (patch.cheats || 0) === 0;
    const bad = hole || patch.integrity === "changed" || waiting;
    const words = { ok: "цела", changed: "изменён", skipped: "не проверялась" };
    const parts = [
      "HWID " + patch.hooks,
      waiting ? "читы 0 (в очереди " + queued + ")" : "читы " + (patch.cheats || 0),
      "целостность " + (words[patch.integrity] || patch.integrity)
    ];
    const reasons = [];
    if (hole) reasons.push("HWID не пропатчен");
    if (waiting) reasons.push("модули в очереди, InitMod ещё не выполнен");
    if (patch.integrity === "changed") reasons.push(patch.reason || "читы не встали");
    // <skipped> — проверять было нечего, но это не отказ.
    else if (patch.integrity === "skipped") reasons.push("чек пропущен");
    return { text: parts.join(" · "), bad, reason: reasons.join("; "), glyph: bad ? "!" : "✓" };
  }

  // Строка живёт в живом регионе: aria-live на самом узле, data-window — якорь для
  // сопоставления с окном при перерисовке без потери фокуса.
  function renderPatchLine(line, status, windowId) {
    line.className = "patch-status" + (status.bad ? " bad" : "");
    line.dataset.window = windowId;
    line.setAttribute("role", "status");
    line.setAttribute("aria-live", "polite");
    line.setAttribute("aria-atomic", "true");
    const text = status.reason ? status.text + " · " + status.reason : status.text;
    line.textContent = status.glyph ? status.glyph + " " + text : text;
    return line;
  }

  root.patchStatus = patchStatus;
  root.renderPatchLine = renderPatchLine;
  if (typeof module !== "undefined") module.exports = { patchStatus, renderPatchLine };
})(typeof globalThis !== "undefined" ? globalThis : this);
