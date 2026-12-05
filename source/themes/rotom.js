// Rotom tablet: a rail on the left (the Play / Rooms tabs, drawn by themes/rotom.css), roomy run cards,
// and one loud thing – the sun disc behind each run's lead Pokémon.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";

  function team(r) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return t.map(m => `<span class="rt-mon ${m.hp > 0 ? "" : "pk-ko"}" title="${esc(m.nick || "")} Lv ${m.level || "?"}${m.hp > 0 ? "" : " · fainted"}">${img(monSprite(m.species), 72)}</span>`).join("");
    if (r.rando && (r.starters || []).length && pt("starters"))
      return r.starters.slice(0, 3).map(n => `<span class="rt-mon" title="${esc(n)}">${img(monSpriteByName(n), 72, "", n)}</span>`).join("");
    return "";
  }
  function tally(r) {
    const a = runAlive(r);
    if (a !== null && r.caught) return `${a} of ${r.caught} alive`;
    if (!runTeam(r).length && (r.starters || []).length && r.rando) return pt("starters") ? "Starters to pick from" : "Starters hidden";
    return r.hasSave ? "No catches yet" : "";
  }
  function card(r, first) {
    const st = runStatus(r), lead = runLead(r);
    const disc = lead ? img(lead.src, 96, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "rt-art") : `<span class="pk-ball"></span>`;
    const facts = [["Last played", r.active ? agoText(r.active) : "Never"], ["Where", r.place || (r.hasSave ? "–" : "Not started")]];
    if (r.rando && r.seed) facts.push(["Seed", r.seed]);
    const t = team(r), ta = tally(r);
    return `<div class="rt-card ${st} ${first ? "on" : ""} ${lead && lead.fainted ? "lost" : ""}">
      <div class="rt-disc" title="${lead ? esc(lead.name) + (lead.level ? " · Lv " + lead.level : "") : ""}">${disc}</div>
      <div class="rt-info"><h3><span class="rt-name" title="${esc(r.name)}">${esc(r.name)}</span><span class="pk-chip ${st}">${esc(st === "busy" ? r.buildMsg || STATUS.busy : STATUS[st])}</span></h3>
        <p class="rt-sub">${esc(r.game)} · ${mode(r)}${r.own ? "" : " · souldew"}</p>
        <dl class="rt-facts">${facts.map(([a, b]) => `<dt>${a}</dt><dd>${esc(b)}</dd>`).join("")}</dl></div>
      ${t || ta ? `<div class="rt-row"><div class="pk-team">${t}</div><span class="rt-tally">${esc(ta)}</span></div>` : ""}
      <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div></div>`;
  }
  LAYOUTS.rotom = {
    play(runs) {
      const live = runs.filter(r => r.hasSave).length, sl = runs.filter(r => r.mode === "soullink").length;
      const last = runs[0];
      const sub = [`${runs.length} ${runs.length === 1 ? "run" : "runs"}`, live ? `${live} in progress` : "", sl ? `${sl} SoulLink` : ""].filter(Boolean).join(" · ")
        + (last && last.active ? `. Last played: ${esc(last.name)}${last.place ? " on " + esc(last.place) : ""}.` : ".");
      return `<div class="rt-hd"><div><h2>Your runs</h2><p>${sub}</p></div></div>
        <div class="rt-cards">${runs.map((r, i) => card(r, i === 0)).join("")}</div>`;
    },
  };
})();
