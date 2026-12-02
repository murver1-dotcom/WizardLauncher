# Phase 3.3 — UI Review: per-window patch status line

**Audited:** 2026-11-08
**Baseline:** `DESIGN.md` (no UI-SPEC.md exists in this phase dir)
**Branch:** `plan/master-execution`
**Scope:** `patchStatus` / `renderPatchLine` / `paintSessions` (`src/Wizard.Launcher.App/wwwroot/app.js:1364-1426`), `.session` / `.patch-status` (`app.css:642-655`), `patch-status.js`
**Screenshots:** captured fresh against a live host (`--api-only`, `http://127.0.0.1:47821`) — `docs/vault/shots/3.3-audit-1440.png`, `docs/vault/shots/3.3-audit-1024.png`. Rows driven through the real API shape (`hooks: "off"`, not `integrity: "off"`).

---

## Pillar Scores

| Pillar | Score | Key Finding |
|--------|-------|-------------|
| 1. Copywriting | 1/4 | The declared off-state line never renders; English enum values and `undefined` leak into Russian copy |
| 2. Visuals | 2/4 | No section label, no empty state; several windows collapse into one unlabelled ribbon |
| 3. Color | 2/4 | Bad state is colour-only, and `bad` paints gold while the sibling `.patcher-note.bad` paints red |
| 4. Typography | 2/4 | 11px but the system UI font — HWID and counts are machine values in proportional type |
| 5. Spacing | 2/4 | A long reason breaks the row; the wrapped text and `Стоп` land on a new line at ragged x |
| 6. Experience Design | 1/4 | Keyboard focus is destroyed to `BODY` on every 3 s poll; the live region is rebuilt instead of updated |

**Overall: 10/24**

---

## Top 3 Priority Fixes

1. **The off-state variant is dead code and the test suite is green on the wrong file** — a window with the patch disabled by profile shows `HWID off · читы 0 · целостность skipped · читы не выбраны` instead of `патч выключен профилем`, so the one honest label for a clean start never appears. Fix: keep a single implementation, check `patch.hooks === "off"` (the field the backend actually writes), and point `tests/ui/patch-status.test.mjs` at the shipped file.
2. **`paintSessions` wipes the list on every 3 s tick** — `root.replaceChildren()` destroys and re-creates every button and status node, so focus on `Стоп` drops to `<body>` every three seconds and the `aria-live` region is a brand-new node each time (so it does not reliably announce). Fix: key rows by `windowId`, create once, and only write `textContent`/`className` when the text actually changes.
3. **The row has no structure to hold a status line** — `.session` is a wrapping flex strip, so a 140-char reason pushes the status text to a second line and strands `Стоп` 34px below `фокус` beside the reason. Fix: make the row full-width and block-level (name button, status line under it, `Стоп` pinned right with `margin-left: auto`), add a section heading and an empty state, and give `.bad` a non-colour marker.

---

## Detailed Findings

### BLOCKER

**B1 — `патч выключен профилем` can never render.** `app.js:1366` tests `patch.integrity === "off"`. The backend writes `off` into the **hooks** field and `skipped` into integrity (`LoaderHost.cs:74`, `Models.cs:179`: "hooks строкой нужен для состояния «off»"). Verified in the running page: `patchStatus({ hooks: "off", cheats: 0, integrity: "skipped" }).text` → `"HWID off · читы 0 · целостность skipped"`. The branch at `app.js:1366` is unreachable.

**B2 — two implementations, and the wrong one wins.** `index.html:24` loads `patch-status.js`, `index.html:25` loads `app.js`; `app.js`'s function declarations overwrite the module's. Confirmed at runtime: `patchStatus.toString()` is the app.js copy, and `renderPatchLine` no longer sets `aria-atomic`. The two copies also disagree on the skipped/changed reasons ("читы не выбраны" / "читы встали" vs "чек пропущен" / "читы изменены, не встали"). `tests/ui/patch-status.test.mjs:8` requires `patch-status.js` only, so the suite is 7/7 green while production behaviour differs — the off test at line 29 and the `aria-atomic` assertion at line 70 both pass against code that does not ship.

**B3 — keyboard focus is destroyed every 3 s.** `setInterval(() => refreshSessions(), 3000)` (`app.js:3614`) → `paintSessions()` → `root.replaceChildren()` (`app.js:1397`) re-creates every button. Measured: focus on `Стоп`, one repaint, `document.activeElement` is `BODY`. A keyboard user cannot tab to `Стоп` and keep it; a screen-reader user loses their place in the row list every tick.

### WARNING

**W1 — the live region is rebuilt, not updated.** `renderPatchLine` sets `textContent` before the node is inserted (`app.js:1384`), then `paintSessions` inserts a fresh node each tick (verified `sameNode === false` with identical text). A live region must already be in the tree for a content change to announce; inserting a pre-filled region usually stays silent. If it does fire, it fires per window — five windows produce five simultaneous `polite` announcements of 40–90 characters each.

**W2 — a long reason breaks the row.** `.session` is `display:flex; flex-wrap:wrap` (`app.css:642-647`). At 1440px with a 140-char reason the row grows to 60px, the status text drops to a second line flush-left under the name button, and `Стоп` sits beside the reason 34px below `фокус`. At 1024px: 98px tall, 72px apart. The `фокус`/`Стоп` pair stops reading as a pair.

