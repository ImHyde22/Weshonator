// Field journal: a researcher's notebook open on a desk. The left page lists the runs as handwritten entries, each with a
// taped polaroid of its lead; the right page is the picked run: its team as polaroids (fainted ones crossed out in red),
// the facts, the buttons and a sticky note.
(function () {
  const ROT = [-3, 2, -1.5, 3, -2.5, 1.5];                  // how each polaroid is tilted
  const STAMP = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  let cur = null;                                           // the run on the right page (its id); the first run until one is picked

  // a taped polaroid: a sprite (or whatever `pic` is) with an optional handwritten caption
  function pol(pic, cap, i, dead, title) {
    return `<span class="fj-pol ${dead ? "dead" : ""}" style="--fj-r:${ROT[i % 6]}deg" ${title ? `title="${esc(title)}"` : ""}>${pic}${cap ? `<i>${esc(cap)}</i>` : ""}</span>`;
  }
  const spr = (src, alt) => `<img class="pk-spr" src="${src}" width="64" height="64" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">`;
  function leadPic(r) {                                     // the lead, else the game's art, else a ball
    const lead = runLead(r);
    return lead && lead.src ? spr(lead.src, lead.name) : r.art ? runArt(r, "fj-cover") : `<span class="fj-blank"><span class="pk-ball"></span></span>`;
  }
  function tally(r, st) {
    const a = runAlive(r);
    if (st === "busy") return "being randomized…";
    if (st === "failed") return "the build failed";
    if (a !== null && r.caught) return a === 0 ? `all ${r.caught} fainted` : `${a} alive, ${r.dead || 0} lost`;
    return r.hasSave ? "no catches yet" : "not started";
  }
  function entry(r, i, on) {
    const st = runStatus(r), lead = runLead(r);
    return `<button class="fj-ent ${st} ${lost(r) ? "lost" : ""} ${on ? "on" : ""}" data-fjrun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)}">
      ${pol(leadPic(r), "", i, lead && lead.fainted)}
      <span class="fj-etx"><b>${esc(r.name)}</b><small>${esc(mode(r))} · ${esc(r.active ? agoText(r.active) : "never played")}</small><small class="fj-tally">${esc(tally(r, st))}</small></span></button>`;
  }
  function snaps(r, st) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<div class="fj-snaps">${t.map((m, k) => {
      const out = !(m.hp > 0), n = monName(m);
      return pol(spr(monSprite(m.species), n), out ? "fainted" : "Lv " + (m.level || "?"), k, out, n + (out ? " · fainted" : m.level ? " · Lv " + m.level : ""));
    }).join("")}</div>`;
    if (r.rando && (r.starters || []).length && st !== "busy") {
      if (!pt("starters")) return `<p class="fj-line">The starters are hidden (Quick settings).</p>`;
      return `<p class="fj-line">Starters to pick from:</p><div class="fj-snaps">${r.starters.slice(0, 3).map((n, k) => pol(spr(monSpriteByName(n), n), n, k, false, n)).join("")}</div>`;
    }
    return `<p class="fj-line">${st === "busy" ? "No photos yet – the run is still being built." : "No team yet."}</p>`;
  }
  function note(r, st) {                                    // the sticky note: what's up with this run, in a sentence or two
    if (st === "busy") return esc(r.buildMsg || "The randomizer is building this run.") + " It can be played as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "Built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.";
    const a = runAlive(r), at = r.place ? esc(r.place) : "";
    let q = a !== null && r.caught ? (a === 0 ? `All ${r.caught} fainted${at ? " by " + at : ""}.` : `${a} of ${r.caught} still standing${at ? ", last saved at " + at : ""}.`) : at ? `Last saved at ${at}.` : "Saved, no catches yet.";
    if (r.mode === "soullink") q += " Catches on the same route are linked with your partner's.";
    else if (r.canRestart) q += " Restart keeps the settings and rolls a new seed.";
    return q;
  }
  function detail(r, i, n) {
    const st = runStatus(r), l = st === "live" && lost(r), a = runAlive(r);
    const facts = [["Game", r.game], ["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Last played", r.active ? agoText(r.active) : "Never"],
      ["Caught", typeof r.caught === "number" && r.caught ? `${r.caught}${a !== null ? ` · ${a} alive, ${r.dead || 0} lost` : ""}` : "–"], ["Seed", r.rando && r.seed ? r.seed : "–"]];
    return `<section class="fj-detail ${st} ${l ? "lost" : ""}">
      <h2 title="${esc(r.name)}">${esc(r.name)}</h2>
      <p class="fj-sub"><span>${esc(mode(r))}${r.own ? "" : " · souldew"} · entry ${i + 1} of ${n}</span><span class="fj-stamp ${l ? "lost" : st}">${esc(l ? "All fainted" : STAMP[st])}</span></p>
      ${snaps(r, st)}
      <dl class="fj-facts">${facts.map(([k, v]) => `<dt>${k}</dt><dd title="${esc(v)}">${esc(v)}</dd>`).join("")}</dl>
      <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div>
      <p class="fj-sticky">${note(r, st)}</p></section>`;
  }
  LAYOUTS.journal = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length;
      return `<section class="fj-index"><h2>My runs<small>${runs.length} ${runs.length === 1 ? "entry" : "entries"}${live ? `, ${live} in progress` : ""}</small></h2>
          <div class="fj-ents">${runs.map((r, k) => entry(r, k, k === i)).join("")}</div></section>
        ${detail(runs[i], i, runs.length)}`;
    },
  };
  // an entry on the left page opens on the right page: draw both again with it picked
  document.addEventListener("click", (e) => {
    const b = e.target.closest && e.target.closest("[data-fjrun]");
    if (!b || document.documentElement.dataset.theme !== "journal") return;
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    cur = b.dataset.fjrun;
    const warns = Array.from(box.querySelectorAll(":scope > .se-warn")).map(w => w.outerHTML).join("");
    const top = (box.querySelector(".fj-ents") || {}).scrollTop || 0;
    box.innerHTML = warns + playRender(playOnly(PLAY.runs), PLAY.cores);
    const ents = box.querySelector(".fj-ents"), sel = box.querySelector(".fj-ent.on");
    if (ents) ents.scrollTop = top;
    if (sel) sel.focus({ preventScroll: true });
  });
})();
