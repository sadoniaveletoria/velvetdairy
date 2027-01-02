// Eorzea Milkers Network: online count, dairy directory, roles and invites, shared stalls, buy orders and deliveries.
// Runs as a Cloudflare Worker with a D1 database (schema.sql). Every plugin install talks to it over HTTPS.
//
// Auth: each install makes a random id and secret key the first time. Requests send both
// (X-VD-Id / X-VD-Key); the server stores only a hash of the key and trusts it from then on.
//
// Roles, one dairy per player:
//   owner  registers their own estate (one dairy per address), invites farmers, cows and bulls, sets up stalls.
//          The owner is also a member with a play role (farmer, cow, bull or none).
//   farmer invites cows and bulls, hand milks.
//   cow    the milk game.   bull   joins; gameplay later.
//
// The server is the referee for anything between players: membership, who may invite whom, coins held for
// buy orders, in-person deliveries, and daily caps, so a modified plugin can't flood other players.

const ONLINE_WINDOW = 180;          // seconds since the last heartbeat that still counts as online
const HEARTBEAT_MIN = 20;           // ignore heartbeats faster than this (except when something changed)
const LISTING_MAX_AGE = 30 * 86400; // dairies nobody played in (and the owner didn't edit) for 30 days drop out of the directory
// A dairy stays listed while it's in use: edited by its owner, or any member played in the last 30 days
const LISTED = `(d.updated >= ?1 OR EXISTS (SELECT 1 FROM memberships lm JOIN installs li ON li.id = lm.install WHERE lm.dairy_id = d.id AND li.last_seen >= ?1))`;
const ORDER_TTL = 7 * 86400;        // unfilled buy orders expire after a week (coins go back)
const INVITE_TTL = 7 * 86400;
const MAX_OPEN_ORDERS = 5;
const MAX_ORDER_OZ = 400;   // the biggest farmer tank: a farmer delivers an order in one go
const MIN_COINS_PER_OZ = 1;
const MAX_COINS_PER_OZ = 40;        // twice the best creamery price, so orders can't be used to hand out coins
const DAILY_POST_COINS = 3000;      // coins one install can put into buy orders per day
// How much milk a farmer can deliver to other dairies a day (buy orders and drop-offs together), by farmer level
const DELIVER_OZ_BASE = 30, DELIVER_OZ_PER_LEVEL = 2;   // 30 oz at level 1, 128 at 50, 228 at 100 (from plugin 0.9.99.23)
const DELIVER_OZ_PER_LEVEL_OLD = 5;                     // older plugins: 275 at 50, 525 at 100
const deliverCap = (level, version) => DELIVER_OZ_BASE + (onNewRules(version, SMALL_DELIVER_VERSION) ? DELIVER_OZ_PER_LEVEL : DELIVER_OZ_PER_LEVEL_OLD) * (Math.max(1, Math.min(100, Math.floor(Number(level) || 1))) - 1);
const DELIVERIES_PER_DAY = 10;      // drop-offs and buy orders filled, together, a day per farmer
const DELIVER_PAY = 0.25;           // a drop-off pays the farmer this much of the milk's grade price an oz (the Grand Creamery pays)
const MAX_STALLS = 6;
const MAX_MEMBERS = 40;
const GRADES = 5;
const PLAY_ROLES = ["farmer", "cow", "bull", "none"];

// Dairy levels
const MAX_LEVEL = 20;
const MEMBER_DAILY_XP = 300;        // dairy XP one member can add per day from activity in the dairy
const XP_PER_BEAT = 60;             // most dairy XP one heartbeat can carry
const DELIVERY_XP_PER_OZ = 3;       // a filled buy order gives the dairy it was delivered to this much
const DELIVERER_XP_PER_OZ = 1;      // and the deliverer's own dairy this much
const MAX_DONATION = 100000;
const DAILY_DONATION = 20000;   // coins one install can give its dairy's fund a day
const TIER_PRICE = [0, 0, 300, 1000, 2500];   // fund coins to raise a stall to this tier (150, 400, 900 before 0.9.99)
const LEADERBOARD_SIZE = 20;
const GRADE_PRICE = [6, 8, 10, 12, 14];   // coins per oz the dairy pays a cow, by grade (C..S+)
const PAY_PER_LEVEL = 0.02;         // each dairy level adds 2% to what it pays
const FARMER_CUT = 0.25;            // a farmer gets this share of what the cow was paid for a hand milking
const FARMER_CUT_BIG = 0.30, FARMER_CUT_BIG_LEVEL = 45;   // ...and this much from farmer level 45
const COW_DAILY_HAND_OZ = 800;
const MAX_TAKE_OZ = 400;   // the biggest farmer tank (Catalog.FarmerTankSizes): Fill up can take that much at once
// Baked treats members buy off their dairy's shelf: item -> default price and the owner's allowed range (coins each).
// Halved in 0.9.99.14 to match cow pay since 0.9.99 (the daily quota); a price set higher before is held to the new most.
// The order matters: a "fed" notice carries the item's place here, and the plugin reads it from Catalog.ShelfOrder
// (test/run.mjs checks they match). New items go at the end.
const SHELF_ITEMS = {
  cookies: { name: "Butter cookies", price: 20, min: 5, max: 75 },
  buns: { name: "Cream buns", price: 35, min: 8, max: 125 },
  cheese: { name: "Cheese", price: 12, min: 2, max: 50 },   // new items go at the end: fed notices carry the item's place here
  cake: { name: "Honey cream cakes", price: 55, min: 10, max: 200 },
  tart: { name: "Velvet tarts", price: 80, min: 15, max: 300 },
  crullers: { name: "Honey crullers", price: 20, min: 5, max: 80, lab: true },
  scones: { name: "Oat scones", price: 20, min: 5, max: 80, lab: true },
  milktea: { name: "Milk tea", price: 22, min: 6, max: 88, lab: true },
  shortbread: { name: "Shortbread", price: 24, min: 6, max: 96, lab: true },
  studhoney: { name: "Stud's honey", price: 45, min: 10, max: 150, lab: true },   // lab discoveries from here on
  creampuffs: { name: "Cream puffs", price: 29, min: 7, max: 116, lab: true },
  clovertarts: { name: "Clover tarts", price: 31, min: 8, max: 124, lab: true },
  cinnamon: { name: "Cinnamon rolls", price: 33, min: 8, max: 132, lab: true },
  custard: { name: "Warm custard", price: 38, min: 9, max: 150, lab: true },
  eclairs: { name: "Velvet eclairs", price: 42, min: 10, max: 170, lab: true },
  spicedloaf: { name: "Spiced loaf", price: 46, min: 12, max: 186, lab: true },
  sorbet: { name: "Melon sorbet", price: 51, min: 12, max: 204, lab: true },
  pillowcakes: { name: "Pillow cakes", price: 56, min: 14, max: 222, lab: true },
  toffee: { name: "Honeycomb toffee", price: 60, min: 15, max: 242, lab: true },
  heartypie: { name: "Hearty pie", price: 64, min: 16, max: 258, lab: true },
  cordial: { name: "Rose cordial", price: 69, min: 17, max: 276, lab: true },
  brulee: { name: "Creme brulee", price: 78, min: 20, max: 312, lab: true },
  souffle: { name: "Golden souffle", price: 83, min: 20, max: 332, lab: true },
  pavlova: { name: "Starfruit pavlova", price: 92, min: 22, max: 366, lab: true },
  truffles: { name: "Midnight truffles", price: 98, min: 24, max: 390, lab: true },
  weddingcake: { name: "Velvet wedding cake", price: 105, min: 26, max: 420, lab: true },
};
const SHELF_BAKER_SHARE = 0.8;      // the rest goes to the dairy fund
const SHELF_MAX_STOCK = 200;        // per item per dairy      // delivering a buy order in person at the buyer's public area pays 10% more
const CLEAN_SECONDS = 3600;         // a cleaned stall stays fresh this long
const CLEAN_EVERY = 7200;           // and can be cleaned again 2 hours after its last clean, once it's been used
const GROOM_COOLDOWN = 900;         // one groom per farmer per cow every 15 minutes
const FEED_COOLDOWN = 900;
// The dairy's feed bin: farmers feed from it as often as they like (one feed per cow every 15 minutes). The owner unlocks
// better feed with the fund once the dairy is high enough. Wheat grain is there from the start. Order = the plugin's.
const FEED_BIN = {
  hay: { name: "Wheat grain", level: 1, price: 0 },
  grain: { name: "Sweet grain", level: 3, price: 1500 },          // 2,000 / 6,000 / 15,000 / 35,000 before 0.9.99
  honeyoats: { name: "Honey oats", level: 6, price: 4000 },
  premium: { name: "Velvet blend", level: 10, price: 9000 },
  goldenmash: { name: "Golden mash", level: 15, price: 20000 },
  labmash: { name: "Lab mash", level: 1, price: 0, lab: true },   // discovered in the Experimental lab, never bought
};
// The Velvet pump: everyone's milk and seed in the dairy +15% for 2 hours, paid from the fund (dairy level 5 and up)
const PUMP_COST = 1000, PUMP_SECONDS = 2 * 3600, PUMP_LEVEL = 5;   // 2,500 before 0.9.99: too dear for small dairies
// A creamery or visitor order delivered pays the farmer, and the farmer's dairy fund this much per oz too
const ORDER_FUND_PER_OZ = 2;
const QUOTA_MILK = [1, 50], QUOTA_SEED = [0.1, 8.5];   // typed-in quotas: oz of milk a day for a cow, oz of seed for a bull          // a farmer can feed each cow or bull from the shelf once every 15 minutes
// Developer (same phrase hash as the plugin's dev mode)
const DEV_KEY_HASH = "7d4e0a8c4a26de8d2843e2a563f667d74beda3b81ffa447c22bd40d93b5af76f";
// Weekly contracts
// Weekly contract size: 60 oz for each cow or bull who played in the last week, plus 20 a dairy level (200 to 1,500:
// about 4 trips with the biggest farmer tank), so a small dairy can finish its own. (120 + 30 a level, up to 3,500, in
// 0.9.99 to 0.9.99.7; 600 + 150 a level earlier in 0.9.99; 1,500 + 250 a level before.)
const CONTRACT_OZ_PER_PRODUCER = 60, CONTRACT_OZ_PER_LEVEL = 20, CONTRACT_NEED_MIN = 200, CONTRACT_NEED_MAX = 1500;
const BELL_GAP = 3600;               // a dairy's feeding bell rings at most once an hour

/** The weekend milk contest: all of Saturday and Sunday (UTC). Milk pumped into a dairy's tank then also fills its contract. */
const contestOn = (t = now(), env = null) =>
  env?.CONTEST === "on" ? true : env?.CONTEST === "off" ? false : [0, 6].includes(new Date(t * 1000).getUTCDay());

/** When the next (or current) contest starts and ends (unix seconds). */
function contestWindow(t = now()) {
  const d = new Date(t * 1000);
  const day = d.getUTCDay();
  const start = Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate()) / 1000 - (day === 0 ? 1 : day === 6 ? 0 : -(6 - day)) * 86400;
  return { start, end: start + 2 * 86400 };
}
const CONTRACT_MAX_OZ = 1200;       // most one shipment can carry
const CONTRACT_XP_PER_OZ = 1.5, CONTRACT_FUND_PER_OZ = 6;   // 4 coins an oz before 0.9.99             // most milk a farmer or owner can carry out of the tank at once
const PUMP_PER_BEAT = 120;          // most oz one heartbeat can add to the dairy tank
const MEMBER_DAILY_PUMP = 1500;     // most oz one member can add to a dairy tank per day
// A bull's seed works like milk, but there's far less of it (15% of milk's speed at C, up to a fifth at S+), and each oz pays 5x
const SEED_PER_BEAT = 24;
const MEMBER_DAILY_SEED = 300;
const SEED_PRICE_MULT = 5;   // the plugin's DairyGame.SeedPriceMult: seed pays this many times milk's price
const SEED_DAILY_HAND_OZ = 160;
const CREAMERY_HERE_WINDOW = 120;  // seconds: someone counts as "at the creamery" this long after their last check-in there
const SEED_TANK_GRADE = -1;         // the dairy's seed tank is its own dairy_tank row

// Each public world's data center, so a listing shows the right one even if an older plugin saved the wrong one
const DC_WORLDS = {
  Aether: "Adamantoise Cactuar Faerie Gilgamesh Jenova Midgardsormr Sargatanas Siren",
  Crystal: "Balmung Brynhildr Coeurl Diabolos Goblin Malboro Mateus Zalera",
  Primal: "Behemoth Excalibur Exodus Famfrit Hyperion Lamia Leviathan Ultros",
  Dynamis: "Cuchulainn Golem Halicarnassus Kraken Maduin Marilith Rafflesia Seraph",
  Chaos: "Cerberus Louisoix Moogle Omega Phantom Ragnarok Sagittarius Spriggan",
  Light: "Alpha Lich Odin Phoenix Raiden Shiva Twintania Zodiark",
  Shadow: "Innocence Pixie Titania Tycoon",
  Materia: "Bismarck Ravana Sephirot Sophia Zurvan",
  Elemental: "Aegis Atomos Carbuncle Garuda Gungnir Kujata Tonberry Typhon",
  Gaia: "Alexander Bahamut Durandal Fenrir Ifrit Ridill Tiamat Ultima",
  Mana: "Anima Asura Chocobo Hades Ixion Masamune Pandaemonium Titan",
  Meteor: "Belias Mandragora Ramuh Shinryu Unicorn Valefor Yojimbo Zeromus",
};
const DC_OF = Object.fromEntries(Object.entries(DC_WORLDS).flatMap(([dc, ws]) => ws.split(" ").map(w => [w.toLowerCase(), dc])));
const dcFor = (worldName, saved) => DC_OF[String(worldName || "").toLowerCase()] || saved || "";

const INVITE_ROLES = ["farmer", "cow", "bull"];
const ROLE_ORDER = ["cow", "farmer", "bull"];

// A member can hold several roles at once; they're stored as "cow,farmer,bull" ("none" or "" for none).
const roleList = r => ROLE_ORDER.filter(x => String(r || "").split(",").includes(x));
const hasRole = (mem, r) => !!mem && roleList(mem.role).includes(r);
const roleText = list => list.length ? list.join(",") : "none";
const primaryRole = r => roleList(r)[0] || "none";

// Cow and bull are the player's own (they add them to themselves): they hold in every dairy they're in. Farmer is a job
// a dairy gives you, so it stays per dairy.
const SELF_ROLES = ["cow", "bull"];

/** Make every dairy of theirs carry the same cow and bull roles (the union of what their rows have). */
async function syncSelfRoles(env, install, rows = null) {
  rows = rows || (await env.DB.prepare("SELECT dairy_id, role FROM memberships WHERE install = ?").bind(install).all()).results;
  if (rows.length < 2) return;
  const own = SELF_ROLES.filter(r => rows.some(x => roleList(x.role).includes(r)));
  const fix = rows.filter(x => own.some(r => !roleList(x.role).includes(r)));
  if (!fix.length) return;
  await env.DB.batch(fix.map(x => env.DB.prepare("UPDATE memberships SET role = ? WHERE install = ? AND dairy_id = ?")
    .bind(roleText(roleList(roleList(x.role).concat(own).join(","))), install, x.dairy_id)));
}
/** SQL test for "this member has role ?" on members.role */
const ROLE_SQL = "(',' || role || ',') LIKE '%,' || ? || ',%'";

export default {
  async fetch(request, env) {
    try {
      return await route(request, env);
    } catch (e) {
      if (e instanceof HttpError) return json({ error: e.message }, e.status);
      console.log("error", (e && e.stack) || e);
      return json({ error: "Server error." }, 500);
    }
  },
};

class HttpError extends Error {
  constructor(status, message) {
    super(message);
    this.status = status;
  }
}

const fail = (status, message) => { throw new HttpError(status, message); };
const now = () => Math.floor(Date.now() / 1000);
// The daily reset is midnight Central time (America/Chicago, so it moves with daylight saving)
const DAY_TZ = "America/Chicago";
const dayFmt = new Intl.DateTimeFormat("en-CA", { timeZone: DAY_TZ, year: "numeric", month: "2-digit", day: "2-digit" });
const today = () => dayFmt.format(new Date());

function json(data, status = 200) {
  return new Response(JSON.stringify(data), { status, headers: { "content-type": "application/json" } });
}

async function body(request) {
  try {
    return await request.json();
  } catch {
    fail(400, "Bad request.");
  }
}

async function sha256(text) {
  const bytes = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(text));
  return [...new Uint8Array(bytes)].map(b => b.toString(16).padStart(2, "0")).join("");
}

function randomId() {
  const b = new Uint8Array(12);
  crypto.getRandomValues(b);
  return [...b].map(x => x.toString(16).padStart(2, "0")).join("");
}

/** Plain text, no control characters, trimmed to a length. */
function clean(value, max) {
  return String(value ?? "").replace(/[\u0000-\u001f\u007f]/g, "").trim().slice(0, max);
}

function int(value, min, max, what) {
  const n = Number(value);
  if (!Number.isInteger(n) || n < min || n > max) fail(400, `Bad ${what}.`);
  return n;
}

function num(value, what) {
  const n = Number(value);
  if (!Number.isFinite(n) || Math.abs(n) > 100000) fail(400, `Bad ${what}.`);
  return n;
}

function houseId(value) {
  const s = String(value ?? "");
  if (!/^[0-9]{1,20}$/.test(s) || s === "0") fail(400, "Bad address.");
  return s;
}

/**
 * Total XP needed to reach a dairy level. Since 0.9.99 the top levels are steeper (400 + 250 a level + 40 x (level - 1)^2:
 * 5,700 to level 6, 20,760 to 10, 134,710 to 20), so big dairies don't race to 20 while small ones still move.
 */
function xpToReach(level, old = false) {
  let total = 0;
  for (let l = 1; l < level; l++) total += 400 + 250 * (l - 1) + (old ? 0 : 40 * (l - 1) ** 2);
  return total;
}
function levelFor(xp, old = false) {
  let l = 1;
  while (l < MAX_LEVEL && xp >= xpToReach(l + 1, old)) l++;
  return l;
}
/** A dairy never loses a level it had: the level it had under the old curve is kept as a floor (made the first time it's read). */
function levelWithFloor(xp, floor) {
  return Math.max(levelFor(xp), floor ?? levelFor(xp, true));
}
/** Stalls aren't limited by level any more, only by the fund (and a sanity cap). */
const STALL_CAP = 16;
const stallSlots = () => STALL_CAP;
/** Best stall tier allowed: 2 at first, 3 from level 5, 4 from level 12. */
const maxTier = level => level >= 12 ? 4 : level >= 5 ? 3 : 2;
/** Fund coins for the next stall: the first is free, then they climb fast (500, 2,000, 4,500, 8,000, 12,500...). */
const stallPrice = count => 500 * count * count;
/** Monday (UTC) of this week, e.g. "2026-11-02". */
function weekKey(date = new Date()) {
  const d = new Date(Date.UTC(date.getUTCFullYear(), date.getUTCMonth(), date.getUTCDate()));
  d.setUTCDate(d.getUTCDate() - ((d.getUTCDay() + 6) % 7));
  return d.toISOString().slice(0, 10);
}

async function progressOf(env, dairyId) {
  const p = await env.DB.prepare("SELECT p.*, f.level AS level_floor FROM dairy_progress p LEFT JOIN dairy_level_floor f ON f.dairy_id = p.dairy_id WHERE p.dairy_id = ?").bind(dairyId).first();
  const xp = p?.xp || 0;
  let floor = p?.level_floor;
  if (floor == null) {
    floor = levelFor(xp, true);
    await env.DB.prepare("INSERT OR IGNORE INTO dairy_level_floor (dairy_id, level) VALUES (?, ?)").bind(dairyId, floor).run();
  }
  return { xp, fund: p?.fund || 0, weekXp: p && p.week === weekKey() ? p.week_xp : 0, level: levelWithFloor(xp, floor) };
}

function addXpStmt(env, dairyId, amount) {
  return env.DB.prepare(`
    INSERT INTO dairy_progress (dairy_id, xp, week, week_xp) VALUES (?, ?, ?, ?)
    ON CONFLICT(dairy_id) DO UPDATE SET
      xp = xp + excluded.xp,
      week_xp = CASE WHEN week = excluded.week THEN week_xp + excluded.week_xp ELSE excluded.week_xp END,
      week = excluded.week`).bind(dairyId, amount, weekKey(), amount);
}

/** Takes coins out of a dairy's fund; false when there aren't enough. */
async function spendFund(env, dairyId, coins) {
  if (coins <= 0) return true;
  const r = await env.DB.prepare("UPDATE dairy_progress SET fund = fund - ? WHERE dairy_id = ? AND fund >= ? RETURNING fund")
    .bind(coins, dairyId, coins).first();
  return !!r;
}

const isHash = v => /^[0-9a-f]{64}$/.test(String(v ?? ""));

// ---------------------------------------------------------------- auth

async function auth(request, env) {
  const id = request.headers.get("X-VD-Id") || "";
  const key = request.headers.get("X-VD-Key") || "";
  if (!/^[0-9a-f]{32}$/.test(id) || !/^[0-9a-f]{64}$/.test(key)) fail(401, "Missing id.");
  // Cloudflare's rate limits (when set up in wrangler.toml): per install, far above what the plugin sends
  if (env.LIMITER && !(await env.LIMITER.limit({ key: id })).success) fail(429, "Too many requests. Wait a moment.");
  const hash = await sha256(key);
  let row = await env.DB.prepare("SELECT * FROM installs WHERE id = ?").bind(id).first();
  if (!row) {
    // A new install is free to make, so only a few a minute from one address
    const ip = request.headers.get("CF-Connecting-IP") || "";
    if (env.NEW_INSTALLS && ip && !(await env.NEW_INSTALLS.limit({ key: ip })).success) fail(429, "Too many new installs from here. Wait a minute.");
    const t = now();
    await env.DB.prepare("INSERT INTO installs (id, key_hash, created, last_seen) VALUES (?, ?, ?, 0)").bind(id, hash, t).run();
    row = await env.DB.prepare("SELECT * FROM installs WHERE id = ?").bind(id).first();
  } else if (row.key_hash !== hash) {
    fail(401, "Wrong key.");
  }
  if (row.banned) fail(403, "This install is blocked from the network.");
  return row;
}

// ---------------------------------------------------------------- routes

async function route(request, env) {
  const url = new URL(request.url);
  const path = url.pathname.replace(/\/+$/, "");
  const method = request.method;

  if (method === "GET" && path === "/v1/stats") return json(await stats(env));
  // The Discord bot hands out Lodestone restore codes too. It has no install, only the shared bot key.
  if (method === "POST" && path === "/v1/bot/restore/start") return json(await botRestoreStart(env, request));
  if (method === "POST" && path === "/v1/bot/restore/verify") return json(await botRestoreVerify(env, request));

  // Milkers Stats, the public stats website (Discord sign-in, not a plugin install)
  if (path === "/stats" || path.startsWith("/stats/")) return await statsRoute(request, env, url, path);

  const me = await auth(request, env);
  // Expired buy orders are refunded at most once a minute (per instance), not on every request
  if (Date.now() >= nextOrderExpiry || globalThis.VD_NO_MEMO) {
    nextOrderExpiry = Date.now() + 60000;
    await expireOrders(env);
  }
  // Dairies with no progress for 30 days are closed, checked at most once an hour (per instance)
  if (Date.now() >= nextDairyPurge || globalThis.VD_NO_MEMO) {
    nextDairyPurge = Date.now() + 3600000;
    await purgeIdleDairies(env);
  }

  const routes = [
    ["POST", /^\/v1\/heartbeat$/, () => heartbeat(env, me, request)],
    // Which character this save last played as (the plugin asks once, to hand a pre-update save to the right character)
    ["GET", /^\/v1\/whoami$/, () => ({ charHash: me.char_hash || null })],
    ["GET", /^\/v1\/dairies$/, () => listDairies(env, me)],
    ["GET", /^\/v1\/dairy\/mine$/, () => myDairy(env, me)],
    ["GET", /^\/v1\/dairies\/([A-Za-z0-9_-]{1,64})\/(?:here|details)$/, m => whoIsHere(env, me, m[1])],
    ["GET", /^\/v1\/scan\/([^/]{1,80})\/([^/]{1,80})$/, m => scanPlayer(env, me, decodeURIComponent(m[1]), decodeURIComponent(m[2]))],
    ["PUT", /^\/v1\/dairy$/, () => putDairy(env, me, request)],
    ["DELETE", /^\/v1\/dairy$/, () => deleteDairy(env, me)],
    ["POST", /^\/v1\/invites$/, () => invite(env, me, request)],
    ["POST", /^\/v1\/invites\/(\d+)\/accept$/, m => acceptInvite(env, me, Number(m[1]), request)],
    ["POST", /^\/v1\/invites\/(\d+)\/decline$/, m => declineInvite(env, me, Number(m[1]))],
    ["DELETE", /^\/v1\/invites\/(\d+)$/, m => cancelInvite(env, me, Number(m[1]))],
    ["POST", /^\/v1\/members\/leave$/, () => leave(env, me)],
    ["POST", /^\/v1\/dairy\/active$/, () => switchDairy(env, me, request)],
    ["POST", /^\/v1\/dairy\/home$/, () => setHome(env, me, request)],
    ["GET", /^\/v1\/dairy\/tank-rules$/, () => tankRules(env, me)],
    ["POST", /^\/v1\/dairy\/tank-rules$/, () => setTankRule(env, me, request)],
    ["POST", /^\/v1\/applications$/, () => apply(env, me, request)],
    ["DELETE", /^\/v1\/applications\/(\d+)$/, m => withdrawApplication(env, me, Number(m[1]))],
    ["GET", /^\/v1\/dairy\/applications$/, () => dairyApplications(env, me)],
    ["POST", /^\/v1\/dairy\/applications\/(\d+)\/accept$/, m => acceptApplication(env, me, Number(m[1]), request)],
    ["POST", /^\/v1\/dairy\/applications\/(\d+)\/deny$/, m => denyApplication(env, me, Number(m[1]))],
    ["PUT", /^\/v1\/dairy\/applying$/, () => setApplying(env, me, request)],
    ["DELETE", /^\/v1\/members\/([0-9a-f]{32})$/, m => removeMember(env, me, m[1])],
    ["PUT", /^\/v1\/members\/([0-9a-f]{32})\/role$/, m => setRole(env, me, m[1], request)],
    ["POST", /^\/v1\/members\/([0-9a-f]{32})\/roles$/, m => changeRoles(env, me, m[1], request)],
    ["POST", /^\/v1\/stalls$/, () => addStall(env, me, request)],
    ["DELETE", /^\/v1\/stalls\/([0-9a-f]{24})$/, m => removeStall(env, me, m[1])],
    ["PUT", /^\/v1\/stalls\/([0-9a-f]{24})$/, m => moveStall(env, me, m[1], request)],
    ["POST", /^\/v1\/stalls\/([0-9a-f]{24})\/tier$/, m => upgradeStall(env, me, m[1], request)],
    ["POST", /^\/v1\/stalls\/([0-9a-f]{24})\/clean$/, m => cleanStall(env, me, m[1])],
    ["POST", /^\/v1\/stalls\/([0-9a-f]{24})\/breeding$/, m => setBreedingStall(env, me, m[1], request)],
    ["POST", /^\/v1\/stalls\/([0-9a-f]{24})\/breed$/, m => breedAtStall(env, me, m[1])],
    ["POST", /^\/v1\/stalls\/([0-9a-f]{24})\/load$/, m => loadBreedingStall(env, me, m[1])],
    ["POST", /^\/v1\/stalls\/([0-9a-f]{24})\/unload$/, m => unloadBreedingStall(env, me, m[1])],
    ["GET", /^\/v1\/seed\/market$/, () => seedMarket(env, me)],
    ["POST", /^\/v1\/seed\/sell$/, () => sellSeed(env, me, request)],
    ["POST", /^\/v1\/seed\/sales\/(\d+)\/buy$/, m => buySeed(env, me, Number(m[1]), request)],
    ["POST", /^\/v1\/seed\/sales\/(\d+)\/close$/, m => closeSeedSale(env, me, Number(m[1]))],
    ["POST", /^\/v1\/groom$/, () => groom(env, me, request)],
    ["PUT", /^\/v1\/blocks$/, () => putBlocks(env, me, request)],
    ["POST", /^\/v1\/musk$/, () => applyMusk(env, me, request)],
    ["GET", /^\/v1\/season$/, () => seasonView(env, me)],
    ["POST", /^\/v1\/season\/pour$/, () => seasonPour(env, me, request)],
    ["GET", /^\/v1\/lab$/, () => labView(env, me)],
    ["POST", /^\/v1\/lab\/try$/, () => labTry(env, me, request)],
    ["GET", /^\/v1\/shelf$/, () => shelfView(env, me)],
    ["POST", /^\/v1\/shelf\/stock$/, () => shelfStock(env, me, request)],
    ["POST", /^\/v1\/shelf\/buy$/, () => shelfBuy(env, me, request)],
    ["POST", /^\/v1\/shelf\/feed$/, () => shelfFeed(env, me, request)],
    ["POST", /^\/v1\/feedbin\/feed$/, () => binFeed(env, me, request)],
    ["POST", /^\/v1\/dairy\/feedbin\/([a-z]+)$/, m => buyFeedBin(env, me, m[1])],
    ["POST", /^\/v1\/dairy\/pump$/, () => startPump(env, me)],
    ["PUT", /^\/v1\/members\/([0-9a-f]{32})\/quota$/, m => setQuota(env, me, m[1], request)],
    ["POST", /^\/v1\/dev\/bots$/, () => setBots(env, me, request)],
    ["POST", /^\/v1\/dev\/bots\/([0-9a-f]{32})\/milk$/, m => milkBot(env, me, m[1])],
    ["POST", /^\/v1\/dev\/testdairy$/, () => setTestDairy(env, me, request)],
    ["POST", /^\/v1\/dev\/testdairy\/stall$/, () => addTestStall(env, me, request)],
    ["GET", /^\/v1\/pantry$/, () => pantryView(env, me)],
    ["POST", /^\/v1\/pantry\/add$/, () => pantryAdd(env, me, request)],
    ["POST", /^\/v1\/pantry\/take$/, () => pantryTake(env, me, request)],
    ["PUT", /^\/v1\/shelf\/price$/, () => shelfPrice(env, me, request)],
    ["PUT", /^\/v1\/dairy\/private$/, () => putPrivate(env, me, request)],
    ["DELETE", /^\/v1\/dairy\/private$/, () => deletePrivate(env, me)],
    ["GET", /^\/v1\/orders\/board$/, () => orderBoard(env, me)],
    ["GET", /^\/v1\/orders\/mine$/, () => myOrders(env, me)],
    ["POST", /^\/v1\/orders$/, () => postOrder(env, me, request)],
    ["GET", /^\/v1\/dairies\/([0-9a-f]{24})\/orders$/, m => dairyOrders(env, me, m[1])],
    ["DELETE", /^\/v1\/orders\/(\d+)$/, m => cancelOrder(env, me, Number(m[1]))],
    ["POST", /^\/v1\/orders\/(\d+)\/fill$/, m => fillOrder(env, me, Number(m[1]), request)],
    ["POST", /^\/v1\/dairy\/fund$/, () => donate(env, me, request)],
    ["POST", /^\/v1\/dairy\/tank\/take$/, () => takeFromTank(env, me, request)],
    ["POST", /^\/v1\/cooler\/fill$/, () => fillCooler(env, me, request)],
    ["GET", /^\/v1\/visit\/herd$/, () => visitHerd(env, me)],
    ["POST", /^\/v1\/dairy\/visitor-care$/, () => setVisitorCare(env, me, request)],
    ["POST", /^\/v1\/cooler\/take$/, () => takeCooler(env, me)],
    ["POST", /^\/v1\/handpay$/, () => handPay(env, me, request)],
    ["POST", /^\/v1\/dairy\/notice$/, () => postNotice(env, me, request)],
    ["GET", /^\/v1\/player$/, () => lookupPlayer(env, new URL(request.url))],
    ["POST", /^\/v1\/dairy\/contract\/ship$/, () => shipToContract(env, me, request)],
    ["POST", /^\/v1\/carry\/use$/, () => useCarried(env, me, request)],
    ["POST", /^\/v1\/deliver$/, () => deliverHere(env, me, request)],
    ["POST", /^\/v1\/deliver-seed$/, () => deliverSeedHere(env, me, request)],
    ["POST", /^\/v1\/dairy\/needs$/, () => setNeeds(env, me, request)],
    ["POST", /^\/v1\/discord\/link$/, () => discordLinkStart(env, me, request)],
    ["GET", /^\/v1\/discord\/link$/, () => discordLinkStatus(env, me, request)],
    ["POST", /^\/v1\/discord\/unlink$/, () => discordUnlink(env, me)],
    ["PUT", /^\/v1\/dev\/creamery$/, () => setCreamery(env, request)],
    ["DELETE", /^\/v1\/dev\/creamery\/(\d)$/, m => removeCreamery(env, request, Number(m[1]))],
    ["GET", /^\/v1\/leaderboard$/, () => leaderboard(env, me)],
    ["GET", /^\/v1\/inbox$/, () => inbox(env, me)],
    ["POST", /^\/v1\/inbox\/claim$/, () => claim(env, me)],
    ["POST", /^\/v1\/backup$/, () => putBackup(env, me, request)],
    ["GET", /^\/v1\/backup$/, () => getBackup(env, me)],
    ["GET", /^\/v1\/restore\/available$/, () => restoreAvailable(env, me)],
    ["POST", /^\/v1\/restore\/start$/, () => restoreStart(env, me, request)],
    ["POST", /^\/v1\/restore\/check$/, () => restoreCheck(env, me, request)],
    ["POST", /^\/v1\/restore\/redeem$/, () => restoreRedeem(env, me, request)],
    ["POST", /^\/v1\/rekey$/, () => rekey(env, me, request)],
  ];
  for (const [verb, re, fn] of routes) {
    const m = method === verb && path.match(re);
    if (m) return json(await fn(m));
  }
  fail(404, "Not found.");
}

// ---------------------------------------------------------------- helpers

/**
 * The dairy a player is playing in now (they can belong to several, and own one): the one they last switched to or
 * stood in, else the one they own, else the first they joined. Everything "your dairy" means this one.
 */
async function membership(env, install) {
  return await env.DB.prepare(
    `SELECT m.*, d.owner = m.install AS is_owner, d.name AS dairy_name FROM memberships m JOIN dairies d ON d.id = m.dairy_id
     LEFT JOIN active_dairy a ON a.install = m.install
     WHERE m.install = ? ORDER BY COALESCE(m.dairy_id = a.dairy_id, 0) DESC, (d.owner = m.install) DESC, m.joined LIMIT 1`)
    .bind(install).first();
}

/** Their membership of this one dairy, if any. */
async function membershipIn(env, install, dairyId) {
  return await env.DB.prepare(
    "SELECT m.*, d.owner = m.install AS is_owner, d.name AS dairy_name FROM memberships m JOIN dairies d ON d.id = m.dairy_id WHERE m.install = ? AND m.dairy_id = ?")
    .bind(install, dairyId).first();
}

/** Every dairy a player belongs to, for switching between them (and which is their home dairy). */
async function myDairies(env, install) {
  const home = await homeOf(env, install);
  return (await env.DB.prepare(
    "SELECT m.dairy_id, m.role, d.name, d.owner = m.install AS is_owner FROM memberships m JOIN dairies d ON d.id = m.dairy_id WHERE m.install = ? ORDER BY (d.owner = m.install) DESC, m.joined")
    .bind(install).all()).results.map(r => ({ id: r.dairy_id, name: r.name, isOwner: !!r.is_owner, role: primaryRole(r.role), roles: roleList(r.role), home: r.dairy_id === home?.dairyId }));
}

// ----- Home dairy: a player in several dairies gets weekly awards and contract shares only from their home dairy
// (they still help the others with milk and care). Until they pick one it's the dairy they own, else the one they joined first.
const HOME_WAIT = 7 * 86400;   // a home dairy can be changed once a week

// Home dairy and the need bonus start with 0.9.99.22: players on older plugins keep the old rules until they update
// (awards and shares from every dairy they're in, no bonus).
const NEW_RULES_VERSION = [0, 9, 99, 22];
function onNewRules(version, since = NEW_RULES_VERSION) {
  const v = String(version || "").split(".").map(n => parseInt(n, 10) || 0);
  for (let i = 0; i < since.length; i++) {
    if ((v[i] || 0) !== since[i]) return (v[i] || 0) > since[i];
  }
  return true;
}
const SMALL_DELIVER_VERSION = [0, 9, 99, 23];   // the 2 oz a level delivery limit starts with 0.9.99.23

async function homeOf(env, install) {
  const r = await env.DB.prepare(`SELECT h.dairy_id, h.set_at FROM home_dairy h JOIN memberships m ON m.install = h.install AND m.dairy_id = h.dairy_id WHERE h.install = ?`).bind(install).first();
  if (r) return { dairyId: r.dairy_id, setAt: r.set_at, picked: true };
  const d = await env.DB.prepare(`SELECT m.dairy_id FROM memberships m JOIN dairies d ON d.id = m.dairy_id WHERE m.install = ? ORDER BY (d.owner = m.install) DESC, m.joined, m.rowid LIMIT 1`).bind(install).first();
  return d ? { dairyId: d.dairy_id, setAt: 0, picked: false } : null;
}

/** Of these installs, the ones whose home dairy is this one (or who are on an older plugin: every dairy counts for them). */
async function homeHere(env, dairyId, installs) {
  const out = new Set();
  for (const i of new Set(installs)) {
    const v = await env.DB.prepare("SELECT version FROM installs WHERE id = ?").bind(i).first();
    if (!onNewRules(v?.version) || (await homeOf(env, i))?.dairyId === dairyId) out.add(i);
  }
  return out;
}

async function setHome(env, me, request) {
  const b = await body(request);
  const m = await membershipIn(env, me.id, String(b.id || ""));
  if (!m) fail(404, "You aren't in that dairy.");
  const cur = await homeOf(env, me.id);
  if (cur?.dairyId === m.dairy_id && cur.picked) return { ok: true, home: m.dairy_id, dairies: await myDairies(env, me.id) };
  const wait = cur?.picked && cur.dairyId !== m.dairy_id ? cur.setAt + HOME_WAIT - now() : 0;
  if (wait > 0) fail(400, `You can change your home dairy once a week: in ${Math.ceil(wait / 86400)} day${Math.ceil(wait / 86400) === 1 ? "" : "s"}.`);
  await env.DB.prepare("INSERT INTO home_dairy (install, dairy_id, set_at) VALUES (?, ?, ?) ON CONFLICT(install) DO UPDATE SET dairy_id = excluded.dairy_id, set_at = excluded.set_at")
    .bind(me.id, m.dairy_id, now()).run();
  return { ok: true, home: m.dairy_id, dairies: await myDairies(env, me.id) };
}

const setActive = (env, install, dairyId) =>
  env.DB.prepare("INSERT INTO active_dairy (install, dairy_id) VALUES (?, ?) ON CONFLICT(install) DO UPDATE SET dairy_id = excluded.dairy_id").bind(install, dairyId);

/** Play in another of your dairies. */
async function switchDairy(env, me, request) {
  const b = await body(request);
  const m = await membershipIn(env, me.id, String(b.id || ""));
  if (!m) fail(404, "You aren't in that dairy.");
  await setActive(env, me.id, m.dairy_id).run();
  return { ok: true, dairy: m.dairy_name };
}

/**
 * A scan: what a player's plugin shares about them (milk, seed, bonuses, breeding and pregnancy), for anyone targeting
 * them in game. Only members of a dairy have a status. They choose who can scan them: anyone, their dairy, or nobody.
 */
async function scanPlayer(env, me, world, name) {
  const t = now();
  const who = await env.DB.prepare("SELECT install FROM memberships WHERE name = ? COLLATE NOCASE AND world_name = ? COLLATE NOCASE LIMIT 1")
    .bind(clean(name, 40), clean(world, 40)).first();
  const act = who && await membership(env, who.install);
  const m = act && await env.DB.prepare(`SELECT m.install, m.role, m.name, m.world_name, m.status, m.dairy_id, d.name AS dairy_name, i.last_seen, i.version
      FROM memberships m JOIN dairies d ON d.id = m.dairy_id LEFT JOIN installs i ON i.id = m.install
      WHERE m.install = ? AND m.dairy_id = ?`).bind(act.install, act.dairy_id).first();
  if (!m) return { found: false, why: "They're not in a dairy, so there's nothing to scan." };
  const st = safeParse(m.status) || {};
  const allow = st.scan || "anyone";
  if (m.install !== me.id && allow !== "anyone") {
    const shared = await env.DB.prepare("SELECT 1 FROM memberships a JOIN memberships b ON a.dairy_id = b.dairy_id WHERE a.install = ? AND b.install = ? LIMIT 1")
      .bind(me.id, m.install).first();
    if (allow === "nobody" || !shared)
      return { found: true, hidden: true, name: m.name, why: allow === "nobody" ? "They don't allow scans." : "They only allow scans from their own dairy." };
  }
  return {
    found: true, hidden: false, name: m.name, world: m.world_name, dairy: m.dairy_name, role: primaryRole(m.role), roles: roleList(m.role),
    online: (m.last_seen || 0) >= t - ONLINE_WINDOW, version: m.version || "", status: st, now: t,
  };
}

/**
 * Who's at a dairy right now (for the Dairies list): name, roles and levels, and whether they're a member or visiting.
 * Public dairies (and your own) only. Each player's scan setting applies: "nobody" and (to outsiders) "dairy only"
 * players are counted but not named.
 */
async function whoIsHere(env, me, dairyId) {
  const t = now();
  const d = await env.DB.prepare("SELECT id, name, is_public FROM dairies WHERE id = ?").bind(dairyId).first();
  if (!d) fail(404, "That dairy isn't on the network.");
  const mineToo = await membershipIn(env, me.id, d.id);
  if (!d.is_public && !mineToo) fail(403, "That dairy is private.");
  const ids = (await env.DB.prepare("SELECT id FROM installs WHERE at_dairy = ? AND last_seen >= ? LIMIT 60").bind(d.id, t - ONLINE_WINDOW).all()).results.map(r => r.id);
  const people = [];
  let hidden = 0;
  for (const id of ids) {
    const here = await membershipIn(env, id, d.id);
    const m = here || await membership(env, id);
    if (!m) { hidden++; continue; }   // not in any dairy: nothing shared about them
    const st = safeParse(m.status) || {};
    const allow = st.scan || "anyone";
    if (id !== me.id && allow !== "anyone") {
      const shared = allow === "dairy" && await env.DB.prepare("SELECT 1 FROM memberships a JOIN memberships b ON a.dairy_id = b.dairy_id WHERE a.install = ? AND b.install = ? LIMIT 1").bind(me.id, id).first();
      if (!shared) { hidden++; continue; }
    }
    const roles = roleList(m.role);
    people.push({
      name: m.name, world: m.world_name, roles, member: !!here, from: here ? "" : m.dairy_name,
      cowLevel: roles.includes("cow") ? Math.max(1, Number(st.level) || 0) : 0,
      bullLevel: roles.includes("bull") ? Math.max(1, Number(st.bullLevel) || 0) : 0,
      farmerLevel: roles.includes("farmer") && here ? Math.max(1, Number(st.farmerLevel) || 0) : 0,
      preg: clean(st.preg, 12), bredUntil: Math.max(0, Math.floor(Number(st.bredUntil) || 0)), breedWait: Math.max(0, Math.floor(Number(st.breedWait) || 0)),
    });
  }
  people.sort((a, b) => (b.member - a.member) || a.name.localeCompare(b.name));
  // The dairy's details: what's in its tank, its stalls
  const tank = await tankOf(env, d.id);
  const stalls = (await env.DB.prepare("SELECT COUNT(*) AS n FROM stalls WHERE dairy_id = ?").bind(d.id).first())?.n || 0;
  return { dairy: d.name, people, hidden, now: t, tankMilk: tank.total, tankSeed: tank.seed, stalls };
}

async function ownedDairy(env, me) {
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE owner = ?").bind(me.id).first();
  if (!d) fail(403, "Only the dairy's owner can do that.");
  return d;
}

// ---- Kept in memory for a short while (per Worker instance), so values every heartbeat shows (players online, the
// season's total, the creameries) aren't worked out from the database on every request. D1 bills rows read, and a
// count of everyone online reads one row per player online, on every heartbeat.
const memoStore = new Map();

function memo(key, seconds, fn) {
  if (globalThis.VD_NO_MEMO) return fn();   // the local tests want every value fresh
  const t = Date.now(), hit = memoStore.get(key);
  if (hit && hit.until > t) return hit.value;
  const value = Promise.resolve().then(fn);
  memoStore.set(key, { until: t + seconds * 1000, value });
  value.catch(() => memoStore.delete(key));
  return value;
}

/** Forget remembered values (after a change this instance made, so it shows right away). */
function forget(prefix) {
  for (const k of memoStore.keys()) if (k.startsWith(prefix)) memoStore.delete(k);
}

async function onlineCount(env) {
  return memo("online", 60, async () =>
    (await env.DB.prepare("SELECT COUNT(*) AS n FROM installs WHERE last_seen >= ?").bind(now() - ONLINE_WINDOW).first()).n);
}

async function stats(env) {
  const d = await env.DB.prepare(`SELECT COUNT(*) AS n, SUM(d.is_public) AS p FROM dairies d WHERE ${LISTED}`)
    .bind(now() - LISTING_MAX_AGE).first();
  return { online: await onlineCount(env), dairies: d.n || 0, publicDairies: d.p || 0 };
}

// ---------------------------------------------------------------- dairy areas (boxes)

const AREA_MIN = 4, AREA_MAX = 80, AREA_HEIGHT_MAX = 40;

/** The box's four corners on the ground (x, z), using the game's rotation (0 faces +z). */
function corners(a) {
  const fx = Math.sin(a.rot), fz = Math.cos(a.rot);    // forward
  const rx = Math.cos(a.rot), rz = -Math.sin(a.rot);   // right
  const hl = a.length / 2, hw = a.width / 2;
  return [[1, 1], [1, -1], [-1, -1], [-1, 1]].map(([f, r]) => [a.x + fx * hl * f + rx * hw * r, a.z + fz * hl * f + rz * hw * r]);
}

/** Is a point inside the box (and within its height)? */
function inArea(a, p) {
  if (Math.abs(p.y - a.y) > a.height) return false;
  const dx = p.x - a.x, dz = p.z - a.z;
  const along = dx * Math.sin(a.rot) + dz * Math.cos(a.rot);
  const across = dx * Math.cos(a.rot) - dz * Math.sin(a.rot);
  return Math.abs(along) <= a.length / 2 && Math.abs(across) <= a.width / 2;
}

/** Do two boxes overlap on the ground? (separating axis test) A whole-house place overlaps anything in that house. */
function overlaps(a, b) {
  if (a.whole || b.whole) return true;   // callers only compare boxes in the same zone, world and house
  const ca = corners(a), cb = corners(b);
  for (const poly of [ca, cb]) {
    for (let i = 0; i < 4; i++) {
      const [x1, z1] = poly[i], [x2, z2] = poly[(i + 1) % 4];
      const nx = z2 - z1, nz = x1 - x2;
      const proj = pts => pts.map(([x, z]) => x * nx + z * nz);
      const pa = proj(ca), pb = proj(cb);
      if (Math.max(...pa) < Math.min(...pb) || Math.max(...pb) < Math.min(...pa)) return false;
    }
  }
  return Math.abs(a.y - b.y) <= a.height + b.height;
}

function readArea(v) {
  if (!v || typeof v !== "object") return null;
  const num = (n, lo, hi, what) => {
    const x = Number(n);
    if (!Number.isFinite(x) || x < lo || x > hi) fail(400, `Bad ${what}.`);
    return x;
  };
  const house = v.house ? String(v.house) : "";
  if (house && !/^[0-9]{1,20}$/.test(house)) fail(400, "Bad house.");
  return {
    territory: int(v.territory, 1, 100000, "zone"), world: int(v.world, 1, 100000, "world"), house,
    x: num(v.x, -5000, 5000, "position"), y: num(v.y, -5000, 5000, "position"), z: num(v.z, -5000, 5000, "position"),
    width: num(v.width, AREA_MIN, AREA_MAX, "width"), length: num(v.length, AREA_MIN, AREA_MAX, "length"),
    height: num(v.height ?? 6, 1, AREA_HEIGHT_MAX, "height"), rot: num(v.rot ?? 0, -10, 10, "facing"),
    mapId: int(v.mapId ?? 0, 0, 100000, "map"), zone: clean(v.zone, 60),
    whole: v.wholeHouse === true ? 1 : 0,
  };
}

const areaRow = r => r && ({
  territory: r.territory, world: r.world, house: r.house, x: r.x, y: r.y, z: r.z,
  width: r.width, length: r.length, height: r.height, rot: r.rot, mapId: r.map_id, zone: r.zone, wholeHouse: !!r.whole,
});

/**
 * The dairy whose box contains this position, if any. With `memberOf` (a dairy id), that dairy's private place
 * counts too: only its own members ever find themselves "in" a private place.
 */
// The Island Sanctuary: everyone's island is the same zone at the same positions, and friends can visit, so nobody can
// tell whose island a player is on. Boxes there may overlap other dairies' (they're on other islands), and a player
// on an island only counts as in a box of their own dairy.
const ISLAND_TERRITORIES = [1055];
const isIsland = t => ISLAND_TERRITORIES.includes(Number(t));

async function dairyInArea(env, pos, memberOf = null) {
  if (!pos || typeof pos !== "object") return null;
  // Several dairies of yours: the first whose box (or private place) you're in
  if (Array.isArray(memberOf)) {
    if (memberOf.length <= 1) return dairyInArea(env, pos, memberOf[0] || null);
    let open = null;
    for (const id of memberOf) {
      const d = await dairyInArea(env, pos, id);
      if (d && memberOf.includes(d.id)) return d;
      open = open || d;
    }
    return open;
  }
  const territory = Number(pos.territory), world = Number(pos.world), house = pos.house ? String(pos.house) : "";
  const p = { x: Number(pos.x), y: Number(pos.y), z: Number(pos.z) };
  if (!Number.isFinite(territory) || !Number.isFinite(world) || !Number.isFinite(p.x)) return null;
  if (isIsland(territory)) {
    if (!memberOf) return null;
    const pub = await env.DB.prepare("SELECT * FROM dairy_area WHERE dairy_id = ? AND territory = ? AND world = ?").bind(memberOf, territory, world).first();
    const priv = await env.DB.prepare("SELECT * FROM dairy_private WHERE dairy_id = ? AND territory = ? AND world = ?").bind(memberOf, territory, world).first();
    const inPub = pub && inArea(pub, p), inPriv = priv && (priv.whole || inArea(priv, p));
    if (!inPub && !inPriv) return null;
    const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(memberOf).first();
    return d ? (inPub ? d : { ...d, in_private: 1 }) : null;
  }
  const rows = (await env.DB.prepare("SELECT * FROM dairy_area WHERE territory = ? AND world = ? AND house = ?").bind(territory, world, house).all()).results;
  const hit = rows.find(r => inArea(r, p));
  if (hit) return await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(hit.dairy_id).first();
  if (!memberOf) return null;
  const priv = await env.DB.prepare("SELECT * FROM dairy_private WHERE dairy_id = ? AND territory = ? AND world = ? AND house = ?")
    .bind(memberOf, territory, world, house).first();
  if (!priv || !(priv.whole || inArea(priv, p))) return null;
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(memberOf).first();
  return d ? { ...d, in_private: 1 } : null;
}

/** Every box (public areas and private places) in this zone, world and house, except the given dairy's own. */
async function boxesAt(env, a, exceptDairy) {
  if (isIsland(a.territory)) return [];   // other dairies' island boxes are on other islands
  const q = "WHERE territory = ? AND world = ? AND house = ?";
  const pub = (await env.DB.prepare(`SELECT * FROM dairy_area ${q}`).bind(a.territory, a.world, a.house).all()).results;
  const priv = (await env.DB.prepare(`SELECT * FROM dairy_private ${q}`).bind(a.territory, a.world, a.house).all()).results;
  return [...pub, ...priv].filter(r => r.dairy_id !== exceptDairy);
}

async function dairyAt(env, hid) {
  if (!hid) return null;
  const s = String(hid);
  if (!/^[0-9]{1,20}$/.test(s)) return null;
  return await env.DB.prepare("SELECT * FROM dairies WHERE house_id = ?").bind(s).first();
}

function inboxStmt(env, install, kind, coins, oz, grade, note) {
  return env.DB.prepare("INSERT INTO inbox (install, kind, coins, oz, grade, note, created) VALUES (?, ?, ?, ?, ?, ?, ?)")
    .bind(install, kind, coins, oz, grade, note, now());
}

async function addInbox(env, install, kind, coins, oz, grade, note) {
  await inboxStmt(env, install, kind, coins, oz, grade, note).run();
}

const notice = (env, install, note) => addInbox(env, install, "notice", 0, 0, 0, note);

// ---------------------------------------------------------------- presence

// Fields that change a little with almost every heartbeat (milk filling, xp, drains). A change in only these is
// written at most every STATUS_REFRESH seconds; anything else (milking, a stall, asking, spoiled...) is written at once.
// This keeps database writes down without making anything that matters slower.
const STATUS_VOLATILE = ["milk", "seedOz", "quality", "totalOz", "drainLeft", "drainAt", "w", "bonuses", "speed", "needs"];
const STATUS_REFRESH = 90;
// While a farmer is hand milking them, the farmer watches the milk go down: refresh much more often then
const STATUS_REFRESH_HAND = 5;

function statusNeedsWrite(oldJson, newJson, t) {
  if (!oldJson) return true;
  const old = safeParse(oldJson) || {}, now_ = safeParse(newJson) || {};
  const strip = o => JSON.stringify(Object.fromEntries(Object.entries(o).filter(([k]) => !STATUS_VOLATILE.includes(k))));
  if (strip(old) !== strip(now_)) return true;                 // something that matters changed
  const same = JSON.stringify({ ...old, w: 0 }) === JSON.stringify({ ...now_, w: 0 });
  const every = now_.handBy ? STATUS_REFRESH_HAND : STATUS_REFRESH;
  return !same && t - (Number(old.w) || 0) >= every;  // only numbers moved: refresh now and then
}

/** The status as stored: with when it was written (for the refresh above). */
const withWritten = (json, t) => JSON.stringify({ ...(safeParse(json) || {}), w: t });

/**
 * What a guest's plugin needs about the public dairy they're visiting: its area (to know when they're inside),
 * its stalls (to be milked on them) and its farmers who are online, with who each pressed Milk on (hand milking).
 */
async function guestInfo(env, d, t) {
  const stalls = (await env.DB.prepare(
    "SELECT s.*, COALESCE(c.until, 0) AS clean_until, (b.stall_id IS NOT NULL) AS breed, COALESCE(b.loaded, 0) AS loaded, u.cleaned AS u_cleaned, u.used AS u_used, u.tracked AS u_tracked FROM stalls s LEFT JOIN stall_clean c ON c.stall_id = s.id LEFT JOIN breed_stalls b ON b.stall_id = s.id LEFT JOIN stall_use u ON u.stall_id = s.id WHERE s.dairy_id = ? ORDER BY s.created")
    .bind(d.id).all()).results;
  const farmers = (await env.DB.prepare(`
      SELECT m.name, m.world_name, m.status FROM memberships m JOIN installs i ON i.id = m.install
      WHERE m.dairy_id = ? AND ${ROLE_SQL} AND i.last_seen >= ?`).bind(d.id, "farmer", t - ONLINE_WINDOW).all()).results;
  return {
    guest: true,
    houseId: d.house_id || "",
    area: areaRow(await env.DB.prepare("SELECT * FROM dairy_area WHERE dairy_id = ?").bind(d.id).first()),
    stalls: stalls.map(s => ({ id: s.id, name: s.name, x: s.x, y: s.y, z: s.z, tier: s.tier, cleanUntil: s.clean_until > t ? s.clean_until : 0, breed: !!s.breed, loaded: s.loaded || 0, ...stallUseOf(s) })),
    farmers: farmers.map(f => {
      const st = safeParse(f.status) || {};
      return { name: f.name, world: f.world_name, milking: st.milking || "", refused: st.refused || "" };
    }),
  };
}

/**
 * Another player's roles in their dairy, and whom (if anyone) they've allowed to breed them as a guest, by name and
 * world. For breeding across dairies: a cow's plugin asks whether a scene partner is a bull, and a bull's plugin
 * whether the cow said yes. Only players on the network, and only these few fields.
 */
async function lookupPlayer(env, url) {
  const name = clean(url.searchParams.get("name"), 40), world = clean(url.searchParams.get("world"), 30);
  if (!name) fail(400, "Name?");
  const who = await env.DB.prepare(`SELECT install FROM memberships WHERE name = ? ${world ? "AND world_name = ?" : ""} LIMIT 1`)
    .bind(...(world ? [name, world] : [name])).first();
  const m = who && await membership(env, who.install);   // the dairy they're playing in (cow and bull are the same in all)
  if (!m) return { found: false };
  m.dairy = m.dairy_name;
  const st = safeParse(m.status) || {};
  return { found: true, roles: roleList(m.role), dairyId: m.dairy_id, dairy: m.dairy, breedOk: st.breedOk || "", breeding: clean(st.breeding, 80) };
}

/**
 * Adds up to `want` to a per-day counter (member_pump or member_xp) without going past `cap`, and returns what was
 * added. It only writes if the counter still holds what it read, so requests sent at the same time can't all pass
 * the cap.
 */
async function takeRoom(env, table, col, key, day, want, cap) {
  for (let i = 0; i < 4; i++) {
    const row = await env.DB.prepare(`SELECT ${col} AS v FROM ${table} WHERE install = ? AND day = ?`).bind(key, day).first();
    const used = row ? row.v : 0;
    const add = Math.min(want, cap - used);
    if (!(add > 0)) return 0;
    const r = row
      ? await env.DB.prepare(`UPDATE ${table} SET ${col} = ${col} + ? WHERE install = ? AND day = ? AND ${col} = ?`).bind(add, key, day, used).run()
      : await env.DB.prepare(`INSERT OR IGNORE INTO ${table} (install, day, ${col}) VALUES (?, ?, ?)`).bind(key, day, add).run();
    if (r.meta?.changes > 0) return add;
  }
  return 0;
}

/** Uses `amount` of an install's daily allowance (deliveries, buy-order coins) in one step, or returns false if it won't fit. */
async function takeDaily(env, me, dayCol, valCol, amount, cap, day = today()) {
  const r = await env.DB.prepare(
    `UPDATE installs SET ${dayCol} = ?1, ${valCol} = (CASE WHEN ${dayCol} = ?1 THEN ${valCol} ELSE 0 END) + ?2
     WHERE id = ?3 AND (CASE WHEN ${dayCol} = ?1 THEN ${valCol} ELSE 0 END) + ?2 <= ?4`).bind(day, amount, me.id, cap).run();
  return r.meta?.changes > 0;
}

/** Gives back allowance taken with takeDaily when what it was for didn't happen. */
function giveDaily(env, me, dayCol, valCol, amount, day = today()) {
  return env.DB.prepare(`UPDATE installs SET ${valCol} = MAX(0, ${valCol} - ?) WHERE id = ? AND ${dayCol} = ?`).bind(amount, me.id, day).run();
}

const CHAR_CLAIM_IDLE = 30 * 86400;

/**
 * Is this character this install's? The first install to play a character claims it; another install only gets it
 * once the claiming one has been gone CHAR_CLAIM_IDLE, or by proving it on the Lodestone (restore). Only the owner
 * sees and accepts the character's invites, and renames it on the roster.
 */
async function ownsChar(env, me, charHash, t = now()) {
  if (!isHash(charHash)) return false;
  const row = await env.DB.prepare("SELECT install, since FROM char_owners WHERE char_hash = ?").bind(charHash).first();
  if (row?.install === me.id) return true;
  if (row) {
    const holder = await env.DB.prepare("SELECT last_seen FROM installs WHERE id = ?").bind(row.install).first();
    if (holder && holder.last_seen >= t - CHAR_CLAIM_IDLE) return false;
  }
  await claimChar(env, me, charHash, t);
  return true;
}

function claimChar(env, me, charHash, t = now()) {
  return env.DB.prepare(`INSERT INTO char_owners (char_hash, install, since) VALUES (?, ?, ?)
    ON CONFLICT(char_hash) DO UPDATE SET install = excluded.install, since = excluded.since`).bind(charHash, me.id, t).run();
}

async function heartbeat(env, me, request) {
  const b = await body(request);
  const t = now();
  let home = await membership(env, me.id);
  const myRows = home ? (await env.DB.prepare("SELECT dairy_id, role FROM memberships WHERE install = ?").bind(me.id).all()).results : [];
  const mine = myRows.map(r => r.dairy_id);
  await syncSelfRoles(env, me.id, myRows);
  if (env.BOTS === "on" && home) await tickBots(env, home.dairy_id);   // dev server: the test bots keep up with you
  const here = (await dairyInArea(env, b.pos, mine)) || (await dairyAt(env, b.houseId));
  if (env.BOTS === "on" && here && !mine.includes(here.id)) await tickBots(env, here.id);   // visiting a bot-run test dairy
  if (home && here && here.id !== home.dairy_id && mine.includes(here.id)) await setActive(env, me.id, here.id).run();
  const charHash = isHash(b.charHash) ? b.charHash : me.char_hash;
  if (t - me.last_seen >= HEARTBEAT_MIN || (here?.id ?? null) !== me.at_dairy || charHash !== me.char_hash || (clean(b.version, 20) || me.version) !== me.version) {
    await env.DB.prepare("UPDATE installs SET last_seen = ?, at_dairy = ?, version = ?, char_hash = ? WHERE id = ?")
      .bind(t, here ? here.id : null, clean(b.version, 20), charHash, me.id).run();
  }

  // Share a little status with your own dairy (milk, grade...) so the owner's HUD can show it
  const mem = await membership(env, me.id);

  // Whether this character is really this install's (see ownsChar): otherwise no invites and no renaming
  const owned = await ownsChar(env, me, charHash, t);

  // A name change or world transfer: the save follows the character, so show the new name to the dairy. Only for the
  // character this install owns, and (newer plugins send the world id) only a name that matches its id.
  const newName = clean(b.name, 40), newWorld = clean(b.worldName, 30);
  const wid = Math.floor(Number(b.worldId) || 0);
  const nameFits = owned && (wid <= 0 || (await sha256(`${newName.toLowerCase()}@${wid}`)) === charHash);
  if (mem && newName && nameFits && (newName !== mem.name || (newWorld && newWorld !== mem.world_name))) {
    await env.DB.batch([
      env.DB.prepare("UPDATE memberships SET name = ?, world_name = ? WHERE install = ?").bind(newName, newWorld || mem.world_name, me.id),
      env.DB.prepare("UPDATE dairies SET owner_name = ? WHERE owner = ?").bind(newName, me.id),
    ]);
    mem.name = newName;
    if (newWorld) mem.world_name = newWorld;
  }
  if (mem && b.status && typeof b.status === "object") {
    // Only known fields, kept small: what a member shares with their own dairy
    const st = b.status || {};
    const num = v => Number.isFinite(Number(v)) ? Math.round(Number(v) * 10) / 10 : 0;
    const status = JSON.stringify({
      milk: num(st.milk), cap: num(st.cap), grade: Math.max(0, Math.min(4, Math.floor(num(st.grade)))), spoiled: !!st.spoiled,
      inDairy: !!st.inDairy, level: Math.floor(num(st.level)),
      farmerLevel: Math.floor(num(st.farmerLevel)), bullLevel: Math.floor(num(st.bullLevel)),
      quality: Math.floor(num(st.quality)), totalOz: Math.floor(num(st.totalOz)),
      emotes: Array.isArray(st.emotes) ? st.emotes.slice(0, 8).map(e => clean(e, 24)).filter(Boolean) : [],
      handBy: clean(st.handBy, 40),
      milking: clean(st.milking, 40),   // a farmer: the cow they pressed Milk on (hand milking only counts then)
      // A cow on a stall, so everyone's stall highlight shows it: which stall, awake/dozing/asleep, and the milking drain
      stall: clean(st.stall, 40), wake: Math.max(0, Math.min(2, Math.floor(num(st.wake)))),
      drainLeft: Math.max(0, Math.min(1, num(st.drainLeft))), drainRate: Math.max(0, Math.min(1, num(st.drainRate))), drainAt: Math.floor(num(st.drainAt)),
      anyEmote: st.anyEmote === undefined ? true : !!st.anyEmote,   // older plugins don't say; any looping emote is their default
      ask: !!st.ask,                     // a cow who wants to Allow each hand milking first (a pop-up)
      sgHand: ["grab", "stroke"].includes(st.sgHand) ? st.sgHand : "",   // a cow and a bull: how Slappy & Grabby hand milks them
      refused: clean(st.refused, 40),    // a cow: the farmer they just told "Not now"
      treatAt: Math.max(0, Math.floor(num(st.treatAt))),   // a cow: when she can have her next treat (unix seconds; her own 15 min cooldown)
      crown: !!st.crown,                 // cow level 100 with the Velvet crown, or farmer level 100: shown in the member list
      seed: Math.max(0, Math.min(100, Math.round(num(st.seed)))),   // a bull's seed output for his next breeding
      preg: ["first", "second", "third"].includes(st.preg) ? st.preg : "",   // a cow's pregnancy stage (from Corruption)
      pregFather: ["first", "second", "third"].includes(st.preg) ? String(st.pregFather || "").replace(/[^\p{L}\p{N} '\-]/gu, "").slice(0, 32) : "",   // the father's name
      // A bull's seed vials, like a cow's milk and cap
      seedOz: Math.max(0, Math.min(100, Math.round(num(st.seedOz) * 100) / 100)), seedCap: Math.max(0, Math.min(100, num(st.seedCap))),
      seedGrade: Math.max(0, Math.min(GRADES - 1, Math.floor(num(st.seedGrade)))), seedSpoiled: !!st.seedSpoiled,
      // Two players who are both cow and bull: the scene partner (Name@World) this player chose to breed this scene
      breeding: clean(st.breeding, 80),
      studTonic: !!st.studTonic,         // a bull who had a Stud draught: his next breeding is stronger
      // For a scan (anyone targeting them, if they allow it): what speeds their milk or seed up now, and breeding
      bonuses: Array.isArray(st.bonuses) ? st.bonuses.slice(0, 16).map(x => ({ n: clean(x && x.n, 48), p: Math.max(-100, Math.min(1000, Math.round(num(x && x.p)))) })).filter(x => x.n) : [],
      speed: Math.max(0, Math.min(50, Math.round(Number(st.speed) * 100 || 0) / 100)),
      bredBy: clean(st.bredBy, 40), bredPct: Math.max(0, Math.min(100, num(st.bredPct))), bredUntil: Math.max(0, Math.floor(num(st.bredUntil))),
      breedWait: Math.max(0, Math.floor(num(st.breedWait))),   // a cow: when she can be bred again (unix seconds)
      scan: ["anyone", "dairy", "nobody"].includes(st.scan) ? st.scan : "anyone",   // who can scan them
      needs: Array.isArray(st.needs) ? st.needs.slice(0, 4).map(x => Math.max(0, Math.min(600, Math.round(Number(x) || 0)))) : [],   // minutes left: Fed, Watered, Comfy, Happy
      needPct: Array.isArray(st.needPct) ? st.needPct.slice(0, 4).map(x => Math.max(0, Math.min(1, Math.round((Number(x) || 0) * 1000) / 1000))) : [],   // and the bonus each gives
      breedOk: clean(st.breedOk, 40),    // a cow: the bull from another dairy she allowed to breed her this scene
      askBreed: st.askBreed === true,    // a cow: her own dairy's bulls ask first too
      guestAt: clean(st.guestAt, 24),    // a guest: the public dairy they're visiting (so its farmers can see them)
    });
    if (statusNeedsWrite(mem.status, status, t))
      await env.DB.prepare("UPDATE memberships SET status = ? WHERE install = ?").bind(withWritten(status, t), me.id).run();
  }

  // Dairy XP from what the member did since the last heartbeat. It only counts while the server sees them
  // in their own dairy (or delivering at someone else's public dairy), and only up to a daily amount.
  let dairyXp = 0;
  const asked = Math.max(0, Math.min(XP_PER_BEAT, Math.floor(Number(b.dairyXp) || 0)));
  const atHome = mem && here && here.id === mem.dairy_id;
  const visiting = mem && here && here.id !== mem.dairy_id && here.is_public;
  // A guest: in someone else's public dairy (its public area, not a private place). Guests are milked and cared for
  // there like at home, and their milk goes into that dairy's tank.
  const guest = !!(here && here.is_public && !here.in_private && (!mem || here.id !== mem.dairy_id));
  const tankDairy = atHome ? mem.dairy_id : guest ? here.id : null;
  // A cow or bull on one of this dairy's stalls: it's been used, so a farmer can clean it again
  const stallUsed = typeof b.stallUsed === "string" ? b.stallUsed.slice(0, 40) : "";
  if (stallUsed && tankDairy)
    await env.DB.prepare(`INSERT INTO stall_use (stall_id, dairy_id, used, tracked) SELECT id, dairy_id, ?, 1 FROM stalls WHERE id = ? AND dairy_id = ?
      ON CONFLICT(stall_id) DO UPDATE SET used = excluded.used, tracked = 1`).bind(t, stallUsed, tankDairy).run();
  const contribName = mem?.name || clean(b.name, 40) || "";
  if (asked > 0 && b.awake === true && (atHome || visiting)) {
    const day = today();
    dairyXp = await takeRoom(env, "member_xp", "xp", me.id, day, asked, MEMBER_DAILY_XP);
    if (dairyXp > 0) await addXpStmt(env, mem.dairy_id, dairyXp).run();
    else dairyXp = 0;
  }

  // Milk from milkings in the dairy (stalls or hand) goes into the dairy's tank too (only while awake in your own dairy)
  let pumped = 0;
  const pump = Array.isArray(b.pumped) ? b.pumped.slice(0, 5).map(v => Math.max(0, Math.min(PUMP_PER_BEAT, Number(v) || 0))) : [];
  const asking = pump.reduce((a, v) => a + v, 0);
  if (asking > 0 && b.awake === true && tankDairy) {
    const day = today();
    const stmts = [];
    // Milk isn't graded any more (cows are): it all goes into the tank as plain ounces (kept in the grade 0 row)
    const add = Math.round((await takeRoom(env, "member_pump", "oz", me.id, day, Math.min(PUMP_PER_BEAT, Math.round(asking * 100) / 100), MEMBER_DAILY_PUMP)) * 100) / 100;
    if (add > 0) {
      pumped = add;
      stmts.push(env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, 0, ?)
        ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(tankDairy, add));
    }
    if (pumped > 0) {
      stmts.push(env.DB.prepare(`INSERT INTO tank_contrib (dairy_id, install, name, oz) VALUES (?, ?, ?, ?)
        ON CONFLICT(dairy_id, install) DO UPDATE SET oz = oz + excluded.oz, name = excluded.name`).bind(tankDairy, me.id, contribName, pumped));
      await env.DB.batch(stmts);
      if (contestOn(t, env)) await contestPump(env, tankDairy, me.id, contribName, pumped);
    }
  }

  // A member milked in their own dairy: counts toward this week's contract share and best-cow awards
  const ownTank = mem && tankDairy === mem.dairy_id;
  if (ownTank && pumped > 0)
    await env.DB.prepare(`INSERT INTO week_pump (dairy_id, week, install, name, milk) VALUES (?, ?, ?, ?, ?)
      ON CONFLICT(dairy_id, week, install) DO UPDATE SET milk = milk + excluded.milk, name = excluded.name`).bind(tankDairy, weekKey(), me.id, contribName, pumped).run();

  // A bull's seed goes into the dairy's seed tank the same way
  let seedPumped = 0;
  const seedAsk = Math.max(0, Math.min(SEED_PER_BEAT, Number(b.seedPumped) || 0));
  if (seedAsk > 0 && b.awake === true && tankDairy && (mem ? hasRole(mem, "bull") : guest)) {
    const day = today(), key = `seed:${me.id}`;
    seedPumped = await takeRoom(env, "member_pump", "oz", key, day, Math.round(seedAsk * 1000) / 1000, MEMBER_DAILY_SEED);
    if (seedPumped > 0)
      await env.DB.batch([
        env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, ?, ?)
          ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(tankDairy, SEED_TANK_GRADE, seedPumped),
        env.DB.prepare(`INSERT INTO tank_contrib (dairy_id, install, name, oz) VALUES (?, ?, ?, ?)
          ON CONFLICT(dairy_id, install) DO UPDATE SET oz = oz + excluded.oz, name = excluded.name`).bind(tankDairy, key, contribName, seedPumped),
        ...(ownTank ? [env.DB.prepare(`INSERT INTO week_pump (dairy_id, week, install, name, seed) VALUES (?, ?, ?, ?, ?)
          ON CONFLICT(dairy_id, week, install) DO UPDATE SET seed = seed + excluded.seed, name = excluded.name`).bind(tankDairy, weekKey(), me.id, contribName, seedPumped)] : []),
      ]);
  }

  // At a Grand Creamery: note which one, so everyone there (on any world) sees each other and the day's deliveries
  let creameryHere = null;
  if (b.atCreamery === true) {
    const slot = Math.max(0, Math.min(2, Math.floor(Number(b.creamerySlot) || 0)));
    await env.DB.batch([
      env.DB.prepare(`INSERT INTO creamery_presence (install, at) VALUES (?, ?)
        ON CONFLICT(install) DO UPDATE SET at = excluded.at`).bind(me.id, t),
      env.DB.prepare(`INSERT INTO creamery_here (install, slot, name, world, at) VALUES (?, ?, ?, ?, ?)
        ON CONFLICT(install) DO UPDATE SET slot = excluded.slot, name = excluded.name, world = excluded.world, at = excluded.at`)
        .bind(me.id, slot, clean(b.name, 40) || mem?.name || "", clean(b.worldName, 30), t),
    ]);
    creameryHere = await creameryNow(env, slot, me.id, t);
  }

  const waiting = await env.DB.prepare("SELECT COUNT(*) AS n FROM inbox WHERE install = ? AND claimed IS NULL").bind(me.id).first();
  // Your own stats for the Milkers Stats page (the plugin sends them every few minutes)
  if (b.stats && typeof b.stats === "object") await savePlayerStats(env, me, b.stats, clean(b.name, 40) || mem?.name || "", clean(b.worldName, 30));

  // A new week: last week's best-cow awards for your dairy (paid once, by whoever checks in first)
  if (mem) await weeklyAwards(env, mem.dairy_id);
  const invites = charHash && owned ? (await env.DB.prepare(`
      SELECT i.id, i.role, d.name AS dairy, d.world_name AS world, d.is_public AS public,
        EXISTS (SELECT 1 FROM memberships m WHERE m.dairy_id = i.dairy_id AND m.install = ?) AS member
      FROM invites i JOIN dairies d ON d.id = i.dairy_id
      WHERE i.to_hash = ? AND i.status = 'pending' AND i.expires >= ?`).bind(me.id, charHash, t).all()).results : [];
  return {
    charOwned: owned,   // false: another install has this character (restore with the Lodestone to move it here)
    now: t,   // the server's clock: the plugin's daily reset follows it, so changing the PC's date can't reset the day
    online: await onlineCount(env),
    here: here ? { id: here.id, name: here.name, isPublic: !!here.is_public && !here.in_private, mine: !!mem && mem.dairy_id === here.id, private: !!here.in_private,
      ...(mem && mem.dairy_id !== here.id ? await needsOf(env, here.id) : {}),   // another dairy: does it need milk or seed (deliveries pay more)
      ...(guest ? await guestInfo(env, here, t) : {}) } : null,
    membership: mem ? { dairyId: mem.dairy_id, dairy: mem.dairy_name, role: primaryRole(mem.role), roles: roleList(mem.role), isOwner: !!mem.is_owner, level: (await progressOf(env, mem.dairy_id)).level } : null,
    dairies: mine.length > 1 || (mem && mine.length) ? await myDairies(env, me.id) : [],
    dairyXp,
    pumped,
    seedPumped,
    creameryHere,
    // Notices to the dairy you're standing in (yours, or a public one you're visiting) since the last one this plugin
    // saw. Not in a dairy: none. Older plugins don't ask, and get none.
    notices: here && Number.isFinite(Number(b.noticeAfter)) ? (await env.DB.prepare(
      "SELECT id, kind, name FROM dairy_notice WHERE dairy_id = ? AND id > ? AND created >= ? AND install != ? ORDER BY id LIMIT 5")
      .bind(here.id, Math.floor(Number(b.noticeAfter)), t - NOTICE_FRESH, me.id).all()).results : [],
    creamery: await creameryOf(env),          // the first one, for plugins before there were several
    creameries: await creameriesOf(env),
    carried: await carriedOf(env, me.id),
    invites: invites.map(i => ({ id: i.id, role: i.role, dairy: i.dairy, world: i.world, member: !!i.member })),
    applications: mem && (await canAnswer(env, mem)) ? (await env.DB.prepare(
      "SELECT COUNT(*) AS n FROM applications WHERE dairy_id = ? AND status = 'pending'").bind(mem.dairy_id).first()).n : 0,
    inbox: waiting.n,
    season: await seasonBonusOf(env, t),
    pumpNews: await pumpNewsFor(env, me, b.pumpAfter, mine, t),
    // The newest pump news id, so a plugin's first check-in can catch up without replaying old ones
    pumpNewsLast: Number.isFinite(Number(b.pumpAfter)) && Number(b.pumpAfter) < 0
      ? (await env.DB.prepare("SELECT MAX(id) AS id FROM pump_news").first())?.id || 0 : undefined,
    time: t,
  };
}

// ---------------------------------------------------------------- applications
// A player without a dairy applies to one that's looking for the roles they want. The owner answers (and farmers, if
// the owner turned that on). Accepting adds them with the roles that were accepted and withdraws their other
// applications. After a deny they can apply to that dairy again in 3 days.
const APPLY_COOLDOWN = 3 * 24 * 3600;
const APPLY_MAX_PENDING = 5;

async function applyingOf(env, dairyId) {
  const r = await env.DB.prepare("SELECT * FROM dairy_applying WHERE dairy_id = ?").bind(dairyId).first();
  return { lookingFor: roleList(r?.looking_for || ""), farmersAnswer: !!r?.farmers_answer };
}

async function canAnswer(env, mem) {
  if (!mem) return false;
  if (mem.is_owner) return true;
  return hasRole(mem, "farmer") && (await applyingOf(env, mem.dairy_id)).farmersAnswer;
}

async function applyingOut(env, dairyId, mem) {
  const a = await applyingOf(env, dairyId);
  const can = await canAnswer(env, mem);
  const pending = can ? (await env.DB.prepare("SELECT COUNT(*) AS n FROM applications WHERE dairy_id = ? AND status = 'pending'").bind(dairyId).first()).n : 0;
  return { lookingFor: a.lookingFor, farmersAnswer: a.farmersAnswer, canAnswer: can, pending };
}

/** Your pending applications, and dairies that denied you lately (with when you can apply again). */
async function myApplications(env, me) {
  const t = now();
  const rows = (await env.DB.prepare(`
      SELECT a.id, a.dairy_id, a.status, a.roles, a.answered, a.created, d.name AS dairy
      FROM applications a JOIN dairies d ON d.id = a.dairy_id
      WHERE a.install = ? AND (a.status = 'pending' OR (a.status = 'denied' AND a.answered >= ?))
      ORDER BY a.id DESC`).bind(me.id, t - APPLY_COOLDOWN).all()).results;
  return rows.map(a => ({ id: a.id, dairyId: a.dairy_id, dairy: a.dairy, status: a.status, roles: roleList(a.roles), sent: a.created,
    retryAt: a.status === "denied" ? a.answered + APPLY_COOLDOWN : 0 }));
}

async function apply(env, me, request) {
  const b = await body(request);
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(String(b.dairyId || "")).first();
  if (d && await membershipIn(env, me.id, d.id)) fail(409, `You're already in ${d.name}.`);
  if (!d) fail(404, "That dairy closed.");
  const looking = (await applyingOf(env, d.id)).lookingFor;
  if (!looking.length) fail(409, `${d.name} isn't taking applications.`);
  const roles = roleList((Array.isArray(b.roles) ? b.roles : []).join(","));
  if (!roles.length) fail(400, "Pick at least one role.");
  const unwanted = roles.filter(r => !looking.includes(r));
  if (unwanted.length) fail(409, `${d.name} isn't looking for ${unwanted.join(" or ")}s.`);
  const t = now();
  const open = await env.DB.prepare("SELECT id, dairy_id FROM applications WHERE install = ? AND status = 'pending'").bind(me.id).all();
  if (open.results.some(a => a.dairy_id === d.id)) fail(409, `You already applied to ${d.name}.`);
  if (open.results.length >= APPLY_MAX_PENDING) fail(409, `You can have ${APPLY_MAX_PENDING} applications waiting at once.`);
  const denied = await env.DB.prepare("SELECT answered FROM applications WHERE install = ? AND dairy_id = ? AND status = 'denied' ORDER BY answered DESC LIMIT 1")
    .bind(me.id, d.id).first();
  if (denied && denied.answered + APPLY_COOLDOWN > t) {
    const hours = Math.ceil((denied.answered + APPLY_COOLDOWN - t) / 3600);
    fail(409, `You can apply to ${d.name} again in ${hours >= 24 ? `${Math.ceil(hours / 24)} days` : `${hours} hours`}.`);
  }
  const name = clean(b.name, 40);
  if (!name) fail(400, "Missing your character name.");
  const r = await env.DB.prepare(`INSERT INTO applications (dairy_id, install, name, world_name, roles, note, levels, created)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?) RETURNING id`)
    .bind(d.id, me.id, name, clean(b.worldName, 30), roleText(roles), clean(b.note, 200), clean(b.levels, 80), t).first();
  return { id: r.id, dairy: d.name };
}

async function withdrawApplication(env, me, id) {
  const a = await env.DB.prepare("SELECT * FROM applications WHERE id = ? AND install = ? AND status = 'pending'").bind(id, me.id).first();
  if (!a) fail(404, "That application isn't waiting anymore.");
  await env.DB.prepare("UPDATE applications SET status = 'withdrawn', answered = ? WHERE id = ?").bind(now(), id).run();
  return { ok: true };
}

async function answerer(env, me) {
  const mem = await membership(env, me.id);
  if (!mem) fail(403, "Join or register a dairy first.");
  if (!(await canAnswer(env, mem))) fail(403, "Only the owner (or farmers, if the owner allows it) can answer applications.");
  return mem;
}

async function dairyApplications(env, me) {
  const mem = await answerer(env, me);
  const rows = (await env.DB.prepare("SELECT * FROM applications WHERE dairy_id = ? AND status = 'pending' ORDER BY id").bind(mem.dairy_id).all()).results;
  return { applications: rows.map(a => ({ id: a.id, name: a.name, world: a.world_name, roles: roleList(a.roles), note: a.note, levels: a.levels, sent: a.created })) };
}

async function pendingApplication(env, mem, id) {
  const a = await env.DB.prepare("SELECT * FROM applications WHERE id = ? AND dairy_id = ? AND status = 'pending'").bind(id, mem.dairy_id).first();
  if (!a) fail(404, "That application was already answered or withdrawn.");
  return a;
}

async function acceptApplication(env, me, id, request) {
  const mem = await answerer(env, me);
  const a = await pendingApplication(env, mem, id);
  const b = await body(request);
  const wanted = roleList(a.roles);
  const roles = Array.isArray(b.roles) ? roleList(b.roles.join(",")).filter(r => wanted.includes(r)) : wanted;
  if (!roles.length) fail(400, "Accept at least one of the roles they asked for.");
  const t = now();
  if (await membershipIn(env, a.install, mem.dairy_id)) {
    await env.DB.prepare("UPDATE applications SET status = 'withdrawn', answered = ? WHERE id = ?").bind(t, id).run();
    fail(409, `${a.name} is already in your dairy.`);
  }
  await env.DB.batch([
    env.DB.prepare("INSERT INTO memberships (install, dairy_id, role, name, world_name, joined) VALUES (?, ?, ?, ?, ?, ?)")
      .bind(a.install, mem.dairy_id, roleText(roles), a.name, a.world_name, t),
    env.DB.prepare("UPDATE applications SET status = 'accepted', answered = ?, answered_by = ? WHERE id = ?").bind(t, me.id, id),
  ]);
  await syncSelfRoles(env, a.install);
  const names = { cow: "Cow", farmer: "Farmer", bull: "Bull" };
  await notice(env, a.install, `${mem.dairy_name} accepted you as a ${roles.map(r => names[r]).join(" and ")}! You're a member now.`);
  return { ok: true, name: a.name, roles };
}

async function denyApplication(env, me, id) {
  const mem = await answerer(env, me);
  const a = await pendingApplication(env, mem, id);
  await env.DB.prepare("UPDATE applications SET status = 'denied', answered = ?, answered_by = ? WHERE id = ?").bind(now(), me.id, id).run();
  await notice(env, a.install, `${mem.dairy_name} isn't taking you this time. You can apply to other dairies, or to them again in 3 days.`);
  return { ok: true, name: a.name };
}

async function setApplying(env, me, request) {
  const d = await ownedDairy(env, me);
  const b = await body(request);
  const looking = roleList((Array.isArray(b.lookingFor) ? b.lookingFor : []).join(","));
  await env.DB.prepare(`INSERT INTO dairy_applying (dairy_id, looking_for, farmers_answer) VALUES (?, ?, ?)
      ON CONFLICT(dairy_id) DO UPDATE SET looking_for = excluded.looking_for, farmers_answer = excluded.farmers_answer`)
    .bind(d.id, looking.join(","), b.farmersAnswer ? 1 : 0).run();
  return { lookingFor: looking, farmersAnswer: !!b.farmersAnswer };
}

// ---------------------------------------------------------------- directory

function listing(row, me) {
  const mine = row.owner === me.id;
  const open = !!row.is_public || mine;
  return {
    id: row.id,
    name: row.name,
    description: row.description,
    isPublic: !!row.is_public,
    mine,
    owner: row.show_owner ? row.owner_name : "",
    worldName: row.world_name,
    dcName: dcFor(row.world_name, row.dc_name),
    // The address only goes to other players when the owner made the dairy public
    houseId: open && /^[0-9]+$/.test(row.house_id) ? row.house_id : null,
    area: open && row.a_territory ? {
      territory: row.a_territory, world: row.a_world, house: row.a_house, x: row.a_x, y: row.a_y, z: row.a_z,
      mapId: row.a_map, zone: row.a_zone,
    } : null,
    world: open ? row.world : null,
    district: open ? row.district : "",
    districtKind: open ? row.district_kind : 0,
    ward: open ? row.ward : null,
    plot: open ? row.plot : null,
    room: open ? row.room : null,
    members: row.members || 0,
    lookingFor: roleList(row.looking_for || ""),
    cowsHere: row.here || 0,
    openOrders: open ? row.orders || 0 : 0,
    level: levelWithFloor(row.xp || 0, row.level_floor),
    weekXp: row.week === weekKey() ? row.week_xp || 0 : 0,
    pumpUntil: (row.pump_until || 0) > now() ? row.pump_until : 0,   // the Velvet pump is running until then
    needsMilk: !!row.needs?.milk, needsSeed: !!row.needs?.seed,      // asking for deliveries (they pay 50% more)
    updated: row.updated,
  };
}

async function listDairies(env, me) {
  const t = now();
  const rows = await env.DB.prepare(`
    SELECT d.*, p.xp, p.week, p.week_xp, lf.level AS level_floor,
      a.territory AS a_territory, a.world AS a_world, a.house AS a_house, a.x AS a_x, a.y AS a_y, a.z AS a_z, a.map_id AS a_map, a.zone AS a_zone,
      (SELECT COUNT(*) FROM installs i WHERE i.at_dairy = d.id AND i.last_seen >= ?2) AS here,
      (SELECT COUNT(*) FROM memberships m WHERE m.dairy_id = d.id) AS members,
      (SELECT COUNT(*) FROM orders o WHERE o.dairy_id = d.id AND o.status = 'open') AS orders,
      (SELECT looking_for FROM dairy_applying ap WHERE ap.dairy_id = d.id) AS looking_for,
      (SELECT until FROM dairy_pump dp WHERE dp.dairy_id = d.id) AS pump_until
    FROM dairies d LEFT JOIN dairy_progress p ON p.dairy_id = d.id LEFT JOIN dairy_area a ON a.dairy_id = d.id LEFT JOIN dairy_level_floor lf ON lf.dairy_id = d.id
    WHERE ${LISTED} OR d.owner = ?3
    ORDER BY COALESCE(p.xp, 0) DESC, here DESC, d.is_public DESC, d.updated DESC
    LIMIT 500`).bind(t - LISTING_MAX_AGE, t - ONLINE_WINDOW, me.id).all();
  // Last season's top three wear their titles on the list
  const { cur } = seasonAt(env, t);
  const titles = t >= cur.closes ? Object.fromEntries((await env.DB.prepare(`SELECT dairy_id, SUM(oz) AS oz FROM season_pours WHERE season = ?
      GROUP BY dairy_id ORDER BY oz DESC LIMIT 3`).bind(cur.id).all()).results.map((r, i) => [r.dairy_id, SEASON_TITLES[i]])) : {};
  const needs = await needsMap(env);
  return { online: await onlineCount(env), dairies: rows.results.map(r => ({ ...listing({ ...r, needs: needs[r.id] }, me), seasonTitle: titles[r.id] || "" })), applications: await myApplications(env, me) };
}

/** Everything about the dairy you belong to: members (with their shared status), stalls, pending invites. */
async function myDairy(env, me) {
  const mem = await membership(env, me.id);
  if (!mem) return { dairy: null };
  if (env.BOTS === "on") await tickBots(env, mem.dairy_id);
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(mem.dairy_id).first();
  const t = now();
  const members = (await env.DB.prepare(`
      SELECT m.install, m.role, m.name, m.world_name, m.status, i.last_seen, i.version, i.at_dairy, q.milk_oz AS quota_oz, q.seed_oz AS bull_quota_oz,
        COALESCE(mk.until, 0) AS musk_until
      FROM memberships m LEFT JOIN installs i ON i.id = m.install LEFT JOIN quota_amounts q ON q.install = m.install AND q.dairy_id = m.dairy_id
        LEFT JOIN musks mk ON mk.install = m.install
      WHERE m.dairy_id = ? ORDER BY m.joined`).bind(d.id).all()).results;
  const stalls = (await env.DB.prepare(
    "SELECT s.*, COALESCE(c.until, 0) AS clean_until, (b.stall_id IS NOT NULL) AS breed, COALESCE(b.loaded, 0) AS loaded, u.cleaned AS u_cleaned, u.used AS u_used, u.tracked AS u_tracked FROM stalls s LEFT JOIN stall_clean c ON c.stall_id = s.id LEFT JOIN breed_stalls b ON b.stall_id = s.id LEFT JOIN stall_use u ON u.stall_id = s.id WHERE s.dairy_id = ? ORDER BY s.created")
    .bind(d.id).all()).results;
  const canInvite = mem.is_owner || hasRole(mem, "farmer");
  const invites = canInvite ? (await env.DB.prepare(
    "SELECT id, to_name, role, expires FROM invites WHERE dairy_id = ? AND status = 'pending' AND expires >= ? ORDER BY created")
    .bind(d.id, t).all()).results : [];
  return {
    dairy: {
      id: d.id, name: d.name, description: d.description, isPublic: !!d.is_public, showOwner: !!d.show_owner,
      houseId: d.house_id, world: d.world, worldName: d.world_name, district: d.district, districtKind: d.district_kind,
      ward: d.ward, plot: d.plot, room: d.room,
      area: areaRow(await env.DB.prepare("SELECT * FROM dairy_area WHERE dairy_id = ?").bind(d.id).first()),
      privateArea: areaRow(await env.DB.prepare("SELECT * FROM dairy_private WHERE dairy_id = ?").bind(d.id).first()),
    },
    you: { id: me.id, role: primaryRole(mem.role), roles: roleList(mem.role), isOwner: !!mem.is_owner,
      // a farmer's tank rules for today (what's left of their milk and seed, where their milk may go); none for the owner
      allowance: hasRole(mem, "farmer") ? await allowanceOf(env, mem) : null },
    members: members.map(m => ({
      id: m.install, name: m.name, world: m.world_name, role: primaryRole(m.role), roles: roleList(m.role), isOwner: m.install === d.owner,
      online: (m.last_seen || 0) >= t - ONLINE_WINDOW, lastSeen: m.last_seen || 0, version: m.version || "", status: safeParse(m.status),
      // In THIS dairy right now (their plugin's own "in a dairy" can mean another dairy they're visiting)
      here: (m.last_seen || 0) >= t - ONLINE_WINDOW && m.at_dairy === d.id,
      quotaOz: m.quota_oz, bullQuotaOz: m.bull_quota_oz, muskUntil: m.musk_until,
    })),
    stalls: stalls.map(s => ({ id: s.id, name: s.name, x: s.x, y: s.y, z: s.z, tier: s.tier, cleanUntil: s.clean_until > t ? s.clean_until : 0, breed: !!s.breed, loaded: s.loaded || 0, ...stallUseOf(s) })),
    progress: await progressOut(env, d.id, stalls.length),
    invites: invites.map(i => ({ id: i.id, name: i.to_name, role: i.role, expires: i.expires })),
    applying: await applyingOut(env, d.id, mem),
    // Players from other dairies visiting this (public) dairy right now: its farmers can hand milk them (with an Allow)
    guests: d.is_public ? (await env.DB.prepare(`
        SELECT m.install, m.role, m.name, m.world_name, m.status, i.last_seen, i.version
        FROM installs i JOIN memberships m ON m.install = i.id
        WHERE i.at_dairy = ? AND i.last_seen >= ?
          AND NOT EXISTS (SELECT 1 FROM memberships x WHERE x.install = i.id AND x.dairy_id = ?)
        GROUP BY i.id`).bind(d.id, t - ONLINE_WINDOW, d.id).all()).results
      .map(m => ({
        id: m.install, name: m.name, world: m.world_name, role: primaryRole(m.role), roles: roleList(m.role), isOwner: false,
        online: true, lastSeen: m.last_seen || 0, version: m.version || "", status: safeParse(m.status), guest: true, here: true,
      })) : [],
  };
}

async function progressOut(env, dairyId, stallCount) {
  const p = await progressOf(env, dairyId);
  const donors = (await env.DB.prepare("SELECT name, coins FROM donations WHERE dairy_id = ? AND coins > 0 ORDER BY coins DESC LIMIT 10")
    .bind(dairyId).all()).results;
  return {
    xp: p.xp, level: p.level, levelXp: Math.min(p.xp, xpToReach(p.level)), nextXp: p.level >= MAX_LEVEL ? null : xpToReach(p.level + 1),
    fund: p.fund, weekXp: p.weekXp, week: weekKey(),
    stallSlots: stallSlots(p.level), maxTier: maxTier(p.level), nextStallPrice: stallPrice(stallCount), tierPrices: TIER_PRICE,
    cooler: await coolerOf(env, dairyId), coolerMax: COOLER_MAX, coolerOz: COOLER_OZ, visitorCare: await visitorCareOn(env, dairyId),
    needs: (await needsMap(env, dairyId))[dairyId] || { milk: false, seed: false, milkAuto: false, seedAuto: false, milkAsked: false, seedAsked: false },
    // Stalls removed and kept: placing a stall uses the best of these first, free
    stallSpares: (await env.DB.prepare("SELECT tier, n FROM stall_spares WHERE dairy_id = ? AND n > 0 ORDER BY tier DESC").bind(dairyId).all()).results,
    donors: donors.map(x => ({ name: x.name, coins: x.coins })),
    tank: await tankOf(env, dairyId),
    bell: await bellOf(env, dairyId),
    payBonus: payBonus(p.level),
    contract: await contractOut(env, dairyId, p.level),
    feedBin: await feedBinOf(env, dairyId),
    feedBinShop: Object.entries(FEED_BIN).filter(([, f]) => !f.lab).map(([item, f]) => ({ item, name: f.name, level: f.level, price: f.price })),
    lab: await labDoneOf(env, dairyId),
    pumpUntil: await pumpUntilOf(env, dairyId), pumpCost: PUMP_COST, pumpLevel: PUMP_LEVEL, pumpMinutes: (PUMP_SECONDS + ((await labDoneOf(env, dairyId)).includes("pumpoil") ? 1800 : 0)) / 60,
  };
}

/** The feeding bell: who rang it last, and when it can ring again (the Ring button stays grey until then). */
async function bellOf(env, dairyId) {
  const rung = await env.DB.prepare("SELECT created, name FROM dairy_notice WHERE dairy_id = ? AND kind = 'feedingBell' ORDER BY id DESC LIMIT 1").bind(dairyId).first();
  return { by: rung?.name || "", at: rung?.created || 0, readyAt: rung ? rung.created + BELL_GAP : 0 };
}

/** The dairy's milk tank by grade, and its top pumpers. */
async function tankOf(env, dairyId) {
  const rows = (await env.DB.prepare("SELECT grade, oz FROM dairy_tank WHERE dairy_id = ?").bind(dairyId).all()).results;
  // Milk isn't graded any more: everything shows as plain ounces (in the first slot, for older plugins)
  const byGrade = [0, 0, 0, 0, 0];
  let seed = 0;
  for (const r of rows) {
    if (r.grade === SEED_TANK_GRADE) seed += r.oz;
    else if (r.grade >= 0) byGrade[0] += r.oz;
  }
  byGrade[0] = Math.round(byGrade[0] * 10) / 10;
  const top = (await env.DB.prepare("SELECT name, oz FROM tank_contrib WHERE dairy_id = ? AND install NOT LIKE 'seed:%' ORDER BY oz DESC LIMIT 10").bind(dairyId).all()).results;
  const seedTop = (await env.DB.prepare("SELECT name, oz FROM tank_contrib WHERE dairy_id = ? AND install LIKE 'seed:%' ORDER BY oz DESC LIMIT 10").bind(dairyId).all()).results;
  return {
    byGrade,
    total: Math.round(byGrade.reduce((a, v) => a + v, 0) * 10) / 10,
    pumpers: top.map(x => ({ name: x.name, oz: Math.round(x.oz * 10) / 10 })),
    seed: Math.round(seed * 100) / 100,
    seedPumpers: seedTop.map(x => ({ name: x.name, oz: Math.round(x.oz * 100) / 100 })),
  };
}

function safeParse(s) {
  try {
    return s ? JSON.parse(s) : null;
  } catch {
    return null;
  }
}

/**
 * Registers or updates your dairy. The plugin only offers this inside your own estate; the server makes sure
 * an address is registered once and each owner has one dairy. Registering makes you a member (leaving any other dairy).
 */
async function putDairy(env, me, request) {
  const b = await body(request);
  const name = clean(b.name, 32);
  if (!name) fail(400, "Give your dairy a name.");
  const area = readArea(b.area);
  if (area) area.whole = 0;   // whole-house is for private places only
  const existing = await env.DB.prepare("SELECT * FROM dairies WHERE owner = ?").bind(me.id).first();
  const ownerRoles = Array.isArray(b.roles) ? roleList(b.roles.join(",")) : PLAY_ROLES.includes(b.role) ? roleList(b.role) : [];   // no role until they pick one
  const role = roleText(ownerRoles);
  const t = now();
  let hid, world, ward, plot, room, districtKind;
  if (area) {
    // A box anywhere: it can't overlap another dairy's box in the same zone, world and house
    const others = await boxesAt(env, area, existing ? existing.id : null);
    if (others.some(r => overlaps(r, area))) fail(409, "That overlaps another dairy. Move or shrink your box.");
    hid = `area:${me.id}`;
    world = area.world; room = 0;
    // Outdoors in a residential district: which ward (the zone alone doesn't say), so the list and Visit can use it
    ward = area.house ? 0 : Math.max(0, Math.min(60, Math.floor(Number(b.outdoorWard) || 0)));
    districtKind = ward > 0 ? Math.max(0, Math.min(1000, Math.floor(Number(b.districtKind) || 0))) : 0;
    plot = ward > 0 ? Math.max(0, Math.min(60, Math.floor(Number(b.outdoorPlot) || 0))) : 0;   // the yard the box is in (0: on the street)
  } else if (existing) {
    if (b.houseId != null && String(b.houseId) !== existing.house_id) fail(409, `You already own ${existing.name}. Remove it before registering another.`);
    // Just updating the name, listing or role
    hid = existing.house_id; world = existing.world; ward = existing.ward; plot = existing.plot; room = existing.room; districtKind = existing.district_kind;
  } else {
    hid = houseId(b.houseId);
    world = int(b.world, 1, 100000, "world");
    ward = int(b.ward, 1, 60, "ward");
    plot = int(b.plot, 1, 120, "plot");
    room = int(b.room ?? 0, 0, 1000, "room");
    districtKind = int(b.districtKind ?? 0, 0, 1000, "district");
    const atAddress = await dairyAt(env, hid);
    if (atAddress && atAddress.owner !== me.id) fail(409, "This address is already registered as a dairy.");
  }

  // World and data center names: only from a client that says which world they're for, and only if that's the
  // dairy's world (older plugins sent wherever the owner was standing, so a listing saved while visiting another
  // data center showed the wrong one)
  let worldName = clean(b.worldName, 30), dcName = clean(b.dcName, 30);
  if (existing && !area && Number(b.namesFor) !== Number(world)) {
    worldName = existing.world_name;
    dcName = existing.dc_name;
  }
  dcName = dcFor(worldName, dcName);

  const id = existing ? existing.id : randomId();
  await env.DB.prepare(`
    INSERT INTO dairies (id, owner, house_id, name, description, is_public, show_owner, owner_name, world, world_name, dc_name,
                         district, district_kind, ward, plot, room, updated)
    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
    ON CONFLICT(owner) DO UPDATE SET
      name = excluded.name, description = excluded.description, is_public = excluded.is_public,
      show_owner = excluded.show_owner, owner_name = excluded.owner_name, world_name = excluded.world_name,
      dc_name = excluded.dc_name, district = excluded.district, district_kind = excluded.district_kind, updated = excluded.updated,
      house_id = excluded.house_id, world = excluded.world, ward = excluded.ward, plot = excluded.plot, room = excluded.room`)
    .bind(id, me.id, hid, name, clean(b.description, 140), b.isPublic ? 1 : 0, b.showOwner ? 1 : 0,
      clean(b.ownerName, 40), world, worldName, dcName,
      clean(area ? area.zone : b.district, 30), districtKind, ward, plot, room, t).run();

  if (area) {
    await env.DB.prepare(`INSERT INTO dairy_area (dairy_id, territory, world, house, x, y, z, width, length, height, rot, map_id, zone)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
      ON CONFLICT(dairy_id) DO UPDATE SET territory = excluded.territory, world = excluded.world, house = excluded.house,
        x = excluded.x, y = excluded.y, z = excluded.z, width = excluded.width, length = excluded.length, height = excluded.height,
        rot = excluded.rot, map_id = excluded.map_id, zone = excluded.zone`)
      .bind(id, area.territory, area.world, area.house, area.x, area.y, area.z, area.width, area.length, area.height, area.rot, area.mapId, area.zone).run();
  }

  if (!existing) {
    // The owner joins their own dairy (staying in any others) and plays in it now
    const status = (await env.DB.prepare("SELECT status FROM memberships WHERE install = ? LIMIT 1").bind(me.id).first())?.status || "";
    await env.DB.batch([
      env.DB.prepare(
        "INSERT INTO memberships (install, dairy_id, role, name, world_name, status, joined) VALUES (?, ?, ?, ?, ?, ?, ?) ON CONFLICT(install, dairy_id) DO UPDATE SET role = excluded.role")
        .bind(me.id, id, role, clean(b.ownerName, 40), clean(b.worldName, 30), status, t),
      setActive(env, me.id, id),
    ]);
    await syncSelfRoles(env, me.id);
  }

  // Private dairies keep their buy orders: farmers deliver to them from their own dairies
  return { id };
}

/** The owner sets their dairy's private place (a home or apartment): only members ever count as "in" it. */
async function putPrivate(env, me, request) {
  const d = await ownedDairy(env, me);
  const area = readArea((await body(request)).area);
  if (!area) fail(400, "Mark out the private place first.");
  if (area.whole && !area.house) fail(400, "Go inside the house or apartment to use the whole of it.");
  if ((await boxesAt(env, area, d.id)).some(r => overlaps(r, area))) fail(409, "That overlaps another dairy. Move or shrink the box.");
  await env.DB.prepare(`INSERT INTO dairy_private (dairy_id, territory, world, house, x, y, z, width, length, height, rot, map_id, zone, whole)
    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
    ON CONFLICT(dairy_id) DO UPDATE SET territory = excluded.territory, world = excluded.world, house = excluded.house,
      x = excluded.x, y = excluded.y, z = excluded.z, width = excluded.width, length = excluded.length, height = excluded.height,
      rot = excluded.rot, map_id = excluded.map_id, zone = excluded.zone, whole = excluded.whole`)
    .bind(d.id, area.territory, area.world, area.house, area.x, area.y, area.z, area.width, area.length, area.height, area.rot, area.mapId, area.zone, area.whole).run();
  return { ok: true };
}

async function deletePrivate(env, me) {
  const d = await ownedDairy(env, me);
  await env.DB.prepare("DELETE FROM dairy_private WHERE dairy_id = ?").bind(d.id).run();
  return { ok: true };
}

async function deleteDairy(env, me) {
  const d = await ownedDairy(env, me);
  await refundOpenOrders(env, me.id, "Your dairy was closed, so this buy order was cancelled.");
  const others = (await env.DB.prepare("SELECT install FROM memberships WHERE dairy_id = ? AND install != ?").bind(d.id, me.id).all()).results;
  for (const m of others) await notice(env, m.install, `${d.name} closed, so you're no longer a member.`);
  await env.DB.batch([
    env.DB.prepare("DELETE FROM memberships WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM quota_amounts WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM stalls WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM dairy_progress WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM donations WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM dairy_tank WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM tank_contrib WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM contracts WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM dairy_area WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM dairy_private WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM shelf WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM shelf_price WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("DELETE FROM contract_contrib WHERE dairy_id = ?").bind(d.id),
    env.DB.prepare("UPDATE invites SET status = 'cancelled' WHERE dairy_id = ? AND status = 'pending'").bind(d.id),
    env.DB.prepare("DELETE FROM dairies WHERE id = ?").bind(d.id),
  ]);
  return { ok: true };
}

// ---------------------------------------------------------------- invites and members

/** Owners invite farmers, cows and bulls; farmers invite cows and bulls. */
async function invite(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem) fail(403, "Join or register a dairy first.");
  const role = String(b.role ?? "");
  if (!INVITE_ROLES.includes(role)) fail(400, "Bad role.");
  if (!mem.is_owner && !hasRole(mem, "farmer")) fail(403, "Only the owner and farmers can invite.");
  if (!isHash(b.toHash)) fail(400, "Bad player.");
  // Someone who blocked you can't be invited by you
  const holder = await env.DB.prepare("SELECT install FROM char_owners WHERE char_hash = ?").bind(b.toHash).first();
  if (holder && await blockedBy(env, holder.install, me)) fail(403, "You can't invite them.");
  const toName = clean(b.toName, 40);

  const count = await env.DB.prepare("SELECT COUNT(*) AS n FROM memberships WHERE dairy_id = ?").bind(mem.dairy_id).first();
  if (count.n >= MAX_MEMBERS) fail(400, `A dairy can have up to ${MAX_MEMBERS} members.`);
  const already = await env.DB.prepare(
    "SELECT 1 FROM memberships m JOIN installs i ON i.id = m.install WHERE m.dairy_id = ? AND i.char_hash = ?").bind(mem.dairy_id, b.toHash).first();
  if (already) fail(409, `${toName} is already in your dairy.`);
  const t = now();
  await env.DB.prepare("UPDATE invites SET status = 'cancelled' WHERE dairy_id = ? AND to_hash = ? AND status = 'pending'")
    .bind(mem.dairy_id, b.toHash).run();
  const r = await env.DB.prepare(
    "INSERT INTO invites (dairy_id, from_install, to_hash, to_name, role, created, expires) VALUES (?, ?, ?, ?, ?, ?, ?) RETURNING id")
    .bind(mem.dairy_id, me.id, b.toHash, toName, role, t, t + INVITE_TTL).first();
  return { id: r.id };
}

async function pendingInviteFor(env, me, id, charHash) {
  const hash = isHash(charHash) ? charHash : me.char_hash;
  const i = await env.DB.prepare("SELECT * FROM invites WHERE id = ? AND status = 'pending' AND expires >= ?").bind(id, now()).first();
  if (!i || !hash || i.to_hash !== hash) fail(404, "That invite isn't for you, or it expired.");
  if (!(await ownsChar(env, me, hash))) fail(403, "This character is linked to another install. Restore it (/milkers restore) to use it here.");
  return i;
}

async function acceptInvite(env, me, id, request) {
  const b = await body(request);
  const i = await pendingInviteFor(env, me, id, b.charHash);
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(i.dairy_id).first();
  if (!d) fail(404, "That dairy closed.");
  const old = await membershipIn(env, me.id, d.id);
  if (old) {
    // Already in this dairy: the invite adds the role
    await env.DB.batch([
      env.DB.prepare("UPDATE memberships SET role = ? WHERE install = ? AND dairy_id = ?").bind(roleText(roleList(old.role + "," + i.role)), me.id, d.id),
      env.DB.prepare("UPDATE invites SET status = 'accepted' WHERE id = ?").bind(id),
    ]);
    await notice(env, i.from_install, `${i.to_name} accepted: now also a ${i.role} at ${d.name}.`);
    return { ok: true, dairy: d.name, role: i.role, left: null };
  }
  // Joining keeps your other dairies; you play in the new one now
  const status = (await env.DB.prepare("SELECT status FROM memberships WHERE install = ? LIMIT 1").bind(me.id).first())?.status || "";
  await env.DB.batch([
    env.DB.prepare("INSERT INTO memberships (install, dairy_id, role, name, world_name, status, joined) VALUES (?, ?, ?, ?, ?, ?, ?)")
      .bind(me.id, d.id, i.role, clean(b.name, 40) || i.to_name, clean(b.worldName, 30), status, now()),
    env.DB.prepare("UPDATE invites SET status = 'accepted' WHERE id = ?").bind(id),
    setActive(env, me.id, d.id),
  ]);
  await syncSelfRoles(env, me.id);
  await notice(env, i.from_install, `${i.to_name} joined ${d.name} as a ${i.role}.`);
  return { ok: true, dairy: d.name, role: i.role, left: null };
}

async function declineInvite(env, me, id) {
  const i = await pendingInviteFor(env, me, id, null);
  await env.DB.prepare("UPDATE invites SET status = 'declined' WHERE id = ?").bind(id).run();
  await notice(env, i.from_install, `${i.to_name} declined the invite.`);
  return { ok: true };
}

async function cancelInvite(env, me, id) {
  const i = await env.DB.prepare("SELECT * FROM invites WHERE id = ? AND status = 'pending'").bind(id).first();
  if (!i) fail(404, "That invite is already gone.");
  const mem = await membership(env, me.id);
  if (i.from_install !== me.id && !(mem && mem.is_owner && mem.dairy_id === i.dairy_id)) fail(403, "Not your invite.");
  await env.DB.prepare("UPDATE invites SET status = 'cancelled' WHERE id = ?").bind(id).run();
  return { ok: true };
}

async function leave(env, me) {
  const mem = await membership(env, me.id);
  if (!mem) fail(404, "You aren't in a dairy.");
  if (mem.is_owner) fail(400, "You own this dairy. Close it instead (Dairy tab).");
  await env.DB.batch([
    env.DB.prepare("DELETE FROM memberships WHERE install = ? AND dairy_id = ?").bind(me.id, mem.dairy_id),
    env.DB.prepare("DELETE FROM quota_amounts WHERE install = ? AND dairy_id = ?").bind(me.id, mem.dairy_id),
    env.DB.prepare("DELETE FROM active_dairy WHERE install = ?").bind(me.id),
  ]);
  return { ok: true };
}

/** Owners remove anyone but themselves; farmers remove cows and bulls. */
async function removeMember(env, me, target) {
  const mem = await membership(env, me.id);
  const them = mem && await membershipIn(env, target, mem.dairy_id);
  if (!mem || !them) fail(404, "They aren't in your dairy.");
  if (them.is_owner) fail(400, "The owner can't be removed.");
  const allowed = mem.is_owner || (hasRole(mem, "farmer") && !hasRole(them, "farmer"));
  if (!allowed) fail(403, "You can't remove them.");
  await env.DB.batch([
    env.DB.prepare("DELETE FROM memberships WHERE install = ? AND dairy_id = ?").bind(target, mem.dairy_id),
    env.DB.prepare("DELETE FROM quota_amounts WHERE install = ? AND dairy_id = ?").bind(target, mem.dairy_id),
  ]);
  await notice(env, target, `You were removed from ${mem.dairy_name}.`);
  return { ok: true };
}

/**
 * Add or remove one role. Anyone can add cow or bull to themselves; farmer is given by a farmer or the owner
 * (owners can give themselves anything, and anyone else is asked first); you drop any of your own roles any time, and only the
 * owner takes a role away from someone else.
 */
async function changeRoles(env, me, target, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  const them = target === me.id ? mem : await membershipIn(env, target, mem.dairy_id);
  if (!them) fail(404, "They aren't in your dairy.");
  const add = b.add ? String(b.add) : null, remove = b.remove ? String(b.remove) : null;
  const self = target === me.id;
  let list = roleList(them.role);
  if (add) {
    if (!INVITE_ROLES.includes(add)) fail(400, "Bad role.");
    const ok = mem.is_owner
      || (add === "farmer" ? hasRole(mem, "farmer") && !self : self || hasRole(mem, "farmer"));
    if (!ok) fail(403, add === "farmer" ? "Farmer is given by a farmer or the owner." : "Only the owner and farmers can give others a role.");
    if (add === "farmer" && !self && !list.includes("farmer")) {
      // Being a farmer is asked, not given: they get an invite to accept or decline (accepting adds the role)
      const who = await env.DB.prepare("SELECT char_hash FROM installs WHERE id = ?").bind(target).first();
      if (!who?.char_hash) fail(409, `${them.name} needs to log in with Eorzea Milkers once before you can ask them.`);
      const t = now();
      await env.DB.batch([
        env.DB.prepare("UPDATE invites SET status = 'cancelled' WHERE dairy_id = ? AND to_hash = ? AND status = 'pending'").bind(mem.dairy_id, who.char_hash),
        env.DB.prepare("INSERT INTO invites (dairy_id, from_install, to_hash, to_name, role, created, expires) VALUES (?, ?, ?, ?, 'farmer', ?, ?)")
          .bind(mem.dairy_id, me.id, who.char_hash, them.name || "", t, t + INVITE_TTL),
      ]);
      await notice(env, target, `${mem.name || "Your dairy"} asked you to be a farmer at ${mem.dairy_name}. Accept or decline it on the Network tab.`);
      return { ok: true, roles: list, asked: true };
    }
    if (!list.includes(add)) list = roleList(list.concat(add).join(","));
  }
  if (remove) {
    if (SELF_ROLES.includes(remove) && !self) fail(400, `${remove === "cow" ? "Cow" : "Bull"} is theirs in every dairy; only they can drop it. You can remove them from your dairy instead.`);
    // You can drop any role of yours any time; only the owner takes one away from someone else
    if (!mem.is_owner && !self) fail(403, "Only the owner can take a role away.");
    list = list.filter(r => r !== remove);
  }
  const everywhere = self && SELF_ROLES.includes(add || remove);
  if (everywhere) {
    // Your own cow or bull: the same in every dairy of yours
    const rows = (await env.DB.prepare("SELECT dairy_id, role FROM memberships WHERE install = ?").bind(target).all()).results;
    await env.DB.batch(rows.map(x => {
      let l = roleList(x.role);
      if (add && !l.includes(add)) l = roleList(l.concat(add).join(","));
      if (remove) l = l.filter(r => r !== remove);
      return env.DB.prepare("UPDATE memberships SET role = ? WHERE install = ? AND dairy_id = ?").bind(roleText(l), target, x.dairy_id);
    }));
  } else
    await env.DB.prepare("UPDATE memberships SET role = ? WHERE install = ? AND dairy_id = ?").bind(roleText(list), target, mem.dairy_id).run();
  if (!self) await notice(env, target, add ? `You're now also a ${add} at ${mem.dairy_name}.` : `You're no longer a ${remove} at ${mem.dairy_name}.`);
  return { ok: true, roles: list };
}

async function setRole(env, me, target, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem || !mem.is_owner) fail(403, "Only the owner can change roles.");
  const them = await membershipIn(env, target, mem.dairy_id);
  if (!them) fail(404, "They aren't in your dairy.");
  const allowed = them.is_owner ? PLAY_ROLES : INVITE_ROLES;
  if (!allowed.includes(b.role)) fail(400, "Bad role.");
  await env.DB.prepare("UPDATE memberships SET role = ? WHERE install = ? AND dairy_id = ?").bind(b.role, target, mem.dairy_id).run();
  if (target !== me.id) await notice(env, target, `You're now a ${b.role} at ${mem.dairy_name}.`);
  return { ok: true };
}

// ---------------------------------------------------------------- stalls

async function addStall(env, me, request) {
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const count = await env.DB.prepare("SELECT COUNT(*) AS n FROM stalls WHERE dairy_id = ?").bind(d.id).first();
  const p = await progressOf(env, d.id);
  if (count.n >= STALL_CAP) fail(400, `A dairy can have up to ${STALL_CAP} stalls.`);
  // A stall removed earlier goes back up free, at its tier (the best one kept first)
  const spare = await env.DB.prepare("UPDATE stall_spares SET n = n - 1 WHERE dairy_id = ? AND tier = (SELECT MAX(tier) FROM stall_spares WHERE dairy_id = ? AND n > 0) AND n > 0 RETURNING tier")
    .bind(d.id, d.id).first();
  let tier = 1;
  if (spare) tier = spare.tier;
  else {
    const price = stallPrice(count.n);
    if (!(await spendFund(env, d.id, price))) fail(400, `A new stall costs ${price} coins from the dairy fund.`);
  }
  const id = randomId();
  await env.DB.prepare("INSERT INTO stalls (id, dairy_id, name, x, y, z, tier, created) VALUES (?, ?, ?, ?, ?, ?, ?, ?)")
    .bind(id, d.id, clean(b.name, 24) || `Stall ${count.n + 1}`, num(b.x, "x"), num(b.y, "y"), num(b.z, "z"), tier, now()).run();
  return { id, tier, free: !!spare };
}

async function removeStall(env, me, id) {
  const d = await ownedDairy(env, me);
  const r = await env.DB.prepare("DELETE FROM stalls WHERE id = ? AND dairy_id = ? RETURNING id, tier").bind(id, d.id).first();
  if (!r) fail(404, "That stall is already gone.");
  // Kept as a spare: the next stall placed goes up free, at this tier
  await env.DB.prepare("INSERT INTO stall_spares (dairy_id, tier, n) VALUES (?, ?, 1) ON CONFLICT(dairy_id, tier) DO UPDATE SET n = n + 1")
    .bind(d.id, r.tier || 1).run();
  return { ok: true, spare: r.tier || 1 };
}

/** The owner moves a stall to a new seat; it keeps its name and tier. */
async function moveStall(env, me, id, request) {
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const num = v => {
    const x = Number(v);
    if (!Number.isFinite(x) || Math.abs(x) > 5000) fail(400, "Bad position.");
    return x;
  };
  const name = b.name != null ? clean(b.name, 24) : null;
  const r = await env.DB.prepare("UPDATE stalls SET x = ?, y = ?, z = ?, name = COALESCE(?, name) WHERE id = ? AND dairy_id = ? RETURNING id")
    .bind(num(b.x), num(b.y), num(b.z), name || null, id, d.id).first();
  if (!r) fail(404, "That stall is gone.");
  return { ok: true };
}

/** One tier at a time, up to 4. The owner's plugin takes the coins. */
async function upgradeStall(env, me, id, request) {
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const tier = int(b.tier, 2, 4, "tier");
  const p = await progressOf(env, d.id);
  if (tier > maxTier(p.level)) fail(400, `Your dairy needs level ${tier >= 4 ? 12 : 5} for that.`);
  const s = await env.DB.prepare("SELECT tier FROM stalls WHERE id = ? AND dairy_id = ?").bind(id, d.id).first();
  if (!s || s.tier !== tier - 1) fail(409, "That stall changed; refresh and try again.");
  if (!(await spendFund(env, d.id, TIER_PRICE[tier]))) fail(400, `That upgrade costs ${TIER_PRICE[tier]} coins from the dairy fund.`);
  const r = await env.DB.prepare("UPDATE stalls SET tier = ? WHERE id = ? AND dairy_id = ? AND tier = ? RETURNING id")
    .bind(tier, id, d.id, tier - 1).first();
  if (!r) {
    await env.DB.prepare("UPDATE dairy_progress SET fund = fund + ? WHERE dairy_id = ?").bind(TIER_PRICE[tier], d.id).run();
    fail(409, "That stall changed; refresh and try again.");
  }
  return { ok: true };
}

// ---------------------------------------------------------------- farmer chores

/** A farmer (or the owner) cleans a stall in their dairy: fresh for an hour, again once half an hour is left. */
/** When a stall can be cleaned again (unix seconds; 0: now) and whether it's been used since its last clean. */
function stallUseOf(s) {
  const cleaned = s.u_cleaned || 0;
  return { cleanAgain: cleaned ? cleaned + CLEAN_EVERY : 0, used: !s.u_tracked || (s.u_used || 0) > cleaned };
}

async function cleanStall(env, me, id) {
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  if (!mem.is_owner && !hasRole(mem, "farmer")) fail(403, "Only farmers and the owner clean stalls.");
  const at = await careDairy(env, me, mem, "clean its stalls");
  const s = await env.DB.prepare("SELECT id FROM stalls WHERE id = ? AND dairy_id = ?").bind(id, at.id).first();
  if (!s) fail(404, "That stall is gone.");
  const t = now();
  const u = await env.DB.prepare("SELECT cleaned, used, tracked FROM stall_use WHERE stall_id = ?").bind(id).first();
  if (u && u.cleaned && t - u.cleaned < CLEAN_EVERY)
    fail(400, `That stall was cleaned less than 2 hours ago. It can be cleaned again in ${Math.ceil((u.cleaned + CLEAN_EVERY - t) / 60)} min.`);
  if (u && u.tracked && u.used <= u.cleaned) fail(400, "Nobody has used that stall since it was last cleaned. Clean it after a cow or bull has been on it.");
  const until = t + CLEAN_SECONDS;
  await env.DB.batch([
    env.DB.prepare(`INSERT INTO stall_clean (stall_id, dairy_id, until, by_name) VALUES (?, ?, ?, ?)
      ON CONFLICT(stall_id) DO UPDATE SET until = excluded.until, by_name = excluded.by_name`).bind(id, at.id, until, mem.name || ""),
    env.DB.prepare(`INSERT INTO stall_use (stall_id, dairy_id, cleaned) VALUES (?, ?, ?)
      ON CONFLICT(stall_id) DO UPDATE SET cleaned = excluded.cleaned`).bind(id, at.id, t),
    ...(at.own ? [] : [addXpStmt(env, at.id, VISIT_CARE_XP)]),
  ]);
  return { ok: true, until, cleanAgain: t + CLEAN_EVERY };
}

const MAX_BLOCKS = 200;

/** The players this install has blocked (character ids), replacing the old list. */
async function putBlocks(env, me, request) {
  const b = await body(request);
  const hashes = [...new Set((Array.isArray(b.hashes) ? b.hashes : []).filter(isHash))].slice(0, MAX_BLOCKS);
  await env.DB.batch([
    env.DB.prepare("DELETE FROM blocks WHERE install = ?").bind(me.id),
    ...hashes.map(h => env.DB.prepare("INSERT OR IGNORE INTO blocks (install, char_hash) VALUES (?, ?)").bind(me.id, h)),
  ]);
  return { ok: true, blocked: hashes.length };
}

/**
 * Has this install blocked me? Goes by the character I play (only the one this install owns counts, so sending
 * someone else's id can't slip past a block, and sending a made-up one counts as blocked too).
 */
async function blockedBy(env, install, me) {
  const mine = await env.DB.prepare("SELECT 1 FROM char_owners WHERE char_hash = ? AND install = ?").bind(me.char_hash || "", me.id).first();
  if (!mine) return !!(await env.DB.prepare("SELECT 1 FROM blocks WHERE install = ? LIMIT 1").bind(install).first());
  return !!(await env.DB.prepare("SELECT 1 FROM blocks WHERE install = ? AND char_hash = ?").bind(install, me.char_hash).first());
}

/** Refuses when the player being cared for has blocked the one doing it (without saying so). */
async function checkNotBlocked(env, install, me) {
  if (await blockedBy(env, install, me)) fail(403, "You can't do that for them.");
}

/** A farmer grooms a cow of their dairy: the cow's plugin gets a Happy top-up through their inbox. */
async function groom(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem || !hasRole(mem, "farmer")) fail(403, "Only farmers groom cows and bulls.");
  const at = await careDairy(env, me, mem, "groom its cows and bulls");
  const cowId = String(b.cow || "");
  if (cowId === me.id) fail(400, "You can't groom yourself.");
  // Cows and bulls (bulls make seed with the same needs, so grooming helps them the same way)
  // (or a guest visiting your public dairy)
  const cow = await env.DB.prepare(`SELECT install, name FROM memberships WHERE install = ? AND (${ROLE_SQL} OR ${ROLE_SQL})
      AND (dairy_id = ? OR (install IN (SELECT id FROM installs WHERE at_dairy = ? AND last_seen >= ?)
        AND EXISTS (SELECT 1 FROM dairies WHERE id = ? AND is_public = 1)))`)
    .bind(cowId, "cow", "bull", at.id, at.id, now() - ONLINE_WINDOW, at.id).first();
  if (!cow) fail(400, "They aren't a cow or bull in this dairy (or visiting it).");
  await checkNotBlocked(env, cow.install, me);
  const t = now();
  const silk = await labCareFlag(env, at.id, "silkbrush");   // Silk brushes (a lab find): a better groom
  const last = await env.DB.prepare("SELECT at FROM grooms WHERE farmer = ? AND cow = ?").bind(me.id, cow.install).first();
  if (last && t - last.at < GROOM_COOLDOWN) fail(400, `You can groom ${cow.name} again in ${Math.ceil((GROOM_COOLDOWN - (t - last.at)) / 60)} min.`);
  await env.DB.batch([
    env.DB.prepare(`INSERT INTO grooms (farmer, cow, at) VALUES (?, ?, ?) ON CONFLICT(farmer, cow) DO UPDATE SET at = excluded.at`).bind(me.id, cow.install, t),
    inboxStmt(env, cow.install, "groom", 0, 0, silk, `${mem.name || "A farmer"} groomed you: Happy +${silk ? 8 : 6}% and Comfy +${silk ? 6 : 4}% for 20 minutes.`),
    ...(at.own ? [] : [addXpStmt(env, at.id, VISIT_CARE_XP)]),
  ]);
  return { ok: true, next: t + GROOM_COOLDOWN };
}

// ---------------------------------------------------------------- the dairy shelf

async function shelfPriceOf(env, dairyId, item) {
  const row = await env.DB.prepare("SELECT price FROM shelf_price WHERE dairy_id = ? AND item = ?").bind(dairyId, item).first();
  const it = SHELF_ITEMS[item];
  return row ? Math.min(Math.max(row.price, it.min), it.max) : it.price;
}

function shelfItem(b) {
  const item = String(b.item || "");
  if (!SHELF_ITEMS[item]) fail(400, "That can't go on the shelf.");
  return item;
}

/** What's on your dairy's shelf: each item, how many, and its price. */
async function shelfView(env, me) {
  const mem = await membership(env, me.id);
  if (!mem) return { items: [] };
  const rows = (await env.DB.prepare("SELECT item, SUM(qty) AS qty FROM shelf WHERE dairy_id = ? GROUP BY item").bind(mem.dairy_id).all()).results;
  const items = [];
  for (const [item, def] of Object.entries(SHELF_ITEMS)) {
    const r = rows.find(x => x.item === item);
    items.push({ item, name: def.name, qty: r ? r.qty : 0, price: await shelfPriceOf(env, mem.dairy_id, item), min: def.min, max: def.max });
  }
  return { items };
}

/** A farmer (or the owner) puts what they baked on the shelf. */
async function shelfStock(env, me, request) {
  const b = await body(request);
  const item = shelfItem(b);
  const qty = int(b.qty, 1, 50, "qty");
  const mem = await membership(env, me.id);
  if (!mem || !(mem.is_owner || hasRole(mem, "farmer"))) fail(403, "Only farmers and the owner stock the shelf.");
  if (SHELF_ITEMS[item].lab && !(await labDoneOf(env, mem.dairy_id)).includes(item)) fail(400, `Your dairy hasn't discovered ${SHELF_ITEMS[item].name} yet.`);
  const have = await env.DB.prepare("SELECT COALESCE(SUM(qty), 0) AS n FROM shelf WHERE dairy_id = ? AND item = ?").bind(mem.dairy_id, item).first();
  if (have.n + qty > SHELF_MAX_STOCK) fail(400, `The shelf holds up to ${SHELF_MAX_STOCK} ${SHELF_ITEMS[item].name.toLowerCase()}.`);
  await env.DB.prepare("INSERT INTO shelf (dairy_id, item, baker, baker_name, qty, created) VALUES (?, ?, ?, ?, ?, ?)")
    .bind(mem.dairy_id, item, me.id, mem.name || "", qty, now()).run();
  return { ok: true, qty: have.n + qty };
}

/** A member buys one off the shelf: the baker gets their share (inbox), the fund gets the rest. Coins come from the buyer's plugin. */
async function shelfBuy(env, me, request) {
  const b = await body(request);
  const item = shelfItem(b);
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  if (!inOwnDairy(me, mem)) fail(400, "Go to your dairy to buy from its shelf.");
  const price = await shelfPriceOf(env, mem.dairy_id, item);
  // Oldest batch first; only one buyer can take each one
  for (let tries = 0; tries < 3; tries++) {
    const row = await env.DB.prepare("SELECT * FROM shelf WHERE dairy_id = ? AND item = ? AND qty > 0 ORDER BY created, id LIMIT 1")
      .bind(mem.dairy_id, item).first();
    if (!row) fail(409, `The shelf is out of ${SHELF_ITEMS[item].name.toLowerCase()}.`);
    const took = await env.DB.prepare("UPDATE shelf SET qty = qty - 1 WHERE id = ? AND qty > 0 RETURNING qty").bind(row.id).first();
    if (!took) continue;
    const bakerCut = row.baker === me.id ? 0 : Math.floor(price * SHELF_BAKER_SHARE);
    const fundCut = price - bakerCut;
    const stmts = [
      env.DB.prepare("DELETE FROM shelf WHERE id = ? AND qty <= 0").bind(row.id),
      env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?)
        ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(mem.dairy_id, fundCut, weekKey()),
    ];
    if (bakerCut > 0) stmts.push(inboxStmt(env, row.baker, "payout", bakerCut, 0, 0, `${mem.name || "Someone"} bought your ${SHELF_ITEMS[item].name.toLowerCase()}: +${bakerCut} coins.`));
    await env.DB.batch(stmts);
    return { ok: true, price, baker: row.baker_name, bakerCut, fundCut };
  }
  fail(409, "Someone else just bought that. Try again.");
}

// ----- The dairy pantry: ingredients farmers bake (butter) are shared by all the dairy's farmers -----

const PANTRY_ITEMS = { butter: "Butter", flour: "Flour" };
const PANTRY_MAX = 200;

function pantryItem(b) {
  const item = String(b.item || "");
  if (!PANTRY_ITEMS[item]) fail(400, "That isn't an ingredient.");
  return item;
}

async function pantryMember(env, me, needHere) {
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  if (!(mem.is_owner || hasRole(mem, "farmer"))) fail(403, "Only farmers and the owner use the dairy pantry.");
  if (needHere && !inOwnDairy(me, mem)) fail(400, "Go to your dairy to use its pantry.");
  return mem;
}

async function pantryView(env, me) {
  const mem = await membership(env, me.id);
  if (!mem) return { items: {} };
  const rows = (await env.DB.prepare("SELECT item, qty FROM dairy_pantry WHERE dairy_id = ? AND qty > 0").bind(mem.dairy_id).all()).results;
  return { items: Object.fromEntries(rows.map(r => [r.item, r.qty])) };
}

async function pantryAdd(env, me, request) {
  const b = await body(request);
  const item = pantryItem(b);
  const qty = int(b.qty, 1, 50, "qty");
  const mem = await pantryMember(env, me, false);
  const have = await env.DB.prepare("SELECT qty FROM dairy_pantry WHERE dairy_id = ? AND item = ?").bind(mem.dairy_id, item).first();
  if ((have?.qty ?? 0) + qty > PANTRY_MAX) fail(400, `The dairy pantry holds up to ${PANTRY_MAX} ${PANTRY_ITEMS[item].toLowerCase()}.`);
  const row = await env.DB.prepare(`INSERT INTO dairy_pantry (dairy_id, item, qty) VALUES (?, ?, ?)
    ON CONFLICT(dairy_id, item) DO UPDATE SET qty = qty + excluded.qty RETURNING qty`).bind(mem.dairy_id, item, qty).first();
  return { ok: true, qty: row.qty };
}

async function pantryTake(env, me, request) {
  const b = await body(request);
  const item = pantryItem(b);
  const qty = int(b.qty, 1, 50, "qty");
  const mem = await pantryMember(env, me, true);
  const row = await env.DB.prepare("UPDATE dairy_pantry SET qty = qty - ? WHERE dairy_id = ? AND item = ? AND qty >= ? RETURNING qty")
    .bind(qty, mem.dairy_id, item, qty).first();
  if (!row) fail(409, `The dairy pantry doesn't have ${qty} ${PANTRY_ITEMS[item].toLowerCase()}.`);
  return { ok: true, qty: row.qty };
}

/** A farmer feeds something from the shelf to a cow or bull of the dairy: free, but never to themselves. */
async function shelfFeed(env, me, request) {
  const b = await body(request);
  const item = shelfItem(b);
  const mem = await membership(env, me.id);
  if (!mem || !hasRole(mem, "farmer")) fail(403, "Only farmers feed from the shelf.");
  if (!inOwnDairy(me, mem)) fail(400, "Go to your dairy to feed from its shelf.");
  const toId = String(b.to || "");
  if (toId === me.id) fail(400, "You can't feed yourself for free. Buy it from the shelf instead.");
  // Your dairy's cows and bulls, or guests visiting your public dairy
  const to = await env.DB.prepare(`SELECT install, name, role, status FROM memberships WHERE install = ?
      AND (dairy_id = ? OR (install IN (SELECT id FROM installs WHERE at_dairy = ? AND last_seen >= ?)
        AND EXISTS (SELECT 1 FROM dairies WHERE id = ? AND is_public = 1)))`)
    .bind(toId, mem.dairy_id, mem.dairy_id, now() - ONLINE_WINDOW, mem.dairy_id).first();
  if (!to || !(hasRole(to, "cow") || hasRole(to, "bull"))) fail(400, "You can feed your dairy's cows and bulls (and guests visiting it).");
  await checkNotBlocked(env, to.install, me);
  const t = now();
  // One treat per cow or bull every 15 minutes, whoever gives it (and a cow's own treat counts too)
  const last = await env.DB.prepare("SELECT MAX(at) AS at FROM feeds WHERE member = ?").bind(to.install).first();
  let readyAt = last?.at ? last.at + FEED_COOLDOWN : 0;
  try { readyAt = Math.max(readyAt, JSON.parse(to.status || "{}").treatAt || 0); } catch { /* no status yet */ }
  if (readyAt > t) fail(400, `${to.name} can have another treat in ${Math.ceil((readyAt - t) / 60)} min.`);
  for (let tries = 0; tries < 3; tries++) {
    const row = await env.DB.prepare("SELECT * FROM shelf WHERE dairy_id = ? AND item = ? AND qty > 0 ORDER BY created, id LIMIT 1")
      .bind(mem.dairy_id, item).first();
    if (!row) fail(409, `The shelf is out of ${SHELF_ITEMS[item].name.toLowerCase()}.`);
    const took = await env.DB.prepare("UPDATE shelf SET qty = qty - 1 WHERE id = ? AND qty > 0 RETURNING qty").bind(row.id).first();
    if (!took) continue;
    await env.DB.batch([
      env.DB.prepare("DELETE FROM shelf WHERE id = ? AND qty <= 0").bind(row.id),
      env.DB.prepare(`INSERT INTO feeds (farmer, member, at) VALUES (?, ?, ?) ON CONFLICT(farmer, member) DO UPDATE SET at = excluded.at`).bind(me.id, to.install, t),
      // grade carries which shelf item it was (its place in SHELF_ITEMS)
      inboxStmt(env, to.install, "fed", 0, 0, Object.keys(SHELF_ITEMS).indexOf(item),
        `${mem.name || "A farmer"} fed you ${SHELF_ITEMS[item].name.toLowerCase()} from the dairy shelf.`),
    ]);
    return { ok: true, next: t + FEED_COOLDOWN };
  }
  fail(409, "Someone else just took that. Try again.");
}

/** The owner sets a shelf item's price, within its range. */
async function shelfPrice(env, me, request) {
  const b = await body(request);
  const item = shelfItem(b);
  const d = await ownedDairy(env, me);
  const def = SHELF_ITEMS[item];
  const price = int(b.price, def.min, def.max, "price");
  await env.DB.prepare(`INSERT INTO shelf_price (dairy_id, item, price) VALUES (?, ?, ?)
    ON CONFLICT(dairy_id, item) DO UPDATE SET price = excluded.price`).bind(d.id, item, price).run();
  return { ok: true, price };
}

// ---------------------------------------------------------------- pay, tank jugs

const payBonus = level => Math.round((1 + PAY_PER_LEVEL * (level - 1)) * 100) / 100;

/** Is this install standing in its own dairy right now (as of its last heartbeat)? */
function inOwnDairy(me, mem) {
  return !!mem && me.at_dairy === mem.dairy_id && me.last_seen >= now() - ONLINE_WINDOW;
}

/** The public dairy this player is visiting as a guest right now (the server saw them in its area), or null. */
async function guestDairyOf(env, me, mem) {
  if (!me.at_dairy || me.last_seen < now() - ONLINE_WINDOW || (mem && me.at_dairy === mem.dairy_id)) return null;
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ? AND is_public = 1").bind(me.at_dairy).first();
  return d || null;
}

// ===== Milkers Stats: the public stats website =====
// /stats on this server: leaderboards, dairies and players anyone can look at, and "My stats" for players who signed in
// with Discord and linked their install (the plugin's Link my Discord button). Private dairies and the players only in
// private dairies stay off it. Lifetime totals are public.

const LINK_LIFE = 15 * 60, LOGIN_LIFE = 10 * 60, SESSION_LIFE = 30 * 86400;
const STATS_COOKIE = "ms_session";
const BOARDS = {
  totalOz: "Milk made", totalSeedOz: "Seed made", bestSessionOz: "Best milking", coinsEarned: "Coins earned",
  calves: "Calves", timesBred: "Times bred", cowsBred: "Cows bred", ordersFilled: "Orders filled",
  cowLevel: "Cow level", farmerLevel: "Farmer level", bullLevel: "Bull level",
};
// A player shows on the website only if they're in a public dairy and let people scan them (not "Nobody"), and
// aren't banned. Players in no dairy, or only private ones, stay off it.
const SHOWN = `NOT EXISTS (SELECT 1 FROM installs bi WHERE bi.id = %I AND bi.banned = 1)
  AND EXISTS (SELECT 1 FROM memberships vm JOIN dairies vd ON vd.id = vm.dairy_id WHERE vm.install = %I AND vd.is_public = 1
    AND COALESCE(CASE WHEN json_valid(vm.status) THEN json_extract(vm.status, '$.scan') END, 'anyone') != 'nobody')`;
const shown = col => SHOWN.replaceAll("%I", col);

const randomHex = n => [...crypto.getRandomValues(new Uint8Array(n))].map(b => b.toString(16).padStart(2, "0")).join("");

async function statsRoute(request, env, url, path) {
  const sub = path.replace(/^\/stats/, "") || "/";
  try {
    if (request.method === "GET" && sub === "/") return (await import("./stats-page.js")).page();
    if (request.method === "GET" && sub === "/login") return await statsLogin(env, url);
    if (request.method === "GET" && sub === "/auth") return await statsAuth(env, url);
    if (request.method === "POST" && sub === "/logout") return await statsLogout(request, env);
    const api = sub.match(/^\/api\/(.+)$/);
    if (!api) return json({ error: "Not found." }, 404);
    const viewer = await statsViewer(request, env);
    let m;
    const what = api[1];
    if (what === "home") return json(await statsHome(env));
    if (what === "board") return json(await statsBoard(env, String(url.searchParams.get("b") || "")));
    if (what === "search") return json(await statsSearch(env, String(url.searchParams.get("q") || "")));
    if (what === "me") return json(await statsMe(env, viewer));
    if ((m = what.match(/^dairy\/([A-Za-z0-9_-]{1,64})$/))) return json(await statsDairy(env, m[1], viewer));
    if ((m = what.match(/^player\/([0-9a-f]{16})$/))) return json(await statsPlayer(env, m[1], viewer));
    return json({ error: "Not found." }, 404);
  } catch (e) {
    if (e instanceof HttpError) return json({ error: e.message }, e.status);
    throw e;
  }
}

const redirect = (to, cookie) => new Response(null, { status: 302, headers: { location: to, ...(cookie ? { "set-cookie": cookie } : {}) } });
const pageMessage = (env, text) => redirect(`/stats#/msg/${encodeURIComponent(text)}`);

/** Sign in with Discord (and, from the plugin's link, link this install). */
async function statsLogin(env, url) {
  if (!env.DISCORD_CLIENT_ID || !env.DISCORD_CLIENT_SECRET) return pageMessage(env, "Signing in isn't set up yet.");
  const state = randomHex(16), link = String(url.searchParams.get("link") || "").slice(0, 64);
  const t = now();
  await env.DB.batch([
    env.DB.prepare("DELETE FROM web_logins WHERE expires < ?").bind(t),
    env.DB.prepare("INSERT INTO web_logins (state, link, expires) VALUES (?, ?, ?)").bind(state, /^[0-9a-f]{64}$/.test(link) ? link : "", t + LOGIN_LIFE),
  ]);
  const q = new URLSearchParams({ client_id: env.DISCORD_CLIENT_ID, response_type: "code", scope: "identify", state,
    redirect_uri: `${url.origin}/stats/auth`, prompt: "none" });
  return redirect(`https://discord.com/oauth2/authorize?${q}`);
}

async function statsAuth(env, url) {
  const state = String(url.searchParams.get("state") || ""), code = String(url.searchParams.get("code") || "");
  const login = await env.DB.prepare("DELETE FROM web_logins WHERE state = ? AND expires >= ? RETURNING link").bind(state, now()).first();
  if (!login) return pageMessage(env, "That sign-in ran out. Try again.");
  if (!code) return pageMessage(env, "Discord didn't sign you in.");
  const r = await fetch("https://discord.com/api/oauth2/token", {
    method: "POST", headers: { "content-type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({ client_id: env.DISCORD_CLIENT_ID, client_secret: env.DISCORD_CLIENT_SECRET, grant_type: "authorization_code",
      code, redirect_uri: `${url.origin}/stats/auth` }),
  });
  const tok = await r.json().catch(() => ({}));
  if (!r.ok || !tok.access_token) return pageMessage(env, `Discord didn't sign you in (${[r.status, tok.error, tok.error_description].filter(Boolean).join(": ")}).`);
  const u = await (await fetch("https://discord.com/api/users/@me", { headers: { authorization: `Bearer ${tok.access_token}` } })).json().catch(() => ({}));
  if (!u.id) return pageMessage(env, "Discord didn't say who you are. Try again.");
  const name = clean(u.global_name || u.username || "", 40);
  const session = randomHex(32), t = now();
  const stmts = [
    env.DB.prepare("DELETE FROM web_sessions WHERE expires < ?").bind(t),
    env.DB.prepare("INSERT INTO web_sessions (token, discord_id, name, expires) VALUES (?, ?, ?, ?)").bind(await sha256(session), String(u.id), name, t + SESSION_LIFE),
  ];
  let after = "/stats#/me";
  if (login.link) {
    const lt = await env.DB.prepare("DELETE FROM link_tokens WHERE token = ? AND expires >= ? RETURNING install").bind(login.link, t).first();
    if (lt) {
      stmts.push(env.DB.prepare(`INSERT INTO discord_links (install, discord_id, discord_name, linked) VALUES (?, ?, ?, ?)
        ON CONFLICT(install) DO UPDATE SET discord_id = excluded.discord_id, discord_name = excluded.discord_name, linked = excluded.linked`).bind(lt.install, String(u.id), name, t));
      after = "/stats#/me/linked";
    } else after = `/stats#/msg/${encodeURIComponent("That link from the plugin ran out. Press Link my Discord in the plugin again.")}`;
  }
  await env.DB.batch(stmts);
  return redirect(after, `${STATS_COOKIE}=${session}; Path=/stats; Max-Age=${SESSION_LIFE}; HttpOnly; Secure; SameSite=Lax`);
}

async function statsLogout(request, env) {
  const tok = cookieOf(request, STATS_COOKIE);
  if (tok) await env.DB.prepare("DELETE FROM web_sessions WHERE token = ?").bind(await sha256(tok)).run();
  return new Response(JSON.stringify({ ok: true }), { headers: { "content-type": "application/json", "set-cookie": `${STATS_COOKIE}=; Path=/stats; Max-Age=0; HttpOnly; Secure; SameSite=Lax` } });
}

function cookieOf(request, name) {
  const m = (request.headers.get("cookie") || "").match(new RegExp(`(?:^|;\\s*)${name}=([0-9a-f]{64})`));
  return m ? m[1] : "";
}

/** Who's looking: their Discord account and the installs they linked (or nobody). */
async function statsViewer(request, env) {
  const tok = cookieOf(request, STATS_COOKIE);
  if (!tok) return null;
  const s = await env.DB.prepare("SELECT discord_id, name FROM web_sessions WHERE token = ? AND expires >= ?").bind(await sha256(tok), now()).first();
  if (!s) return null;
  const installs = (await env.DB.prepare("SELECT install FROM discord_links WHERE discord_id = ?").bind(s.discord_id).all()).results.map(r => r.install);
  return { discordId: s.discord_id, name: s.name, installs };
}

/** The plugin's Link my Discord button: a one-time link to open in the browser. */
async function discordLinkStart(env, me, request) {
  const token = randomHex(32), t = now();
  await env.DB.batch([
    env.DB.prepare("DELETE FROM link_tokens WHERE expires < ? OR install = ?").bind(t, me.id),
    env.DB.prepare("INSERT INTO link_tokens (token, install, expires) VALUES (?, ?, ?)").bind(token, me.id, t + LINK_LIFE),
  ]);
  return { url: `${new URL(request.url).origin}/stats/login?link=${token}` };
}

async function discordLinkStatus(env, me, request) {
  const l = await env.DB.prepare("SELECT discord_name, linked FROM discord_links WHERE install = ?").bind(me.id).first();
  return { linked: !!l, name: l?.discord_name || "", page: `${new URL(request.url).origin}/stats`, since: l?.linked || 0 };
}

async function discordUnlink(env, me) {
  await env.DB.prepare("DELETE FROM discord_links WHERE install = ?").bind(me.id).run();
  return { ok: true };
}

async function publicIdOf(env, install) {
  const r = await env.DB.prepare("SELECT pid FROM public_ids WHERE install = ?").bind(install).first();
  if (r) return r.pid;
  const pid = randomHex(8);
  await env.DB.prepare("INSERT OR IGNORE INTO public_ids (install, pid) VALUES (?, ?)").bind(install, pid).run();
  return (await env.DB.prepare("SELECT pid FROM public_ids WHERE install = ?").bind(install).first()).pid;
}

const statGrade = g => (Number.isInteger(g) && g >= 0 && g <= 4 ? gradeName(g) : "");

/** Home: this week's top cows (milk given to their dairy), the top dairies, last week's best at each dairy. */
async function statsHome(env) {
  const week = weekKey(), last = weekKey(new Date(Date.now() - 7 * 86400 * 1000));
  const cows = (await env.DB.prepare(`SELECT p.pid, w.name, w.milk, w.dairy_id, d.name AS dairy, m.status
      FROM week_pump w JOIN dairies d ON d.id = w.dairy_id AND d.is_public = 1 JOIN public_ids p ON p.install = w.install
      LEFT JOIN memberships m ON m.install = w.install AND m.dairy_id = w.dairy_id
      WHERE w.week = ? AND w.milk > 0 AND ${shown("w.install")} ORDER BY w.milk DESC LIMIT 25`).bind(week).all()).results;
  const bulls = (await env.DB.prepare(`SELECT p.pid, w.name, w.seed, w.dairy_id, d.name AS dairy
      FROM week_pump w JOIN dairies d ON d.id = w.dairy_id AND d.is_public = 1 JOIN public_ids p ON p.install = w.install
      WHERE w.week = ? AND w.seed > 0 AND ${shown("w.install")} ORDER BY w.seed DESC LIMIT 10`).bind(week).all()).results;
  const best = (await env.DB.prepare(`SELECT p.pid, w.name, w.milk, d.name AS dairy, w.dairy_id FROM week_pump w JOIN dairies d ON d.id = w.dairy_id AND d.is_public = 1
      JOIN public_ids p ON p.install = w.install
      WHERE w.week = ? AND w.milk >= 20 AND w.milk = (SELECT MAX(x.milk) FROM week_pump x WHERE x.dairy_id = w.dairy_id AND x.week = w.week)
      ORDER BY w.milk DESC LIMIT 10`).bind(last).all()).results;
  return {
    week,
    topCows: cows.map(c => ({ id: c.pid, name: c.name, dairy: c.dairy, dairyId: c.dairy_id, grade: statGrade(safeParse(c.status)?.grade), milk: Math.round(c.milk) })),
    topBulls: bulls.map(c => ({ id: c.pid, name: c.name, dairy: c.dairy, dairyId: c.dairy_id, seed: Math.round(c.seed * 10) / 10 })),
    dairies: await publicDairies(env, week),
    lastWeek: best.map(b => ({ id: b.pid, name: b.name, dairy: b.dairy, dairyId: b.dairy_id, milk: Math.round(b.milk) })),
    boards: Object.entries(BOARDS).map(([key, name]) => ({ key, name })),
  };
}

async function publicDairies(env, week) {
  const rows = (await env.DB.prepare(`SELECT d.id, d.name, d.world_name, (SELECT COUNT(*) FROM memberships m WHERE m.dairy_id = d.id) AS members,
      c.oz_need, c.oz_done, c.completed FROM dairies d LEFT JOIN contracts c ON c.dairy_id = d.id AND c.week = ? WHERE d.is_public = 1`).bind(week).all()).results;
  const needs = await needsMap(env);
  for (const d of rows) d.level = (await progressOf(env, d.id)).level;
  rows.sort((a, b) => b.level - a.level || b.members - a.members);
  return rows.slice(0, 30).map(d => ({ id: d.id, name: d.name, world: d.world_name, level: d.level, members: d.members,
    contract: d.oz_need ? (d.completed ? 100 : Math.min(100, Math.floor(d.oz_done / d.oz_need * 100))) : null,
    needs: needs[d.id] ? { milk: needs[d.id].milk, seed: needs[d.id].seed } : { milk: false, seed: false } }));
}

/** A lifetime leaderboard: the top 50 for one stat. */
async function statsBoard(env, key) {
  if (!BOARDS[key]) fail(404, "There's no such leaderboard.");
  const rows = (await env.DB.prepare(`SELECT p.pid, s.name, s.world, json_extract(s.stats, ?) AS v,
      (SELECT d.name FROM memberships m JOIN dairies d ON d.id = m.dairy_id WHERE m.install = s.install AND d.is_public = 1 ORDER BY m.joined LIMIT 1) AS dairy,
      (SELECT d.id FROM memberships m JOIN dairies d ON d.id = m.dairy_id WHERE m.install = s.install AND d.is_public = 1 ORDER BY m.joined LIMIT 1) AS dairy_id
    FROM lifetime_stats s JOIN public_ids p ON p.install = s.install
    WHERE json_extract(s.stats, ?) > 0 AND ${shown("s.install")} ORDER BY v DESC LIMIT 50`).bind(`$.${key}`, `$.${key}`).all()).results;
  return { key, name: BOARDS[key], rows: rows.map(r => ({ id: r.pid, name: r.name, world: r.world, dairy: r.dairy || "", dairyId: r.dairy_id || "", value: r.v })) };
}

async function statsSearch(env, q) {
  q = q.trim().slice(0, 40);
  if (q.length < 2) return { dairies: [], players: [] };
  const like = `%${q.replace(/[%_]/g, "")}%`;
  const dairies = (await env.DB.prepare("SELECT id, name, world_name FROM dairies WHERE is_public = 1 AND name LIKE ? ORDER BY name LIMIT 20").bind(like).all()).results;
  const players = (await env.DB.prepare(`SELECT p.pid, COALESCE(NULLIF(s.name, ''), (SELECT m.name FROM memberships m WHERE m.install = p.install LIMIT 1)) AS name,
      COALESCE(NULLIF(s.world, ''), (SELECT m.world_name FROM memberships m WHERE m.install = p.install LIMIT 1)) AS world,
      (SELECT d.name FROM memberships m JOIN dairies d ON d.id = m.dairy_id WHERE m.install = p.install AND d.is_public = 1 ORDER BY m.joined LIMIT 1) AS dairy
    FROM public_ids p LEFT JOIN lifetime_stats s ON s.install = p.install
    WHERE ${shown("p.install")} AND (s.name LIKE ? OR EXISTS (SELECT 1 FROM memberships m WHERE m.install = p.install AND m.name LIKE ?))
    ORDER BY name LIMIT 25`).bind(like, like).all()).results;
  return {
    dairies: dairies.map(d => ({ id: d.id, name: d.name, world: d.world_name })),
    players: players.filter(p => p.name).map(p => ({ id: p.pid, name: p.name, world: p.world || "", dairy: p.dairy || "" })),
  };
}

async function statsDairy(env, id, viewer) {
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(id).first();
  const member = viewer?.installs.length ? await env.DB.prepare(`SELECT 1 AS y FROM memberships WHERE dairy_id = ? AND install IN (${viewer.installs.map(() => "?").join(",")})`).bind(id, ...viewer.installs).first() : null;
  if (!d || (!d.is_public && !member)) fail(404, "There's no public dairy there.");
  const week = weekKey(), t = now();
  const p = await progressOf(env, id);
  const members = (await env.DB.prepare(`SELECT m.install, m.name, m.world_name, m.role, m.status, i.last_seen, w.milk, w.seed, pi.pid
      FROM memberships m LEFT JOIN installs i ON i.id = m.install LEFT JOIN week_pump w ON w.install = m.install AND w.dairy_id = m.dairy_id AND w.week = ?
      LEFT JOIN public_ids pi ON pi.install = m.install WHERE m.dairy_id = ? AND COALESCE(i.banned, 0) = 0 ORDER BY COALESCE(w.milk, 0) DESC, m.name`).bind(week, id).all()).results;
  const contracts = (await env.DB.prepare("SELECT week, oz_need, oz_done, completed FROM contracts WHERE dairy_id = ? ORDER BY week DESC LIMIT 8").bind(id).all()).results;
  const lab = (await env.DB.prepare("SELECT project FROM lab_research WHERE dairy_id = ? AND points >= ?").bind(id, LAB_NEED).all()).results;
  const stalls = await env.DB.prepare("SELECT COUNT(*) AS n FROM stalls WHERE dairy_id = ?").bind(id).first();
  const needs = (await needsMap(env, id))[id] || { milk: false, seed: false };
  return {
    id: d.id, name: d.name, description: d.description, public: !!d.is_public, owner: d.show_owner ? d.owner_name : "",
    world: d.world_name, address: d.is_public && d.ward ? `${d.district}, Ward ${d.ward}${d.plot ? `, Plot ${d.plot}` : ""}${d.room ? `, Room ${d.room}` : ""}` : "",
    level: p.level, stalls: stalls?.n || 0, cooler: await coolerOf(env, id), needs: { milk: needs.milk, seed: needs.seed },
    online: members.filter(m => (m.last_seen || 0) >= t - ONLINE_WINDOW).length,
    labFound: lab.map(r => LAB_POOL[r.project]?.name || r.project), labTotal: Object.keys(LAB_POOL).length,
    members: members.map(m => {
      const st = safeParse(m.status) || {};
      return { id: m.pid || "", name: m.name, roles: roleList(m.role), owner: m.install === d.owner,
        cowLevel: st.level || 0, farmerLevel: st.farmerLevel || 0, bullLevel: st.bullLevel || 0, grade: statGrade(st.grade),
        milk: Math.round(m.milk || 0), seed: Math.round((m.seed || 0) * 10) / 10, online: (m.last_seen || 0) >= t - ONLINE_WINDOW };
    }),
    contracts: contracts.map(c => ({ week: c.week, need: c.oz_need, done: Math.round(c.oz_done), completed: !!c.completed })),
  };
}

async function statsPlayer(env, pid, viewer) {
  const row = await env.DB.prepare("SELECT install FROM public_ids WHERE pid = ?").bind(pid).first();
  if (!row) fail(404, "There's no player there.");
  const mine = !!viewer?.installs.includes(row.install);
  if (!mine && !(await env.DB.prepare(`SELECT 1 AS y FROM public_ids p WHERE p.install = ? AND ${shown("p.install")}`).bind(row.install).first()))
    fail(404, "That player isn't on the public site.");
  return playerCard(env, row.install, pid, mine);
}

async function playerCard(env, install, pid, mine) {
  const mems = (await env.DB.prepare(`SELECT m.*, d.name AS dairy, d.is_public FROM memberships m JOIN dairies d ON d.id = m.dairy_id WHERE m.install = ? ORDER BY m.joined`).bind(install).all()).results
    .filter(m => mine || m.is_public);
  const s = await env.DB.prepare("SELECT name, world, stats, updated FROM lifetime_stats WHERE install = ?").bind(install).first();
  const i = await env.DB.prepare("SELECT last_seen FROM installs WHERE id = ?").bind(install).first();
  const st = safeParse(mems[0]?.status) || {};
  const stats = s ? safeParse(s.stats) || {} : {};
  const week = weekKey();
  const dairies = [];
  for (const m of mems) {
    const w = await env.DB.prepare("SELECT milk, seed FROM week_pump WHERE install = ? AND dairy_id = ? AND week = ?").bind(install, m.dairy_id, week).first();
    const rank = w ? (await env.DB.prepare("SELECT COUNT(*) AS n FROM week_pump WHERE dairy_id = ? AND week = ? AND milk > ?").bind(m.dairy_id, week, w.milk).first()).n + 1 : 0;
    dairies.push({ id: m.dairy_id, name: m.dairy, roles: roleList(m.role), milk: Math.round(w?.milk || 0), seed: Math.round((w?.seed || 0) * 10) / 10, rank });
  }
  return {
    id: pid, mine, name: s?.name || mems[0]?.name || "", world: s?.world || mems[0]?.world_name || "",
    online: (i?.last_seen || 0) >= now() - ONLINE_WINDOW,
    cowLevel: stats.cowLevel ?? st.level ?? 0, farmerLevel: stats.farmerLevel ?? st.farmerLevel ?? 0, bullLevel: stats.bullLevel ?? st.bullLevel ?? 0,
    grade: statGrade(stats.milkGrade ?? st.grade), seedGrade: statGrade(stats.seedGrade ?? st.seedGrade),
    roles: [...new Set(mems.flatMap(m => roleList(m.role)))],
    dairies, stats: s ? stats : null, statsUpdated: s?.updated || 0,
  };
}

/** My stats: every install linked to this Discord account. */
async function statsMe(env, viewer) {
  if (!viewer) return { signedIn: false };
  const players = [];
  for (const install of viewer.installs) players.push(await playerCard(env, install, await publicIdOf(env, install), true));
  return { signedIn: true, name: viewer.name, players };
}

// ----- Tank rules: the owner decides how much milk and seed farmers may take from the dairy's tanks each day, where
// farmers' milk may go, and whether they may deliver seed to other dairies. One rule for every farmer, and any farmer
// can have their own. The owner is never limited. The tank log shows who took what today.
const RULE_DEFAULT = { milkDay: -1, seedDay: -1, toContract: true, toOrders: true, toDrops: true, seedDrops: false };

const ruleOut = r => r ? { milkDay: r.milk_day, seedDay: r.seed_day, toContract: !!r.to_contract, toOrders: !!r.to_orders, toDrops: !!r.to_drops, seedDrops: !!r.seed_drops } : null;

/** The rule a member works under (null for the owner: no limits). */
async function ruleFor(env, mem) {
  if (!mem || mem.is_owner) return null;
  const rows = (await env.DB.prepare("SELECT * FROM tank_rules WHERE dairy_id = ? AND install IN ('', ?) ORDER BY install DESC").bind(mem.dairy_id, mem.install).all()).results;
  return ruleOut(rows[0]) || { ...RULE_DEFAULT };
}

async function takenToday(env, dairyId, install) {
  const r = await env.DB.prepare("SELECT milk, seed FROM tank_log WHERE dairy_id = ? AND day = ? AND install = ?").bind(dairyId, today(), install).first();
  return { milk: r?.milk || 0, seed: r?.seed || 0 };
}

/** What a farmer may still take today (null: the owner, no limits). */
async function allowanceOf(env, mem) {
  const rule = await ruleFor(env, mem);
  if (!rule) return null;
  const used = await takenToday(env, mem.dairy_id, mem.install);
  return { ...rule, milkUsed: Math.round(used.milk * 10) / 10, seedUsed: Math.round(used.seed * 10) / 10,
    milkLeft: rule.milkDay < 0 ? -1 : Math.max(0, Math.round((rule.milkDay - used.milk) * 10) / 10),
    seedLeft: rule.seedDay < 0 ? -1 : Math.max(0, Math.round((rule.seedDay - used.seed) * 10) / 10) };
}

const plural = (n, w) => `${n} ${w}${n === 1 ? "" : "s"}`;

async function checkMilkTake(env, mem, oz) {
  const a = await allowanceOf(env, mem);
  if (a && a.milkDay >= 0 && oz > a.milkLeft + 0.05)
    fail(400, a.milkDay === 0 ? "Your dairy's owner doesn't let you take milk from the tank." : `Your dairy's owner lets you take ${a.milkDay} oz of milk from the tank a day: ${a.milkLeft} oz left today.`);
}

async function checkSeedTake(env, mem, oz, delivery = false) {
  const a = await allowanceOf(env, mem);
  if (!a) return;
  if (delivery && !a.seedDrops) fail(403, "Your dairy's owner hasn't let you deliver its seed to other dairies.");
  if (a.seedDay >= 0 && oz > a.seedLeft + 0.05)
    fail(400, a.seedDay === 0 ? "Your dairy's owner doesn't let you use seed from the tank." : `Your dairy's owner lets you use ${a.seedDay} oz of seed a day: ${a.seedLeft} oz left today.`);
}

/** Where a farmer's milk may go: contract (their dairy's contract), orders (other dairies' buy orders), drops (drop-offs). */
async function checkMilkTo(env, mem, where) {
  const a = await allowanceOf(env, mem);
  if (!a) return;
  const ok = { contract: a.toContract, orders: a.toOrders, drops: a.toDrops }[where];
  if (!ok) fail(403, { contract: "Your dairy's owner doesn't let you ship milk to the contract.", orders: "Your dairy's owner doesn't let you fill other dairies' orders.",
    drops: "Your dairy's owner doesn't let you drop milk off at other dairies." }[where]);
}

function logTakeStmt(env, mem, milk, seed) {
  return env.DB.prepare(`INSERT INTO tank_log (dairy_id, day, install, name, milk, seed) VALUES (?, ?, ?, ?, ?, ?)
    ON CONFLICT(dairy_id, day, install) DO UPDATE SET milk = milk + excluded.milk, seed = seed + excluded.seed, name = excluded.name`)
    .bind(mem.dairy_id, today(), mem.install, mem.name || "", milk, seed);
}
const logTake = (env, mem, milk, seed) => logTakeStmt(env, mem, milk, seed).run();

/** Owner: the rules, every farmer's own rule, and the tank log (today and the past week). */
async function tankRules(env, me) {
  const mem = await membership(env, me.id);
  if (!mem?.is_owner) fail(403, "Only the owner sets tank rules.");
  const rows = (await env.DB.prepare("SELECT * FROM tank_rules WHERE dairy_id = ?").bind(mem.dairy_id).all()).results;
  const own = Object.fromEntries(rows.map(r => [r.install, ruleOut(r)]));
  const farmers = (await env.DB.prepare("SELECT install, name, role FROM memberships WHERE dairy_id = ? AND install != ?").bind(mem.dairy_id, me.id).all()).results
    .filter(m => hasRole(m, "farmer"));
  const since = dayFmt.format(new Date(Date.now() - 6 * 86400 * 1000));
  const log = (await env.DB.prepare("SELECT day, install, name, milk, seed FROM tank_log WHERE dairy_id = ? AND day >= ? ORDER BY day DESC, milk + seed DESC")
    .bind(mem.dairy_id, since).all()).results;
  return {
    defaults: own[""] || { ...RULE_DEFAULT },
    farmers: farmers.map(f => ({ id: f.install, name: f.name, rule: own[f.install] || null })).sort((a, b) => a.name.localeCompare(b.name)),
    today: today(),
    log: log.map(l => ({ day: l.day, id: l.install, name: l.name, milk: Math.round(l.milk * 10) / 10, seed: Math.round(l.seed * 10) / 10 })),
  };
}

/** Owner: set the rule for every farmer (id ""), or one farmer's own rule; { id, clear: true } puts a farmer back on the main rule. */
async function setTankRule(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem?.is_owner) fail(403, "Only the owner sets tank rules.");
  const id = String(b.id || "");
  if (id && !(await membershipIn(env, id, mem.dairy_id))) fail(404, "They aren't in your dairy.");
  if (id && b.clear) {
    await env.DB.prepare("DELETE FROM tank_rules WHERE dairy_id = ? AND install = ?").bind(mem.dairy_id, id).run();
    return tankRules(env, me);
  }
  const r = b.rule || {};
  const lim = (v, max) => (v === null || v === undefined || Number(v) < 0 ? -1 : Math.min(max, Math.round(Number(v) * 10) / 10));
  await env.DB.prepare(`INSERT INTO tank_rules (dairy_id, install, milk_day, seed_day, to_contract, to_orders, to_drops, seed_drops) VALUES (?, ?, ?, ?, ?, ?, ?, ?)
    ON CONFLICT(dairy_id, install) DO UPDATE SET milk_day = excluded.milk_day, seed_day = excluded.seed_day, to_contract = excluded.to_contract,
      to_orders = excluded.to_orders, to_drops = excluded.to_drops, seed_drops = excluded.seed_drops`)
    .bind(mem.dairy_id, id, lim(r.milkDay, 100000), lim(r.seedDay, 10000), r.toContract === false ? 0 : 1, r.toOrders === false ? 0 : 1, r.toDrops === false ? 0 : 1, r.seedDrops ? 1 : 0).run();
  return tankRules(env, me);
}

// ----- Dairies in need of milk or seed
const NEED_BONUS = 0.5;           // a delivery to a dairy in need of it pays this much more (the Grand Creamery pays)
const NEED_BEHIND = 0.25;         // the contract is behind: less done than this much under the share of the week gone by
const NEED_SEED_OZ = 15;          // a dairy with a breeding stall and less seed than this asks for seed

/** Which dairies need milk or seed now: { id: { milk, seed, milkAuto, seedAuto, milkAsked, seedAsked } }. */
async function needsMap(env, dairyId = null) {
  const week = weekKey();
  const gone = Math.min(1, (Date.now() - Date.parse(`${week}T00:00:00Z`)) / (7 * 86400 * 1000));
  const one = dairyId ? " AND dairy_id = ?" : "";
  const bind = (st, ...a) => (dairyId ? st.bind(...a, dairyId) : a.length ? st.bind(...a) : st);
  const out = {};
  const get = id => (out[id] ??= { milk: false, seed: false, milkAuto: false, seedAuto: false, milkAsked: false, seedAsked: false });
  for (const r of (await bind(env.DB.prepare(`SELECT dairy_id, milk, seed FROM dairy_needs WHERE (milk = 1 OR seed = 1)${one}`)).all()).results) {
    if (r.milk) get(r.dairy_id).milkAsked = true;
    if (r.seed) get(r.dairy_id).seedAsked = true;
  }
  for (const r of (await bind(env.DB.prepare(`SELECT dairy_id, oz_need, oz_done FROM contracts WHERE week = ? AND completed IS NULL AND oz_need > 0${one}`), week).all()).results)
    if (r.oz_done < r.oz_need * (gone - NEED_BEHIND)) get(r.dairy_id).milkAuto = true;
  for (const r of (await bind(env.DB.prepare(`SELECT b.dairy_id, COALESCE((SELECT t.oz FROM dairy_tank t WHERE t.dairy_id = b.dairy_id AND t.grade = ?), 0) AS oz
      FROM (SELECT DISTINCT dairy_id FROM breed_stalls WHERE 1 = 1${one}) b`), SEED_TANK_GRADE).all()).results)
    if (r.oz < NEED_SEED_OZ) get(r.dairy_id).seedAuto = true;
  for (const n of Object.values(out)) { n.milk = n.milkAuto || n.milkAsked; n.seed = n.seedAuto || n.seedAsked; }
  return out;
}

async function needsOf(env, dairyId) {
  const n = (await needsMap(env, dairyId))[dairyId];
  return { needsMilk: !!n?.milk, needsSeed: !!n?.seed };
}

/** The owner or a farmer asks other dairies for milk or seed (or stops asking). */
async function setNeeds(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem || !(mem.is_owner || hasRole(mem, "farmer"))) fail(403, "Only farmers and the owner ask for deliveries.");
  const cur = await env.DB.prepare("SELECT milk, seed FROM dairy_needs WHERE dairy_id = ?").bind(mem.dairy_id).first();
  const milk = typeof b.milk === "boolean" ? b.milk : !!cur?.milk, seed = typeof b.seed === "boolean" ? b.seed : !!cur?.seed;
  await env.DB.prepare("INSERT INTO dairy_needs (dairy_id, milk, seed) VALUES (?, ?, ?) ON CONFLICT(dairy_id) DO UPDATE SET milk = excluded.milk, seed = excluded.seed")
    .bind(mem.dairy_id, milk ? 1 : 0, seed ? 1 : 0).run();
  return { ok: true, needs: (await needsMap(env, mem.dairy_id))[mem.dairy_id] || { milk: false, seed: false, milkAuto: false, seedAuto: false, milkAsked: false, seedAsked: false } };
}

/** A farmer standing in another dairy delivers seed to it from their own dairy's seed tank. */
async function deliverSeedHere(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem || !(mem.is_owner || hasRole(mem, "farmer"))) fail(403, "Only farmers and owners deliver seed.");
  if (!(await allowanceOf(env, mem) ?? { seedDrops: true }).seedDrops) fail(403, "Your dairy's owner hasn't let you deliver its seed to other dairies.");
  const oz = Math.round(Math.max(0, Math.min(100, Number(b.oz) || 0)) * 10) / 10;
  if (oz < 1) fail(400, "Deliver at least 1 oz of seed.");
  if (!me.at_dairy || me.last_seen < now() - ONLINE_WINDOW) fail(400, "Stand inside the dairy you're delivering to.");
  if (me.at_dairy === mem.dairy_id) fail(400, "That's your own dairy: deliver to another one.");
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(me.at_dairy).first();
  if (!d) fail(400, "Stand inside the dairy you're delivering to.");
  const day = today();
  const delivered = me.deliver_day === day ? me.deliver_oz : 0;
  const cap = deliverCap(b.level, me.version), counts = oz * SEED_PRICE_MULT;   // an oz of seed counts as 5 oz of milk toward the daily limit
  if (delivered + counts > cap) fail(400, `At your farmer level you can deliver up to ${cap} oz of milk a day to other dairies, and an oz of seed counts as ${SEED_PRICE_MULT}: ${Math.max(0, Math.floor((cap - delivered) / SEED_PRICE_MULT * 10) / 10)} oz of seed left today.`);
  const done = await deliveriesToday(env, me.id, day);
  if (done.includes(d.id)) fail(400, `You already delivered to ${d.name} today. Try another dairy, or come back after the daily reset.`);
  if (done.length >= DELIVERIES_PER_DAY) fail(400, `You can make ${DELIVERIES_PER_DAY} deliveries a day.`);
  await checkSeedTake(env, mem, oz, true);
  // The day's allowance first, in one step (two deliveries at once can't both slip under it)
  if (!(await takeDaily(env, me, "deliver_day", "deliver_oz", counts, cap, day))) fail(400, "That's past your delivery limit for today.");
  if (!(await takeSeed(env, mem.dairy_id, oz))) {
    await giveDaily(env, me, "deliver_day", "deliver_oz", counts, day);
    fail(400, `Your dairy's seed tank doesn't have ${oz} oz.`);
  }
  await logTake(env, mem, 0, oz);
  const needed = !!(await needsMap(env, d.id))[d.id]?.seed;
  const coins = Math.round(oz * GRADE_PRICE[0] * SEED_PRICE_MULT * DELIVER_PAY * (needed ? 1 + NEED_BONUS : 1));
  const fund = Math.round(oz * SEED_PRICE_MULT * ORDER_FUND_PER_OZ);
  await env.DB.batch([
    env.DB.prepare("INSERT OR IGNORE INTO deliveries (install, day, target) VALUES (?, ?, ?)").bind(me.id, day, d.id),
    inboxStmt(env, me.id, "payout", coins, 0, 1, `The Grand Creamery paid you ${coins} coins for ${oz} oz of seed delivered to ${d.name}${needed ? " (they needed seed: +50%)" : ""}.`),
    env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, ?, ?) ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(d.id, SEED_TANK_GRADE, oz),
    inboxStmt(env, d.owner, "notice", 0, 0, 0, `${mem.name || "A farmer"} delivered ${oz} oz of seed into your dairy's seed tank.`),
    addXpStmt(env, d.id, Math.round(oz * SEED_PRICE_MULT * DELIVERY_XP_PER_OZ)),
    env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?)
      ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(mem.dairy_id, fund, weekKey()),
    addXpStmt(env, mem.dairy_id, Math.round(oz * SEED_PRICE_MULT * DELIVERER_XP_PER_OZ)),
  ]);
  return { ok: true, coins, fund, oz, needed, dairy: d.name, left: Math.max(0, Math.floor((cap - delivered - counts) / SEED_PRICE_MULT * 10) / 10), cap,
    deliveriesLeft: DELIVERIES_PER_DAY - done.length - 1, tank: Math.round((await seedTank(env, mem.dairy_id)) * 100) / 100 };
}

// The numbers a plugin reports for Milkers Stats (lifetime totals, levels): whole numbers or decimals, nothing else is kept
const STAT_KEYS = ["cowLevel", "farmerLevel", "bullLevel", "milkGrade", "seedGrade", "totalOz", "totalSeedOz", "stallSessions",
  "handSessions", "ordersFilled", "bottlesSold", "coinsEarned", "careTasks", "dailiesDone", "timesBred", "dayTimesBred", "calves",
  "cowsBred", "dayCowsBred", "bestSessionOz"];

async function savePlayerStats(env, me, raw, name, world) {
  const stats = {};
  for (const k of STAT_KEYS) {
    const v = Number(raw[k]);
    if (Number.isFinite(v) && v >= 0 && v < 1e9) stats[k] = Math.round(v * 10) / 10;
  }
  await env.DB.prepare(`INSERT INTO lifetime_stats (install, name, world, stats, updated) VALUES (?, ?, ?, ?, ?)
    ON CONFLICT(install) DO UPDATE SET name = COALESCE(NULLIF(excluded.name, ''), name), world = COALESCE(NULLIF(excluded.world, ''), world),
      stats = excluded.stats, updated = excluded.updated`)
    .bind(me.id, name, world, JSON.stringify(stats), now()).run();
  await publicIdOf(env, me.id);
}

async function visitorCareOn(env, dairyId) {
  const r = await env.DB.prepare("SELECT visitor_care FROM dairy_settings WHERE dairy_id = ?").bind(dairyId).first();
  return r ? !!r.visitor_care : true;
}

// A visiting farmer's care (groom, water, feed, clean) gives the host dairy this much dairy xp (their own dairy none)
const VISIT_CARE_XP = 2;

/**
 * Where a farmer is caring right now: their own dairy (own: true), or a public dairy they're visiting whose owner lets
 * visiting farmers care for the herd (own: false). Null when neither. `what` names the care, for the error.
 */
async function careDairy(env, me, mem, what) {
  if (inOwnDairy(me, mem)) return { id: mem.dairy_id, own: true };
  const host = mem && hasRole(mem, "farmer") ? await guestDairyOf(env, me, mem) : null;
  if (host && await visitorCareOn(env, host.id)) return { id: host.id, own: false, name: host.name };
  if (host) fail(403, `${host.name}'s owner doesn't let visiting farmers care for their herd.`);
  fail(400, `Go to your dairy (or a public dairy that lets visiting farmers help) to ${what}.`);
}

/** The owner turns visiting farmers' care for their herd on or off. */
async function setVisitorCare(env, me, request) {
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const on = b.on === true;
  await env.DB.prepare("INSERT INTO dairy_settings (dairy_id, visitor_care) VALUES (?, ?) ON CONFLICT(dairy_id) DO UPDATE SET visitor_care = excluded.visitor_care")
    .bind(d.id, on ? 1 : 0).run();
  return { ok: true, visitorCare: on };
}

/** A farmer visiting a public dairy: its cows and bulls there now, its feed bin and stalls (to care for them). */
async function visitHerd(env, me) {
  const mem = await membership(env, me.id);
  const host = mem && hasRole(mem, "farmer") ? await guestDairyOf(env, me, mem) : null;
  if (!host) return { dairy: "", care: false, members: [], feedBin: [], stalls: [] };
  const care = await visitorCareOn(env, host.id);
  const t = now();
  const rows = (await env.DB.prepare(`
      SELECT m.install, m.role, m.name, m.world_name, m.status, COALESCE(mk.until, 0) AS musk_until, i.last_seen, i.version, (m.dairy_id = ?) AS own
      FROM installs i JOIN memberships m ON m.install = i.id LEFT JOIN musks mk ON mk.install = m.install
      WHERE i.at_dairy = ? AND i.last_seen >= ? AND i.id != ?
        AND (m.dairy_id = ? OR NOT EXISTS (SELECT 1 FROM memberships x WHERE x.install = i.id AND x.dairy_id = ?))
      GROUP BY i.id`).bind(host.id, host.id, t - ONLINE_WINDOW, me.id, host.id, host.id).all()).results
    .filter(m => hasRole(m, "cow") || hasRole(m, "bull"));
  const stalls = (await env.DB.prepare("SELECT s.*, COALESCE(c.until, 0) AS clean_until, u.cleaned AS u_cleaned, u.used AS u_used, u.tracked AS u_tracked FROM stalls s LEFT JOIN stall_clean c ON c.stall_id = s.id LEFT JOIN stall_use u ON u.stall_id = s.id WHERE s.dairy_id = ? ORDER BY s.created")
    .bind(host.id).all()).results;
  return {
    dairy: host.name, care,
    members: rows.map(m => ({
      id: m.install, name: m.name, world: m.world_name, role: primaryRole(m.role), roles: roleList(m.role), isOwner: false,
      online: true, lastSeen: m.last_seen || 0, version: m.version || "", status: safeParse(m.status), here: true, guest: !m.own,
      muskUntil: m.musk_until || 0,
    })),
    feedBin: await feedBinOf(env, host.id),
    stalls: stalls.map(s => ({ id: s.id, name: s.name, x: s.x, y: s.y, z: s.z, tier: s.tier, cleanUntil: s.clean_until > t ? s.clean_until : 0, ...stallUseOf(s) })),
  };
}

/** Farmers and owners fill jugs from the dairy's tank to deliver to orders. */
async function takeFromTank(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  if (!mem.is_owner && !hasRole(mem, "farmer")) fail(403, "Only farmers and the owner fill jugs from the dairy tank.");
  if (!inOwnDairy(me, mem)) fail(400, "Go to your dairy to fill jugs from its tank.");
  const oz = int(b.oz, 1, MAX_TAKE_OZ, "oz");
  await checkMilkTake(env, mem, oz);
  // Plain milk: older graded milk was merged into the grade 0 row
  await mergeTank(env, mem.dairy_id);
  // The tank shows to a tenth of an ounce (4.96 shows as 5.0), so "Fill up" asks for what it shows: allow that much over
  const r = await env.DB.prepare("UPDATE dairy_tank SET oz = MAX(0, oz - ?) WHERE dairy_id = ? AND grade = 0 AND oz >= ? - 0.05 RETURNING oz")
    .bind(oz, mem.dairy_id, oz).first();
  if (!r) fail(400, `The tank doesn't have ${oz} oz.`);
  await env.DB.prepare(`INSERT INTO carried (install, oz) VALUES (?, ?) ON CONFLICT(install) DO UPDATE SET oz = oz + excluded.oz`).bind(me.id, oz).run();
  await logTake(env, mem, oz, 0);
  return { ok: true, oz, grade: 0, left: Math.round(r.oz * 10) / 10, allowance: await allowanceOf(env, mem) };
}

// The milk cooler: farmers and the owner fill bottles from the dairy's milk tank (8 oz each, up to 20 in it); the dairy's
// cows and bulls take one to feed themselves, free (the plugin gives the lowest feed's Fed bonus)
const COOLER_MAX = 20, COOLER_OZ = 8;

async function coolerOf(env, dairyId) {
  return (await env.DB.prepare("SELECT bottles FROM dairy_cooler WHERE dairy_id = ?").bind(dairyId).first())?.bottles || 0;
}

async function fillCooler(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  if (!mem.is_owner && !hasRole(mem, "farmer")) fail(403, "Only farmers and the owner fill the milk cooler.");
  if (!inOwnDairy(me, mem)) fail(400, "Go to your dairy to fill its milk cooler.");
  const have = await coolerOf(env, mem.dairy_id);
  const room = COOLER_MAX - have;
  if (room <= 0) fail(400, `The milk cooler is full (${COOLER_MAX} bottles).`);
  await mergeTank(env, mem.dairy_id);
  const tank = (await env.DB.prepare("SELECT oz FROM dairy_tank WHERE dairy_id = ? AND grade = 0").bind(mem.dairy_id).first())?.oz || 0;
  const n = Math.min(room, int(b.bottles ?? room, 1, COOLER_MAX, "bottles"), Math.floor((tank + 0.05) / COOLER_OZ));
  if (n < 1) fail(400, `Each bottle takes ${COOLER_OZ} oz from the milk tank, and it has ${Math.floor(tank * 10) / 10} oz.`);
  const r = await env.DB.prepare("UPDATE dairy_tank SET oz = MAX(0, oz - ?) WHERE dairy_id = ? AND grade = 0 AND oz >= ? - 0.05 RETURNING oz")
    .bind(n * COOLER_OZ, mem.dairy_id, n * COOLER_OZ).first();
  if (!r) fail(409, "The tank changed; try again.");
  const c = await env.DB.prepare(`INSERT INTO dairy_cooler (dairy_id, bottles) VALUES (?, ?)
    ON CONFLICT(dairy_id) DO UPDATE SET bottles = MIN(?, bottles + excluded.bottles) RETURNING bottles`).bind(mem.dairy_id, n, COOLER_MAX).first();
  return { ok: true, filled: n, bottles: c.bottles, oz: n * COOLER_OZ, tank: Math.round(r.oz * 10) / 10 };
}

async function takeCooler(env, me) {
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  if (!hasRole(mem, "cow") && !hasRole(mem, "bull")) fail(403, "The milk cooler is for the dairy's cows and bulls.");
  if (!inOwnDairy(me, mem)) fail(400, "Go to your dairy to take a bottle from its milk cooler.");
  const r = await env.DB.prepare("UPDATE dairy_cooler SET bottles = bottles - 1 WHERE dairy_id = ? AND bottles > 0 RETURNING bottles").bind(mem.dairy_id).first();
  if (!r) fail(400, "The milk cooler is empty. A farmer or the owner fills it from the milk tank.");
  return { ok: true, bottles: r.bottles };
}

/** Milk from before grades went away: fold every graded row into plain ounces (the grade 0 row). */
async function mergeTank(env, dairyId) {
  const rest = await env.DB.prepare("SELECT COALESCE(SUM(oz), 0) AS oz FROM dairy_tank WHERE dairy_id = ? AND grade > 0").bind(dairyId).first();
  if (!rest || rest.oz <= 0) return;
  await env.DB.batch([
    env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, 0, ?)
      ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(dairyId, rest.oz),
    env.DB.prepare("DELETE FROM dairy_tank WHERE dairy_id = ? AND grade > 0").bind(dairyId),
  ]);
}

/** A cow's plugin reports a hand milking; the farmer who did it gets a share, in their inbox. */
async function handPay(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  const seed = b.seed === true;   // a bull's seed: a tenth as much, ten times the price
  if (!mem || !hasRole(mem, seed ? "bull" : "cow")) fail(400, seed ? "Only bulls report seed milkings." : "Only cows report hand milkings.");
  // At home, or a guest in someone else's public dairy (then the farmer is one of that dairy's)
  const host = inOwnDairy(me, mem) ? null : await guestDairyOf(env, me, mem);
  if (!inOwnDairy(me, mem) && !host) fail(400, "Hand milkings count inside your dairy (or a public dairy you're visiting).");
  const farmDairy = host ? host.id : mem.dairy_id;
  const grade = int(b.grade, 0, GRADES - 1, "grade");
  const oz = Math.max(0, Math.min(seed ? 40 : 200, Number(b.oz) || 0));
  if (oz <= 0) fail(400, "No milk.");
  const name = clean(b.farmer, 40), world = clean(b.world, 30);
  const farmer = await env.DB.prepare(
    `SELECT install, name, status FROM memberships WHERE dairy_id = ? AND ${ROLE_SQL} AND name = ? AND world_name = ?`).bind(farmDairy, "farmer", name, world).first();
  if (!farmer || farmer.install === me.id) fail(400, host ? "That farmer isn't in this dairy." : "That farmer isn't in your dairy.");
  // These coins go to another player: the farmer has to be online and in this dairy, and the grade can't be more than
  // the one the cow's own status shows the dairy
  const fi = await env.DB.prepare("SELECT last_seen, at_dairy FROM installs WHERE id = ?").bind(farmer.install).first();
  if (!fi || fi.at_dairy !== farmDairy || fi.last_seen < now() - ONLINE_WINDOW) fail(400, "That farmer isn't here milking you right now.");
  const shown = safeParse(mem.status)?.grade;
  const payGrade = !seed && Number.isInteger(shown) ? Math.min(grade, shown) : grade;

  const day = today();
  const cowKey = `${seed ? "handseed" : "hand"}:${me.id}`, farmKey = `farm:${farmer.install}`;
  const counted = await takeRoom(env, "member_pump", "oz", cowKey, day, oz, seed ? SEED_DAILY_HAND_OZ : COW_DAILY_HAND_OZ);
  if (counted <= 0) return { ok: true, coins: 0 };
  const p = await progressOf(env, farmDairy);
  // Farmer level 45 and up get a bigger share (the farmer's plugin shares its level with the dairy)
  // A prized cow (Champion's ribbon) earns her farmer 10% more
  const cut = ((safeParse(farmer.status)?.farmerLevel || 0) >= FARMER_CUT_BIG_LEVEL ? FARMER_CUT_BIG : FARMER_CUT) * (b.prized === true ? 1.1 : 1);
  const coins = Math.round(counted * GRADE_PRICE[payGrade] * (seed ? SEED_PRICE_MULT : 1) * payBonus(p.level) * cut);   // no daily cap for farmers
  if (coins <= 0) return { ok: true, coins: 0 };
  await env.DB.batch([
    env.DB.prepare(`INSERT INTO member_pump (install, day, oz) VALUES (?, ?, ?)
      ON CONFLICT(install, day) DO UPDATE SET oz = oz + excluded.oz`).bind(farmKey, day, coins),
    // grade 1 marks game-made coins (the plugin counts them toward the day's tapering earnings); 0 = from another player
    inboxStmt(env, farmer.install, "payout", coins, 0, 1, seed ? `+${coins} coins for hand milking ${Math.round(counted * 100) / 100} oz of seed from ${mem.name || "a bull"}.`
      : `+${coins} coins for hand milking ${Math.round(counted * 10) / 10} oz from ${mem.name || "a cow"}.`),
  ]);
  return { ok: true, coins };
}

// ---------------------------------------------------------------- weekly contracts

const contractMinGrade = () => 0;   // milk isn't graded any more: any milk fills the contract

/** This week's contract for a dairy, made the first time anyone looks (sized by the dairy's level then). */
async function contractFor(env, dairyId, level) {
  const week = weekKey();
  let c = await env.DB.prepare("SELECT * FROM contracts WHERE dairy_id = ? AND week = ?").bind(dairyId, week).first();
  if (c && c.oz_need > CONTRACT_NEED_MAX && !c.completed) {
    // Made before contracts got smaller: shrink it to the new most (and its reward with it, same per oz)
    await env.DB.prepare("UPDATE contracts SET oz_need = ?, reward_xp = ?, reward_fund = ? WHERE dairy_id = ? AND week = ? AND completed IS NULL")
      .bind(CONTRACT_NEED_MAX, Math.round(CONTRACT_NEED_MAX * CONTRACT_XP_PER_OZ), Math.round(CONTRACT_NEED_MAX * CONTRACT_FUND_PER_OZ), dairyId, week).run();
    if (c.oz_done >= CONTRACT_NEED_MAX) {
      const d = await env.DB.prepare("SELECT name FROM dairies WHERE id = ?").bind(dairyId).first();
      await finishContract(env, dairyId, d?.name || "", week);
    }
    c = await env.DB.prepare("SELECT * FROM contracts WHERE dairy_id = ? AND week = ?").bind(dairyId, week).first();
  }
  if (c) return c;
  // Sized to the dairy: its cows and bulls who've been on in the last week
  const producers = (await env.DB.prepare(`SELECT m.role FROM memberships m JOIN installs i ON i.id = m.install
      WHERE m.dairy_id = ? AND i.last_seen >= ?`).bind(dairyId, now() - 7 * 86400).all()).results
    .filter(m => hasRole(m, "cow") || hasRole(m, "bull")).length;
  const need = Math.max(CONTRACT_NEED_MIN, Math.min(CONTRACT_NEED_MAX,
    Math.round((CONTRACT_OZ_PER_PRODUCER * producers + CONTRACT_OZ_PER_LEVEL * (level - 1)) / 50) * 50));
  await settleContracts(env, dairyId);
  await env.DB.prepare(`INSERT OR IGNORE INTO contracts (dairy_id, week, oz_need, min_grade, reward_xp, reward_fund) VALUES (?, ?, ?, ?, ?, ?)`)
    .bind(dairyId, week, need, contractMinGrade(level), Math.round(need * CONTRACT_XP_PER_OZ), Math.round(need * CONTRACT_FUND_PER_OZ)).run();
  return await env.DB.prepare("SELECT * FROM contracts WHERE dairy_id = ? AND week = ?").bind(dairyId, week).first();
}

/**
 * Contracts from past weeks that weren't finished still pay for what was delivered: the same share of the reward as
 * the share of the milk (1,000 of 2,000 oz pays half). Done once, when the dairy's next contract is made.
 */
async function settleContracts(env, dairyId) {
  const old = (await env.DB.prepare(
    "UPDATE contracts SET completed = ? WHERE dairy_id = ? AND week < ? AND completed IS NULL RETURNING week, oz_need, oz_done, reward_xp, reward_fund")
    .bind(now(), dairyId, weekKey()).all()).results;
  for (const c of old) {
    const share = Math.max(0, Math.min(1, c.oz_done / c.oz_need));
    const xp = Math.floor(c.reward_xp * share), fund = Math.floor(c.reward_fund * share);
    if (xp <= 0 && fund <= 0) continue;
    const d = await env.DB.prepare("SELECT name FROM dairies WHERE id = ?").bind(dairyId).first();
    const members = (await env.DB.prepare("SELECT install FROM memberships WHERE dairy_id = ?").bind(dairyId).all()).results;
    await env.DB.batch([
      addXpStmt(env, dairyId, xp),
      env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?)
        ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(dairyId, fund, weekKey()),
      ...members.map(m => inboxStmt(env, m.install, "notice", 0, 0, 0,
        `${d?.name || "Your dairy"} delivered ${Math.round(c.oz_done).toLocaleString("en-US")} of ${c.oz_need.toLocaleString("en-US")} oz for last week's creamery contract (${Math.round(share * 100)}%): +${xp} dairy xp and ${fund} coins for the fund.`)),
    ]);
  }
}

async function contractOut(env, dairyId, level) {
  const c = await contractFor(env, dairyId, level);
  const top = (await env.DB.prepare("SELECT name, oz FROM contract_contrib WHERE dairy_id = ? AND week = ? ORDER BY oz DESC LIMIT 5")
    .bind(dairyId, c.week).all()).results;
  return {
    week: c.week, ozNeed: c.oz_need, ozDone: Math.round(c.oz_done * 10) / 10, minGrade: 0,
    rewardXp: c.reward_xp, rewardFund: c.reward_fund, completed: !!c.completed,
    // What it would pay right now if the week ended (the share delivered)
    earnedXp: Math.floor(c.reward_xp * Math.min(1, c.oz_done / c.oz_need)), earnedFund: Math.floor(c.reward_fund * Math.min(1, c.oz_done / c.oz_need)),
    shippers: top.map(x => ({ name: x.name, oz: Math.round(x.oz * 10) / 10 })),
    contest: await contestOut(env, dairyId),
  };
}

/** The weekend contest for a dairy: on or not, when, this weekend's top pumpers, and last weekend's champion. */
async function contestOut(env, dairyId) {
  const t = now(), w = contestWindow(t), week = weekKey();
  const prevWeek = weekKey(new Date((t - 7 * 86400) * 1000));
  const top = (await env.DB.prepare("SELECT name, oz FROM contest_pump WHERE dairy_id = ? AND week = ? ORDER BY oz DESC LIMIT 5").bind(dairyId, week).all()).results;
  const champ = await env.DB.prepare("SELECT name, oz FROM contest_pump WHERE dairy_id = ? AND week = ? ORDER BY oz DESC LIMIT 1").bind(dairyId, prevWeek).first();
  return {
    on: contestOn(t, env), start: w.start, end: w.end,
    top: top.map(x => ({ name: x.name, oz: Math.round(x.oz * 10) / 10 })),
    lastChampion: champ ? { name: champ.name, oz: Math.round(champ.oz * 10) / 10 } : null,
  };
}

/** A contract that just reached its milk: pay it once (dairy xp and fund), and tell the members. */
// Finishing the contract also pays the cows and bulls who gave milk or seed in the dairy that week: 2 coins for every oz
// of the contract, shared by how much each gave (seed counts 6x, as for quotas)
const CONTRACT_SHARE_PER_OZ = 2, SEED_WEIGHT = 6;

/** Each member's share of `pool` coins, by the milk and seed they gave the dairy this week (whole coins, at least 1). */
async function contractShares(env, dairyId, week, pool) {
  const all = (await env.DB.prepare("SELECT install, milk, seed FROM week_pump w WHERE dairy_id = ? AND week = ? AND (milk > 0 OR seed > 0) AND EXISTS (SELECT 1 FROM memberships m WHERE m.dairy_id = w.dairy_id AND m.install = w.install)")
    .bind(dairyId, week).all()).results;
  const home = await homeHere(env, dairyId, all.map(r => r.install));   // shares go to the players whose home dairy this is
  const rows = all.filter(r => home.has(r.install));
  const total = rows.reduce((a, r) => a + r.milk + r.seed * SEED_WEIGHT, 0);
  if (total <= 0) return [];
  return rows.map(r => ({ install: r.install, coins: Math.max(1, Math.floor(pool * (r.milk + r.seed * SEED_WEIGHT) / total)) }));
}

// Weekly best-cow awards, paid by the game when a new week starts: the three cows who gave their dairy the most milk
// (at least 20 oz) and the bull who gave the most seed (at least 3 oz)
const AWARD_MILK = [300, 200, 100], AWARD_MILK_MIN = 20, AWARD_SEED = 200, AWARD_SEED_MIN = 3;

/** Pays last week's awards for this dairy, once (the first check-in of the new week by any member does it). */
async function weeklyAwards(env, dairyId) {
  const last = weekKey(new Date(Date.now() - 7 * 86400 * 1000));
  const lock = await env.DB.prepare("INSERT OR IGNORE INTO week_awards (dairy_id, week, paid) VALUES (?, ?, ?) RETURNING week").bind(dairyId, last, now()).first();
  if (!lock) return;
  const all = (await env.DB.prepare("SELECT w.install, w.name, w.milk, w.seed FROM week_pump w JOIN memberships m ON m.dairy_id = w.dairy_id AND m.install = w.install WHERE w.dairy_id = ? AND w.week = ?")
    .bind(dairyId, last).all()).results;
  const home = await homeHere(env, dairyId, all.map(r => r.install));   // only players whose home dairy this is can win here
  const rows = all.filter(r => home.has(r.install));
  const cows = rows.filter(r => r.milk >= AWARD_MILK_MIN).sort((a, b) => b.milk - a.milk).slice(0, AWARD_MILK.length);
  const bull = rows.filter(r => r.seed >= AWARD_SEED_MIN).sort((a, b) => b.seed - a.seed)[0];
  if (!cows.length && !bull) return;
  const d = await env.DB.prepare("SELECT name FROM dairies WHERE id = ?").bind(dairyId).first();
  const place = ["1st", "2nd", "3rd"];
  const won = cows.map((r, i) => ({ install: r.install, coins: AWARD_MILK[i], text: `${place[i]} for milk (${Math.round(r.milk)} oz)`, name: r.name }));
  if (bull) won.push({ install: bull.install, coins: AWARD_SEED, text: `Best bull (${bull.seed.toFixed(1)} oz of seed)`, name: bull.name });
  const list = won.map(w => `${w.name}: ${w.text}, ${w.coins} coins`).join(" · ");
  const members = (await env.DB.prepare("SELECT install FROM memberships WHERE dairy_id = ?").bind(dairyId).all()).results;
  await env.DB.batch([
    ...won.map(w => inboxStmt(env, w.install, "payout", w.coins, 0, 2, `${d?.name ?? "Your dairy"}'s weekly award: ${w.text}.`)),
    ...members.map(m => inboxStmt(env, m.install, "notice", 0, 0, 0, `Last week's best at ${d?.name ?? "your dairy"}: ${list}.`)),
  ]);
}

async function finishContract(env, dairyId, dairyName, week) {
  const won = await env.DB.prepare("UPDATE contracts SET completed = ? WHERE dairy_id = ? AND week = ? AND completed IS NULL AND oz_done >= oz_need RETURNING reward_xp, reward_fund, oz_need")
    .bind(now(), dairyId, week).first();
  if (!won) return false;
  const members = (await env.DB.prepare("SELECT install FROM memberships WHERE dairy_id = ?").bind(dairyId).all()).results;
  const shares = await contractShares(env, dairyId, week, Math.round(won.oz_need * CONTRACT_SHARE_PER_OZ));
  await env.DB.batch([
    // grade 2: game-made pay for a cow or bull (no farmer xp)
    ...shares.map(s => inboxStmt(env, s.install, "payout", s.coins, 0, 2, `Your share of ${dairyName}'s finished contract, for the milk and seed you gave this week.`)),
    addXpStmt(env, dairyId, won.reward_xp),
    env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?)
      ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(dairyId, won.reward_fund, weekKey()),
    ...members.map(m => inboxStmt(env, m.install, "notice", 0, 0, 0,
      `${dairyName} finished this week's creamery contract! +${won.reward_xp} dairy xp and ${won.reward_fund} coins for the fund.`)),
  ]);
  return true;
}

/** Farmers and the owner bring jugs to the Grand Creamery and ship them to their dairy's contract. Finishing it pays out once. */
async function shipToContract(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  if (!mem.is_owner && !hasRole(mem, "farmer")) fail(403, "Only farmers and the owner ship milk to the contract.");
  const creameries = await creameriesOf(env);
  if (creameries.length) {
    const seen = await env.DB.prepare("SELECT at FROM creamery_presence WHERE install = ?").bind(me.id).first();
    if (!seen || seen.at < now() - ONLINE_WINDOW)
      fail(400, creameries.length === 1 ? `Bring your jugs to ${creameries[0].name} to ship them.` : `Bring your jugs to a Grand Creamery (${creameries.map(c => c.name).join(", ")}) to ship them.`);
  } else if (!inOwnDairy(me, mem)) fail(400, "Go to your dairy to ship milk.");
  const grade = int(b.grade, 0, GRADES - 1, "grade");
  const p = await progressOf(env, mem.dairy_id);
  const c = await contractFor(env, mem.dairy_id, p.level);
  if (c.completed) fail(409, "This week's contract is already done.");
  const want = Math.min(int(b.oz, 1, CONTRACT_MAX_OZ, "oz"), Math.ceil(c.oz_need - c.oz_done));
  if (want <= 0) fail(409, "This week's contract is already full.");
  await checkMilkTo(env, mem, "contract");
  if (!(await useCarriedOz(env, me.id, want))) fail(400, "You can only ship milk you've carried out of your dairy's tank.");

  const done = await env.DB.prepare(
    "UPDATE contracts SET oz_done = oz_done + ? WHERE dairy_id = ? AND week = ? AND completed IS NULL RETURNING oz_done, oz_need")
    .bind(want, mem.dairy_id, c.week).first();
  if (!done) {
    await env.DB.prepare("UPDATE carried SET oz = oz + ? WHERE install = ?").bind(want, me.id).run();
    fail(409, "This week's contract was just finished.");
  }

  await env.DB.prepare(`INSERT INTO contract_contrib (dairy_id, week, install, name, oz) VALUES (?, ?, ?, ?, ?)
    ON CONFLICT(dairy_id, week, install) DO UPDATE SET oz = oz + excluded.oz, name = excluded.name`)
    .bind(mem.dairy_id, c.week, me.id, mem.name || "", want).run();

  // Count it toward this Grand Creamery's "delivered here today"
  const at = await env.DB.prepare("SELECT slot FROM creamery_here WHERE install = ? AND at >= ?").bind(me.id, now() - CREAMERY_HERE_WINDOW).first();
  if (at)
    await env.DB.prepare(`INSERT INTO creamery_ship (day, slot, dairy_id, oz) VALUES (?, ?, ?, ?)
      ON CONFLICT(day, slot, dairy_id) DO UPDATE SET oz = oz + excluded.oz`).bind(today(), at.slot, mem.dairy_id, want).run();

  // Only one shipment (or contest pump) can mark it finished, so the reward is paid once
  const finished = done.oz_done >= done.oz_need && await finishContract(env, mem.dairy_id, mem.dairy_name, c.week);

  return { ok: true, shipped: want, ozDone: Math.round(done.oz_done * 10) / 10, ozNeed: done.oz_need, finished };
}

// ---------------------------------------------------------------- carried milk and the Grand Creamery

/** Who else is at this Grand Creamery right now (any world), and what's been shipped to contracts here today. */
async function creameryNow(env, slot, myId, t) {
  const here = (await env.DB.prepare(`SELECT name, world FROM creamery_here WHERE slot = ? AND at >= ? AND install != ? ORDER BY at DESC LIMIT 30`)
    .bind(slot, t - CREAMERY_HERE_WINDOW, myId).all()).results;
  const shipped = await env.DB.prepare("SELECT COALESCE(SUM(oz), 0) AS oz, COUNT(*) AS dairies FROM creamery_ship WHERE day = ? AND slot = ?")
    .bind(today(), slot).first();
  return {
    slot,
    here: here.filter(x => x.name).map(x => ({ name: x.name, world: x.world })),
    todayOz: Math.round(shipped?.oz || 0),
    todayDairies: shipped?.dairies || 0,
  };
}

const NOTICE_KINDS = ["breedReady", "feedingBell"];
const NOTICE_FRESH = 300;          // seconds a notice is still shown to someone checking in
const NOTICE_GAP = 15 * 60;        // one notice of a kind per player this often

/**
 * A short notice to everyone standing in the dairy you're in (yours, or a public one you're visiting), e.g. a cow ready
 * to be bred again. Shown to them as a pop-up with a sound.
 */
/**
 * The weekend contest: milk pumped into a dairy's tank also counts toward its weekly contract (so it counts twice:
 * once now, once when it's shipped), and toward the weekend's top pumpers.
 */
async function contestPump(env, dairyId, install, name, oz) {
  const week = weekKey();
  const p = await progressOf(env, dairyId);
  await contractFor(env, dairyId, p.level);
  const r = await env.DB.prepare("UPDATE contracts SET oz_done = MIN(oz_need, oz_done + ?) WHERE dairy_id = ? AND week = ? AND completed IS NULL RETURNING oz_done, oz_need")
    .bind(oz, dairyId, week).first();
  await env.DB.prepare(`INSERT INTO contest_pump (dairy_id, week, install, name, oz) VALUES (?, ?, ?, ?, ?)
    ON CONFLICT(dairy_id, week, install) DO UPDATE SET oz = oz + excluded.oz, name = excluded.name`).bind(dairyId, week, install, name, oz).run();
  if (r && r.oz_done >= r.oz_need) {
    const d = await env.DB.prepare("SELECT name FROM dairies WHERE id = ?").bind(dairyId).first();
    await finishContract(env, dairyId, d?.name || "Your dairy", week);
  }
}

async function postNotice(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  const kind = String(b.kind || "");
  if (!NOTICE_KINDS.includes(kind)) fail(400, "Unknown notice.");
  if (kind === "breedReady" && !hasRole(mem, "cow")) fail(400, "Only cows can say they're ready to be bred.");
  const t = now();
  if (kind === "feedingBell") {
    // A farmer (or the owner) rings their own dairy's bell, standing in it; once an hour per dairy
    if (!mem.is_owner && !hasRole(mem, "farmer")) fail(403, "Only farmers and the owner ring the feeding bell.");
    if (!inOwnDairy(me, mem)) fail(400, "Ring the bell from inside your dairy.");
    const rung = await env.DB.prepare("SELECT created, name FROM dairy_notice WHERE dairy_id = ? AND kind = 'feedingBell' ORDER BY id DESC LIMIT 1").bind(mem.dairy_id).first();
    if (rung && t - rung.created < BELL_GAP)
      fail(429, `${rung.name || "Someone"} rang the bell ${Math.max(1, Math.round((t - rung.created) / 60))} min ago. It can ring again in ${Math.ceil((BELL_GAP - (t - rung.created)) / 60)} min.`);
    await env.DB.batch([
      env.DB.prepare("INSERT INTO dairy_notice (dairy_id, install, kind, name, created) VALUES (?, ?, ?, ?, ?)").bind(mem.dairy_id, me.id, kind, mem.name || "", t),
      env.DB.prepare("DELETE FROM dairy_notice WHERE created < ?").bind(t - 86400),
    ]);
    return { ok: true, sent: true };
  }
  const last = await env.DB.prepare("SELECT created FROM dairy_notice WHERE install = ? AND kind = ? ORDER BY id DESC LIMIT 1").bind(me.id, kind).first();
  if (last && t - last.created < NOTICE_GAP) return { ok: true, sent: false };
  // To the dairy you're standing in (yours, or a public one you're visiting); not in one: your own dairy
  const at = me.at_dairy && me.last_seen >= t - ONLINE_WINDOW ? me.at_dairy : mem.dairy_id;
  await env.DB.batch([
    env.DB.prepare("INSERT INTO dairy_notice (dairy_id, install, kind, name, created) VALUES (?, ?, ?, ?, ?)").bind(at, me.id, kind, mem.name || "", t),
    env.DB.prepare("DELETE FROM dairy_notice WHERE created < ?").bind(t - 86400),
  ]);
  return { ok: true, sent: true };
}

async function carriedOf(env, install) {
  const r = await env.DB.prepare("SELECT oz FROM carried WHERE install = ?").bind(install).first();
  return Math.round((r?.oz || 0) * 10) / 10;
}

/** Takes oz from what an install carries; false if they don't have that much. */
async function useCarriedOz(env, install, oz) {
  const r = await env.DB.prepare("UPDATE carried SET oz = oz - ? WHERE install = ? AND oz >= ? - 0.001 RETURNING oz").bind(oz, install, oz).first();
  if (r && r.oz < 0) await env.DB.prepare("UPDATE carried SET oz = 0 WHERE install = ?").bind(install).run();
  return !!r;
}

/** The plugin reports milk used on the creamery's own customer and visitor orders. An order also pays the dairy fund. */
async function useCarried(env, me, request) {
  const b = await body(request);
  const oz = Math.max(0, Math.min(1000, Number(b.oz) || 0));
  const r = await env.DB.prepare("SELECT oz FROM carried WHERE install = ?").bind(me.id).first();
  const used = Math.min(oz, r?.oz || 0);
  await env.DB.prepare("UPDATE carried SET oz = MAX(0, oz - ?) WHERE install = ?").bind(oz, me.id).run();
  let fund = 0;
  const mem = b.order === true ? await membership(env, me.id) : null;
  if (mem && used > 0) {
    fund = Math.round(used * ORDER_FUND_PER_OZ);
    await env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?)
      ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(mem.dairy_id, fund, weekKey()).run();
  }
  return { ok: true, carried: await carriedOf(env, me.id), fund };
}

// ---------------------------------------------------------------- quotas, the feed bin, the Velvet pump

/**
 * A farmer or the owner types a member's daily quota in this dairy: the cow quota (1 to 50 oz of milk) or the bull quota
 * (0.1 to 8.5 oz of seed).
 * Farmers set them for others; the owner for anyone. Farmers themselves have no quota (they earn by delivering).
 */
async function setQuota(env, me, install, request) {
  const b = await body(request);
  const bull = b.bull === true;
  const [lo, hi] = bull ? QUOTA_SEED : QUOTA_MILK;
  const raw = Number(b.oz);
  if (!Number.isFinite(raw) || raw < lo || raw > hi) fail(400, `A ${bull ? "bull" : "cow"} quota is ${lo} to ${hi} oz.`);
  const oz = bull ? Math.round(raw * 10) / 10 : Math.round(raw);
  const mem = await membership(env, me.id);
  if (!mem || !(mem.is_owner || hasRole(mem, "farmer"))) fail(403, "Only farmers and the owner set quotas.");
  const to = await env.DB.prepare("SELECT install, role FROM memberships WHERE install = ? AND dairy_id = ?").bind(install, mem.dairy_id).first();
  if (!to) fail(404, "They aren't in your dairy.");
  if (!hasRole(to, bull ? "bull" : "cow")) fail(400, bull ? "They aren't a bull." : "They aren't a cow.");
  if (!mem.is_owner && install === me.id) fail(403, "The owner sets your quota.");
  const col = bull ? "seed_oz" : "milk_oz";
  await env.DB.prepare(`INSERT INTO quota_amounts (install, dairy_id, ${col}) VALUES (?, ?, ?) ON CONFLICT(install, dairy_id) DO UPDATE SET ${col} = excluded.${col}`)
    .bind(install, mem.dairy_id, oz).run();
  return { ok: true, oz, bull };
}

async function feedBinOf(env, dairyId) {
  const rows = (await env.DB.prepare("SELECT item FROM dairy_feedbin WHERE dairy_id = ?").bind(dairyId).all()).results.map(r => r.item);
  const lab = await labDoneOf(env, dairyId);
  return Object.keys(FEED_BIN).filter(k => FEED_BIN[k].lab ? lab.includes("labmash") : FEED_BIN[k].price === 0 || rows.includes(k));
}

/** The owner unlocks a feed type for the bin with the fund. */
async function buyFeedBin(env, me, item) {
  const f = FEED_BIN[item];
  if (!f || f.lab) fail(404, "That isn't a feed you can buy.");
  const d = await ownedDairy(env, me);
  if ((await feedBinOf(env, d.id)).includes(item)) fail(400, `The bin already has ${f.name.toLowerCase()}.`);
  const p = await progressOf(env, d.id);
  if (p.level < f.level) fail(400, `${f.name} needs dairy level ${f.level}.`);
  if (!(await spendFund(env, d.id, f.price))) fail(400, `${f.name} costs ${f.price.toLocaleString("en-US")} coins from the dairy fund.`);
  await env.DB.prepare("INSERT OR IGNORE INTO dairy_feedbin (dairy_id, item) VALUES (?, ?)").bind(d.id, item).run();
  return { ok: true, feedBin: await feedBinOf(env, d.id) };
}

/** A farmer feeds a cow or bull from the bin: free and unlimited, but each one can be fed once every 15 minutes. */
async function binFeed(env, me, request) {
  const b = await body(request);
  const item = String(b.item || "");
  const water = item === "water";   // farmers water cows and bulls too (always there, no bin needed; its own cooldown)
  if (!water && !FEED_BIN[item]) fail(400, "That isn't a feed.");
  const mem = await membership(env, me.id);
  if (!mem || !(hasRole(mem, "farmer") || mem.is_owner)) fail(403, "Only farmers and the owner feed from the feed bin.");
  const at = await careDairy(env, me, mem, water ? "water its cows and bulls" : "use its feed bin");
  if (!water && !(await feedBinOf(env, at.id)).includes(item)) fail(400, `The bin doesn't have ${FEED_BIN[item].name.toLowerCase()} yet.`);
  const toId = String(b.to || "");
  const to = await env.DB.prepare(`SELECT install, name, role FROM memberships WHERE install = ?
      AND (dairy_id = ? OR (install IN (SELECT id FROM installs WHERE at_dairy = ? AND last_seen >= ?)
        AND EXISTS (SELECT 1 FROM dairies WHERE id = ? AND is_public = 1)))`)
    .bind(toId, at.id, at.id, now() - ONLINE_WINDOW, at.id).first();
  if (!to || !(hasRole(to, "cow") || hasRole(to, "bull"))) fail(400, "You can feed this dairy's cows and bulls (and guests visiting it).");
  if (to.install === me.id) fail(400, "Another farmer has to feed you.");
  await checkNotBlocked(env, to.install, me);
  const hostXp = at.own ? [] : [addXpStmt(env, at.id, VISIT_CARE_XP)];
  const t = now();
  const key = water ? `${to.install}:water` : to.install;
  const last = await env.DB.prepare("SELECT at FROM bin_feeds WHERE member = ?").bind(key).first();
  if (last && last.at + FEED_COOLDOWN > t) fail(400, `${to.name} can be ${water ? "watered" : "fed"} again in ${Math.ceil((last.at + FEED_COOLDOWN - t) / 60)} min.`);
  if (water) {
    const spring = await labCareFlag(env, at.id, "springwater");   // Spring water (a lab find): better water
    await env.DB.batch([
      env.DB.prepare("INSERT INTO bin_feeds (member, at) VALUES (?, ?) ON CONFLICT(member) DO UPDATE SET at = excluded.at").bind(key, t),
      inboxStmt(env, to.install, "watered", 0, 0, spring, `${mem.name || "A farmer"} brought you ${spring ? "spring water" : "fresh water"}.`),
      ...hostXp,
    ]);
    return { ok: true, next: t + FEED_COOLDOWN };
  }
  await env.DB.batch([
    env.DB.prepare("INSERT INTO bin_feeds (member, at) VALUES (?, ?) ON CONFLICT(member) DO UPDATE SET at = excluded.at").bind(key, t),
    // grade carries which feed it was (its place in FEED_BIN)
    inboxStmt(env, to.install, "binfed", 0, 0, Object.keys(FEED_BIN).indexOf(item),
      `${mem.name || "A farmer"} fed you ${FEED_BIN[item].name.toLowerCase()} from the feed bin.`),
    ...hostXp,
  ]);
  return { ok: true, next: t + FEED_COOLDOWN };
}

async function pumpUntilOf(env, dairyId) {
  return (await env.DB.prepare("SELECT until FROM dairy_pump WHERE dairy_id = ?").bind(dairyId).first())?.until || 0;
}

/** The owner runs the Velvet pump: 2 more hours (on top of any left), paid from the fund. */
async function startPump(env, me) {
  const d = await ownedDairy(env, me);
  const p = await progressOf(env, d.id);
  if (p.level < PUMP_LEVEL) fail(400, `The Velvet pump needs dairy level ${PUMP_LEVEL}.`);
  const t = now();
  const until = await pumpUntilOf(env, d.id);
  const pumpSecs = (await labDoneOf(env, d.id)).includes("pumpoil") ? PUMP_SECONDS + 1800 : PUMP_SECONDS;   // Pump oil (a lab find)
  if (until - t > pumpSecs) fail(400, `The pump is already running for over ${pumpSecs / 3600} hours.`);
  if (!(await spendFund(env, d.id, PUMP_COST))) fail(400, `The Velvet pump costs ${PUMP_COST.toLocaleString("en-US")} coins from the dairy fund.`);
  const next = Math.max(until, t) + pumpSecs;
  await env.DB.batch([
    env.DB.prepare("INSERT INTO dairy_pump (dairy_id, until) VALUES (?, ?) ON CONFLICT(dairy_id) DO UPDATE SET until = excluded.until").bind(d.id, next),
    // Everyone's plugin hears that it's on (see pumpNewsFor), and the dairy list shows it running
    env.DB.prepare("INSERT INTO pump_news (dairy_id, install, name, world, public, until, created) VALUES (?, ?, ?, ?, ?, ?, ?)")
      .bind(d.id, me.id, d.name, d.world_name || "", d.is_public ? 1 : 0, next, t),
    env.DB.prepare("DELETE FROM pump_news WHERE created < ?").bind(t - 86400),
  ]);
  return { ok: true, until: next };
}

const PUMP_NEWS_FRESH = 600;   // seconds: someone logging in a little later still hears about it

/**
 * Velvet pumps turned on since the last one this plugin heard about: public dairies for everyone, private ones only
 * for their members. Not the one who turned it on. Older plugins don't ask, and get none.
 */
async function pumpNewsFor(env, me, after, mine, t) {
  if (!Number.isFinite(Number(after))) return [];
  const rows = (await env.DB.prepare(`SELECT id, dairy_id, name, world, public, until FROM pump_news
      WHERE id > ? AND created >= ? AND install != ? AND until > ? ORDER BY id LIMIT 5`)
    .bind(Math.floor(Number(after)), t - PUMP_NEWS_FRESH, me.id, t).all()).results;
  return rows.filter(r => r.public || mine.includes(r.dairy_id))
    .map(r => ({ id: r.id, dairyId: r.dairy_id, dairy: r.name, world: r.world, until: r.until, mine: mine.includes(r.dairy_id) }));
}

// Up to 3 Grand Creameries (one at each Grand Company), set by the developer. Contract milk can be shipped at any of them.
const MAX_CREAMERIES = 3;

/** The creameries in their slots (0-2), skipping empty ones; each has its slot. */
function creameriesOf(env) {
  return memo("creameries", 300, () => readCreameries(env));
}

async function readCreameries(env) {
  const r = await env.DB.prepare("SELECT value FROM settings WHERE key = 'creameries'").first();
  if (r) return (safeParse(r.value) || []).map((c, slot) => c && { ...c, slot }).filter(Boolean);
  const one = await env.DB.prepare("SELECT value FROM settings WHERE key = 'creamery'").first();   // from before there were several
  const c = one ? safeParse(one.value) : null;
  return c ? [{ ...c, slot: 0 }] : [];
}

async function creameryOf(env) {
  return (await creameriesOf(env))[0] || null;
}

async function saveCreameries(env, list) {
  forget("creameries");
  const slots = Array.from({ length: MAX_CREAMERIES }, (_, i) => { const c = list.find(x => x.slot === i); if (!c) return null; const { slot, ...rest } = c; return rest; });
  const first = slots.find(Boolean);
  await env.DB.batch([
    env.DB.prepare(`INSERT INTO settings (key, value) VALUES ('creameries', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value`).bind(JSON.stringify(slots)),
    first
      ? env.DB.prepare(`INSERT INTO settings (key, value) VALUES ('creamery', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value`).bind(JSON.stringify(first))
      : env.DB.prepare("DELETE FROM settings WHERE key = 'creamery'"),
  ]);
}

async function devOnly(request) {
  const phrase = request.headers.get("X-VD-Dev") || "";
  if (!phrase || (await sha256(phrase)) !== DEV_KEY_HASH) fail(403, "Developer only.");
}

/** Developer only: removes one Grand Creamery. */
async function removeCreamery(env, request, slot) {
  await devOnly(request);
  if (slot < 0 || slot >= MAX_CREAMERIES) fail(400, "Bad slot.");
  await saveCreameries(env, (await creameriesOf(env)).filter(c => c.slot !== slot));
  return { ok: true };
}

/** Developer only: puts a Grand Creamery (slot 0-2) where the developer is standing. */
async function setCreamery(env, request) {
  await devOnly(request);
  const b = await body(request);
  const slot = b.slot === undefined ? 0 : int(b.slot, 0, MAX_CREAMERIES - 1, "slot");
  const value = {
    name: clean(b.name, 40) || "The Grand Creamery",
    territory: int(b.territory, 1, 100000, "territory"),
    mapId: int(b.mapId ?? 0, 0, 100000, "map"),
    zone: clean(b.zone, 60),
    x: Number(b.x) || 0, y: Number(b.y) || 0, z: Number(b.z) || 0,
    radius: Math.max(2, Math.min(50, Number(b.radius) || 8)),
  };
  const list = (await creameriesOf(env)).filter(c => c.slot !== slot);
  list.push({ ...value, slot });
  await saveCreameries(env, list);
  return { ok: true, creamery: value };
}

// ---------------------------------------------------------------- dairy fund and leaderboard

/** Any member can put coins into their dairy's fund. Their plugin takes the coins first. */
async function donate(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem) fail(400, "Join a dairy first.");
  const want = int(b.coins, 1, MAX_DONATION, "coins");
  // The fund is the whole dairy's, so there's a daily limit on what one install can put in
  const coins = await takeRoom(env, "member_pump", "oz", `donate:${me.id}`, today(), want, DAILY_DONATION);
  if (coins < want) {
    if (coins > 0) await env.DB.prepare("UPDATE member_pump SET oz = oz - ? WHERE install = ? AND day = ?").bind(coins, `donate:${me.id}`, today()).run();
    fail(400, `You can give up to ${DAILY_DONATION.toLocaleString("en-US")} coins a day to your dairy's fund (${Math.max(0, DAILY_DONATION - (await env.DB.prepare("SELECT oz FROM member_pump WHERE install = ? AND day = ?").bind(`donate:${me.id}`, today()).first())?.oz || 0).toLocaleString("en-US")} left today).`);
  }
  await env.DB.batch([
    env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?)
      ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(mem.dairy_id, coins, weekKey()),
    env.DB.prepare(`INSERT INTO donations (dairy_id, install, name, coins) VALUES (?, ?, ?, ?)
      ON CONFLICT(dairy_id, install) DO UPDATE SET coins = coins + excluded.coins, name = excluded.name`)
      .bind(mem.dairy_id, me.id, mem.name || "", coins),
  ]);
  const p = await progressOf(env, mem.dairy_id);
  return { ok: true, fund: p.fund };
}

/** This week's most active dairies (week starts Monday 00:00 UTC). */
async function leaderboard(env, me) {
  const week = weekKey();
  const mem = await membership(env, me.id);
  const rows = (await env.DB.prepare(`
    SELECT d.id, d.name, d.is_public, d.world_name, p.xp, p.week_xp, lf.level AS level_floor
    FROM dairy_progress p JOIN dairies d ON d.id = p.dairy_id LEFT JOIN dairy_level_floor lf ON lf.dairy_id = d.id
    WHERE p.week = ? AND p.week_xp > 0
    ORDER BY p.week_xp DESC LIMIT ?`).bind(week, LEADERBOARD_SIZE).all()).results;
  return {
    week,
    dairies: rows.map((r, i) => ({
      rank: i + 1, id: r.id, name: r.name, isPublic: !!r.is_public, worldName: r.world_name,
      level: levelWithFloor(r.xp, r.level_floor), weekXp: r.week_xp, mine: !!mem && mem.dairy_id === r.id,
    })),
  };
}

// ---------------------------------------------------------------- buy orders

function orderOut(o) {
  return { id: o.id, dairyId: o.dairy_id, oz: o.oz, minGrade: o.min_grade, coins: o.coins, expires: o.expires, status: o.status };
}

let nextOrderExpiry = 0;
let nextDairyPurge = 0;

const DAIRY_IDLE = 30 * 86400;
/**
 * Closes dairies that made no progress (no dairy XP) for 30 days and that the owner didn't edit in that time.
 * dairy_progress.week is the Monday of the last week XP came in, so the last gain was at most 7 days after it.
 * A dairy that never earned XP goes by when it was registered or last edited.
 */
async function purgeIdleDairies(env) {
  const cut = now() - DAIRY_IDLE;
  const rows = (await env.DB.prepare(`SELECT d.id, d.owner, d.name FROM dairies d LEFT JOIN dairy_progress p ON p.dairy_id = d.id
      WHERE d.updated < ?1 AND (COALESCE(p.xp, 0) = 0 OR COALESCE(p.week, '') = '' OR CAST(strftime('%s', p.week) AS INTEGER) + 7 * 86400 < ?1)
      LIMIT 10`).bind(cut).all()).results;
  for (const d of rows) {
    try {
      await deleteDairy(env, { id: d.owner });
      await notice(env, d.owner, `${d.name} was closed because it had no progress for 30 days.`);
    } catch (e) {
      console.log(`couldn't close idle dairy ${d.id}: ${e?.message || e}`);
    }
  }
}

async function expireOrders(env) {
  const rows = await env.DB.prepare(
    "UPDATE orders SET status = 'expired' WHERE status = 'open' AND expires < ? RETURNING id, owner, coins, oz").bind(now()).all();
  for (const o of rows.results) {
    await addInbox(env, o.owner, "refund", o.coins, 0, 0, `Your buy order for ${o.oz} oz expired; ${o.coins} coins came back.`);
  }
}

async function refundOpenOrders(env, owner, note) {
  const rows = await env.DB.prepare(
    "UPDATE orders SET status = 'cancelled' WHERE owner = ? AND status = 'open' RETURNING id, coins").bind(owner).all();
  for (const o of rows.results) await addInbox(env, owner, "refund", o.coins, 0, 0, note);
}

async function myOrders(env, me) {
  const rows = await env.DB.prepare("SELECT * FROM orders WHERE owner = ? AND status = 'open' ORDER BY created DESC").bind(me.id).all();
  return { orders: rows.results.map(orderOut) };
}

/** Every open buy order from other dairies, best paying first: farmers fill these from their own dairy. */
async function orderBoard(env, me) {
  const home = await membership(env, me.id);
  const rows = (await env.DB.prepare(`
    SELECT o.*, d.name AS dairy_name, d.is_public AS dairy_public
    FROM orders o JOIN dairies d ON d.id = o.dairy_id
    WHERE o.status = 'open' AND o.expires >= ? AND o.owner != ? AND o.dairy_id != ?
    ORDER BY o.coins * 1.0 / o.oz DESC LIMIT 60`).bind(now(), me.id, home ? home.dairy_id : "").all()).results;
  return { orders: rows.map(o => ({ ...orderOut(o), dairyName: o.dairy_name, dairyPublic: !!o.dairy_public })) };
}

async function dairyOrders(env, me, dairyId) {
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(dairyId).first();
  if (!d || (!d.is_public && d.owner !== me.id)) fail(404, "That dairy isn't public.");
  const rows = await env.DB.prepare(
    "SELECT * FROM orders WHERE dairy_id = ? AND status = 'open' ORDER BY coins * 1.0 / oz DESC LIMIT 20").bind(dairyId).all();
  return { orders: rows.results.map(orderOut) };
}

async function postOrder(env, me, request) {
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const oz = int(b.oz, 1, MAX_ORDER_OZ, "amount");
  const minGrade = 0;   // milk isn't graded any more: orders just ask for ounces
  const coins = int(b.coins, oz * MIN_COINS_PER_OZ, oz * MAX_COINS_PER_OZ, "price");
  const open = await env.DB.prepare("SELECT COUNT(*) AS n FROM orders WHERE owner = ? AND status = 'open'").bind(me.id).first();
  if (open.n >= MAX_OPEN_ORDERS) fail(400, `You can have ${MAX_OPEN_ORDERS} buy orders open at a time.`);

  const day = today();
  const posted = me.post_day === day ? me.post_coins : 0;
  if (posted + coins > DAILY_POST_COINS) fail(400, `You can put up to ${DAILY_POST_COINS} coins into buy orders a day.`);

  const t = now();
  if (!(await takeDaily(env, me, "post_day", "post_coins", coins, DAILY_POST_COINS, day))) fail(400, `You can put up to ${DAILY_POST_COINS} coins into buy orders a day.`);
  const r = await env.DB.prepare(
    "INSERT INTO orders (dairy_id, owner, oz, min_grade, coins, created, expires) VALUES (?, ?, ?, ?, ?, ?, ?) RETURNING id")
    .bind(d.id, me.id, oz, minGrade, coins, t, t + ORDER_TTL).first();
  return { id: r.id };
}

async function cancelOrder(env, me, id) {
  const o = await env.DB.prepare(
    "UPDATE orders SET status = 'cancelled' WHERE id = ? AND owner = ? AND status = 'open' RETURNING coins, oz").bind(id, me.id).first();
  if (!o) fail(404, "That order is already gone.");
  await addInbox(env, me.id, "refund", o.coins, 0, 0, `You cancelled your buy order for ${o.oz} oz; ${o.coins} coins came back.`);
  return { ok: true };
}

/**
 * Hands milk to another dairy's buy order. The deliverer must be standing in that dairy, and can deliver at most
 * DAILY_DELIVER_OZ a day. The seller is paid and the owner gets the milk through their inboxes.
 */
async function fillOrder(env, me, id, request) {
  const b = await body(request);
  const grade = int(b.grade, 0, GRADES - 1, "grade");
  const o = await env.DB.prepare("SELECT * FROM orders WHERE id = ?").bind(id).first();
  if (!o || o.status !== "open") fail(409, "Someone already filled that order.");
  if (o.owner === me.id) fail(400, "You can't fill your own order.");

  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(o.dairy_id).first();
  if (!d) fail(409, "That dairy isn't taking deliveries.");
  // Delivered from inside your own dairy (the milk goes over by cart), or in person at their public area for a bonus.
  // Private places never count: only the buyer's own members can be "in" those.
  const here = (await dairyInArea(env, b.pos)) || (await dairyAt(env, b.houseId));
  const inPerson = !!here && here.id === d.id && !!d.is_public;
  const home = await membership(env, me.id);
  if (!inPerson && !(home && inOwnDairy(me, home)))
    fail(400, d.is_public ? `Deliver from inside your own dairy, or in person at ${d.name}.` : "Deliver from inside your own dairy.");
  const bonus = 0;   // delivering in person pays the same (it used to add 10%)

  const day = today();
  const delivered = me.deliver_day === day ? me.deliver_oz : 0;
  const cap = deliverCap(b.level, me.version);
  if (delivered + o.oz > cap) fail(400, `At your farmer level you can deliver up to ${cap} oz a day to other dairies (${Math.max(0, Math.floor(cap - delivered))} left today).`);
  if ((await deliveriesToday(env, me.id, day)).length >= DELIVERIES_PER_DAY) fail(400, `You can make ${DELIVERIES_PER_DAY} deliveries a day.`);

  if (home) await checkMilkTo(env, home, "orders");
  if (!(await takeDaily(env, me, "deliver_day", "deliver_oz", o.oz, cap, day))) fail(400, "That's past your delivery limit for today.");
  if (!(await useCarriedOz(env, me.id, o.oz))) {
    await giveDaily(env, me, "deliver_day", "deliver_oz", o.oz, day);
    fail(400, "Fill jugs from your dairy's tank first: you can only deliver milk you've carried out.");
  }

  // Only one deliverer can win the order
  const won = await env.DB.prepare(
    "UPDATE orders SET status = 'filled', filled_by = ?, filled_at = ?, grade = ? WHERE id = ? AND status = 'open' RETURNING id")
    .bind(me.id, now(), grade, id).first();
  if (!won) {
    await env.DB.prepare("UPDATE carried SET oz = oz + ? WHERE install = ?").bind(o.oz, me.id).run();
    await giveDaily(env, me, "deliver_day", "deliver_oz", o.oz, day);
    fail(409, "Someone already filled that order.");
  }

  await env.DB.batch([
    env.DB.prepare("INSERT OR IGNORE INTO deliveries (install, day, target) VALUES (?, ?, ?)").bind(me.id, day, `order:${id}`),
    inboxStmt(env, me.id, "payout", o.coins + bonus, 0, 0,
      `${d.name} paid ${o.coins} coins for your ${o.oz} oz${bonus ? ` (+${bonus} for delivering in person)` : ""}.`),
    // The milk goes into the buying dairy's tank
    env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, 0, ?)
      ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(d.id, o.oz),
    inboxStmt(env, o.owner, "notice", 0, 0, 0, `A delivery filled your buy order: ${o.oz} oz of Grade ${gradeName(grade)} went into your dairy's tank.`),
    addXpStmt(env, d.id, o.oz * DELIVERY_XP_PER_OZ),
  ]);
  if (home && home.dairy_id !== d.id) await addXpStmt(env, home.dairy_id, o.oz * DELIVERER_XP_PER_OZ).run();
  return { ok: true, coins: o.coins + bonus, bonus, inPerson, oz: o.oz, dairy: d.name, left: Math.max(0, cap - delivered - o.oz) };
}

/**
 * A farmer (or owner) drops milk off at another dairy they're standing in: no order needed. The milk goes into that
 * dairy's tank, the Grand Creamery pays the farmer, and the farmer's own dairy fund gets 2 coins an oz. Capped a day
 * by farmer level (shared with buy orders).
 */
async function deliverHere(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem || !(mem.is_owner || hasRole(mem, "farmer"))) fail(403, "Only farmers and owners deliver milk.");
  await checkMilkTo(env, mem, "drops");
  const grade = int(b.grade, 0, GRADES - 1, "grade");
  const oz = Math.floor(Math.max(0, Math.min(MAX_ORDER_OZ, Number(b.oz) || 0)));
  if (oz < 1) fail(400, "Deliver at least 1 oz.");
  if (!me.at_dairy || me.last_seen < now() - ONLINE_WINDOW) fail(400, "Stand inside the dairy you're delivering to.");
  if (me.at_dairy === mem.dairy_id) fail(400, "That's your own dairy: deliver to another one.");
  const d = await env.DB.prepare("SELECT * FROM dairies WHERE id = ?").bind(me.at_dairy).first();
  if (!d) fail(400, "Stand inside the dairy you're delivering to.");
  const day = today();
  const delivered = me.deliver_day === day ? me.deliver_oz : 0;
  const cap = deliverCap(b.level, me.version);
  if (delivered + oz > cap) fail(400, `At your farmer level you can deliver up to ${cap} oz a day to other dairies (${Math.max(0, Math.floor(cap - delivered))} left today).`);
  const done = await deliveriesToday(env, me.id, day);
  if (done.includes(d.id)) fail(400, `You already delivered to ${d.name} today. Try another dairy, or come back after the daily reset.`);
  if (done.length >= DELIVERIES_PER_DAY) fail(400, `You can make ${DELIVERIES_PER_DAY} deliveries a day.`);
  if (!(await takeDaily(env, me, "deliver_day", "deliver_oz", oz, cap, day))) fail(400, "That's past your delivery limit for today.");
  if (!(await useCarriedOz(env, me.id, oz))) {
    await giveDaily(env, me, "deliver_day", "deliver_oz", oz, day);
    fail(400, "You don't have that much milk in your jugs (fill them from your dairy's tank).");
  }
  const needed = onNewRules(me.version) && !!(await needsMap(env, d.id))[d.id]?.milk;   // a dairy in need of milk: +50% (0.9.99.22+)
  const coins = Math.round(oz * GRADE_PRICE[grade] * DELIVER_PAY * (needed ? 1 + NEED_BONUS : 1));
  const fund = Math.round(oz * ORDER_FUND_PER_OZ);
  await env.DB.batch([
    env.DB.prepare("INSERT OR IGNORE INTO deliveries (install, day, target) VALUES (?, ?, ?)").bind(me.id, day, d.id),
    inboxStmt(env, me.id, "payout", coins, 0, 1, `The Grand Creamery paid you ${coins} coins for ${oz} oz delivered to ${d.name}${needed ? " (they needed milk: +50%)" : ""}.`),
    env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, 0, ?)
      ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(d.id, oz),
    inboxStmt(env, d.owner, "notice", 0, 0, 0, `${mem.name || "A farmer"} delivered ${oz} oz of milk into your dairy's tank.`),
    addXpStmt(env, d.id, oz * DELIVERY_XP_PER_OZ),
    env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?)
      ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(mem.dairy_id, fund, weekKey()),
    addXpStmt(env, mem.dairy_id, oz * DELIVERER_XP_PER_OZ),
  ]);
  return { ok: true, coins, fund, oz, needed, dairy: d.name, left: Math.max(0, cap - delivered - oz), cap, deliveriesLeft: DELIVERIES_PER_DAY - done.length - 1 };
}

/** What a farmer delivered to today: dairy ids for drop-offs, "order:<id>" for buy orders filled. */
async function deliveriesToday(env, install, day) {
  return (await env.DB.prepare("SELECT target FROM deliveries WHERE install = ? AND day = ?").bind(install, day).all()).results.map(r => r.target);
}

function gradeName(g) {
  return ["C", "B", "A", "S", "S+"][g] || "?";
}

// ---------------------------------------------------------------- inbox

async function inbox(env, me) {
  const rows = await env.DB.prepare("SELECT * FROM inbox WHERE install = ? AND claimed IS NULL ORDER BY id").bind(me.id).all();
  return { items: rows.results.map(itemOut) };
}

function itemOut(r) {
  return { id: r.id, kind: r.kind, coins: r.coins, oz: r.oz, grade: r.grade, note: r.note };
}

/** Marks everything waiting as claimed and returns it in the same step, so nothing is applied twice. */
async function claim(env, me) {
  const rows = await env.DB.prepare("UPDATE inbox SET claimed = ? WHERE install = ? AND claimed IS NULL RETURNING *")
    .bind(now(), me.id).all();
  return { items: rows.results.map(itemOut) };
}

// ---------------------------------------------------------------- cloud backup and restore
// Each install uploads its last good save every few minutes. On a new install (a rebuilt PC, a lost settings file) the
// player gets it back with their recovery code, or by proving they own the character on the Lodestone. Restoring also
// gives them back their old network identity, so their dairy, memberships and roles come back too.

const BACKUP_GAP = 120;              // seconds between stored uploads
const BACKUP_MAX = 200_000;          // characters
const PREV_AFTER = 20 * 3600;        // the latest backup becomes the "day before" one once it's this old
const RESTORE_CODE_LIFE = 3600;
const RESTORE_CHECK_GAP = 20;
const CODE_ABC = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

/** The parts of a save that never leave the player's PC: the network key and the developer phrase. */
function stripSave(text) {
  const s = safeParse(text);
  if (!s || typeof s !== "object" || Array.isArray(s)) fail(400, "That isn't a save.");
  delete s.NetKey;
  delete s.DevKey;
  const progress = ["Xp", "BullXp", "FarmerXp"].reduce((a, k) => a + Math.max(0, Math.floor(Number(s[k]) || 0)), 0);
  return { save: JSON.stringify(s), progress };
}

async function putBackup(env, me, request) {
  const b = await body(request);
  const text = String(b.save ?? "");
  if (!text || text.length > BACKUP_MAX) fail(400, "That save is too big.");
  const charHash = isHash(b.charHash) ? b.charHash : me.char_hash;
  if (!isHash(charHash)) fail(400, "Log in to a character first.");
  const t = now();
  const old = await env.DB.prepare("SELECT saved, save, prev_saved, progress FROM cloud_saves WHERE install = ?").bind(me.id).first();
  if (old && t - old.saved < BACKUP_GAP && !b.now) return { ok: true, saved: old.saved, skipped: true };
  const { save, progress } = stripSave(text);
  // XP only ever goes up: a save with less than the backup (one that was reset) never replaces it, so it can still be restored
  if (old && progress < old.progress) return { ok: true, saved: old.saved, kept: true };
  // Once a day the previous backup is kept as well, in case the newest one is somehow bad
  const keepPrev = old && t - (old.prev_saved || 0) >= PREV_AFTER;
  await env.DB.prepare(
    `INSERT INTO cloud_saves (install, char_hash, save, progress, saved) VALUES (?, ?, ?, ?, ?)
     ON CONFLICT(install) DO UPDATE SET char_hash = excluded.char_hash, save = excluded.save, progress = excluded.progress, saved = excluded.saved,
       prev_save = CASE WHEN ? THEN cloud_saves.save ELSE cloud_saves.prev_save END,
       prev_saved = CASE WHEN ? THEN cloud_saves.saved ELSE cloud_saves.prev_saved END`)
    .bind(me.id, charHash, save, progress, t, keepPrev ? 1 : 0, keepPrev ? 1 : 0).run();
  return { ok: true, saved: t };
}

/** This install's own backup (a recovery code signs in as the old install, then fetches this). */
async function getBackup(env, me) {
  const r = await env.DB.prepare("SELECT save, saved, prev_save, prev_saved FROM cloud_saves WHERE install = ?").bind(me.id).first();
  const mships = await env.DB.prepare("SELECT COUNT(*) AS n FROM memberships WHERE install = ?").bind(me.id).first();
  return { found: !!r, save: r?.save || "", saved: r?.saved || 0, prev: r?.prev_save || "", prevSaved: r?.prev_saved || 0, memberships: mships?.n || 0 };
}

/** The best other install that played this character: the most progress, then the most recent. */
async function restoreCandidate(env, me, charHash, world = "") {
  // A restore that checked a character's world (Lodestone, restore key): only saves and identities from that world.
  // The character id comes from a world id the plugin sends, so without this a same-named character on another world
  // could pass the check with their own world and claim this one's id and backup.
  const w = clean(world, 40);
  const withSave = await env.DB.prepare(
    `SELECT install, save, saved, prev_save, prev_saved, progress FROM cloud_saves WHERE char_hash = ? AND install != ?
     ${w ? "AND json_valid(save) AND json_extract(save, '$.CharWorld') = ? COLLATE NOCASE" : ""} ORDER BY progress DESC, saved DESC LIMIT 1`)
    .bind(...(w ? [charHash, me.id, w] : [charHash, me.id])).first();
  if (withSave) return withSave;
  // A checked world that doesn't match this character's backups: it's someone else's character
  if (w && await env.DB.prepare("SELECT 1 FROM cloud_saves WHERE char_hash = ? AND install != ? LIMIT 1").bind(charHash, me.id).first()) return null;
  // From before backups existed: no save to bring back, but the network identity (dairy, memberships) still can
  const old = await env.DB.prepare(
    `SELECT i.id AS install FROM installs i WHERE i.char_hash = ? AND i.id != ?
     AND EXISTS (SELECT 1 FROM memberships m WHERE m.install = i.id ${w ? "AND m.world_name = ? COLLATE NOCASE" : ""})
     ORDER BY i.last_seen DESC LIMIT 1`).bind(...(w ? [charHash, me.id, w] : [charHash, me.id])).first();
  return old ? { install: old.install, save: "", saved: 0, prev_save: "", prev_saved: 0, progress: 0 } : null;
}

/** For a new save: has this character played on another install? (So the plugin can offer to restore.) */
async function restoreAvailable(env, me) {
  if (!isHash(me.char_hash)) return { available: false };
  const c = await restoreCandidate(env, me, me.char_hash);
  return { available: !!c, saved: c?.saved || 0, hasSave: !!c?.save };
}

const restoreWho = (name, world) => `${clean(name, 40).toLowerCase()}@${clean(world, 40).toLowerCase()}`;

function newRestoreCode() {
  const r = crypto.getRandomValues(new Uint8Array(8));
  return "MILK-" + [...r].map(b => CODE_ABC[b % CODE_ABC.length]).join("");
}

async function makeRestoreCode(env, name, world, owner) {
  if (!/^[A-Za-z'\-]{2,15} [A-Za-z'\-]{2,15}$/.test(clean(name, 40))) fail(400, "That doesn't look like a character name (first and last name).");
  if (!/^[A-Za-z]{3,20}$/.test(clean(world, 40))) fail(400, "That doesn't look like a world name.");
  const who = restoreWho(name, world), t = now();
  await env.DB.prepare("DELETE FROM restore_codes WHERE expires < ?").bind(t).run();
  // Asking again within a few minutes gives the same code, so a code already in the profile keeps working
  const old = await env.DB.prepare("SELECT code, expires FROM restore_codes WHERE owner = ? AND who = ?").bind(owner, who).first();
  if (old && old.expires > t + RESTORE_CODE_LIFE - 600) return { code: old.code, expires: old.expires };
  const code = newRestoreCode();
  await env.DB.batch([
    env.DB.prepare("DELETE FROM restore_codes WHERE owner = ? AND who = ?").bind(owner, who),
    env.DB.prepare("INSERT INTO restore_codes (code, who, name, world, owner, created, expires) VALUES (?, ?, ?, ?, ?, ?, ?)")
      .bind(code, who, clean(name, 40), clean(world, 40), owner, t, t + RESTORE_CODE_LIFE),
  ]);
  return { code, expires: t + RESTORE_CODE_LIFE };
}

async function restoreStart(env, me, request) {
  const b = await body(request);
  return await makeRestoreCode(env, b.name, b.world, me.id);
}

function botOnly(env, request) {
  const key = request.headers.get("X-Bot-Key") || "";
  if (!env.BOT_KEY || key.length < 20 || key !== env.BOT_KEY) fail(401, "Not the bot.");
}

async function botRestoreStart(env, request) {
  botOnly(env, request);
  const b = await body(request);
  const user = clean(b.discordUser, 24);
  if (!/^\d{5,24}$/.test(user)) fail(400, "Missing the Discord user.");
  return await makeRestoreCode(env, b.name, b.world, `discord:${user}`);
}

const decodeHtml = s => s.replace(/&#(\d+);/g, (_, n) => String.fromCharCode(Number(n))).replace(/&#x([0-9a-f]+);/gi, (_, n) => String.fromCharCode(parseInt(n, 16)))
  .replace(/&apos;/g, "'").replace(/&quot;/g, '"').replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&amp;/g, "&");

/** Is this code in the character's Lodestone profile? Searches the character by name and world, then reads the profile. */
async function lodestoneHasCode(env, name, world, code) {
  const get = env.LODESTONE_FETCH || (async u => {
    const r = await fetch(u, { headers: { "user-agent": "EorzeaMilkers-Restore/1.0", "accept-language": "en" } });
    return r.ok ? await r.text() : "";
  });
  const base = "https://na.finalfantasyxiv.com/lodestone/character/";
  const search = await get(`${base}?q=${encodeURIComponent(name)}&worldname=${encodeURIComponent(world)}`);
  if (!search) return { ok: false, why: "The Lodestone didn't answer. Try again in a minute." };
  const want = name.toLowerCase();
  const ids = [];
  for (const m of search.matchAll(/\/lodestone\/character\/(\d+)\//g)) {
    const near = decodeHtml(search.slice(m.index, m.index + 1500)).toLowerCase();
    if (near.includes(`>${want}<`) && !ids.includes(m[1])) ids.push(m[1]);
    if (ids.length >= 3) break;
  }
  if (ids.length === 0) return { ok: false, why: `The Lodestone has no ${name} on ${world}.` };
  for (const id of ids) {
    const page = await get(`${base}${id}/`);
    if (page && page.toUpperCase().includes(code)) return { ok: true, id };
  }
  return { ok: false, why: `${code} isn't in ${name}'s Lodestone profile yet. Put it in Character Profile and save, then try again (the Lodestone can take a minute).` };
}

/**
 * The player put the code in their Lodestone profile: bring back their old install. This install takes over the old
 * one's network identity (the old id now answers to this install's key) and gets its last backup.
 */
async function restoreCheck(env, me, request) {
  const b = await body(request);
  const name = clean(b.name, 40), world = clean(b.world, 40), code = clean(b.code, 20).toUpperCase();
  const worldId = Math.floor(Number(b.worldId) || 0);
  if (!name || !world || worldId <= 0) fail(400, "Log in to the character you want back first.");
  const who = restoreWho(name, world), t = now();
  const row = await env.DB.prepare("SELECT * FROM restore_codes WHERE code = ?").bind(code).first();
  if (!row || row.expires < t) fail(404, "That code ran out or was never made. Get a new one.");
  // A code made in the plugin only works on the install that made it (Discord's are checked in Discord)
  if (row.who !== who || row.owner !== me.id) fail(400, "That isn't a code for this character. Check it, or get a new one.");
  if (t - row.checked < RESTORE_CHECK_GAP) fail(429, `Wait ${RESTORE_CHECK_GAP - (t - row.checked)} seconds before checking again.`);
  await env.DB.prepare("UPDATE restore_codes SET checked = ? WHERE code = ?").bind(t, code).run();

  const charHash = await sha256(`${name.toLowerCase()}@${worldId}`);
  const cand = await restoreCandidate(env, me, charHash, world);
  if (!cand) return { ok: false, why: await nothingToRestore(env, me, name, charHash) };

  const lode = await lodestoneHasCode(env, name, world, code);
  if (!lode.ok) return { ok: false, why: lode.why };
  return await takeOver(env, me, cand, [env.DB.prepare("DELETE FROM restore_codes WHERE who = ?").bind(who)]);
}

/** This install takes over the old one's network identity (the old id now answers to this install's key) and gets its backup. */
async function takeOver(env, me, cand, more = []) {
  await env.DB.batch([
    env.DB.prepare("UPDATE installs SET key_hash = ? WHERE id = ?").bind(me.key_hash, cand.install),
    // The new install's own empty backup isn't wanted any more
    env.DB.prepare("DELETE FROM cloud_saves WHERE install = ?").bind(me.id),
    ...more,
  ]);
  return { ok: true, netId: cand.install, save: cand.save || "", saved: cand.saved || 0, prev: cand.prev_save || "", prevSaved: cand.prev_saved || 0 };
}

/** Why a restore found nothing: usually this install already is that character's (nothing was lost). */
async function nothingToRestore(env, me, name, hash) {
  const mine = await env.DB.prepare("SELECT 1 FROM cloud_saves WHERE install = ? AND char_hash = ?").bind(me.id, hash).first();
  const member = await env.DB.prepare("SELECT 1 FROM memberships WHERE install = ? LIMIT 1").bind(me.id).first();
  return mine || member
    ? `You're already signed in as ${name}: this install has the backup and the dairy, so there's nothing to restore.`
    : `There's no backup or dairy for ${name} on another install.`;
}

const RESTORE_KEY_LIFE = 24 * 3600;

function newRestoreKey() {
  const r = crypto.getRandomValues(new Uint8Array(20));
  const s = [...r].map(b => CODE_ABC[b % CODE_ABC.length]).join("");
  return `MILKR-${s.slice(0, 5)}-${s.slice(5, 10)}-${s.slice(10, 15)}-${s.slice(15, 20)}`;
}

const normKey = k => clean(k, 60).toUpperCase().replace(/[^A-Z0-9]/g, "");

/**
 * The Discord walkthrough: the player put their code in their Lodestone profile and pressed Verify. If it's there,
 * they get a restore key (shown only to them) to paste into the plugin on the new install.
 */
async function botRestoreVerify(env, request) {
  botOnly(env, request);
  const b = await body(request);
  const user = clean(b.discordUser, 24), code = clean(b.code, 20).toUpperCase(), t = now();
  const row = await env.DB.prepare("SELECT * FROM restore_codes WHERE code = ?").bind(code).first();
  if (!row || row.expires < t || row.owner !== `discord:${user}`) return { ok: false, why: "That code ran out. Start again for a new one." };
  if (t - row.checked < RESTORE_CHECK_GAP) return { ok: false, why: `Give it ${RESTORE_CHECK_GAP - (t - row.checked)} more seconds, then press Verify again.` };
  await env.DB.prepare("UPDATE restore_codes SET checked = ? WHERE code = ?").bind(t, code).run();
  const lode = await lodestoneHasCode(env, row.name, row.world, code);
  if (!lode.ok) return { ok: false, why: lode.why };

  const key = newRestoreKey();
  await env.DB.batch([
    env.DB.prepare("DELETE FROM restore_keys WHERE expires < ? OR (who = ? AND used = 0)").bind(t, row.who),
    env.DB.prepare("INSERT INTO restore_keys (key_hash, who, lodestone, discord, created, expires) VALUES (?, ?, ?, ?, ?, ?)")
      .bind(await sha256(normKey(key)), row.who, lode.id, user, t, t + RESTORE_KEY_LIFE),
    env.DB.prepare("DELETE FROM restore_codes WHERE code = ?").bind(code),
  ]);
  return { ok: true, key, expires: t + RESTORE_KEY_LIFE, name: row.name, world: row.world, lodestone: lode.id };
}

/** A new recovery code: this install's key changes, so the old code (and the old key) stop working. */
async function rekey(env, me, request) {
  const b = await body(request);
  const key = String(b.newKey || "");
  if (!/^[0-9a-f]{64}$/.test(key)) fail(400, "That isn't a key.");
  await env.DB.prepare("UPDATE installs SET key_hash = ? WHERE id = ?").bind(await sha256(key), me.id).run();
  return { ok: true };
}

/** The plugin on the new install pastes the restore key from Discord while logged in as that character. */
async function restoreRedeem(env, me, request) {
  const b = await body(request);
  const name = clean(b.name, 40), world = clean(b.world, 40), worldId = Math.floor(Number(b.worldId) || 0), t = now();
  if (!name || !world || worldId <= 0) fail(400, "Log in to the character you want back first.");
  const row = await env.DB.prepare("SELECT * FROM restore_keys WHERE key_hash = ?").bind(await sha256(normKey(b.key))).first();
  if (!row || row.used || row.expires < t) fail(404, "That restore key isn't valid any more. Get a new one in the Discord.");
  if (row.who !== restoreWho(name, world)) fail(400, "That restore key is for a different character. Log in as the character you verified.");
  const hash = await sha256(`${name.toLowerCase()}@${worldId}`);
  const cand = await restoreCandidate(env, me, hash, world);
  if (!cand) return { ok: false, why: await nothingToRestore(env, me, name, hash) };
  return await takeOver(env, me, cand, [env.DB.prepare("UPDATE restore_keys SET used = ? WHERE key_hash = ?").bind(t, row.key_hash)]);
}

// ---------------------------------------------------------------- breeding stalls and the seed market
// A breeding stall is one of the dairy's stalls switched from milking to breeding. A cow sits in it for 5 minutes and
// is bred (the same bred bonus as a Corruption scene, no pregnancy), using 3 oz from the dairy's seed tank. So a dairy
// needs seed: a bull of its own, or seed bought from other dairies, who sell their spare from their seed tank.

const BREED_STALL_OZ = 3;
const BREED_STALL_MAX_LOADED = 5;
const BREED_STALL_GAP = 20 * 60;     // the usual wait between breedings
const SEED_PRICE_MIN = 10, SEED_PRICE_MAX = 2000;
const SEED_SALE_MAX_OZ = 500;
const SEED_SALES_PER_DAIRY = 3;

async function seedTank(env, dairyId) {
  return (await env.DB.prepare("SELECT oz FROM dairy_tank WHERE dairy_id = ? AND grade = ?").bind(dairyId, SEED_TANK_GRADE).first())?.oz || 0;
}

async function addSeed(env, dairyId, oz) {
  await env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, ?, ?)
      ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(dairyId, SEED_TANK_GRADE, oz).run();
}

async function takeSeed(env, dairyId, oz) {
  return !!(await env.DB.prepare("UPDATE dairy_tank SET oz = MAX(0, oz - ?) WHERE dairy_id = ? AND grade = ? AND oz >= ? - 0.05 RETURNING oz")
    .bind(oz, dairyId, SEED_TANK_GRADE, oz).first());
}

/** The owner switches a stall between milking and breeding. */
async function setBreedingStall(env, me, id, request) {
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const s = await env.DB.prepare("SELECT id FROM stalls WHERE id = ? AND dairy_id = ?").bind(id, d.id).first();
  if (!s) fail(404, "That stall isn't in your dairy.");
  if (b.on) await env.DB.prepare("INSERT OR IGNORE INTO breed_stalls (stall_id, dairy_id) VALUES (?, ?)").bind(id, d.id).run();
  else {
    // Back to milking: its loaded seed goes back into the tank
    const r = await env.DB.prepare("DELETE FROM breed_stalls WHERE stall_id = ? RETURNING loaded").bind(id).first();
    // (at what a breeding costs to load now, so unloading never gives back more than loading took)
    if (r?.loaded > 0) await addSeed(env, d.id, r.loaded * await breedOzOf(env, d.id));
  }
  return { ok: true, breed: !!b.on };
}

/** A farmer or the owner, in the dairy, loads one breeding (3 oz from the seed tank) into a breeding stall. */
async function loadBreedingStall(env, me, id) {
  const st = await env.DB.prepare("SELECT b.dairy_id, b.loaded FROM breed_stalls b WHERE b.stall_id = ?").bind(id).first();
  if (!st) fail(404, "That isn't a breeding stall.");
  const mem = await membership(env, me.id);
  if (!mem || mem.dairy_id !== st.dairy_id) fail(403, "That stall isn't in your dairy.");
  if (!mem.is_owner && !hasRole(mem, "farmer")) fail(403, "Farmers and the owner load breeding stalls.");
  if (!inOwnDairy(me, mem)) fail(400, "Be in the dairy to load its breeding stall.");
  if (st.loaded >= BREED_STALL_MAX_LOADED) fail(400, `It's full: ${BREED_STALL_MAX_LOADED} breedings loaded.`);
  const loadOz = await breedOzOf(env, st.dairy_id);
  await checkSeedTake(env, mem, loadOz);
  if (!(await takeSeed(env, st.dairy_id, loadOz)))
    fail(400, `The seed tank needs ${loadOz} oz to load a breeding. It needs a bull, or seed bought from another dairy.`);
  await logTake(env, mem, 0, loadOz);
  const r = await env.DB.prepare("UPDATE breed_stalls SET loaded = loaded + 1 WHERE stall_id = ? RETURNING loaded").bind(id).first();
  return { ok: true, loaded: r.loaded, tank: Math.round((await seedTank(env, st.dairy_id)) * 100) / 100 };
}

/** The owner empties a breeding stall: its loaded seed goes back into the tank. */
async function unloadBreedingStall(env, me, id) {
  const d = await ownedDairy(env, me);
  const st = await env.DB.prepare("SELECT loaded FROM breed_stalls WHERE stall_id = ? AND dairy_id = ?").bind(id, d.id).first();
  if (!st) fail(404, "That isn't one of your breeding stalls.");
  const n = st.loaded || 0;
  // Only what's still loaded (a cow may have just used one)
  const r = n > 0 ? await env.DB.prepare("UPDATE breed_stalls SET loaded = loaded - ? WHERE stall_id = ? AND loaded >= ? RETURNING loaded").bind(n, id, n).first() : null;
  // Back at what a breeding costs to load now (2 oz with Fertile culture): unloading never makes seed
  const back = r ? n * await breedOzOf(env, d.id) : 0;
  if (back > 0) await addSeed(env, d.id, back);
  return { ok: true, returned: back, tank: Math.round((await seedTank(env, d.id)) * 100) / 100 };
}

/**
 * A cow sat in a breeding stall for 5 minutes (her plugin times it). She must be in that dairy right now (a member at
 * home, or a guest of a public dairy), and not bred in the last 20 minutes; the dairy's seed tank pays 3 oz.
 */
async function breedAtStall(env, me, id) {
  const st = await env.DB.prepare("SELECT s.dairy_id, s.name FROM stalls s JOIN breed_stalls b ON b.stall_id = s.id WHERE s.id = ?").bind(id).first();
  if (!st) fail(404, "That isn't a breeding stall.");
  const mem = await membership(env, me.id);
  const home = mem && mem.dairy_id === st.dairy_id;
  if (home) {
    if (!inOwnDairy(me, mem)) fail(400, "Be in the dairy to use its breeding stall.");
    if (!hasRole(mem, "cow")) fail(403, "Breeding stalls are for cows.");
  } else {
    const g = await guestDairyOf(env, me, mem);
    if (!g || g.id !== st.dairy_id) fail(400, "Be in the dairy to use its breeding stall.");
  }

  const t = now();
  const last = await env.DB.prepare("SELECT last FROM breed_stall_uses WHERE install = ?").bind(me.id).first();
  if (last && t - last.last < BREED_STALL_GAP) fail(429, `You were bred less than 20 minutes ago. Try again in ${Math.ceil((BREED_STALL_GAP - (t - last.last)) / 60)} min.`);
  const used = await env.DB.prepare("UPDATE breed_stalls SET loaded = loaded - 1 WHERE stall_id = ? AND loaded > 0 RETURNING loaded").bind(id).first();
  if (!used) fail(400, "This stall has no breedings loaded. Ask a farmer or the owner to load it.");
  await env.DB.prepare("INSERT INTO breed_stall_uses (install, last) VALUES (?, ?) ON CONFLICT(install) DO UPDATE SET last = excluded.last").bind(me.id, t).run();
  // Whose seed it was: the dairy's top seed maker
  const top = await env.DB.prepare("SELECT name FROM tank_contrib WHERE dairy_id = ? AND install LIKE 'seed:%' ORDER BY oz DESC LIMIT 1").bind(st.dairy_id).first();
  return { ok: true, oz: BREED_STALL_OZ, loaded: used.loaded, bull: top?.name || "" };
}

/** Seed for sale from other dairies, and this dairy's own listings and seed tank. */
async function seedMarket(env, me) {
  const mem = await membership(env, me.id);
  const mine = mem?.dairy_id || "";
  const rows = (await env.DB.prepare(
    `SELECT s.id, s.dairy_id, s.oz, s.sold, s.price, s.created, d.name AS dairy FROM seed_sales s JOIN dairies d ON d.id = s.dairy_id
     WHERE s.status = 'open' AND s.oz > 0.05 ORDER BY s.price ASC, s.created ASC LIMIT 60`).all()).results;
  const own = mine ? (await env.DB.prepare("SELECT id, oz, sold, price, created FROM seed_sales WHERE dairy_id = ? AND status = 'open' ORDER BY created").bind(mine).all()).results : [];
  const fund = mine ? (await env.DB.prepare("SELECT fund FROM dairy_progress WHERE dairy_id = ?").bind(mine).first())?.fund || 0 : 0;
  return {
    sales: rows.filter(r => r.dairy_id !== mine).map(r => ({ id: r.id, dairy: r.dairy, oz: Math.round(r.oz * 100) / 100, price: r.price })),
    mine: own.map(r => ({ id: r.id, oz: Math.round(r.oz * 100) / 100, sold: Math.round(r.sold * 100) / 100, price: r.price })),
    tank: mine ? Math.round((await seedTank(env, mine)) * 100) / 100 : 0,
    fund,
    isOwner: !!mem?.is_owner,
  };
}

/** The owner puts spare seed from the seed tank up for sale. */
async function sellSeed(env, me, request) {
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const oz = int(b.oz, 1, SEED_SALE_MAX_OZ, "oz");
  const price = int(b.price, SEED_PRICE_MIN, SEED_PRICE_MAX, "price");
  const open = (await env.DB.prepare("SELECT COUNT(*) AS n FROM seed_sales WHERE dairy_id = ? AND status = 'open'").bind(d.id).first())?.n || 0;
  if (open >= SEED_SALES_PER_DAIRY) fail(400, `You can have ${SEED_SALES_PER_DAIRY} seed listings at a time. Take one down first.`);
  if (!(await takeSeed(env, d.id, oz))) fail(400, `Your seed tank doesn't have ${oz} oz.`);
  const r = await env.DB.prepare("INSERT INTO seed_sales (dairy_id, oz, price, created) VALUES (?, ?, ?, ?) RETURNING id").bind(d.id, oz, price, now()).first();
  return { ok: true, id: r.id };
}

/** The owner takes a listing down: what hasn't sold goes back into the seed tank. */
async function closeSeedSale(env, me, id) {
  const d = await ownedDairy(env, me);
  const r = await env.DB.prepare("UPDATE seed_sales SET status = 'closed' WHERE id = ? AND dairy_id = ? AND status = 'open' RETURNING oz").bind(id, d.id).first();
  if (!r) fail(404, "That listing is already gone.");
  if (r.oz > 0) await addSeed(env, d.id, r.oz);
  return { ok: true, returned: Math.round(r.oz * 100) / 100 };
}

/** An owner buys seed from another dairy's listing, paying from the dairy fund into theirs; it goes into the seed tank. */
async function buySeed(env, me, id, request) {
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const oz = int(b.oz, 1, SEED_SALE_MAX_OZ, "oz");
  const sale = await env.DB.prepare("SELECT * FROM seed_sales WHERE id = ? AND status = 'open'").bind(id).first();
  if (!sale) fail(404, "That seed has sold or was taken down.");
  if (sale.dairy_id === d.id) fail(400, "That's your own seed.");
  if (sale.oz < oz - 0.05) fail(400, `Only ${Math.floor(sale.oz)} oz is left.`);
  const cost = oz * sale.price;
  if (!(await spendFund(env, d.id, cost))) fail(400, `That costs ${cost} coins from the dairy fund.`);
  const took = await env.DB.prepare("UPDATE seed_sales SET oz = MAX(0, oz - ?), sold = sold + ?, status = CASE WHEN oz - ? <= 0.05 THEN 'closed' ELSE status END WHERE id = ? AND status = 'open' AND oz >= ? - 0.05 RETURNING oz")
    .bind(oz, oz, oz, id, oz).first();
  if (!took) {
    await env.DB.prepare("UPDATE dairy_progress SET fund = fund + ? WHERE dairy_id = ?").bind(cost, d.id).run();
    fail(409, "Someone bought that first. Refresh and try again.");
  }
  await addSeed(env, d.id, oz);
  const seller = await env.DB.prepare("SELECT owner FROM dairies WHERE id = ?").bind(sale.dairy_id).first();
  const stmts = [env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?)
      ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(sale.dairy_id, cost, weekKey())];
  if (seller?.owner) stmts.push(inboxStmt(env, seller.owner, "notice", 0, 0, 0, `${d.name} bought ${oz} oz of your seed: +${cost} coins to your dairy fund.`));
  await env.DB.batch(stmts);
  return { ok: true, oz, cost, tank: Math.round((await seedTank(env, d.id)) * 100) / 100 };
}

// ---------------------------------------------------------------- dev server: test bots

// Only when the worker's BOTS variable is "on" (the dev server's wrangler.dev.toml). Never on the live server.
const BOTS = [
  { kind: "cow", name: "Daisy Bot", role: "cow" },
  { kind: "farmer", name: "Hank Bot", role: "farmer" },
  { kind: "bull", name: "Brutus Bot", role: "bull" },
];
const BOT_MILK_CAP = 40, BOT_SEED_CAP = 4;
const BOT_MILK_PER_MIN = 0.35;   // a busy cow at a good level, so testing doesn't take all day
const BOT_DONATE_PER_HOUR = { cow: 60, bull: 60, farmer: 150 };

/** Statements for milk (or seed) a bot puts into the dairy's tank: the tank, its pumpers list, and the dairy's xp. */
function botPumpStmts(env, dairyId, bot, name, oz, seed) {
  return [
    env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, ?, ?) ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`)
      .bind(dairyId, seed ? SEED_TANK_GRADE : 0, oz),
    env.DB.prepare(`INSERT INTO tank_contrib (dairy_id, install, name, oz) VALUES (?, ?, ?, ?) ON CONFLICT(dairy_id, install) DO UPDATE SET oz = oz + excluded.oz`)
      .bind(dairyId, (seed ? "seed:" : "") + bot.install, name, oz),
    addXpStmt(env, dairyId, Math.round(seed ? oz * 10 : oz)),
  ];
}

const isBot = async (env, install) => !!(await env.DB.prepare("SELECT 1 FROM dev_bots WHERE install = ?").bind(install).first());

/** The owner adds (on: true) or removes (on: false) the test bots in their dairy. */
async function setBots(env, me, request) {
  if (env.BOTS !== "on") fail(404, "Not found.");
  const b = await body(request);
  const d = await ownedDairy(env, me);
  const have = (await env.DB.prepare("SELECT install FROM dev_bots WHERE dairy_id = ?").bind(d.id).all()).results.map(r => r.install);
  const stmts = [];
  for (const id of have) {
    stmts.push(env.DB.prepare("DELETE FROM memberships WHERE install = ?").bind(id));
    stmts.push(env.DB.prepare("DELETE FROM installs WHERE id = ?").bind(id));
    stmts.push(env.DB.prepare("DELETE FROM inbox WHERE install = ?").bind(id));
    stmts.push(env.DB.prepare("DELETE FROM dev_bots WHERE install = ?").bind(id));
  }
  if (stmts.length) await env.DB.batch(stmts);
  if (b.on !== true) return { ok: true, bots: 0 };
  const t = now();
  for (const bot of BOTS) {
    const id = (randomId() + randomId()).slice(0, 32);   // the same shape as a plugin's install id
    const state = { milk: bot.kind === "cow" ? 10 : 0, seed: bot.kind === "bull" ? 1 : 0, fed: 30, water: 60, comfy: 60, happy: 30, fedBonus: 0.04, grade: 0, quality: 0, level: 1 };
    await env.DB.batch([
      env.DB.prepare("INSERT INTO installs (id, key_hash, created, last_seen, at_dairy, version) VALUES (?, ?, ?, ?, ?, 'bot')").bind(id, randomId(), t, t, d.id),
      env.DB.prepare("INSERT INTO memberships (install, dairy_id, role, name, world_name, status, joined) VALUES (?, ?, ?, ?, 'Bot', '', ?)").bind(id, d.id, bot.role, bot.name, t),
      env.DB.prepare("INSERT INTO dev_bots (install, dairy_id, kind, state, last) VALUES (?, ?, ?, ?, ?)").bind(id, d.id, bot.kind, JSON.stringify(state), t),
    ]);
  }
  await tickBots(env, d.id);
  return { ok: true, bots: BOTS.length };
}

// A public dairy run by a bot owner, for testing visiting as a guest (dev server only). One per tester.
const TEST_DAIRY_BOTS = [
  { kind: "cow", name: "Bessie Bot", role: "cow" },
  { kind: "farmer", name: "Clyde Bot", role: "farmer" },
];

/** The bot owner (install id) and dairy of the test dairy this tester made, if any. */
async function testDairyOf(env, me) {
  return await env.DB.prepare("SELECT install, dairy_id FROM dev_bots WHERE kind = 'owner' AND json_extract(state, '$.by') = ?").bind(me.id).first();
}

async function newBotInstall(env, t, dairyId, kind, role, name, state) {
  const id = (randomId() + randomId()).slice(0, 32);
  await env.DB.batch([
    env.DB.prepare("INSERT INTO installs (id, key_hash, created, last_seen, at_dairy, version) VALUES (?, ?, ?, ?, ?, 'bot')").bind(id, randomId(), t, t, dairyId),
    env.DB.prepare("INSERT INTO dev_bots (install, dairy_id, kind, state, last) VALUES (?, ?, ?, ?, ?)").bind(id, dairyId || "", kind, JSON.stringify(state), t),
  ]);
  if (dairyId) await env.DB.prepare("INSERT INTO memberships (install, dairy_id, role, name, world_name, status, joined) VALUES (?, ?, ?, ?, 'Bot', '', ?)")
    .bind(id, dairyId, role, name, t).run();
  return id;
}

async function removeTestDairy(env, me) {
  const td = await testDairyOf(env, me);
  if (!td) return;
  const bots = (await env.DB.prepare("SELECT install FROM dev_bots WHERE dairy_id = ? AND kind != 'owner'").bind(td.dairy_id).all()).results.map(r => r.install);
  if (td.dairy_id) await deleteDairy(env, { id: td.install });
  const stmts = [];
  for (const id of [...bots, td.install]) {
    stmts.push(env.DB.prepare("DELETE FROM memberships WHERE install = ?").bind(id));
    stmts.push(env.DB.prepare("DELETE FROM installs WHERE id = ?").bind(id));
    stmts.push(env.DB.prepare("DELETE FROM inbox WHERE install = ?").bind(id));
    stmts.push(env.DB.prepare("DELETE FROM dev_bots WHERE install = ?").bind(id));
  }
  await env.DB.batch(stmts);
}

/**
 * Dev server: makes (on: true, with an area box centered where you stand) or removes a public test dairy run by a
 * bot owner, with Bessie (a cow) and Clyde (a farmer) in it. You're not a member, so walking in makes you a guest.
 */
async function setTestDairy(env, me, request) {
  if (env.BOTS !== "on") fail(404, "Not found.");
  const b = await body(request);
  if (b.on !== true) { await removeTestDairy(env, me); return { ok: true }; }
  const area = readArea(b.area);
  if (!area) fail(400, "Stand where the test dairy should go.");
  if (isIsland(area.territory)) fail(400, "Test dairies can't go on an island: visitors can't tell whose island it is.");
  const t = now();
  const makeReq = () => new Request("https://dev/v1/dairy", { method: "PUT", body: JSON.stringify({
    name: "Test Pasture (dev)", description: "A bot-run public dairy for testing visits.", isPublic: true, showOwner: true,
    ownerName: "Test Bot", worldName: clean(b.worldName, 30), dcName: clean(b.dcName, 30), namesFor: area.world, roles: [],
    area: b.area, outdoorWard: b.outdoorWard, outdoorPlot: b.outdoorPlot, districtKind: b.districtKind }) });
  // Already have one: move it (the old one stays if the new spot is taken). Its old stalls are left behind, so they go.
  const had = await testDairyOf(env, me);
  if (had?.dairy_id) {
    await putDairy(env, { id: had.install }, makeReq());
    await env.DB.prepare("DELETE FROM stalls WHERE dairy_id = ?").bind(had.dairy_id).run();
    await tickBots(env, had.dairy_id);
    return { ok: true, id: had.dairy_id, moved: true };
  }
  await removeTestDairy(env, me);
  const ownerId = await newBotInstall(env, t, null, "owner", "none", "Test Bot", { by: me.id });
  const req = makeReq();
  let id;
  try {
    ({ id } = await putDairy(env, { id: ownerId }, req));
  } catch (e) {
    await env.DB.batch([env.DB.prepare("DELETE FROM installs WHERE id = ?").bind(ownerId), env.DB.prepare("DELETE FROM dev_bots WHERE install = ?").bind(ownerId)]);
    throw e;
  }
  await env.DB.batch([
    env.DB.prepare("UPDATE dev_bots SET dairy_id = ? WHERE install = ?").bind(id, ownerId),
    env.DB.prepare("UPDATE installs SET at_dairy = ? WHERE id = ?").bind(id, ownerId),
    // A little fund and level so its stalls and shop look like a real dairy's
    env.DB.prepare("INSERT INTO dairy_progress (dairy_id, xp, fund) VALUES (?, ?, ?) ON CONFLICT(dairy_id) DO UPDATE SET xp = excluded.xp, fund = excluded.fund")
      .bind(id, xpToReach(5), 5000),
  ]);
  for (const bot of TEST_DAIRY_BOTS) {
    const state = { milk: bot.kind === "cow" ? 10 : 0, seed: 0, fed: 30, water: 60, comfy: 60, happy: 30, fedBonus: 0.04, grade: 0, quality: 0, level: 1 };
    await newBotInstall(env, t, id, bot.kind, bot.role, bot.name, state);
  }
  await tickBots(env, id);
  return { ok: true, id };
}

/** Dev server: adds a stall to your test dairy where you're sitting (free, up to the stall cap). */
async function addTestStall(env, me, request) {
  if (env.BOTS !== "on") fail(404, "Not found.");
  const b = await body(request);
  const td = await testDairyOf(env, me);
  if (!td?.dairy_id) fail(400, "Make a test dairy first.");
  const count = await env.DB.prepare("SELECT COUNT(*) AS n FROM stalls WHERE dairy_id = ?").bind(td.dairy_id).first();
  if (count.n >= STALL_CAP) fail(400, `A dairy can have up to ${STALL_CAP} stalls.`);
  await env.DB.prepare("INSERT INTO stalls (id, dairy_id, name, x, y, z, tier, created) VALUES (?, ?, ?, ?, ?, ?, ?, ?)")
    .bind(randomId(), td.dairy_id, `Test stall ${count.n + 1}`, num(b.x, "x"), num(b.y, "y"), num(b.z, "z"), Math.max(1, Math.min(4, Math.floor(Number(b.tier) || 2))), now()).run();
  return { ok: true, stalls: count.n + 1 };
}

/** Moves the dairy's bots forward to now: milk and seed fill, needs drain, and they do their role's things. */
async function tickBots(env, dairyId) {
  const bots = (await env.DB.prepare("SELECT * FROM dev_bots WHERE dairy_id = ? AND kind != 'owner'").bind(dairyId).all()).results;
  if (!bots.length) return;
  const t = now();
  // Each bot's name (Daisy, Bessie, Hank, Clyde...)
  const names = {};
  for (const r of (await env.DB.prepare("SELECT install, name FROM memberships WHERE dairy_id = ?").bind(dairyId).all()).results) names[r.install] = r.name;
  const nameOf = (bot) => names[bot.install] || (bot.kind === "cow" ? "Daisy Bot" : bot.kind === "bull" ? "Brutus Bot" : "Hank Bot");
  // Real players the bot farmer looks after: this dairy's cows and bulls who are in ANY dairy right now (so the tester
  // gets cared for while visiting), and players visiting this one. Their status comes from whichever membership has it.
  const herdRows = (await env.DB.prepare(`SELECT m.install, m.name, m.role, m.status, m.dairy_id FROM memberships m JOIN installs i ON i.id = m.install
      WHERE i.version != 'bot' AND i.last_seen >= ? AND i.at_dairy IS NOT NULL
        AND (m.install IN (SELECT install FROM memberships WHERE dairy_id = ?) OR i.at_dairy = ?)`).bind(t - ONLINE_WINDOW, dairyId, dairyId).all()).results;
  const herdBy = new Map();
  for (const r of herdRows) {
    if (!(hasRole(r, "cow") || hasRole(r, "bull"))) continue;
    const had = herdBy.get(r.install);
    if (!had || (r.status && !had.status) || r.dairy_id === dairyId) herdBy.set(r.install, r);
  }
  const herd = [...herdBy.values()];
  const bin = await feedBinOf(env, dairyId);
  const stmts = [];
  const log = [];   // what the bots did this time, for the players' chat
  for (const bot of bots) {
    const st = safeParse(bot.state) || {};
    const mins = Math.min(120, Math.max(0, (t - bot.last) / 60));
    if (mins < 0.25 && st.shown) continue;   // nothing to move on yet (but a new bot shows up right away)
    st.shown = true;
    // What farmers did to it since last time (grooms, feeding)
    const inbox = (await env.DB.prepare("SELECT * FROM inbox WHERE install = ? AND claimed IS NULL").bind(bot.install).all()).results;
    for (const i of inbox) {
      // 0.9.99: each care gives its bonus for 20 minutes, like it does for players
      if (i.kind === "groom") { st.happy = Math.max(st.happy || 0, 20); st.comfy = Math.max(st.comfy || 0, 20); }
      if (i.kind === "fed") st.happy = Math.max(st.happy || 0, 20);
      if (i.kind === "watered") st.water = Math.max(st.water || 0, 20);
      if (i.kind === "binfed") { st.fed = Math.max(st.fed || 0, 20); st.fedBonus = [0.08, 0.12, 0.15, 0.20, 0.25][i.grade] || 0.08; }
    }
    if (inbox.length) stmts.push(env.DB.prepare("UPDATE inbox SET claimed = ? WHERE install = ? AND claimed IS NULL").bind(t, bot.install));
    // Needs drain (half speed in the dairy, like players); bots look after water, comfy and their own treats now and then
    for (const k of ["fed", "water", "comfy", "happy"]) st[k] = Math.max(0, (st[k] || 0) - mins);
    if (st.water < 30) st.water = 90;
    if (st.comfy < 30 && Math.random() < 0.6) st.comfy = 90;
    if (st.happy < 15 && Math.random() < 0.3) st.happy = 60;
    const speed = BOT_MILK_PER_MIN * ((st.bredUntil || 0) > t ? 1.05 : 1) * (1 + (st.fed > 0 ? st.fedBonus || 0.04 : 0)) * (st.water > 0 ? 1.04 : 1) * (st.comfy > 0 ? 1.04 : 1) * (st.happy > 0 ? 1.05 : 1);
    let note = "";
    if (bot.kind === "cow") {
      st.milk = Math.min(BOT_MILK_CAP, (st.milk || 0) + speed * mins);
      // About every 30 minutes (or when she's full) she sits on a stall and gets milked into the tank
      if (st.milk >= 5 && (st.milk >= BOT_MILK_CAP || Math.random() < Math.min(1, mins / 30))) {
        log.push(`${nameOf(bot)} was milked at a stall: ${Math.round(st.milk * 10) / 10} oz into the dairy tank.`);
        stmts.push(...botPumpStmts(env, dairyId, bot, nameOf(bot), st.milk, false));
        st.quality = (st.quality || 0) + st.milk * 5;
        st.milk = 0;
      }
    }
    if (bot.kind === "bull") {
      st.seed = Math.min(BOT_SEED_CAP, (st.seed || 0) + speed * 0.15 * mins);
      if (st.seed >= 0.5 && (st.seed >= BOT_SEED_CAP || Math.random() < Math.min(1, mins / 30))) {
        log.push(`${nameOf(bot)} was milked at a stall: ${Math.round(st.seed * 100) / 100} oz of seed into the seed tank.`);
        stmts.push(...botPumpStmts(env, dairyId, bot, nameOf(bot), st.seed, true));
        st.quality = (st.quality || 0) + st.seed * 50;
        st.seed = 0;
      }
    }
    st.grade = [0, 150, 800, 2600, 6000].filter(q => (st.quality || 0) >= q).length - 1;
    // Each bot puts some of its pay into the dairy fund, like a player who donates
    st.owed = (st.owed || 0) + BOT_DONATE_PER_HOUR[bot.kind] * mins / 60;
    if (st.owed >= 50) {
      const coins = Math.floor(st.owed);
      st.owed -= coins;
      const name = nameOf(bot);
      stmts.push(env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?) ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(dairyId, coins, weekKey()));
      stmts.push(env.DB.prepare(`INSERT INTO donations (dairy_id, install, name, coins) VALUES (?, ?, ?, ?) ON CONFLICT(dairy_id, install) DO UPDATE SET coins = coins + excluded.coins`).bind(dairyId, bot.install, name, coins));
      log.push(`${name} donated ${coins} coins to the dairy fund.`);
    }
    // Brutus breeds Daisy now and then (about every 45 minutes): she gets the bred bonus for 30 minutes
    if (bot.kind === "bull" && Math.random() < Math.min(1, mins / 45)) {
      const daisy = bots.find(x => x.kind === "cow");
      if (daisy) {
        const ds = safeParse(daisy.state) || {};
        ds.bredUntil = t + 30 * 60;
        daisy.state = JSON.stringify(ds);
        stmts.push(env.DB.prepare("UPDATE dev_bots SET state = ? WHERE install = ?").bind(daisy.state, daisy.install));
        log.push(`${nameOf(bot)} bred ${nameOf(daisy)}: she makes 5% more milk for 30 minutes.`);
      }
    }
    if (bot.kind === "farmer") await botFarmerWork(env, dairyId, bot, bots, herd, bin, mins, t, stmts, log, nameOf);
    st.level = Math.min(100, 1 + Math.floor(((st.quality || 0) / 200)));
    const status = {
      bot: true, inDairy: true, milk: Math.round((st.milk || 0) * 10) / 10, cap: bot.kind === "cow" ? BOT_MILK_CAP : 0, grade: st.grade, spoiled: false,
      level: bot.kind === "cow" ? st.level : 0, farmerLevel: bot.kind === "farmer" ? 10 : 0, bullLevel: bot.kind === "bull" ? st.level : 0,
      seedOz: Math.round((st.seed || 0) * 100) / 100, seedCap: bot.kind === "bull" ? BOT_SEED_CAP : 0, seedGrade: st.grade,
      needs: [st.fed, st.water, st.comfy, st.happy].map(x => Math.round(x)), emotes: [], anyEmote: true, ask: false, handBy: "", milking: "", w: t,
      bredBy: (st.bredUntil || 0) > t ? (bots.filter(x => x.kind === "bull").map(nameOf)[0] || "a bull") : "", bredPct: (st.bredUntil || 0) > t ? 5 : 0, bredUntil: st.bredUntil || 0,
    };
    bot.state = JSON.stringify(st);   // later bots this tick (Brutus, Hank) work from this, not the old state
    stmts.push(env.DB.prepare("UPDATE dev_bots SET state = ?, last = ? WHERE install = ?").bind(bot.state, t, bot.install));
    stmts.push(env.DB.prepare("UPDATE memberships SET status = ? WHERE install = ?").bind(JSON.stringify(status), bot.install));
    stmts.push(env.DB.prepare("UPDATE installs SET last_seen = ?, at_dairy = ? WHERE id = ?").bind(t, dairyId, bot.install));
  }
  // The dairy's players and anyone visiting get what the bots did (the dev plugin prints it in chat)
  if (log.length) {
    const here = (await env.DB.prepare(`SELECT id AS install FROM installs WHERE version != 'bot' AND last_seen >= ?
        AND (id IN (SELECT install FROM memberships WHERE dairy_id = ?) OR at_dairy = ?)`).bind(t - ONLINE_WINDOW, dairyId, dairyId).all()).results;
    for (const p of here) for (const line of log.slice(0, 12)) stmts.push(inboxStmt(env, p.install, "botlog", 0, 0, 0, line));
  }
  if (stmts.length) await env.DB.batch(stmts);
}

/** A farmer hand milks a bot cow or bull (no emote needed): everything it has goes to the tank, and the farmer gets their share. */
async function milkBot(env, me, install) {
  if (env.BOTS !== "on") fail(404, "Not found.");
  const mem = await membership(env, me.id);
  if (!mem || !(mem.is_owner || hasRole(mem, "farmer"))) fail(403, "Only farmers and the owner hand milk.");
  const bot = await env.DB.prepare("SELECT * FROM dev_bots WHERE install = ? AND dairy_id = ?").bind(install, mem.dairy_id).first();
  if (!bot || bot.kind === "farmer") fail(400, "That isn't a bot cow or bull in your dairy.");
  await tickBots(env, mem.dairy_id);
  const row = await env.DB.prepare("SELECT state FROM dev_bots WHERE install = ?").bind(install).first();
  const st = safeParse(row.state) || {};
  const seed = bot.kind === "bull";
  const oz = seed ? st.seed || 0 : st.milk || 0;
  if (oz < (seed ? 0.05 : 0.5)) fail(400, "They're empty right now. Try again in a while.");
  const collected = oz * 1.25;   // hand milking yield
  const p = await progressOf(env, mem.dairy_id);
  const coins = Math.round(collected * GRADE_PRICE[st.grade || 0] * (seed ? SEED_PRICE_MULT : 1) * payBonus(p.level) * FARMER_CUT);
  if (seed) st.seed = 0; else st.milk = 0;
  st.quality = (st.quality || 0) + collected * (seed ? 75 : 7.5);
  st.happy = Math.min(120, (st.happy || 0) + 15);
  await env.DB.batch([
    env.DB.prepare("UPDATE dev_bots SET state = ? WHERE install = ?").bind(JSON.stringify(st), install),
    seed ? env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, ?, ?) ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(mem.dairy_id, SEED_TANK_GRADE, collected)
      : env.DB.prepare(`INSERT INTO dairy_tank (dairy_id, grade, oz) VALUES (?, 0, ?) ON CONFLICT(dairy_id, grade) DO UPDATE SET oz = oz + excluded.oz`).bind(mem.dairy_id, collected),
    inboxStmt(env, me.id, "payout", coins, 0, 1, `${seed ? "Brutus Bot" : "Daisy Bot"} paid you ${coins} coins for hand milking ${Math.round(collected * 100) / 100} oz${seed ? " of seed" : ""}.`),
  ]);
  await tickBots(env, mem.dairy_id);
  return { ok: true, oz: Math.round(collected * 100) / 100, seed, coins };
}

/**
 * Hank Bot's farmer work since his last tick, the way a farmer player would do it: about every 5 minutes he looks after
 * whoever needs it in the dairy (players and the other bots): feeds from the bin when their Fed bar is low, grooms or
 * gives a shelf treat when Happy is low, hand milks a player cow or bull who's filling up (their plugin runs it as a
 * hand milking by Hank), cleans the stalls, rings the feeding bell about once an hour, and makes deliveries.
 */
async function botFarmerWork(env, dairyId, bot, bots, herd, bin, mins, t, stmts, log, nameOf) {
  const me = nameOf(bot);
  const turns = Math.min(24, Math.floor(mins / 5) + (Math.random() < (mins % 5) / 5 ? 1 : 0));
  if (!turns) return;
  const feed = bin[bin.length - 1] || "hay";
  const feedIdx = Object.keys(FEED_BIN).indexOf(feed);
  // Everyone he looks after: players in the dairy (with their shared status) and the bot cow and bull
  const others = herd.map(m => ({ install: m.install, name: m.name, st: safeParse(m.status) || {}, player: true }))
    .concat(bots.filter(x => x.kind !== "farmer").map(x => ({ install: x.install, name: nameOf(x), st: safeParse(x.state) || {}, player: false })));
  for (let n = 0; n < turns && others.length; n++) {
    const to = others[Math.floor(Math.random() * others.length)];
    const needs = Array.isArray(to.st.needs) ? to.st.needs : [to.st.fed, to.st.water, to.st.comfy, to.st.happy];
    // A bonus never goes on top of a bonus: he only tends to ones that have run out (every bonus lasts 20 minutes)
    const fedLow = (needs[0] ?? 0) < 1, waterLow = (needs[1] ?? 0) < 1, comfyLow = (needs[2] ?? 0) < 1, happyLow = (needs[3] ?? 0) < 1;
    if (to.player && waterLow && Math.random() < 0.5) {
      stmts.push(inboxStmt(env, to.install, "watered", 0, 0, 0, `${me} brought you fresh water.`));
    } else if (fedLow) {
      stmts.push(inboxStmt(env, to.install, "binfed", 0, 0, feedIdx, `${me} fed you ${FEED_BIN[feed].name.toLowerCase()} from the feed bin.`));
      if (!to.player) log.push(`${me} fed ${to.name} ${FEED_BIN[feed].name.toLowerCase()} from the feed bin.`);
    } else if ((happyLow || comfyLow) && Math.random() < 0.5) {
      stmts.push(inboxStmt(env, to.install, "groom", 0, 0, 0, `${me} groomed you: Happy +6% and Comfy +4% for 20 minutes.`));
      if (!to.player) log.push(`${me} groomed ${to.name}.`);
    } else if (happyLow) {
      stmts.push(inboxStmt(env, to.install, "fed", 0, 0, Object.keys(SHELF_ITEMS).indexOf("cookies"), `${me} fed you butter cookies from the dairy shelf.`));
      if (!to.player) log.push(`${me} fed ${to.name} butter cookies.`);
    } else if (!to.player && (Number(to.st.milk) >= 10 || Number(to.st.seed) >= 1) && Math.random() < 0.4) {
      // Hank hand milks the bot cow or bull now and then (into the tank)
      const seed = Number(to.st.seed) >= 1 && !(Number(to.st.milk) >= 10);
      const oz = (seed ? Number(to.st.seed) : Number(to.st.milk)) * 1.25;
      const row = bots.find(x => x.install === to.install);
      const ns = safeParse(row.state) || {};
      if (seed) ns.seed = 0; else ns.milk = 0;
      row.state = JSON.stringify(ns);
      stmts.push(env.DB.prepare("UPDATE dev_bots SET state = ? WHERE install = ?").bind(row.state, row.install));
      stmts.push(...botPumpStmts(env, dairyId, row, to.name, oz, seed));
      log.push(`${me} hand milked ${to.name}: ${Math.round(oz * 100) / 100} oz${seed ? " of seed" : ""} into the tank.`);
    }
    // Hand milk a player who's filling up and not being milked (their plugin runs it; one ask every ~10 minutes at most)
    const cap = Number(to.st.cap) || 0, seedCap = Number(to.st.seedCap) || 0;
    const full = (cap > 0 && Number(to.st.milk) >= cap * 0.5) || (seedCap > 0 && Number(to.st.seedOz) >= seedCap * 0.5);
    if (to.player && full && !to.st.handBy && !to.st.stall) {
      const asked = await env.DB.prepare("SELECT MAX(created) AS at FROM inbox WHERE install = ? AND kind = 'botmilk'").bind(to.install).first();
      if (!asked?.at || t - asked.at > 600) stmts.push(inboxStmt(env, to.install, "botmilk", 0, 0, 0, `${me} comes over to hand milk you.`));
    }
  }
  // Clean every stall (fresh for an hour)
  const stalls = (await env.DB.prepare("SELECT id FROM stalls WHERE dairy_id = ?").bind(dairyId).all()).results;
  for (const s of stalls)
    stmts.push(env.DB.prepare("INSERT INTO stall_clean (stall_id, dairy_id, until, by_name) VALUES (?, ?, ?, ?) ON CONFLICT(stall_id) DO UPDATE SET until = MAX(until, excluded.until), by_name = excluded.by_name").bind(s.id, dairyId, t + CLEAN_SECONDS, me));
  // The feeding bell, about once an hour while a player is here
  if (herd.length) {
    const bell = await bellOf(env, dairyId);
    if (t >= bell.readyAt && Math.random() < 0.5) {
      stmts.push(env.DB.prepare("INSERT INTO dairy_notice (dairy_id, install, kind, name, created) VALUES (?, ?, 'feedingBell', ?, ?)").bind(dairyId, bot.install, me, t));
      log.push(`${me} rang the feeding bell.`);
    }
  }
  // Deliveries: some milk out of the tank to other dairies (a third of it at most, so the tank fills up too), and the
  // dairy fund gets its 2 coins an oz; and now and then a shipment to the weekly contract
  const tank = await tankOf(env, dairyId);
  const total = tank?.total || 0;
  if (total >= 20 && Math.random() < Math.min(1, turns / 6)) {
    const p = await progressOf(env, dairyId);
    const c = await contractFor(env, dairyId, p.level);
    const ship = Math.floor(Math.min(total / 3, 60, c.oz_need - c.oz_done));
    if (!c.completed && ship >= 1) {
      await env.DB.batch([
        env.DB.prepare("UPDATE dairy_tank SET oz = MAX(0, oz - ?) WHERE dairy_id = ? AND grade = 0").bind(ship, dairyId),
        env.DB.prepare("UPDATE contracts SET oz_done = MIN(oz_need, oz_done + ?) WHERE dairy_id = ? AND week = ? AND completed IS NULL").bind(ship, dairyId, c.week),
        env.DB.prepare(`INSERT INTO contract_contrib (dairy_id, week, install, name, oz) VALUES (?, ?, ?, ?, ?)
          ON CONFLICT(dairy_id, week, install) DO UPDATE SET oz = oz + excluded.oz`).bind(dairyId, c.week, bot.install, me, ship),
        addXpStmt(env, dairyId, Math.round(ship * CONTRACT_XP_PER_OZ)),
      ]);
      log.push(`${me} shipped ${ship} oz to this week's creamery contract (${Math.min(c.oz_need, c.oz_done + ship)} / ${c.oz_need}).`);
      const d = await env.DB.prepare("SELECT name FROM dairies WHERE id = ?").bind(dairyId).first();
      if (c.oz_done + ship >= c.oz_need) await finishContract(env, dairyId, d?.name || "Your dairy", c.week);
      return;
    }
  }
  const take = Math.floor(Math.min(total / 3, 16 * turns));
  if (take >= 1) {
    log.push(`${me} delivered ${Math.round(take)} oz to another dairy: +${Math.round(take * ORDER_FUND_PER_OZ)} coins for the dairy fund.`);
    stmts.push(env.DB.prepare("UPDATE dairy_tank SET oz = MAX(0, oz - ?) WHERE dairy_id = ? AND grade = 0").bind(take, dairyId));
    stmts.push(env.DB.prepare(`INSERT INTO dairy_progress (dairy_id, fund, week) VALUES (?, ?, ?) ON CONFLICT(dairy_id) DO UPDATE SET fund = fund + excluded.fund`).bind(dairyId, Math.round(take * ORDER_FUND_PER_OZ), weekKey()));
  }
}


// ---------------------------------------------------------------- seed: Velvet musk, the Breeding season, the lab

// Velvet musk: a farmer (or the owner) puts musk on a cow or bull, from the dairy's seed tank. For an hour (two once the
// lab finds Musk oil) every bit of farmer care on them gives half as much again. One at a time.
const MUSK_OZ = 5, MUSK_MINUTES = 60, MUSK_OIL_MINUTES = 120;

async function applyMusk(env, me, request) {
  const b = await body(request);
  const mem = await membership(env, me.id);
  if (!mem || !(hasRole(mem, "farmer") || mem.is_owner)) fail(403, "Only farmers and the owner put musk on cows and bulls.");
  if (!inOwnDairy(me, mem)) fail(400, "Go to your dairy to use its seed for musk.");
  const toId = String(b.to || "");
  if (toId === me.id) fail(400, "Another farmer has to put musk on you.");
  const to = await env.DB.prepare(`SELECT install, name, role FROM memberships WHERE install = ?
      AND (dairy_id = ? OR (install IN (SELECT id FROM installs WHERE at_dairy = ? AND last_seen >= ?)
        AND EXISTS (SELECT 1 FROM dairies WHERE id = ? AND is_public = 1)))`)
    .bind(toId, mem.dairy_id, mem.dairy_id, now() - ONLINE_WINDOW, mem.dairy_id).first();
  if (!to || !(hasRole(to, "cow") || hasRole(to, "bull"))) fail(400, "Musk is for your dairy's cows and bulls (and guests visiting it).");
  await checkNotBlocked(env, to.install, me);
  const t = now();
  const on = await env.DB.prepare("SELECT until FROM musks WHERE install = ?").bind(to.install).first();
  if (on && on.until > t) fail(400, `${to.name} is wearing musk for ${Math.ceil((on.until - t) / 60)} more min.`);
  await checkSeedTake(env, mem, MUSK_OZ);
  if (!(await takeSeed(env, mem.dairy_id, MUSK_OZ))) fail(400, `Musk takes ${MUSK_OZ} oz from the seed tank.`);
  await logTake(env, mem, 0, MUSK_OZ);
  const minutes = (await labDoneOf(env, mem.dairy_id)).includes("muskoil") ? MUSK_OIL_MINUTES : MUSK_MINUTES;
  const until = t + minutes * 60;
  await env.DB.batch([
    env.DB.prepare("INSERT INTO musks (install, until, by_name) VALUES (?, ?, ?) ON CONFLICT(install) DO UPDATE SET until = excluded.until, by_name = excluded.by_name")
      .bind(to.install, until, mem.name || ""),
    inboxStmt(env, to.install, "musk", 0, minutes, 0, `${mem.name || "A farmer"} put Velvet musk on you: farmer care gives half as much again for ${minutes} minutes.`),
  ]);
  return { ok: true, until, minutes, tank: Math.round((await seedTank(env, mem.dairy_id)) * 100) / 100 };
}

// The Breeding season: the first Friday to Sunday of every month (Central time). Dairies pour seed from their seed
// tank into one meter for the whole network. The tiers it reaches give everyone milk and seed a bonus, from the moment
// they're reached until a week after the season closes. The top dairies are the season's champions.
// The dev server runs a season all month, so it can always be tried.
const SEASON_TIERS = [{ oz: 100, pct: 3 }, { oz: 300, pct: 6 }, { oz: 600, pct: 10 }];
const SEASON_BONUS_DAYS = 7, SEASON_XP_PER_OZ = 2, SEASON_TITLES = ["Season champion", "Season runner-up", "Season third"];
const MONTHS = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

// Making an Intl.DateTimeFormat is slow (it was most of a heartbeat's CPU time, a few made on every request): made
// once here, and the answers kept, since a day's midnight or a month's season never changes.
const hourDayFmt = new Intl.DateTimeFormat("en-US", { timeZone: "America/Chicago", hourCycle: "h23", hour: "2-digit", day: "2-digit" });
const yearMonthFmt = new Intl.DateTimeFormat("en-CA", { timeZone: "America/Chicago", year: "numeric", month: "2-digit" });
const midnights = new Map(), seasons = new Map();

/** Unix seconds of midnight Central time on a calendar day. */
function centralMidnight(y, m, d) {
  const key = `${y}-${m}-${d}`;
  let t0 = midnights.get(key);
  if (t0 !== undefined) return t0;
  t0 = Date.UTC(y, m - 1, d, 6) / 1000;
  for (const h of [5, 6, 7]) {
    const t = Date.UTC(y, m - 1, d, h) / 1000;
    const parts = hourDayFmt.formatToParts(new Date(t * 1000));
    if (Number(parts.find(p => p.type === "hour").value) === 0 && Number(parts.find(p => p.type === "day").value) === d) { t0 = t; break; }
  }
  midnights.set(key, t0);
  return t0;
}

function seasonOf(env, y, m) {
  const key = `${env.BOTS === "on" ? "dev" : ""}${y}-${m}`;
  let s = seasons.get(key);
  if (!s) seasons.set(key, s = makeSeason(env, y, m));
  return s;
}

function makeSeason(env, y, m) {
  if (env.BOTS === "on") {
    const opens = centralMidnight(y, m, 1);
    const closes = m === 12 ? centralMidnight(y + 1, 1, 1) : centralMidnight(y, m + 1, 1);
    return { id: `${y}-${String(m).padStart(2, "0")}`, name: `${MONTHS[m - 1]} breeding season (dev: all month)`, opens, closes, bonusUntil: closes + SEASON_BONUS_DAYS * 86400 };
  }
  const first = new Date(Date.UTC(y, m - 1, 1)).getUTCDay();       // 0 Sunday .. 5 Friday
  const fri = 1 + ((5 - first + 7) % 7);
  const opens = centralMidnight(y, m, fri);
  const closes = centralMidnight(y, m, fri + 3);                     // the end of Sunday
  return { id: `${y}-${String(m).padStart(2, "0")}`, name: `${MONTHS[m - 1]} breeding season`, opens, closes, bonusUntil: closes + SEASON_BONUS_DAYS * 86400 };
}

/** The season that matters at t: this month's once it has opened, otherwise last month's (its bonus may still run). */
function seasonAt(env, t) {
  const [y, m] = yearMonthFmt.format(new Date(t * 1000)).split("-").map(Number);
  const cur = seasonOf(env, y, m);
  if (t >= cur.opens) return { cur, next: m === 12 ? seasonOf(env, y + 1, 1) : seasonOf(env, y, m + 1) };
  return { cur: m === 1 ? seasonOf(env, y - 1, 12) : seasonOf(env, y, m - 1), next: cur };
}

async function seasonTotal(env, id) {
  return memo(`season:${id}`, 60, async () =>
    (await env.DB.prepare("SELECT COALESCE(SUM(oz), 0) AS oz FROM season_pours WHERE season = ?").bind(id).first()).oz);
}

function seasonPct(total) {
  let pct = 0;
  for (const tier of SEASON_TIERS) if (total >= tier.oz) pct = tier.pct;
  return pct;
}

/** For the heartbeat: the bonus everyone gets right now (percent) and until when. */
async function seasonBonusOf(env, t) {
  const { cur } = seasonAt(env, t);
  if (t < cur.opens || t >= cur.bonusUntil) return { pct: 0, until: 0 };
  return { pct: seasonPct(await seasonTotal(env, cur.id)), until: cur.bonusUntil };
}

async function seasonTop(env, id, mineId, n) {
  const rows = (await env.DB.prepare(`SELECT s.dairy_id, d.name, SUM(s.oz) AS oz FROM season_pours s LEFT JOIN dairies d ON d.id = s.dairy_id
      WHERE s.season = ? GROUP BY s.dairy_id ORDER BY oz DESC LIMIT ?`).bind(id, n).all()).results;
  return rows.map((r, i) => ({ rank: i + 1, name: r.name || "A dairy", oz: Math.round(r.oz * 10) / 10, mine: r.dairy_id === mineId, title: SEASON_TITLES[i] || "" }));
}

async function seasonView(env, me) {
  const t = now();
  const { cur, next } = seasonAt(env, t);
  const mem = await membership(env, me.id);
  const total = await seasonTotal(env, cur.id);
  const mine = mem ? (await env.DB.prepare("SELECT COALESCE(SUM(oz), 0) AS oz FROM season_pours WHERE season = ? AND dairy_id = ?").bind(cur.id, mem.dairy_id).first()).oz : 0;
  const open = t >= cur.opens && t < cur.closes;
  return {
    id: cur.id, name: cur.name, open, opens: cur.opens, closes: cur.closes, bonusUntil: cur.bonusUntil,
    nextName: next.name, nextOpens: next.opens,
    total: Math.round(total * 10) / 10, tiers: SEASON_TIERS, pct: t < cur.bonusUntil && t >= cur.opens ? seasonPct(total) : 0,
    mine: Math.round(mine * 10) / 10, tank: mem ? Math.round((await seedTank(env, mem.dairy_id)) * 100) / 100 : 0,
    canPour: !!mem && !!(mem.is_owner || hasRole(mem, "farmer")),
    top: await seasonTop(env, cur.id, mem?.dairy_id, 10),
    xpPerOz: SEASON_XP_PER_OZ,
  };
}

async function seasonPour(env, me, request) {
  const b = await body(request);
  const oz = Math.round(Number(b.oz) * 10) / 10;
  if (!Number.isFinite(oz) || oz < 0.5 || oz > 1000) fail(400, "Pour 0.5 to 1,000 oz.");
  const mem = await membership(env, me.id);
  if (!mem || !(mem.is_owner || hasRole(mem, "farmer"))) fail(403, "Only farmers and the owner pour the dairy's seed.");
  const t = now();
  const { cur, next } = seasonAt(env, t);
  if (!(t >= cur.opens && t < cur.closes)) fail(400, `The breeding season isn't open. The next one opens ${new Date(next.opens * 1000).toLocaleDateString("en-US", { timeZone: "America/Chicago", weekday: "long", month: "long", day: "numeric" })}.`);
  await checkSeedTake(env, mem, oz);
  if (!(await takeSeed(env, mem.dairy_id, oz))) fail(400, `The seed tank doesn't have ${oz} oz.`);
  await logTake(env, mem, 0, oz);
  const xp = Math.round(oz * SEASON_XP_PER_OZ);
  await env.DB.batch([
    env.DB.prepare("INSERT INTO season_pours (season, dairy_id, install, oz, at) VALUES (?, ?, ?, ?, ?)").bind(cur.id, mem.dairy_id, me.id, oz, t),
    addXpStmt(env, mem.dairy_id, xp),
  ]);
  forget(`season:${cur.id}`);
  const total = await seasonTotal(env, cur.id);
  return { ok: true, oz, xp, total: Math.round(total * 10) / 10, pct: seasonPct(total), tank: Math.round((await seedTank(env, mem.dairy_id)) * 100) / 100 };
}

// The Experimental lab (from farmer level 6). Farmers and the owner put seed and a catalyst (1 butter or 1 flour from the
// dairy pantry, or 4 oz of milk from their jugs) into research. Nobody knows what they're researching: the first
// experiment secretly draws something the dairy hasn't found yet, from what the farmer's level allows (rare finds come
// up half as often as treats). Each experiment adds 2-5 research; at 20 it's revealed, for the whole dairy.
const LAB_SEED_OZ = 4, LAB_MILK_OZ = 40, LAB_NEED = 20, LAB_XP = 10, LAB_LEVEL = 6;   // farmer level 6: when flour opens
// A butter or flour catalyst takes 3 from the pantry: 3 butter is 48 oz of milk churned, so it's never cheaper than milk
const LAB_PANTRY = 3, LAB_WAIT = 1800;   // each farmer: one experiment every 30 minutes

async function labReadyAt(env, install) {
  return (await env.DB.prepare("SELECT ready FROM lab_wait WHERE install = ?").bind(install).first())?.ready || 0;
}
const LAB_POOL = {
  crullers: { name: "Honey crullers", level: 6, kind: "treat", weight: 1, what: "A shelf treat: Happy +9% for 20 minutes." },
  scones: { name: "Oat scones", level: 6, kind: "treat", weight: 1, what: "A shelf treat: Fed +9% for 20 minutes." },
  milktea: { name: "Milk tea", level: 8, kind: "treat", weight: 1, what: "A shelf treat: Watered +8% for 20 minutes." },
  shortbread: { name: "Shortbread", level: 10, kind: "treat", weight: 1, what: "A shelf treat: Happy +6% and Comfy +6% for 20 minutes." },
  studhoney: { name: "Stud's honey", level: 12, kind: "treat", weight: 1, what: "A shelf treat: Fed +12% and Happy +12% for 20 minutes." },
  creampuffs: { name: "Cream puffs", level: 16, kind: "treat", weight: 1, what: "A shelf treat: Happy +13% for 20 minutes." },
  clovertarts: { name: "Clover tarts", level: 18, kind: "treat", weight: 1, what: "A shelf treat: Fed +10% and Watered +6% for 20 minutes." },
  cinnamon: { name: "Cinnamon rolls", level: 20, kind: "treat", weight: 1, what: "A shelf treat: Fed +11% and Happy +8% for 20 minutes." },
  custard: { name: "Warm custard", level: 25, kind: "treat", weight: 1, what: "A shelf treat: Comfy +10% for 20 minutes." },
  eclairs: { name: "Velvet eclairs", level: 31, kind: "treat", weight: 1, what: "A shelf treat: Happy +16% for 20 minutes." },
  spicedloaf: { name: "Spiced loaf", level: 35, kind: "treat", weight: 1, what: "A shelf treat: Fed +14% for 20 minutes." },
  sorbet: { name: "Melon sorbet", level: 40, kind: "treat", weight: 1, what: "A shelf treat: Watered +14% for 20 minutes." },
  pillowcakes: { name: "Pillow cakes", level: 45, kind: "treat", weight: 1, what: "A shelf treat: Happy +8% and Comfy +12% for 20 minutes." },
  toffee: { name: "Honeycomb toffee", level: 51, kind: "treat", weight: 1, what: "A shelf treat: Happy +19% for 20 minutes." },
  heartypie: { name: "Hearty pie", level: 55, kind: "treat", weight: 1, what: "A shelf treat: Fed +18% for 20 minutes." },
  cordial: { name: "Rose cordial", level: 60, kind: "treat", weight: 1, what: "A shelf treat: Happy +8% and Watered +15% for 20 minutes." },
  brulee: { name: "Creme brulee", level: 70, kind: "treat", weight: 1, what: "A shelf treat: Happy +10% and Comfy +15% for 20 minutes." },
  souffle: { name: "Golden souffle", level: 76, kind: "treat", weight: 1, what: "A shelf treat: Fed +20% and Happy +20% for 20 minutes." },
  pavlova: { name: "Starfruit pavlova", level: 85, kind: "treat", weight: 1, what: "A shelf treat: Fed +12%, Happy +12%, Comfy +12% and Watered +12% for 20 minutes." },
  truffles: { name: "Midnight truffles", level: 92, kind: "treat", weight: 1, what: "A shelf treat: Happy +24% for 20 minutes, and a milk boost for 30 minutes." },
  weddingcake: { name: "Velvet wedding cake", level: 100, kind: "treat", weight: 1, what: "A shelf treat: Fed +22%, Happy +22% and Comfy +12% for 20 minutes." },
  labmash: { name: "Lab mash", level: 6, kind: "find", weight: 0.5, what: "A feed for the bin: Fed +28% for 20 minutes, more than Golden mash." },
  muskoil: { name: "Musk oil", level: 6, kind: "find", weight: 0.5, what: "Velvet musk lasts 2 hours instead of 1." },
  culture: { name: "Fertile culture", level: 6, kind: "find", weight: 0.5, what: "Loading a breeding stall takes 2 oz of seed instead of 3." },
  silkbrush: { name: "Silk brushes", level: 10, kind: "find", weight: 0.5, what: "Grooming gives Happy +8% and Comfy +6% (instead of 6% and 4%)." },
  springwater: { name: "Spring water", level: 10, kind: "find", weight: 0.5, what: "Farmers' water gives Watered +14% (instead of 10%)." },
  bellrope: { name: "Velvet bell rope", level: 15, kind: "find", weight: 0.5, what: "The feeding bell's bonus lasts 20 minutes instead of 15." },
  pumpoil: { name: "Pump oil", level: 20, kind: "find", weight: 0.5, what: "Each Velvet pump start runs 2\u00bd hours instead of 2." },
};
const LAB_CATALYSTS = ["butter", "flour", "milk"];
// Research an experiment adds, by catalyst: the more work it took to make, the more it gives (milk: just fill your jugs;
// butter: 48 oz of milk churned; flour: grain bought and milled). About 13, 8 and 7 experiments a find.
const LAB_GAIN = { milk: [1, 2], butter: [2, 3], flour: [2, 4] };

async function labDoneOf(env, dairyId) {
  return (await env.DB.prepare("SELECT project FROM lab_research WHERE dairy_id = ? AND points >= ?").bind(dairyId, LAB_NEED).all()).results.map(r => r.project);
}

async function breedOzOf(env, dairyId) {
  return (await labDoneOf(env, dairyId)).includes("culture") ? 2 : BREED_STALL_OZ;
}

/** The farmer level the lab goes by (from the plugin's status; the owner without a farmer level counts as the lab's level). */
function labLevelOf(mem) {
  return Math.max(LAB_LEVEL, Number(safeParse(mem.status)?.farmerLevel) || 0);
}

function labFound(id) {
  const p = LAB_POOL[id];
  return { id, name: p?.name || id, kind: p?.kind || "find", level: p?.level || 0, what: p?.what || "" };
}

async function labView(env, me) {
  const mem = await membership(env, me.id);
  if (!mem) return { found: [], tank: 0 };
  const rows = (await env.DB.prepare("SELECT project, points, tries FROM lab_research WHERE dairy_id = ? ORDER BY updated DESC").bind(mem.dairy_id).all()).results;
  const done = rows.filter(r => r.points >= LAB_NEED).map(r => r.project);
  const cur = rows.find(r => r.points < LAB_NEED && LAB_POOL[r.project]);
  const lvl = labLevelOf(mem);
  const pool = Object.entries(LAB_POOL);
  return {
    need: LAB_NEED, seedOz: LAB_SEED_OZ, milkOz: LAB_MILK_OZ, pantryCost: LAB_PANTRY, waitMinutes: LAB_WAIT / 60, gains: LAB_GAIN,
    readyAt: await labReadyAt(env, me.id), tank: Math.round((await seedTank(env, mem.dairy_id)) * 100) / 100,
    canTry: !!(mem.is_owner || hasRole(mem, "farmer")),
    current: cur ? { points: cur.points, tries: cur.tries } : null,                 // never what it is: that's the surprise
    found: done.filter(id => LAB_POOL[id]).map(labFound),
    left: pool.filter(([id, p]) => p.level <= lvl && !done.includes(id)).length,      // still to find at your level
    later: pool.filter(([id, p]) => p.level > lvl && !done.includes(id)).length,      // waiting for higher farmer levels
    total: pool.length,
  };
}

async function labTry(env, me, request) {
  const b = await body(request);
  const c = LAB_CATALYSTS.indexOf(String(b.catalyst || ""));
  if (c < 0) fail(400, "Pick a catalyst.");
  const mem = await pantryMember(env, me, true);
  const flvl = Number(safeParse(mem.status)?.farmerLevel) || 0;
  if (flvl > 0 && flvl < LAB_LEVEL) fail(400, `The lab opens at farmer level ${LAB_LEVEL}, with flour.`);
  const t = now();
  const ready = await labReadyAt(env, me.id);
  if (ready > t) fail(400, `Your next experiment is ready in ${Math.ceil((ready - t) / 60)} min.`);
  const rows = (await env.DB.prepare("SELECT project, points FROM lab_research WHERE dairy_id = ? ORDER BY updated DESC").bind(mem.dairy_id).all()).results;
  const done = rows.filter(r => r.points >= LAB_NEED).map(r => r.project);
  let cur = rows.find(r => r.points < LAB_NEED && LAB_POOL[r.project]);
  if (!cur) {
    // Draw what this research turns out to be: anything not found yet that your farmer level allows
    const lvl = labLevelOf(mem);
    const open = Object.entries(LAB_POOL).filter(([id, p]) => p.level <= lvl && !done.includes(id));
    if (open.length === 0) fail(400, "Your dairy has discovered everything your farmer level allows. Higher levels open more.");
    let roll = Math.random() * open.reduce((a, [, p]) => a + p.weight, 0);
    let pick = open[open.length - 1][0];
    for (const [id, p] of open) { roll -= p.weight; if (roll <= 0) { pick = id; break; } }
    cur = { project: pick, points: 0 };
  }

  await checkSeedTake(env, mem, LAB_SEED_OZ);
  // The catalyst first (it can be refunded), then the seed
  const cat = LAB_CATALYSTS[c];
  if (cat === "milk") {
    if (!(await useCarriedOz(env, me.id, LAB_MILK_OZ))) fail(400, `Milk as a catalyst takes ${LAB_MILK_OZ} oz from your jugs. Fill them in the Kitchen.`);
  } else {
    const took = await env.DB.prepare("UPDATE dairy_pantry SET qty = qty - ? WHERE dairy_id = ? AND item = ? AND qty >= ? RETURNING qty").bind(LAB_PANTRY, mem.dairy_id, cat, LAB_PANTRY).first();
    if (!took) fail(400, `${PANTRY_ITEMS[cat]} as a catalyst takes ${LAB_PANTRY} from the dairy pantry. Make some in the Kitchen.`);
  }
  if (!(await takeSeed(env, mem.dairy_id, LAB_SEED_OZ))) {
    if (cat === "milk") await env.DB.prepare("UPDATE carried SET oz = oz + ? WHERE install = ?").bind(LAB_MILK_OZ, me.id).run();
    else await env.DB.prepare("UPDATE dairy_pantry SET qty = qty + ? WHERE dairy_id = ? AND item = ?").bind(LAB_PANTRY, mem.dairy_id, cat).run();
    fail(400, `Each experiment takes ${LAB_SEED_OZ} oz from the seed tank.`);
  }
  await logTake(env, mem, 0, LAB_SEED_OZ);

  const [lo, hi] = LAB_GAIN[cat];
  const gain = lo + Math.floor(Math.random() * (hi - lo + 1));   // (1-3 for any catalyst before 0.9.99.10)
  const points = Math.min(LAB_NEED, cur.points + gain);
  await env.DB.batch([
    env.DB.prepare(`INSERT INTO lab_research (dairy_id, project, points, tries, updated) VALUES (?, ?, ?, 1, ?)
      ON CONFLICT(dairy_id, project) DO UPDATE SET points = excluded.points, tries = tries + 1, updated = excluded.updated`)
      .bind(mem.dairy_id, cur.project, points, t),
    addXpStmt(env, mem.dairy_id, LAB_XP),
    env.DB.prepare("INSERT INTO lab_wait (install, ready) VALUES (?, ?) ON CONFLICT(install) DO UPDATE SET ready = excluded.ready").bind(me.id, t + LAB_WAIT),
  ]);
  const done2 = points >= LAB_NEED;
  return { ok: true, gain, points, done: done2, readyAt: t + LAB_WAIT, found: done2 ? labFound(cur.project) : null, tank: Math.round((await seedTank(env, mem.dairy_id)) * 100) / 100 };
}

/** The lab's finds that change how care works, as a flag on the care notice (grade 1 = the better version). */
async function labCareFlag(env, dairyId, id) {
  return (await labDoneOf(env, dairyId)).includes(id) ? 1 : 0;
}
