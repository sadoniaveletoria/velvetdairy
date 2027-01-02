using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Newtonsoft.Json;

namespace VelvetDairy;

/// <summary>
/// Saved settings. Each character has their own save in <see cref="Characters"/>; <see cref="Farm"/> is the one
/// for the character you're logged in as.
/// </summary>
[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 3;

    /// <summary>
    /// One save per character, keyed by the character's content id (in hex). That id never changes, so a save
    /// follows its character through name changes and world transfers.
    /// </summary>
    public Dictionary<string, FarmSave> Characters { get; set; } = new();

    /// <summary>The character whose save was used last: a new character copies its preferences (sound, HUD, 18+ check).</summary>
    public string LastCharacter { get; set; } = "";

    /// <summary>
    /// The one save from before saves were per character (it was stored as "Farm"). It waits here until the player
    /// says which character it belongs to, then moves into <see cref="Characters"/>.
    /// </summary>
    [JsonProperty("Farm")]
    public FarmSave? Unclaimed { get; set; }

    /// <summary>The character logged in now (null before the first one is seen).</summary>
    [JsonIgnore]
    public string? ActiveKey { get; private set; }

    /// <summary>A blank save used until a character logs in. Never written to disk.</summary>
    [JsonIgnore]
    private FarmSave lobby = new();

    /// <summary>The save of the character you're logged in as.</summary>
    [JsonIgnore]
    public FarmSave Farm
    {
        get => ActiveKey != null && Characters.TryGetValue(ActiveKey, out var f) ? f : lobby;
        set
        {
            if (ActiveKey != null) Characters[ActiveKey] = value;
            else lobby = value;
        }
    }

    /// <summary>Switches to this character's save (made by the caller if it's new).</summary>
    public void Use(string key)
    {
        ActiveKey = key;
        LastCharacter = key;
    }

    /// <summary>A save for a character who hasn't played yet: a new game, with your preferences from the last character.</summary>
    public FarmSave NewCharacterSave()
    {
        var from = Characters.GetValueOrDefault(LastCharacter) ?? Unclaimed;
        var f = new FarmSave();
        if (from != null)
        {
            f.Confirmed18 = from.Confirmed18;
            f.ShowHud = from.ShowHud;
            f.LockHud = from.LockHud;
            f.HudOnlyInDairy = from.HudOnlyInDairy;
            f.HudFolded = from.HudFolded;
            f.ChatEcho = from.ChatEcho;
            f.PumpNews = from.PumpNews;
            f.SoundOn = from.SoundOn;
            f.SoundVolume = from.SoundVolume;
            f.Metric = from.Metric;
            f.DevKey = from.DevKey;
            f.NetEnabled = from.NetEnabled;
            f.NetServerOverride = from.NetServerOverride;
            f.TutorialDone = from.TutorialDone;
            f.SeenChanges = from.SeenChanges;
        }

        f.EnsureDefaults();
        return f;
    }

    public void EnsureDefaults()
    {
        Characters ??= new Dictionary<string, FarmSave>();
        Farm.EnsureDefaults();
    }
}

[Serializable]
public class FarmSave
{
    // ----- Gate and preferences -----
    public bool Confirmed18 { get; set; }
    public bool ShowHud { get; set; } = true;
    public bool LockHud { get; set; }
    public bool HudFolded { get; set; }               // the HUD folded down to a small pill (its - and + buttons)
    public bool HudOnlyInDairy { get; set; } = true;   // the HUD hides while you're not in a dairy (yours or one you're visiting)
    public bool ChatEcho { get; set; } = true;
    public bool PumpNews { get; set; } = true;        // hear when a dairy turns on its Velvet pump
    public bool AutoStall { get; set; } = true;       // sitting in a stall starts milking by itself
    public bool Paused { get; set; }                 // developer only
    public string DevKey { get; set; } = "";         // developer phrase, checked against a hash in the code
    public float MilkSpeed { get; set; } = 1f;       // multiplies how fast milk builds up
    public bool SoundOn { get; set; } = true;
    public float SoundVolume { get; set; } = 0.6f;

