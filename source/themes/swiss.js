// Swiss poster: a strict 12-column grid (themes/swiss.css). The run count is the poster's big numeral, the runs are a ruled
// index – number, name, lead, the alive tally – and the run you pick shows its team, facts and actions in the right column.
(function () {
  const STATUS = { live: "In progress", new: "Not started", busy: "Randomizing…", failed: "Build failed" };
  const nn = (n) => String(n).padStart(2, "0");
  const mode = (r) => (r.mode === "soullink" ? "SoulLink" : r.rando ? "Solo" : "Not randomized") + (r.own ? "" : ", from souldew");
  const img = (src, px, alt) => src ? `<img class="pk-spr" src="${src}" width="${px}" height="${px}" alt="${esc(alt || "")}" loading="lazy" onerror="this.style.visibility='hidden'">` : "";
  const lost = (r) => runAlive(r) === 0 && r.caught > 0;
  let cur = null;                                         // the picked run's id

  function status(r) {
    const st = runStatus(r);
    return st === "busy" ? r.buildMsg || STATUS.busy : lost(r) ? "All fainted" : STATUS[st];
  }
  function row(r, i) {
    const st = runStatus(r), lead = runLead(r), a = runAlive(r);
    const sub = [r.game, mode(r)];
    if (st === "live") { if (r.place) sub.push(r.place); if (r.active) sub.push(agoText(r.active)); }
    const pic = lead ? img(lead.src, 72, lead.name) : r.art ? runArt(r, "sw-art") : "";
    const tally = a !== null && r.caught ? `<b>${a}</b><small>of ${r.caught} alive</small>`
      : `<b class="sw-nil">${r.hasSave ? "0" : "–"}</b><small>${r.hasSave ? "No catches yet" : "Not started"}</small>`;
    return `<div class="sw-row ${st} ${lost(r) ? "lost" : ""} ${r.id === cur ? "on" : ""}" data-swrun="${esc(r.id)}" tabindex="0" role="button" aria-pressed="${r.id === cur}">
      <span class="sw-n">${nn(i + 1)}</span>
      <div class="sw-name"><h3 title="${esc(r.name)}">${esc(r.name)}</h3>
        <p>${st === "live" && !lost(r) ? "" : `<b class="sw-st">${esc(status(r))}</b> / `}${sub.map(esc).join(" / ")}</p></div>
      <div class="sw-lead ${lead && lead.fainted ? "pk-ko" : ""}" title="${lead ? esc(lead.name) + (lead.level ? ", Lv " + lead.level : "") : ""}">${pic}</div>
      <div class="sw-alive">${tally}</div></div>`;
  }
  function team(r) {
    const t = runTeam(r).slice(0, 6);
    if (t.length) return `<div class="sw-team">${t.map(m => `<span class="${m.hp > 0 ? "" : "dead pk-ko"}" title="${esc(m.nick || "")}">${img(monSprite(m.species), 64, m.nick)}${m.hp > 0 ? "Lv " + (m.level || "?") : "Fainted"}</span>`).join("")}</div>`;
    if (r.rando && (r.starters || []).length) {
      if (!pt("starters")) return `<p class="sw-note">Starters hidden.</p>`;
      return `<div class="sw-team">${r.starters.slice(0, 3).map(n => `<span title="${esc(n)}">${img(monSpriteByName(n), 64, n)}<i>${esc(n)}</i></span>`).join("")}</div><p class="sw-note">Starters to pick from.</p>`;
    }
    return `<p class="sw-note">${r.hasSave ? "No team yet." : "No team before the first save."}</p>`;
  }
  function detail(r, i) {
    const st = runStatus(r), a = runAlive(r);
    const facts = [["Status", status(r)], ["Game", r.game], ["Mode", mode(r)], ["Where", r.place || (r.hasSave ? "Unknown" : "Not started")],
      ["Last played", r.active ? agoText(r.active) : "Never"]];
    if (a !== null && r.caught) facts.push(["Alive", `${a} of ${r.caught}`]);
    if (r.rando && r.seed) facts.push(["Seed", r.seed]);
    return `<aside class="sw-detail ${st} ${lost(r) ? "lost" : ""}"><p class="sw-kick">Run ${nn(i + 1)}</p><h3>${esc(r.name)}</h3>${team(r)}
      <dl>${facts.map(([k, v]) => `<div><dt>${k}</dt><dd title="${esc(v)}">${esc(v)}</dd></div>`).join("")}</dl>
      <div class="pk-acts sw-acts">${runActs(r)}</div><div class="link-box" id="link-${esc(r.id)}" hidden></div></aside>`;
  }
  function hero(runs) {
    const live = runs.filter(r => r.hasSave).length, sl = runs.filter(r => r.mode === "soullink").length, last = runs[0];
    const line = [live ? `${live} in progress` : "None started yet", sl ? `${sl} SoulLink` : ""].filter(Boolean).join(", ") + ".";
    return `<div class="sw-hero"><span class="sw-big">${nn(runs.length)}</span><h2>${runs.length === 1 ? "Run" : "Runs"}</h2><p>${line}${
      last && last.active ? ` Last played: ${esc(last.name)}${last.place ? ", " + esc(last.place) : ""}.` : ""}</p></div>`;
  }
  LAYOUTS.swiss = {
    play(runs) {
      if (!runs.some(r => r.id === cur)) cur = runs[0].id;
      const i = runs.findIndex(r => r.id === cur);
      return `${hero(runs)}<div class="sw-list"><div class="sw-colh"><span>No.</span><span>Run</span><span>Lead</span><span>Alive</span></div>${runs.map(row).join("")}</div>${detail(runs[i], i)}`;
    },
  };
  // pick a run: mark its row and swap the right column (the list keeps its scroll position and focus)
  function pick(el) {
    const runs = playOnly(PLAY.runs), i = runs.findIndex(r => r.id === el.dataset.swrun), old = document.querySelector("#playRuns .sw-detail");
    if (i < 0 || !old || runs[i].id === cur) return;
    cur = runs[i].id;
    document.querySelectorAll("#playRuns .sw-row").forEach(x => { const on = x === el; x.classList.toggle("on", on); x.setAttribute("aria-pressed", on); });
    old.outerHTML = detail(runs[i], i);
  }
  const rowOf = (e) => document.documentElement.dataset.theme === "swiss" && e.target.closest ? e.target.closest("[data-swrun]") : null;
  document.addEventListener("click", (e) => { const el = rowOf(e); if (el) pick(el); });
  document.addEventListener("keydown", (e) => {
    if (e.key !== "Enter" && e.key !== " ") return;
    const el = rowOf(e); if (!el || e.target !== el) return;
    e.preventDefault(); pick(el);
  });
  document.addEventListener("dblclick", (e) => {          // double click a row: play it
    const el = rowOf(e); if (!el) return;
    pick(el);
    const go = document.querySelector("#playRuns .sw-detail [data-playrun]:not(:disabled)");
    if (go) go.click();
  });
})();
