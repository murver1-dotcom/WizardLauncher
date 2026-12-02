// layer: test | responsibility: patch status line text, severity and a11y attributes (node --test)
// Запуск: node --test tests/ui
import test from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
const { patchStatus, renderPatchLine } = require("../../src/Wizard.Launcher.App/wwwroot/patch-status.js");

function fakeLine() {
  const attributes = {};
  return {
    className: "",
    textContent: "",
    dataset: {},
    attributes,
    setAttribute(name, value) {
      attributes[name] = value;
    }
  };
}

test("unknown stays neutral", () => {
  assert.deepEqual(patchStatus({ integrity: "unknown", hooks: "unknown" }),
    { text: "патч: неизвестно", bad: false, glyph: "" });
  assert.equal(patchStatus(null).bad, false);
});

test("patch off is its own neutral state, not 0/0", () => {
  const status = patchStatus({ hooks: "off", cheats: 0, integrity: "skipped" });

  assert.deepEqual(status, { text: "патч выключен профилем", bad: false, glyph: "" });
});

test("skipped with nothing to check is neutral and says so", () => {
  const status = patchStatus({ hooks: "4/4", cheats: 0, integrity: "skipped" });

  assert.equal(status.bad, false);
  assert.equal(status.reason, "чек пропущен");
  assert.equal(status.text, "HWID 4/4 · читы 0 · целостность не проверялась");
});

test("skipped cheats are bad and carry the loader reason", () => {
  const status = patchStatus({
    hooks: "4/4",
    cheats: 1,
    integrity: "changed",
    reason: "пропущено 1: нет файла (1)"
  });

  assert.equal(status.bad, true);
  assert.equal(status.reason, "пропущено 1: нет файла (1)");
});

test("a hook hole is bad even without a reason", () => {
  const status = patchStatus({ hooks: "2/4", cheats: 2, integrity: "ok" });

  assert.equal(status.bad, true);
  assert.equal(status.reason, "HWID не пропатчен");
});

test("queued module is not reported as loaded", () => {
  const status = patchStatus({
    hooks: "4/4", cheats: 0, queued: 2, integrity: "changed", reason: "InitMod error"
  });

  assert.equal(status.bad, true);
  assert.match(status.text, /в очереди 2/);
});

test("the rendered line keeps its window anchor and is announced politely", () => {
  const line = fakeLine();

  renderPatchLine(line, patchStatus({ hooks: "off", cheats: 0, integrity: "skipped" }), "abc-123");

  assert.equal(line.dataset.window, "abc-123");
  assert.equal(line.attributes.role, "status");
  assert.equal(line.attributes["aria-live"], "polite");
  assert.equal(line.attributes["aria-atomic"], "true");
  assert.equal(line.className, "patch-status");
  assert.equal(line.textContent, "патч выключен профилем");
});

test("the rendered line marks a bad state with its reason", () => {
  const line = fakeLine();

  renderPatchLine(line, patchStatus({
    hooks: "4/4",
    cheats: 1,
    integrity: "changed",
    reason: "пропущено 1: нет файла (1)"
  }), "win");

  assert.match(line.className, /bad/);
  assert.equal(line.textContent, "! HWID 4/4 · читы 1 · целостность изменён · пропущено 1: нет файла (1)");
});
