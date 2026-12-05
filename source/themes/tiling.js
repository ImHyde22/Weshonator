// Tiling terminal: a keyboard-first tiling desktop. Nothing overlaps – the runs are a list in pane [1], the picked run's
// properties (facts, team with text HP bars, record, its buttons) fill pane [2], the recent activity is the log in pane [4]
// ([3] is the side panel, drawn by themes/tiling.css). A status bar on top holds the workspaces, a message and the clock.
// Keys (never while typing or in the game): 1–4 switch workspace, 0 the menu, ↑ ↓ / j k pick a run, Enter plays it, n starts a new run, c joins with a code, o opens a ROM file.
(function () {
  const ID = "tiling";
  const on = () => document.documentElement.dataset.theme === ID;
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const MARK = { live: "●", new: "+", busy: "…", failed: "!" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  let cur = null;                                           // the picked run (its id); the first run until one is picked

  // a bar of blocks: n of `of` filled, drawn `w` wide
  function blocks(n, of, w, cls) {
    const f = of > 0 ? Math.max(n > 0 ? 1 : 0, Math.min(w, Math.round(n / of * w))) : 0;
    return `<span class="tl-ascii ${cls || ""}" aria-hidden="true">${"█".repeat(f)}<s>${"░".repeat(w - f)}</s></span>`;
  }
  function pic(r, px) {                                     // the lead, else the game's art, else a ball
    const lead = runLead(r);
    return lead ? img(lead.src, px, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "tl-art") : `<span class="pk-ball"></span>`;
  }
  function tally(r, st) {
    const a = runAlive(r);
    if (st === "busy") return "randomizing…";
    if (st === "failed") return "build failed";
    if (a !== null && r.caught) return `${a} of ${r.caught} alive`;
    return r.hasSave ? "no catches yet" : "not started";
  }
  function row(r, on) {
    const st = runStatus(r);
    const bits = [tally(r, st), st === "live" ? r.place || "" : "", r.active ? agoText(r.active) : ""].filter(Boolean);
    return `<button class="tl-run ${st} ${lost(r) ? "lost" : ""} ${on ? "on" : ""}" data-tlrun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)}">
      <span class="tl-pic">${pic(r, 48)}</span><b>${esc(r.name)}</b><i class="tl-mark" title="${STATUS[st]}">${MARK[st]}</i><small>${esc(bits.join(" · "))}</small></button>`;
  }
  function team(r, st) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<p class="tl-h">Team</p><table class="tl-team"><tr><th>Pokémon</th><th>Lv</th><th>HP</th></tr>${t.map(m => {
      const out = !(m.hp > 0), max = m.maxHp || m.hp || 1, q = m.hp / max;
      return `<tr class="${out ? "pk-ko out" : ""}"><td>${img(monSprite(m.species), 32, "", "")}<span>${esc(monName(m))}</span></td><td>${m.level || "?"}</td>
        <td>${out ? `<span class="tl-bad">fainted</span>` : `${blocks(m.hp, max, 10, q <= .25 ? "r" : q <= .5 ? "y" : "")} <span class="tl-num">${m.hp}/${max}</span>`}</td></tr>`;
    }).join("")}</table>`;
    if (r.rando && (r.starters || []).length && st !== "busy") {
      if (!pt("starters")) return `<p class="tl-h">Starters</p><p class="tl-note">Hidden. Turn on "Show the starters" in the options pane.</p>`;
      return `<p class="tl-h">Starters to pick from</p><div class="tl-starters">${r.starters.slice(0, 3).map(n => `<span>${img(monSpriteByName(n), 48, "", n)}${esc(n)}</span>`).join("")}</div>`;
    }
    return "";
  }
  function note(r, st) {
    if (st === "busy") return esc(r.buildMsg || "The randomizer is building this run.") + " It can be played as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "Built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.";
    if (lost(r)) return "Every Pokémon has fainted." + (r.canRestart ? " Restart starts a new attempt with the same settings." : "");
    return "";
  }
  function props(r) {
    const st = runStatus(r), a = runAlive(r), lead = runLead(r);
    const facts = [["Game", esc(r.game)], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"],
      ["Where", esc(r.place || (r.hasSave ? "–" : "Not started"))], ["Seed", r.rando && r.seed ? esc(r.seed) : "–"],
      ["Status", `<span class="tl-st ${lost(r) ? "failed" : st}">${MARK[st]} ${esc(lost(r) ? "All fainted" : st === "busy" ? r.buildMsg || STATUS.busy : STATUS[st])}</span>`]];
    if (a !== null && r.caught) facts.push(["Caught", String(r.caught)], ["Alive", `${blocks(a, r.caught, Math.min(r.caught, 24), a === 0 ? "r" : "")} <span class="tl-num">${a}</span>`], ["Fainted", String(r.dead || 0)]);
    const n = note(r, st);
    const sub = lead && !lead.starter ? `Lead: ${esc(lead.name || "No. " + lead.species)}${lead.fainted ? ", fainted" : lead.level ? ", Lv " + lead.level : ""}` : esc(r.game);
    return `<div class="tl-hdr">${pic(r, 72)}<div><b title="${esc(r.name)}">${esc(r.name)}</b><small>${sub}</small></div></div>
      <dl class="tl-facts">${facts.map(([k, v]) => `<dt>${k}</dt><dd>${v}</dd>`).join("")}</dl>
      ${team(r, st)}${n ? `<p class="tl-note">${n}</p>` : ""}
      <div class="pk-acts tl-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div>`;
  }
  function log(runs) {                                      // what happened last, newest first; a line picks its run
    const rows = runs.map(r => ({ r, t: r.active ? new Date(r.active).getTime() : 0 })).sort((a, b) => b.t - a.t).slice(0, 8);
    return rows.map(({ r }) => {
      const st = runStatus(r);
      const what = st === "busy" ? "randomizing" : st === "failed" ? "build failed:" : !r.active ? "built, not played yet:" : lost(r) ? "all fainted in" : "played";
      return `<button class="tl-line ${st}" data-tlrun="${esc(r.id)}"><span>${r.active ? esc(agoText(r.active)) : "–"}</span><em>${what} <b>${esc(r.name)}</b>${r.active && r.place ? " at " + esc(r.place) : ""}</em></button>`;
    }).join("");
  }
  const pane = (area, n, title, body, cls) => `<section class="tl-pane tl-${area} ${cls || ""}"><h3 class="tl-tb"><span>[${n}]</span> ${title}</h3><div class="tl-bd">${body}</div></section>`;

  LAYOUTS[ID] = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length, last = runs.filter(r => r.active).sort((a, b) => new Date(b.active) - new Date(a.active))[0];
      say(`${runs.length} ${runs.length === 1 ? "run" : "runs"} · ${live} in progress` + (last ? ` · last: ${last.name}${last.place ? " at " + last.place : ""}` : ""));
      return `<div class="tl-grid">
        ${pane("runs", 1, `runs <small>${runs.length}</small><kbd>↑↓</kbd>`, `<div class="tl-list">${runs.map((r, k) => row(r, k === i)).join("")}</div>`)}
        ${pane("props", 2, "properties", props(runs[i]), "focus")}
        ${pane("log", 4, "log", `<div class="tl-log">${log(runs)}</div>`)}</div>`;
    },
  };

  // ---- the status bar: one strip on top of every page (the Play / Rooms tabs sit on its left, drawn by the CSS) ----
  let bar = null, msg = "";
  function say(t) { msg = t; const m = bar && bar.querySelector(".tl-msg"); if (m) m.textContent = t ? "▸ " + t : ""; }
  function tick() { const c = bar && bar.querySelector(".tl-clk"); if (c) { const d = new Date(), p = (n) => String(n).padStart(2, "0"); c.textContent = p(d.getHours()) + ":" + p(d.getMinutes()); } }
  function mount() {
    if (bar || !document.body) return;
    bar = document.createElement("div");
    bar.className = "tl-bar";
    bar.setAttribute("aria-hidden", "true");
    bar.innerHTML = `<span class="tl-here"></span><span class="tl-msg"></span><span class="tl-clk"></span>`;
    document.body.appendChild(bar);
    say(msg); tick(); setInterval(tick, 15000);
    const pick = $("themePick"), fit = () => document.documentElement.style.setProperty("--tl-pick", (pick.parentNode === document.body && !pick.hidden ? pick.offsetWidth : 0) + "px");
    if (pick && window.ResizeObserver) { new ResizeObserver(fit).observe(pick); new MutationObserver(fit).observe(pick, { attributes: true, attributeFilter: ["hidden"] }); }
  }
  mount();

  function redraw(id, keepFocus) {
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    cur = id;
    const w = box.querySelector(".se-warn"), top = (box.querySelector(".tl-list") || {}).scrollTop || 0;
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const list = box.querySelector(".tl-list"), sel = box.querySelector(".tl-run.on");
    if (list) list.scrollTop = top;
    if (sel) { sel.scrollIntoView({ block: "nearest" }); if (keepFocus) sel.focus({ preventScroll: true }); }
  }
  // a run in the list (or a line of the log) becomes the picked one: draw the panes again
  document.addEventListener("click", (e) => {
    const b = e.target.closest && e.target.closest("[data-tlrun]");
    if (!b || !on()) return;
    redraw(b.dataset.tlrun, b.classList.contains("tl-run"));
  });
  // the keys the hints promise
  document.addEventListener("keydown", (e) => {
    if (!on() || e.defaultPrevented || e.ctrlKey || e.altKey || e.metaKey) return;
    const view = document.body.dataset.view, t = e.target;
    if (view !== "home" && view !== "play" && view !== "rooms") return;
    if (t && t.closest && t.closest("input, select, textarea, [contenteditable], dialog, .lk-menu")) return;
    if ([...document.querySelectorAll("dialog[open], .link-ask, .ask-near, .lk-menu")].some(el => el.getClientRects().length)) return;   // a pop-up is open
    const main = $("view-" + view), k = e.key;
    const go = (el) => { if (el && !el.disabled && !el.hidden) { e.preventDefault(); el.click(); } };
    const ws = { 1: "play", 2: "rooms", 3: "dex", 4: "saveed" }[k];
    if (ws) return ws === view ? undefined : go(main.querySelector(`[data-view="${ws}"]`));
    if (k === "0" && view !== "home") return go(main.querySelector(`.back[data-view="home"]`));
    if (view !== "play") return;
    if (k === "n") return go($("playNew"));
    if (k === "c") return go($("playJoin"));
    if (k === "o") return go($("playFile"));
    const rows = [...main.querySelectorAll(".tl-run")];
    if (!rows.length) return;
    const i = Math.max(0, rows.findIndex(r => r.classList.contains("on")));
    const onList = !t || t === document.body || (t.closest && t.closest(".tl-run"));
    if ((k === "ArrowDown" || k === "ArrowUp" || k === "j" || k === "k") && onList) {
      const j = Math.max(0, Math.min(rows.length - 1, i + (k === "ArrowDown" || k === "j" ? 1 : -1)));
      e.preventDefault();
      if (j !== i) redraw(rows[j].dataset.tlrun, true);
    } else if (k === "Enter" && onList) go(main.querySelector(".tl-props [data-playrun]"));
  });
})();
