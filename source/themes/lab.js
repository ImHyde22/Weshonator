// Pokédex lab: a research terminal. The runs are a file list on the left; the chosen run opens as one big entry –
// its lead under a gridded lens with corner brackets, the facts as a data sheet, the team in six slots.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const pad = (n) => String(n).padStart(2, "0");
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  let cur = null;                                           // the run that is open (its id); the first run until one is picked

  function pic(r, px) {                                     // the small picture in the list: the lead, else the game's art, else a ball
    const lead = runLead(r);
    if (lead) return img(lead.src, px, lead.fainted ? "ko" : "", lead.name);
    return r.art ? runArt(r, "lb-art") : `<span class="pk-ball"></span>`;
  }
  function count(r) {
    const a = runAlive(r);
    return a !== null && r.caught ? `${a}/${r.caught}` : "–";
  }
  function row(r, i, on) {
    const st = runStatus(r);
    const when = st === "busy" ? STATUS.busy : st === "failed" ? STATUS.failed : r.active ? agoText(r.active) : "not started";
    return `<button class="lb-row ${st} ${on ? "on" : ""}" data-lbrun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)}">
      <span class="lb-pic">${pic(r, 48)}</span><b>${esc(r.name)}</b><em title="Alive / caught">${count(r)}</em>
      <small><i>${pad(i + 1)}</i>${mode(r)} · ${esc(when)}</small></button>`;
  }
  function slots(r) {
    const t = runTeam(r).slice(0, 6);
    let cells = [], cap = "Team";
    if (t.length) cells = t.map(m => {
      const out = !(m.hp > 0), pct = m.maxHp > 0 ? Math.max(0, Math.min(100, Math.round(m.hp / m.maxHp * 100))) : null;
      return `<div class="lb-slot ${out ? "pk-ko" : ""}" title="${esc(monName(m))}${m.level ? " · Lv " + m.level : ""}${out ? " · fainted" : ""}">${img(monSprite(m.species), 48, "", monName(m))}
        <b>${esc(monName(m))}</b><small>${out ? "Fainted" : "Lv " + (m.level || "?")}</small>
        ${pct === null || out ? "" : `<span class="pk-hp"><b class="${pct <= 20 ? "r" : pct <= 50 ? "y" : ""}" style="width:${pct}%"></b></span>`}</div>`;
    });
    else if (r.rando && (r.starters || []).length && runStatus(r) !== "busy") {
      cap = "Starters to pick from";
      if (pt("starters")) cells = r.starters.slice(0, 3).map(n => `<div class="lb-slot" title="${esc(n)}">${img(monSpriteByName(n), 48, "", n)}<b>${esc(n)}</b><small>Starter</small></div>`);
      else cap = "Starters hidden (Quick settings)";
    }
    while (t.length && cells.length < 6) cells.push(`<div class="lb-slot empty"><small>Empty</small></div>`);
    return `<div class="lb-sub"><span>${cap}</span><span>${t.length ? t.length + " of 6 slots" : ""}</span></div><div class="lb-team">${cells.join("")}</div>`;
  }
  function note(r, st) {
    if (st === "busy") return "The randomizer is building this run. It can be played as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "Built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.";
    if (r.mode === "soullink") return "A SoulLink run: catches on the same route are linked with your partner's.";
    return r.canRestart ? "Restart begins a new attempt with the same settings and a new seed." : "";
  }
  function entry(r, i, n) {
    const st = runStatus(r), lead = runLead(r), alive = runAlive(r);
    const lens = lead ? img(lead.src, 192, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "lb-art") : `<span class="pk-ball"></span>`;
    const read = lead ? `${lead.starter ? "Starter" : "Lead"} <b>${esc(lead.name || (lead.species ? "No. " + lead.species : ""))}</b>${lead.starter ? "" : lead.fainted ? " · fainted" : lead.level ? " · Lv " + lead.level : ""}` : st === "new" ? "No specimen yet" : "No team on file";
    const facts = [["Game", r.game], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"],
      ["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Caught", typeof r.caught === "number" ? String(r.caught) : "–"],
      ["Alive", alive !== null && r.caught ? `${alive} of ${r.caught}` : "–"]];
    facts.push(["Seed", r.rando && r.seed ? r.seed : "–"]);
    const nt = note(r, st);
    return `<section class="lb-entry ${st}">
      <div class="lb-lcol"><div class="lb-lens ${lead && lead.fainted ? "lost" : ""}"><span class="lb-k"></span><span class="lb-k"></span><span class="lb-k"></span><span class="lb-k"></span>
        <span class="lb-no">File ${pad(i + 1)} / ${pad(n)}</span>${lens}<span class="lb-rd">${read}</span></div></div>
      <div class="lb-data"><div><h2 title="${esc(r.name)}">${esc(r.name)}</h2>
          <div class="lb-hl"><span class="pk-chip ${st}">${esc(st === "busy" ? r.buildMsg || STATUS.busy : STATUS[st])}</span><span>${esc(r.game)} · ${mode(r)}</span></div></div>
        <dl class="lb-sheet">${facts.map(([a, b], k) => `<div class="${k ? "" : "wide"}"><dt>${a}</dt><dd title="${esc(b)}">${esc(b)}</dd></div>`).join("")}</dl>
        ${slots(r)}
        <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div>
        ${nt ? `<p class="lb-note">${nt}</p>` : ""}</div></section>`;
  }
  LAYOUTS.lab = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length;
      return `<div class="lb-dex"><aside class="lb-list"><div class="lb-cap"><span>Runs</span><span>${runs.length} on file${live ? " · " + live + " in progress" : ""}</span></div>
          <div class="lb-rows">${runs.map((r, k) => row(r, k, k === i)).join("")}</div></aside>
        ${entry(runs[i], i, runs.length)}</div>`;
    },
  };
  // a row in the list opens that run: draw the list again with it selected
  document.addEventListener("click", (e) => {
    const b = e.target.closest && e.target.closest("[data-lbrun]");
    if (!b || document.documentElement.dataset.theme !== "lab") return;
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    cur = b.dataset.lbrun;
    const w = box.querySelector(".se-warn"), top = (box.querySelector(".lb-rows") || {}).scrollTop || 0;
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const rows = box.querySelector(".lb-rows"), sel = box.querySelector(".lb-row.on");
    if (rows) rows.scrollTop = top;
    if (sel) sel.focus({ preventScroll: true });
  });
})();
