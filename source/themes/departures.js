// Departures: a train station. The runs are trains on a split-flap departure board (last played, run, where it stands,
// game, status); the chosen run is printed as a ticket with its team and the actions. The board clock shows the real time.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const BOARD = { live: "Boarding", new: "Not boarded yet", busy: "Being built", failed: "Build failed" };
  const mode = (r) => r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized";
  const img = (src, px, cls, alt) => src ? `<img class="pk-spr ${cls || ""}" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const monName = (m) => m.nick || (typeof DEX !== "undefined" && DEX && DEX.mons && DEX.mons[m.species] ? DEX.mons[m.species][0] : "") || "No. " + m.species;
  const gshort = (g) => typeof gameShort === "function" ? gameShort(g || "") : "";
  let cur = null;                                           // the run on the ticket (its id); the first run until one is picked

  // a text as split-flap cells, always n cells wide (cut or padded); the cells that don't fit the column wrap away out of sight
  const cells = (t, n) => { const s = [...String(t || "").toUpperCase()].slice(0, n); while (s.length < n) s.push(" "); return s.map(c => `<i>${c === " " ? "&nbsp;" : esc(c)}</i>`).join(""); };
  const flap = (t, n) => `<span class="dp-flap" aria-hidden="true">${cells(t, n)}</span>`;
  function ago(iso) {                                       // agoText, short enough for five flaps
    if (!iso) return "--";
    const m = (Date.now() - new Date(iso).getTime()) / 60000;
    if (!(m >= 0)) return "--";
    if (m < 2) return "NOW";
    if (m < 60) return Math.round(m) + "MIN";
    if (m < 48 * 60) return Math.round(m / 60) + "H";
    return Math.min(999, Math.round(m / 1440)) + "D";
  }
  function short(r) {                                       // the run's name without its game in front (the game has its own column)
    const g = String(r.game || "").replace(/^Pokémon /, ""), n = String(r.name || "");
    if (g && n.toLowerCase().startsWith(g.toLowerCase())) { const rest = n.slice(g.length).replace(/^[\s–—\-:·|]+/, ""); if (rest) return rest; }
    return n;
  }
  const hhmm = (d) => String(d.getHours()).padStart(2, "0") + ":" + String(d.getMinutes()).padStart(2, "0");
  const hands = (d) => [(d.getHours() % 12) * 30 + d.getMinutes() / 2, d.getMinutes() * 6];
  function clock(d) {
    const [h, m] = hands(d);
    return `<svg class="dp-clock" viewBox="0 0 40 40" width="44" height="44" role="img" aria-label="Station clock"><circle cx="20" cy="20" r="19" fill="#fff" stroke="#111" stroke-width="1.5"/>
      ${[...Array(12)].map((_, k) => `<rect x="19.2" y="2.5" width="1.6" height="5" fill="#111" transform="rotate(${k * 30} 20 20)"/>`).join("")}
      <rect class="dp-hh" x="18.9" y="9" width="2.2" height="12" fill="#111" transform="rotate(${h} 20 20)"/><rect class="dp-mm" x="19.1" y="4.5" width="1.8" height="16.5" fill="#111" transform="rotate(${m} 20 20)"/>
      <g class="dp-ss" style="animation-delay:-${d.getSeconds()}s"><rect x="19.5" y="7" width="1" height="17" fill="#d8232a"/><circle cx="20" cy="7" r="2.4" fill="#d8232a"/></g></svg>`;
  }

  function row(r, on) {
    const st = runStatus(r);
    return `<button class="dp-row ${st} ${on ? "on" : ""}" data-dprun="${esc(r.id)}" aria-pressed="${on}" title="${esc(r.name)}"
      aria-label="${esc(r.name)}, ${esc(r.game)}, ${esc(STATUS[st])}">${flap(ago(r.active), 5)}${flap(short(r), 24)}${flap(r.place || "", 18)}${flap(gshort(r.game), 3)}<span class="dp-st">${BOARD[st]}</span></button>`;
  }
  const blank = `<div class="dp-row blank" aria-hidden="true">${flap("", 5)}${flap("", 24)}${flap("", 18)}${flap("", 3)}<span></span></div>`;

  function team(r) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return t.map(m => `<span class="dp-mon ${m.hp > 0 ? "" : "pk-ko"}" title="${esc(monName(m))} · ${m.hp > 0 ? "Lv " + (m.level || "?") : "fainted"}">${img(monSprite(m.species), 56, "", monName(m))}</span>`).join("");
    if (r.rando && (r.starters || []).length && pt("starters") && runStatus(r) !== "busy")
      return r.starters.slice(0, 3).map(n => `<span class="dp-mon" title="${esc(n)}">${img(monSpriteByName(n), 56, "", n)}</span>`).join("");
    return "";
  }
  function note(r, st) {
    if (st === "busy") return esc(r.buildMsg || "The randomizer is building this run.") + " It can be played as soon as it's done.";
    if (st === "failed") return (r.buildMsg ? esc(r.buildMsg) + " " : "") + "Reroll builds it again with a new seed.";
    if (st === "new" && !runTeam(r).length && r.rando && (r.starters || []).length) return pt("starters") ? "These are the starters you can pick from." : "Starters are hidden (Quick settings).";
    return "";
  }
  function ticket(r) {
    const st = runStatus(r), lead = runLead(r), alive = runAlive(r), t = team(r), nt = note(r, st);
    const facts = [["Lead", lead && lead.starter ? "Not picked yet" : lead ? (lead.name || "No. " + lead.species) + (lead.fainted ? " · fainted" : lead.level ? " · Lv " + lead.level : "") : "–"],
      ["Passengers", alive !== null && r.caught ? `${alive} of ${r.caught} alive` : r.hasSave ? "No catches yet" : "–"],
      ["Caught", typeof r.caught === "number" ? String(r.caught) : "–"], ["Lost", typeof r.dead === "number" ? String(r.dead) : "–"]];
    return `<aside class="dp-ticket ${st}"><div class="dp-tmain">
        <div class="dp-ttop"><span>${mode(r)}${r.own ? "" : " · souldew"}</span><b>${esc(r.game)}</b></div>
        <div class="dp-thead"><h2 title="${esc(r.name)}">${esc(r.name)}</h2><span class="pk-chip ${st}">${esc(STATUS[st])}</span></div>
        <div class="dp-route"><div><small>Now at</small><b>${esc(r.place || (r.hasSave ? "–" : "Not started"))}</b></div><div><small>Last trip</small><b>${esc(r.active ? agoText(r.active) : "Never")}</b></div></div>
        ${t ? `<div class="dp-team pk-team">${t}</div>` : ""}
        <dl>${facts.map(([a, b]) => `<div><dt>${a}</dt><dd title="${esc(b)}">${esc(b)}</dd></div>`).join("")}</dl></div>
      <div class="dp-tstub"><div class="pk-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div>
        ${nt ? `<p class="dp-note">${nt}</p>` : ""}
        <p class="dp-tno"><span>${r.rando && r.seed ? "No. " + esc(r.seed) : "No seed · not randomized"}</span><i></i></p></div></aside>`;
  }
  LAYOUTS.departures = {
    play(runs) {
      let i = runs.findIndex(r => r.id === cur);
      if (i < 0) i = 0;
      const live = runs.filter(r => r.hasSave).length, d = new Date();
      const sub = `${runs.length} ${runs.length === 1 ? "run" : "runs"}${live ? " · " + live + " in progress" : ""}. Pick a run, then board it.`;
      return `<div class="dp-wrap"><section class="dp-board"><div class="dp-bh"><b>Departures</b><span>${sub}</span><span class="dp-now" aria-hidden="true">${cells(hhmm(d), 5)}</span>${clock(d)}</div>
          <div class="dp-row dp-head" aria-hidden="true"><span>Last</span><span>Run</span><span>Now at</span><span>Game</span><span>Status</span></div>
          <div class="dp-rows">${runs.map((r, k) => row(r, k === i)).join("")}${blank.repeat(Math.max(0, 7 - runs.length))}</div></section>
        ${ticket(runs[i])}</div>`;
    },
  };
  // a row on the board puts that run on the ticket: draw the board again with it selected
  document.addEventListener("click", (e) => {
    const b = e.target.closest && e.target.closest("[data-dprun]");
    if (!b || document.documentElement.dataset.theme !== "departures") return;
    const box = $("playRuns");
    if (!box || !PLAY.runs) return;
    cur = b.dataset.dprun;
    const w = box.querySelector(".se-warn"), top = (box.querySelector(".dp-rows") || {}).scrollTop || 0;
    box.innerHTML = (w ? w.outerHTML : "") + playRender(playOnly(PLAY.runs), PLAY.cores);
    const rows = box.querySelector(".dp-rows"), sel = box.querySelector(".dp-row.on");
    if (rows) rows.scrollTop = top;
    if (sel) sel.focus({ preventScroll: true });
  });
  // the board clock keeps the time
  setInterval(() => {
    if (document.documentElement.dataset.theme !== "departures") return;
    const d = new Date(), [h, m] = hands(d), t = cells(hhmm(d), 5);
    document.querySelectorAll(".dp-now").forEach(x => { if (x.innerHTML !== t) x.innerHTML = t; });
    document.querySelectorAll(".dp-hh").forEach(x => x.setAttribute("transform", `rotate(${h} 20 20)`));
    document.querySelectorAll(".dp-mm").forEach(x => x.setAttribute("transform", `rotate(${m} 20 20)`));
  }, 10000);
})();