    // ----- Your dairy -----
    public DairyPlace? Dairy { get; set; }
    public float DairyRadius { get; set; }            // 0 = anywhere inside the house counts
    public List<Stall>? Stalls { get; set; }
    public List<Farmhand>? Farmhands { get; set; }
    public List<string>? HandEmotes { get; set; }     // emote commands a farmhand uses to milk you
    public bool AutoHand { get; set; } = true;
    public List<Farmhand> BlockedPlayers { get; set; } = new();   // players who can't milk, breed, care for or invite you
    public bool DairyBullsBreedMe { get; set; } = true;   // a cow: your dairy's bulls breed you in a scene without asking (off: they ask, like outside bulls)
    public bool SlappyGrabby { get; set; } = true;    // bull: hand milking your seed plays Slappy & Grabby's stroke (when both have it and are pairs)
    public bool SlappyCow { get; set; } = true;       // cow: hand milking plays Slappy & Grabby's milking (once it lets other plugins start it)
    // Farmer: milk with another plugin's chat command (like Slappy & Grabby's Grab Tits) instead of an emote
    public bool MilkCommandOn { get; set; }
    public string MilkCommandStart { get; set; } = "/slappy grabtits";
    public string MilkCommandStop { get; set; } = "/slappy grabtits";   // (Grab Tits toggles: the same command lets go)
    public string SlappyBoth { get; set; } = "cow";   // a cow and a bull, hand milked with Slappy & Grabby: "cow" (breasts: the grab, once it can be started; the stroke till then) or "bull" (the stroke, e.g. a male cow)
    public int LevelCurve { get; set; }               // 1: xp is on the 0.9.99.22 level curve (older saves are moved to it once)
    public string ScanAllow { get; set; } = "anyone";   // who can scan you: anyone, dairy (your dairy only) or nobody
    public string MilkModDir { get; set; } = "";      // farmer: Penumbra mod switched on only while you milk (e.g. one that turns /beesknees into a massage)
    public bool MilkModRedraw { get; set; }
    public bool Metric { get; set; }                   // show milk in ml and litres instead of ounces
    public string MilkModEmote { get; set; } = "";     // farmer: which of the animation's emotes to use, when its name lists several
    public string MilkButtonEmote { get; set; } = "";  // farmer: the emote the Milk button does (e.g. the one your animation mod changes); empty = /beesknees
    public Dictionary<string, List<string>> MilkModOptions { get; set; } = new();   // option group -> picked options (missing = as set in Penumbra)           // redraw your character after switching it on, if the animation doesn't change otherwise
    public bool AnyLoopEmote { get; set; } = true;    // any looping emote from a farmer counts, not just the ones listed        // a farmer of your dairy starts hand milking you just by using one of your emotes
    public float HandRange { get; set; } = 3f;
    public float StallRange { get; set; } = 0.9f;
    public bool DevCanSleep { get; set; }          // developer: let the anti-AFK rules apply to you for testing
    public bool TestDairyMade { get; set; }        // dev server: you made a bot-run public test dairy
    public bool HandNeedsTarget { get; set; } = true; // farmhand must be targeting you

    // ----- You (the cow) -----
    public CowState Cow { get; set; } = new();
    public int Coins { get; set; } = 60;
    public Dictionary<string, int> Pantry { get; set; } = new();      // feed item id -> count
    public BakeJob? Bake { get; set; }                                // what you're baking right now (farmers), if anything
    public List<string>? HiddenFeed { get; set; }                     // feed you hid from the lists
    public bool CareShowEmpty { get; set; }                           // Pantry list also shows feed you're out of (Care never does)
    public Dictionary<string, int> Upgrades { get; set; } = new();    // upgrade id -> level owned
    public float[]? Tank { get; set; }                                // stored milk (oz) by grade index
    public bool StarterGiven { get; set; }

