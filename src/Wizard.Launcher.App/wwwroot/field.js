/* layer: frontend | responsibility: interactive dust particles behind the chrome */
/* Cursor carries mass: particles fall in, pick up sideways speed, and orbit.
   Hold deepens the well. Home view runs a stronger field. Monochrome only. */
(() => {
  const host = document.getElementById("dust");
  if (!host) return;
  const reduced = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  const count = 720;
  const dots = [];
  const pointer = {
    x: window.innerWidth / 2,
    y: window.innerHeight / 2,
    px: window.innerWidth / 2,
    py: window.innerHeight / 2,
    vx: 0,
    vy: 0,
    inside: false,
    down: false
  };
  let raf = 0;
  let running = false;

  function homeBoost() {
    return document.body.dataset.view === "home" ? 1.55 : 1;
  }

  function make() {
    host.replaceChildren();
    dots.length = 0;
    const w = window.innerWidth;
    const h = window.innerHeight;
    for (let i = 0; i < count; i++) {
      const el = document.createElement("i");
      const x = Math.random() * w;
      const y = Math.random() * h;
      const size = i % 9 === 0 ? 2.8 : (i % 4 === 0 ? 2.0 : 1.5);
      el.style.width = size + "px";
      el.style.height = size + "px";
      host.append(el);
      dots.push({ el, x, y, hx: x, hy: y, vx: 0, vy: 0 });
    }
    place();
  }

  function place() {
    for (const p of dots) p.el.style.transform = "translate(" + p.x + "px," + p.y + "px)";
  }

  function step() {
    const boost = homeBoost();
    const pull = (pointer.down ? 1.85 : 0.55) * boost;
    const well = (pointer.down ? 320 : 180) * (0.85 + 0.15 * boost);
    const spin = (pointer.down ? 0.55 : 0.28) * boost;
    const cursorSpeed = Math.hypot(pointer.vx, pointer.vy);

    for (const p of dots) {
      let ax = (p.hx - p.x) * 0.018;
      let ay = (p.hy - p.y) * 0.018;
      if (pointer.inside) {
        const dx = pointer.x - p.x;
        const dy = pointer.y - p.y;
        const dist = Math.hypot(dx, dy) || 1;
        if (dist < well) {
          const fall = (1 - dist / well) * pull;
          // Radial attraction — matter falls toward the cursor-mass.
          ax += (dx / dist) * fall;
          ay += (dy / dist) * fall;
          // Tangential energy — sideways speed turns a fall into an orbit.
          const tx = -dy / dist;
          const ty = dx / dist;
          const swirl = fall * spin * (0.35 + Math.min(cursorSpeed / 28, 1.2));
          // Prefer cursor sweep direction when moving; otherwise a stable handedness.
          const hand = pointer.vx * tx + pointer.vy * ty;
          const sign = hand >= 0 ? 1 : -1;
          ax += tx * swirl * sign;
          ay += ty * swirl * sign;
        }
      }
      p.vx = (p.vx + ax) * 0.86;
      p.vy = (p.vy + ay) * 0.86;
      p.x += p.vx;
      p.y += p.vy;
    }
    place();
    pointer.vx *= 0.86;
    pointer.vy *= 0.86;
  }

  function frame() {
    step();
    if (running) raf = requestAnimationFrame(frame);
  }

  function start() {
    if (document.hidden || reduced) return;
    if (running) return;
    running = true;
    raf = requestAnimationFrame(frame);
  }

  function stop() {
    running = false;
    cancelAnimationFrame(raf);
  }

  window.addEventListener("pointermove", (event) => {
    pointer.vx = event.clientX - pointer.px;
    pointer.vy = event.clientY - pointer.py;
    pointer.px = pointer.x = event.clientX;
    pointer.py = pointer.y = event.clientY;
    pointer.inside = true;
  });
  window.addEventListener("pointerdown", (event) => {
    pointer.down = true;
    // Alt-drag (and field gravity drag) should not blue-select the Home search.
    if (event.altKey) {
      window.getSelection()?.removeAllRanges();
      const active = document.activeElement;
      if (active && active.id === "q") active.blur();
    }
  });
  window.addEventListener("pointerup", () => { pointer.down = false; });
  window.addEventListener("pointercancel", () => { pointer.down = false; });
  document.addEventListener("selectstart", (event) => {
    if (event.altKey) event.preventDefault();
  });
  document.addEventListener("pointerleave", () => {
    pointer.inside = false;
    pointer.down = false;
  });
  document.addEventListener("visibilitychange", () => {
    if (document.hidden) stop();
    else start();
  });
  window.addEventListener("resize", () => {
    stop();
    make();
    if (reduced) place();
    else start();
  });

  make();
  if (reduced) place();
  else start();
})();
