// Adventure map: a sea chart. Every run is an island with its lead Pokémon standing on it, dotted routes run from
// island to island (newest first), and the chosen run gets a travel card – the dock – beside the sea.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const ROW = 192, TOP = 104, ISLE = 250, DOCK = 400;      // px: a row of islands, the room above the first row, one island's room, dock + gap
  let cur = null;                                          // the chosen run's id
  let colsNow = 0;                                         // columns the sea was last drawn with (a resize may change it)

  // how many islands fit next to each other: the sea is #playRuns minus the dock (the dock drops below the sea when it gets narrow)
  function seaCols(n) {
    const host = document.getElementById("playRuns"), w = (host && host.clientWidth) || 1100;
    const sea = w >= 760 ? w - DOCK : w;
    return { cols: Math.max(1, Math.min(4, n, Math.floor(sea / ISLE))), sea };
  }
  // islands in a snake (left to right, then right to left) so the route between neighbours stays short; a little drift so it isn't a grid
  function places(n, cols, sea) {
    const cell = 100 / cols, out = [], edge = Math.min(50, 124 / sea * 100);   // an island and its foam stay inside the sea
    for (let i = 0; i < n; i++) {
      const row = Math.floor(i / cols), k = i % cols, col = row % 2 ? cols - 1 - k : k;
      const dx = cols > 1 ? (((i * 37) % 7) - 3) * cell * 0.022 : (i % 2 ? 1 : -1) * (n > 1 ? 9 : 0);
      const dy = (col % 2 ? 26 : 0) + (((i * 53) % 5) - 2) * 3;
      out.push({ x: Math.max(edge, Math.min(100 - edge, (col + 0.5) * cell + dx)), y: TOP + row * ROW + dy });
    }
    return out;
  }
  function routes(pos, h) {
    let d = "";
    for (let i = 0; i + 1 < pos.length; i++) {
      const a = pos[i], b = pos[i + 1], across = Math.abs(b.y - a.y) < ROW / 2;
      const cx = (a.x + b.x) / 2 + (across ? 0 : (i % 2 ? 7 : -7)), cy = (a.y + b.y) / 2 + 52 + (across ? (i % 2 ? 30 : -30) : 0);
      d += `<path d="M${a.x.toFixed(1)} ${a.y + 52}Q${cx.toFixed(1)} ${cy.toFixed(0)} ${b.x.toFixed(1)} ${b.y + 52}"/>`;
    }
    return `<svg class="mp-routes" viewBox="0 0 100 ${h}" preserveAspectRatio="none" aria-hidden="true">${d}</svg>`;
  }
  const COMPASS = `<svg class="mp-compass" viewBox="0 0 64 64" aria-hidden="true"><circle cx="32" cy="32" r="22" fill="none" stroke="currentColor" stroke-width="2" stroke-dasharray="1 6" stroke-linecap="round"/>
    <path d="M32 6l6 26-6 26-6-26z" fill="currentColor" opacity=".9"/><path d="M6 32l26-5 26 5-26 5z" fill="currentColor" opacity=".5"/><circle cx="32" cy="32" r="3" fill="var(--bg)"/></svg>`;

  function where(r, st) {
    if (st === "busy") return r.buildMsg || STATUS.busy;
    if (st === "failed") return STATUS.failed;
    if (st === "new") return "Uncharted";
    return [r.place, r.active ? agoText(r.active) : ""].filter(Boolean).join(" · ") || STATUS.live;
  }
  function island(r, i, p, on) {
    const st = runStatus(r), lead = runLead(r), lost = lead && lead.fainted;
    const who = lead ? img(lead.src, 96, "mp-lead", lead.name) : r.art ? runArt(r, "mp-flag") : `<span class="pk-ball mp-flag"></span>`;
    return `<button class="mp-isl mp-s${i % 4} ${st} ${lost ? "lost" : ""} ${on ? "on" : ""}" style="left:${p.x.toFixed(2)}%;top:${p.y}px" data-mprun="${esc(r.id)}" aria-pressed="${on}"
        title="${esc(r.name)}${lead && lead.name ? " · " + esc(lead.name) + (lead.level ? " Lv " + lead.level : "") : ""}">
      <span class="mp-sand"><span class="mp-land"></span></span>${who}
      <span class="mp-tag"><b>${esc(r.name)}</b><small>${esc(where(r, st))}</small></span></button>`;
  }
  function crew(r) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<div class="mp-crew">${t.map(m => `<div class="${m.hp > 0 ? "" : "pk-ko"}" title="${esc(m.nick || "")}">${img(monSprite(m.species), 96, "", m.nick)}<span>${m.hp > 0 ? "Lv " + (m.level || "?") : "Fainted"}</span></div>`).join("")}</div>`;
    if (r.rando && (r.starters || []).length && pt("starters"))
      return `<div class="mp-crew">${r.starters.slice(0, 3).map(n => `<div title="${esc(n)}">${img(monSpriteByName(n), 96, "", n)}<span>${esc(n)}</span></div>`).join("")}</div>`;
    return "";
  }
  function tally(r) {
    const a = runAlive(r);
    if (a !== null && r.caught) return `${a} of ${r.caught} alive`;
    if (!runTeam(r).length && (r.starters || []).length && r.rando) return pt("starters") ? "Starters to pick from" : "Starters hidden";
    return r.hasSave ? "No catches yet" : "";
  }
  function dock(r) {
    const st = runStatus(r), ta = tally(r);
    const facts = [["Game", r.game], ["Mode", mode(r) + (r.own ? "" : " · souldew")], ["Last played", r.active ? agoText(r.active) : "Never"], ["Where", r.place || (r.hasSave ? "–" : "Not started")]];
    if (r.rando && r.seed) facts.push(["Seed", r.seed]);
    return `<aside class="mp-dock ${st}"><div class="mp-head">${runArt(r, "mp-art")}<div><h2 title="${esc(r.name)}">${esc(r.name)}</h2>
        <p><span class="pk-chip ${st}">${esc(st === "busy" ? r.buildMsg || STATUS.busy : STATUS[st])}</span>${ta ? `<span>${esc(ta)}</span>` : ""}</p></div></div>
      <dl>${facts.map(([a, b]) => `<div><dt>${a}</dt><dd>${esc(b)}</dd></div>`).join("")}</dl>
      ${crew(r)}
      <div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div></aside>`;
  }

  LAYOUTS.map = {
    play(runs) {
      if (!runs.some(r => r.id === cur)) cur = runs[0].id;
      const { cols, sea } = seaCols(runs.length), pos = places(runs.length, colsNow = cols, sea);
      const h = TOP + Math.ceil(runs.length / cols) * ROW + 24;
      const live = runs.filter(r => r.hasSave).length, sl = runs.filter(r => r.mode === "soullink").length;
      const sub = [`${runs.length} ${runs.length === 1 ? "island" : "islands"} charted`, live ? `${live} in progress` : "", sl ? `${sl} SoulLink` : ""].filter(Boolean).join(" · ");
      return `<div class="mp-chart"><div class="mp-sea" style="height:${h}px"><div class="mp-cap"><h2>Your runs</h2><p>${sub}</p></div>${COMPASS}
          ${routes(pos, h)}${runs.map((r, i) => island(r, i, pos[i], r.id === cur)).join("")}</div>
        ${dock(runs.find(r => r.id === cur))}</div>`;
    },
  };

  const mine = () => document.documentElement.dataset.theme === "map";
  function redraw(focusId) {
    const host = document.getElementById("playRuns");
    if (!host || !mine() || typeof PLAY === "undefined" || !PLAY.runs) return;
    const warn = host.querySelector(".se-warn");
    host.innerHTML = (warn ? warn.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    if (focusId) { const b = [...host.querySelectorAll("[data-mprun]")].find(x => x.dataset.mprun === focusId); if (b) b.focus({ preventScroll: true }); }
  }
  document.addEventListener("click", (e) => {
    const b = e.target.closest && e.target.closest("[data-mprun]");
    if (!b || !mine()) return;
    cur = b.dataset.mprun;
    redraw(cur);
  });
  let timer = 0;
  window.addEventListener("resize", () => {                // more or fewer islands fit next to each other now
    clearTimeout(timer);
    timer = setTimeout(() => {
      const host = document.getElementById("playRuns"), n = host ? host.querySelectorAll("[data-mprun]").length : 0;
      if (n && mine() && host.clientWidth && seaCols(n).cols !== colsNow) redraw();
    }, 150);
  });

})();
