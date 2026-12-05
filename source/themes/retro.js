// Retro desktop: a 90s computer desktop. The runs are desktop icons (the lead Pokémon as the icon); the picked run opens
// a bevelled Properties window with tabs (General / Team / Record). The tabs bar is the taskbar (themes/retro.css),
// a yellow balloon tip sits over the tray clock, and windows can be dragged by their title bars.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const TABS = [["general", "General"], ["team", "Team"], ["record", "Record"]];
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  const isRetro = () => document.documentElement.dataset.theme === "retro";
  let cur = null;          // the run whose Properties window is open (its id); the first run until one is picked
  let closed = false;      // the Properties window was closed with ✕: only the icons show
  let tab = "general";     // the open tab of the Properties window
  let tipOff = false;      // the balloon tip was dismissed
  let pos = null;          // where the Properties window was dragged to: [x, y]

  const stateText = (r, st) => st === "live" && lost(r) ? "All fainted" : st === "busy" ? r.buildMsg || STATUS.busy : STATUS[st];
  function pic(r, px) {                                      // the lead, else the game's art, else a ball
    const lead = runLead(r);
    return lead ? img(lead.src, px, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "rw-art") : `<span class="pk-ball"></span>`;
  }
  function icon(r, on) {
    const st = runStatus(r), l = lost(r);
    const mark = st === "busy" ? "⌛" : st === "failed" ? "!" : st === "new" ? "✦" : l ? "✝" : "";
    return `<button class="rw-ico ${st} ${l ? "lost" : ""} ${on ? "on" : ""}" data-rwrun="${esc(r.id)}" ${on ? `aria-current="true"` : ""}
      title="${esc(r.name)} · ${esc(stateText(r, st))}"><span class="rw-pic">${pic(r, 56)}${mark ? `<i class="rw-mark ${st}">${mark}</i>` : ""}</span><span class="rw-lbl">${esc(r.name)}</span></button>`;
  }
  const dl = (rows) => `<dl class="rw-dl">${rows.map(([a, b]) => `<dt>${a}:</dt><dd title="${esc(b)}">${esc(b)}</dd>`).join("")}</dl>`;
  function paneGeneral(r, st) {
    const note = st === "busy" ? (r.buildMsg || "The randomizer is building this run.") + " It can be played as soon as it's done."
      : st === "failed" ? (r.buildMsg ? r.buildMsg + " " : "") + "Reroll builds it again with a new seed."
      : st === "new" ? (r.rando ? "Built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.")
      : r.mode === "soullink" ? "Catches on the same route are linked with your partner's." : "";
    return dl([["Game", r.game], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"],
      ["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Seed", r.rando && r.seed ? r.seed : "–"], ["Status", stateText(r, st)]])
      + (note ? `<p class="rw-note ${st}">${esc(note)}</p>` : "");
  }
  function paneTeam(r, st) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<div class="rw-lv"><table><thead><tr><th>Pokémon</th><th>Level</th><th>HP</th><th>State</th></tr></thead><tbody>${t.map(m => {
      const out = !(m.hp > 0), pc = m.maxHp ? Math.max(0, Math.min(100, Math.round(m.hp / m.maxHp * 100))) : out ? 0 : 100;
      return `<tr class="${out ? "pk-ko out" : ""}"><td>${img(monSprite(m.species), 32, "", monName(m))}<span>${esc(monName(m))}</span></td><td>${m.level || "?"}</td>
        <td><div class="rw-hp"><div class="pk-hp"><b class="${pc <= 20 ? "r" : pc <= 50 ? "y" : ""}" style="width:${pc}%"></b></div>${m.maxHp ? `<small>${Math.max(0, m.hp || 0)}/${m.maxHp}</small>` : ""}</div></td>
        <td>${out ? "Fainted" : "OK"}</td></tr>`;
    }).join("")}</tbody></table></div>`;
    if (r.rando && (r.starters || []).length && st !== "busy") {
      if (!pt("starters")) return `<p class="rw-empty">The starters are hidden. Turn on “Show the starters” in Options to see them.</p>`;
      return `<div class="rw-lv"><table><thead><tr><th>Starter to pick from</th><th>Level</th><th>State</th></tr></thead><tbody>${r.starters.slice(0, 3).map(n =>
        `<tr><td>${img(monSpriteByName(n), 32, "", n)}<span>${esc(n)}</span></td><td>–</td><td>Not picked yet</td></tr>`).join("")}</tbody></table></div>`;
    }
    return `<p class="rw-empty">${st === "busy" ? "The team shows up once the run is built and played." : r.hasSave ? "No Pokémon in the team yet." : "No team yet – the run hasn't been started."}</p>`;
  }
  function paneRecord(r, st) {
    const a = runAlive(r), c = typeof r.caught === "number" ? r.caught : null, d = typeof r.dead === "number" ? r.dead : c !== null && a !== null ? c - a : null;
    const bar = c && a !== null ? `<div class="rw-meter" title="${a} of ${c} alive">${Array.from({ length: Math.min(c, 30) }, (_, i) => `<i class="${i < Math.round(a / c * Math.min(c, 30)) ? "" : "x"}"></i>`).join("")}</div>` : "";
    return dl([["Caught", c === null ? "–" : String(c)], ["Alive", a === null ? "–" : String(a)], ["Fainted", d === null ? "–" : String(d)],
      ["Last save", r.hasSave ? (r.place || "Saved") : "None yet"], ["Run made", r.own ? "By you" : "By your partner"]]) + bar;
  }
  function props(r) {
    const st = runStatus(r), lead = runLead(r);
    const sub = lead ? `${lead.starter ? "Starter" : "Lead"}: ${lead.name || (lead.species ? "No. " + lead.species : "")}${lead.starter ? "" : lead.fainted ? ", fainted" : lead.level ? ", Lv " + lead.level : ""}` : r.game;
    const pane = tab === "team" ? paneTeam(r, st) : tab === "record" ? paneRecord(r, st) : paneGeneral(r, st);
    return `<section class="rw-win rw-props ${st} ${lost(r) ? "lost" : ""}" ${pos ? `style="transform:translate(${pos[0]}px,${pos[1]}px)"` : ""}>
      <div class="rw-tb" title="Drag to move the window. Double-click to put it back."><span>${esc(r.name)} – Properties</span><button class="rw-x" data-rwclose title="Close this window" aria-label="Close this window">✕</button></div>
      <div class="rw-bd"><div class="rw-hdr"><span class="rw-pic big">${pic(r, 72)}</span><div><b title="${esc(r.name)}">${esc(r.name)}</b><small>${esc(sub)}</small></div>
          <span class="pk-chip ${lost(r) ? "failed" : st}">${esc(st === "busy" ? STATUS.busy : stateText(r, st))}</span></div>
        <div class="rw-tabs" role="tablist">${TABS.map(([k, l]) => `<button role="tab" class="${k === tab ? "on" : ""}" aria-selected="${k === tab}" data-rwtab="${k}">${l}</button>`).join("")}</div>
        <div class="rw-pane">${pane}</div>
        <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div></div></section>`;
  }
  LAYOUTS.retro = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const n = runs.length, live = runs.filter(r => r.hasSave).length, last = runs[0];
      const cols = n <= 6 ? 1 : n <= 14 ? 2 : 3;
      const msg = `${n} ${n === 1 ? "run" : "runs"}${live ? `, ${live} in progress` : ""}.` + (last && last.active ? ` Last played: ${last.name}${last.place ? " on " + last.place : ""}.` : "");
      return `<div class="rw-desk ${closed ? "shut" : ""}"><div class="rw-icons" style="--rw-cols:${cols}">${runs.map((r, k) => icon(r, !closed && k === i)).join("")}</div>
        ${closed ? `<p class="rw-hint">Pick a run's icon to open its properties.</p>` : props(runs[i])}
        ${tipOff ? "" : `<button class="rw-tip" data-rwtip title="Close this tip"><b>Your runs</b>${esc(msg)} Pick an icon to see a run.</button>`}</div>`;
    },
  };
  function redraw(focus) {
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    const w = box.querySelector(".se-warn"), top = (box.querySelector(".rw-icons") || {}).scrollTop || 0;
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const ic = box.querySelector(".rw-icons"), f = focus && box.querySelector(focus);
    if (ic) ic.scrollTop = top;
    if (f) f.focus({ preventScroll: true });
  }
  // an icon opens its run's Properties window; the window's tabs, its ✕ and the balloon tip draw the desktop again
  document.addEventListener("click", (e) => {
    if (!isRetro() || !e.target.closest) return;
    const run = e.target.closest("[data-rwrun]"), tb = e.target.closest("[data-rwtab]");
    if (run) { cur = run.dataset.rwrun; closed = false; redraw(".rw-ico.on"); }
    else if (tb) { tab = tb.dataset.rwtab; redraw(".rw-tabs .on"); }
    else if (e.target.closest("[data-rwclose]")) { closed = true; pos = null; redraw(); }
    else if (e.target.closest("[data-rwtip]")) { tipOff = true; redraw(); }
  });

  // ---- windows move by their title bars: the Properties window (.rw-tb) and the page's own panels, whose title bar is drawn by the CSS ----
  const PANELS = ".pl-side, #playNewBox, #playJoinBox, .rm-side > .card, .rm-main";
  let drag = null, zTop = 5;
  function winAt(e) {
    const t = e.target;
    if (!t.closest || e.button !== 0) return null;
    if (t.closest(".rw-tb") && !t.closest("button")) return t.closest(".rw-win");
    return t.matches(PANELS) && e.offsetY >= 0 && e.offsetY < 28 ? t : null;      // a click on the drawn title bar lands on the panel itself
  }
  document.addEventListener("pointerdown", (e) => {
    const w = isRetro() ? winAt(e) : null;
    if (!w) return;
    const m = /translate\((-?[\d.]+)px,\s*(-?[\d.]+)px\)/.exec(w.style.transform || ""), ox = m ? +m[1] : 0, oy = m ? +m[2] : 0, r = w.getBoundingClientRect();
    drag = { w, x: e.clientX, y: e.clientY, ox, oy, left: r.left - ox, top: r.top - oy, width: r.width };   // left / top: where it sits when not moved
    w.dataset.rwdrag = ""; w.style.zIndex = ++zTop;
    e.preventDefault();
  });
  document.addEventListener("pointermove", (e) => {
    if (!drag) return;
    // keep the title bar reachable: 80px of it inside the page, not above the top, not under the taskbar
    const x = Math.round(Math.max(80 - drag.width - drag.left, Math.min(innerWidth - 80 - drag.left, drag.ox + e.clientX - drag.x)));
    const y = Math.round(Math.max(-drag.top, Math.min(innerHeight - 70 - drag.top, drag.oy + e.clientY - drag.y)));
    drag.w.style.transform = `translate(${x}px,${y}px)`;
    if (drag.w.classList.contains("rw-win")) pos = [x, y];
  });
  const drop = () => { drag = null; };
  document.addEventListener("pointerup", drop);
  document.addEventListener("pointercancel", drop);
  function home(w) { w.style.transform = ""; w.style.zIndex = ""; delete w.dataset.rwdrag; if (w.classList.contains("rw-win")) pos = null; }
  document.addEventListener("dblclick", (e) => { const w = isRetro() ? winAt(e) : null; if (w) home(w); });
  // another theme: every window goes back to its place
  new MutationObserver(() => { if (isRetro()) tick(); else { document.querySelectorAll("[data-rwdrag]").forEach(home); pos = null; } })
    .observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });

  // ---- the tray clock (drawn by the CSS from --rw-clock) ----
  function tick() {
    if (!isRetro()) return;
    const d = new Date(), p = (v) => String(v).padStart(2, "0");
    document.documentElement.style.setProperty("--rw-clock", `"${p(d.getHours())}:${p(d.getMinutes())}"`);
  }
  tick();
  setInterval(tick, 15000);
})();
