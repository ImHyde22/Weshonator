// Riso zine: a two-colour risograph zine. The runs are a stapled spread – the articles on the left page,
// the picked run as the feature on the right: a big headline, its lead printed in two inks, a pull quote, the team, the facts.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  let cur = null;                                           // the featured run (its id); the first run until one is picked

  function stamp(r, st) {                                   // the status as a rubber stamp
    const l = st === "live" && lost(r);
    return `<span class="rz-stamp ${l ? "lost" : st}">${esc(l ? "All fainted" : st === "busy" ? "Randomizing…" : STATUS[st])}</span>`;
  }
  function fig(r, px) {                                     // the lead over a halftone dot: the lead, else the game's art, else a ball
    const lead = runLead(r);
    const pic = lead ? img(lead.src, px, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "rz-cover") : `<span class="pk-ball"></span>`;
    return `<div class="rz-fig"><div class="rz-dot"></div>${pic}</div>`;
  }
  function article(r, on) {
    const st = runStatus(r), a = runAlive(r);
    const bits = [mode(r), st === "busy" || st === "failed" ? "" : r.place || "", r.active ? agoText(r.active) : "never played"].filter(Boolean);
    return `<button class="rz-art ${st} ${lost(r) ? "lost" : ""} ${on ? "on" : ""}" data-rzrun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)}">
      ${stamp(r, st)}${fig(r, 96)}<b>${esc(r.name)}</b><small>${esc(bits.join(" · "))}</small>
      ${a !== null && r.caught ? `<em>${a} of ${r.caught} alive</em>` : ""}</button>`;
  }
  function team(r) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<p class="rz-cap">The team</p><div class="rz-team">${t.map(m => {
      const out = !(m.hp > 0);
      return `<span class="${out ? "pk-ko out" : ""}" title="${esc(monName(m))}${m.level ? " · Lv " + m.level : ""}${out ? " · fainted" : ""}">${img(monSprite(m.species), 64, "", monName(m))}<b>${esc(monName(m))}</b><small>${out ? "Fainted" : "Lv " + (m.level || "?")}</small></span>`;
    }).join("")}</div>`;
    if (r.rando && (r.starters || []).length && runStatus(r) !== "busy") {
      if (!pt("starters")) return `<p class="rz-cap">Starters hidden (Quick settings)</p>`;
      return `<p class="rz-cap">Starters to pick from</p><div class="rz-team">${r.starters.slice(0, 3).map(n => `<span title="${esc(n)}">${img(monSpriteByName(n), 64, "", n)}<b>${esc(n)}</b><small>Starter</small></span>`).join("")}</div>`;
    }
    return "";
  }
  function tally(r, st) {
    const a = runAlive(r);
    if (a !== null && r.caught) return `${a} of ${r.caught} alive`;
    if (st === "busy") return "On the press";
    if (st === "failed") return "Build failed";
    if (!runTeam(r).length && r.rando && (r.starters || []).length) return pt("starters") ? "Starters to pick from" : "Starters hidden";
    return r.hasSave ? "No catches yet" : "Not started";
  }
  function quote(r, st) {
    if (st === "busy") return esc(r.buildMsg || "The randomizer is building this run.") + " It can be played as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "Built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.";
    const a = runAlive(r), at = r.place ? esc(r.place) : "";
    let q = a !== null && r.caught ? (a === 0 ? `All ${r.caught} fainted${at ? " by " + at : ""}.` : `${a} of ${r.caught} still standing${at ? ", last saved at " + at : ""}.`) : at ? `Last saved at ${at}.` : "Saved, no catches yet.";
    if (r.mode === "soullink") q += " Catches on the same route are linked with your partner's.";
    else if (r.canRestart) q += " Restart keeps the settings and rolls a new seed.";
    return q;
  }
  function feature(r, i, n) {
    const st = runStatus(r), lead = runLead(r);
    const facts = [["Game", r.game], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"],
      ["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Caught", typeof r.caught === "number" ? String(r.caught) : "–"], ["Seed", r.rando && r.seed ? r.seed : "–"]];
    const cap = lead ? `${lead.starter ? "Starter" : "Lead"}: ${esc(lead.name || (lead.species ? "No. " + lead.species : ""))}${lead.starter ? "" : lead.fainted ? ", fainted" : lead.level ? ", Lv " + lead.level : ""}` : "";
    return `<section class="rz-page rz-feat ${st} ${lost(r) ? "lost" : ""}">
      <p class="rz-kick"><span>The feature</span>${stamp(r, st)}</p>
      <div class="rz-hero">${fig(r, 160)}<div class="rz-head"><h2 title="${esc(r.name)}">${esc(r.name)}</h2>
        <span class="rz-tally">${esc(tally(r, st))}</span>${cap ? `<small>${cap}</small>` : ""}</div></div>
      <p class="rz-quote">${quote(r, st)}</p>
      ${team(r)}
      <dl class="rz-facts">${facts.map(([a, b]) => `<div><dt>${a}</dt><dd title="${esc(b)}">${esc(b)}</dd></div>`).join("")}</dl>
      <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div>
      <p class="rz-folio"><span>Run ${i + 1} of ${n}</span><b>${i + 1}</b></p></section>`;
  }
  LAYOUTS.riso = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length, sl = runs.filter(r => r.mode === "soullink").length;
      const sub = [`${runs.length} ${runs.length === 1 ? "run" : "runs"}`, live ? `${live} in progress` : "", sl ? `${sl} SoulLink` : ""].filter(Boolean).join(" · ");
      return `<div class="rz-zine"><div class="rz-spread ${runs.length === 1 ? "one" : ""}">
        <section class="rz-page rz-index"><h2>Your runs<small>${sub}. Pick one to feature it.</small></h2>
          <div class="rz-arts">${runs.map((r, k) => article(r, k === i)).join("")}</div>
          <p class="rz-folio"><b>${runs.length}</b><span>Weshonator 3000 · Play</span></p></section>
        <div class="rz-gut" aria-hidden="true"></div>
        ${feature(runs[i], i, runs.length)}</div></div>`;
    },
  };
  // an article on the left page becomes the feature: draw the spread again with it picked
  document.addEventListener("click", (e) => {
    const b = e.target.closest && e.target.closest("[data-rzrun]");
    if (!b || document.documentElement.dataset.theme !== "riso") return;
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    cur = b.dataset.rzrun;
    const w = box.querySelector(".se-warn"), top = (box.querySelector(".rz-arts") || {}).scrollTop || 0;
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const arts = box.querySelector(".rz-arts"), sel = box.querySelector(".rz-art.on");
    if (arts) arts.scrollTop = top;
    if (sel) sel.focus({ preventScroll: true });
  });
})();
