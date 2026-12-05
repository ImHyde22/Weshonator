// League board: a tournament board. The Play / Rooms tabs are the slanted header nav (themes/league.css),
// every run is a slanted slab in a table – name, where, team, a big alive tally, the actions – with a status stripe on its left.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, alt) => src ? `<img class="pk-spr" src="${src}" width="72" height="72" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";

  function team(r) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return t.map(m => `<span class="lg-mon ${m.hp > 0 ? "" : "pk-ko"}" title="${esc(m.nick || "")} Lv ${m.level || "?"}${m.hp > 0 ? "" : " · fainted"}">${img(monSprite(m.species))}</span>`).join("");
    if (r.rando && (r.starters || []).length) {
      if (!pt("starters")) return `<span class="lg-none">Starters hidden</span>`;
      return r.starters.slice(0, 3).map(n => `<span class="lg-mon" title="${esc(n)}">${img(monSpriteByName(n), n)}</span>`).join("") + `<span class="lg-none">Starters to pick from</span>`;
    }
    return `<span class="lg-none">${r.hasSave ? "No team yet" : "No team before the first save"}</span>`;
  }
  function tally(r) {
    const a = runAlive(r);
    if (a !== null && r.caught) return `<div class="lg-num">${a}<small>/${r.caught}</small></div><small>${a ? "alive" : "all fainted"}</small>`;
    return `<div class="lg-num">–</div><small>${r.hasSave ? "No catches yet" : "Not started"}</small>`;
  }
  function slab(r, first) {
    const st = runStatus(r), a = runAlive(r), lost = a === 0 && r.caught > 0;
    const status = st === "busy" ? r.buildMsg || STATUS.busy : lost ? "All fainted" : STATUS[st];
    return `<div class="lg-slab ${st} ${lost ? "lost" : ""} ${first ? "on" : ""}">
      <div class="lg-name"><h3 title="${esc(r.name)}">${esc(r.name)}</h3>
        <p><b class="lg-st">${esc(status)}</b> · ${esc(r.game)} · ${mode(r)}${r.own ? "" : " · souldew"}</p></div>
      <div class="lg-wh"><b>${esc(r.place || (r.hasSave ? "Unknown place" : "Not started"))}</b><small>${r.active ? esc(agoText(r.active)) : "Never played"}</small>${r.rando && r.seed ? `<small title="Seed ${esc(r.seed)}">Seed ${esc(r.seed)}</small>` : ""}</div>
      <div class="pk-team lg-team">${team(r)}</div>
      <div class="lg-tally">${tally(r)}</div>
      <div class="pk-acts lg-acts">${runActs(r)}</div>
      <div class="link-box" id="link-${esc(r.id)}" hidden></div></div>`;
  }
  LAYOUTS.league = {
    play(runs) {
      const live = runs.filter(r => r.hasSave).length, sl = runs.filter(r => r.mode === "soullink").length;
      const sub = [`${runs.length} ${runs.length === 1 ? "run" : "runs"}`, live ? `${live} in progress` : "", sl ? `${sl} SoulLink` : ""].filter(Boolean).join(" · ");
      return `<div class="lg-board"><div class="lg-hd"><h2>Run board</h2><p>${sub}</p></div>
        <div class="lg-colh"><span>Run</span><span>Where</span><span>Team</span><span>Alive</span><span></span></div>
        ${runs.map((r, i) => slab(r, i === 0)).join("")}</div>`;
    },
  };
})();