**W3 — several windows form an unlabelled ribbon.** `#sessions` carries `.row` (`app.js:934`; `app.css:357` — flex, `gap: 6px`, no border, no divider). Two windows pack onto one line: window 1's `Стоп` ends 6px from window 2's `фокус`, so the stop button visually attaches to the wrong window. `6px` is also off the design scale (4/8/12/16).

**W4 — no heading, no empty state.** The only summary lives in `#quick-sub`, which exists on Home only (`app.js:497-499`); `paintSessions` looks it up at `app.js:1389` and finds nothing on the servers tab. The block therefore has no label ("Окна") and, with no windows, measures 0px — nothing tells the user this area exists or what it shows.

**W5 — bad vs neutral is colour-only.** `.patch-status.bad` changes `color` and nothing else (`app.css:655`). No glyph, border, weight or inset ring — even though the sibling chips in the same feature deliberately carry a glyph plus border plus inner ring for exactly this reason (`app.css:624-639`: "различаются формой, не только оттенком"). Grayscale luminance does differ (138 vs 196), so it is not hue-dependent, but there is no redundant cue.

**W6 — `bad` means gold here, red elsewhere.** `.patch-status.bad` → `var(--warn)`; `.patcher-note.bad` → `var(--bad)` (`app.css:716`). One class name, two severities. `читы не встали` is a failure rendered as a warning.

**W7 — the line is not Geist Mono.** `app.css:649-653` copies the mono-md size (11px) and tracking (0.02em) but not the family, so the computed font is `-apple-system` 11px. `HWID 4/4` and `читы 2` are machine values in a proportional face; `font-variant-numeric: tabular-nums` is absent although the neighbouring `.patcher-details` has it (`app.css:698`). DESIGN: "All numbers, addresses, versions, and HWIDs are Geist Mono."

**W8 — raw enum values in Russian copy.** `целостность ok` / `skipped` / `changed` (`app.js:1371`). DESIGN: all UI copy is Russian; only short state labels may go uppercase, not English.

**W9 — the off reason is wrong.** Because integrity is `skipped`, `app.js:1374` appends `читы не выбраны` — but nothing was chosen or skipped, the patch was off. Verified: `HWID off · читы 0 · целостность skipped · читы не выбраны`. Three of four segments restate the same fact.

**W10 — `undefined` leaks on a partial marker.** `patch: {}` renders `HWID undefined · читы undefined · целостность undefined`; only `integrity === "unknown"` reaches the fallback (`app.js:1365`), so a missing field falls through the guard.

**W11 — `aria-label` on a role-less div.** `app.js:1402` labels a plain `div` "…, состояние патча". Chrome exposes a named `generic`, but there is no group semantics and the label is a stub that carries no state; heard out of context, the bare `Стоп` button is ambiguous.

**W12 — `Стоп` is destructive without confirmation or pending state.** `app.js:1418-1422` DELETEs the window (killing the game) with no confirm and no `disabled` while in flight, so a double-click fires two DELETEs.

**W13 — token drift.** `--muted` is `#8a8a8a` (`app.css:18`) against DESIGN `text-secondary #8A8A90`. Contrast is fine (6.1:1 neutral, 12.3:1 warn on `#000`), so this is fidelity, not legibility.

### MINOR

- `читы 2` is ambiguous (loaded? selected?) and `HWID 4/4` needs a legend; reasons state the fact but not the next step (`HWID не пропатчен` — and then?).
- Punctuation is inconsistent: `патч: неизвестно` uses a colon, the other variants do not.
- `renderPatchLine` returns the node; the caller ignores it (`app.js:1413`).
- The committed shot `docs/vault/shots/3.3-window-status.png` was taken in the same commit that restored the renderer (`0c26b30`, 02:01) and cannot show the real payload unless its fixture used `integrity: "off"` — the wrong field. Evidence gap for exactly the defect in B1.
- Adjacent drift seen while auditing: hardcoded `#9ab` (`app.css:516`), `#f2f2f2` / `#55555c` (`app.css:83,91`) instead of tokens.

---

## What holds up

- 11px on `--muted` clears AA on the black canvas (6.1:1) — the line is legible, just set in the wrong family.
- Segment order (`HWID` → `читы` → `целостность`) is stable and reads left to right; `патч: неизвестно` is short and honest.
- `data-window` on the line is a sound test anchor; `role="status"` is exposed correctly in the AX tree.
- The hook-hole rule (`hooked !== sites`) correctly catches a partial patch and is bad even without a reason.

---

## Files Audited

- `src/Wizard.Launcher.App/wwwroot/app.js` (1364-1426, 1389-1397, 1418-1422, 932-965, 3580-3583, 3614)
- `src/Wizard.Launcher.App/wwwroot/patch-status.js`
- `src/Wizard.Launcher.App/wwwroot/app.css` (3-25, 338, 357, 484-495, 624-655, 695-716)
- `src/Wizard.Launcher.App/wwwroot/index.html`
- `tests/ui/patch-status.test.mjs`
- `src/Wizard.Launcher.Core/LoaderHost.cs` (69-99), `Models.cs` (161-199)
- `DESIGN.md`