    // ----- Creamery -----
    public List<Order>? Orders { get; set; }
    public DateTime NextOrderUtc { get; set; } = DateTime.MinValue;
    public int OrderSerial { get; set; }

    // ----- Daily goals -----
    public string DayKey { get; set; } = "";
    public float DayOz { get; set; }
    public int DayOvertimeCoins { get; set; }         // overtime paid today: milk past your quota
    public int DaySeedOvertimeCoins { get; set; }     // and seed past a bull's
    public float DayQuotaLock { get; set; }           // today's cow quota, fixed once it's reached (0: not yet): changing it after can't pay twice
    public float DaySeedQuotaLock { get; set; }       // and the bull quota
    public float DayOvertimeOzPaid { get; set; }      // oz of overtime already paid today (each oz is paid once, at the rate when it came)
    public float DaySeedOvertimeOzPaid { get; set; }
    public float DayEarned { get; set; }   // coins the game paid out today before tapering (resets each day)
    public int DayOrders { get; set; }
    public int DayCare { get; set; }
    public int DayHand { get; set; }
    public int DayClaimed { get; set; }               // bitmask of claimed goals (cow goals bits 0-3, farmer goals bits 8-11)
    public int DayGrooms { get; set; }                // farmer goals
    public int DayCleans { get; set; }
    public float DayDeliveredOz { get; set; }         // oz a farmer delivered today (orders, visitors, contract): their quota
    public int BalmLeft { get; set; }                 // Udder balm: hand milkings left that give more
    public DateTime OilUntilUtc { get; set; } = DateTime.MinValue;   // Churn oil: jugs fill faster until then
    public int DayDelivered { get; set; }             // drop-offs, buy-order deliveries, contract shipments
    public int DayCowsMilked { get; set; }
    // Breeding (with the Corruption plugin)
    public DateTime BredAtUtc { get; set; }            // a cow: when a bull of her dairy last bred her
    public DateTime BredUntilUtc { get; set; }         // ...and when its milk bonus ends
    public float BredStrength { get; set; } = 1f;      // ...scaled by that bull's seed output (0.2 to 1)
    public string BredBy { get; set; } = "";
    public int DayBreeds { get; set; }                 // a bull: cows bred today (seed output drops after a few; tonics take some back)
    public int DayCowsBred { get; set; }               // a bull: cows bred today, the true count (shown on the Bull tab)
    public int DayTimesBred { get; set; }              // a cow: times a bull bred her today (shown on the Cow tab)
    public DateTime XpBoostUntilUtc { get; set; } = DateTime.MinValue;   // Bull's salt lick, bonbon: more cow and bull xp until then
    public float XpBoost { get; set; }
    public float SeedTea { get; set; }                 // Seed tea: the next seed milking gives this much more
    public bool StudTonic { get; set; }                // Stud draught: the next breeding is stronger (the cow reads it from your status)
    public string RestTeaDay { get; set; } = "";       // Balance tea: the day it was last drunk (once a day)
    public string PregStage { get; set; } = "none";    // last pregnancy stage read from Corruption (to announce changes)

    // ----- Progress -----
    public int Xp { get; set; }
    public float Quality { get; set; }                // milk quality score: unlocks better grades
    public float SeedQuality { get; set; }            // a bull's seed quality score: unlocks better seed grades (same steps as milk)
    public float DaySeedOz { get; set; }              // a bull: seed milked today (paid up to a tenth of the milk amount)
    public float DaySeedEarned { get; set; }          // a bull: coins seed earned today, tapered on its own (separate from milk)
    public HashSet<string> Awards { get; set; } = new();
    public FarmStats Stats { get; set; } = new();
    public List<string>? Log { get; set; }

