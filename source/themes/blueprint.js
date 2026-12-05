// Blueprint: a technical drawing. Every run is a lettered part (A, B, C…) with a crosshair ring around its lead and
// handwritten callouts; the chosen part is drawn again as a magnified detail view (team, facts, actions); the sheet ends
// in a title block.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const letter = (i) => { let s = ""; for (i++; i > 0; i = Math.floor((i - 1) / 26)) s = String.fromCharCode(65 + (i - 1) % 26) + s; return s; };   // A … Z, AA, AB …
  let cur = null;                                           // the run drawn as the detail view (its id); the first run until one is picked

  function ring(r, px) {                                    // the crosshair ring: the lead, else the game's art, else a ball
    const lead = runLead(r);
    const pic = lead ? img(lead.src, px, lead.fainted ? "ko" : "", lead.name) : r.art ? runArt(r, "bp-art") : `<span class="pk-ball"></span>`;
    return `<span class="bp-ring ${lead ? "" : "nolead"}">${pic}</span>`;
  }
  function leadNote(r, st) {                                // the handwritten line next to the ring
    const lead = runLead(r);
    if (lead) return `${lead.starter ? "starter" : "lead"}: ${lead.name || "No. " + lead.species}${lead.starter ? "" : lead.fainted ? ", fainted" : lead.level ? ", Lv " + lead.level : ""}`;
    return st === "busy" ? "being built" : st === "failed" ? "build failed" : st === "new" ? "not started yet" : "no team on file";
  }
  function tally(r, st) {
    const a = runAlive(r);
    if (a !== null && r.caught) return `${a} of ${r.caught} alive`;
    if (st === "busy") return "randomizing";
    if (st === "failed") return "build failed";
    if (!runTeam(r).length && (r.starters || []).length && r.rando) return pt("starters") ? "starters to pick from" : "starters hidden";
    return r.hasSave ? "no catches yet" : "not started";
  }
  function minis(r) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return t.map(m => `<span class="${m.hp > 0 ? "" : "pk-ko"}">${img(monSprite(m.species), 40, "", monName(m))}</span>`).join("");
    if (r.rando && (r.starters || []).length && pt("starters") && runStatus(r) !== "busy")
      return r.starters.slice(0, 3).map(n => `<span>${img(monSpriteByName(n), 40, "", n)}</span>`).join("");
    return "";
  }
  function part(r, i, on) {
    const st = runStatus(r), lead = runLead(r), t = minis(r);
    const sub = [mode(r), r.place || "", r.active ? agoText(r.active) : ""].filter(Boolean).join(" · ");
    return `<button class="bp-part ${st} ${on ? "on" : ""} ${lead && lead.fainted ? "lost" : ""}" data-bprun="${esc(r.id)}" ${on ? `aria-current="true"` : ""} title="${esc(r.name)}">
      <span class="bp-id">${letter(i)}</span>${ring(r, 72)}
      <span class="bp-txt"><span class="bp-note">${esc(leadNote(r, st))}</span><b>${esc(r.name)}</b><small>${esc(sub)}</small></span>
      <span class="bp-dimn"><span>${esc(tally(r, st))}</span></span>
      ${t ? `<span class="pk-team bp-minis">${t}</span>` : ""}</button>`;
  }
  function team(r) {                                        // the detail's parts table: one row per team member
    const t = runTeam(r).slice(0, 6);
    let rows = [], cap = "Team", right = "";
    if (t.length) {
      right = `${t.length} of 6 slots`;
      rows = t.map((m, k) => {
        const out = !(m.hp > 0), pct = m.maxHp > 0 ? Math.max(0, Math.min(100, Math.round(m.hp / m.maxHp * 100))) : null;
        return `<tr class="${out ? "pk-ko" : ""}"><td>${k + 1}</td><td>${img(monSprite(m.species), 40, "", monName(m))}<b>${esc(monName(m))}</b></td>
          <td>${out ? `<span class="bp-note bad">fainted</span>` : "Lv " + (m.level || "?")}</td>
          <td>${pct === null || out ? "" : `<span class="pk-hp" title="${m.hp} / ${m.maxHp} HP"><b class="${pct <= 20 ? "r" : pct <= 50 ? "y" : ""}" style="width:${pct}%"></b></span>`}</td></tr>`;
      });
    } else if (r.rando && (r.starters || []).length && runStatus(r) !== "busy") {
      cap = "Starters to pick from";
      if (pt("starters")) rows = r.starters.slice(0, 3).map((n, k) => `<tr><td>${k + 1}</td><td>${img(monSpriteByName(n), 40, "", n)}<b>${esc(n)}</b></td><td>Starter</td><td></td></tr>`);
      else cap = "Starters hidden (Quick settings)";
    }
    if (!rows.length && cap === "Team") return "";
    return `<div class="bp-cap"><span>${cap}</span><span>${right}</span></div>${rows.length ? `<table class="bp-bom bp-teamt"><tbody>${rows.join("")}</tbody></table>` : ""}`;
  }
  function note(r, st) {
    if (st === "busy") return "note: the randomizer is building this run. It can be played as soon as it's done.";
    if (st === "failed") return "note: " + (r.buildMsg ? r.buildMsg + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new") return r.rando ? "note: built and ready. Reroll gives it a new seed for as long as you haven't saved." : "note: ready to play. Nothing in this game is randomized.";
    if (r.mode === "soullink") return "note: a SoulLink run. Catches on the same route are linked with your partner's.";
    return r.canRestart ? "note: Restart begins a new attempt with the same settings and a new seed." : "";
  }
  function detail(r, i) {
    const st = runStatus(r), lead = runLead(r), alive = runAlive(r);
    const c1 = lead ? `${lead.name || "No. " + lead.species}${lead.starter ? ", starter" : lead.fainted ? ", fainted" : lead.level ? ", Lv " + lead.level : ""}` : leadNote(r, st);
    const facts = [["Game", r.game], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"],
      ["Where", r.place || (r.hasSave ? "–" : "Not started")], ["Caught", typeof r.caught === "number" ? String(r.caught) : "–"],
      ["Alive", alive !== null && r.caught ? `${alive} of ${r.caught}` : "–"], ["Seed", r.rando && r.seed ? r.seed : "–"]];
    const nt = note(r, st);
    return `<aside class="bp-detail ${st} ${lead && lead.fainted ? "lost" : ""}">
      <h3><span>Detail ${letter(i)}</span><small>scale 2 : 1</small></h3>
      <div class="bp-big"><span class="bp-call c1">${esc(c1)}</span>${ring(r, 192)}<span class="bp-call c2">${esc(tally(r, st))}</span></div>
      <div class="bp-name"><h2 title="${esc(r.name)}">${esc(r.name)}</h2><span class="pk-chip ${st}">${esc(st === "busy" ? r.buildMsg || STATUS.busy : STATUS[st])}</span></div>
      <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div>
      <table class="bp-bom"><tbody>${facts.map(([a, b]) => `<tr><th>${a}</th><td title="${esc(b)}">${esc(b)}</td></tr>`).join("")}</tbody></table>
      ${team(r)}
      ${nt ? `<p class="bp-note">${esc(nt)}</p>` : ""}</aside>`;
  }
  LAYOUTS.blueprint = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length, sl = runs.filter(r => r.mode === "soullink").length, last = runs[0];
      const foot = last && last.active ? `note: last played ${last.name}${last.place ? ", " + last.place : ""}, ${agoText(last.active)}. Pick a part to see its detail.`
        : "note: pick a part to see its detail.";
      const tb = [["Title", "Your runs"], ["Parts", `${runs.length} · A${runs.length > 1 ? "–" + letter(runs.length - 1) : ""}`], ["In progress", String(live)], ["SoulLink", String(sl)], ["Scale", "1 : 1"], ["Sheet", "1 of 2"]];
      return `<div class="bp-draw"><div class="bp-main">
          <div class="bp-parts">${runs.map((r, k) => part(r, k, k === i)).join("")}</div>
          ${detail(runs[i], i)}</div>
        <footer class="bp-foot"><p class="bp-note">${esc(foot)}</p>
          <div class="bp-tb">${tb.map(([a, b]) => `<div><small>${a}</small><b>${esc(b)}</b></div>`).join("")}</div></footer></div>`;
    },
  };
  // a part opens as the detail view: draw the sheet again with it chosen
  document.addEventListener("click", (e) => {
    const b = e.target.closest && e.target.closest("[data-bprun]");
    if (!b || document.documentElement.dataset.theme !== "blueprint") return;
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    cur = b.dataset.bprun;
    const w = box.querySelector(".se-warn");
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const sel = box.querySelector(".bp-part.on"), d = box.querySelector(".bp-detail");
    if (sel) sel.focus({ preventScroll: true });
    if (d) { const q = d.getBoundingClientRect(); if (q.top < 0 || q.top > innerHeight - 160) d.scrollIntoView({ block: "start", behavior: "smooth" }); }
  });
})();
