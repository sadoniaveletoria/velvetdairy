-- Velvet Dairy Network database (Cloudflare D1 / SQLite)

-- One row per plugin install.
CREATE TABLE IF NOT EXISTS installs (
  id            TEXT PRIMARY KEY,          -- random id the plugin made
  key_hash      TEXT NOT NULL,             -- SHA-256 of the install's secret key
  char_hash     TEXT,                      -- SHA-256 of "name@worldId" for the character logged in (to match invites)
  created       INTEGER NOT NULL,
  last_seen     INTEGER NOT NULL,
  at_dairy      TEXT,                      -- dairy the player is standing in right now, if any
  version       TEXT,
  post_day      TEXT, post_coins  INTEGER NOT NULL DEFAULT 0,   -- coins put into buy orders today (cap)
  deliver_day   TEXT, deliver_oz  REAL    NOT NULL DEFAULT 0,   -- oz delivered to other dairies today (cap)
  banned        INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS installs_seen ON installs(last_seen);
CREATE INDEX IF NOT EXISTS installs_at ON installs(at_dairy, last_seen);
CREATE INDEX IF NOT EXISTS installs_char ON installs(char_hash);

-- Dairies. One per address (house_id), one per owner. Address columns go to other players only when public.
CREATE TABLE IF NOT EXISTS dairies (
  id            TEXT PRIMARY KEY,
  owner         TEXT NOT NULL UNIQUE,      -- installs.id
  house_id      TEXT NOT NULL UNIQUE,      -- the game's id for the estate (world, district, ward, plot, room)
  name          TEXT NOT NULL,
  description   TEXT NOT NULL DEFAULT '',
  is_public     INTEGER NOT NULL DEFAULT 0,
  show_owner    INTEGER NOT NULL DEFAULT 0,
  owner_name    TEXT NOT NULL DEFAULT '',
  world         INTEGER NOT NULL,
  world_name    TEXT NOT NULL DEFAULT '',
  dc_name       TEXT NOT NULL DEFAULT '',
  district      TEXT NOT NULL DEFAULT '',  -- "Mist", "The Lavender Beds", ...
  district_kind INTEGER NOT NULL DEFAULT 0,-- Lifestream residential aetheryte id (Mist 8, Lavender Beds 2, Goblet 9, Shirogane 111, Empyreum 70)
  ward          INTEGER NOT NULL,          -- 1-based, as players say it
  plot          INTEGER NOT NULL,          -- 1-based
  room          INTEGER NOT NULL DEFAULT 0,-- apartment or chamber number, 0 for a house
  updated       INTEGER NOT NULL
);

-- Who belongs to which dairy. One dairy per player. The owner is also a member with a play role.
CREATE TABLE IF NOT EXISTS members (
  install    TEXT PRIMARY KEY,
  dairy_id   TEXT NOT NULL,
  role       TEXT NOT NULL,               -- farmer | cow | bull | none (owner only)
  name       TEXT NOT NULL DEFAULT '',    -- character name, shown to the dairy's members
  world_name TEXT NOT NULL DEFAULT '',
  status     TEXT NOT NULL DEFAULT '',    -- small JSON the member's plugin shares with their dairy (milk, grade...)
  joined     INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS members_dairy ON members(dairy_id);

-- A player can belong to several dairies (and own one): one row per player and dairy. Replaces members (one dairy per
-- player), whose rows are copied over once.
CREATE TABLE IF NOT EXISTS memberships (
  install    TEXT NOT NULL,
  dairy_id   TEXT NOT NULL,
  role       TEXT NOT NULL,               -- roles in this dairy: farmer, cow, bull (comma list), or none (owner only)
  name       TEXT NOT NULL DEFAULT '',
  world_name TEXT NOT NULL DEFAULT '',
  status     TEXT NOT NULL DEFAULT '',    -- the player's shared status (the same in every dairy of theirs)
  joined     INTEGER NOT NULL,
  PRIMARY KEY (install, dairy_id)
);
CREATE INDEX IF NOT EXISTS memberships_dairy ON memberships(dairy_id);
CREATE TABLE IF NOT EXISTS schema_flags (name TEXT PRIMARY KEY);
INSERT OR IGNORE INTO memberships (install, dairy_id, role, name, world_name, status, joined)
  SELECT install, dairy_id, role, name, world_name, status, joined FROM members
  WHERE NOT EXISTS (SELECT 1 FROM schema_flags WHERE name = 'memberships');
INSERT OR IGNORE INTO schema_flags (name) VALUES ('memberships');

-- The dairy each player is playing in now (switched to, or last stood in)
CREATE TABLE IF NOT EXISTS active_dairy (
  install  TEXT PRIMARY KEY,
  dairy_id TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS invites (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  dairy_id   TEXT NOT NULL,
  from_install TEXT NOT NULL,
  to_hash    TEXT NOT NULL,               -- SHA-256 of "name@worldId" of the invited character
  to_name    TEXT NOT NULL,
  role       TEXT NOT NULL,               -- farmer | cow | bull
  created    INTEGER NOT NULL,
  expires    INTEGER NOT NULL,
  status     TEXT NOT NULL DEFAULT 'pending'  -- pending | accepted | declined | cancelled
);
CREATE INDEX IF NOT EXISTS invites_to ON invites(to_hash, status);
CREATE INDEX IF NOT EXISTS invites_dairy ON invites(dairy_id, status);

-- Stalls belong to the dairy: the owner sets them up and upgrades them, every cow there uses them.
CREATE TABLE IF NOT EXISTS stalls (
  id        TEXT PRIMARY KEY,
  dairy_id  TEXT NOT NULL,
  name      TEXT NOT NULL,
  x REAL NOT NULL, y REAL NOT NULL, z REAL NOT NULL,
  tier      INTEGER NOT NULL DEFAULT 1,
  created   INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS stalls_dairy ON stalls(dairy_id);

-- Buy orders a dairy owner posts on their own creamery board. The coins are held here until filled or cancelled.
CREATE TABLE IF NOT EXISTS orders (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  dairy_id   TEXT NOT NULL,
  owner      TEXT NOT NULL,
  oz         INTEGER NOT NULL,
  min_grade  INTEGER NOT NULL,
  coins      INTEGER NOT NULL,
  created    INTEGER NOT NULL,
  expires    INTEGER NOT NULL,
  status     TEXT NOT NULL DEFAULT 'open', -- open | filled | cancelled | expired
  filled_by  TEXT,
  filled_at  INTEGER,
  grade      INTEGER
);
CREATE INDEX IF NOT EXISTS orders_dairy ON orders(dairy_id, status);
CREATE INDEX IF NOT EXISTS orders_open ON orders(status, expires);

-- Things waiting for a player: coins for a delivery, milk for an owner, refunds, notices.
CREATE TABLE IF NOT EXISTS inbox (
  id       INTEGER PRIMARY KEY AUTOINCREMENT,
  install  TEXT NOT NULL,
  kind     TEXT NOT NULL,               -- payout | milk | refund | notice
  coins    INTEGER NOT NULL DEFAULT 0,
  oz       REAL NOT NULL DEFAULT 0,
  grade    INTEGER NOT NULL DEFAULT 0,
  note     TEXT NOT NULL DEFAULT '',
  created  INTEGER NOT NULL,
  claimed  INTEGER
);
CREATE INDEX IF NOT EXISTS inbox_open ON inbox(install, claimed);

-- Dairy levels: XP the members earn together, the shared fund, and this week's XP for the leaderboard.
-- Kept by dairy, so XP stays when a member leaves.
CREATE TABLE IF NOT EXISTS dairy_progress (
  dairy_id  TEXT PRIMARY KEY,
  xp        INTEGER NOT NULL DEFAULT 0,
  fund      INTEGER NOT NULL DEFAULT 0,
  week      TEXT NOT NULL DEFAULT '',     -- Monday (UTC) of the week week_xp belongs to
  week_xp   INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS progress_week ON dairy_progress(week, week_xp);

-- How much dairy XP one install has added today (daily cap).
CREATE TABLE IF NOT EXISTS member_xp (
  install  TEXT NOT NULL,
  day      TEXT NOT NULL,
  xp       INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (install, day)
);

-- Coins each member has put into their dairy's fund.
CREATE TABLE IF NOT EXISTS donations (
  dairy_id TEXT NOT NULL,
  install  TEXT NOT NULL,
  name     TEXT NOT NULL DEFAULT '',
  coins    INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, install)
);

-- The dairy's milk tank: milk members pump at its stalls is recorded here by grade (a copy; members keep theirs).
CREATE TABLE IF NOT EXISTS dairy_tank (
  dairy_id TEXT NOT NULL,
  grade    INTEGER NOT NULL,             -- 0 C, 1 B, 2 A, 3 S, 4 S+
  oz       REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, grade)
);

-- Who pumped how much into a dairy's tank (stays with the dairy), and today's amount per install (cap).
CREATE TABLE IF NOT EXISTS tank_contrib (
  dairy_id TEXT NOT NULL,
  install  TEXT NOT NULL,
  name     TEXT NOT NULL DEFAULT '',
  oz       REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, install)
);
CREATE TABLE IF NOT EXISTS member_pump (
  install TEXT NOT NULL,
  day     TEXT NOT NULL,
  oz      REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (install, day)
);

-- Weekly creamery contract per dairy: ship milk from the dairy tank; finishing pays dairy XP and fund coins.
CREATE TABLE IF NOT EXISTS contracts (
  dairy_id   TEXT NOT NULL,
  week       TEXT NOT NULL,              -- Monday (UTC)
  oz_need    INTEGER NOT NULL,
  min_grade  INTEGER NOT NULL,
  oz_done    REAL NOT NULL DEFAULT 0,
  reward_xp  INTEGER NOT NULL,
  reward_fund INTEGER NOT NULL,
  completed  INTEGER,                    -- time it was finished
  PRIMARY KEY (dairy_id, week)
);
-- Contracts got about three times bigger: open ones grow to match (once), and pay to match
CREATE TABLE IF NOT EXISTS schema_flags (name TEXT PRIMARY KEY);
UPDATE contracts SET oz_need = oz_need * 3, reward_xp = reward_xp * 3, reward_fund = reward_fund * 3
  WHERE completed IS NULL AND NOT EXISTS (SELECT 1 FROM schema_flags WHERE name = 'contracts3x');
INSERT OR IGNORE INTO schema_flags (name) VALUES ('contracts3x');

-- The weekend milk contest: milk pumped into a dairy's tank on Saturday and Sunday (UTC), per player
CREATE TABLE IF NOT EXISTS contest_pump (
  dairy_id TEXT NOT NULL,
  week     TEXT NOT NULL,                 -- the week (Monday) the weekend belongs to
  install  TEXT NOT NULL,
  name     TEXT NOT NULL DEFAULT '',
  oz       REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, week, install)
);

-- Milk and seed each member gave their own dairy this week (milked in it): the contract share and the weekly awards
CREATE TABLE IF NOT EXISTS week_pump (
  dairy_id TEXT NOT NULL,
  week     TEXT NOT NULL,                 -- Monday (UTC)
  install  TEXT NOT NULL,
  name     TEXT NOT NULL DEFAULT '',
  milk     REAL NOT NULL DEFAULT 0,
  seed     REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, week, install)
);