    // ----- Eorzea Milkers Network -----
    public string NetId { get; set; } = "";          // random id for this character's save (the server knows each character by it)
    public string NetKey { get; set; } = "";         // secret that proves it's this save
    public string PendingNetKey { get; set; } = "";  // a new key being set (new recovery code), until the server confirms it
    public string CharName { get; set; } = "";         // the character this save belongs to, as last seen (to notice name changes and world transfers)
    public string CharWorld { get; set; } = "";
    public bool NetEnabled { get; set; } = true;
    public string NetServerOverride { get; set; } = "";   // developer only: test server address
    public NetMember? NetMember { get; set; }         // the dairy you belong to (cached from the server)
    public bool ListPublic { get; set; } = true;      // your dairy shows its address in the directory
    public bool ListShowName { get; set; }            // your character name shows as the owner
    public string ListDescription { get; set; } = "";
    public string OwnerRole { get; set; } = "";       // older single role (kept for old saves); new owners start with none
    public List<string>? OwnerRoles { get; set; }      // what you play in your own dairy: any of cow, farmer, bull
    public bool ShowOwnerHud { get; set; } = true;   // no longer used (the owner HUD was removed); kept so old saves load
    public bool ShowStallMarkers { get; set; } = true;   // a colored box on the ground around each stall (only you see it)
    public string VisitDay { get; set; } = "";
    public float DayInDairyMinutes { get; set; }  // awake minutes inside a dairy today (a daily goal)
    public List<string>? DayDeliveredTo { get; set; }   // other dairies you dropped milk off at today (once each a day)
    public int DayDeliveries { get; set; }             // deliveries to other dairies today (drop-offs and buy orders): 10 a day
    public float DayToOthersOz { get; set; }      // milk delivered to other dairies today (buy orders and drop-offs): capped by farmer level
    public float DayAwakeMinutes { get; set; }
    public int DayStall { get; set; }                 // stall milkings today (daily goal for cows)
    public bool StockPaidOut { get; set; }
    public bool TutorialDone { get; set; }
    public string SeenChanges { get; set; } = "";   // the version whose What's new you last saw
    public List<string> HelperNoticeSeen { get; set; } = new();   // helper plugins we've already told this character are missing
    public int FarmerXp { get; set; }                  // each role levels on its own (Xp is the cow's)
    public int BullXp { get; set; }             // the first-run walkthrough was shown            // old sellable milk was paid out when milk started paying at milking time        // minutes of milk-making today (tired after 12 h)        // bonus orders at other dairies, per day
    public List<string>? VisitOrdersDone { get; set; }

    // ----- Save protection -----
    public string Seal { get; set; } = "";            // signature of the progress above (see Game/Integrity.cs)
    public int EditsCaught { get; set; }              // times an edited save was caught and undone
    public bool BackupReady { get; set; }             // backup setup done: backed up once and the recovery code confirmed
    public bool BackupOptOut { get; set; }            // chose to play without the network and backups

    public static readonly string[] DefaultHandEmotes = { "/beesknees" };

    public void EnsureDefaults()
    {
        Stalls ??= new List<Stall>();
        HiddenFeed ??= new List<string>();
        Farmhands ??= new List<Farmhand>();
        if (HandEmotes == null || HandEmotes.Count == 0) HandEmotes = new List<string>(DefaultHandEmotes);
        // The old defaults were one-shot gestures the game doesn't report for other players; swap them for a looping one
        if (HandEmotes.Count == 3 && HandEmotes.Contains("/pet") && HandEmotes.Contains("/comfort") && HandEmotes.Contains("/hug")) HandEmotes = new List<string>(DefaultHandEmotes);
        // /kneel doesn't work for hand milking at all, so it's never a milking emote
        HandEmotes.RemoveAll(e => e.Trim().Equals("/kneel", StringComparison.OrdinalIgnoreCase) || e.Trim().Equals("kneel", StringComparison.OrdinalIgnoreCase));
        if (HandEmotes.Count == 0) HandEmotes = new List<string>(DefaultHandEmotes);
        if (Tank == null || Tank.Length != Game.Grades.Count) Tank = new float[Game.Grades.Count];
        Orders ??= new List<Order>();
        Log ??= new List<string>();
        VisitOrdersDone ??= new List<string>();
        DayDeliveredTo ??= new List<string>();
        OwnerRoles ??= OwnerRole is "cow" or "farmer" or "bull" ? new List<string> { OwnerRole } : new List<string>();
        if (Math.Abs(StallRange - 1.6f) < 0.01f) StallRange = 0.9f;   // old default was loose enough to count sitting beside a stall
        if (!StarterGiven)
        {
            Pantry["hay"] = 6;
            Pantry["clover"] = 1;
            StarterGiven = true;
        }
    }
}

