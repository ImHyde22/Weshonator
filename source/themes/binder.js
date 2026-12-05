// Card binder: every run is a trading card. The picked run is the big tilted card on the playmat (its name, how many are
// alive, the lead in the art window, the team as its "moves"), its actions under it; the other runs fill the binder page
// as smaller cards, then a dashed slot for a new run; the pockets no card lies in stay empty.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  let cur = null;                                           // the picked run (its id); the first run until one is picked

  // the card's colour: green in progress, blue not started, amber SoulLink, red all fainted / failed, grey while it builds
  const kind = (r, st) => st === "failed" || lost(r) ? "lost" : st === "busy" ? "busy" : st === "new" ? "new" : r.mode === "soullink" ? "link" : "live";
  const label = (r, st) => st === "live" && lost(r) ? "All fainted" : STATUS[st];
  function count(r) {                                       // top right of the card: alive / caught
    const a = runAlive(r);
    return a !== null && r.caught ? `<span class="cb-hp" title="${a} of ${r.caught} alive">${a}/${r.caught}<small>alive</small></span>` : `<span class="cb-hp none" title="No catches yet">–</span>`;
  }
  function art(r, px) {                                     // the art window: the lead, else the game's art, else a ball
    const lead = runLead(r);
    const pic = lead ? img(lead.src, px, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "cb-cover") : `<span class="pk-ball"></span>`;
    return `<div class="cb-art">${pic}</div>`;
  }
  function small(r, on) {
    const st = runStatus(r);
    return `<button class="cb-card cb-sm ${kind(r, st)} ${on ? "on" : ""}" data-cbrun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)}"><span class="cb-in">
      <span class="cb-nm"><b>${esc(r.name)}</b>${count(r)}</span>${art(r, 96)}
      <span class="cb-foot"><span>${esc(mode(r))}</span><span>${esc(label(r, st))}</span></span></span></button>`;
  }
  function moves(r, st) {                                   // the big card's lines: the team, else the starters, else what happens next
    const t = runTeam(r).slice(0, 6);
    if (t.length) return t.map(m => { const out = !(m.hp > 0);
      return `<div class="${out ? "out" : ""}"><span>${esc(monName(m))}</span><b>${out ? "Fainted" : "Lv " + (m.level || "?")}</b></div>`; }).join("");
    if (st === "busy") return `<p>${esc(r.buildMsg || "The randomizer is building this run.")} It can be played as soon as it's done.</p>`;
    if (st === "failed") return `<p>${r.buildMsg ? esc(r.buildMsg) + " " : ""}Reroll builds it again with a new seed.</p>`;
    if (r.rando && (r.starters || []).length) {
      if (!pt("starters")) return `<p>Starters hidden (Quick settings).</p>`;
      return r.starters.slice(0, 3).map(n => `<div><span>${esc(n)}</span><b>Starter</b></div>`).join("");
    }
    return `<p>${r.hasSave ? "Saved, no catches yet." : r.rando ? "Built and ready to play." : "Ready to play. Nothing in this game is randomized."}</p>`;
  }
  function big(r) {
    const st = runStatus(r), lead = runLead(r);
    const cap = lead ? `${lead.starter ? "Starter" : "Lead"}: ${esc(lead.name || (lead.species ? "No. " + lead.species : ""))}${lead.starter ? "" : lead.fainted ? ", fainted" : lead.level ? ", Lv " + lead.level : ""}` : "";
    const facts = [["Game", r.game], ["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Last played", r.active ? agoText(r.active) : "Never"]];
    if (r.rando && r.seed) facts.push(["Seed", r.seed]);
    return `<div class="cb-big"><div class="cb-card cb-lg ${kind(r, st)}"><div class="cb-in">
        <div class="cb-nm"><b title="${esc(r.name)}">${esc(r.name)}</b>${count(r)}</div>${art(r, 160)}
        ${cap ? `<p class="cb-cap">${cap}</p>` : ""}
        <div class="cb-moves">${moves(r, st)}</div>
        <div class="cb-foot"><span>${esc(mode(r))}${r.own ? "" : " · souldew"}</span><span>${esc(label(r, st))}</span></div></div></div>
      <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div>
      <dl class="cb-note">${facts.map(([a, b]) => `<div><dt>${a}</dt><dd title="${esc(b)}">${esc(b)}</dd></div>`).join("")}</dl></div>`;
  }
  LAYOUTS.binder = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length, sl = runs.filter(r => r.mode === "soullink").length;
      const sub = [`${runs.length} ${runs.length === 1 ? "run" : "runs"}`, live ? `${live} in progress` : "", sl ? `${sl} SoulLink` : ""].filter(Boolean).join(" · ");
      // the pockets behind the cards: wherever no card lies, the page shows an empty dashed pocket
      const pockets = Array.from({ length: Math.max(12, Math.ceil((runs.length + 1) / 4) * 4 + 8) }, () => `<i></i>`).join("");
      return `<div class="cb-play"><div class="cb-head"><h2>My binder</h2><p>${sub}. Pick a card to put it on the mat.</p></div>
        <div class="cb-lay">${big(runs[i])}
          <div class="cb-binder"><div class="cb-pages"><div class="cb-sheet"><div class="cb-pockets" aria-hidden="true">${pockets}</div>${runs.map((r, k) => small(r, k === i)).join("")}
            <button class="cb-slot" data-cbnew="1" title="Pick a game and what to randomize"><b>＋ New run</b><small>Pick a game</small></button></div></div></div></div></div>`;
    },
  };
  document.addEventListener("click", (e) => {
    if (document.documentElement.dataset.theme !== "binder" || !e.target.closest) return;
    if (e.target.closest("[data-cbnew]")) {                 // the dashed slot is the New run tile
      const b = $("playNew");
      if (b) { b.click(); b.scrollIntoView({ block: "nearest", behavior: "smooth" }); }
      return;
    }
    const b = e.target.closest("[data-cbrun]");             // a binder card goes on the mat: draw the page again with it picked
    if (!b) return;
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    cur = b.dataset.cbrun;
    const w = box.querySelector(".se-warn"), top = (box.querySelector(".cb-pages") || {}).scrollTop || 0;
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const pages = box.querySelector(".cb-pages"), sel = box.querySelector(".cb-sm.on");
    if (pages) pages.scrollTop = top;
    if (sel) sel.focus({ preventScroll: true });
  });
})();