-- The weekly best-cow awards, paid once per dairy and week (the row is the lock)
CREATE TABLE IF NOT EXISTS week_awards (
  dairy_id TEXT NOT NULL,
  week     TEXT NOT NULL,
  paid     INTEGER NOT NULL,
  PRIMARY KEY (dairy_id, week)
);

CREATE TABLE IF NOT EXISTS contract_contrib (
  dairy_id TEXT NOT NULL,
  week     TEXT NOT NULL,
  install  TEXT NOT NULL,
  name     TEXT NOT NULL DEFAULT '',
  oz       REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, week, install)
);

-- Game-wide settings the developer sets (the Grand Creamery's location).
CREATE TABLE IF NOT EXISTS settings (
  key   TEXT PRIMARY KEY,
  value TEXT NOT NULL
);

-- Milk each install has taken from its dairy tank and not yet used (contracts and buy orders draw on it).
CREATE TABLE IF NOT EXISTS carried (
  install TEXT PRIMARY KEY,
  oz      REAL NOT NULL DEFAULT 0
);

-- Last time each install's plugin said it was standing at the Grand Creamery.
CREATE TABLE IF NOT EXISTS creamery_presence (
  install TEXT PRIMARY KEY,
  at      INTEGER NOT NULL
);

-- Who is standing at which Grand Creamery (slot), on any world: shown to everyone else there.
CREATE TABLE IF NOT EXISTS creamery_here (
  install TEXT PRIMARY KEY,
  slot    INTEGER NOT NULL,
  name    TEXT NOT NULL DEFAULT '',
  world   TEXT NOT NULL DEFAULT '',
  at      INTEGER NOT NULL
);

-- Short notices to everyone in a dairy (like "Rayla is ready to be bred again"), shown as a pop-up for a few minutes.
CREATE TABLE IF NOT EXISTS dairy_notice (
  id       INTEGER PRIMARY KEY AUTOINCREMENT,
  dairy_id TEXT NOT NULL,
  install  TEXT NOT NULL,
  kind     TEXT NOT NULL,
  name     TEXT NOT NULL DEFAULT '',
  created  INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS notice_dairy ON dairy_notice(dairy_id, id);

-- Milk shipped to the contract at each Grand Creamery, per day and dairy (the "delivered here today" counter).
CREATE TABLE IF NOT EXISTS creamery_ship (
  day      TEXT NOT NULL,
  slot     INTEGER NOT NULL,
  dairy_id TEXT NOT NULL,
  oz       REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (day, slot, dairy_id)
);

-- Where a dairy is: a box anywhere in the world (open world, city, or inside a specific house).
CREATE TABLE IF NOT EXISTS dairy_area (
  dairy_id  TEXT PRIMARY KEY,
  territory INTEGER NOT NULL,
  world     INTEGER NOT NULL,
  house     TEXT NOT NULL DEFAULT '',     -- the house's id when the box is inside a house, '' outdoors
  x REAL NOT NULL, y REAL NOT NULL, z REAL NOT NULL,   -- center (y = floor height)
  width     REAL NOT NULL,                -- side to side, yalms
  length    REAL NOT NULL,                -- front to back, yalms
  height    REAL NOT NULL,                -- how far above and below the floor still counts
  rot       REAL NOT NULL DEFAULT 0,      -- which way it faces (radians, like the game's rotation)
  map_id    INTEGER NOT NULL DEFAULT 0,
  zone      TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS area_where ON dairy_area(territory, world, house);

-- A farmer cleaned this stall: cows milked here get a bonus until `until`. Stalls never get worse than their tier.
CREATE TABLE IF NOT EXISTS stall_clean (
  stall_id  TEXT PRIMARY KEY,
  dairy_id  TEXT NOT NULL,
  until     INTEGER NOT NULL,
  by_name   TEXT NOT NULL DEFAULT ''
);

-- A player's home dairy (they picked it; once a week). Only their home dairy pays them weekly awards and contract shares.
-- No row: the dairy they own, else the one they joined first.
CREATE TABLE IF NOT EXISTS home_dairy (
  install  TEXT PRIMARY KEY,
  dairy_id TEXT NOT NULL,
  set_at   INTEGER NOT NULL
);

-- Tank rules: how much milk and seed farmers may take from the dairy's tanks a day (-1: no limit), where their milk may go,
-- and whether they may deliver the dairy's seed to other dairies. install '' is the rule for every farmer; a farmer can have
-- their own. The owner is never limited.
CREATE TABLE IF NOT EXISTS tank_rules (
  dairy_id    TEXT NOT NULL,
  install     TEXT NOT NULL DEFAULT '',
  milk_day    REAL NOT NULL DEFAULT -1,
  seed_day    REAL NOT NULL DEFAULT -1,
  to_contract INTEGER NOT NULL DEFAULT 1,
  to_orders   INTEGER NOT NULL DEFAULT 1,
  to_drops    INTEGER NOT NULL DEFAULT 1,
  seed_drops  INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, install)
);
-- Who took how much milk (into jugs) and seed (musk, breeding stalls, the season, the lab, deliveries) from the tanks, a day
CREATE TABLE IF NOT EXISTS tank_log (
  dairy_id TEXT NOT NULL,
  day      TEXT NOT NULL,
  install  TEXT NOT NULL,
  name     TEXT NOT NULL DEFAULT '',
  milk     REAL NOT NULL DEFAULT 0,
  seed     REAL NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, day, install)
);

-- Milkers Stats, the public stats website (/stats on this server). The first version, player_stats, is replaced.
DROP TABLE IF EXISTS player_stats;
-- Each player's lifetime stats as their plugin reports them every few minutes (public on the leaderboards)
CREATE TABLE IF NOT EXISTS lifetime_stats (
  install  TEXT PRIMARY KEY,
  name     TEXT NOT NULL DEFAULT '',
  world    TEXT NOT NULL DEFAULT '',
  stats    TEXT NOT NULL DEFAULT '{}',
  updated  INTEGER NOT NULL
);
-- The id a player has on the website (so it never shows their install id)
CREATE TABLE IF NOT EXISTS public_ids (
  install  TEXT PRIMARY KEY,
  pid      TEXT NOT NULL UNIQUE
);
-- Discord accounts linked to installs (the plugin's Link my Discord button), for "My stats" on the website
CREATE TABLE IF NOT EXISTS discord_links (
  install     TEXT PRIMARY KEY,
  discord_id  TEXT NOT NULL,
  discord_name TEXT NOT NULL DEFAULT '',
  linked      INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS discord_links_user ON discord_links(discord_id);
-- A link the plugin opened in the browser: good for 15 minutes, once (token is a SHA-256)
CREATE TABLE IF NOT EXISTS link_tokens (
  token    TEXT PRIMARY KEY,
  install  TEXT NOT NULL,
  expires  INTEGER NOT NULL
);
-- Discord sign-ins on the website: the state sent to Discord (and the link it carries), then the session cookie (SHA-256)
CREATE TABLE IF NOT EXISTS web_logins (
  state    TEXT PRIMARY KEY,
  link     TEXT NOT NULL DEFAULT '',
  expires  INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS web_sessions (
  token       TEXT PRIMARY KEY,
  discord_id  TEXT NOT NULL,
  name        TEXT NOT NULL DEFAULT '',
  expires     INTEGER NOT NULL
);

-- A dairy asking for milk or seed (the owner or a farmer turned it on). It also asks by itself when its contract is
-- behind for the week (milk) or a breeding stall's seed tank runs low (seed). Deliveries to a dairy in need pay more.
CREATE TABLE IF NOT EXISTS dairy_needs (
  dairy_id  TEXT PRIMARY KEY,
  milk      INTEGER NOT NULL DEFAULT 0,
  seed      INTEGER NOT NULL DEFAULT 0
);
-- Owner settings that don't fit on dairies. visitor_care: farmers visiting this public dairy can groom, water and
-- feed its herd and clean its stalls (on unless the owner turns it off)
CREATE TABLE IF NOT EXISTS dairy_settings (
  dairy_id     TEXT PRIMARY KEY,
  visitor_care INTEGER NOT NULL DEFAULT 1
);

-- The dairy's milk cooler: bottles farmers fill from the milk tank, free for its cows and bulls to drink (up to 20)
CREATE TABLE IF NOT EXISTS dairy_cooler (
  dairy_id TEXT PRIMARY KEY,
  bottles  INTEGER NOT NULL DEFAULT 0
);

-- Stalls an owner removed, by tier: placing a stall again uses one of these first, free, at its tier
CREATE TABLE IF NOT EXISTS stall_spares (
  dairy_id TEXT NOT NULL,
  tier     INTEGER NOT NULL,
  n        INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, tier)
);

-- When a stall was last cleaned and last used (a cow or bull milked, or bred, on it). A farmer can clean a stall only
-- after it's been used since its last clean, and at most every 2 hours. `tracked`: a plugin that reports stall use
-- has used it (older plugins don't, so their stalls only get the 2 hours).
CREATE TABLE IF NOT EXISTS stall_use (
  stall_id  TEXT PRIMARY KEY,
  dairy_id  TEXT NOT NULL,
  cleaned   INTEGER NOT NULL DEFAULT 0,
  used      INTEGER NOT NULL DEFAULT 0,
  tracked   INTEGER NOT NULL DEFAULT 0
);

-- Ingredients a dairy's farmers baked (butter), shared by all of them.
CREATE TABLE IF NOT EXISTS dairy_pantry (
  dairy_id  TEXT NOT NULL,
  item      TEXT NOT NULL,
  qty       INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, item)
);

-- When a farmer last fed a cow or bull from the dairy shelf (once per farmer per member every 15 minutes).
CREATE TABLE IF NOT EXISTS feeds (
  farmer  TEXT NOT NULL,
  member  TEXT NOT NULL,
  at      INTEGER NOT NULL,
  PRIMARY KEY (farmer, member)
);

-- When a farmer last groomed a cow (one groom per farmer per cow every 15 minutes).
CREATE TABLE IF NOT EXISTS grooms (
  farmer  TEXT NOT NULL,
  cow     TEXT NOT NULL,
  at      INTEGER NOT NULL,
  PRIMARY KEY (farmer, cow)
);

-- A dairy's private place (a home or apartment): works like the dairy for its members, but visitors, the directory
-- and deliveries never see it. Same shape as dairy_area.
CREATE TABLE IF NOT EXISTS dairy_private (
  dairy_id  TEXT PRIMARY KEY,
  territory INTEGER NOT NULL,
  world     INTEGER NOT NULL,
  house     TEXT NOT NULL DEFAULT '',
  x REAL NOT NULL, y REAL NOT NULL, z REAL NOT NULL,
  width     REAL NOT NULL,
  length    REAL NOT NULL,
  height    REAL NOT NULL,
  rot       REAL NOT NULL DEFAULT 0,
  map_id    INTEGER NOT NULL DEFAULT 0,
  zone      TEXT NOT NULL DEFAULT '',
  whole     INTEGER NOT NULL DEFAULT 0      -- 1 = the whole house or apartment counts (no box)
);
CREATE INDEX IF NOT EXISTS private_where ON dairy_private(territory, world, house);

-- The dairy shelf: treats farmers baked, waiting for members to buy them. One row per baked batch (bought oldest first),
-- so each baker gets paid for their own.
CREATE TABLE IF NOT EXISTS shelf (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  dairy_id   TEXT NOT NULL,
  item       TEXT NOT NULL,
  baker      TEXT NOT NULL,
  baker_name TEXT NOT NULL DEFAULT '',
  qty        INTEGER NOT NULL,
  created    INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS shelf_dairy ON shelf(dairy_id, item, created);

-- The owner's price for each shelf item (coins each); missing = the default.
CREATE TABLE IF NOT EXISTS shelf_price (
  dairy_id TEXT NOT NULL,
  item     TEXT NOT NULL,
  price    INTEGER NOT NULL,
  PRIMARY KEY (dairy_id, item)
);

-- Applications: a player without a dairy asks to join one with the roles they want. The owner (and farmers, if the
-- owner allows it) accept or deny. Accepting adds them; their other pending applications are withdrawn.
CREATE TABLE IF NOT EXISTS applications (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  dairy_id   TEXT NOT NULL,
  install    TEXT NOT NULL,
  name       TEXT NOT NULL DEFAULT '',
  world_name TEXT NOT NULL DEFAULT '',
  roles      TEXT NOT NULL,               -- "cow,farmer"
  note       TEXT NOT NULL DEFAULT '',
  levels     TEXT NOT NULL DEFAULT '',    -- "Cow 23 · Farmer 12", as the applicant's plugin reports it
  status     TEXT NOT NULL DEFAULT 'pending',  -- pending | accepted | denied | withdrawn
  created    INTEGER NOT NULL,
  answered   INTEGER NOT NULL DEFAULT 0,
  answered_by TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS applications_dairy ON applications(dairy_id, status);
CREATE INDEX IF NOT EXISTS applications_install ON applications(install, status);

-- What a dairy is looking for, and whether its farmers may answer applications (off unless the owner turns it on).
CREATE TABLE IF NOT EXISTS dairy_applying (
  dairy_id       TEXT PRIMARY KEY,
  looking_for    TEXT NOT NULL DEFAULT '',   -- "cow,farmer"; empty = not taking applications
  farmers_answer INTEGER NOT NULL DEFAULT 0
);

-- Cloud backup: the last good save of each install (and the one from about a day before), so a rebuilt PC or a lost
-- settings file doesn't lose progress. The plugin only uploads saves that pass its own signature check, and strips the
-- network key and developer phrase first. "progress" (all XP added up) picks the right backup when several installs
-- played the same character.
CREATE TABLE IF NOT EXISTS cloud_saves (
  install    TEXT PRIMARY KEY,
  char_hash  TEXT NOT NULL,
  save       TEXT NOT NULL,
  progress   INTEGER NOT NULL DEFAULT 0,
  saved      INTEGER NOT NULL,
  prev_save  TEXT NOT NULL DEFAULT '',
  prev_saved INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS cloud_saves_char ON cloud_saves(char_hash);

-- Restoring on a new install with the Lodestone: a short code the player puts in their character profile. Each code
-- belongs to whoever asked for it (an install, or a Discord user through the bot), so nobody else can use it; it lasts an hour.
CREATE TABLE IF NOT EXISTS restore_codes (
  code     TEXT PRIMARY KEY,
  who      TEXT NOT NULL,                 -- "name@world", lower case
  name     TEXT NOT NULL DEFAULT '',      -- as typed, for the Lodestone search
  world    TEXT NOT NULL DEFAULT '',
  owner    TEXT NOT NULL,                 -- installs.id, or "discord:<user id>"
  created  INTEGER NOT NULL,
  expires  INTEGER NOT NULL,
  checked  INTEGER NOT NULL DEFAULT 0     -- last Lodestone check (one every 20 seconds)
);
CREATE INDEX IF NOT EXISTS restore_codes_owner ON restore_codes(owner, who);

-- A restore key from the Discord bot: the character was verified on the Lodestone there, and the player pastes this
-- into the plugin on the new install. Only its hash is stored; it works once, within a day, for that character.
CREATE TABLE IF NOT EXISTS restore_keys (
  key_hash  TEXT PRIMARY KEY,
  who       TEXT NOT NULL,
  lodestone TEXT NOT NULL DEFAULT '',
  discord   TEXT NOT NULL DEFAULT '',
  created   INTEGER NOT NULL,
  expires   INTEGER NOT NULL,
  used      INTEGER NOT NULL DEFAULT 0
);

-- Breeding stalls: a stall the owner switched from milking to breeding. A farmer or the owner loads it with seed from
-- the seed tank (3 oz a breeding, up to 5 loaded); a cow who sits in it for 5 minutes uses one breeding and is bred
-- (the same bred bonus as a scene, no pregnancy). So cows can't empty the seed tank by themselves.
CREATE TABLE IF NOT EXISTS breed_stalls (
  stall_id  TEXT PRIMARY KEY,
  dairy_id  TEXT NOT NULL,
  loaded    INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS breed_stalls_dairy ON breed_stalls(dairy_id);

-- When each cow last used a breeding stall (the usual wait between breedings).
CREATE TABLE IF NOT EXISTS breed_stall_uses (
  install   TEXT PRIMARY KEY,
  last      INTEGER NOT NULL
);

-- Seed for sale: a dairy owner sells spare seed from their seed tank to other dairies. The seed is held here until it
-- sells or the listing is taken down; buyers pay from their dairy fund, into the seller's dairy fund.
CREATE TABLE IF NOT EXISTS seed_sales (
  id        INTEGER PRIMARY KEY AUTOINCREMENT,
  dairy_id  TEXT NOT NULL,
  oz        REAL NOT NULL,             -- left to sell
  sold      REAL NOT NULL DEFAULT 0,
  price     INTEGER NOT NULL,          -- coins per oz
  created   INTEGER NOT NULL,
  status    TEXT NOT NULL DEFAULT 'open'   -- open | closed
);
CREATE INDEX IF NOT EXISTS seed_sales_open ON seed_sales(status, dairy_id);

-- A cow's, bull's or farmer's daily quota size, set by a farmer or the owner (0 Light, 1 Steady, 2 Heavy, 3 Devoted).
-- Reaching it pays coins once a day (milking itself doesn't pay any more).
CREATE TABLE IF NOT EXISTS member_quota (
  install   TEXT PRIMARY KEY,
  size      INTEGER NOT NULL DEFAULT 1
);
-- Quotas per member per dairy (0.9.99), typed in by a farmer or the owner: oz of milk a day (cow) and oz of seed a day
-- (bull). NULL = the default (12 oz of milk, 2 oz of seed). Farmers have no quota. (member_quota above is no longer used.)
CREATE TABLE IF NOT EXISTS quota_amounts (
  install   TEXT NOT NULL,
  dairy_id  TEXT NOT NULL,
  milk_oz   REAL,
  seed_oz   REAL,
  PRIMARY KEY (install, dairy_id)
);

-- The dairy's feed bin: feed types the owner unlocked with the fund. Farmers feed any of them as often as they like.
CREATE TABLE IF NOT EXISTS dairy_feedbin (
  dairy_id  TEXT NOT NULL,
  item      TEXT NOT NULL,
  PRIMARY KEY (dairy_id, item)
);

-- When each cow or bull was last fed from a feed bin (one feed every 15 minutes, whoever gives it).
CREATE TABLE IF NOT EXISTS bin_feeds (
  member    TEXT PRIMARY KEY,
  at        INTEGER NOT NULL
);

-- The Velvet pump: bought from the fund, it speeds up everyone's milk and seed in the dairy until this time.
CREATE TABLE IF NOT EXISTS dairy_pump (
  dairy_id  TEXT PRIMARY KEY,
  until     INTEGER NOT NULL
);

-- Velvet pump news: each time an owner turns the pump on, every plugin hears about it once (public dairies to
-- everyone, private ones to their own members). Kept a day.
CREATE TABLE IF NOT EXISTS pump_news (
  id        INTEGER PRIMARY KEY AUTOINCREMENT,
  dairy_id  TEXT NOT NULL,
  install   TEXT NOT NULL,
  name      TEXT NOT NULL,
  world     TEXT NOT NULL DEFAULT '',
  public    INTEGER NOT NULL DEFAULT 0,
  until     INTEGER NOT NULL,
  created   INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS pump_news_created ON pump_news (created);

-- Dev server only (env BOTS = "on"): test bots an owner can add to their dairy to try things alone. Each is a real
-- install and membership, so it shows up everywhere a member does; state is its own simulation (milk, seed, needs).
CREATE TABLE IF NOT EXISTS dev_bots (
  install   TEXT PRIMARY KEY,
  dairy_id  TEXT NOT NULL,
  kind      TEXT NOT NULL,               -- cow | farmer | bull
  state     TEXT NOT NULL DEFAULT '{}',
  last      INTEGER NOT NULL
);

-- Deliveries a farmer made each day (0.9.99): one drop-off per dairy a day, and 10 deliveries a day in all
CREATE TABLE IF NOT EXISTS deliveries (
  install  TEXT NOT NULL,
  day      TEXT NOT NULL,
  target   TEXT NOT NULL,        -- dairy id (a drop-off) or "order:<id>" (a buy order filled)
  PRIMARY KEY (install, day, target)
);

-- 0.9.99: seed uses
CREATE TABLE IF NOT EXISTS musks (install TEXT PRIMARY KEY, until INTEGER NOT NULL, by_name TEXT NOT NULL DEFAULT '');
CREATE TABLE IF NOT EXISTS season_pours (id INTEGER PRIMARY KEY AUTOINCREMENT, season TEXT NOT NULL, dairy_id TEXT NOT NULL, install TEXT NOT NULL, oz REAL NOT NULL, at INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS season_pours_by ON season_pours (season, dairy_id);
CREATE TABLE IF NOT EXISTS lab_research (dairy_id TEXT NOT NULL, project TEXT NOT NULL, points INTEGER NOT NULL DEFAULT 0, tries INTEGER NOT NULL DEFAULT 0,
  found_catalyst INTEGER NOT NULL DEFAULT -1, found_heat INTEGER NOT NULL DEFAULT -1, tried TEXT NOT NULL DEFAULT '[]', updated INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (dairy_id, project));
-- The lab: each farmer can run one experiment every 30 minutes (when their next one is ready).
CREATE TABLE IF NOT EXISTS lab_wait (install TEXT PRIMARY KEY, ready INTEGER NOT NULL);

-- 0.9.99: the dairy level a dairy had under the old curve (it never loses it)
CREATE TABLE IF NOT EXISTS dairy_level_floor (dairy_id TEXT PRIMARY KEY, level INTEGER NOT NULL);

-- Which install a character belongs to. The character id (a hash of name@worldId) is easy to work out, so invites
-- and the roster name only go to the install that claimed it first (or took it over by restoring with the Lodestone).
-- A claim an install hasn't used for CHAR_CLAIM_IDLE moves to whoever plays the character next.
CREATE TABLE IF NOT EXISTS char_owners (
  char_hash TEXT PRIMARY KEY,
  install   TEXT NOT NULL,
  since     INTEGER NOT NULL
);

-- Players someone has blocked (by character id). A blocked player can't care for, feed, musk or invite them.
CREATE TABLE IF NOT EXISTS blocks (
  install   TEXT NOT NULL,
  char_hash TEXT NOT NULL,
  PRIMARY KEY (install, char_hash)
);
