// Glass desktop: a modern frosted-glass desktop. The runs are a list in one glass window, the picked run opens in
// the window next to it (its lead on a soft blob, segmented tabs Team / Info / Record), a notification card says what
// to do next, a big clock sits beside it and a floating dock at the bottom holds the leads of your latest runs.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const TABS = [["team", "Team"], ["info", "Info"], ["record", "Record"]];
  const DOCK_MAX = 8;                                       // the dock shows the latest runs; the list has them all
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  let cur = null;                                           // the picked run (its id); the first run until one is picked
  let tab = "team";                                         // the open tab of the details window

  function pic(r, px) {                                     // the lead, else the game's art, else a ball
    const lead = runLead(r);
    if (lead) return img(lead.src, px, lead.fainted ? "ko" : "", lead.name);
    return r.art ? runArt(r, "gd-art") : `<span class="pk-ball"></span>`;
  }
  function tally(r, st) {
    const a = runAlive(r);
    if (a !== null && r.caught) return `${a} of ${r.caught} alive`;
    if (st === "busy") return STATUS.busy;
    if (st === "failed") return STATUS.failed;
    return r.hasSave ? "No catches yet" : "Not started";
  }
  function chip(r, st) {
    const l = st === "live" && lost(r);
    return `<span class="pk-chip ${l ? "failed" : st}">${l ? "All fainted" : STATUS[st]}</span>`;
  }
  function row(r, on) {
    const st = runStatus(r);
    const when = st === "busy" || st === "failed" ? "" : r.active ? agoText(r.active) : "never played";
    return `<button class="gd-rn ${st} ${lost(r) ? "lost" : ""} ${on ? "on" : ""}" data-gdrun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)}">
      <span class="gd-pic">${pic(r, 48)}</span><b>${esc(r.name)}</b>
      <small><i class="gd-dot"></i>${esc([tally(r, st), when].filter(Boolean).join(" · "))}</small></button>`;
  }
  function teamPane(r, st) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<div class="gd-team">${t.map(m => {
      const out = !(m.hp > 0), pct = m.maxHp > 0 ? Math.max(0, Math.min(100, Math.round(m.hp / m.maxHp * 100))) : null;
      return `<div class="gd-mon ${out ? "pk-ko" : ""}" title="${esc(monName(m))}${m.level ? " · Lv " + m.level : ""}${out ? " · fainted" : ""}">${img(monSprite(m.species), 72, "", monName(m))}
        <b>${esc(monName(m))}</b><small>${out ? "Fainted" : "Lv " + (m.level || "?")}</small>
        ${pct === null || out ? "" : `<span class="pk-hp"><b class="${pct <= 20 ? "r" : pct <= 50 ? "y" : ""}" style="width:${pct}%"></b></span>`}</div>`;
    }).join("")}</div>`;
    if (r.rando && (r.starters || []).length && st !== "busy") {
      if (!pt("starters")) return `<p class="gd-empty">The starters are hidden. Quick settings can show them.</p>`;
      return `<p class="gd-cap">Starters to pick from</p><div class="gd-team">${r.starters.slice(0, 3).map(n =>
        `<div class="gd-mon" title="${esc(n)}">${img(monSpriteByName(n), 72, "", n)}<b>${esc(n)}</b><small>Starter</small></div>`).join("")}</div>`;
    }
    return `<p class="gd-empty">${st === "busy" ? "The team shows up here once the run is built and you've saved." : "No team yet. It shows up here after your first save."}</p>`;
  }
  function infoPane(r, st) {
    const facts = [["Game", r.game], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"],
      ["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Seed", r.rando && r.seed ? r.seed : "–"], ["Status", lost(r) ? "All fainted" : STATUS[st]]];
    return `<dl class="gd-facts">${facts.map(([a, b]) => `<div><dt>${a}</dt><dd title="${esc(b)}">${esc(b)}</dd></div>`).join("")}</dl>`;
  }
  function recordPane(r) {
    const a = runAlive(r), c = typeof r.caught === "number" ? r.caught : null, d = typeof r.dead === "number" ? r.dead : c !== null && a !== null ? c - a : null;
    const pct = c && a !== null ? Math.round(a / c * 100) : null;
    const cell = (n, l) => `<div><b>${n === null ? "–" : n}</b><span>${l}</span></div>`;
    return `<div class="gd-rec">${cell(c, "Caught")}${cell(c ? a : null, "Alive")}${cell(c ? d : null, "Fainted")}</div>
      ${pct === null ? `<p class="gd-empty">Catches are counted from your first save on.</p>`
        : `<div class="gd-bar"><i style="width:${pct}%"></i></div><p class="gd-cap">${pct}% of your catches are still standing</p>`}`;
  }
  function note(r, st) {                                    // the notification card: what this run needs next
    if (st === "busy") return esc(r.buildMsg || "The randomizer is building this run.") + " You can play it as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "Built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.";
    if (lost(r)) return `All ${r.caught} fainted${r.place ? " by " + esc(r.place) : ""}.${r.canRestart ? " Restart begins a new attempt with a new seed." : ""}`;
    if (r.mode === "soullink") return "A SoulLink run: catches on the same route are linked with your partner's.";
    return (r.place ? `Last saved at ${esc(r.place)}. ` : "") + (r.canRestart ? "Restart keeps the settings and rolls a new seed." : "Play picks up where you saved.");
  }
  const clockNow = () => new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  const dateNow = () => new Date().toLocaleDateString([], { weekday: "long", day: "numeric", month: "long" });

  function details(r, i, n) {
    const st = runStatus(r), lead = runLead(r), a = runAlive(r);
    const chips = [chip(r, st)];
    if (a !== null && r.caught) chips.push(`<span>${a} alive</span>`, `<span>${r.caught - a} fainted</span>`);
    if (r.place && st === "live") chips.push(`<span>${esc(r.place)}</span>`);
    if (r.active) chips.push(`<span>${esc(agoText(r.active))}</span>`);
    const cap = lead ? `${lead.starter ? "Starter" : "Lead"}: ${esc(lead.name || (lead.species ? "No. " + lead.species : ""))}${lead.starter ? "" : lead.fainted ? ", fainted" : lead.level ? ", Lv " + lead.level : ""}` : "";
    const pane = tab === "info" ? infoPane(r, st) : tab === "record" ? recordPane(r) : teamPane(r, st);
    return `<section class="gd-win gd-props ${st} ${lost(r) ? "lost" : ""}">
      <header class="gd-tb"><b>Run details</b><span>Run ${i + 1} of ${n}</span></header>
      <div class="gd-hero"><div class="gd-blob">${pic(r, 128)}</div>
        <div class="gd-head"><small>${esc(r.game)} · ${mode(r)}</small><h2 title="${esc(r.name)}">${esc(r.name)}</h2>
          ${cap ? `<p>${cap}</p>` : ""}<div class="gd-chips">${chips.join("")}</div></div>
        <div class="pk-acts">${runActs(r)}</div></div>
      <div class="link-box" id="link-${esc(r.id)}" hidden></div>
      <div class="gd-seg" role="tablist">${TABS.map(([k, l]) => `<button role="tab" class="${k === tab ? "on" : ""}" aria-selected="${k === tab}" data-gdtab="${k}">${l}</button>`).join("")}</div>
      <div class="gd-pane">${pane}</div>
    </section>
    <div class="gd-widgets"><div class="gd-notif ${st}"><i>⚡</i><b>Weshonator</b><span>${note(r, st)}</span></div>
      <div class="gd-clock"><b>${esc(clockNow())}</b><span>${esc(dateNow())}</span></div></div>`;
  }
  function dock(runs, i) {
    let pick = runs.slice(0, DOCK_MAX);
    if (i >= DOCK_MAX) pick[DOCK_MAX - 1] = runs[i];        // the picked run always has its place in the dock
    return `<nav class="gd-dock" aria-label="Dock">${pick.map(r => `<button class="${r === runs[i] ? "on" : ""} ${lost(r) ? "lost" : ""}" data-gdrun="${esc(r.id)}" title="${esc(r.name)}">${pic(r, 56)}</button>`).join("")}
      <hr><button class="gd-app" data-gdnew title="New run">＋</button><button class="gd-app" data-gdgo="rooms" title="Rooms">⌂</button><button class="gd-app" data-gdgo="dex" title="Pokédex">◓</button></nav>`;
  }
  LAYOUTS.glassdesk = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length;
      const sub = [`${runs.length} ${runs.length === 1 ? "run" : "runs"}`, live ? `${live} in progress` : ""].filter(Boolean).join(" · ");
      return `<div class="gd-desk"><div class="gd-cols">
        <section class="gd-win gd-runs"><header class="gd-tb"><b>Runs</b><span>${sub}</span></header>
          <div class="gd-list">${runs.map((r, k) => row(r, k === i)).join("")}</div></section>
        <div class="gd-main">${details(runs[i], i, runs.length)}</div></div></div>
        ${dock(runs, i)}`;
    },
  };
  function redraw(focus) {
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    const w = box.querySelector(".se-warn"), top = (box.querySelector(".gd-list") || {}).scrollTop || 0;
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const list = box.querySelector(".gd-list"), sel = box.querySelector(focus);
    if (list) list.scrollTop = top;
    const on = box.querySelector(".gd-rn.on");              // picked from the dock: bring its row into the list's view
    if (list && on && (on.offsetTop < list.scrollTop || on.offsetTop + on.offsetHeight > list.scrollTop + list.clientHeight)) list.scrollTop = on.offsetTop - list.offsetTop - 4;
    if (sel) sel.focus({ preventScroll: true });
  }
  // a run in the list or the dock opens in the details window; the tabs switch its pane; the dock's apps go places
  document.addEventListener("click", (e) => {
    if (document.documentElement.dataset.theme !== "glassdesk" || !e.target.closest) return;
    const run = e.target.closest("[data-gdrun]"), tb = e.target.closest("[data-gdtab]"), go = e.target.closest("[data-gdgo]");
    if (run) { const inDock = !!run.closest(".gd-dock"); cur = run.dataset.gdrun; redraw(inDock ? ".gd-dock .on" : ".gd-rn.on"); }
    else if (tb) { tab = tb.dataset.gdtab; redraw(".gd-seg .on"); }
    else if (go) showView(go.dataset.gdgo);
    else if (e.target.closest("[data-gdnew]")) { const b = $("playNew"); if (b) { if (!b.classList.contains("open")) b.click(); b.scrollIntoView({ block: "start", behavior: "smooth" }); } }
  });
  // the clock widget keeps the time
  setInterval(() => {
    if (document.documentElement.dataset.theme !== "glassdesk") return;
    const c = document.querySelector(".gd-clock b");
    if (c) { const t = clockNow(); if (c.textContent !== t) c.textContent = t; }
  }, 15000);
})();