[Serializable]
public class NetMember
{
    public string DairyId { get; set; } = "";
    public string Dairy { get; set; } = "";
    public string Role { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public bool IsOwner { get; set; }
    public string HouseId { get; set; } = "";
    public int Level { get; set; } = 1;
    public VelvetDairy.Game.DairyArea? Area { get; set; }   // the dairy's box (null for older house-only dairies)
    public VelvetDairy.Game.DairyArea? PrivateArea { get; set; }   // its private place, for members (null = none)
}

[Serializable]
public class DairyPlace
{
    public string Name { get; set; } = "My Dairy";
    public uint Territory { get; set; }
    public uint World { get; set; }
    public string WorldName { get; set; } = "";
    public int Ward { get; set; } = -1;
    public int Plot { get; set; } = -1;
    public float X { get; set; }   // where you stood when you registered (used by the range limit)
    public float Y { get; set; }
    public float Z { get; set; }
}

[Serializable]
public class Stall
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Stall";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    // 1..4 (kept in range: it picks from the tier tables, and a value from a newer server mustn't break the windows)
    private int tier = 1;
    public int Tier { get => tier; set => tier = Math.Clamp(value, 1, 4); }
    public int Sessions { get; set; }
    public long CleanUntil { get; set; }  // unix seconds: freshly cleaned by a farmer until then (networked dairies)
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public long CleanAgain { get; set; }  // when a farmer can clean it again (from the server; 0: now)
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public bool Used { get; set; } = true;   // used since its last clean (it can only be cleaned again once it has)
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public bool UseKnown { get; set; }    // the server tracks the two above (older servers: half an hour of freshness left)
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public bool Breed { get; set; }       // a breeding stall (networked dairies, from the server): breeds instead of milking
    [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
    public int Loaded { get; set; }       // breedings loaded into it by a farmer or the owner
}

[Serializable]
public class Farmhand
{
    public string Name { get; set; } = "";
    public uint WorldId { get; set; }
    public string WorldName { get; set; } = "";
    public bool IsTest { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
    public int Sessions { get; set; }
    public float OzMilked { get; set; }

    public string Display => IsTest ? "Test farmhand" : WorldName.Length > 0 ? $"{Name} ({WorldName})" : Name;
}

[Serializable]
public class CowState
{
    // Need bars: 100 = an hour of bonus left, 0 = plain (no bonus, never a penalty). Each use adds half a bar.
    // They only tick down while you're awake and logged in.
    public float Hunger { get; set; }    // Fed
    public float Thirst { get; set; }    // Watered
    public float Comfort { get; set; }   // Comfy
    public float Mood { get; set; }      // Happy
    public float Richness { get; set; }  // no longer used (kept so old saves load)
    public float FedBonus { get; set; }       // milk bonus from the last food, as a fraction
    public float WaterBonus { get; set; }
    public float ComfortBonus { get; set; }
    public float HappyBonus { get; set; }
    public DateTime FedReadyUtc { get; set; } = DateTime.MinValue;     // 15-minute cooldowns: eat, drink, rest, treat
    public DateTime WaterReadyUtc { get; set; } = DateTime.MinValue;
    public DateTime ComfyReadyUtc { get; set; } = DateTime.MinValue;
    public DateTime HappyReadyUtc { get; set; } = DateTime.MinValue;
    public DateTime? LastMilkedUtc { get; set; }        // freshness: grade slips if you go days without being milked
    public DateTime FreshHoldUntilUtc { get; set; } = DateTime.MinValue;   // Dry-off tonic: no slipping until then
    public float Milk { get; set; } = 3;       // oz waiting to be milked (across all your bottles)
    public DateTime BoostUntilUtc { get; set; } = DateTime.MinValue;   // treat boost
    public DateTime DropsUntilUtc { get; set; } = DateTime.MinValue;   // Pump drops
    public string BellBar { get; set; } = "";                           // the feeding bell: an extra bonus on top of one bar's, for 15 minutes
    public float BellPct { get; set; }
    public DateTime BellUntilUtc { get; set; } = DateTime.MinValue;
    public DateTime MuskUntilUtc { get; set; } = DateTime.MinValue;   // wearing Velvet musk until (farmer care gives half as much again)
    public float TreatPct { get; set; }                                 // a treat you bought: its own bonus, for a while (not your bars)
    public DateTime TreatUntilUtc { get; set; } = DateTime.MinValue;
    public DateTime? FullSinceUtc { get; set; }   // when every bottle became full (spoils 72 h later)
    public bool Spoiled { get; set; }             // bottles have gone bad: dump them before anything else
    public float Taint { get; set; }              // off taste left from dumping (0-100); one grade lower while it lasts
    public DateTime QualityTreatReadyUtc { get; set; } = DateTime.MinValue;   // next quality treat allowed

