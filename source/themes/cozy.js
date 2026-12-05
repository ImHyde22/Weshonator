// Cozy island: a wooden notice board on a soft sky. Every run is a pinned paper note with one leaf per Pokémon caught
// (green while it's alive); the picked note opens on the phone beside the board – its team, the facts, the buttons.
// A speech bubble with a name tag says what's up with the picked run.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const LEAVES = 8;                                         // the most leaves drawn on a note
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  let cur = null;                                           // the run open on the phone (its id); the first run until one is picked

  function leaves(r) {                                      // one leaf per Pokémon caught: green = alive, pale = lost (more than eight: the same share of eight)
    const a = runAlive(r);
    if (a === null || !r.caught) return "";
    const n = Math.min(r.caught, LEAVES), green = r.caught <= LEAVES ? a : a === 0 ? 0 : Math.max(1, Math.min(a === r.caught ? n : n - 1, Math.round(a / r.caught * n)));
    return `<span class="ci-leaves" aria-hidden="true">${Array.from({ length: n }, (_, k) => `<i class="${k < green ? "" : "x"}"></i>`).join("")}</span>`;
  }
  function tally(r, st) {
    const a = runAlive(r);
    if (a !== null && r.caught) return a === 0 ? `All ${r.caught} fainted` : `${a} of ${r.caught} alive`;
    if (st === "busy") return "Randomizing…";
    if (st === "failed") return "Build failed";
    if (!runTeam(r).length && r.rando && (r.starters || []).length) return pt("starters") ? "Starters to pick from" : "Starters hidden";
    return r.hasSave ? "No catches yet" : "Not started";
  }
  function noteTeam(r) {                                    // up to four sprites on the note: the team, else the starters, else the game
    const t = runTeam(r);
    if (t.length) return t.slice(0, 4).map(m => img(monSprite(m.species), 56, m.hp > 0 ? "" : "ko", monName(m))).join("") + (t.length > 4 ? `<em>+${t.length - 4}</em>` : "");
    if (r.rando && (r.starters || []).length && pt("starters") && runStatus(r) !== "busy") return r.starters.slice(0, 3).map(n => img(monSpriteByName(n), 56, "", n)).join("");
    return r.art ? runArt(r, "ci-art") : `<span class="pk-ball"></span>`;
  }
  function note(r, on) {
    const st = runStatus(r);
    return `<button class="ci-note ci-paper ${st} ${lost(r) ? "lost" : ""} ${on ? "on" : ""}" data-cirun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)}">
      <b>${esc(r.name)}</b><span class="ci-tm">${noteTeam(r)}</span>
      <span class="ci-lf">${leaves(r)}<span>${esc(tally(r, st))}</span></span>
      <small>${esc(mode(r))} · ${r.active ? esc(agoText(r.active)) : "never played"}</small></button>`;
  }
  function phoneTeam(r) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<p class="ci-cap">Team</p><div class="ci-team">${t.map(m => {
      const out = !(m.hp > 0), pc = m.maxHp ? Math.max(0, Math.min(100, Math.round(m.hp / m.maxHp * 100))) : out ? 0 : 100;
      return `<span class="${out ? "pk-ko" : ""}" title="${esc(monName(m))}${m.level ? " · Lv " + m.level : ""}${out ? " · fainted" : ""}">${img(monSprite(m.species), 48, "", monName(m))}
        <span class="pk-hp"><b class="${pc <= 20 ? "r" : pc <= 50 ? "y" : ""}" style="width:${pc}%"></b></span><small>${out ? "Out" : "Lv " + (m.level || "?")}</small></span>`;
    }).join("")}</div>`;
    if (r.rando && (r.starters || []).length && runStatus(r) !== "busy") {
      if (!pt("starters")) return `<p class="ci-cap">Starters hidden (Quick settings)</p>`;
      return `<p class="ci-cap">Starters to pick from</p><div class="ci-team ci-start">${r.starters.slice(0, 3).map(n => `<span title="${esc(n)}">${img(monSpriteByName(n), 56, "", n)}<small>${esc(n)}</small></span>`).join("")}</div>`;
    }
    return "";
  }
  function say(r, st) {                                     // the speech bubble: one or two plain sentences about the picked run
    if (st === "busy") return esc(r.buildMsg || "The randomizer is building this run.") + " You can play it as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "This run didn't build. ") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "This one is built and ready. Reroll gives it a new seed for as long as you haven't saved." : "Ready to play. Nothing in this game is randomized.";
    const a = runAlive(r), at = r.place ? esc(r.place) : "";
    let q = a !== null && r.caught ? (a === 0 ? `All ${r.caught} fainted${at ? " by " + at : ""}.` : `${a} of ${r.caught} are still with you${at ? ", last saved at " + at : ""}.`) : at ? `Last saved at ${at}.` : "Saved, no catches yet.";
    if (r.mode === "soullink") q += " Catches on the same route are linked with your partner's.";
    else if (r.canRestart) q += " Restart keeps the settings and rolls a new seed.";
    return q;
  }
  function phone(r, i, n) {
    const st = runStatus(r), lead = runLead(r), d = new Date();
    const pic = lead ? img(lead.src, 72, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "ci-art") : `<span class="pk-ball"></span>`;
    const facts = [["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Pokémon", tally(r, st)], ["Last played", r.active ? agoText(r.active) : "Never"]];
    if (r.rando && r.seed) facts.push(["Seed", r.seed]);
    return `<aside class="ci-phone" aria-label="${esc(r.name)}"><div class="ci-scr ci-paper ${st} ${lost(r) ? "lost" : ""}">
      <div class="ci-clock"><span>${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}</span><span>Note ${i + 1} of ${n}</span></div>
      <div class="ci-head"><div class="ci-disc">${pic}</div><div><h3 title="${esc(r.name)}">${esc(r.name)}</h3>
        <p>${esc(r.game)} · ${esc(mode(r))}${r.own ? "" : " · souldew"}</p><span class="pk-chip ${st}">${esc(st === "live" && lost(r) ? "All fainted" : STATUS[st])}</span></div></div>
      ${phoneTeam(r)}
      <dl class="ci-list">${facts.map(([a, b]) => `<div><dt>${a}</dt><dd title="${esc(b)}">${esc(b)}</dd></div>`).join("")}</dl>
      <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div></div></aside>`;
  }
  LAYOUTS.cozy = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const r = runs[i], live = runs.filter(x => x.hasSave).length;
      const sub = `${runs.length} ${runs.length === 1 ? "note" : "notes"} pinned${live ? ` · ${live} in progress` : ""}`;
      return `<div class="ci-wrap"><div class="ci-lay ${runs.length > 8 ? "many" : ""}">
        <div class="ci-left"><section class="ci-board"><h2>Run board<small>${sub}</small></h2>
          <div class="ci-notes">${runs.map((x, k) => note(x, k === i)).join("")}
            <button class="ci-note ci-add" data-ciadd title="Start a new run">＋<b>New run</b><small>Pin a new note</small></button></div></section>
          <div class="ci-say ci-paper"><span class="ci-who">Weshonator</span>${say(r, runStatus(r))}</div></div>
        ${phone(r, i, runs.length)}</div></div>`;
    },
  };
  // a note on the board opens on the phone: draw the board again with it picked
  document.addEventListener("click", (e) => {
    if (document.documentElement.dataset.theme !== "cozy" || !e.target.closest) return;
    if (e.target.closest("[data-ciadd]")) {                 // the blank note: the same as ＋ New run on top
      const nb = $("playNewBox");
      if (nb && nb.hidden && $("playNew")) $("playNew").click();
      if ($("playNew")) $("playNew").scrollIntoView({ block: "start", behavior: "smooth" });
      return;
    }
    const b = e.target.closest("[data-cirun]");
    const box = $("playRuns");
    if (!b || !box || !PLAY.runs) return;
    cur = b.dataset.cirun;
    const w = box.querySelector(".se-warn");
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const sel = box.querySelector(".ci-note.on");
    if (sel) sel.focus({ preventScroll: true });
  });
})();
