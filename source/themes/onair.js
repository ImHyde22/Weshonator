// On Air: a TV control room. Every run is a camera feed on the wall; the chosen run is on the big program monitor with a
// lower third (name, place, alive tally), its line-up below, and a news ticker along the bottom of the run area.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  let cur = null;                                           // the run on the program monitor (its id); the first run until one is picked

  function pic(r, px) {                                     // what a monitor shows: the lead, else the game's art, else a ball
    const lead = runLead(r);
    if (lead) return img(lead.src, px, lead.fainted ? "ko" : "", lead.name);
    return r.art ? runArt(r, "oa-art") : `<span class="pk-ball"></span>`;
  }
  function tally(r) {
    const a = runAlive(r);
    if (a !== null && r.caught) return `${a} of ${r.caught} alive`;
    if (!runTeam(r).length && (r.starters || []).length && r.rando) return pt("starters") ? "Starters to pick from" : "Starters hidden";
    return r.hasSave ? "No catches yet" : "";
  }
  const when = (r) => r.active ? agoText(r.active) : "Never played";
  function feed(r, i, on) {
    const st = runStatus(r);
    return `<button class="oa-mon oa-feed ${st} ${on ? "on" : ""}" data-oarun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)} · ${esc(STATUS[st])}">
      <span class="oa-tag">${on ? "On program" : "Cam " + (i + 1)}</span><i class="oa-lamp" aria-hidden="true"></i>
      <span class="oa-scene">${pic(r, 64)}</span>
      <span class="oa-cap"><b>${esc(r.name)}</b><small>${esc(st === "live" || st === "new" ? when(r) : STATUS[st])}</small></span></button>`;
  }
  function lineup(r) {
    const t = runTeam(r).slice(0, 6);
    let cells = [], cap = "Line-up", right = tally(r);
    if (t.length) cells = t.map(m => {
      const out = !(m.hp > 0), pct = m.maxHp > 0 ? Math.max(0, Math.min(100, Math.round(m.hp / m.maxHp * 100))) : null;
      return `<div class="oa-slot ${out ? "pk-ko" : ""}" title="${esc(monName(m))}${m.level ? " · Lv " + m.level : ""}${out ? " · fainted" : ""}">${img(monSprite(m.species), 64, "", monName(m))}
        <b>${esc(monName(m))}</b><small>${out ? "Fainted" : "Lv " + (m.level || "?")}</small>
        ${pct === null || out ? "" : `<span class="pk-hp"><b class="${pct <= 20 ? "r" : pct <= 50 ? "y" : ""}" style="width:${pct}%"></b></span>`}</div>`;
    });
    else if (r.rando && (r.starters || []).length && runStatus(r) !== "busy") {
      cap = "Starters"; right = pt("starters") ? "Pick one in the game" : "Hidden (Quick settings)";
      if (pt("starters")) cells = r.starters.slice(0, 3).map(n => `<div class="oa-slot oa-st" title="${esc(n)}">${img(monSpriteByName(n), 64, "", n)}<b>${esc(n)}</b><small>Starter</small></div>`);
    }
    if (!cells.length) return "";
    return `<div class="oa-sub"><span>${cap}</span><span>${esc(right)}</span></div><div class="oa-team">${cells.join("")}</div>`;
  }
  function note(r, st) {
    if (st === "busy") return "The randomizer is building this run. It can be played as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "Built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.";
    return "";
  }
  function program(r, i) {
    const st = runStatus(r), lead = runLead(r);
    const l3 = [r.place || (r.hasSave ? "" : "Not started"), tally(r), when(r)].filter(Boolean).join(" · ");
    const facts = [["Game", r.game], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"]];
    if (typeof r.caught === "number" && r.hasSave) facts.push(["Caught", String(r.caught)]);
    if (r.rando && r.seed) facts.push(["Seed", r.seed]);
    const nt = note(r, st);
    return `<section class="oa-pgm ${st}">
      <div class="oa-mon oa-big ${st} ${lead && lead.fainted ? "lost" : ""}"><span class="oa-tag">Program · cam ${i + 1}</span>
        <span class="oa-tc ${st}">${esc(st === "busy" ? r.buildMsg || STATUS.busy : STATUS[st])}</span>
        <div class="oa-scene" title="${lead ? esc(lead.name) + (lead.level ? " · Lv " + lead.level : "") : ""}">${pic(r, 192)}</div><i class="oa-safe"></i>
        <div class="oa-l3"><b title="${esc(r.name)}">${esc(r.name)}</b><span>${esc(l3)}</span></div></div>
      <div class="oa-under"><div class="pk-acts">${runActs(r)}</div>
        <dl class="oa-facts">${facts.map(([a, b]) => `<div><dt>${a}</dt><dd title="${esc(b)}">${esc(b)}</dd></div>`).join("")}</dl></div>
      <div class="link-box" id="link-${esc(r.id)}" hidden></div>
      ${nt ? `<p class="oa-note">${nt}</p>` : ""}
      ${lineup(r)}</section>`;
  }
  function ticker(runs) {
    const items = runs.slice(0, 12).map(r => {
      const st = runStatus(r);
      if (st === "busy") return `${r.name} is being randomized`;
      if (st === "failed") return `${r.name} failed to build`;
      if (st === "new") return `${r.name} is ready to start`;
      const a = runAlive(r);
      return `${r.name}${r.place ? " on " + r.place : ""}${a !== null && r.caught ? ", " + a + " of " + r.caught + " alive" : ""}${r.active ? ", " + agoText(r.active) : ""}`;
    });
    const line = items.map(t => `<span>${esc(t)}</span>`).join("");
    return `<div class="oa-tick"><b>Live</b><div class="oa-roll" style="--oa-n:${items.length}"><p>${line}</p><p aria-hidden="true">${line}</p></div></div>`;
  }
  LAYOUTS.onair = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length;
      return `<div class="oa-room"><div class="oa-desk">${program(runs[i], i)}
          <aside class="oa-side"><h3 class="oa-sub"><span>Feeds</span><span>${runs.length} ${runs.length === 1 ? "run" : "runs"}${live ? " · " + live + " in progress" : ""}</span></h3>
            <div class="oa-wall">${runs.map((r, k) => feed(r, k, k === i)).join("")}</div></aside></div>
        ${ticker(runs)}</div>`;
    },
  };
  // a feed on the wall goes to the program monitor: draw the run area again with it chosen
  document.addEventListener("click", (e) => {
    const b = e.target.closest && e.target.closest("[data-oarun]");
    if (!b || document.documentElement.dataset.theme !== "onair") return;
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    cur = b.dataset.oarun;
    const w = box.querySelector(".se-warn"), top = (box.querySelector(".oa-wall") || {}).scrollTop || 0;
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const wall = box.querySelector(".oa-wall"), sel = box.querySelector(".oa-feed.on");
    if (wall) wall.scrollTop = top;
    if (sel) sel.focus({ preventScroll: true });
  });
})();
