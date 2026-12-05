// Y2K gel: an early-2000s glossy desktop. The runs are icons on the wallpaper; the picked one opens in a pinstriped
// "Properties" window with Info / Team / Record tabs, and a yellow help bubble sums the desktop up.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const TABS = [["info", "Info"], ["team", "Team"], ["record", "Record"]];
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  let cur = null, tab = "info";                             // the open run (its id; the first run until one is picked) and its tab

  function pic(r, px) {                                     // the lead, else the game's art, else a ball
    const lead = runLead(r);
    return lead ? img(lead.src, px, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "yk-art") : `<span class="pk-ball"></span>`;
  }
  function icon(r, on) {
    const st = runStatus(r), l = st === "live" && lost(r);
    return `<button class="yk-ico ${st} ${l ? "lost" : ""} ${on ? "on" : ""}" data-ykrun="${esc(r.id)}" ${on ? `aria-current="true"` : ""}
      title="${esc(r.name)} · ${esc(l ? "All fainted" : STATUS[st])}${st === "busy" || st === "failed" ? "" : " · double-click to play"}">
      <span class="yk-pic">${pic(r, 64)}<i class="yk-led"></i></span><span class="yk-lab">${esc(r.name)}</span></button>`;
  }
  function tally(r, st) {
    const a = runAlive(r);
    if (a !== null && r.caught) return `${a} of ${r.caught} alive`;
    if (st === "busy") return "Being built";
    if (st === "failed") return "Build failed";
    if (!runTeam(r).length && r.rando && (r.starters || []).length) return pt("starters") ? "Starters to pick from" : "Starters hidden";
    return r.hasSave ? "No catches yet" : "Not started";
  }
  function note(r, st) {                                    // one plain sentence about where the run stands
    if (st === "busy") return esc(r.buildMsg || "The randomizer is building this run.") + " It can be played as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "Built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.";
    if (r.mode === "soullink") return "Catches on the same route are linked with your partner's.";
    return r.canRestart ? "Restart keeps the settings and rolls a new seed." : "Saved by the game, like on a real console.";
  }
  const dl = (rows) => `<dl class="yk-dl">${rows.map(([a, b]) => `<dt>${a}</dt><dd title="${esc(b)}">${esc(b)}</dd>`).join("")}</dl>`;
  function paneInfo(r, st) {
    return dl([["Game", r.game], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"],
      ["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Seed", r.rando && r.seed ? r.seed : "–"], ["Status", lost(r) ? "All fainted" : STATUS[st]]]);
  }
  function paneTeam(r, st) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<div class="yk-lv"><div class="yk-lh"><span>Pokémon</span><span>Level</span><span>HP</span></div>${t.map(m => {
      const out = !(m.hp > 0), p = m.maxHp > 0 ? Math.max(0, Math.min(1, m.hp / m.maxHp)) : out ? 0 : 1;
      return `<div class="yk-lr ${out ? "pk-ko out" : ""}"><span class="yk-mon">${img(monSprite(m.species), 40, "", monName(m))}<b>${esc(monName(m))}</b></span><span>${m.level || "?"}</span>
        <span>${out ? `<em>Fainted</em>` : `<span class="pk-hp" title="${m.maxHp > 0 ? m.hp + " / " + m.maxHp + " HP" : ""}"><b class="${p <= .2 ? "r" : p <= .5 ? "y" : ""}" style="width:${Math.round(p * 100)}%"></b></span>`}</span></div>`;
    }).join("")}</div>`;
    if (r.rando && (r.starters || []).length && st !== "busy") {
      if (!pt("starters")) return `<p class="yk-none">The starters are hidden. Quick settings can show them.</p>`;
      return `<div class="yk-lv"><div class="yk-lh"><span>Starters to pick from</span><span></span><span></span></div>${r.starters.slice(0, 3).map(n =>
        `<div class="yk-lr"><span class="yk-mon">${img(monSpriteByName(n), 40, "", n)}<b>${esc(n)}</b></span><span></span><span></span></div>`).join("")}</div>`;
    }
    return `<p class="yk-none">${st === "busy" ? "The team shows up once the run is built and played." : "No Pokémon yet. The team shows up after the first save."}</p>`;
  }
  function paneRecord(r, st) {
    const a = runAlive(r), has = a !== null && r.caught > 0;
    return dl([["Caught", typeof r.caught === "number" ? String(r.caught) : "–"], ["Alive", has ? String(a) : "–"], ["Fainted", has ? String(r.dead || 0) : "–"]])
      + (has ? `<div class="yk-meter ${a === 0 ? "lost" : ""}" title="${a} of ${r.caught} alive"><b style="width:${Math.round(a / r.caught * 100)}%"></b></div>` : "")
      + `<p class="yk-say">${note(r, st)}</p>`;
  }
  function props(r) {
    const st = runStatus(r), l = st === "live" && lost(r), lead = runLead(r);
    const sub = lead ? `${lead.starter ? "Starter" : "Lead"}: ${lead.name || (lead.species ? "No. " + lead.species : "")}${lead.starter ? "" : lead.fainted ? ", fainted" : lead.level ? ", Lv " + lead.level : ""}` : tally(r, st);
    const pane = tab === "team" ? paneTeam(r, st) : tab === "record" ? paneRecord(r, st) : paneInfo(r, st);
    return `<section class="yk-win yk-props ${st} ${l ? "lost" : ""}">
      <div class="yk-tb"><span title="${esc(r.name)}">${esc(r.name)} – Properties</span><i class="yk-orb" aria-hidden="true"></i><i class="yk-orb" aria-hidden="true"></i></div>
      <div class="yk-bd"><div class="yk-hdr"><span class="yk-pic">${pic(r, 80)}</span>
          <div><h2 title="${esc(r.name)}">${esc(r.name)}</h2><p>${esc(r.game)} · ${esc(mode(r))}</p><p>${esc(sub)}</p></div>
          <span class="pk-chip ${l ? "failed" : st}">${esc(l ? "All fainted" : st === "busy" ? r.buildMsg || STATUS.busy : STATUS[st])}</span></div>
        <div class="yk-tabs" role="tablist">${TABS.map(([k, t]) => `<button role="tab" class="${k === tab ? "on" : ""}" aria-selected="${k === tab}" data-yktab="${k}">${t}</button>`).join("")}</div>
        <div class="yk-pane" role="tabpanel">${pane}</div>
        <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div></div></section>`;
  }
  LAYOUTS.gel = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const n = runs.length, live = runs.filter(r => r.hasSave).length, sl = runs.filter(r => r.mode === "soullink").length, last = runs[0];
      const sum = [`${n} ${n === 1 ? "run" : "runs"}`, live ? `${live} in progress` : "", sl ? `${sl} SoulLink` : ""].filter(Boolean).join(" · ");
      const tip = (last && last.active ? `Last played: ${esc(last.name)}${last.place ? " on " + esc(last.place) : ""}. ` : "")
        + (n > 1 ? "Click an icon to open its properties, double-click to play." : "Double-click the icon to play.");
      return `<div class="yk-desk yk-c${n <= 6 ? 1 : n <= 14 ? 2 : n <= 24 ? 3 : 4}">
        <div class="yk-icons" aria-label="Your runs">${runs.map((r, k) => icon(r, k === i)).join("")}</div>
        ${props(runs[i])}
        <p class="yk-bubble"><b>${sum}</b>${tip}</p></div>`;
    },
  };
  function redraw(focus) {
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    const w = box.querySelector(".se-warn");
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const el = box.querySelector(focus);
    if (el) el.focus({ preventScroll: true });
  }
  // an icon opens its run in the Properties window (a double-click plays it); the tabs switch the pane
  document.addEventListener("click", (e) => {
    if (document.documentElement.dataset.theme !== "gel" || !e.target.closest) return;
    const t = e.target.closest("[data-yktab]"), b = e.target.closest("[data-ykrun]");
    if (t) { if (tab !== t.dataset.yktab) { tab = t.dataset.yktab; redraw(".yk-tabs .on"); } return; }
    if (!b) return;
    if (!b.classList.contains("on")) { cur = b.dataset.ykrun; redraw(".yk-ico.on"); }
    if (e.detail === 2) {
      const go = [...document.querySelectorAll("#playRuns .yk-props [data-playrun]")].find(x => x.dataset.playrun === b.dataset.ykrun);
      if (go && !go.disabled) go.click();
    }
  });
})();
