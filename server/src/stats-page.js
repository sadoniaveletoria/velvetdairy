// Milkers Stats: the public stats website (/stats). One page; it talks to /stats/api/*. Sign-in is Discord's.

const PAGE = String.raw`<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Eorzea Milkers Stats</title>
<meta name="description" content="Leaderboards, dairies and players of the Eorzea Milkers Network.">
<link rel="preconnect" href="https://fonts.googleapis.com">
<link href="https://fonts.googleapis.com/css2?family=Cormorant+Garamond:wght@500;600;700&family=Fjalla+One&family=Nunito+Sans:wght@400;600;700&display=swap" rel="stylesheet">
<style>
:root{--bg:#F6EEE4;--card:#FFFAF4;--line:#E2CFC1;--line2:#EEDFD3;--ink:#4A2E35;--soft:#6F555B;--rose:#B85C6E;--rose-ink:#8E4456;--rose-bg:#F3DDE2;--chip:#EFE5DA;--tile:#F8EDE6;--ok:#4F6B4A;--ok-bg:#E6EFE1;--gold:#9A6B1F}
*{box-sizing:border-box}html,body{margin:0;background:var(--bg);color:var(--ink);font:15px/1.5 "Nunito Sans",system-ui,sans-serif}
a{color:#9A4A5C;text-decoration:none}a:hover{color:#6E2F3E;text-decoration:underline}
button{font:inherit;cursor:pointer}
.wrap{max-width:1220px;margin:0 auto;padding:24px 20px 48px;display:flex;flex-direction:column;gap:20px}
header{display:flex;flex-wrap:wrap;align-items:center;gap:14px 24px;justify-content:space-between}
.brand{display:flex;align-items:baseline;gap:12px;color:inherit}.brand:hover{text-decoration:none}
.brand b{font:400 26px "Fjalla One",sans-serif;letter-spacing:1px;color:var(--rose-ink)}.brand span{font:600 24px "Cormorant Garamond",serif;color:#6B4A52}
form.search{flex:1 1 320px;max-width:520px;display:flex;align-items:center;gap:10px;background:var(--card);border:1px solid #DCC6B6;border-radius:999px;padding:0 6px 0 16px;height:46px}
form.search:focus-within{border-color:var(--rose)}
form.search input{flex:1;min-width:0;border:0;background:transparent;font:inherit;color:var(--ink);outline:none}
.btn{height:34px;padding:0 16px;border-radius:999px;border:0;background:var(--rose);color:#fff;font:400 14px "Fjalla One",sans-serif;letter-spacing:1px}
.btn:hover{background:#A24E60}.btn.ghost{background:#EAD9CC;color:var(--ink)}.btn.ghost:hover{background:#E0CBBB}
.me{display:inline-flex;align-items:center;gap:10px;height:46px;padding:0 18px 0 6px;border-radius:999px;background:#EAD9CC;color:var(--ink);font-weight:700}
.me:hover{text-decoration:none;background:#E0CBBB}
.av{width:34px;height:34px;border-radius:50%;background:#C97A8A;color:#fff;display:inline-flex;align-items:center;justify-content:center;font-size:14px}
nav{display:flex;flex-wrap:wrap;gap:8px}
nav a{padding:8px 18px;border-radius:999px;background:var(--card);border:1px solid #DCC6B6;color:#6B4A52;font:400 14px "Fjalla One",sans-serif;letter-spacing:1px}
nav a:hover{text-decoration:none;border-color:var(--rose)}nav a.on{background:var(--rose);border-color:var(--rose);color:#fff}
.cols{display:flex;flex-wrap:wrap;gap:20px;align-items:flex-start}.main{flex:999 1 560px;min-width:0;display:flex;flex-direction:column;gap:20px}
.side{flex:1 1 300px;min-width:0;display:flex;flex-direction:column;gap:20px}
.card{background:var(--card);border:1px solid var(--line);border-radius:16px;padding:20px 22px}
h1,h2{font-family:"Cormorant Garamond",serif;font-weight:700;margin:0 0 12px}h1{font-size:32px;line-height:1.1}h2{font-size:25px}
.head{display:flex;flex-wrap:wrap;align-items:baseline;justify-content:space-between;gap:8px;margin-bottom:12px}.head h1,.head h2{margin:0}
.chips{display:flex;gap:6px;flex-wrap:wrap}
.chip{padding:4px 12px;border-radius:999px;background:var(--chip);color:#6B4A52;font-size:13px;border:0}
button.chip:hover{background:#E6D6C8}.chip.on{background:var(--rose-bg);color:var(--rose-ink);font-weight:700}
.scroll{overflow-x:auto}table{width:100%;border-collapse:collapse}
th{text-align:left;color:var(--soft);font:400 12px "Fjalla One",sans-serif;letter-spacing:1px;padding:8px 6px;white-space:nowrap}
td{padding:9px 6px;border-top:1px solid var(--line2)}td.n,th.n{text-align:right;white-space:nowrap}
.r1{color:var(--gold);font-weight:700}.r2{color:#6E6E6E;font-weight:700}.r3{color:#94593B;font-weight:700}.rn{color:var(--soft)}
.grade{padding:2px 8px;border-radius:6px;background:var(--chip);font-weight:700;font-size:13px}.grade.top{background:var(--rose-bg);color:var(--rose-ink)}
.tag{display:inline-block;padding:1px 9px;border-radius:999px;background:var(--chip);font-size:12px;margin:1px 4px 1px 0;white-space:nowrap}
.tag.on{background:var(--ok-bg);color:var(--ok)}.tag.need{background:#F7E7CE;color:#7A4E12;font-weight:700}
.dairies{display:grid;grid-template-columns:repeat(auto-fill,minmax(220px,1fr));gap:12px}
.dcard{display:block;padding:14px 16px;border-radius:12px;background:var(--tile);color:var(--ink)}.dcard:hover{text-decoration:none;background:#F3E2D8}
.eyebrow{font:400 12px "Fjalla One",sans-serif;letter-spacing:1px;color:var(--rose-ink)}
.dname{font:700 22px "Cormorant Garamond",serif;line-height:1.15}.small{font-size:13px;color:var(--soft)}
.bar{height:6px;background:#EAD9CC;border-radius:3px;overflow:hidden;margin-top:6px}.bar i{display:block;height:100%;background:var(--rose)}
.tiles{display:grid;grid-template-columns:repeat(auto-fill,minmax(150px,1fr));gap:10px}
.tile{padding:10px 12px;border-radius:10px;background:var(--tile)}.tile .k{font-size:12px;color:var(--soft)}.tile .v{font-size:22px;font-weight:700}
.list{margin:0;padding:0;list-style:none;display:flex;flex-direction:column;gap:10px}
.msg{text-align:center;color:var(--soft);padding:48px 12px}.empty{color:var(--soft);padding:6px 0}
.sub{color:var(--soft);margin:-6px 0 14px}
footer{text-align:center;color:var(--soft);font-size:13px}
.sr{position:absolute;left:-9999px}
</style></head><body>
<div class="wrap">
<header>
<a class="brand" href="#/"><b>EORZEA MILKERS</b><span>Stats</span></a>
<form class="search" role="search" id="search"><label for="q" class="sr">Search dairies and players</label>
<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="#8A6A70" stroke-width="2" aria-hidden="true"><circle cx="11" cy="11" r="7"></circle><path d="m20 20-4-4"></path></svg>
<input id="q" type="search" placeholder="Search a dairy or a character…" autocomplete="off"><button class="btn" type="submit">SEARCH</button></form>
<span id="who"></span>
</header>
<nav aria-label="Sections" id="nav"><a href="#/" data-s="home">LEADERBOARDS</a><a href="#/dairies" data-s="dairies">DAIRIES</a><a href="#/me" data-s="me">MY STATS</a></nav>
<main id="view"><div class="msg">Loading…</div></main>
<footer>Eorzea Milkers Network · weeks reset Monday · private dairies aren't shown</footer>
</div>
<script>
const view = document.getElementById("view");
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const n = v => Number(v || 0).toLocaleString(undefined, { maximumFractionDigits: 1 });
const ROLE = { cow: "Cow", bull: "Bull", farmer: "Farmer", owner: "Owner" };
const rankCls = i => (i < 3 ? "r" + (i + 1) : "rn");
const grade = g => (g ? '<span class="grade' + (g === "S" || g === "S+" ? " top" : "") + '">' + esc(g) + "</span>" : "");
const pLink = (id, name, bold) => (id ? '<a href="#/player/' + esc(id) + '"' + (bold ? ' style="font-weight:700"' : "") + ">" + esc(name) + "</a>" : esc(name));
const dLink = (id, name) => (id ? '<a href="#/dairy/' + esc(id) + '">' + esc(name) + "</a>" : esc(name || ""));
const needTags = nd => (nd && nd.milk ? '<span class="tag need">Needs milk</span>' : "") + (nd && nd.seed ? '<span class="tag need">Needs seed</span>' : "");
const empty = t => '<div class="empty">' + esc(t) + "</div>";
let me = null, board = "totalOz";

async function api(p, opts) {
  const r = await fetch("/stats/api/" + p, { credentials: "same-origin", ...(opts || {}) });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error || "Something went wrong (" + r.status + ").");
  return j;
}

function who() {
  const el = document.getElementById("who");
  el.innerHTML = me && me.signedIn
    ? '<a class="me" href="#/me"><span class="av" aria-hidden="true">' + esc((me.name || "?").slice(0, 2).toUpperCase()) + "</span>" + esc(me.name) + "</a>"
    : '<a class="me" href="/stats/login"><span class="av" aria-hidden="true"><svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="2"><circle cx="12" cy="8" r="4"></circle><path d="M4 21c1.5-4 4.5-6 8-6s6.5 2 8 6"></path></svg></span>Sign in with Discord</a>';
}

function nav(s) { document.querySelectorAll("#nav a").forEach(a => a.classList.toggle("on", a.dataset.s === s)); }

document.getElementById("search").addEventListener("submit", e => {
  e.preventDefault();
  const q = document.getElementById("q").value.trim();
  if (q.length >= 2) location.hash = "#/search/" + encodeURIComponent(q);
});
window.addEventListener("hashchange", route);
view.addEventListener("click", e => {
  const b = e.target.closest("[data-board]");
  if (b) { board = b.dataset.board; loadBoard(); }
  if (e.target.closest("[data-logout]")) fetch("/stats/logout", { method: "POST", credentials: "same-origin" }).then(() => { me = { signedIn: false }; who(); route(); });
});

async function route() {
  const h = decodeURIComponent(location.hash.replace(/^#\/?/, ""));
  const [what, arg, more] = h.split("/");
  window.scrollTo(0, 0);
  try {
    if (what === "dairy" && arg) { nav("dairies"); return dairy(await api("dairy/" + encodeURIComponent(arg))); }
    if (what === "player" && arg) { nav(""); return player(await api("player/" + encodeURIComponent(arg))); }
    if (what === "search" && arg) { nav(""); document.getElementById("q").value = arg; return search(arg, await api("search?q=" + encodeURIComponent(arg))); }
    if (what === "dairies") { nav("dairies"); return dairies((await api("home")).dairies); }
    if (what === "me") { nav("me"); me = await api("me"); who(); return mine(arg === "linked"); }
    if (what === "msg") { nav(""); view.innerHTML = '<div class="card msg">' + esc(arg) + "</div>"; return; }
    nav("home");
    home(await api("home"));
  } catch (err) {
    view.innerHTML = '<div class="card msg">' + esc(err.message) + "</div>";
  }
}

function home(d) {
  const cows = d.topCows.map((c, i) => "<tr><td class=" + rankCls(i) + ">" + (i + 1) + "</td><td>" + pLink(c.id, c.name, i < 3) + "</td><td>" + dLink(c.dairyId, c.dairy) +
    "</td><td>" + grade(c.grade) + '</td><td class="n"' + (i < 3 ? ' style="font-weight:700"' : "") + ">" + n(c.milk) + " oz</td></tr>").join("");
  const bulls = d.topBulls.map((c, i) => "<li><b>" + (i + 1) + ".</b> " + pLink(c.id, c.name) + ' <span class="small">· ' + esc(c.dairy) + " · " + n(c.seed) + " oz</span></li>").join("");
  const last = d.lastWeek.map(c => "<li>" + pLink(c.id, c.name, true) + ' <span class="small">· 1st for milk at ' + esc(c.dairy) + " · " + n(c.milk) + " oz</span></li>").join("");
  view.innerHTML = '<div class="cols"><section class="main">' +
    '<div class="card"><div class="head"><h1>This week\'s top cows</h1></div>' +
    (cows ? '<div class="scroll"><table><thead><tr><th>#</th><th>COW</th><th>DAIRY</th><th>GRADE</th><th class="n">MILK THIS WEEK</th></tr></thead><tbody>' + cows + "</tbody></table></div>" : empty("No milk given to a dairy yet this week.")) +
    '<div class="small" style="margin-top:12px">Week of ' + esc(d.week) + " · milk each cow gave her own dairy</div></div>" +
    '<div class="card"><div class="head"><h2>All-time leaderboards</h2><div class="chips" role="group" aria-label="Leaderboard">' +
    d.boards.map(b => '<button class="chip' + (b.key === board ? " on" : "") + '" data-board="' + b.key + '" aria-pressed="' + (b.key === board) + '">' + esc(b.name) + "</button>").join("") +
    '</div></div><div id="board"><div class="empty">Loading…</div></div></div>' +
    '<div class="card"><div class="head"><h2>Top dairies</h2><a href="#/dairies">All dairies →</a></div>' + dairyCards(d.dairies.slice(0, 6)) + "</div>" +
    '</section><aside class="side">' + meCard() +
    '<div class="card"><h2>Top bulls this week</h2>' + (bulls ? '<ol class="list">' + bulls + "</ol>" : empty("No seed given to a dairy yet this week.")) + "</div>" +
    '<div class="card"><h2>Last week\'s best</h2>' + (last ? '<ul class="list">' + last + "</ul>" : empty("Nobody reached 20 oz last week.")) + "</div>" +
    "</aside></div>";
  loadBoard();
}

function meCard() {
  if (!me || !me.signedIn) return '<div class="card"><h2>Your stats</h2><p class="small" style="margin-top:0">Sign in with Discord, then press <b>Link my Discord</b> in the plugin (Settings) to see everything about your characters here, private dairies too.</p><a class="btn" style="display:inline-flex;align-items:center;text-decoration:none" href="/stats/login">SIGN IN WITH DISCORD</a></div>';
  const p = (me.players || [])[0];
  if (!p) return '<div class="card"><h2>Your stats</h2><p class="small" style="margin:0">Signed in as ' + esc(me.name) + '. Press <b>Link my Discord</b> in the plugin\'s Settings to connect your character.</p></div>';
  const d = p.dairies[0];
  return '<div class="card"><h2 style="margin-bottom:4px">You, this week</h2><div class="small" style="margin-bottom:14px">' + esc(p.name) + (d ? " · " + esc(d.name) : "") + '</div><div class="tiles" style="grid-template-columns:repeat(2,minmax(0,1fr))">' +
    tile("Milk given", d ? n(d.milk) + " oz" : "—") + tile("Rank in dairy", d && d.rank ? "#" + d.rank : "—") + tile("Seed given", d ? n(d.seed) + " oz" : "—") + tile("Milk made, all time", p.stats ? n(p.stats.totalOz) + " oz" : "—") +
    '</div><a href="#/me" style="display:inline-block;margin-top:14px;font-weight:700">Open my full stats →</a></div>';
}

async function loadBoard() {
  const el = document.getElementById("board");
  if (!el) return;
  document.querySelectorAll("[data-board]").forEach(b => { const on = b.dataset.board === board; b.classList.toggle("on", on); b.setAttribute("aria-pressed", on); });
  try {
    const b = await api("board?b=" + board);
    const lvl = /Level$/.test(b.key), oz = /Oz$/.test(b.key);
    el.innerHTML = b.rows.length ? '<div class="scroll"><table><thead><tr><th>#</th><th>PLAYER</th><th>DAIRY</th><th class="n">' + esc(b.name.toUpperCase()) + "</th></tr></thead><tbody>" +
      b.rows.map((r, i) => "<tr><td class=" + rankCls(i) + ">" + (i + 1) + "</td><td>" + pLink(r.id, r.name, i < 3) + ' <span class="small">' + esc(r.world) + "</span></td><td>" + dLink(r.dairyId, r.dairy) +
        '</td><td class="n">' + (lvl ? "Lv " : "") + n(r.value) + (oz ? " oz" : "") + "</td></tr>").join("") + "</tbody></table></div>"
      : empty("Nobody on this board yet. It fills in as players update the plugin.");
  } catch (err) { el.innerHTML = empty(err.message); }
}

function dairyCards(list) {
  if (!list.length) return empty("No public dairies yet.");
  return '<div class="dairies">' + list.map(x => '<a class="dcard" href="#/dairy/' + esc(x.id) + '"><div class="eyebrow">LV ' + x.level + (x.world ? " · " + esc(x.world.toUpperCase()) : "") +
    '</div><div class="dname">' + esc(x.name) + '</div><div class="small">' + x.members + " member" + (x.members === 1 ? "" : "s") +
    (x.contract == null ? " · no contract" : x.contract >= 100 ? " · contract done" : " · contract " + x.contract + "%") + "</div>" +
    (x.needs && (x.needs.milk || x.needs.seed) ? '<div style="margin-top:6px">' + needTags(x.needs) + "</div>" : "") +
    (x.contract != null && x.contract < 100 ? '<div class="bar"><i style="width:' + x.contract + '%"></i></div>' : "") + "</a>").join("") + "</div>";
}

function dairies(list) {
  view.innerHTML = '<div class="card"><h1>Dairies</h1><p class="sub">Public dairies of the network, by level. A dairy that needs milk or seed pays farmers 50% more for delivering it.</p>' + dairyCards(list) + "</div>";
}

function search(q, d) {
  const ds = d.dairies.map(x => "<li>" + dLink(x.id, x.name) + ' <span class="small">· ' + esc(x.world) + "</span></li>").join("");
  const ps = d.players.map(p => "<li>" + pLink(p.id, p.name, true) + ' <span class="small">· ' + esc([p.world, p.dairy].filter(Boolean).join(" · ")) + "</span></li>").join("");
  view.innerHTML = '<div class="cols"><section class="main"><div class="card"><h1>Players</h1>' + (ps ? '<ul class="list">' + ps + "</ul>" : empty('No player named like "' + q + '".')) +
    '</div></section><aside class="side"><div class="card"><h2>Dairies</h2>' + (ds ? '<ul class="list">' + ds + "</ul>" : empty('No dairy named like "' + q + '".')) + "</div></aside></div>";
}

const tile = (k, v) => '<div class="tile"><div class="k">' + esc(k) + '</div><div class="v">' + v + "</div></div>";

function dairy(d) {
  const levels = m => [m.roles.includes("cow") && "Cow " + m.cowLevel, m.roles.includes("bull") && "Bull " + m.bullLevel, (m.roles.includes("farmer") || m.owner) && "Farmer " + m.farmerLevel].filter(Boolean).join(" · ");
  const rows = d.members.map(m => "<tr><td>" + pLink(m.id, m.name, true) + (m.online ? ' <span class="tag on">online</span>' : "") + "</td><td>" +
    (m.owner ? '<span class="tag">Owner</span>' : "") + m.roles.map(r => '<span class="tag">' + (ROLE[r] || esc(r)) + "</span>").join("") +
    '</td><td class="small">' + levels(m) + "</td><td>" + grade(m.grade) + '</td><td class="n">' + n(m.milk) + ' oz</td><td class="n">' + n(m.seed) + " oz</td></tr>").join("");
  const cur = d.contracts[0];
  const contracts = d.contracts.map(c => "<tr><td>Week of " + esc(c.week) + '</td><td class="n">' + n(c.done) + " / " + n(c.need) + " oz</td><td>" + (c.completed ? '<span class="tag on">filled</span>' : "") + "</td></tr>").join("");
  view.innerHTML = '<div class="card"><div class="eyebrow">LEVEL ' + d.level + (d.world ? " · " + esc(d.world.toUpperCase()) : "") + (d.public ? "" : " · PRIVATE") + "</div><h1>" + esc(d.name) + "</h1>" +
    '<div class="small">' + [d.address, d.owner && "Owner " + d.owner].filter(Boolean).map(esc).join(" · ") + "</div>" + (needTags(d.needs) ? '<div style="margin-top:8px">' + needTags(d.needs) + ' <span class="small">Farmers who deliver it get 50% more.</span></div>' : "") +
    (d.description ? '<p style="margin:10px 0 0">' + esc(d.description) + "</p>" : "") + "</div>" +
    '<div class="tiles">' + tile("Members", d.members.length) + tile("Online now", d.online) + tile("Stalls", d.stalls) + tile("This week's contract", cur ? n(cur.done) + " / " + n(cur.need) + " oz" : "None") +
    tile("Milk cooler", d.cooler + " / 20") + tile("Lab discoveries", d.labFound.length + " / " + d.labTotal) + "</div>" +
    '<div class="card"><h2>The herd this week</h2><div class="scroll"><table><thead><tr><th>NAME</th><th>ROLES</th><th>LEVELS</th><th>GRADE</th><th class="n">MILK</th><th class="n">SEED</th></tr></thead><tbody>' + rows + "</tbody></table></div></div>" +
    '<div class="cols"><div class="card main"><h2>Contracts</h2>' + (contracts ? '<div class="scroll"><table><tbody>' + contracts + "</tbody></table></div>" : empty("No contracts yet.")) + "</div>" +
    '<div class="card side"><h2>Lab discoveries</h2>' + (d.labFound.length ? d.labFound.map(x => '<span class="tag">' + esc(x) + "</span>").join("") : empty("Nothing found yet.")) + "</div></div>";
}

const STATS = [["totalOz", "Milk made", " oz"], ["totalSeedOz", "Seed made", " oz"], ["bestSessionOz", "Best milking", " oz"], ["stallSessions", "Stall milkings"],
  ["handSessions", "Hand milkings"], ["ordersFilled", "Orders filled"], ["bottlesSold", "Bottles sold"], ["coinsEarned", "Coins earned"], ["careTasks", "Care tasks"],
  ["dailiesDone", "Dailies done"], ["timesBred", "Times bred"], ["dayTimesBred", "Bred today"], ["calves", "Calves"], ["cowsBred", "Cows bred"], ["dayCowsBred", "Cows bred today"]];

function playerHtml(p) {
  const r = p.roles;
  const lv = (r.includes("cow") || !r.length ? tile("Cow level", "Lv " + p.cowLevel + (p.grade ? ' <span class="small">grade ' + esc(p.grade) + "</span>" : "")) : "") +
    (r.includes("bull") ? tile("Bull level", "Lv " + p.bullLevel + (p.seedGrade ? ' <span class="small">seed ' + esc(p.seedGrade) + "</span>" : "")) : "") +
    (r.includes("farmer") || r.includes("owner") ? tile("Farmer level", "Lv " + p.farmerLevel) : "");
  const ds = p.dairies.map(d => "<tr><td>" + dLink(d.id, d.name) + "</td><td>" + d.roles.map(x => '<span class="tag">' + (ROLE[x] || esc(x)) + "</span>").join("") +
    '</td><td class="n">' + n(d.milk) + ' oz</td><td class="n">' + n(d.seed) + ' oz</td><td class="n">' + (d.rank ? "#" + d.rank : "—") + "</td></tr>").join("");
  const life = p.stats ? '<div class="tiles">' + STATS.filter(([k]) => p.stats[k] != null).map(([k, l, u]) => tile(l, n(p.stats[k]) + (u || ""))).join("") + "</div>"
    : empty("No lifetime stats yet: they show once " + p.name + " is on the newest plugin.");
  return '<div class="card"><h1>' + esc(p.name) + (p.online ? ' <span class="tag on" style="vertical-align:middle">online</span>' : "") + "</h1>" +
    '<div class="small">' + esc(p.world) + "</div></div>" + (lv ? '<div class="tiles">' + lv + "</div>" : "") +
    '<div class="card"><h2>Dairies this week</h2>' + (ds ? '<div class="scroll"><table><thead><tr><th>DAIRY</th><th>ROLES</th><th class="n">MILK</th><th class="n">SEED</th><th class="n">RANK</th></tr></thead><tbody>' + ds + "</tbody></table></div>" : empty("Not in a public dairy.")) + "</div>" +
    '<div class="card"><h2>All time</h2>' + life + "</div>";
}

function player(p) { view.innerHTML = '<div style="display:flex;flex-direction:column;gap:20px">' + playerHtml(p) + "</div>"; }

function mine(justLinked) {
  if (!me.signedIn) {
    view.innerHTML = '<div class="card"><h1>My stats</h1><p>Sign in with Discord to see your own characters here, private dairies included.</p><a class="btn" style="display:inline-flex;align-items:center;text-decoration:none" href="/stats/login">SIGN IN WITH DISCORD</a></div>';
    return;
  }
  const top = '<div class="card"><div class="head"><h1>My stats</h1><button class="btn ghost" data-logout>SIGN OUT</button></div><div class="small">Signed in with Discord as ' + esc(me.name) + "</div>" +
    (justLinked ? '<p style="margin:10px 0 0"><span class="tag on">Linked</span> Your character is linked to this Discord account.</p>' : "") + "</div>";
  const players = me.players.map(p => '<div style="display:flex;flex-direction:column;gap:20px">' + playerHtml(p) + "</div>").join('<hr style="border:0;border-top:1px solid var(--line);width:100%">');
  view.innerHTML = '<div style="display:flex;flex-direction:column;gap:20px">' + top + (players ||
    '<div class="card"><h2>Link your character</h2><p style="margin:0">In the plugin, open <b>Settings</b> and press <b>Link my Discord</b>. Your browser opens this page, and after you sign in your character is linked.</p></div>') + "</div>";
}

(async () => {
  try { me = await api("me"); } catch { me = { signedIn: false }; }
  who();
  route();
})();
</script></body></html>`;

export function page() {
  return new Response(PAGE, { headers: { "content-type": "text/html; charset=utf-8", "cache-control": "no-cache" } });
}
