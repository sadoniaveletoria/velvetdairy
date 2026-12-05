// Milkers Stats: the page inside Discord. Signs in through Discord, then shows the Milkers Network's dairies and players.
import { DiscordSDK } from "@discord/embedded-app-sdk";

const root = document.getElementById("app");
let token = "";
const history = [];

const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const n = v => Number(v || 0).toLocaleString();
const roleTag = r => ({ cow: "Cow", bull: "Bull", farmer: "Farmer", owner: "Owner" }[r] || r);

async function api(path, body) {
  const r = await fetch(`/api/${path}`, {
    method: body ? "POST" : "GET",
    headers: { "content-type": "application/json", ...(token ? { authorization: `Bearer ${token}` } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  });
  const j = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(j.error || `Something went wrong (${r.status}).`);
  return j;
}

function message(text) { root.innerHTML = `<div class="msg">${esc(text)}</div>`; }

async function start() {
  try {
    const { clientId } = await api("config");
    if (!clientId) return message("Milkers Stats isn't set up yet.");
    const sdk = new DiscordSDK(clientId);
    await sdk.ready();
    const { code } = await sdk.commands.authorize({ client_id: clientId, response_type: "code", state: "", prompt: "none", scope: ["identify"] });
    ({ access_token: token } = await api("token", { code }));
    await sdk.commands.authenticate({ access_token: token });
    go({ view: "home" }, true);
  } catch (e) {
    message(e.message || "Discord didn't sign you in.");
  }
}

// --- navigation
function go(to, fresh) {
  if (fresh) history.length = 0;
  history.push(to);
  show(to);
}
function back() { if (history.length > 1) { history.pop(); show(history[history.length - 1]); } }

async function show(to) {
  try {
    if (to.view === "home") return home(await api("home"));
    if (to.view === "search") return search(to.q, await api(`search?q=${encodeURIComponent(to.q)}`));
    if (to.view === "dairy") return dairy(await api(`dairy/${encodeURIComponent(to.id)}`));
    if (to.view === "player") return player(await api(`player/${encodeURIComponent(to.id)}`));
  } catch (e) {
    page(`<div class="msg">${esc(e.message)}</div>`);
  }
}

function page(body) {
  const q = history[history.length - 1]?.q || "";
  root.innerHTML = `<header>${history.length > 1 ? `<button class="back" data-back>‹ Back</button>` : ""}
    <div><h1>Milkers Stats</h1><div class="sub">Eorzea Milkers Network</div></div>
    <form class="search" data-search><input name="q" placeholder="Search dairies and players…" value="${esc(q)}" autocomplete="off"></form></header>${body}`;
}

root.addEventListener("click", e => {
  const t = e.target.closest("[data-back],[data-dairy],[data-player]");
  if (!t) return;
  if (t.dataset.back !== undefined) return back();
  if (t.dataset.dairy) return go({ view: "dairy", id: t.dataset.dairy });
  if (t.dataset.player) return go({ view: "player", id: t.dataset.player });
});
root.addEventListener("submit", e => {
  e.preventDefault();
  const q = new FormData(e.target).get("q").toString().trim();
  if (q.length >= 2) go({ view: "search", q });
});

// --- views
const empty = text => `<div class="empty">${esc(text)}</div>`;
const contractBar = pct => pct == null ? `<span class="muted">No contract this week</span>` : `<div class="muted">Contract ${pct}%</div><div class="bar"><i style="width:${pct}%"></i></div>`;

function home(d) {
  const cows = d.topCows.map((c, i) => `<div class="row link" data-player="${esc(c.id)}"><span class="rank">${i + 1}</span>
      <div class="grow"><div class="name">${esc(c.name)}</div><div class="muted">${esc(c.dairy)}${c.grade ? ` · Grade ${esc(c.grade)}` : ""}</div></div><span class="num">${n(c.milk)} oz</span></div>`).join("");
  const dairies = d.topDairies.map(x => `<div class="row link" data-dairy="${esc(x.id)}"><div class="grow"><div class="name">${esc(x.name)}</div>
      <div class="muted">Level ${x.level} · ${x.members} members${x.world ? ` · ${esc(x.world)}` : ""}</div>${contractBar(x.contract)}</div></div>`).join("");
  const last = d.lastWeek.map(c => `<div class="row link" data-player="${esc(c.id)}"><div class="grow"><div class="name">${esc(c.name)}</div>
      <div class="muted">${esc(c.dairy)}</div></div><span class="num">${n(c.milk)} oz</span></div>`).join("");
  page(`<div class="grid">
    <div class="card"><h2>Top cows this week</h2>${cows || empty("No milk given to a dairy yet this week.")}</div>
    <div class="card"><h2>Dairies</h2>${dairies || empty("No dairies yet.")}</div>
    <div class="card"><h2>Last week's best at each dairy</h2>${last || empty("Nobody reached 20 oz last week.")}</div></div>`);
}

function search(q, d) {
  const dairies = d.dairies.map(x => `<div class="row link" data-dairy="${esc(x.id)}"><div class="grow"><div class="name">${esc(x.name)}</div><div class="muted">${esc(x.world)}</div></div></div>`).join("");
  const players = d.players.map(p => `<div class="row link" data-player="${esc(p.id)}"><div class="grow"><div class="name">${esc(p.name)}</div>
      <div class="muted">${esc(p.dairy)}${p.world ? ` · ${esc(p.world)}` : ""}</div></div>${p.roles.map(r => `<span class="pill">${roleTag(r)}</span>`).join("")}</div>`).join("");
  page(`<div class="grid"><div class="card"><h2>Dairies</h2>${dairies || empty(`No dairy named like "${q}".`)}</div>
    <div class="card"><h2>Players</h2>${players || empty(`No player named like "${q}".`)}</div></div>`);
}

const tile = (v, label) => `<div class="tile"><b>${v}</b><span>${esc(label)}</span></div>`;

function dairy(d) {
  const levels = m => [m.roles.includes("cow") && `Cow ${m.cowLevel}`, m.roles.includes("bull") && `Bull ${m.bullLevel}`, (m.roles.includes("farmer") || m.owner) && `Farmer ${m.farmerLevel}`].filter(Boolean).join(" · ");
  const rows = d.members.map(m => `<tr class="link" data-player="${esc(m.id)}"><td><b>${esc(m.name)}</b> ${m.online ? `<span class="pill on">online</span>` : ""}</td>
      <td>${(m.owner ? ["owner"] : []).concat(m.roles.filter(r => r !== "owner")).map(r => `<span class="pill">${roleTag(r)}</span>`).join("")}</td>
      <td class="muted">${levels(m)}</td><td>${esc(m.grade)}</td><td class="num">${n(m.milk)} oz</td><td class="num">${m.seed} oz</td></tr>`).join("");
  const contracts = d.contracts.map(c => `<tr><td>${esc(c.week)}</td><td class="num">${n(c.done)} / ${n(c.need)} oz</td><td>${c.completed ? `<span class="pill on">filled</span>` : ""}</td></tr>`).join("");
  const cur = d.contracts[0];
  page(`<div class="hero"><div class="grow"><h2>${esc(d.name)}</h2><div class="muted">${[d.world, d.address, d.owner && `Owner ${d.owner}`].filter(Boolean).map(esc).join(" · ")}</div>
      ${d.description ? `<div style="margin-top:6px">${esc(d.description)}</div>` : ""}</div></div>
    <div class="tiles">${tile(`Level ${d.level}`, "Dairy level")}${tile(d.members.length, "Members")}${tile(d.online, "Online now")}${tile(d.stalls, "Stalls")}
      ${tile(cur ? `${n(cur.done)} / ${n(cur.need)}` : "—", "This week's contract (oz)")}${tile(`${d.cooler} / 20`, "Milk cooler")}${tile(`${d.labFound.length} / ${d.labTotal}`, "Lab discoveries")}</div>
    <div class="card" style="margin-bottom:14px"><h2>Herd this week</h2><table><tr><th>Name</th><th>Roles</th><th>Levels</th><th>Grade</th><th>Milk</th><th>Seed</th></tr>${rows}</table></div>
    <div class="grid"><div class="card"><h2>Contracts</h2>${contracts ? `<table>${contracts}</table>` : empty("No contracts yet.")}</div>
      <div class="card"><h2>Lab discoveries</h2>${d.labFound.length ? d.labFound.map(x => `<span class="pill">${esc(x)}</span>`).join(" ") : empty("Nothing found yet.")}</div></div>`);
}

const STAT_LABELS = [
  ["totalOz", "Milk made (oz)"], ["totalSeedOz", "Seed made (oz)"], ["bestSessionOz", "Best session (oz)"], ["stallSessions", "Stall sessions"],
  ["handSessions", "Hand milkings"], ["ordersFilled", "Orders filled"], ["bottlesSold", "Bottles sold"], ["coinsEarned", "Coins earned"],
  ["careTasks", "Care tasks"], ["dailiesDone", "Dailies done"], ["timesBred", "Times bred (cow)"], ["dayTimesBred", "Bred today (cow)"],
  ["calves", "Calves"], ["cowsBred", "Cows bred (bull)"], ["dayCowsBred", "Cows bred today (bull)"],
];

function player(p) {
  const stats = p.shared && p.stats
    ? `<div class="tiles">${STAT_LABELS.filter(([k]) => p.stats[k] != null).map(([k, l]) => tile(n(Math.round(p.stats[k] * 10) / 10), l)).join("")}</div>`
    : `<div class="card" style="margin-bottom:14px">${empty(p.hasStats ? `${p.name} keeps their lifetime stats private.` : `${p.name} hasn't shared stats yet (their plugin needs the newest update, and "Others can see my stats" turned on in Settings).`)}</div>`;
  page(`<div class="hero"><div class="grow"><h2>${esc(p.name)} ${p.online ? `<span class="pill on">online</span>` : ""}</h2>
      <div class="muted">${[p.world, p.dairy].filter(Boolean).map(esc).join(" · ")}</div>
      <div style="margin-top:6px">${p.roles.map(r => `<span class="pill">${roleTag(r)}</span>`).join("")}</div></div>
      <button class="back" data-dairy="${esc(p.dairyId)}">Open ${esc(p.dairy)}</button></div>
    <div class="tiles">${p.roles.includes("cow") ? tile(`Level ${p.cowLevel}`, `Cow · Grade ${p.grade || "?"}`) : ""}${p.roles.includes("bull") ? tile(`Level ${p.bullLevel}`, `Bull · Seed ${p.seedGrade || "?"}`) : ""}
      ${p.roles.includes("farmer") || p.roles.includes("owner") ? tile(`Level ${p.farmerLevel}`, "Farmer") : ""}
      ${tile(`${n(p.week.milk)} oz`, "Milk to the dairy this week")}${tile(`${p.week.seed} oz`, "Seed to the dairy this week")}${p.week.rank ? tile(`#${p.week.rank}`, "In the dairy this week") : ""}</div>
    <h2 style="font:700 15px Georgia,serif;color:var(--rose);margin:4px 0 10px">Lifetime</h2>${stats}`);
}

start();