    // A bull's seed: works like milk (vials instead of bottles, a tenth the size), with the same needs feeding it
    public float Seed { get; set; }                      // oz waiting to be milked (across all your vials)
    public DateTime? SeedFullSinceUtc { get; set; }      // when every vial became full (spoils like milk)
    public bool SeedSpoiled { get; set; }
    public DateTime? SeedLastMilkedUtc { get; set; }     // freshness: the seed grade slips after days without milking
    public float SeedTaint { get; set; }                 // off taste from dumping seed: one seed grade lower while it lasts
    public DateTime LastTickUtc { get; set; } = DateTime.UtcNow;
}

[Serializable]
public class Order
{
    public int Id { get; set; }
    public string Customer { get; set; } = "";
    public int Oz { get; set; }
    public int MinGrade { get; set; }
    public int Coins { get; set; }
    public int Xp { get; set; }
}

[Serializable]
public class FarmStats
{
    public float TotalOz { get; set; }
    public float TotalSeedOz { get; set; }
    public int StallSessions { get; set; }
    public int HandSessions { get; set; }
    public int OrdersFilled { get; set; }
    public int BottlesSold { get; set; }
    public int CoinsEarned { get; set; }
    public int CareTasks { get; set; }
    public int BestGrade { get; set; } = -1;
    public int BestStallTier { get; set; }            // best stall tier you've upgraded to (network dairies keep stalls on the server)
    public float BestSessionOz { get; set; }
    public int DailiesDone { get; set; }
    public int TimesDumped { get; set; }
    public float OzDumped { get; set; }
    public int TimesBred { get; set; }                // as a cow: times a bull bred you in a scene
    public int Calves { get; set; }                   // as a cow: births seen by this plugin (Corruption's own list may know more)
    public int CowsBred { get; set; }                 // as a bull: times you bred a cow in a scene
}

/// <summary>A batch of baked goods in progress: Count to make, Done so far, Elapsed seconds into the current one.</summary>
public sealed class BakeJob
{
    public string Recipe { get; set; } = "";
    public int Count { get; set; }
    public int Done { get; set; }
    public float Elapsed { get; set; }
    public int Borrowed { get; set; }   // (older builds) ingredients taken from the dairy pantry for this job
    public Dictionary<string, int> BorrowedBy { get; set; } = new();   // ingredients taken from the dairy pantry, by kind (leftovers go back)
}
