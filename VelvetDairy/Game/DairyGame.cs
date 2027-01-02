using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using VelvetDairy.Network;

namespace VelvetDairy.Game;

public enum SessionKind { Stall, Hand }

/// <summary>A milking in progress.</summary>
public sealed class Session
{
    public SessionKind Kind;
    public Stall? Stall;
    public Farmhand? Hand;
    public int Grade;
    public float Extracted;        // oz taken from you so far
    public float StartMilk;        // how full you were at the start (for the progress bar)
    public int SeedGrade;          // a bull: seed grade for this milking
    public float ExtractedSeed;    // seed taken so far
    public float StartSeed;
    public double Started;
    public double LastActivity;    // last stroke (hand) or last second seated (stall)
    public int Strokes;

    // What's collected per oz taken: the stall's tier (or hand milking). Grade raises the price per oz instead (and how
    // fast milk is drawn); it used to multiply the amount too, which paid grade twice.
    public float Yield => Kind == SessionKind.Hand ? Catalog.HandYield : Catalog.StallYield[Math.Clamp(Stall?.Tier ?? 1, 1, 4)];
    public float SeedYield => Yield;
    // Milk and seed are drawn at the same time at their own speeds; the bar follows whichever is further from empty
    // (the one that takes longest), so it only fills when you're fully milked out.
    public float Progress
    {
        get
        {
            var milk = StartMilk > 0.001f ? Math.Clamp(Extracted / StartMilk, 0f, 1f) : 1f;
            var seed = StartSeed > 0.0001f ? Math.Clamp(ExtractedSeed / StartSeed, 0f, 1f) : 1f;
            return Math.Min(milk, seed);
        }
    }
}

/// <summary>Where you are right now, refreshed every frame.</summary>
/// <summary>Where you are. InDairy is your own dairy, or (Guest) a public dairy you're visiting.</summary>
public readonly record struct Whereabouts(bool LoggedIn, bool InHouse, bool InDairy, bool Seated, Stall? AtStall, string Why, bool Guest = false);

/// <summary>Live readout of a farmhand for the Dairy tab (so you can see what the plugin sees).</summary>
public readonly record struct FarmhandSight(bool Present, float Distance, ushort Emote, bool TargetingYou);

public sealed partial class DairyGame
{
    private readonly Plugin plugin;
    private FarmSave F => plugin.Config.Farm;
    private CowState Cow => F.Cow;

    public Session? Active { get; private set; }
    public Whereabouts Where { get; private set; }

    /// <summary>
    /// Somewhere the HUD is for (with "only in a dairy" on): in your dairy, in one you're visiting, or while
    /// something is going on (being milked, a breeding scene).
    /// </summary>
    /// <summary>
    /// Where the HUD shows with "Only while I'm in a dairy": in a dairy (yours, or a public one you're visiting), and
    /// nowhere else, even when you're full or being milked by hand elsewhere.
    /// </summary>
    public bool HudPlaceNow => Where.InDairy;
    public event Action<string, int>? Toast;   // message, kind (0 info, 1 good, 2 warn)
    public event Action? Stroked;              // a farmhand stroke drew milk (for the squirt sound)

    private const float BaseRate = 0.08f;  // oz per minute with every need full, before bonuses and the Milk speed setting (0.14 before 0.9.97)
    private double now;
    private bool autoHold;                  // after a stall milking, wait for half a bottle before it starts again
    private int spoilWarned;                // 0 none, 1 warned at 24 h left, 2 warned at 2 h left
    private double simAccum;
    private bool caughtUp;
    private readonly Random rng = new();

    // Farmhand watching
    private readonly Dictionary<string, ushort> lastEmote = new();
    private readonly Dictionary<string, double> lastStroke = new();
    private double nextScan;
    private readonly Dictionary<string, IPlayerCharacter?> handObjects = new();
    private double nextTestStroke;

    public DairyGame(Plugin plugin)
    {
        this.plugin = plugin;
    }

    // =================================================================
    // Derived numbers
    // =================================================================

    /// <summary>Your cow level (the main one: it unlocks the shop and speeds up milk).</summary>
    public int Level => Leveling.FromXp(F.Xp).Level;

    /// <summary>Each role levels on its own; switching or adding roles never loses any of it.</summary>
    public int FarmerLevel => Leveling.FromXp(F.FarmerXp).Level;
    public int BullLevel => Leveling.FromXp(F.BullXp).Level;

    // ----- Settings only the developer can change; everyone else always gets the normal game -----
    public bool Dev => plugin.Dev;
    public float MilkSpeed => Dev ? F.MilkSpeed : 1f;
    public bool Paused => Dev && F.Paused;
    public bool AutoStall => !Dev || F.AutoStall;
    /// <summary>How close to a stall's seat you must be sitting. Tight, so sitting next to it doesn't count.</summary>
    public float StallRange => Dev ? F.StallRange : 0.9f;
    public float HandRange => Dev ? F.HandRange : 3f;
    public bool HandNeedsTarget => !Dev || F.HandNeedsTarget;

    // =================================================================
    // Network mode: when the Eorzea Milkers Network is up, your dairy is the one you belong to on the server
    // (as its owner, or invited as a farmer, cow or bull). Without the network everything runs locally as before.
    // =================================================================

    public NetClient Net => plugin.Net;

    /// <summary>The game uses the network's dairies, roles and stalls.</summary>
    public bool Networked => F.NetEnabled && (F.NetMember != null || (Net.Api != null && Net.Last != null));

    /// <summary>In a dairy on the network: farmers feed you from its bin (alone or off the network, you feed yourself).</summary>
    public bool InNetDairy => Networked && F.NetMember != null;

    /// <summary>Your dairy on the network (kept in the save so it still works if the server is briefly unreachable).</summary>
    public NetMember? Member => Networked ? F.NetMember : null;

    /// <summary>Your role: owner's play role or what you were invited as. Locally everyone is a cow.</summary>
    /// <summary>Your roles in your dairy (several at once). Locally, and before joining a dairy, you're a cow.</summary>
    public List<string> MyRoles => !Networked || F.NetMember == null ? new List<string> { "cow" } : Roles.From(F.NetMember.Roles, F.NetMember.Role);

    public bool Has(string role) => MyRoles.Contains(role);

    /// <summary>"Cow + Farmer" etc.</summary>
    public string Role => Roles.Text(MyRoles);
    public bool IsOwner => !Networked || F.NetMember?.IsOwner == true;
    public bool IsCow => Has("cow");
    public bool IsFarmer => Has("farmer");
    public bool CanInvite => Networked && F.NetMember != null && (F.NetMember.IsOwner || IsFarmer);

    /// <summary>Only cows make and give milk. Bulls and farmers keep their needs but have no bottle (yet).</summary>
    public bool ProducesMilk => IsCow;

    public string DairyName => Networked ? F.NetMember?.Dairy ?? "" : F.Dairy?.Name ?? "";

    private List<Stall> netStalls = new();
    private List<Farmhand> netFarmers = new();

    /// <summary>The stalls you can use: your dairy's (set up by its owner) on the network, your own locally.</summary>
    public List<Stall> Stalls => Networked ? netStalls : F.Stalls!;

    /// <summary>Who can hand milk you: your dairy's farmers on the network, your registered farmhands locally. Plus the dev test farmhand.</summary>
    /// <summary>The farmers who can milk and care for you here (never anyone you've blocked).</summary>
    public List<Farmhand> Farmhands
    {
        get
        {
            var all = Networked ? (Where.Guest ? GuestFarmhands : netFarmers) : F.Farmhands!;
            return BlockList.Count == 0 ? all : all.Where(f => f.IsTest || !IsBlocked(f.Name, f.WorldId, f.WorldName)).ToList();
        }
    }

    /// <summary>Server told us our membership (every heartbeat).</summary>
    public void OnMembership(MembershipInfo? m)
    {
        var before = F.NetMember;
        if (m == null)
        {
            if (before != null)
            {
                F.NetMember = null;
                netStalls = new List<Stall>();
                netFarmers = Dev ? F.Farmhands!.Where(f => f.IsTest).ToList() : new List<Farmhand>();
                Stop("You're no longer in a dairy.");
                plugin.SaveConfig();
            }

            return;
        }

        if (before != null && before.DairyId == m.DairyId && before.Level != m.Level)
        {
            if (m.Level > before.Level) Say($"{m.Dairy} reached dairy level {m.Level}!", 1);
            before.Level = m.Level;
            plugin.SaveConfig();
        }

        // Playing in another of your dairies now (switched, or walked into it): its stalls and members come next
        if (before != null && before.DairyId != m.DairyId)
        {
            Stop();
            netStalls = new List<Stall>();
            Say($"You're playing in {m.Dairy} now.", 1);
            Net.Poke();
        }

        var roles = m.AllRoles;
        if (before == null || before.DairyId != m.DairyId || !before.Roles.SequenceEqual(roles) || before.IsOwner != m.IsOwner || before.Dairy != m.Dairy)
        {
            F.NetMember = new NetMember
            {
                DairyId = m.DairyId, Dairy = m.Dairy, Role = m.Role, Roles = roles, IsOwner = m.IsOwner, Level = m.Level,
                HouseId = before?.DairyId == m.DairyId ? before.HouseId : "",
            };
            if (before != null && before.DairyId == m.DairyId && !before.Roles.SequenceEqual(roles)) Say($"Your roles at {m.Dairy}: {Roles.Text(roles)}.", 1);
            if (!Producer) Stop();
            plugin.SaveConfig();
        }
    }

    /// <summary>Your dairy's details: address, stalls and members (farmers become your hand milkers).</summary>
    public void OnMyDairy(MyDairyReply? r)
    {
        if (r?.Dairy == null || F.NetMember == null) return;
        if (F.NetMember.HouseId != r.Dairy.HouseId || !SameArea(F.NetMember.Area, r.Dairy.Area) || !SameArea(F.NetMember.PrivateArea, r.Dairy.PrivateArea))
        {
            F.NetMember.HouseId = r.Dairy.HouseId;
            F.NetMember.Area = r.Dairy.Area;
            F.NetMember.PrivateArea = r.Dairy.PrivateArea;
            plugin.SaveConfig();
        }

        // Keep the same Stall objects where possible so a running session isn't cut off by a refresh
        var stalls = new List<Stall>();
        foreach (var si in r.Stalls)
        {
            var s = netStalls.FirstOrDefault(x => x.Id == si.Id) ?? new Stall { Id = si.Id };
            s.Name = si.Name;
            s.X = si.X;
            s.Y = si.Y;
            s.Z = si.Z;
            s.Tier = Math.Clamp(si.Tier, 1, 4);
            // A clean only ever moves forward: never let a slow reply undo one we just did
            s.CleanUntil = Math.Max(si.CleanUntil, s.CleanUntil);
            SyncUse(s, si);
            s.Breed = si.Breed;
            s.Loaded = si.Loaded;
            stalls.Add(s);
        }

        netStalls = stalls;

        var me = Plugin.ObjectTable.LocalPlayer;
        var myName = me?.Name.TextValue ?? "";
        var farmers = new List<Farmhand>();
        foreach (var m in r.Members.Where(m => m.Has("farmer") && !m.Name.Equals(myName, StringComparison.OrdinalIgnoreCase)))
        {
            var fh = netFarmers.FirstOrDefault(f => !f.IsTest && f.Name == m.Name && f.WorldName == m.World)
                     ?? new Farmhand { Name = m.Name, WorldName = m.World, WorldId = LookupWorld(m.World) };
            farmers.Add(fh);
        }

        if (Dev) farmers.AddRange(F.Farmhands!.Where(f => f.IsTest));
        netFarmers = farmers;
    }

    private static uint LookupWorld(string name)
    {
        foreach (var w in Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>())
            if (w.Name.ExtractText().Equals(name, StringComparison.OrdinalIgnoreCase)) return w.RowId;
        return 0;
    }

    /// <summary>Messages from other parts of the plugin (network results).</summary>
    public void Notify(string text, int kind)
    {
        if (kind == 2) Fail(text);
        else Say(text, kind);
    }

    /// <summary>Applies coins, milk and notices the server was holding for you.</summary>
    public void ApplyInbox(List<InboxItem> items)
    {
        foreach (var i in items)
        {
            switch (i.Kind)
            {
                case "payout":
                    // Grade 2: game-made pay for a cow or bull (a contract share, a weekly award): no farmer xp
                    if (i.Grade == 2)
                    {
                        Earn(i.Coins);
                        if (i.Note.Length > 0) Say($"{i.Note} +{i.Coins:N0} coins.", 1);
                        break;
                    }

                    // Payouts from farmer work: hand milking shares (game-made, grade 1) and coins from other players
                    if (i.Grade == 1) Earn(i.Coins);
                    else Receive(i.Coins);
                    AddFarmerXp(Math.Max(5, i.Coins / 8));
                    break;
                case "refund":
                    F.Coins += i.Coins;
                    break;
                case "musk":
                    // A farmer put Velvet musk on you: their care gives half as much again for this many minutes (oz)
                    Cow.MuskUntilUtc = DateTime.UtcNow.AddMinutes(Math.Clamp(i.Oz, 1, 240));
                    break;
                case "groom":
                    // A farmer groomed you: a little Happy and a little Comfy, each for 20 minutes (a bigger bonus already
                    // going is kept, and its 20 minutes start again)
                    if (Producer)
                    {
                        // Grade 1: the farmer's dairy has Silk brushes (a lab find)
                        TakeBonus("Happy", Musked(i.Grade == 1 ? Catalog.SilkGroomHappy : Catalog.GroomHappy));
                        TakeBonus("Comfy", Musked(i.Grade == 1 ? Catalog.SilkGroomComfy : Catalog.GroomComfy));
                    }

                    break;
                case "watered":
                    // A farmer brought you water: Watered for 20 minutes (a bigger bonus already going is kept)
                    if (Producer)
                    {
                        TakeBonus("Watered", Musked(i.Grade == 1 ? Catalog.SpringWater : Catalog.FarmerWater));   // 1: Spring water (a lab find)
                        Cow.WaterReadyUtc = DateTime.UtcNow.AddMinutes(Catalog.NeedCooldownMinutes);
                    }

                    break;
                case "milk":
                    F.Tank![0] += i.Oz;   // milk is just milk now
                    break;
                case "botmilk":
                    // Dev server: the test farmer bot hand milks you (no character to watch, so it runs like the test farmhand)
                    if (Channel.Dev && Active == null && Producer)
                    {
                        var botName = i.Note.Contains(" comes over") ? i.Note[..i.Note.IndexOf(" comes over", StringComparison.Ordinal)] : "Hank Bot";
                        var hank = new Farmhand { Name = botName, IsTest = true };
                        if (HandProblem(hank) == null) StartHand(hank);
                    }

                    break;
                case "binfed":
                    // A farmer fed you from the dairy's feed bin: your Fed bar (a bigger bonus already going is kept)
                    var binId = i.Grade >= 0 && i.Grade < Catalog.BinOrder.Length ? Catalog.BinOrder[i.Grade] : "hay";
                    if (Producer && Catalog.FeedById(binId) is { } feed)
                    {
                        Cow.FedReadyUtc = DateTime.UtcNow.AddMinutes(Catalog.NeedCooldownMinutes);
                        TakeBonus("Fed", Musked(feed.Fed));
                    }

                    if (Has("bull")) AddBullXp(Catalog.FedBullXp);
                    break;
                case "fed":
                    // A farmer fed you something from the dairy shelf: cows get its treat, bulls some bull xp
                    var fedId = i.Grade >= 0 && i.Grade < Catalog.ShelfOrder.Length ? Catalog.ShelfOrder[i.Grade] : "";
                    if (Producer && Catalog.FeedById(fedId) is { } treat) ApplyTreat(treat);
                    if (Has("bull")) AddBullXp(Catalog.FedBullXp);
                    break;
            }

            // Dev server: what the test bots do goes in chat ("[Eorzea Milkers] Hank Bot fed you ..."); their own log lines only there
            if (Channel.Dev && i.Note.Length > 0 && (i.Kind == "botlog" || System.Text.RegularExpressions.Regex.IsMatch(i.Note, @"^\w+ Bot\b")))
                Plugin.ChatGui.Print($"[Eorzea Milkers] {i.Note}");
            if (i.Kind == "botlog") continue;
            Say(i.Note.Length > 0 ? i.Note : $"Network: {i.Kind}.", i.Kind == "notice" ? 0 : 1);
        }

        if (items.Count > 0) plugin.SaveConfig();
    }
    public int BottleTier => Math.Min(Catalog.BottleSizes.Length - 1, 1 + Owned("bottle"));
    public float BottleSize => Catalog.BottleSizes[BottleTier];
    public string BottleName => Catalog.BottleNames[BottleTier];
    public int BottleCount => 1 + Math.Min(Owned("rack"), Catalog.UpgradeById("rack")?.MaxLevel ?? 3);
    public float Capacity => BottleSize * BottleCount;
    public int FullBottles => Math.Min(BottleCount, (int)((Cow.Milk + 0.01f) / BottleSize));
    public TimeSpan BoostLeft => Cow.BoostUntilUtc > DateTime.UtcNow ? Cow.BoostUntilUtc - DateTime.UtcNow : TimeSpan.Zero;
    public bool Contented => Cow.Hunger > 0 && Cow.FedBonus > 0 && Cow.Thirst > 0 && Cow.WaterBonus > 0 && Cow.Comfort > 0 && Cow.ComfortBonus > 0 && Cow.Mood > 0 && Cow.HappyBonus > 0;
    public bool Spoiled => Cow.Spoiled;

    /// <summary>How long until full bottles spoil, or null if they aren't all full.</summary>
    public TimeSpan? SpoilsIn => Cow.Spoiled || Cow.FullSinceUtc == null ? null
        : Cow.FullSinceUtc.Value.AddHours(SpoilHours) - DateTime.UtcNow;
    /// <summary>
    /// How many levels of an upgrade you have. Since 0.9.99 cow, bull and shared upgrades are free rewards: you have every
    /// level your level has reached. Farmer tanks (and the solo stall kit) are still bought.
    /// </summary>
    public int Owned(string upgrade)
    {
        var u = Catalog.UpgradeById(upgrade);
        if (u == null || !u.LevelReward) return F.Upgrades.GetValueOrDefault(upgrade);
        if ((u.Bull && !IsBull) || (u.Cow && !IsCow) || (!u.Bull && !u.Cow && !Producer)) return 0;
        var lvl = UnlockLevel(u);
        return u.Unlocks.Count(l => l <= lvl);
    }
    public int Count(string item) => F.Pantry.GetValueOrDefault(item);
    public float NeedsAverage => (Cow.Hunger + Cow.Thirst + Cow.Comfort + Cow.Mood) / 4f;
    public int CurrentGrade => Grades.For(Cow, false, F.Quality);
    public int GradeCap => Grades.Cap(F.Quality);
    public int GradeSlip => Grades.Slip(Cow);
    public DateTime? NextSlipUtc => Grades.NextSlipUtc(Cow);
    public TimeSpan FreshHoldLeft => Cow.FreshHoldUntilUtc > DateTime.UtcNow ? Cow.FreshHoldUntilUtc - DateTime.UtcNow : TimeSpan.Zero;
    /// <summary>The Comfy bonus resting gives you with what you own.</summary>
    public float ComfyNow => (Owned("cushion") > 0 ? Catalog.ComfyCushion : Catalog.ComfyBonus) + (Owned("lavender") > 0 ? Catalog.ComfyLavender : 0);
    public bool Overfull => Cow.Milk >= Capacity - 0.01f;
    public int MaxStalls => Networked ? Net.Progress?.StallSlots ?? 16 : 1 + Owned("stallkit");
    public float PriceBonus => 1f + (Owned("ribbon") > 0 ? 0.05f : 0) + (Owned("cap") > 0 ? 0.10f : 0) +
                               (Owned("halter") > 0 ? 0.03f : 0) + (Owned("velvetbell") > 0 ? 0.05f : 0) + (Owned("velvetchamp") > 0 ? 0.10f : 0) +
                               (Owned("heirloombell") > 0 ? 0.03f : 0) + (Owned("royalhalter") > 0 ? 0.03f : 0);

    /// <summary>Cow level 100 with the Velvet crown, or farmer level 100: a crown on the HUD and in the member list.</summary>
    public bool Crowned => Owned("crown") > 0 || FarmerLevel >= 100;

    /// <summary>Treat milk boosts in minutes, with Sweet tooth (+15%).</summary>
    public int BoostFor(FeedItem item) => Owned("sweettooth") > 0 ? (int)Math.Round(item.BoostMinutes * 1.15f) : item.BoostMinutes;

    /// <summary>Baking speed: farmer level 85 bakes everything 20% faster.</summary>
    public float BakeFactor => FarmerLevel >= 85 ? 0.8f : 1f;

    /// <summary>Hours full bottles keep before spoiling (Cooling mist makes it 96).</summary>
    public double SpoilHours => Owned("mist") > 0 ? 96 : Catalog.SpoilHours;
    public float TankTotal => F.Tank!.Sum();

    // =================================================================
    // Pay: the dairy pays cows per oz the moment they're milked
    // =================================================================

    /// <summary>The dairy's level raises pay 2% a level (on the network).</summary>
    public float DairyPayBonus => Networked ? Net.Progress?.PayBonus ?? 1f : 1f;

    /// <summary>Coins per oz for milk of this grade.</summary>
    /// <summary>Pay per ounce: milk with your cow wearables, seed (×10 elsewhere) with your bull wearables.</summary>
    public float PayRate(int grade, bool seed = false) =>
        Grades.All[Math.Clamp(grade, 0, Grades.Count - 1)].Price * (seed ? SeedPayBonus : PriceBonus) * DairyPayBonus;

    /// <summary>Farmers and owners carry jugs from the dairy's tank and deliver them; cows just get milked.</summary>
    public bool CanCarry => Networked && F.NetMember != null && (F.NetMember.IsOwner || IsFarmer);

    // ----- The feeding bell -----

    /// <summary>Farmers and the owner can ring it in their own dairy, once an hour.</summary>
    public bool CanRingBell => CanCarry && Where.InDairy && !Where.Guest && Wake == Wakefulness.Awake && BellWait <= TimeSpan.Zero;

    /// <summary>How long until the dairy's bell can ring again (it rings once an hour).</summary>
    public TimeSpan BellWait
    {
        get
        {
            var ready = Net.Progress?.Bell?.ReadyAt ?? 0;
            var left = ready - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return left > 0 ? TimeSpan.FromSeconds(left) : TimeSpan.Zero;
        }
    }

    /// <summary>Why the bell can't ring right now (for the greyed-out button), or null.</summary>
    public string? BellProblem()
    {
        if (!CanCarry) return "Farmers and the owner ring the feeding bell.";
        if (!Where.InDairy || Where.Guest) return "Ring it from inside your dairy.";
        if (BellWait > TimeSpan.Zero)
        {
            var b = Net.Progress?.Bell;
            var ago = b != null && b.At > 0 ? Math.Max(1, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - b.At) / 60) : 0;
            return (b != null && b.By.Length > 0 ? $"{b.By} rang it {ago} min ago. " : "") + $"It can ring again in {Wait(BellWait)}.";
        }

        if (Wake != Wakefulness.Awake) return "You've been idle: move or do something first.";
        return null;
    }

    /// <summary>Ring the dairy's feeding bell: everyone in the dairy hears it, and each cow and bull picks a bar to fill.</summary>
    public void RingFeedingBell()
    {
        if (BellProblem() is { } why)
        {
            Fail(why);
            return;
        }

        Touch();
        Diag.Info("bell", "Rang the feeding bell (in the dairy, active)");
        Net.RingBell(() =>
        {
            // Grey the button right away (the next dairy refresh confirms it)
            if (Net.Progress != null)
            {
                var t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Net.Progress.Bell = new BellInfo { By = Plugin.ObjectTable.LocalPlayer?.Name.TextValue ?? "", At = t, ReadyAt = t + 3600 };
            }
            Say("You ring the feeding bell. Everyone in the dairy comes running. +10 farmer xp", 1);
            AddFarmerXp(10);
            HeardFeedingBell(Plugin.ObjectTable.LocalPlayer?.Name.TextValue ?? "You");
        }, e => Fail(e));
    }

    /// <summary>The bell rang in the dairy you're in: cows and bulls get the pop-up (with the bell); others just hear it.</summary>
    private void HeardFeedingBell(string by)
    {
        if (ProducesMilk || ProducesSeed) plugin.FeedingBell.Show(by);
        else plugin.Sounds.Play("feedbell.wav");
    }

    /// <summary>Feeding time: an extra bonus on top of one bar of your choice, for 15 minutes.</summary>
    public float BarValue(string bar) => bar switch { "Fed" => Cow.Hunger, "Watered" => Cow.Thirst, "Comfy" => Cow.Comfort, _ => Cow.Mood };
    public float BonusOf(string bar) => bar switch { "Fed" => Cow.FedBonus, "Watered" => Cow.WaterBonus, "Comfy" => Cow.ComfortBonus, _ => Cow.HappyBonus };

    /// <summary>Can this bonus be had now: none going, or it's bigger than the one going.</summary>
    public bool CanTakeBonus(string bar, float offered) => !BonusBlocks(NeedMinutesLeft(BarValue(bar)), BonusOf(bar), offered);

    /// <summary>
    /// Gets a bonus for 20 minutes, if it can: nothing going, or bigger than what's going (which it replaces). A bonus
    /// never goes on top of another. Returns whether it took.
    /// </summary>
    public bool TakeBonus(string bar, float offered)
    {
        if (offered <= 0 || !CanTakeBonus(bar, offered)) return false;
        switch (bar)
        {
            case "Fed": Cow.Hunger = 100; Cow.FedBonus = offered; break;
            case "Watered": Cow.Thirst = 100; Cow.WaterBonus = offered; break;
            case "Comfy": Cow.Comfort = 100; Cow.ComfortBonus = offered; break;
            default: Cow.Mood = 100; Cow.HappyBonus = offered; break;
        }

        return true;
    }

    /// <summary>The feeding bell: the extra % it adds on top of each bar's bonus.</summary>
    public float BellBonus(string bar) => bar switch { "Fed" => 0.12f, "Watered" => 0.06f, "Comfy" => ComfyNow, _ => 0.08f };

    public void ClaimFeeding(string bar)
    {
        // The bell always adds: its bonus goes on top of whatever that bar has, for 15 minutes. It also fills that bar
        // (fed, watered, rested or happy again), keeping the bonus the bar already had
        Touch();
        switch (bar)
        {
            case "Fed": Cow.Hunger = 100; break;
            case "Watered": Cow.Thirst = 100; break;
            case "Comfy": Cow.Comfort = 100; break;
            default: Cow.Mood = 100; break;
        }

        Cow.BellBar = bar;
        Cow.BellPct = BellBonus(bar);
        var bellMins = LabFound("bellrope") ? Catalog.BellRopeMinutes : Catalog.BellMinutes;   // Velvet bell rope (a lab find)
        Cow.BellUntilUtc = DateTime.UtcNow.AddMinutes(bellMins);
        CareDone($"Feeding time: your {bar} bar is full, with +{Cow.BellPct * 100:0}% on top for {bellMins} minutes.");
    }

    /// <summary>How much milk you can carry: your farmer tank (bought in the Shop, like a cow's bottles).</summary>
    public int FarmerTankTier => Math.Min(Owned("farmtank"), Catalog.FarmerTankSizes.Length - 1);
    public string FarmerTankName => Catalog.FarmerTankNames[FarmerTankTier];
    public int MaxCarry => Catalog.FarmerTankSizes[FarmerTankTier];
    public float Carried => F.Tank!.Sum();

    public string? TakeJugProblem(int oz)
    {
        if (Blocked() != null) return Blocked();
        if (!CanCarry) return "Only farmers and the owner fill jugs from the dairy tank.";
        if (!AtHome) return "Go to your dairy to fill jugs from its tank.";
        if (Carried + oz > MaxCarry) return $"Your {FarmerTankName.ToLowerInvariant()} holds {Units.Oz(MaxCarry)}. Buy a bigger farmer tank in the Shop.";
        var inTank = Net.Progress?.Tank?.Total ?? 0;
        if (inTank < oz) return $"The tank has {Units.Oz(inTank, "0.#")}.";
        if (Rules is { MilkDay: >= 0 } r && oz > r.MilkLeft + 0.05f)
            return r.MilkDay == 0 ? "Your dairy's owner doesn't let you take milk from the tank." : $"Your dairy's owner lets you take {Units.Oz(r.MilkDay, "0.#")} of milk a day: {Units.Oz(r.MilkLeft, "0.#")} left today.";
        return null;
    }

    /// <summary>The owner's tank rules for you today (null: you're the owner, or not a farmer).</summary>
    public Allowance? Rules => Net.Mine?.You?.Allowance;

    /// <summary>Where the owner lets your milk go (null: fine).</summary>
    public string? RuleMilkTo(string where)
    {
        var r = Rules;
        if (r == null) return null;
        return where switch
        {
            "contract" when !r.ToContract => "Your dairy's owner doesn't let you ship milk to the contract.",
            "orders" when !r.ToOrders => "Your dairy's owner doesn't let you fill other dairies' orders.",
            "drops" when !r.ToDrops => "Your dairy's owner doesn't let you drop milk off at other dairies.",
            _ => null,
        };
    }

    /// <summary>Whether the owner lets you use this much seed today (null: fine).</summary>
    public string? RuleSeed(float oz, bool delivery = false)
    {
        var r = Rules;
        if (r == null) return null;
        if (delivery && !r.SeedDrops) return "Your dairy's owner hasn't let you deliver its seed to other dairies.";
        if (r.SeedDay >= 0 && oz > r.SeedLeft + 0.05f)
            return r.SeedDay == 0 ? "Your dairy's owner doesn't let you use seed from the tank." : $"Your dairy's owner lets you use {Units.Oz(r.SeedDay, "0.#")} of seed a day: {Units.Oz(r.SeedLeft, "0.#")} left today.";
        return null;
    }

    // Filling jugs takes time since 0.9.99: Catalog.JugFillPerSecond oz a second (twice that with Churn oil). Stay in the dairy.
    private int fillOz;
    private double fillStart, fillSeconds;

    public bool FillingJugs => fillOz > 0;
    public float FillProgress => fillOz > 0 && fillSeconds > 0 ? (float)Math.Clamp((now - fillStart) / fillSeconds, 0, 1) : 0;
    public int FillingOz => fillOz;
    public float JugFillRate => Catalog.JugFillPerSecond * (F.OilUntilUtc > DateTime.UtcNow ? 2f : 1f);

    public void TakeJug(int oz)
    {
        var p = FillingJugs ? "Your jugs are already filling." : TakeJugProblem(oz);
        if (p != null)
        {
            Fail(p);
            return;
        }

        Touch();
        fillOz = oz;
        fillStart = now;
        fillSeconds = oz / JugFillRate;
        Say($"Filling {Units.Oz(oz)} from the dairy tank: {Wait(TimeSpan.FromSeconds(fillSeconds))}. Stay in the dairy.", 0);
    }

    public void CancelFill(string? why = null)
    {
        if (fillOz <= 0) return;
        fillOz = 0;
        if (why != null) Fail(why);
    }

    /// <summary>Called each frame: finishes a fill once its time is up (and stops it if you leave the dairy).</summary>
    private void TickFill()
    {
        if (fillOz <= 0) return;
        if (!AtHome)
        {
            CancelFill("You left the dairy, so your jugs stopped filling.");
            return;
        }

        Touch();
        if (now - fillStart < fillSeconds) return;
        var oz = fillOz;
        fillOz = 0;
        Net.TakeFromTank(0, oz, r =>
        {
            F.Tank![0] += r.Oz;
            AddFarmerXp(Math.Max(1, r.Oz / 4));
            plugin.SaveConfig();
            Say($"Filled {Units.Oz(r.Oz)} from the dairy tank ({Units.Oz(r.Left, "0.#")} left).", 1);
        }, e => Fail(e));
    }

    // ----- Weekly creamery contract -----

    public float TankOz => Net.Progress?.Tank?.Total ?? 0;

    /// <summary>How much "Fill up" takes: whatever fits in your farmer tank, as much as the dairy tank has.</summary>
    public int FillUpOz => (int)Math.Floor(Math.Min(Math.Min(MaxCarry - Carried, TankOz), Rules is { MilkDay: >= 0 } r ? r.MilkLeft : float.MaxValue) + 0.001f);

    /// <summary>The Grand Creameries (up to 3, set by the developer), where contract milk is delivered: any of them will do.</summary>
    public List<CreameryInfo> Creameries => Net.Last?.Creameries ?? (Net.Last?.Creamery is { } one ? new List<CreameryInfo> { one } : new List<CreameryInfo>());

    /// <summary>The first Grand Creamery, if any.</summary>
    public CreameryInfo? Creamery => Creameries.FirstOrDefault();

    /// <summary>The Grand Creamery you're standing at right now, if any.</summary>
    public CreameryInfo? CreameryHere
    {
        get
        {
            var me = Plugin.ObjectTable.LocalPlayer;
            if (me == null) return null;
            return Creameries.FirstOrDefault(c => Plugin.ClientState.TerritoryType == c.Territory && Vector3.Distance(me.Position, new Vector3(c.X, c.Y, c.Z)) <= c.Radius);
        }
    }

    /// <summary>At a Grand Creamery: who else is there on any world, and today's deliveries there (from the last heartbeat).</summary>
    public CreameryNow? CreameryNow => AtCreamery && Net.Last?.CreameryHere is { } c && c.Slot == CreameryHere!.Slot ? c : null;

    /// <summary>Standing at a Grand Creamery right now.</summary>
    public bool AtCreamery => CreameryHere != null;

    private bool wasAtCreamery;

    private void WatchCreamery()
    {
        var at = AtCreamery;
        if (at && !wasAtCreamery)
        {
            Net.Poke();   // let the server know right away
            if (CanCarry) Say($"You're at {CreameryHere!.Name}. Ship your jugs on Dairy > Contract.", 0);
        }

        wasAtCreamery = at;
    }

    public string? ShipProblem(int oz)
    {
        var c = Net.Progress?.Contract;
        if (Blocked() != null) return Blocked();
        if (c == null) return "Loading the contract...";
        if (c.Completed) return "This week's contract is done.";
        if (!CanCarry) return "Farmers and the owner ship milk to the contract.";
        if (RuleMilkTo("contract") is { } rule) return rule;
        if (Creameries is { Count: > 0 } crs)
        {
            if (!AtCreamery)
                return crs.Count == 1 ? $"Bring your jugs to {crs[0].Name} ({crs[0].Zone}) to ship them." : "Bring your jugs to a Grand Creamery to ship them: " + string.Join(", ", crs.Select(c => $"{c.Name} ({c.Zone})")) + ".";
        }
        else if (!AtHome) return "Go to your dairy to ship milk.";
        if (oz < 1) return "Nothing left to ship.";
        if (Carried < oz - 0.01f) return $"You carry {Units.Oz(Carried, "0.#")}. Fill jugs at your dairy (Herd > Farmer > Kitchen).";
        return null;
    }

    /// <summary>Developer: removes a Grand Creamery.</summary>
    public void RemoveCreamery(int slot)
    {
        if (!Dev) return;
        Net.RemoveCreamery(slot, () => Say($"Grand Creamery {slot + 1} removed.", 1), e => Fail(e));
    }

    /// <summary>Developer: sets a Grand Creamery (slot 0-2) where you stand.</summary>
    public void SetCreameryHere(int slot, string name, float radius)
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (!Dev || me == null) return;
        var t = Plugin.ClientState.TerritoryType;
        var zone = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(t)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
        Net.SetCreamery(new
        {
            slot,
            name = string.IsNullOrWhiteSpace(name) ? "The Grand Creamery" : name.Trim(),
            territory = t,
            mapId = Plugin.ClientState.MapId,
            zone,
            x = me.Position.X, y = me.Position.Y, z = me.Position.Z,
            radius,
        }, () => Say($"Grand Creamery {slot + 1} is now here ({zone}).", 1), e => Fail(e));
    }

    public void Ship(int oz)
    {
        var p = ShipProblem(oz);
        if (p != null)
        {
            Fail(p);
            return;
        }

        Touch();
        Net.ShipToContract(0, oz, r =>
        {
            F.DayDelivered++;
            F.DayDeliveredOz += r.Shipped;
            F.Tank![0] = Math.Max(0, F.Tank[0] - r.Shipped);
            AddFarmerXp(Math.Max(1, r.Shipped / 2));
            plugin.SaveConfig();
            Say(r.Finished ? $"Contract finished! The reward goes to {DairyName}." : $"Shipped {Units.Oz(r.Shipped)} to the contract ({Units.Num(r.OzDone, "0")} / {Units.Num(r.OzNeed)} {Units.Unit}).", 1);
        }, e => Fail(e));
    }

    private bool jugsMerged;

    /// <summary>Milk no longer has a grade: jugs carried from before are poured together.</summary>
    private void MergeJugs()
    {
        jugsMerged = true;
        var extra = 0f;
        for (var g = 1; g < F.Tank!.Length; g++) { extra += F.Tank[g]; F.Tank[g] = 0; }
        if (extra <= 0) return;
        F.Tank[0] += extra;
        plugin.SaveConfig();
    }

    /// <summary>Milk people had stored before milk paid at milking time: paid out once, at today's prices.</summary>
    private void PayOutOldStock()
    {
        F.StockPaidOut = true;
        var oz = F.Tank!.Sum();
        if (oz <= 0.01f)
        {
            plugin.SaveConfig();
            return;
        }

        var coins = 0;
        for (var g = 0; g < Grades.Count; g++) coins += (int)Math.Round(F.Tank[g] * Grades.All[g].Price * PriceBonus);
        Array.Clear(F.Tank);
        Receive(coins);
        Say($"Milk now pays when you're milked. The {Units.Oz(oz, "0.#")} you had stored was paid out: +{coins} coins.", 1);
        plugin.SaveConfig();
    }

    private static (ulong Id, long At, bool Lala) lalaCache;

    /// <summary>Your character is a Lalafell (Eorzea Milkers isn't for them). Checked at most once a second.</summary>
    public static bool IsLalafell()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return false;
        var t = Environment.TickCount64;
        if (lalaCache.Id == me.GameObjectId && t - lalaCache.At < 1000) return lalaCache.Lala;
        var lala = IsLalafell(me);
        lalaCache = (me.GameObjectId, t, lala);
        return lala;
    }

    /// <summary>This character is a Lalafell.</summary>
    public static bool IsLalafell(Dalamud.Game.ClientState.Objects.Types.ICharacter c)
    {
        var cz = c.Customize;
        return cz.Length > (int)CustomizeIndex.Race && cz[(int)CustomizeIndex.Race] == 3;
    }

    /// <summary>Null when you can play; otherwise why not.</summary>
    public string? Blocked()
    {
        if (!F.Confirmed18) return "Confirm you're 18+ in Settings to start.";
        if (Plugin.ObjectTable.LocalPlayer == null) return "Not logged in.";
        if (IsLalafell()) return "Eorzea Milkers isn't available for Lalafell characters.";
        if (plugin.BackupSetupNeeded) return "Set up your save backup first (Eorzea Milkers window).";
        return null;
    }

    public sealed record RatePart(string Name, float Multiplier);

    /// <summary>What goes into your milk speed right now, as multipliers.</summary>
    /// <summary>What your level rewards add on top of a bonus while it's going (they used to make bars last longer).</summary>
    public float PerkBonus(string bar) => bar switch
    {
        "Watered" => (Owned("trough") > 0 ? 0.02f : 0f) + (Owned("spring") > 0 ? 0.03f : 0f),
        "Comfy" => Owned("silkcushion") > 0 ? 0.02f : 0f,
        "Happy" => (Owned("bell") > 0 ? 0.01f : 0f) + (Owned("lavender") > 0 ? 0.02f : 0f),
        _ => 0f,
    };

    public List<RatePart> RateParts(bool includeResting = true, bool seed = false)
    {
        var parts = new List<RatePart>();
        if (seed) parts.Add(new RatePart($"Seed (Grade {Grades.Name(SeedGrade)}: {SeedShare * 100:0.#}% of milk speed)", SeedShare));
        if (Cow.Hunger > 0 && Cow.FedBonus > 0) parts.Add(new RatePart("Fed", 1f + Cow.FedBonus));
        if (Cow.Thirst > 0 && Cow.WaterBonus > 0) parts.Add(new RatePart("Watered", 1f + Cow.WaterBonus + PerkBonus("Watered")));
        if (Cow.Comfort > 0 && Cow.ComfortBonus > 0) parts.Add(new RatePart("Comfy", 1f + Cow.ComfortBonus + PerkBonus("Comfy")));
        if (Cow.Mood > 0 && Cow.HappyBonus > 0) parts.Add(new RatePart("Happy", 1f + Cow.HappyBonus + PerkBonus("Happy")));
        var lvl = seed ? BullLevel : Level;
        if (lvl > 1) parts.Add(new RatePart((seed ? "Bull level " : "Level ") + (lvl > Leveling.MilkBonusCap ? $"{lvl} (max bonus)" : $"{lvl}"), 1f + Catalog.LevelBonus * (Math.Min(lvl, Leveling.MilkBonusCap) - 1)));
        if (Contented) parts.Add(new RatePart("Contented (all four bonuses)", 1f + Catalog.ContentBonus));
        if (Networked && Where.InDairy && !Where.Guest) parts.Add(new RatePart("Home pasture (your own dairy)", 1f + Catalog.HomeBonus));
        if (PumpOn) parts.Add(new RatePart("Velvet pump (the whole dairy)", 1f + Catalog.PumpBonus));
        if (SeasonPct > 0) parts.Add(new RatePart("Breeding season (everyone on the network)", 1f + SeasonPct / 100f));
        if (Cow.DropsUntilUtc > DateTime.UtcNow) parts.Add(new RatePart("Pump drops", 1f + Catalog.DropsBonus));
        if (BoostLeft > TimeSpan.Zero) parts.Add(new RatePart("Treat boost", 1f + Catalog.TreatBonus));
        if (Cow.BellUntilUtc > DateTime.UtcNow && Cow.BellPct > 0)
            parts.Add(new RatePart($"Feeding bell ({Cow.BellBar}, {(int)(Cow.BellUntilUtc - DateTime.UtcNow).TotalMinutes + 1}m left)", 1f + Cow.BellPct));
        if (Cow.TreatUntilUtc > DateTime.UtcNow && Cow.TreatPct > 0) parts.Add(new RatePart($"Treat ({TreatLeft.Minutes + 1}m left)", 1f + Cow.TreatPct));
        if (!seed && BredLeft > TimeSpan.Zero) parts.Add(new RatePart($"Bred by {F.BredBy}", 1f + BredBonusNow));
        if (!seed && PregnancyBonus > 0) parts.Add(new RatePart($"Pregnant ({StageName(Preg.Stage)})", 1f + PregnancyBonus));
        if (includeResting && Wake == Wakefulness.Dozing) parts.Add(new RatePart("Dozing (no activity for 15 min)", 0.5f));
        if (includeResting && Wake == Wakefulness.Asleep) parts.Add(new RatePart("Asleep (no activity for 30 min)", 0f));
        if (Tired) parts.Add(new RatePart($"Tired ({TiredHours} h milking today)", 0.5f));
        if (Math.Abs(MilkSpeed - 1f) > 0.01f) parts.Add(new RatePart("Milk speed setting", MilkSpeed));
        return parts;
    }

    /// <summary>oz per minute right now.</summary>
    /// <summary>Milk is coming in right now (the bottle animates drops only then): not asleep, full, paused or blocked.</summary>
    public bool MilkComing => ProducesMilk && !Paused && !Overfull && !Spoiled && Blocked() == null && ProductionPerMinute() > 0;

    /// <summary>All your bonuses together, as one speed: 0.71 = milk (or a bull's seed) comes in 71% faster than a plain level 1 cow's.</summary>
    public float SpeedBonus(bool seed = false) =>
        RateParts(true, seed).Where(p => !p.Name.StartsWith("Seed (", StringComparison.Ordinal)).Aggregate(1f, (r, p) => r * p.Multiplier) - 1f;

    public TimeSpan TreatLeft => Cow.TreatUntilUtc > DateTime.UtcNow ? Cow.TreatUntilUtc - DateTime.UtcNow : TimeSpan.Zero;

    public float ProductionPerMinute() => RateParts().Aggregate(BaseRate, (r, p) => r * p.Multiplier);

    /// <summary>The dairy's Velvet pump is running and you're in your own dairy.</summary>
    /// <summary>The Breeding season's bonus for everyone on the network right now (percent), while it runs.</summary>
    public int SeasonPct => Networked && Net.Last?.Season is { } sb && sb.Until > UnixNow ? sb.Pct : 0;

    /// <summary>Wearing Velvet musk: farmer care on you gives half as much again.</summary>
    public bool MuskOn => Cow.MuskUntilUtc > DateTime.UtcNow;
    public TimeSpan MuskLeft => Left(Cow.MuskUntilUtc);
    private float Musked(float bonus) => MuskOn ? bonus * (1f + Catalog.MuskBoost) : bonus;

    // Care your dairy's lab finds make better (Silk brushes, Spring water)
    public float GroomHappyNow => LabFound("silkbrush") ? Catalog.SilkGroomHappy : Catalog.GroomHappy;
    public float GroomComfyNow => LabFound("silkbrush") ? Catalog.SilkGroomComfy : Catalog.GroomComfy;
    public float WaterNow => LabFound("springwater") ? Catalog.SpringWater : Catalog.FarmerWater;

    /// <summary>A discovery your dairy made in the Experimental lab.</summary>
    public bool LabFound(string id) => Net.Progress?.Lab?.Contains(id) == true;

    public bool PumpOn => Networked && Where.InDairy && !Where.Guest && (Net.Progress?.PumpUntil ?? 0) > UnixNow;

    /// <summary>Time left on the dairy's Velvet pump (zero when it isn't running).</summary>
    public TimeSpan PumpLeft => TimeSpan.FromSeconds(Math.Max(0, (Net.Progress?.PumpUntil ?? 0) - UnixNow));

    // =================================================================
    // Frame update
    // =================================================================

    // =================================================================
    // Awake, dozing, asleep: no milk for standing around with nobody at the keyboard
    // =================================================================

    public enum Wakefulness { Awake, Dozing, Asleep }

    public const double DozeAfter = 15 * 60;
    public const double SleepAfter = 30 * 60;
    public const int TiredAfterHours = 12;

    private double lastActive;
    private Vector3 lastPos;
    private float lastRot;
    private ulong lastTarget;
    private ushort myLastEmote;
    private Wakefulness lastWake;

    /// <summary>Seconds since you last did something.</summary>
    public double IdleSeconds => now - lastActive;

    /// <summary>Resting on furniture in your dairy holds off dozing for 30 minutes (asleep at 45).</summary>
    public const double SeatedDozeAfter = 30 * 60;
    public const double SeatedSleepAfter = 45 * 60;

    private bool RestingInDairy => Where.InDairy && Where.Seated;

    public Wakefulness Wake =>
        Dev && !F.DevCanSleep ? Wakefulness.Awake
        : IdleSeconds >= (RestingInDairy ? SeatedSleepAfter : SleepAfter) ? Wakefulness.Asleep
        : IdleSeconds >= (RestingInDairy ? SeatedDozeAfter : DozeAfter) ? Wakefulness.Dozing
        : Wakefulness.Awake;

    /// <summary>After 12 hours of making milk in one day, milk comes in at half speed until tomorrow.</summary>
    public int TiredHours => (Owned("steady") > 0 ? 14 : TiredAfterHours) + (Owned("nightowl") > 0 ? 2 : 0);
    public bool Tired => F.DayAwakeMinutes >= TiredHours * 60;

    /// <summary>Something real happened (a click in the plugin, care, a farmer's stroke...).</summary>
    public void Touch(string why = "the plugin")
    {
        lastActive = now;
        LastTouchWhy = why;
    }

    /// <summary>What last counted as you being here (for support info, when someone never falls asleep).</summary>
    public string LastTouchWhy { get; private set; } = "starting";

    private float lastInputTimer = -1;

    /// <summary>The game's input timer can be read (then only real input keeps you awake).</summary>
    public bool HasInputTimer => lastInputTimer >= 0;

    /// <summary>
    /// The game's own "seconds since the last key, mouse or controller input" (-1 if it can't be read). Real input is the
    /// only thing that counts as being at the keyboard: a Corruption scene moves and animates you and posts emote lines
    /// as you, and sitting on a stall milks you, without anyone touching anything (that kept people awake for hours).
    /// </summary>
    private static unsafe float GameInputTimer()
    {
        var m = FFXIVClientStructs.FFXIV.Client.UI.Misc.InputTimerModule.Instance();
        return m == null ? -1 : m->InputTimer;
    }

    /// <summary>Watches for real input (the game's input timer); without it, falls back to moving, turning, targeting and emotes.</summary>
    private void WatchActivity()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return;
        var input = GameInputTimer();
        if (input >= 0)
        {
            // The timer starts again from 0 at every input
            if (input < 1f || (lastInputTimer >= 0 && input < lastInputTimer - 0.5f)) Touch("key, mouse or controller input");
            lastInputTimer = input;
        }
        else
        {
            var target = Plugin.TargetManager.Target?.GameObjectId ?? 0;
            var emote = Emotes.Current(me);
            if (Vector3.Distance(me.Position, lastPos) > 0.05f || Math.Abs(me.Rotation - lastRot) > 0.05f || target != lastTarget || emote != myLastEmote)
                Touch(emote != myLastEmote ? "an emote change" : target != lastTarget ? "a target change" : "moving or turning");
            lastPos = me.Position;
            lastRot = me.Rotation;
            lastTarget = target;
            myLastEmote = emote;
        }

        var w = Wake;
        if (w != lastWake)
        {
            Diag.Info("wake", $"{lastWake} -> {w} (idle {IdleSeconds / 60:0} min, last: {LastTouchWhy})");
            if (w == Wakefulness.Dozing) Say("You're dozing off. Milk comes in at half speed until you do something (move, emote, chat or click).", 2);
            else if (w == Wakefulness.Asleep)
            {
                Stop("You fell asleep.");
                Say("You fell asleep. No milk or XP until you wake up (move, emote or click anything).", 2);
            }
            else if (lastWake == Wakefulness.Asleep) Say("You wake up.", 0);
            lastWake = w;
        }
    }

    public void Update(float dt)
    {
        now += dt;
        // Logged out mid-milking: forget it (there's nobody to target or stop any more, and the next login starts clean)
        if (milkingCow != null && Plugin.ObjectTable.LocalPlayer == null)
        {
            cmdRan = false;
            StopWatchingMilking();
        }

        BreedingUpdate();
        if (!F.StockPaidOut && Blocked() == null) PayOutOldStock();
        if (F.StockPaidOut && !jugsMerged) MergeJugs();
        var wasInDairy = Where.InDairy;
        FixSoloArea();
        Where = Locate();
        // Tell the server right away when you arrive or leave, so jugs, chores and hand milking pay count at once
        if (Networked && Where.InDairy != wasInDairy) Net.Poke();
        WatchActivity();
        UpdateSlappy();
        if (Networked) WatchCreamery();

        if (Blocked() != null || Paused)
        {
            HoldBoost(dt);
            Cow.LastTickUtc = DateTime.UtcNow;
            return;
        }

        if (!caughtUp)
        {
            caughtUp = true;
            CatchUp();
        }

        WatchFarmhands();
        WatchMyMilking();
        TickBake(dt);
        TickFill();

        simAccum += dt;
        if (simAccum >= 1.0)
        {
            var step = (float)simAccum;
            simAccum = 0;
            Simulate(step);
            if (Wake == Wakefulness.Awake && ((ProducesMilk && Cow.Milk < Capacity - 0.01f) || (ProducesSeed && !SeedFull))) F.DayAwakeMinutes += step / 60f;
            if (Wake == Wakefulness.Awake && Where.InDairy) F.DayInDairyMinutes += step / 60f;   // the "spend time in a dairy" goal
            Cow.LastTickUtc = DateTime.UtcNow;
        }

        UpdateSession(dt);
        TickXp();
        TickSeedXp();
    }

    private Whereabouts Locate()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return new Whereabouts(false, false, false, false, null, "Not logged in.");

        var (ward, plot) = Housing.Current();
        var inHouse = ward >= 0;
        var seated = Emotes.InPositionLoop(me);
        var d = F.Dairy;

        string why;
        var inDairy = false;
        var inPrivate = false;
        if (Networked)
        {
            var m = F.NetMember;
            var here = Estate.Current();
            if (m == null) why = "You aren't in a dairy yet. Mark out your own or accept an invite (Dairy tab).";
            else if (m.PrivateArea is { } priv && InArea(priv, me))
            {
                inDairy = true;
                inPrivate = true;
                why = $"In {m.Dairy}'s private place.";
            }
            else if (m.Area is { } area)
            {
                if (InArea(area, me))
                {
                    inDairy = true;
                    why = $"In {m.Dairy}.";
                }
                else why = Plugin.ClientState.TerritoryType == area.Territory && me.CurrentWorld.RowId == area.World ? $"Outside {m.Dairy}'s area." : $"You're away from {m.Dairy}.";
            }
            else if (here == null) why = $"You're away from {m.Dairy}.";
            else if (m.HouseId.Length == 0) why = "Loading your dairy...";
            else if (!ulong.TryParse(m.HouseId, out var hid) || !Estate.Same(hid, here.Value.HouseId)) why = $"This isn't {m.Dairy}.";
            else
            {
                inDairy = true;
                why = $"In {m.Dairy}.";
            }
        }
        else if (d == null) why = "You haven't registered a dairy yet (Dairy tab).";
        else if (!inHouse) why = $"You're away from {d.Name}.";
        else if (Plugin.ClientState.TerritoryType != d.Territory || me.CurrentWorld.RowId != d.World || ward != d.Ward || plot != d.Plot)
            why = $"This isn't {d.Name}.";
        else if (F.DairyRadius > 0 && Vector3.Distance(me.Position, new Vector3(d.X, d.Y, d.Z)) > F.DairyRadius)
            why = $"Too far from the dairy floor (over {F.DairyRadius:0} y).";
        else
        {
            inDairy = true;
            why = $"In {d.Name}.";
        }

        // Not in your own dairy: maybe a guest in someone else's public dairy (the server tells us its area and stalls)
        var guest = false;
        if (!inDairy && Networked && GuestInside(me))
        {
            inDairy = guest = true;
            why = $"Visiting {GuestHere!.Name}.";
        }

        Stall? at = null;
        if (inDairy && seated)
        {
            at = (guest ? GuestStalls : Stalls)
                .Select(s => (s, dist: Vector3.Distance(me.Position, new Vector3(s.X, s.Y, s.Z))))
                .Where(x => x.dist <= StallRange)
                .OrderBy(x => x.dist)
                .Select(x => x.s)
                .FirstOrDefault();
        }

        InPrivatePlace = inPrivate;
        return new Whereabouts(true, inHouse, inDairy, seated, at, why, guest);
    }

    /// <summary>
    /// Time spent logged out: no milk is made. Full bottles still spoil on the real clock, so empty them before you log out.
    /// Need bonuses are frozen while you're away and pick up where they left off.
    /// </summary>
    private void CatchUp()
    {
        var away = DateTime.UtcNow - Cow.LastTickUtc;
        if (away.TotalMinutes < 1) return;

        Cow.LastTickUtc = DateTime.UtcNow;
        HoldBoost(away.TotalSeconds);   // a treat boost waits while you're away, like the need bars
        CheckSpoil();
        CheckSeedSpoil();
    }

    /// <summary>A treat boost only runs while you're awake and playing: push its end back by time spent otherwise.</summary>
    private void HoldBoost(double seconds)
    {
        if (Cow.BoostUntilUtc > DateTime.UtcNow) Cow.BoostUntilUtc = Cow.BoostUntilUtc.AddSeconds(seconds);
        if (Cow.DropsUntilUtc > DateTime.UtcNow) Cow.DropsUntilUtc = Cow.DropsUntilUtc.AddSeconds(seconds);
    }

    private void Simulate(float seconds)
    {
        var m = seconds / 60f;
        // Milk over Capacity (bottles got smaller in 0.9.99) stays until you're milked; nothing new comes in meanwhile
        var fullBefore = FullBottles;
                WatchRest();
        if (Wake != Wakefulness.Awake) HoldBoost(seconds);

        // Need bars drain as the bonus wears off, only while you're awake; asleep, dozing or logged out they wait
        if (Wake == Wakefulness.Awake)
        {
            // Every bonus lasts 30 minutes, the same everywhere (perks raise the % instead of making it last longer)
            var step = 100f / Catalog.NeedMinutes * m;
            Cow.Hunger = Clamp(Cow.Hunger - step);
            Cow.Thirst = Clamp(Cow.Thirst - step);
            Cow.Mood = Clamp(Cow.Mood - step);
            // Comfy holds while you sit in your dairy (that's where it comes from)
            if (!(Where.InDairy && Where.Seated)) Cow.Comfort = Clamp(Cow.Comfort - step);
        }

        // A bar that ran out has used up its bonus: forget it, so a bell ring that refills the bar later can't bring
        // an old treat's bonus back
        if (Cow.Hunger <= 0) Cow.FedBonus = 0;
        if (Cow.Thirst <= 0) Cow.WaterBonus = 0;
        if (Cow.Comfort <= 0) Cow.ComfortBonus = 0;
        if (Cow.Mood <= 0) Cow.HappyBonus = 0;

        if (!Overfull && Active == null && ProducesMilk)
        {
            var milkBefore = Cow.Milk;
            Cow.Milk = Math.Max(Cow.Milk, Math.Min(Capacity, Cow.Milk + ProductionPerMinute() * m));
            // XP ticks in as milk is made (dozing and tired already slow production; asleep and full make none)
            madeSinceTick += Cow.Milk - milkBefore;
            if (FullBottles > fullBefore)
                Say(FullBottles >= BottleCount ? "All your bottles are full. Time to get milked." : $"Bottle {FullBottles} of {BottleCount} is full.", 0);
        }

        // Spoiling: the clock runs while every bottle is full
        if (Overfull && Cow.FullSinceUtc == null) Cow.FullSinceUtc = DateTime.UtcNow;
        else if (!Overfull && !Cow.Spoiled) Cow.FullSinceUtc = null;
        CheckSpoil();
        SimulateSeed(m);

        RollDay();
        RefillOrders();
        CheckAwards();
    }

    private static float Clamp(float v) => Math.Clamp(v, 0f, 100f);

    // =================================================================
    // Care (dairy only)
    // =================================================================


    public string? CareProblem()
    {
        var b = Blocked();
        if (b != null) return b;
        // Fed, Watered, Comfy and Happy speed up milk and seed: a farmer who isn't a cow or bull makes neither
        if (!Producer) return "Farmers don't need feeding or rest: care is for cows and bulls.";
        if (!Where.InDairy) return "Care is only possible inside your dairy. " + Where.Why;
        return null;
    }

    public bool UseFeed(string id)
    {
        var item = Catalog.FeedById(id);
        if (item == null) return false;
        // The tonic works anywhere, so you can take it on the way out
        var p = !Producer ? CareProblem() : item.HoldDays > 0 ? Blocked() : CareProblem();
        if (p != null) return Fail(p);
        if (Count(id) <= 0) return Fail($"You're out of {item.Name}. Buy more in the Shop.");

        if (Catalog.IsBinFeed(item.Id) && InNetDairy) return Fail("Your Fed bar comes from your farmers: they feed you from the dairy's feed bin.");
        if (item.OilMinutes > 0)
        {
            if (!CanCarry) return Fail("Churn oil is for farmers' jugs.");
            if (Count(id) <= 0) return Fail($"You're out of {item.Name}. Buy more in the Shop.");
            F.Pantry[id] = Count(id) - 1;
            var from = F.OilUntilUtc > DateTime.UtcNow ? F.OilUntilUtc : DateTime.UtcNow;
            F.OilUntilUtc = from.AddMinutes(item.OilMinutes);
            Touch();
            Say($"Churn oil: your jugs fill twice as fast until {F.OilUntilUtc.ToLocalTime():h:mm tt}.", 1);
            plugin.SaveConfig();
            return true;
        }

        if (!FeedForYou(item)) return Fail(item.Role == "bull" ? "That's for bulls." : "That's for cows who are also bulls.");
        // On the network, a treat you buy gives its own bonus for 10 or 20 minutes and leaves your bars alone: their time
        // comes from your farmers (feeding, grooming, baked treats), the feeding bell, drinking and resting.
        var bonusOnly = InNetDairy && (item.Baked || item.Water > 0 || item.Happy > 0);
        if (NeedsFullFor(item) is { } full) return Fail(full);
        var upgradeOnly = UpgradeOnly(item);
        if (item.RestHours > 0 && F.RestTeaDay == DayClock.Today) return Fail($"You've had {item.Name} today already.");
        if (item.Quality > 0 && QualityTreatWait > TimeSpan.Zero)
            return Fail($"You can have another quality treat in {Wait(QualityTreatWait)}.");
        var wait = FeedWait(item);
        if (wait > TimeSpan.Zero) return Fail($"You can have that in {Wait(wait)}.");
        F.Pantry[id] = Count(id) - 1;
        var cd = DateTime.UtcNow.AddMinutes(Catalog.NeedCooldownMinutes);
        var bonusNote = "";
        if (bonusOnly)
        {
            // Its own bonus for a while (a bigger one already going stays; the same or bigger restarts the clock)
            var pct = Catalog.TreatPctOf(item);
            var mins = Catalog.TreatMinutes(item);
            if (Cow.TreatUntilUtc <= DateTime.UtcNow || pct > Cow.TreatPct)
            {
                Cow.TreatPct = pct;
                Cow.TreatUntilUtc = DateTime.UtcNow.AddMinutes(mins);
            }

            // Only the treat's own wait: your bars weren't touched, so drinking at the trough or a farmer's feed isn't held up
            Cow.HappyReadyUtc = cd;
            bonusNote = $" Milk +{Cow.TreatPct * 100:0}% for {Wait(TreatLeft)}.";
        }
        else
        {
            if (TakeBonus("Fed", item.Fed)) Cow.FedReadyUtc = cd;
            if (TakeBonus("Watered", item.Water)) Cow.WaterReadyUtc = cd;
            if (TakeBonus("Happy", item.Happy)) Cow.HappyReadyUtc = cd;
            if (TakeBonus("Comfy", item.Comfy)) Cow.ComfyReadyUtc = cd;
        }
        // A bar over an hour: a bigger bonus still takes over, without adding time
        RaiseBonusIfFull(item);
        if (item.DropsMinutes > 0)
        {
            var from = Cow.DropsUntilUtc > DateTime.UtcNow ? Cow.DropsUntilUtc : DateTime.UtcNow;
            var until = from.AddMinutes(item.DropsMinutes);
            var cap = DateTime.UtcNow.AddMinutes(60);
            Cow.DropsUntilUtc = until > cap ? cap : until;
        }

        if (item.BalmMilkings > 0) F.BalmLeft += item.BalmMilkings;
        if (item.HoldDays > 0)
        {
            var from = Cow.FreshHoldUntilUtc > DateTime.UtcNow ? Cow.FreshHoldUntilUtc : DateTime.UtcNow;
            Cow.FreshHoldUntilUtc = from.AddDays(item.HoldDays);
            Touch();
            Say($"Dry-off tonic: your grade won't slip until {Cow.FreshHoldUntilUtc.ToLocalTime():MMM d, h:mm tt}.", 1);
            plugin.SaveConfig();
            return true;
        }
        if (item.Quality > 0)
        {
            if (ProducesMilk || !ProducesSeed) AddQuality(item.Quality);
            if (ProducesSeed) AddSeedQuality(item.Quality);
            Cow.QualityTreatReadyUtc = DateTime.UtcNow.AddHours(Grades.QualityTreatHours);
        }
        if (item.BoostMinutes > 0 && !bonusOnly)
        {
            // A boost never goes on top of a boost: only when none is going
            if (Cow.BoostUntilUtc <= DateTime.UtcNow) Cow.BoostUntilUtc = DateTime.UtcNow.AddMinutes(BoostFor(item));
        }

        // Bull and cow-and-bull foods
        var extra = "";
        if (item.XpBoostMinutes > 0)
        {
            F.XpBoost = item.XpBoost;
            F.XpBoostUntilUtc = DateTime.UtcNow.AddMinutes(item.XpBoostMinutes);
            extra += $" +{item.XpBoost * 100:0}% {(item.Role == "bull" ? "bull" : "cow and bull")} xp for {item.XpBoostMinutes} min.";
        }

        if (item.RestoreBreeds > 0 && F.DayBreeds > 0)
        {
            F.DayBreeds = Math.Max(0, F.DayBreeds - item.RestoreBreeds);
            extra += $" Breeding output back to {SeedNow}%.";
        }

        if (item.NextSeedBonus > 0)
        {
            F.SeedTea = Math.Max(F.SeedTea, item.NextSeedBonus);
            extra += $" Your next seed milking gives {item.NextSeedBonus * 100:0}% more.";
        }

        if (item.StudTonic)
        {
            F.StudTonic = true;
            Net.BeatWithin(1);
            extra += " Your next breeding is stronger.";
        }

        if (item.RestHours > 0)
        {
            F.DayAwakeMinutes = Math.Max(0, F.DayAwakeMinutes - item.RestHours * 60);
            F.RestTeaDay = DayClock.Today;
            extra += $" {item.RestHours} hours off your milking time today.";
        }

        CareDone($"You {(item.Icon == "water" ? "drink" : "eat")} some {item.Name.ToLowerInvariant()}." + (item.BoostMinutes > 0 && !bonusOnly ? $" Milk boost for {BoostFor(item)} min." : "") + bonusNote + extra
                 + (upgradeOnly != null ? " " + upgradeOnly.Replace("this only raises", "it only raised").Replace("it doesn't add time", "no time was added") : ""));
        return true;
    }

    /// <summary>For each bar over an hour that this food fills: its bonus takes over if it's bigger (the time stays).</summary>
    private void RaiseBonusIfFull(FeedItem item)
    {
        // (TakeBonus replaces a smaller bonus with a bigger one; nothing else to do)
    }

    /// <summary>A treat a farmer fed you: its Happy bonus (a bigger one already going is kept) and its milk boost.</summary>
    private void ApplyTreat(FeedItem item)
    {
        // Counts as your treat for the next 15 minutes, the same as eating one yourself
        var cd = DateTime.UtcNow.AddMinutes(Catalog.NeedCooldownMinutes);
        if (item.Happy > 0) Cow.HappyReadyUtc = cd;
        if (item.Fed > 0) Cow.FedReadyUtc = cd;
        if (item.Comfy > 0) Cow.ComfyReadyUtc = cd;
        if (item.Water > 0) Cow.WaterReadyUtc = cd;
        RaiseBonusIfFull(item);
        // A bar over an hour doesn't take more time (the same as eating it yourself)
        TakeBonus("Fed", Musked(item.Fed));
        TakeBonus("Happy", Musked(item.Happy));
        TakeBonus("Comfy", Musked(item.Comfy));
        TakeBonus("Watered", Musked(item.Water));

        if (item.BoostMinutes > 0)
        {
            // A boost never goes on top of a boost: only when none is going
            if (Cow.BoostUntilUtc <= DateTime.UtcNow) Cow.BoostUntilUtc = DateTime.UtcNow.AddMinutes(BoostFor(item));
        }
    }

    /// <summary>Time left before you can eat another quality treat (zero when ready).</summary>
    public TimeSpan QualityTreatWait => Cow.QualityTreatReadyUtc > DateTime.UtcNow ? Cow.QualityTreatReadyUtc - DateTime.UtcNow : TimeSpan.Zero;

    public static string Wait(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m" : $"{Math.Max(1, t.Seconds)}s";

    private static TimeSpan Left(DateTime ready) => ready > DateTime.UtcNow ? ready - DateTime.UtcNow : TimeSpan.Zero;
    public TimeSpan EatWait => Left(Cow.FedReadyUtc);
    public TimeSpan DrinkWait => Left(Cow.WaterReadyUtc);
    public TimeSpan RestWait => Left(Cow.ComfyReadyUtc);
    public TimeSpan TreatWait => Left(Cow.HappyReadyUtc);

    /// <summary>How long until this food or treat can be had again (the longest of the cooldowns it uses).</summary>
    public TimeSpan FeedWait(FeedItem item)
    {
        // A treat that only gives its own bonus (on the network): just the treat wait
        if (InNetDairy && (item.Baked || item.Water > 0 || item.Happy > 0) && !Catalog.IsBinFeed(item.Id)) return TreatWait;
        var w = TimeSpan.Zero;
        if (item.Fed > 0 && EatWait > w) w = EatWait;
        if (item.Water > 0 && DrinkWait > w) w = DrinkWait;
        if (item.Happy > 0 && TreatWait > w) w = TreatWait;
        return w;
    }

    /// <summary>Each use adds half a bar (30 minutes), up to full.</summary>
    private static float Fill(float bar) => Math.Min(100f, bar + Catalog.NeedFill);

    /// <summary>
    /// How long a need bar lasts at the rate it drains now (twice as long in a dairy). Over an hour and it's full
    /// enough: eating, drinking, grooming and the feeding bell won't add to it.
    /// </summary>
    public float NeedMinutesLeft(float bar) => bar / 100f * Catalog.NeedMinutes / (Where.InDairy ? Catalog.InDairyDrain : 1f);

    public const float NeedTopUpLimit = 60f;

    /// <summary>
    /// How many minutes one top-up (eating, drinking, a treat, a Comfy sit) adds, as the bars show it here: 30, or 60
    /// in your dairy, where bars drain half as fast. So the messages match the bar under How you're doing.
    /// </summary>
    public int FillMinutesNow => (int)Math.Round(NeedMinutesLeft(Catalog.NeedFill));

    /// <summary>
    /// A bonus that's going: you can't get the same one on top of it (it's greyed out). Only a bigger one takes over,
    /// with a fresh 20 minutes.
    /// </summary>
    public bool NeedFull(float bar) => bar > 0.01f;

    /// <summary>Whether a new bonus is blocked: one is going (minutes left) and the new one isn't bigger.</summary>
    public static bool BonusBlocks(float minutesLeft, float current, float offered) => minutesLeft > 0.01f && offered <= current + 0.0001f;

    private string FullText(string bar, float v) => $"Your {bar} bonus is going ({NeedMinutesLeft(v):0} min left). Only a bigger one can take over.";

    /// <summary>A member's bonuses as they last told the server: minutes left and the % for Fed, Watered, Comfy, Happy.</summary>
    /// <summary>Someone in the herd is wearing Velvet musk: your care on them gives half as much again.</summary>
    public bool TargetMusk(string id) => (Net.Mine?.Members.FirstOrDefault(m => m.Id == id)?.MuskUntil ?? 0) > UnixNow;
    private float MuskFor(string id) => TargetMusk(id) ? 1f + Catalog.MuskBoost : 1f;

    private (int[] Mins, float[] Pct) TargetNeeds(string id)
    {
        var st = (Net.Mine?.Members.Concat(Net.Mine.Guests) ?? Enumerable.Empty<MemberInfo>()).Concat(Net.Visit?.Members ?? new()).FirstOrDefault(m => m.Id == id)?.Status;
        var mins = st?.Needs is { Count: 4 } n ? n.ToArray() : new int[4];
        var pct = st?.NeedPct is { Count: 4 } p ? p.ToArray() : new float[4];
        return (mins, pct);
    }

    /// <summary>For your status: minutes left on each bar (so farmers know whether grooming or feeding would help).</summary>
    public int[] NeedMinutesNow => new[] { Cow.Hunger, Cow.Thirst, Cow.Comfort, Cow.Mood }.Select(v => (int)Math.Round(NeedMinutesLeft(v))).ToArray();

    public bool Drink()
    {
        var p = CareProblem();
        if (p != null) return Fail(p);
        if (DrinkWait > TimeSpan.Zero) return Fail($"You can drink again in {Wait(DrinkWait)}.");
        if (!TakeBonus("Watered", Catalog.TroughBonus)) return Fail(FullText("Watered", Cow.Thirst));
        Cow.WaterReadyUtc = DateTime.UtcNow.AddMinutes(Catalog.NeedCooldownMinutes);
        CareDone("You drink from the trough.");
        return true;
    }

    // ----- The milk cooler: bottles farmers fill from the dairy tank, free food for its cows and bulls -----

    /// <summary>A cooler bottle's Fed bonus: the same as the lowest feed in the feed bin.</summary>
    public static float CoolerFed => Catalog.Feed.Where(f => Catalog.IsBinFeed(f.Id) && f.Fed > 0).Min(f => f.Fed);
    public int CoolerBottles => Net.Progress?.Cooler ?? 0;
    public int CoolerMax => Net.Progress?.CoolerMax ?? 20;
    private bool coolerBusy;

    public string? CoolerProblem()
    {
        if (!Networked || F.NetMember == null) return "The milk cooler is in a networked dairy.";
        if (!Producer) return "The milk cooler is for the dairy's cows and bulls.";
        var p = CareProblem();
        if (p != null) return p;
        if (CoolerBottles <= 0) return "The milk cooler is empty. A farmer or the owner fills it from the milk tank in the Kitchen.";
        if (!CanTakeBonus("Fed", CoolerFed)) return FullText("Fed", Cow.Hunger);
        return null;
    }

    /// <summary>A cow or bull drinks a bottle from the dairy's milk cooler: free, Fed at the lowest feed's bonus.</summary>
    public bool DrinkCoolerBottle()
    {
        var p = coolerBusy ? "Just a moment..." : CoolerProblem();
        if (p != null) return Fail(p);
        coolerBusy = true;
        Net.TakeCooler(r =>
        {
            coolerBusy = false;
            if (!TakeBonus("Fed", CoolerFed)) return;
            CareDone($"You drink a bottle from the milk cooler: Fed +{CoolerFed * 100:0}%. {r.Bottles} left in it.");
        }, e =>
        {
            coolerBusy = false;
            Fail(e);
        });
        return true;
    }

    public string? FillCoolerProblem()
    {
        if (Blocked() != null) return Blocked();
        if (!Networked || F.NetMember == null) return "The milk cooler is in a networked dairy.";
        if (!CanCarry) return "Only farmers and the owner fill the milk cooler.";
        if (!AtHome) return "Go to your dairy to fill its milk cooler.";
        if (CoolerBottles >= CoolerMax) return $"The milk cooler is full ({CoolerMax} bottles).";
        var oz = Net.Progress?.CoolerOz ?? 8;
        if ((Net.Progress?.Tank?.Total ?? 0) < oz) return $"Each bottle takes {Units.Oz(oz)} from the milk tank.";
        return null;
    }

    public void FillCooler()
    {
        var p = coolerBusy ? "Just a moment..." : FillCoolerProblem();
        if (p != null)
        {
            Fail(p);
            return;
        }

        coolerBusy = true;
        Net.FillCooler(r =>
        {
            coolerBusy = false;
            var xp = r.Filled * Catalog.CoolerXp;
            AddFarmerXp(xp);
            Say($"You fill {r.Filled} bottle{(r.Filled == 1 ? "" : "s")} for the milk cooler ({r.Bottles} in it now). +{xp} farmer xp", 1);
        }, e =>
        {
            coolerBusy = false;
            Fail(e);
        });
    }

    /// <summary>Settle in on furniture in your dairy for the Comfy bonus.</summary>
    public string? RestProblem()
    {
        var p = CareProblem();
        if (p != null) return p;
        if (!Where.Seated) return "Sit on a chair, bench or bed in your dairy first.";
        return null;
    }

    /// <summary>
    /// Start resting (sitting on furniture in your dairy does this by itself). Nothing is given yet: stay seated
    /// RestSettleMinutes and you get Comfy (+30 minutes on the bar, up to an hour). Keep sitting and each further
    /// 15 minutes adds another 30, until the bar is full. Getting up sooner just means no Comfy from that sit.
    /// </summary>
    public bool Rest()
    {
        var p = RestProblem();
        if (p != null) return Fail(p);
        if (restPendingSince >= 0) return true;
        restPendingSince = now;
        // (no Touch: sitting down starts this by itself, so it isn't you doing something, and mustn't keep an AFK cow awake)
        Say($"Getting comfy: stay seated {Catalog.RestSettleMinutes:0} min for {FillMinutesNow} min of Comfy (+{ComfyNow * 100:0}%).", 0);
        return true;
    }

    // A rest in progress: when it started (-1 = none)
    private double restPendingSince = -1;

    /// <summary>Time left sitting before this rest gives you Comfy (zero when not resting).</summary>
    public TimeSpan RestSettleLeft => restPendingSince < 0 ? TimeSpan.Zero
        : TimeSpan.FromSeconds(Math.Max(0, Catalog.RestSettleMinutes * 60 - (now - restPendingSince)));

    // Sitting on furniture in your dairy rests you by itself (no button): after a few seconds seated, while the Comfy
    // bar isn't full
    private double seatedSince = -1;
    private const double AutoRestAfter = 5;

    private void WatchRest()
    {
        var seated = Where.InDairy && Where.Seated;
        if (restPendingSince < 0)
        {
            if (!seated)
            {
                seatedSince = -1;
                return;
            }

            if (seatedSince < 0) seatedSince = now;
            if (now - seatedSince >= AutoRestAfter && CanTakeBonus("Comfy", ComfyNow) && RestProblem() == null) Rest();
            return;
        }

        if (!seated)
        {
            // Got up before it was done: no Comfy from this sit (nothing to take back)
            restPendingSince = -1;
            seatedSince = -1;
            Say("Up too soon: no Comfy this time.", 0);
            return;
        }

        if (now - restPendingSince < Catalog.RestSettleMinutes * 60) return;
        // Sat long enough: Comfy is yours (+30 minutes, up to an hour). Still seated? The next 15 minutes start next.
        restPendingSince = -1;
        seatedSince = now - AutoRestAfter;
        if (!TakeBonus("Comfy", ComfyNow)) return;
        Cow.ComfyReadyUtc = DateTime.UtcNow;
        CareDone($"Comfy +{ComfyNow * 100:0}% for {NeedMinutesLeft(Cow.Comfort):0} minutes. It doesn't run down while you stay seated.", byItself: true);
    }

    private void CareDone(string text, bool byItself = false)
    {
        if (!byItself) Touch();   // something you did (Comfy from sitting happens by itself)
        EaseTaint(Catalog.TaintPerCare);
        EaseSeedTaint(Catalog.TaintPerCare);
        F.Stats.CareTasks++;
        F.DayCare++;
        AddXp(3);
        if (ProducesSeed) AddBullXp(3);
        EarnDairyXp(2);
        Say(text, 0);
        plugin.SaveConfig();
    }

    // =================================================================
    // Milking
    // =================================================================

    private void CheckSpoil()
    {
        if (Cow.Spoiled || Cow.FullSinceUtc == null)
        {
            if (!Cow.Spoiled) spoilWarned = 0;
            return;
        }

        var left = Cow.FullSinceUtc.Value.AddHours(SpoilHours) - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            Cow.Spoiled = true;
            Stop("Your milk spoiled.");
            Say("Your milk has spoiled. Dump it from the HUD or the Today page before you can be milked again.", 2);
            Plugin.ChatGui.Print("Your milk has spoiled. Dump it from the HUD or the Today page.", "Eorzea Milkers");
            plugin.SaveConfig();
        }
        else if (left.TotalHours <= 2 && spoilWarned < 2)
        {
            spoilWarned = 2;
            Say($"Your full bottles spoil in {(int)left.TotalMinutes} minutes. Get milked!", 2);
            Plugin.ChatGui.Print($"Your full bottles spoil in {(int)left.TotalMinutes} minutes. Get milked!", "Eorzea Milkers");
        }
        else if (left.TotalHours <= 24 && spoilWarned < 1)
        {
            spoilWarned = 1;
            Say($"Your bottles have been full a while. They spoil in {(int)left.TotalHours} hours.", 2);
            Plugin.ChatGui.Print($"Your bottles have been full a while. They spoil in {(int)left.TotalHours} hours.", "Eorzea Milkers");
        }
    }

    /// <summary>Pours out spoiled milk. You get nothing for it, and it leaves an off taste that lowers your grade for a while.</summary>
    public bool DumpMilk()
    {
        if (!Cow.Spoiled) return Fail("Your milk is fine.");
        var oz = Cow.Milk;
        Cow.Milk = 0;
        Cow.Spoiled = false;
        Cow.FullSinceUtc = null;
        Cow.Taint = Catalog.TaintOnDump;
        F.Stats.TimesDumped++;
        F.Stats.OzDumped += oz;
        spoilWarned = 0;
        DumpSerial++;
        Say($"You dumped {Units.Oz(oz, "0.#")} of spoiled milk. Your milk will taste off until you're well cared for, milked and delivering again.", 2);
        plugin.SaveConfig();
        return true;
    }

    /// <summary>Goes up each time milk is dumped, so the windows snap the bottle to empty instead of easing down.</summary>
    public int DumpSerial { get; private set; }

    private void EaseTaint(float amount)
    {
        if (Cow.Taint <= 0) return;
        Cow.Taint = Math.Max(0, Cow.Taint - amount);
        if (Cow.Taint <= 0) Say("The off taste is gone. Your milk is back to normal.", 1);
    }

    public string? StallProblem()
    {
        var p = CareProblem();
        if (p != null) return p.Replace("Care is", "Milking is");
        if (!Producer) return $"Only cows and bulls are milked. You're a {Role} here.";
        if (SpoiledProblem is { } sp) return sp;
        if (Where.Guest ? GuestStalls.Count == 0 : Stalls.Count == 0)
            return Where.Guest ? "This dairy has no stalls." : Networked && !IsOwner ? "Your dairy's owner hasn't set up any stalls yet." : "Register a stall first (Dairy tab).";
        if (!Where.Seated) return Where.Guest ? "Sit down in one of this dairy's stalls." : "Sit down in one of your stalls.";
        if (Wake == Wakefulness.Asleep) return "You're asleep. Move, emote or click anything to wake up.";
        if (Where.AtStall == null) return Where.Seated ? "Sit on a stall's own seat to be milked (you're sitting somewhere else)." : "Sit on one of the dairy's stalls to be milked.";
        if (Where.AtStall.Breed) return "This is a breeding stall: it breeds cows instead of milking.";
        if (!HasEnoughToMilk) return ProducesMilk ? "You don't have enough milk yet." : "You don't have enough seed yet.";
        return null;
    }

    public bool StartStall()
    {
        if (Active != null) return false;
        var p = StallProblem();
        if (p != null) return Fail(p);
        Begin(SessionKind.Stall, Where.AtStall, null);
        Say($"The {(Fresh(Where.AtStall!) ? "freshly cleaned " : "")}{Catalog.StallTierNames[Where.AtStall!.Tier].ToLowerInvariant()} starts milking you.", 0);
        return true;
    }

    public string? HandProblem(Farmhand fh)
    {
        var p = CareProblem();
        if (p != null) return p.Replace("Care is", "Milking is");
        if (!Producer) return $"Only cows and bulls are milked. You're a {Role} here.";
        if (Wake == Wakefulness.Asleep) return "You're asleep. Move, emote or click anything to wake up.";
        if (SpoiledProblem is { } sp) return sp;
        if (!HasEnoughToMilk) return ProducesMilk ? "You don't have enough milk yet." : "You don't have enough seed yet.";
        if (fh.IsTest) return Dev || Channel.Dev ? null : "The test farmhand only works in developer mode.";
        var sight = Sight(fh);
        if (!sight.Present) return $"{fh.Name} isn't here.";
        if (sight.Distance > HandRange) return $"{fh.Name} needs to be within {HandRange:0.#} y of you.";
        return null;
    }

    /// <summary>Starts a hand milking. It only moves while the farmhand does one of the milking emotes on you.</summary>
    public bool StartHand(Farmhand fh, bool fromSlappy = false)
    {
        if (Active != null) return false;
        var p = HandProblem(fh);
        if (p != null) return Fail(p);
        Begin(SessionKind.Hand, null, fh);
        if (fromSlappy)
        {
            // Slappy & Grabby's stroke is already going: nothing to start; it's stopped when you're empty
            if (HandObject(fh) is { } o) slappyOn = (o.ObjectIndex, false);
            if (Networked) Net.Poke();
            Say($"{fh.Name} is milking your seed with their hand (Slappy & Grabby).", 1);
            return true;
        }

        slappyPending = true;
        // Tell the server now, so the farmer's plugin sees the milking has started
        if (Networked) Net.Poke();
        nextTestStroke = now + 1.5;
        Say(fh.IsTest
            ? $"{fh.Name} starts milking you."
            : $"{fh.Name} is milking you. Milk flows while they keep their Milk emote going.", 0);
        return true;
    }

    private void Begin(SessionKind kind, Stall? stall, Farmhand? fh)
    {
        Active = new Session
        {
            Kind = kind,
            Stall = stall,
            Hand = fh,
            Grade = Grades.For(Cow, kind == SessionKind.Hand, F.Quality),
            SeedGrade = Grades.SeedFor(Cow, kind == SessionKind.Hand, F.SeedQuality),
            StartMilk = ProducesMilk ? Cow.Milk : 0,
            StartSeed = ProducesSeed ? Cow.Seed : 0,
            Started = now,
            LastActivity = now,
        };
    }

    public void Stop(string? reason = null)
    {
        if (Active == null) return;
        Finish(reason);
    }

    private void UpdateSession(float dt)
    {
        var s = Active;

        // Sitting in a stall starts it by itself
        if (s == null)
        {
            BreedStallUpdate();
            if (Where.AtStall == null || HalfBottleWaiting) autoHold = false;
            if (AutoStall && !autoHold && Where.AtStall != null && HasEnoughForStall && Wake == Wakefulness.Awake && StallProblem() == null) StartStall();
            return;
        }

        if (!Where.InDairy)
        {
            Finish("You left the dairy.");
            return;
        }

        if (s.Kind == SessionKind.Stall)
        {
            if (Where.AtStall == s.Stall && !s.Stall!.Breed) s.LastActivity = now;
            else if (now - s.LastActivity > 1)
            {
                Finish("You got up.");
                return;
            }
            else return;

            Draw(Catalog.StallSpeed[Math.Clamp(s.Stall!.Tier, 1, 4)] * (Fresh(s.Stall) ? 1f + Catalog.CleanBonus : 1f) * dt, milkOnly: Owned("letdown") > 0 ? 1.1f : 1f);
        }
        else
        {
            if (s.Hand!.IsTest)
            {
                handFlowing = true;
                s.LastActivity = now;
            }

            if (handFlowing)
            {
                Draw(Catalog.HandSpeed * dt);
                if (now >= nextSquirt)
                {
                    nextSquirt = now + 2.5;
                    s.Strokes++;
                    Stroked?.Invoke();
                }
            }
            else if (now - s.LastActivity > (s.Strokes == 0 ? 40 : 20))
            {
                Finish(s.Strokes == 0 ? "Your farmer didn't start." : "Your farmer stopped.");
                return;
            }
        }

        if (EmptiedOut) Finish(null);
    }

    /// <summary>Draws milk (and a bull's seed, at a tenth the speed) for one step; each sped up by its own grade.</summary>
    // milkOnly: cow perks (Easy let-down, Udder balm) that speed up drawing milk but not seed
    private void Draw(float baseOz, bool graded = true, float milkOnly = 1f)
    {
        var s = Active;
        if (s == null || baseOz <= 0) return;
        if (ProducesMilk)
        {
            var oz = Math.Min(baseOz * milkOnly * (graded ? Catalog.GradeMult(s.Grade) : 1f), Cow.Milk);
            Cow.Milk -= oz;
            s.Extracted += oz;
        }

        if (ProducesSeed)
        {
            var oz = Math.Min(baseOz * SeedRatio * (graded ? Catalog.GradeMult(s.SeedGrade) : 1f), Cow.Seed);
            Cow.Seed -= oz;
            s.ExtractedSeed += oz;
        }
    }

    private void Stroke(Farmhand fh)
    {
        var s = Active;
        if (s == null || s.Kind != SessionKind.Hand || s.Hand != fh) return;
        s.Strokes++;
        s.LastActivity = now;
        Draw(Catalog.HandStrokeOz, false);
        Stroked?.Invoke();
    }

    private void Finish(string? reason)
    {
        var s = Active;
        Active = null;
        if (s == null) return;
        slappyPending = false;
        if (slappyOn != null) slappyEnd = slappyOn;   // ended on the next frame (the framework thread)
        slappyOn = null;
        // A Slappy & Grabby animation with this farmer that we didn't start (you used Give yourself) ends with the milking too
        if (s.Kind == SessionKind.Hand && s.Hand is { IsTest: false } hand && HandObject(hand) is { } ho) slappyEndWith = ho.ObjectIndex;
        autoHold = true;
        // Tell the server now: a farmer's plugin can end their milking emote, and the milk reaches the dairy tank before you walk off
        if (Networked) Net.Poke();

        var gotMilk = s.Extracted >= 0.05f;
        var gotSeed = s.ExtractedSeed >= 0.005f;
        if (!gotMilk && !gotSeed)
        {
            Say(reason != null ? $"Milking stopped. {reason}" : "Milking stopped.", 2);
            return;
        }

        var parts = new List<string>();
        if (gotMilk) parts.Add(FinishMilk(s));
        if (gotSeed) parts.Add(FinishSeed(s));

        if (s.Kind == SessionKind.Stall)
        {
            F.Stats.StallSessions++;
            F.DayStall++;
            s.Stall!.Sessions++;
        }
        else
        {
            F.Stats.HandSessions++;
            F.DayHand++;
            s.Hand!.Sessions++;
            if (F.BalmLeft > 0) F.BalmLeft--;
        }

        var by = s.Kind == SessionKind.Hand ? $" by {(s.Hand!.Name == "Test farmhand" ? "the test farmhand" : s.Hand.Name)}" : "";
        Say($"Milked{by}: {string.Join(". And ", parts)}" + (reason != null ? $" ({reason})" : ""), 1);
        if (Channel.Dev && s.Kind == SessionKind.Hand && s.Hand!.Name == "Hank Bot")
            Plugin.ChatGui.Print($"[Eorzea Milkers] Hank Bot hand milked you: {string.Join(". And ", parts)}");
        plugin.SaveConfig();
    }

    /// <summary>The milk part of a finished milking: pay, xp, quality, the dairy's tank. Returns the message part.</summary>
    private string FinishMilk(Session s)
    {
        var collected = s.Extracted * s.Yield * (s.Kind == SessionKind.Hand && F.BalmLeft > 0 ? 1f + Catalog.BalmBonus : 1f);
        EaseTaint(Catalog.TaintPerMilking);
        AddQuality(collected * (s.Kind == SessionKind.Hand ? Grades.QualityPerOzHand : Grades.QualityPerOz));
        // Milking doesn't pay since 0.9.99: it counts toward your daily quota (which does), and the milk goes into the dairy's tank
        var quotaBefore = QuotaReached;
        F.Stats.TotalOz += collected;
        F.DayOz += collected;
        var overtime = PayOvertime(false);
        F.Stats.BestGrade = Math.Max(F.Stats.BestGrade, s.Grade);
        EarnDairyXp(collected * (s.Kind == SessionKind.Hand ? 1.5f : 1f));
        if (Networked && (F.NetMember != null || Where.Guest) && Where.InDairy) pendingPump[Math.Clamp(s.Grade, 0, 4)] += collected;
        F.Stats.BestSessionOz = Math.Max(F.Stats.BestSessionOz, collected);

        // Being milked keeps your milk fresh
        Cow.LastMilkedUtc = DateTime.UtcNow;

        int xp;
        if (s.Kind == SessionKind.Stall)
            xp = (int)Math.Round(collected * Leveling.XpPerOzStall * Leveling.StallXpBonus[Math.Clamp(s.Stall!.Tier, 1, 4)] * Leveling.GradeBonus(s.Grade) *
                                 (Fresh(s.Stall) ? 1f + Catalog.CleanBonus : 1f));
        else
        {
            s.Hand!.OzMilked += collected;
            if (Networked && !s.Hand.IsTest) Net.HandPay(s.Hand.Name, s.Hand.WorldName, collected, s.Grade, prized: Prized);   // the farmer's share
            xp = (int)Math.Round(collected * Leveling.XpPerOzHand * Leveling.GradeBonus(s.Grade)) + Leveling.XpHandSession;
        }

        AddXp(xp);
        return $"{Units.Oz(collected, "0.#")} as a Grade {Grades.Name(s.Grade)} cow. +{xp} xp" + (overtime > 0 ? $", +{overtime} coins overtime" : "") + QuotaNote(quotaBefore);
    }

    // =================================================================
    // Farmhands
    // =================================================================

    public Farmhand? FindFarmhand(string name, uint world) =>
        Farmhands.FirstOrDefault(f => !f.IsTest && f.WorldId == world && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public string? RegisterProblem()
    {
        if (Blocked() != null) return Blocked();
        if (Networked) return "On the network, farmers join by invite (Dairy tab or right-click them).";
        if (F.Dairy == null) return "Register your dairy first.";
        if (!AtHome) return "Farmhands are signed on inside your dairy. " + Where.Why;
        return null;
    }

    public bool AddFarmhand(string name, uint worldId, string worldName)
    {
        var p = RegisterProblem();
        if (p != null) return Fail(p);
        if (FindFarmhand(name, worldId) != null) return Fail($"{name} already works at your dairy.");
        F.Farmhands!.Add(new Farmhand { Name = name, WorldId = worldId, WorldName = worldName });
        Say($"{name} is now a registered farmhand at {F.Dairy!.Name}.", 1);
        plugin.SaveConfig();
        return true;
    }

    public bool AddFarmhandFromTarget()
    {
        if (Plugin.TargetManager.Target is not IPlayerCharacter pc) return Fail("Target the player first.");
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me != null && pc.GameObjectId == me.GameObjectId) return Fail("You can't be your own farmhand.");
        return AddFarmhand(pc.Name.TextValue, pc.HomeWorld.RowId, pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "");
    }

    public void AddTestFarmhand()
    {
        if (!Dev || F.Farmhands!.Any(f => f.IsTest)) return;
        var test = new Farmhand { Name = "Test farmhand", IsTest = true };
        F.Farmhands!.Add(test);
        if (Networked) netFarmers.Add(test);
        plugin.SaveConfig();
    }

    public void RemoveFarmhand(Farmhand fh)
    {
        if (Active?.Hand == fh) Stop("Farmhand removed.");
        F.Farmhands!.Remove(fh);
        netFarmers.Remove(fh);
        plugin.SaveConfig();
    }

    // ----- Slappy & Grabby during hand milking (bull: a stroke in the farmer's hand; cow: their milking, once it has a gate)
    public SlappyGrabbyLink Slappy => plugin.Slappy;
    private bool sgTookOver;   // farmer: Slappy & Grabby's animation is going with the cow you're milking (your emote stopped)
    private bool sgMode;       // farmer: this milking is a Slappy & Grabby stroke you started with Milk (no emote at all)
    private bool cmdMode;      // farmer: this milking runs your plugin command (Herd Care > Animation) instead of an emote

    /// <summary>
    /// Does the Milk button use your command on this one? Anyone who's a cow, unless they're a bull too and picked a stroke
    /// (a male cow). Bulls who aren't cows get Slappy &amp; Grabby's stroke instead.
    /// </summary>
    public bool UsesMilkCommand(bool cow, string sgHand) =>
        F.MilkCommandOn && MilkCommandProblem(F.MilkCommandStart) == null && cow && sgHand != "stroke";

    /// <summary>
    /// The plugin commands a milk command may start with: Slappy &amp; Grabby's (its animations). Other plugins' commands
    /// can move, teleport or run macros, and Eorzea Milkers never moves your character.
    /// </summary>
    public static readonly string[] MilkCommandRoots = { "/slappy", "/grabby", "/slappygrabby", "/slappyandgrabby", "/slappy&grabby" };

    /// <summary>Null when the command can be run: one of Slappy &amp; Grabby's commands (nothing ever goes to chat).</summary>
    public static string? MilkCommandProblem(string command)
    {
        var c = command.Trim();
        if (c.Length == 0) return "Type the command to run.";
        if (!c.StartsWith('/')) return "Commands start with a /.";
        var root = c.Split(' ')[0];
        if (!MilkCommandRoots.Contains(root, StringComparer.OrdinalIgnoreCase))
            return $"Only Slappy & Grabby's commands can be used ({string.Join(", ", MilkCommandRoots.Take(2))}).";
        if (!Plugin.CommandManager.Commands.ContainsKey(root)) return $"{root} isn't there: is Slappy & Grabby installed and on?";
        return null;
    }

    /// <summary>The stop command: empty (nothing to run), or one that could be run.</summary>
    public static string? MilkStopProblem(string command) => command.Trim().Length == 0 ? null : MilkCommandProblem(command);

    private void RunMilkCommand(float cowMilk)
    {
        var c = F.MilkCommandStart.Trim();
        if (MilkCommandProblem(c) is { } why)
        {
            Fail(why);
            StopWatchingMilking();
            return;
        }

        Plugin.CommandManager.ProcessCommand(c);
        cmdRan = true;
        milkingSince = now;
        milkingEndsAt = now + Math.Clamp(cowMilk / Catalog.HandSpeed * 1.5 + 60, 120, 3600);
        nextMilkingCheck = now + 5;
        Diag.Info("milk", $"Milk on {milkingCow}: ran {c}");
    }

    private bool cmdRan;

    /// <summary>The farmer's side of a command milking: ends when they're empty (their plugin says so) or you step away.</summary>
    private void WatchCommandMilking(IPlayerCharacter me)
    {
        var cowObj = milkingCow == null ? null : FindPlayer(milkingCow);
        var away = cowObj == null || Vector3.Distance(me.Position, cowObj.Position) > HandRange + 2 || me.TargetObjectId != cowObj.GameObjectId;
        var done = now >= milkingEndsAt;
        if (!done && now >= nextMilkingCheck)
        {
            nextMilkingCheck = now + 3;
            Net.RefreshMine();
            var st = HerdMember(milkingCow!)?.Status;
            var byMe = st != null && st.HandBy.Equals(me.Name.TextValue, StringComparison.OrdinalIgnoreCase);
            if (byMe) sawMilking = true;
            else if (sawMilking && st != null) done = true;   // their plugin says it's over (they're empty)
            else if (!sawMilking && now - milkingSince > 60)
            {
                var who = milkingCow;
                EndMilkCommand();
                StopWatchingMilking();
                Say($"{who} didn't start milking. Their plugin may be older, they may need to press Allow, or can't be milked right now.", 2);
                return;
            }
        }

        if (away && now - milkingSince > 3)
        {
            var who = milkingCow;
            EndMilkCommand();
            StopWatchingMilking();
            Say($"You stepped away from {who} (or changed target), so milking stopped.", 2);
            return;
        }

        if (!done) return;
        var cow = milkingCow!;
        EndMilkCommand();
        if (cowObj != null && Slappy.Installed) Slappy.EndMilkingWith(cowObj.ObjectIndex, iAmCow: false);
        StopWatchingMilking();
        if (sawMilking)
        {
            F.DayCowsMilked++;
            Say($"{cow} is empty.", 1);
        }
    }

    private void EndMilkCommand()
    {
        if (!cmdRan) return;
        cmdRan = false;
        var stop = F.MilkCommandStop.Trim();
        if (stop.Length > 0 && MilkCommandProblem(stop) == null) Plugin.CommandManager.ProcessCommand(stop);
    }

    private static Dalamud.Game.ClientState.Objects.Types.IGameObject? FindPlayer(string name) =>
        Plugin.ObjectTable.FirstOrDefault(o => o is IPlayerCharacter pc && pc.Name.TextValue.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The farmer's side of a Slappy &amp; Grabby stroke started with Milk: no emote; it ends with the stroke or when they're empty.</summary>
    private void WatchSlappyMilking(IPlayerCharacter me)
    {
        var bull = milkingCow == null ? null : FindPlayer(milkingCow);
        // They logged out or zoned: stop without counting it as milking them empty
        if (bull != null) cowAwayAt = 0;
        else if (cowAwayAt == 0) cowAwayAt = now;
        else if (now - cowAwayAt > 5)
        {
            var who = milkingCow;
            StopWatchingMilking();
            Say($"{who} isn't here any more, so milking stopped.", 2);
            return;
        }

        var live = bull != null && Slappy.LiveWith(bull.ObjectIndex);
        if (live && !sgTookOver)
        {
            sgTookOver = true;
            Diag.Info("milk", $"Slappy & Grabby's stroke with {milkingCow} started");
        }

        var done = now >= milkingEndsAt || (sgTookOver && !live && Slappy.Installed);
        if (!done && now >= nextMilkingCheck)
        {
            nextMilkingCheck = now + 3;
            Net.RefreshMine();
            var st = HerdMember(milkingCow!)?.Status;
            var byMe = st != null && st.HandBy.Equals(me.Name.TextValue, StringComparison.OrdinalIgnoreCase);
            if (byMe) sawMilking = true;
            else if (sawMilking && st != null) done = true;   // their plugin says it's over (they're empty)
            else if (!sgTookOver && now - milkingSince > 60)
            {
                var who = milkingCow;
                StopWatchingMilking();
                Say($"{who} didn't start. They may need to say yes in Slappy & Grabby, or can't be milked right now.", 2);
                return;
            }
        }

        if (!done) return;
        var cow = milkingCow!;
        if (live && bull != null) Slappy.EndStrokingBull(bull.ObjectIndex);
        if (bull != null && Slappy.Installed) Slappy.EndMilkingWith(bull.ObjectIndex, iAmCow: false);
        StopWatchingMilking();
        if (sawMilking || sgTookOver)
        {
            F.DayCowsMilked++;
            Say($"{cow} is empty.", 1);
        }
    }
    private bool slappyPending;
    private int slappyEndWith;   // the farmer to end any Slappy & Grabby milking with on the next frame (0: none)
    private (int Farmer, bool Milk)? slappyOn, slappyEnd;
    private double cowAwayAt;   // farmer: when the cow you're milking with an emote was last seen out of reach (0: in reach)

    /// <summary>
    /// Unloading, or this game being replaced (character switch, restore): ends everything started in other plugins
    /// right now, since there's no next frame to do it on. Call it on the framework thread.
    /// </summary>
    public void Shutdown()
    {
        void Try(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { Plugin.Log.Warning(e, $"Eorzea Milkers: couldn't {what} while unloading"); }
        }

        Try("stop the session", () => Stop("Plugin unloaded."));
        Try("end the Slappy & Grabby animation", () =>
        {
            foreach (var s in new[] { slappyEnd, slappyOn })
                if (s is { } e)
                {
                    if (e.Milk) Slappy.EndMilk(e.Farmer);
                    else Slappy.EndStroke(e.Farmer);
                }
            slappyEnd = slappyOn = null;
        });
        Try("end the Slappy & Grabby stroke", () =>
        {
            if (sgMode && milkingCow != null && FindPlayer(milkingCow) is { } bull) Slappy.EndStrokingBull(bull.ObjectIndex);
            sgMode = false;
        });
        Try("run the stop command", EndMilkCommand);
        Try("end the milking mod", EndMilkMod);
        Try("turn forced creampies off", StopForcedCreampie);
    }

    /// <summary>Every frame (the framework thread): starts Slappy &amp; Grabby's animation once a hand milking is going, ends it after.</summary>
    private void UpdateSlappy()
    {
        if (slappyEndWith > 0)
        {
            var other = slappyEndWith;
            slappyEndWith = 0;
            if (Slappy.Installed && Slappy.EndMilkingWith(other, iAmCow: true) > 0) Diag.Info("slappy", "Ended Slappy & Grabby's animation with the milking");
        }

        if (slappyEnd is { } end)
        {
            slappyEnd = null;
            if (end.Milk) Slappy.EndMilk(end.Farmer);
            else Slappy.EndStroke(end.Farmer);
        }

        if (!slappyPending || Active is not { Kind: SessionKind.Hand, Hand: { } fh }) return;
        slappyPending = false;
        if (fh.IsTest || !Slappy.Available || HandObject(fh) is not { } farmer) return;
        // Which animation: a cow gets the milking, a bull the stroke; someone who's both picks one in Settings
        // (the milking falls back to the stroke while Slappy & Grabby can't start its milking for other plugins)
        var cow = ProducesMilk && F.SlappyCow;
        var bull = ProducesSeed && F.SlappyGrabby;
        bool milk;
        if (cow && bull) milk = F.SlappyBoth != "bull" && Slappy.HasMilk;
        else if (cow) milk = true;
        else if (bull) milk = false;
        else return;
        if (milk && !Slappy.HasMilk) return;   // a cow only: nothing until Slappy & Grabby lets other plugins start its milking
        var why = milk ? Slappy.StartMilk(farmer.ObjectIndex) : Slappy.StartStroke(farmer.ObjectIndex);
        if (why.Length == 0) slappyOn = (farmer.ObjectIndex, milk);
        else Diag.Info("slappy", $"Slappy & Grabby didn't start it: {why}");
    }

    private IPlayerCharacter? HandObject(Farmhand fh)
    {
        if (fh.IsTest || handObjects.GetValueOrDefault(Key(fh)) is not { } kept) return null;
        // Looked up again each time: the list is refreshed twice a second, and in between they may have left or you
        // changed zone (reading a character that's gone reads freed memory)
        return Plugin.ObjectTable.SearchById(kept.GameObjectId) as IPlayerCharacter;
    }

    private static string Key(Farmhand fh) => $"{fh.Name}@{fh.WorldId}";

    public FarmhandSight Sight(Farmhand fh)
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        var o = HandObject(fh);
        if (me == null || o == null) return new FarmhandSight(false, 0, 0, false);
        return new FarmhandSight(true, Vector3.Distance(me.Position, o.Position), Emotes.MilkPose(o), o.TargetObjectId == me.GameObjectId);
    }

    /// <summary>
    /// The emotes a farmer's Milk button can use on you, best first: /beesknees whenever it counts
    /// (you allow any looping emote, or it's on your list), then your own list.
    /// </summary>
    public List<string> MilkEmotesForFarmers()
    {
        var list = F.HandEmotes!.Where(x => !x.Trim().Equals("/kneel", StringComparison.OrdinalIgnoreCase)).ToList();
        var bees = list.Any(x => x.Trim().Equals(MilkEmote, StringComparison.OrdinalIgnoreCase));
        if (F.AnyLoopEmote || bees)
        {
            list.RemoveAll(x => x.Trim().Equals(MilkEmote, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, MilkEmote);
        }

        return list;
    }

    public const string MilkEmote = "/beesknees";

    private ModAnimations.Pick? modPick;
    private List<ModAnimations.Pick> modChoices = new();
    private string modPickFor = "";
    private double modPickAt = -100;

    /// <summary>The emote your milking animation mod (with the options you picked) animates, if it changes one.</summary>
    public ModAnimations.Pick? MilkModPick
    {
        get
        {
            if (F.MilkModDir.Length == 0) return null;
            var key = F.MilkModDir + "|" + F.MilkModEmote + "|" + string.Join(";", F.MilkModOptions.Select(kv => kv.Key + "=" + string.Join(",", kv.Value)));
            if (key != modPickFor || now - modPickAt > 10)
            {
                modPickFor = key;
                modPickAt = now;
                modChoices = ModAnimations.ChoicesForMilking(F.MilkModDir, F.MilkModOptions);
                // The animation names several emotes: the one you picked, else the first
                modPick = modChoices.Count > 0
                    ? modChoices.FirstOrDefault(c => c.Command.Equals(F.MilkModEmote, StringComparison.OrdinalIgnoreCase)) ?? modChoices[0]
                    : ModAnimations.ForMilking(F.MilkModDir, F.MilkModOptions);
            }

            return modPick;
        }
    }

    /// <summary>The emotes the picked animation works with, when its name lists more than one (you choose which).</summary>
    public List<ModAnimations.Pick> MilkModChoices => MilkModPick != null ? modChoices : new List<ModAnimations.Pick>();

    /// <summary>
    /// The emote your Milk button does: the one your animation mod's picked option animates, else your own pick
    /// (Herd Care > Animation), else /beesknees.
    /// </summary>
    public string MilkEmoteFor(MemberStatus? st)
    {
        if (MilkModPick is { } p && Emotes.Find(p.Command) != 0) return p.Command;
        var mine = F.MilkButtonEmote.Trim();
        if (mine.Length > 0 && !mine.StartsWith('/')) mine = "/" + mine;
        return mine.Length == 0 || Emotes.Find(mine) == 0 ? MilkEmote : mine;
    }

    /// <summary>
    /// Does this cow count your emote? Most allow any emote or sit pose; a cow who turned that off only counts the ones
    /// they listed (compared by the game's emote, so /sit and /groundsit don't count for each other).
    /// </summary>
    public bool CowAcceptsMyEmote(MemberStatus? st)
    {
        if (st == null || st.AnyEmote || st.Emotes.Count == 0) return true;
        var id = Emotes.Find(MilkEmoteFor(st));
        return st.Emotes.Any(e => Emotes.Find(e) == id);
    }

    // ----- Farmer side: stop the milking emote once the cow is empty -----
    private string? milkingCow;
    private ushort milkingEmote;
    private string? pendingEmote;
    private double pendingEmoteAt;
    private bool milkModOn;

    /// <summary>Switches the milking animation mod back off (if we turned it on).</summary>
    public void EndMilkMod()
    {
        if (!milkModOn) return;
        milkModOn = false;
        Diag.Info("milk", "Animation mod off");
        PenumbraLink.Disable(F.MilkModDir);
    }

    private void StopWatchingMilking()
    {
        if (milkingCow != null && Networked) Net.Poke();
        milkingCow = null;
        sgTookOver = false;
        cowAwayAt = 0;
        sgMode = false;
        cmdMode = false;
        awaitingAllow = false;
        pendingEmote = null;
        EndMilkMod();
    }
    private double milkingSince, milkingEndsAt, nextMilkingCheck;
    private bool sawMilking;   // the cow's plugin has reported that you're milking them

    /// <summary>
    /// Milk button: does the emote for you, then ends it on its own once the cow should be empty
    /// (from their milk and the hand milking speed, or sooner when their plugin says they're done).
    /// </summary>
    /// <summary>
    /// Stop milking whoever you're milking (the Stop button, a second Milk on them, or Milk on someone else): ends the
    /// command, the Slappy &amp; Grabby stroke or the emote, and forgets how it was started.
    /// </summary>
    public void StopMilkingCow(bool quiet = false)
    {
        if (milkingCow is not { } who) return;
        if (cmdMode) EndMilkCommand();
        if (sgMode && FindPlayer(who) is { } b) Slappy.EndStrokingBull(b.ObjectIndex);
        if (!cmdMode && !sgMode && Plugin.ObjectTable.LocalPlayer is { } me && Emotes.Looping(me) != 0 && !Emotes.Perform("/pet motion")) Emotes.Perform("/pet");
        StopWatchingMilking();
        if (!quiet) Say($"You stopped milking {who}.", 0);
    }

    public bool MilkCow(string cowName, string emote, float cowMilk, bool asksFirst = false, bool bull = false, string sgHand = "", bool cow = true)
    {
        // Already milking someone: the same one stops it (a second press would only toggle the command off); anyone else
        // stops that one first, so nothing from it (its command, its mode) carries over
        if (milkingCow != null)
        {
            var same = milkingCow.Equals(cowName, StringComparison.OrdinalIgnoreCase);
            StopMilkingCow(quiet: !same);
            if (same) return true;
        }

        // A cow and a bull picks breasts (a grab) or a stroke. A grab can't be started by other plugins yet, so both get
        // the stroke for now (their milk and seed flow either way); once it can, "grab" goes there instead.
        _ = sgHand;
        // Your own pick (Herd Care > Animation): milk cows with a plugin command instead of an emote
        if (UsesMilkCommand(cow, sgHand) && FindPlayer(cowName) is { } cowObj)
        {
            milkingCow = cowName;
            cmdMode = true;
            sawMilking = false;
            milkingSince = now;
            askMilk = cowMilk;
            nextMilkingCheck = now + 3;
            Plugin.TargetManager.Target = cowObj;   // the command acts on your target
            if (Networked) Net.Poke();
            if (asksFirst)
            {
                awaitingAllow = true;
                Say($"Asked {cowName}. Your command runs when they press Allow.", 0);
                return true;
            }

            awaitingAllow = false;
            RunMilkCommand(cowMilk);
            return true;
        }

        // A bull, and you have Slappy & Grabby: the Milk button starts its stroke (no emote at all). Slappy & Grabby asks
        // the bull itself if they haven't allowed you; their plugin counts the stroke as the hand milking.
        if (bull && Slappy.Available && FindPlayer(cowName) is { } bullObj)
        {
            var why = Slappy.StartStrokingBull(bullObj.ObjectIndex);
            if (why.Length > 0)
            {
                Notify($"Slappy & Grabby: {why}", 2);
                return true;
            }

            milkingCow = cowName;
            sgMode = true;
            sgTookOver = false;
            sawMilking = false;
            awaitingAllow = false;
            milkingSince = now;
            milkingEndsAt = now + Math.Clamp(cowMilk / Catalog.HandSpeed * 1.5 + 60, 120, 3600);
            nextMilkingCheck = now + 5;
            if (Networked) Net.Poke();
            Say($"Stroking {cowName} with Slappy & Grabby. It milks them until they're empty.", 0);
            return true;
        }

        Diag.Info("milk", $"Milk on {cowName}: {emote}, {Units.Oz(cowMilk, "0.#")}, asks first {asksFirst}, mod {(F.MilkModDir.Length > 0 ? PenumbraLink.NameOf(F.MilkModDir) : "none")}");
        if (Emotes.Find(emote.Split(' ')[0]) == 0)
        {
            Diag.Warn("milk", $"{emote} isn't an emote the game knows");
            return false;
        }

        milkingCow = cowName;
        milkingEmote = 0;
        sawMilking = false;
        nextMilkingCheck = now + 3;
        milkingSince = now;
        askMilk = cowMilk;
        // Tell the server right away: the cow's plugin only counts (or asks about) a farmer who pressed Milk on them
        if (Networked) Net.Poke();
        if (asksFirst)
        {
            // They want to say yes first: no emote until their plugin reports the milking started
            awaitingAllow = true;
            askEmote = emote;
            Say($"Asked {cowName}. Your emote starts when they press Allow.", 0);
            return true;
        }

        awaitingAllow = false;
        StartMilkEmote(emote, cowMilk);
        return true;
    }

    private bool awaitingAllow;
    private string askEmote = "";
    private float askMilk;

    /// <summary>Waiting for this cow to press Allow on their pop-up.</summary>
    public bool AwaitingAllow(string cowName) => awaitingAllow && milkingCow != null && milkingCow.Equals(cowName, StringComparison.OrdinalIgnoreCase);

    private void StartMilkEmote(string emote, float cowMilk)
    {
        // Your milking animation mod goes on first, then the emote a moment later so the new animation loads
        var delay = 0.0;
        if (F.MilkModDir.Length > 0 && !milkModOn)
        {
            var why = PenumbraLink.Enable(F.MilkModDir, F.MilkModOptions);
            if (why != null) Fail($"Milking animation: {why}");
            else
            {
                Diag.Info("milk", $"Animation mod on: {PenumbraLink.NameOf(F.MilkModDir)} ({string.Join("; ", F.MilkModOptions.Select(kv => kv.Key + "=" + string.Join("|", kv.Value)))})");
                milkModOn = true;
                delay = 0.4;
                if (F.MilkModRedraw)
                {
                    PenumbraLink.RedrawMe();
                    delay = 1.5;
                }
            }
        }

        pendingEmote = emote;
        pendingEmoteAt = now + delay;
        milkingEmote = 0;   // read back from your character once the loop starts (the game's id can differ from the command's)
        milkingSince = now + delay;
        // Only a safety net: the real end comes from the cow's plugin. Their milk keeps growing and the figure here
        // can be a minute old, so leave plenty of room (Udder balm only makes it faster)
        milkingEndsAt = now + delay + Math.Clamp(cowMilk / Catalog.HandSpeed * 1.5 + 60, 120, 3600);
        nextMilkingCheck = now + 5;
    }

    public bool MilkingSomeone => milkingCow != null;

    public string? MilkingCowName => milkingCow;

    private void WatchMyMilking()
    {
        if (milkingCow == null) return;
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null)
        {
            StopWatchingMilking();
            return;
        }

        if (sgMode)
        {
            WatchSlappyMilking(me);
            return;
        }

        if (cmdMode && !awaitingAllow)
        {
            WatchCommandMilking(me);
            return;
        }

        // A cow who asks first: wait for their answer before doing anything
        if (awaitingAllow)
        {
            if (now < nextMilkingCheck) return;
            nextMilkingCheck = now + 3;
            Net.RefreshMine();
            var cst = HerdMember(milkingCow)?.Status;
            var mine = me.Name.TextValue;
            if (cst != null && cst.HandBy.Equals(mine, StringComparison.OrdinalIgnoreCase))
            {
                // They may have been a while: still next to you? Then the command acts on them (targeted again)
                var askedObj = FindPlayer(milkingCow);
                if (askedObj == null || Vector3.Distance(me.Position, askedObj.Position) > HandRange + 1)
                {
                    var who = milkingCow;
                    StopWatchingMilking();
                    Say($"{who} said yes, but you're not next to them any more. Go to them and press Milk again.", 2);
                    return;
                }

                awaitingAllow = false;
                sawMilking = true;
                Say($"{milkingCow} said yes.", 1);
                if (cmdMode) Plugin.TargetManager.Target = askedObj;
                if (cmdMode) RunMilkCommand(Math.Max(askMilk, Math.Max(cst.Milk, cst.SeedOz / SeedRatio)));
                else StartMilkEmote(askEmote, Math.Max(askMilk, Math.Max(cst.Milk, cst.SeedOz / SeedRatio)));
            }
            else if (cst != null && cst.Refused.Equals(mine, StringComparison.OrdinalIgnoreCase))
            {
                var who = milkingCow;
                StopWatchingMilking();
                Say($"{who} said not now.", 2);
            }
            else if (now - milkingSince > 60)
            {
                var who = milkingCow;
                StopWatchingMilking();
                Say($"{who} didn't answer.", 2);
            }

            return;
        }

        if (pendingEmote != null)
        {
            if (now < pendingEmoteAt) return;
            var e = pendingEmote;
            pendingEmote = null;
            if (!Emotes.Perform(e))
            {
                Diag.Warn("milk", $"The game didn't take {e}");
                StopWatchingMilking();
                return;
            }
        }

        var loop = Emotes.MilkPose(me);
        if (milkingEmote == 0)
        {
            // Remember whichever loop you're actually in once it starts
            if (loop != 0)
            {
                milkingEmote = loop;
                Diag.Info("milk", $"Your emote started ({Emotes.Name(loop)}{(Emotes.Seated(me) ? ", seated" : "")})");
            }
            else if (now - milkingSince > 5)
            {
                Diag.Warn("milk", $"Your emote never started (mode {Emotes.Mode(me)}, emote {Emotes.Name(Emotes.Current(me))})");
                StopWatchingMilking();   // it never started
            }
            return;
        }

        // Slappy & Grabby took over (its animation is going with this cow or bull): stop your emote so it doesn't
        // fight the animation; the milking goes on until they're empty or Slappy & Grabby's animation ends
        var cowObj = milkingCow == null ? null : Plugin.ObjectTable.FirstOrDefault(o => o is IPlayerCharacter pc && pc.Name.TextValue.Equals(milkingCow, StringComparison.OrdinalIgnoreCase));
        // The cow logged out, zoned or walked off: stop after a few seconds (not counted as milking them empty)
        var cowAway = cowObj == null || Vector3.Distance(me.Position, cowObj.Position) > HandRange + 2;
        if (!cowAway) cowAwayAt = 0;
        else if (cowAwayAt == 0) cowAwayAt = now;
        else if (now - cowAwayAt > 5)
        {
            var who = milkingCow;
            if (Emotes.Looping(me) != 0 && !Emotes.Perform("/pet motion")) Emotes.Perform("/pet");
            StopWatchingMilking();
            Say($"{who} isn't next to you any more, so milking stopped.", 2);
            return;
        }

        var sgLive = cowObj != null && Slappy.LiveWith(cowObj.ObjectIndex);
        if (sgLive && !sgTookOver)
        {
            sgTookOver = true;
            if (Emotes.Looping(me) != 0 && !Emotes.Perform("/pet motion")) Emotes.Perform("/pet");
            Diag.Info("milk", "Slappy & Grabby's animation started, so your milking emote stopped");
        }

        // Their plugin ends Slappy & Grabby's animation when the milking ends, so its end counts as the end here too
        // (but not Slappy & Grabby itself unloading or updating)
        var sgEnded = sgTookOver && !sgLive && Slappy.Installed;

        // Stopping or switching emotes yourself ends it here too
        if (!sgTookOver && loop != milkingEmote)
        {
            Diag.Info("milk", $"You stopped or changed your emote (now {Emotes.Name(loop)}), so milking {milkingCow} ended");
            StopWatchingMilking();
            return;
        }

        var done = now >= milkingEndsAt || sgEnded;
        if (!done && now >= nextMilkingCheck)
        {
            nextMilkingCheck = now + 3;
            Net.RefreshMine();
            var st = HerdMember(milkingCow)?.Status;
            var myName = me.Name.TextValue;
            // Their plugin reports right away when a hand milking starts and ends. Only an end counts:
            // until they've reported you milking them, an old "nobody's milking" means nothing.
            var byMe = st != null && st.HandBy.Equals(myName, StringComparison.OrdinalIgnoreCase);
            if (byMe) sawMilking = true;
            else if (sawMilking && st != null) done = true;
            else if (!sawMilking && now - milkingSince > 60)
            {
                // A minute and their plugin never started: they may ask first and haven't said yes, or can't be milked right now
                if (Emotes.Looping(me) != 0 && !Emotes.Perform("/pet motion")) Emotes.Perform("/pet");
                var who = milkingCow;
                StopWatchingMilking();
                Say($"{who} didn't start milking. They may need to press Allow, or can't be milked right now.", 2);
                return;
            }
        }

        if (!done) return;
        var cow = milkingCow;
        // There's no "stop emote" in the game; any other emote ends the loop, so give a quiet pat (no chat text)
        // A sit pose is left alone: you get up when you like
        var seated = Emotes.Seated(me);
        if (Emotes.Looping(me) != 0 && !Emotes.Perform("/pet motion")) Emotes.Perform("/pet");
        if (Slappy.Installed && FindPlayer(cow) is { } emptyCow) Slappy.EndMilkingWith(emptyCow.ObjectIndex, iAmCow: false);
        StopWatchingMilking();
        F.DayCowsMilked++;
        Say(seated ? $"{cow} is empty. You can get up." : $"{cow} is empty.", 1);
    }

    // ----- Farmer chores: cleaning stalls and grooming cows -----

    public static long UnixNow => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Was this stall cleaned by a farmer recently?</summary>
    public static bool Fresh(Stall s) => s.CleanUntil > UnixNow;
    public static TimeSpan FreshLeft(Stall s) => TimeSpan.FromSeconds(Math.Max(0, s.CleanUntil - UnixNow));
    /// <summary>
    /// Time until it can be cleaned again: 2 hours after its last clean (older servers: once half an hour or less of
    /// freshness is left).
    /// </summary>
    public static TimeSpan CleanWait(Stall s) => TimeSpan.FromSeconds(Math.Max(0, s.UseKnown ? s.CleanAgain - UnixNow : s.CleanUntil - UnixNow - 1800));

    /// <summary>The stall's clean-again time and use from the server, unless we just cleaned it (a slow reply can't undo that).</summary>
    private static void SyncUse(Stall s, VelvetDairy.Network.StallInfo si)
    {
        if (si.Used == null) return;
        s.UseKnown = true;
        var again = si.CleanAgain ?? 0;
        if (again < s.CleanAgain) return;
        s.CleanAgain = again;
        s.Used = si.Used.Value;
    }

    /// <summary>The stall you're being milked (or bred) on: the server marks it used, so farmers can clean it again.</summary>
    public string StallInUse => Networked && Active is { Kind: SessionKind.Stall, Stall: { } st } ? st.Id : "";

    /// <summary>Is anyone sitting on this stall right now?</summary>
    public bool StallTaken(Stall s)
    {
        var at = new Vector3(s.X, s.Y, s.Z);
        foreach (var o in Plugin.ObjectTable)
            if (o is IPlayerCharacter pc && Emotes.InPositionLoop(pc) && Vector3.Distance(pc.Position, at) <= Catalog.StallSitRange) return true;
        return false;
    }

    public float DistanceTo(Stall s)
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        return me == null ? -1 : Vector3.Distance(me.Position, new Vector3(s.X, s.Y, s.Z));
    }

    public string? CleanProblem(Stall s)
    {
        var b = Blocked();
        if (b != null) return b;
        if (!Networked || F.NetMember == null) return "Cleaning stalls is for networked dairies.";
        if (!F.NetMember.IsOwner && !IsFarmer) return "Only farmers and the owner clean stalls.";
        if (!AtHome && !VisitCare) return VisitCareWhy ?? "Go to your dairy first.";
        var d = DistanceTo(s);
        if (d < 0 || d > HandRange) return $"Walk up to {s.Name} first (within {HandRange:0} yalms).";
        if (StallTaken(s)) return "Someone is sitting on it. Clean it when it's free.";
        var w = CleanWait(s);
        if (w > TimeSpan.Zero)
            return s.UseKnown ? $"{s.Name} was cleaned less than 2 hours ago. You can clean it again in {Wait(w)}." : $"It's still clean. You can freshen it up again in {Wait(w)}.";
        if (s.UseKnown && !s.Used) return $"Nobody has used {s.Name} since it was last cleaned. Clean it after a cow or bull has been on it.";
        return null;
    }

    private bool cleaning;

    public void CleanStall(Stall s)
    {
        var p = CleanProblem(s);
        if (p != null)
        {
            Fail(p);
            return;
        }

        if (cleaning) return;
        cleaning = true;
        Touch();
        Net.CleanStall(s.Id, until =>
        {
            cleaning = false;
            s.CleanUntil = until;
            if (s.UseKnown)
            {
                s.CleanAgain = UnixNow + 2 * 3600;
                s.Used = false;
            }

            AddFarmerXp(Catalog.CleanXp);
            F.DayCleans++;
            if (AtHome) EarnDairyXp(2);   // visiting: the host dairy gets it (the server)
            Say($"You clean {s.Name}. Cows milked there get +{Catalog.CleanBonus * 100:0}% for an hour. +{Catalog.CleanXp} farmer xp", 1);
            plugin.SaveConfig();
        }, e =>
        {
            cleaning = false;
            Fail(e);
        });
    }

    private readonly Dictionary<string, double> groomReady = new();

    public double GroomWait(string cowId) => groomReady.TryGetValue(cowId, out var t) ? Math.Max(0, t - now) : 0;

    public string? GroomProblem(string cowName, string cowId, float distance)
    {
        var b = Blocked();
        if (b != null) return b;
        if (!IsFarmer) return "Only farmers groom cows.";
        if (!AtHome && !VisitCare) return VisitCareWhy ?? "Go to your dairy first.";
        if (distance < 0 || distance > HandRange) return $"Get within {HandRange:0} yalms of {cowName} first.";
        var w = GroomWait(cowId);
        if (w > 0) return $"You can groom {cowName} again in {Wait(TimeSpan.FromSeconds(w))}.";
        var needs = Net.Mine?.Members.Concat(Net.Mine.Guests).FirstOrDefault(m => m.Id == cowId)?.Status?.Needs;
        var (gm, gp) = TargetNeeds(cowId);
        if (BonusBlocks(gm[3], gp[3], GroomHappyNow * MuskFor(cowId)) && BonusBlocks(gm[2], gp[2], GroomComfyNow * MuskFor(cowId)))
            return $"{cowName} already has Happy and Comfy going at least as big as a groom gives. Groom them once one runs out.";
        return null;
    }

    private bool grooming;

    // ----- Feeding cows and bulls from the dairy shelf (free for the farmer, never for yourself) -----

    private readonly Dictionary<string, double> feedReady = new();
    private bool feeding;

    /// <summary>The first shelf item there's any of (cookies for now).</summary>
    private ShelfItem? FeedStock => Net.Shelf.FirstOrDefault(x => x.Qty > 0 && Catalog.FeedById(x.Item) != null);

    /// <summary>Every treat on the dairy shelf a farmer can feed, with how many there are.</summary>
    public List<(string Item, int Qty)> ShelfFeeds() =>
        Net.Shelf.Where(x => x.Qty > 0 && Catalog.FeedById(x.Item) != null)
            .GroupBy(x => x.Item).Select(g => (g.Key, g.Sum(x => x.Qty))).ToList();

    public string FeedTip =>
        $"Feed them from the dairy's feed bin (their Fed bar) or a treat from the shelf (their Happy bar). Free; +{Catalog.FeedXp} farmer xp. Each one every 15 minutes, whoever gives it.";

    public string? FeedProblem(string name, string id, float distance)
    {
        var b = Blocked();
        if (b != null) return b;
        if (!IsFarmer) return "Only farmers feed from the shelf.";
        if (!AtHome) return "Go to your dairy first.";
        Net.RefreshShelf();
        if (FeedStock == null) return "The dairy shelf is empty. Bake some in the Kitchen.";
        if (distance < 0 || distance > HandRange) return $"Get within {HandRange:0} yalms of {name} first.";
        if (feedReady.TryGetValue(id, out var t) && t > now) return $"{name} can have another treat in {Wait(TimeSpan.FromSeconds(t - now))}.";
        var treatAt = Net.Mine?.Members.Concat(Net.Mine.Guests).FirstOrDefault(m => m.Id == id)?.Status?.TreatAt ?? 0;
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (treatAt > nowUnix) return $"{name} can have another treat in {Wait(TimeSpan.FromSeconds(treatAt - nowUnix))}.";
        return null;
    }

    /// <summary>
    /// A treat or feed for someone else that would do nothing: every bonus it gives is already going for them at least
    /// as big (a bonus never goes on top of the same bonus). Null when it would help.
    /// </summary>
    public string? ShelfBlocked(string id, FeedItem f)
    {
        var (mins, pct) = TargetNeeds(id);
        var k = MuskFor(id);
        var helps = (f.Fed > 0 && !BonusBlocks(mins[0], pct[0], f.Fed * k)) || (f.Happy > 0 && !BonusBlocks(mins[3], pct[3], f.Happy * k))
                    || (f.Water > 0 && !BonusBlocks(mins[1], pct[1], f.Water * k)) || (f.Comfy > 0 && !BonusBlocks(mins[2], pct[2], f.Comfy * k)) || f.Quality > 0 || f.BoostMinutes > 0;
        return helps ? null : "They already have that bonus or a bigger one going.";
    }

    /// <summary>Feed types in the dairy's feed bin (unlocked by the owner with the fund).</summary>
    public List<string> BinFeeds() => (!AtHome && VisitCare ? Net.Visit!.FeedBin : Net.Progress?.FeedBin ?? new List<string> { "hay" }).Where(Catalog.IsBinFeed).ToList();

    // ----- Visiting farmers: groom, water, feed from the bin and clean stalls at a public dairy that allows it -----

    /// <summary>Visiting a public dairy (not your own) as a farmer whose owner lets visiting farmers care for the herd.</summary>
    public bool VisitCare => IsFarmer && GuestHere != null && Net.Visit is { Care: true };

    /// <summary>Why you can't care here as a visitor (null when you can, or when you're not visiting).</summary>
    public string? VisitCareWhy => GuestHere == null || !IsFarmer ? null
        : Net.Visit == null ? "Just a moment..." : !Net.Visit.Care ? $"{Net.Visit.Dairy}'s owner doesn't let visiting farmers care for their herd." : null;

    private List<Stall> visitStalls = new();
    private VisitHerd? visitFrom;

    /// <summary>The visited dairy's stalls, to clean (the same objects from one refresh to the next).</summary>
    public List<Stall> VisitStalls
    {
        get
        {
            var v = Net.Visit;
            if (ReferenceEquals(v, visitFrom)) return visitStalls;
            visitFrom = v;
            var list = new List<Stall>();
            foreach (var si in v?.Stalls ?? new())
            {
                var st = visitStalls.FirstOrDefault(x => x.Id == si.Id) ?? new Stall { Id = si.Id };
                st.Name = si.Name;
                st.X = si.X;
                st.Y = si.Y;
                st.Z = si.Z;
                st.Tier = Math.Clamp(si.Tier, 1, 4);
                st.CleanUntil = Math.Max(si.CleanUntil, st.CleanUntil);
                SyncUse(st, si);
                list.Add(st);
            }

            return visitStalls = list;
        }
    }

    private readonly Dictionary<string, double> binReady = new();
    private bool binFeeding;

    /// <summary>Why a farmer can't feed this cow or bull from the bin right now (null when they can).</summary>
    public string? BinFeedProblem(string name, string id, float distance)
    {
        var b = Blocked();
        if (b != null) return b;
        if (!CanCarry) return "Only farmers and the owner feed from the feed bin.";
        if (!AtHome && !VisitCare) return VisitCareWhy ?? "Go to your dairy first.";
        if (distance < 0 || distance > HandRange) return $"Get within {HandRange:0} yalms of {name} first.";
        if (binReady.TryGetValue(id, out var t) && t > now) return $"{name} can be fed again in {Wait(TimeSpan.FromSeconds(t - now))}.";
        var (mins, pct) = TargetNeeds(id);
        var best = BinFeeds().Select(Catalog.FeedById).Where(f => f != null).Select(f => f!.Fed).DefaultIfEmpty(0).Max() * MuskFor(id);
        if (BonusBlocks(mins[0], pct[0], best)) return $"{name} already has Fed +{pct[0] * 100:0}% ({mins[0]} min left). Only a bigger feed can take over.";
        return null;
    }

    /// <summary>The Feed button in Herd Care: the bin or the shelf has something for them.</summary>
    public string? AnyFeedProblem(string name, string id, float distance)
    {
        var bin = BinFeedProblem(name, id, distance);
        if (bin == null) return null;
        return ShelfHelps(name, id, distance) ? null : bin;
    }

    /// <summary>A treat on the dairy shelf they can have now that would actually do something for them.</summary>
    private bool ShelfHelps(string name, string id, float distance) =>
        AtHome && FeedProblem(name, id, distance) == null &&
        ShelfFeeds().Any(x => Catalog.FeedById(x.Item1) is { } f && ShelfBlocked(id, f) == null);

    /// <summary>The Feed button's tooltip when it can be pressed: says so when only a treat would work right now.</summary>
    public string FeedButtonTip(string name, string id, float distance) =>
        BinFeedProblem(name, id, distance) is { } bin ? $"{bin} A treat from the dairy shelf still works." : FeedTip;

    // ----- Seed: Velvet musk, the Breeding season and the Experimental lab -----

    public float SeedTankOz => Net.Progress?.Tank?.Seed ?? 0;
    private bool musking;

    /// <summary>Why a farmer can't put musk on this cow or bull right now (null when they can).</summary>
    public string? MuskProblem(string name, string id, float distance)
    {
        var b = Blocked();
        if (b != null) return b;
        if (!CanCarry) return "Only farmers and the owner put musk on the herd.";
        if (!AtHome) return "Go to your dairy first.";
        if (distance < 0 || distance > HandRange) return $"Get within {HandRange:0} yalms of {name} first.";
        if (TargetMusk(id)) return $"{name} is already wearing musk.";
        if (SeedTankOz < Catalog.MuskOz) return $"Musk takes {Units.Oz(Catalog.MuskOz, "0")} from the seed tank (it has {Units.Oz(SeedTankOz, "0.#")}).";
        if (RuleSeed(Catalog.MuskOz) is { } rule) return rule;
        return musking ? "One moment..." : null;
    }

    public void PutMusk(string name, string id, float distance)
    {
        if (MuskProblem(name, id, distance) is { } p)
        {
            Fail(p);
            return;
        }

        Touch();
        musking = true;
        Net.Musk(id, r =>
        {
            musking = false;
            AddFarmerXp(Catalog.MuskXp);
            Say($"You put Velvet musk on {name}: your care on them gives half as much again for {r.Minutes} minutes. Used {Units.Oz(Catalog.MuskOz, "0")} of seed; {Units.Oz(r.Tank, "0.#")} left in the seed tank. +{Catalog.MuskXp} farmer xp", 1);
        }, e =>
        {
            musking = false;
            Fail(e);
        });
    }

    private bool pouring;

    public void SeasonPour(float oz)
    {
        if (pouring) return;
        pouring = true;
        Net.SeasonPour(oz, r =>
        {
            pouring = false;
            var fxp = Math.Max(1, (int)Math.Round(r.Oz));
            AddFarmerXp(fxp);
            Say($"You poured {Units.Oz(r.Oz, "0.#")} of seed into the Breeding season: +{r.Xp} dairy xp, +{fxp} farmer xp." +
                (r.Pct > 0 ? $" Everyone's milk and seed is +{r.Pct}% now." : ""), 1);
        }, e =>
        {
            pouring = false;
            Fail(e);
        });
    }

    private bool experimenting;

    public string? LabProblem(string catalyst)
    {
        var b = Blocked();
        if (b != null) return b;
        if (!CanCarry) return "Only farmers and the owner use the lab.";
        if (FarmerLevel < Catalog.LabLevel) return $"The lab opens at farmer level {Catalog.LabLevel}, with flour (you're {FarmerLevel}).";
        if (!AtHome) return "Go to your dairy to use its lab.";
        var lab = Net.Lab;
        if (lab == null) return "One moment...";
        if (lab.Tank < lab.SeedOz) return $"Each experiment takes {Units.Oz(lab.SeedOz, "0")} from the seed tank (it has {Units.Oz(lab.Tank, "0.#")}).";
        if (lab.ReadyAt > UnixNow) return $"Your next experiment is ready in {Wait(TimeSpan.FromSeconds(lab.ReadyAt - UnixNow))}.";
        if (RuleSeed(lab.SeedOz) is { } rule) return rule;
        if (catalyst == "milk" && Carried < lab.MilkOz) return $"Milk as a catalyst takes {Units.Oz(lab.MilkOz, "0")} from your jugs. Fill them at the top of the Kitchen.";
        if (catalyst != "milk" && Net.DairyPantry.GetValueOrDefault(catalyst) < lab.PantryCost)
            return $"{Catalog.MadeName(catalyst)} as a catalyst takes {lab.PantryCost} from the dairy pantry. Make some in the Kitchen.";
        return experimenting ? "One moment..." : null;
    }

    public void LabTry(string catalyst)
    {
        if (LabProblem(catalyst) is { } p)
        {
            Fail(p);
            return;
        }

        Touch();
        experimenting = true;
        var milkOz = Net.Lab?.MilkOz ?? 40;
        Net.LabTry(catalyst, r =>
        {
            experimenting = false;
            if (Net.Lab != null) Net.Lab.ReadyAt = r.ReadyAt;
            if (catalyst == "milk")
            {
                // The server took it from your jugs: take it here too
                var left = milkOz;
                for (var g = 0; g < Grades.Count && left > 0; g++)
                {
                    var take = Math.Min(left, F.Tank![g]);
                    F.Tank[g] -= take;
                    left -= take;
                }
            }

            AddFarmerXp(Catalog.LabXp);
            Say(r.Found is { } f ? $"Discovery! Your dairy found {f.Name}: {f.What} +{Catalog.LabXp} farmer xp"
                : $"The mixture bubbles: +{r.Gain} research ({r.Points} / {Net.Lab?.Need ?? 20}). +{Catalog.LabXp} farmer xp", 1);
            plugin.SaveConfig();
        }, e =>
        {
            experimenting = false;
            Fail(e);
        });
    }

    private readonly Dictionary<string, double> waterReady = new();

    /// <summary>Why a farmer can't water this cow or bull right now (null when they can).</summary>
    public string? WaterProblem(string name, string id, float distance)
    {
        var b = Blocked();
        if (b != null) return b;
        if (!CanCarry) return "Only farmers and the owner water the herd.";
        if (!AtHome && !VisitCare) return VisitCareWhy ?? "Go to your dairy first.";
        if (distance < 0 || distance > HandRange) return $"Get within {HandRange:0} yalms of {name} first.";
        if (waterReady.TryGetValue(id, out var t) && t > now) return $"{name} can be watered again in {Wait(TimeSpan.FromSeconds(t - now))}.";
        var (mins, pct) = TargetNeeds(id);
        if (BonusBlocks(mins[1], pct[1], WaterNow * MuskFor(id))) return $"{name} already has Watered +{pct[1] * 100:0}% ({mins[1]} min left). Only a bigger one can take over.";
        return null;
    }

    public void WaterCow(string name, string id, float distance)
    {
        if (WaterProblem(name, id, distance) is { } p)
        {
            Fail(p);
            return;
        }

        Touch();
        waterReady[id] = now + Catalog.NeedCooldownMinutes * 60;
        Net.FeedBin("water", id, () =>
        {
            AddFarmerXp(Catalog.FeedXp);
            if (AtHome) EarnDairyXp(2);   // visiting: the host dairy gets it (the server)
            Say($"You bring {name} fresh water: Watered +{Catalog.FarmerWater * 100:0}% for {Catalog.NeedMinutes:0} minutes. +{Catalog.FeedXp} farmer xp", 1);
        }, e =>
        {
            waterReady[id] = now + WaitFromServer(e, 60);
            Fail(e);
        });
    }

    public void FeedFromBin(string name, string id, float distance, string item)
    {
        var p = BinFeedProblem(name, id, distance);
        if (p != null)
        {
            Fail(p);
            return;
        }

        if (binFeeding) return;
        binFeeding = true;
        Touch();
        Net.FeedBin(item, id, () =>
        {
            binFeeding = false;
            binReady[id] = now + Catalog.NeedCooldownMinutes * 60;
            AddFarmerXp(Catalog.FeedXp);
            if (AtHome) EarnDairyXp(2);   // visiting: the host dairy gets it (the server)
            Say($"You feed {name} {Catalog.MadeName(item).ToLowerInvariant()} from the feed bin. +{Catalog.FeedXp} farmer xp", 1);
        }, e =>
        {
            binFeeding = false;
            binReady[id] = now + WaitFromServer(e, 60);
            Fail(e);
        });
    }

    /// <summary>Dev server: hand milk a test bot (it has no character to stand by, so no emote).</summary>
    public void MilkBot(MemberInfo bot)
    {
        if (!CanCarry || !AtHome)
        {
            Fail("Farmers and the owner hand milk, in the dairy.");
            return;
        }

        Touch();
        Net.MilkBot(bot.Id, r =>
        {
            F.DayCowsMilked++;
            plugin.SaveConfig();
            Say($"You hand milk {bot.Name}: {Units.Oz(r.Oz, "0.##")}{(r.Seed ? " of seed" : "")} into the dairy's tank. Your share ({r.Coins} coins) is on the way.", 1);
        }, e => Fail(e));
    }

    public void SetBots(bool on) =>
        Net.SetBots(on, () => Say(on ? "Test bots added: Daisy (cow), Hank (farmer) and Brutus (bull)." : "Test bots removed.", 1), e => Fail(e));

    /// <summary>Dev server: a bot-run public dairy you made, for testing visiting as a guest.</summary>
    public bool HasTestDairy => F.TestDairyMade;

    /// <summary>Dev server: makes a public test dairy (owned by a bot, with a bot cow and farmer) in a box centered on you.</summary>
    public void MakeTestDairyHere()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return;
        if (Estate.Island(Plugin.ClientState.TerritoryType)) { Fail("Test dairies can't go on an island."); return; }
        var house = Estate.Current();
        var area = new DairyArea
        {
            Territory = Plugin.ClientState.TerritoryType,
            World = me.CurrentWorld.RowId,
            House = Estate.PlaceKey(),
            X = me.Position.X, Y = me.Position.Y, Z = me.Position.Z,
            Rot = me.Rotation,
            MapId = Plugin.ClientState.MapId,
            Zone = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(Plugin.ClientState.TerritoryType)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "",
            Width = house != null ? 10 : 16,
            Length = house != null ? 10 : 12,
        };
        var world = me.CurrentWorld.ValueNullable;
        var outdoor = area.House.Length == 0 && Estate.DistrictKind(area.Territory) > 0;
        var body = new
        {
            on = true,
            area,
            worldName = world?.Name.ExtractText() ?? "",
            dcName = world?.DataCenter.ValueNullable?.Name.ExtractText() ?? "",
            outdoorWard = outdoor ? Housing.OutdoorWard() : 0,
            outdoorPlot = outdoor ? Housing.OutdoorPlot() : 0,
            districtKind = outdoor ? Estate.DistrictKind(area.Territory) : 0,
        };
        Net.SetTestDairy(body, () =>
        {
            F.TestDairyMade = true;
            plugin.SaveConfig();
            Say("Test Pasture (dev) is set up around you: a public dairy owned by Test Bot, with Bessie (a cow) and Clyde (a farmer). "
                + "Sit on a seat in it and press Add a test stall here. Walk in and out to test visiting as a guest.", 1);
        }, e => Fail(e));
    }

    public void AddTestStallHere()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return;
        if (!Where.Seated) { Fail("Sit on the seat you want as the test stall."); return; }
        Net.AddTestStall(me.Position.X, me.Position.Y, me.Position.Z, () => Say("A test stall is set up here in Test Pasture.", 1), e => Fail(e));
    }

    public void RemoveTestDairy() =>
        Net.SetTestDairy(new { on = false }, () =>
        {
            F.TestDairyMade = false;
            plugin.SaveConfig();
            Say("Test Pasture is gone.", 1);
        }, e => Fail(e));

    public void BuyFeedBin(string item, string name) =>
        Net.BuyFeedBin(item, () => Say($"{name} is in the dairy's feed bin now.", 1), e => Fail(e));

    public void StartPump() =>
        Net.StartPump(() => Say("The Velvet pump is running: everyone's milk and seed are faster.", 1), e => Fail(e));

        /// <summary>Cow quotas (milk) and bull quotas (seed): farmers set them for others, the owner for anyone. Farmers have no quota.</summary>
    public bool CanSetQuota(MemberInfo m, bool bull = false) =>
        Networked && F.NetMember != null && m.Has(bull ? "bull" : "cow") && (IsOwner || (IsFarmer && m.Id != Net.Mine?.You?.Id));

    public void SetQuota(MemberInfo m, float oz, bool bull = false)
    {
        if (!CanSetQuota(m, bull))
        {
            Fail("Farmers set cows' and bulls' quotas; the owner sets anyone's.");
            return;
        }

        oz = bull ? Math.Clamp(MathF.Round(oz * 10) / 10, Catalog.QuotaMinSeed, Catalog.QuotaMaxSeed) : Math.Clamp(MathF.Round(oz), Catalog.QuotaMinOz, Catalog.QuotaMaxOz);
        Net.SetQuota(m.Id, oz, bull, () => Say($"{m.Name}'s {(bull ? "bull" : "cow")} quota is {Units.Oz(oz, bull ? "0.#" : "0")} of {(bull ? "seed" : "milk")} a day now.", 1), e => Fail(e));
    }

    public void FeedFromShelf(string name, string id, float distance, string? which = null)
    {
        var p = FeedProblem(name, id, distance);
        if (p != null)
        {
            Fail(p);
            return;
        }

        if (feeding) return;
        feeding = true;
        Touch();
        var item = which != null && ShelfFeeds().Any(x => x.Item == which) ? which : FeedStock!.Item;
        Net.FeedShelf(item, id, () =>
        {
            feeding = false;
            feedReady[id] = now + 15 * 60;
            AddFarmerXp(Catalog.FeedXp);
            EarnDairyXp(2);
            Say($"You feed {name} {Catalog.MadeName(item).ToLowerInvariant()} from the shelf. +{Catalog.FeedXp} farmer xp", 1);
        }, e =>
        {
            feeding = false;
            feedReady[id] = now + WaitFromServer(e, 60);
            Fail(e);
        });
    }

    public void Groom(string cowName, string cowId, float distance)
    {
        var p = GroomProblem(cowName, cowId, distance);
        if (p != null)
        {
            Fail(p);
            return;
        }

        if (grooming) return;
        grooming = true;
        Touch();
        Net.Groom(cowId, () =>
        {
            grooming = false;
            groomReady[cowId] = now + 15 * 60;
            AddFarmerXp(Catalog.GroomXp);
            F.DayGrooms++;
            if (AtHome) EarnDairyXp(2);   // visiting: the host dairy gets it (the server)
            Say($"You groom {cowName}: Happy +{Catalog.GroomHappy * 100:0}% and Comfy +{Catalog.GroomComfy * 100:0}% for {Catalog.NeedMinutes:0} minutes. +{Catalog.GroomXp} farmer xp", 1);
        }, e =>
        {
            grooming = false;
            // The server knows the real wait ("again in 11 min"): use it, so the button stays off that long
            groomReady[cowId] = now + WaitFromServer(e, 60);
            Fail(e);
        });
    }

    /// <summary>Seconds from a server message like "again in 11 min" (or "in 11 min"); the fallback when there's none.</summary>
    private static double WaitFromServer(string message, double fallback)
    {
        var m = System.Text.RegularExpressions.Regex.Match(message, @"in (\d+) min");
        return m.Success && int.TryParse(m.Groups[1].Value, out var min) ? min * 60 : fallback;
    }

    public HashSet<ushort> HandEmoteIds() => F.HandEmotes!.Select(Emotes.Find).Where(id => id != 0).ToHashSet();

    private bool handFlowing;
    private double nextHandHint, nextSquirt;
    private readonly Dictionary<string, double> declinedUntil = new();

    /// <summary>A farmer pressing Milk on you while you ask first ("Farmers can start milking me without asking" off).</summary>
    public Farmhand? MilkAsk { get; private set; }

    private string refusedName = "";
    private double refusedUntil;

    /// <summary>The farmer you just told "Not now" (for two minutes), so their plugin stops waiting.</summary>
    public string RefusedFarmer => now < refusedUntil ? refusedName : "";

    public bool MilkAskFromSlappy => askFromSlappy;
    private bool askFromSlappy;   // the pop-up is for a Slappy & Grabby stroke (Allow starts it as that)

    public void AnswerMilkAsk(bool allow)
    {
        if (MilkAsk is not { } f) return;
        MilkAsk = null;
        Touch();
        if (allow) StartHand(f, fromSlappy: askFromSlappy);
        else
        {
            declinedUntil[Key(f)] = now + 120;   // they can ask again in 2 minutes
            refusedName = f.Name;
            refusedUntil = now + 120;
            if (Networked) Net.Poke();             // so their plugin hears it right away
            Say($"You told {f.Name} not now.", 0);
        }
    }

    /// <summary>Is this farmer milking you right now: a looping emote or sit pose (yours, or any if allowed), close, and targeting you?</summary>
    private bool Milking(FarmhandSight s) =>
        s.Present && s.Emote != 0 && s.Distance <= HandRange && (!HandNeedsTarget || s.TargetingYou) &&
        (F.AnyLoopEmote || HandEmoteIds().Contains(s.Emote));

    private double nextIntentCheck;

    /// <summary>
    /// Did this farmer press Milk on you? A looping emote alone never milks anyone: their plugin has to say they mean you.
    /// When someone is looping near you and we haven't heard yet, ask the server again (every few seconds).
    /// </summary>
    private bool PressedMilkOnMe(Farmhand f)
    {
        // Test farmhands, and farmhands in a dairy that isn't on the network (you start those yourself)
        if (f.IsTest || !Networked) return true;
        var myName = Plugin.ObjectTable.LocalPlayer?.Name.TextValue ?? "";
        if (Where.Guest)
        {
            // A farmer of the dairy you're visiting: the server sends who each pressed Milk on with every heartbeat
            var gf = GuestHere?.Farmers.FirstOrDefault(x => x.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase));
            if (gf != null && myName.Length > 0 && gf.Milking.Equals(myName, StringComparison.OrdinalIgnoreCase)) return true;
            Net.BeatWithin(5);
            return false;
        }

        var st = Net.Mine?.Members.FirstOrDefault(m => m.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase))?.Status;
        if (st != null && myName.Length > 0 && st.Milking.Equals(myName, StringComparison.OrdinalIgnoreCase)) return true;
        if (now >= nextIntentCheck)
        {
            nextIntentCheck = now + 3;
            Net.RefreshMine();
        }

        return false;
    }

    /// <summary>A farmer milking you: holding the loop close by, and they pressed Milk on you.</summary>
    private bool MilkingMe(Farmhand f, FarmhandSight s) => (Milking(s) && PressedMilkOnMe(f)) || SlappyStroking(f, s) || CommandMilking(f, s);

    /// <summary>
    /// A farmer who milks with a plugin command (like Slappy &amp; Grabby's Grab Tits) does no emote: their pressing Milk on
    /// you (their plugin tells the server, and clears it when they stop), close by and targeting you, is the milking.
    /// </summary>
    private bool CommandMilking(Farmhand f, FarmhandSight s) =>
        s.Present && s.Distance <= HandRange + 1 && s.TargetingYou && !f.IsTest && PressedMilkOnMe(f);

    /// <summary>
    /// A farmer stroking you in Slappy &amp; Grabby (your shaft in their hand) milks your seed, once they've pressed Milk
    /// on you. Without that press it's only the animation (a cow or bull can start it themselves with Give), so it
    /// doesn't count. Bulls only, with the setting on.
    /// </summary>
    private bool SlappyStroking(Farmhand f, FarmhandSight s) =>
        F.SlappyGrabby && ProducesSeed && !f.IsTest && s.Present && s.Distance <= SlappyRange && PressedMilkOnMe(f)
        && HandObject(f) is { } o && Slappy.StrokedBy(o.ObjectIndex);

    /// <summary>Slappy &amp; Grabby keeps you in reach of each other's hands; a little slack for its poses.</summary>
    private const float SlappyRange = 5f;

    /// <summary>A farmer close by, targeting you, who pressed Milk on you (they wait for your Allow before the emote).</summary>
    private bool AskingMe(Farmhand f) => Sight(f) is { Present: true, TargetingYou: true } s && s.Distance <= HandRange && PressedMilkOnMe(f);

    /// <summary>Adds whatever emote this farmhand is doing right now to the milking emotes.</summary>
    public bool RecordEmote(Farmhand fh)
    {
        var sight = Sight(fh);
        if (!sight.Present || sight.Emote == 0) return Fail("They aren't doing an emote right now.");
        var cmd = Emotes.Command(sight.Emote);
        if (cmd.Length == 0) return Fail("That emote has no text command.");
        if (cmd.Equals("/kneel", StringComparison.OrdinalIgnoreCase)) return Fail("/kneel doesn't work for hand milking.");
        if (F.HandEmotes!.Any(e => e.Equals(cmd, StringComparison.OrdinalIgnoreCase))) return Fail($"{cmd} is already a milking emote.");
        F.HandEmotes!.Add(cmd);
        Say($"{cmd} now counts as a milking emote.", 1);
        plugin.SaveConfig();
        return true;
    }

    /// <summary>Finds your farmhands nearby and turns their emotes into strokes.</summary>
    private void WatchFarmhands()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return;

        if (now >= nextScan)
        {
            nextScan = now + 0.5;
            handObjects.Clear();
            var wanted = Farmhands.Where(f => !f.IsTest).ToList();
            if (wanted.Count > 0)
            {
                foreach (var o in Plugin.ObjectTable)
                {
                    if (o is not IPlayerCharacter pc || pc.GameObjectId == me.GameObjectId) continue;
                    // Match by name (a member's listed world can be where they registered, not their home world)
                    var fh = wanted.FirstOrDefault(f => f.Name.Equals(pc.Name.TextValue, StringComparison.OrdinalIgnoreCase) && (f.WorldId == 0 || f.WorldId == pc.HomeWorld.RowId))
                             ?? wanted.FirstOrDefault(f => f.Name.Equals(pc.Name.TextValue, StringComparison.OrdinalIgnoreCase));
                    if (fh != null) handObjects[Key(fh)] = pc;
                }
            }
        }

        // A farmer close by and targeting you may be grooming or milking you: check in with the server sooner
        if (Networked && Farmhands.Any(f => !f.IsTest && Sight(f) is { Present: true, TargetingYou: true } s && s.Distance <= HandRange))
            Net.BeatWithin(Active != null ? 5 : 10);   // being milked: the farmer sees your milk go down sooner

        // A farmer of your dairy (or one you're visiting) stroking you in Slappy & Grabby: that's hand milking your seed
        if (Active == null && Networked && Producer)
            foreach (var f in Farmhands.Where(f => !f.IsTest))
            {
                if (!SlappyStroking(f, Sight(f))) continue;
                var why = HandProblem(f);
                if (why != null)
                {
                    if (now >= nextHandHint)
                    {
                        nextHandHint = now + 20;
                        Say($"{f.Name} is stroking you, but: {why}", 2);
                    }

                    continue;
                }

                // You ask first ("start without asking" off, or a guest): Slappy & Grabby's own yes isn't Eorzea
                // Milkers' yes, so the same pop-up comes up before it counts as milking
                if (!F.AutoHand || Where.Guest)
                {
                    if (MilkAsk != null || (declinedUntil.TryGetValue(Key(f), out var no) && now < no)) continue;
                    MilkAsk = f;
                    askFromSlappy = true;
                    Say($"{f.Name} is stroking you in Slappy & Grabby. Allow it to count as milking?", 1);
                    break;
                }

                if (StartHand(f, fromSlappy: true)) return;
            }

        // "Farmers can start milking me without asking" is off: a farmer pressing Milk on you asks first (a pop-up)
        if (MilkAsk is { } asking && (Active != null || !(askFromSlappy ? SlappyStroking(asking, Sight(asking)) : AskingMe(asking)) || HandProblem(asking) != null))
            MilkAsk = null;
        // A guest always gets asked first (farmers of another dairy)
        if (Active == null && (!F.AutoHand || Where.Guest) && Networked && Producer && MilkAsk == null)
            foreach (var f in Farmhands.Where(f => !f.IsTest))
            {
                if (declinedUntil.TryGetValue(Key(f), out var until) && now < until) continue;
                if (!AskingMe(f) || HandProblem(f) != null) continue;
                MilkAsk = f;
                askFromSlappy = false;
                Say($"{f.Name} wants to milk you.", 1);
                break;
            }

        // A farmer of your dairy can start milking you just by targeting you and using one of your milking emotes
        if (Active == null && F.AutoHand && !Where.Guest && Networked && Producer)
        {
            foreach (var f in Farmhands.Where(f => !f.IsTest))
            {
                if (!MilkingMe(f, Sight(f))) continue;
                var why = HandProblem(f);
                if (why != null)
                {
                    if (now >= nextHandHint)
                    {
                        nextHandHint = now + 20;
                        Say($"{f.Name} wants to milk you, but: {why}", 2);
                    }

                    continue;
                }

                if (StartHand(f)) Say($"{f.Name} is milking you.", 1);
                return;
            }
        }

        var s = Active;
        if (s?.Kind != SessionKind.Hand || s.Hand!.IsTest) return;

        // Milk flows while the farmer keeps a milking emote going, close by and targeting you
        var fhand = s.Hand;
        handFlowing = MilkingMe(fhand, Sight(fhand));
        if (handFlowing) s.LastActivity = now;
    }

    // =================================================================
    // Dairy and stalls
    // =================================================================

    /// <summary>Null when you can register the house you're standing in; otherwise why not.</summary>
    public string? DairyHereProblem()
    {
        if (Blocked() != null) return Blocked();
        if (Networked)
        {
            if (OwnedDairy is { } own && F.NetMember?.IsOwner != true) return $"You already own {own.Name}. Switch to it to change it.";
            if (Draft == null) return "Mark out your dairy's area first.";
            return null;
        }

        if (Estate.Current() == null) return "Go inside the house you want to use as your dairy.";
        return null;
    }

    /// <summary>Registers your own estate as your dairy (on the network when it's up, otherwise locally).</summary>
    public bool RegisterDairyHere(string name)
    {
        var p = DairyHereProblem();
        if (p != null) return Fail(p);
        var me = Plugin.ObjectTable.LocalPlayer!;
        var clean = string.IsNullOrWhiteSpace(name) ? "My Dairy" : name.Trim();

        if (Networked)
        {
            PublishDairy(clean, Draft);
            return true;
        }

        var (ward, plot) = Housing.Current();
        var moved = F.Dairy != null;
        F.Dairy = new DairyPlace
        {
            Name = clean,
            Territory = Plugin.ClientState.TerritoryType,
            World = me.CurrentWorld.RowId,
            WorldName = me.CurrentWorld.ValueNullable?.Name.ExtractText() ?? "",
            Ward = ward,
            Plot = plot,
            X = me.Position.X,
            Y = me.Position.Y,
            Z = me.Position.Z,
        };
        if (moved)
        {
            F.Stalls!.Clear(); // old stall spots belong to the old house
            Stop("Dairy moved.");
        }

        Say($"{F.Dairy.Name} is registered.", 1);
        plugin.SaveConfig();
        return true;
    }

    /// <summary>Sends your dairy and its listing settings to the network. Also used to save listing changes.</summary>
    /// <summary>Sends your dairy to the network: a new or moved area, or just the name, listing and your role.</summary>
    public void PublishDairy(string name, DairyArea? area = null)
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return;
        // The world (and its data center) is the dairy's, not wherever you happen to be standing: a new or moved
        // area's world, else the world your dairy is already on, else here
        var worldId = area?.World
                      ?? (F.NetMember?.IsOwner == true && Net.Mine?.Dairy is { World: > 0 } d ? d.World : (uint?)null)
                      ?? me.CurrentWorld.RowId;
        var world = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault(worldId) ?? me.CurrentWorld.ValueNullable;
        var body = new
        {
            name,
            description = F.ListDescription,
            isPublic = F.ListPublic,
            showOwner = F.ListShowName,
            ownerName = me.Name.TextValue,
            worldName = world?.Name.ExtractText() ?? "",
            dcName = world?.DataCenter.ValueNullable?.Name.ExtractText() ?? "",
            namesFor = worldId,   // the world those names belong to: the server only takes them if it's the dairy's world
            role = F.OwnerRoles!.FirstOrDefault() ?? "none",
            roles = F.OwnerRoles,
            area,
            // An outdoor box in a residential district: its ward (for the Dairies list and Visit)
            outdoorWard = area is { House.Length: 0 } && Estate.DistrictKind(area.Territory) > 0 ? Housing.OutdoorWard() : 0,
            outdoorPlot = area is { House.Length: 0 } && Estate.DistrictKind(area.Territory) > 0 ? Housing.OutdoorPlot() : 0,   // the yard it's in, if any
            districtKind = area is { House.Length: 0 } ? Estate.DistrictKind(area.Territory) : 0,
        };
        var isNew = F.NetMember?.IsOwner != true;
        Net.PutDairy(body, _ =>
        {
            if (area != null) Draft = null;
            Say(isNew ? $"{name} is registered on the network. You own it." : area != null ? $"{name}'s area is saved." : $"{name} is updated.", 1);
        }, e => Fail(e));
    }

    // ----- Marking out the dairy's area -----

    /// <summary>The box being set up (drawn on the ground while it's set).</summary>
    public DairyArea? Draft { get; private set; }
    /// <summary>The box being marked is the dairy's private place, not its public area.</summary>
    public bool DraftPrivate { get; private set; }
    /// <summary>You're in your dairy's private place (members only; visitors never see it).</summary>
    public bool InPrivatePlace { get; private set; }

    private static bool SameArea(DairyArea? a, DairyArea? b) =>
        a == null ? b == null : b != null && a.Territory == b.Territory && a.World == b.World && a.House == b.House &&
                                 a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.Width == b.Width && a.Length == b.Length && a.Rot == b.Rot && a.Height == b.Height && a.WholeHouse == b.WholeHouse;

    /// <summary>
    /// Which copy of the zone to tell the server you're in. On your island or in an inn room, a dairy box made before
    /// those were told apart has no owner on it, so it's matched the old way ("") until it's saved again as yours.
    /// </summary>
    private string PositionKey()
    {
        var key = Estate.PlaceKey();
        if (Estate.Current() != null || !Estate.SoloPlace(Plugin.ClientState.TerritoryType)) return key;
        var boxes = new[] { F.NetMember?.Area, F.NetMember?.PrivateArea };
        return boxes.Any(b => b != null && b.Territory == Plugin.ClientState.TerritoryType && b.House == key) ? key : "";
    }

    /// <summary>Where you are, for the server to tell which dairy (if any) you're standing in.</summary>
    public object? Position()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return null;
        return new
        {
            territory = Plugin.ClientState.TerritoryType,
            world = me.CurrentWorld.RowId,
            house = PositionKey(),
            x = me.Position.X, y = me.Position.Y, z = me.Position.Z,
        };
    }

    private static bool InArea(DairyArea a, Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter me)
    {
        if (Plugin.ClientState.TerritoryType != a.Territory || me.CurrentWorld.RowId != a.World) return false;
        var house = Estate.Current();
        // Islands: any island counts (you can be on a friend's), so the box's house is ignored; the server only
        // counts you for your own dairy there
        if (Estate.Island(a.Territory))
        {
            if (house != null) return false;
        }
        else if (a.House.Length > 0)
        {
            if (house != null)
            {
                if (!ulong.TryParse(a.House, out var hid) || !Estate.Same(hid, house.Value.HouseId)) return false;
            }
            // Your island or inn room: the box is yours only
            else if (a.House != Estate.PlaceKey()) return false;
        }
        // A box with no house: outdoors, or an island / inn room box from before they were told apart (still works)
        else if (house != null) return false;

        return a.Contains(me.Position);
    }

    private bool soloFixed;

    /// <summary>
    /// A dairy marked on an Island Sanctuary or in an inn room before those were told apart by whose they are:
    /// the first time its owner is back there, it's saved again as theirs, so it stops clashing with other players' copies.
    /// </summary>
    private void FixSoloArea()
    {
        if (soloFixed || !Networked || F.NetMember is not { IsOwner: true, Area: { House.Length: 0 } a }) return;
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null || Plugin.ClientState.TerritoryType != a.Territory || me.CurrentWorld.RowId != a.World || !Estate.SoloPlace(a.Territory)) return;
        var key = Estate.PlaceKey();
        if (key.Length == 0) return;
        soloFixed = true;
        var mine = a.Copy();
        mine.House = key;
        PublishDairy(F.NetMember.Dairy, mine);
    }

    /// <summary>Starts marking out the dairy: your current box if you're there, or a new one centered on you.</summary>
    public void StartDraft(bool privatePlace = false)
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return;
        DraftPrivate = privatePlace;
        var cur = privatePlace ? F.NetMember?.PrivateArea : F.NetMember?.Area;
        if (cur is { WholeHouse: true }) cur = null;   // drawing borders replaces a whole-house place with a box
        if (cur != null && InArea(cur, me) || cur != null && Plugin.ClientState.TerritoryType == cur.Territory && me.CurrentWorld.RowId == cur.World)
        {
            Draft = cur.Copy();
            return;
        }

        var house = Estate.Current();
        Draft = new DairyArea
        {
            Territory = Plugin.ClientState.TerritoryType,
            World = me.CurrentWorld.RowId,
            House = Estate.PlaceKey(),
            X = me.Position.X, Y = me.Position.Y, Z = me.Position.Z,
            Rot = me.Rotation,
            MapId = Plugin.ClientState.MapId,
            Zone = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(Plugin.ClientState.TerritoryType)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "",
            Width = house != null ? 10 : 16,
            Length = house != null ? 10 : 12,
        };
    }

    public void CenterDraftOnMe()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (Draft == null || me == null) return;
        if (Plugin.ClientState.TerritoryType != Draft.Territory)
        {
            Fail("You're in a different zone now. Cancel and start again here.");
            return;
        }

        Draft.X = me.Position.X;
        Draft.Y = me.Position.Y;
        Draft.Z = me.Position.Z;
    }

    public void FaceDraftMyWay()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (Draft != null && me != null) Draft.Rot = me.Rotation;
    }

    public void CancelDraft() => Draft = null;

    /// <summary>Saves a moved or resized area for the dairy you own.</summary>
    public void SaveDraft()
    {
        if (Draft == null || F.NetMember?.IsOwner != true) return;
        if (Plugin.ClientState.TerritoryType != Draft.Territory)
        {
            Fail("Go back to where you marked the area to save it.");
            return;
        }

        if (DraftPrivate)
        {
            var area = Draft;
            area.WholeHouse = false;
            Net.SetPrivatePlace(area, () =>
            {
                F.NetMember!.PrivateArea = area;
                Draft = null;
                Say("Your dairy's private place is saved. Members count as in the dairy there; visitors never see it.", 1);
                plugin.SaveConfig();
            }, e => Fail(e));
            return;
        }

        PublishDairy(F.NetMember.Dairy, Draft);
    }

    /// <summary>The whole house or apartment you're in becomes the dairy's private place (no box to draw).</summary>
    public string? WholeHouseProblem()
    {
        if (F.NetMember?.IsOwner != true) return "Only the owner sets the private place.";
        if (Estate.Current() == null) return "Go inside your house or apartment first.";
        return null;
    }

    public void UseWholeHouseAsPrivate()
    {
        var p = WholeHouseProblem();
        var me = Plugin.ObjectTable.LocalPlayer;
        if (p != null || me == null)
        {
            if (p != null) Fail(p);
            return;
        }

        var area = new DairyArea
        {
            Territory = Plugin.ClientState.TerritoryType,
            World = me.CurrentWorld.RowId,
            House = Estate.Current()!.Value.HouseId.ToString(),
            X = me.Position.X, Y = me.Position.Y, Z = me.Position.Z,
            Width = 10, Length = 10,
            MapId = Plugin.ClientState.MapId,
            Zone = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(Plugin.ClientState.TerritoryType)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "",
            WholeHouse = true,
        };
        Draft = null;
        Net.SetPrivatePlace(area, () =>
        {
            F.NetMember!.PrivateArea = area;
            Say("This whole house is now your dairy's private place. Members count as in the dairy anywhere inside it.", 1);
            plugin.SaveConfig();
        }, e => Fail(e));
    }

    public void RemovePrivatePlace()
    {
        if (F.NetMember?.IsOwner != true) return;
        Net.RemovePrivatePlace(() =>
        {
            F.NetMember!.PrivateArea = null;
            Say("The private place is removed. Stalls there stop working.", 1);
            plugin.SaveConfig();
        }, e => Fail(e));
    }

    public void RenameDairy(string name)
    {
        if (F.Dairy == null || string.IsNullOrWhiteSpace(name)) return;
        F.Dairy.Name = name.Trim();
        plugin.SaveConfig();
    }

    public string? StallHereProblem()
    {
        if (Networked)
        {
            if (F.NetMember == null) return "Join or register a dairy first.";
            if (!F.NetMember.IsOwner) return "Only the dairy's owner sets up stalls.";
        }
        else if (F.Dairy == null) return "Register your dairy first.";
        if (!AtHome) return "Stalls go inside your dairy. " + Where.Why;
        if (!Where.Seated) return "Sit on the furniture you want to use as a stall.";
        if (Where.AtStall != null) return $"That's already {Where.AtStall.Name}.";
        if (Networked)
        {
            if (Stalls.Count >= MaxStalls) return $"A dairy can have up to {MaxStalls} stalls.";
            var price = Net.Progress?.NextStallPrice ?? 0;
            if (SpareStalls == 0 && price > (Net.Progress?.Fund ?? 0)) return $"The next stall costs {price} coins from the dairy fund.";
        }
        else if (Stalls.Count >= MaxStalls) return $"You have {MaxStalls} stall(s). Buy a Stall kit for more.";
        return null;
    }

    /// <summary>Stalls the owner took down and kept (networked): the next ones placed go up free, at their tier.</summary>
    public int SpareStalls => Net.Progress?.StallSpares.Sum(x => x.N) ?? 0;

    /// <summary>"1 Comfort, 2 Basic": the spare stalls by tier, best first.</summary>
    public string SpareStallsText => string.Join(", ", (Net.Progress?.StallSpares ?? new()).Where(x => x.N > 0)
        .Select(x => $"{x.N} {Catalog.StallTierNames[Math.Clamp(x.Tier, 1, 4)]}"));

    public bool AddStallHere()
    {
        var p = StallHereProblem();
        if (p != null) return Fail(p);
        var me = Plugin.ObjectTable.LocalPlayer!;
        if (Networked)
        {
            var name = $"Stall {Stalls.Count + 1}";
            Net.AddStall(name, me.Position.X, me.Position.Y, me.Position.Z, MaxStalls, r => Say(r.Free
                ? $"{name} is set up here, free: one you'd taken down, still {Catalog.StallTierNames[Math.Clamp(r.Tier, 1, 4)]}."
                : $"{name} is set up here for everyone in your dairy.", 1), e => Fail(e));
            return true;
        }

        var stall = new Stall { Name = $"Stall {F.Stalls!.Count + 1}", X = me.Position.X, Y = me.Position.Y, Z = me.Position.Z };
        F.Stalls.Add(stall);
        Say($"{stall.Name} is set up here.", 1);
        plugin.SaveConfig();
        return true;
    }

    /// <summary>Null when you can move this stall to the seat you're sitting on (it keeps its tier).</summary>
    public string? MoveStallProblem(Stall s)
    {
        if (Blocked() != null) return Blocked();
        if (Networked && !IsOwner) return "Only the dairy's owner moves stalls.";
        if (!AtHome) return "Stalls go inside your dairy. " + Where.Why;
        if (!Where.Seated) return "Sit on the seat you want this stall to move to.";
        if (Where.AtStall == s) return "It's already here.";
        if (Where.AtStall != null) return $"That seat is already {Where.AtStall.Name}.";
        return null;
    }

    public void MoveStall(Stall s)
    {
        var p = MoveStallProblem(s);
        if (p != null)
        {
            Fail(p);
            return;
        }

        var me = Plugin.ObjectTable.LocalPlayer!;
        var pos = me.Position;
        if (Active?.Stall == s) Stop("Stall moved.");
        if (Networked)
        {
            Net.MoveStall(s.Id, pos.X, pos.Y, pos.Z, () => Say($"{s.Name} moved here (still a {Catalog.StallTierNames[s.Tier].ToLowerInvariant()}).", 1), e => Fail(e));
            return;
        }

        s.X = pos.X;
        s.Y = pos.Y;
        s.Z = pos.Z;
        Say($"{s.Name} moved here.", 1);
        plugin.SaveConfig();
    }

    /// <summary>Is this stall inside the dairy's area? (After moving the dairy, stalls left outside stop working until moved.)</summary>
    /// <summary>The stalls in the place you're standing in (the public area or the private place), for drawing them.</summary>
    /// <remarks>
    /// Stalls only know their position, not their zone, so a stall counts as "here" when it's inside the box of the place
    /// you're in and close to you (an interior is small; the public area is at most 80 y across).
    /// </remarks>
    public IEnumerable<Stall> StallsHere()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return Enumerable.Empty<Stall>();
        var pos = me.Position;
        static Vector3 P(Stall s) => new(s.X, s.Y, s.Z);
        bool Near(Stall s, float range) => Vector3.Distance(P(s), pos) <= range;
        // A guest at someone else's public dairy: its stalls
        if (Where.Guest) return GuestStalls.Where(s => Near(s, 120));
        if (!AtHome) return Enumerable.Empty<Stall>();
        var m = F.NetMember;
        if (!Networked || m == null) return Stalls.Where(s => Near(s, 120));
        if (InPrivatePlace && m.PrivateArea is { } priv) return Stalls.Where(s => priv.Contains(P(s)) && Near(s, 60));
        return Stalls.Where(s => (m.Area?.Contains(P(s)) ?? true) && Near(s, 120));
    }

    public bool StallInArea(Stall s)
    {
        var p = new Vector3(s.X, s.Y, s.Z);
        if (F.NetMember?.PrivateArea is { } priv && priv.Contains(p)) return true;
        return F.NetMember?.Area is not { } a || a.Contains(p);
    }

    public void RemoveStall(Stall s)
    {
        if (Active?.Stall == s) Stop("Stall removed.");
        if (Networked)
        {
            if (!IsOwner)
            {
                Fail("Only the dairy's owner can remove stalls.");
                return;
            }

            Net.RemoveStall(s.Id, e => Fail(e));
            return;
        }

        F.Stalls!.Remove(s);
        plugin.SaveConfig();
    }

    // =================================================================
    // Shop
    // =================================================================

    public string? BuyFeedProblem(FeedItem item, int qty)
    {
        if (Blocked() != null) return Blocked();
        if (!FeedForYou(item)) return item.Role == "bull" ? "For bulls." : item.Role == "farmer" ? "For farmers." : "For cows who are also bulls.";
        if (item.Id == "hay" && InNetDairy && FarmerLevel < 6) return "Farmers mill wheat grain into flour from farmer level 6.";
        if (item.Id != "hay" && FeedUnlockLevel(item) < item.Unlock) return $"Unlocks at {(item.Role == "bull" ? "bull " : item.Role == "both" ? "cow and bull " : item.Role == "farmer" ? "farmer " : "")}level {item.Unlock}.";
        if (F.Coins < item.Price * qty) return "Not enough coins.";
        return null;
    }

    /// <summary>
    /// Why eating this would do nothing (greyed out), or null. A bonus never goes on top of the same bonus: every bar it
    /// gives is already going with at least as big a bonus. On the network, a treat you buy is its own milk bonus
    /// instead, and the same rule holds for that: only a bigger treat takes over. Bigger always takes over, with a fresh
    /// 20 minutes (10 or 20 for a treat).
    /// </summary>
    public string? NeedsFullFor(FeedItem item)
    {
        if (InNetDairy && !Catalog.IsBinFeed(item.Id) && (item.Baked || item.Water > 0 || item.Happy > 0))
        {
            var pct = Catalog.TreatPctOf(item);
            return TreatLeft > TimeSpan.Zero && pct <= Cow.TreatPct + 0.0001f && item.Quality <= 0 && item.XpBoostMinutes <= 0 && item.RestoreBreeds <= 0
                ? $"Your treat bonus (+{Cow.TreatPct * 100:0}%, {Wait(TreatLeft)} left) is going. Only a bigger treat takes over."
                : null;
        }

        var fills = FillsOf(item);
        if (fills.Count == 0 || fills.Any(f => CanTakeBonus(f.Bar, f.Gives))) return null;
        return fills.Count == 1 ? FullText(fills[0].Bar, fills[0].V)
            : $"Your {string.Join(" and ", fills.Select(f => f.Bar))} bonuses are going. Only bigger ones can take over.";
    }

    private List<(string Bar, float V, float Has, float Gives)> FillsOf(FeedItem item)
    {
        var fills = new List<(string, float, float, float)>();
        if (item.Fed > 0) fills.Add(("Fed", Cow.Hunger, Cow.Hunger > 0 ? Cow.FedBonus : 0, item.Fed));
        if (item.Water > 0) fills.Add(("Watered", Cow.Thirst, Cow.Thirst > 0 ? Cow.WaterBonus : 0, item.Water));
        if (item.Happy > 0) fills.Add(("Happy", Cow.Mood, Cow.Mood > 0 ? Cow.HappyBonus : 0, item.Happy));
        return fills;
    }

    /// <summary>(No longer used: a bigger bonus simply takes over with a fresh 20 minutes.)</summary>
    public string? UpgradeOnly(FeedItem item) => null;

    /// <summary>Bull foods are for bulls; cow-and-bull foods for those who are both.</summary>
    public bool FeedForYou(FeedItem item) =>
        Catalog.IsBinFeed(item.Id) && InNetDairy ? item.Id == "hay" && CanCarry   // feed is for the dairy's bin; farmers buy wheat to mill
        : item.Role == "farmer" ? CanCarry
        : item.Role == "lab" ? false   // lab finds live in the dairy's feed bin
        : Producer && item.Role switch { "bull" => IsBull, "both" => IsCow && IsBull, _ => true };

    /// <summary>The level a food unlocks by: bull level, the lower of cow and bull level, or your shop level.</summary>
    public int FeedUnlockLevel(FeedItem item) => Catalog.IsBinFeed(item.Id) && InNetDairy ? 99
        : item.Role switch { "bull" => BullLevel, "both" => Math.Min(Level, BullLevel), "farmer" => FarmerLevel, _ => ShopLevel };

    /// <summary>In the Shop and Care for you: yours to buy, and unlocked.</summary>
    public bool FeedUnlocked(FeedItem item) => FeedForYou(item) && FeedUnlockLevel(item) >= item.Unlock;

    /// <summary>Bull's salt lick and the bonbon: more cow and bull xp for a while.</summary>
    private int Boosted(int xp) => F.XpBoostUntilUtc > DateTime.UtcNow && xp > 0 ? (int)Math.Round(xp * (1f + F.XpBoost)) : xp;

    public bool BuyFeed(FeedItem item, int qty)
    {
        var p = BuyFeedProblem(item, qty);
        if (p != null) return Fail(p);
        F.Coins -= item.Price * qty;
        F.Pantry[item.Id] = Count(item.Id) + qty;
        Say($"Bought {qty} x {item.Name}.", 0);
        plugin.SaveConfig();
        return true;
    }

    /// <summary>What the shop gives back for one: half price, rounded down, at least 1.</summary>
    public static int SellBackPrice(FeedItem item) => Math.Max(1, item.Price / 2);

    public bool SellFeed(FeedItem item, int qty)
    {
        if (Blocked() != null) return Fail(Blocked()!);
        qty = Math.Min(qty, Count(item.Id));
        if (qty <= 0) return Fail($"You don't have any {item.Name}.");
        F.Pantry[item.Id] = Count(item.Id) - qty;
        var coins = SellBackPrice(item) * qty;
        F.Coins += coins;   // not counted as earnings
        Say($"Sold {qty} x {item.Name} back for {coins} coins.", 0);
        plugin.SaveConfig();
        return true;
    }

    public void SetFeedHidden(FeedItem item, bool hidden)
    {
        F.HiddenFeed!.Remove(item.Id);
        if (hidden) F.HiddenFeed.Add(item.Id);
        plugin.SaveConfig();
    }

    public string? UpgradeProblem(Upgrade u)
    {
        if (Blocked() != null) return Blocked();
        var have = Owned(u.Id);
        if (have >= u.MaxLevel) return "Owned.";
        if (u.LevelReward) return have >= u.MaxLevel ? "Owned." : $"Yours free at {(u.Bull ? "bull " : "")}level {u.Unlocks[have]}.";
        if (u.Farmer && !CanCarry) return "For farmers and dairy owners.";
        if (u.Bull && !IsBull) return "For bulls.";
        if (u.Cow && !IsCow) return "For cows.";
        var lvl = UnlockLevel(u);
        if (lvl < u.Unlocks[have]) return $"Unlocks at {(u.Farmer ? "farmer " : u.Bull ? "bull " : "")}level {u.Unlocks[have]}.";
        if (F.Coins < u.Prices[have]) return "Not enough coins.";
        return null;
    }

    /// <summary>The level an upgrade unlocks by: farmer level, bull level, or your shop level.</summary>
    public int UnlockLevel(Upgrade u) => u.Farmer ? FarmerLevel : u.Bull ? BullLevel : ShopLevel;

    public bool BuyUpgrade(Upgrade u)
    {
        var p = UpgradeProblem(u);
        if (p != null) return Fail(p);
        var have = Owned(u.Id);
        F.Coins -= u.Prices[have];
        F.Upgrades[u.Id] = have + 1;
        Say($"Bought {u.Name}{(u.MaxLevel > 1 ? $" {have + 1}" : "")}.", 1);
        plugin.SaveConfig();
        return true;
    }

    public string? StallUpgradeProblem(Stall s)
    {
        if (Blocked() != null) return Blocked();
        if (Networked && !IsOwner) return "Only the dairy's owner upgrades stalls.";
        if (s.Tier >= 4) return "Fully upgraded.";
        var next = s.Tier + 1;
        if (Networked)
        {
            var p = Net.Progress;
            if (p == null) return "Loading your dairy...";
            if (next > p.MaxTier) return $"Your dairy needs level {(next >= 4 ? 12 : 5)} for this.";
            if (p.Fund < p.TierPrice(next)) return $"Needs {p.TierPrice(next)} coins in the dairy fund.";
            return null;
        }

        if (Level < Catalog.StallTierUnlock[next]) return $"Unlocks at level {Catalog.StallTierUnlock[next]}.";
        if (F.Coins < Catalog.StallTierPrice[next]) return "Not enough coins.";
        return null;
    }

    public bool UpgradeStall(Stall s)
    {
        var p = StallUpgradeProblem(s);
        if (p != null) return Fail(p);
        var next = s.Tier + 1;
        var price = Catalog.StallTierPrice[next];
        if (Networked)
        {
            // Paid from the dairy fund on the server
            Net.UpgradeStall(s.Id, next, () =>
            {
                F.Stats.BestStallTier = Math.Max(F.Stats.BestStallTier, next);
                Say($"{s.Name} is now a {Catalog.StallTierNames[next].ToLowerInvariant()} (paid from the dairy fund).", 1);
                plugin.SaveConfig();
            }, e => Fail(e));
            return true;
        }

        s.Tier = next;
        F.Stats.BestStallTier = Math.Max(F.Stats.BestStallTier, next);
        F.Coins -= price;
        Say($"{s.Name} is now a {Catalog.StallTierNames[s.Tier].ToLowerInvariant()}.", 1);
        plugin.SaveConfig();
        return true;
    }

    // =================================================================
    // Creamery
    // =================================================================

    public int BottlePrice(int grade) => (int)Math.Round(Catalog.BottleOz * Grades.All[grade].Price * PriceBonus);
    public int Bottles(int grade) => (int)(F.Tank![grade] / Catalog.BottleOz);

    public bool SellBottles(int grade, int count)
    {
        if (Blocked() != null) return Fail(Blocked()!);
        count = Math.Min(count, Bottles(grade));
        if (count <= 0) return Fail($"You need at least a cup ({Units.Oz(8)}) to sell.");
        F.Tank![grade] -= count * Catalog.BottleOz;
        var coins = BottlePrice(grade) * count;
        Earn(coins);
        F.Stats.BottlesSold += count;
        Say($"Sold {count} cup{(count == 1 ? "" : "s")} of Grade {Grades.Name(grade)} for {coins} coins.", 1);
        plugin.SaveConfig();
        return true;
    }

    public float OzAtOrAbove(int grade) => Carried;   // milk has no grade any more: any milk fills anything

    // ----- Making things: farmers turn milk from their jugs into ingredients (butter for now) -----

    public string? MakeProblem(Catalog.Recipe r, int count = 1)
    {
        var b = Blocked();
        if (b != null) return b;
        if (!CanCarry) return "Only farmers bake.";
        if (F.Bake != null) return "You're already baking something. Wait for it or cancel it.";
        if (!AtHome) return "Go to your dairy to use its kitchen.";
        if (FarmerLevel < r.FarmerLevel && !Catalog.IsLabTreat(r.Id)) return $"Unlocks at farmer level {r.FarmerLevel} (you're {FarmerLevel}).";
        if (Catalog.IsLabTreat(r.Id) && !LabFound(r.Id)) return "Your dairy hasn't discovered this in the Experimental lab yet.";
        if (count < 1) return "Pick how many to make.";
        if (r.ToShelf && (!Networked || F.NetMember == null)) return "Baking for the shelf needs your dairy on the network.";
        foreach (var (id, per) in r.Needs())
            if (IngredientCount(id) < per * count)
                return Catalog.IngredientById(id) != null
                    ? $"You need {per * count} {Catalog.MadeName(id).ToLowerInvariant()} (the dairy pantry has {IngredientCount(id)})."
                    : $"You need {per * count} {Catalog.MadeName(id).ToLowerInvariant()} (you have {Count(id)}). Buy more in the Shop.";
        if (r.MilkOz > 0 && OzAtOrAbove(r.MinGrade) < r.MilkOz * count)
            return $"You need {Units.Oz(r.MilkOz * count)} of milk in your jugs. Fill them from the dairy tank at the top of the Kitchen.";
        return null;
    }

    // ----- The dairy shelf: members buy what the farmers baked -----

    public string? BuyShelfProblem(ShelfItem s)
    {
        var b = Blocked();
        if (b != null) return b;
        if (s.Qty <= 0) return "Sold out. Ask a farmer to bake more.";
        if (!AtHome) return "Go to your dairy to buy from its shelf.";
        if (F.Coins < s.Price) return $"You need {s.Price} coins.";
        return null;
    }

    private bool buyingShelf;

    public void BuyFromShelf(ShelfItem s)
    {
        var p = BuyShelfProblem(s);
        if (p != null)
        {
            Fail(p);
            return;
        }

        if (buyingShelf) return;
        buyingShelf = true;
        Net.BuyShelf(s.Item, r =>
        {
            buyingShelf = false;
            F.Coins -= r.Price;
            F.Pantry[s.Item] = Count(s.Item) + 1;
            Say($"Bought {Catalog.MadeName(s.Item).ToLowerInvariant()} for {r.Price} coins{(r.Baker.Length > 0 ? $" (baked by {r.Baker})" : "")}.", 0);
            plugin.SaveConfig();
        }, e =>
        {
            buyingShelf = false;
            Fail(e);
        });
    }

    public void SetShelfPrice(ShelfItem s, int price)
    {
        if (F.NetMember?.IsOwner != true) return;
        Net.SetShelfPrice(s.Item, Math.Clamp(price, s.Min, s.Max), () => Say($"{s.Name} now cost {Math.Clamp(price, s.Min, s.Max)} coins on the shelf.", 0), e => Fail(e));
    }

    /// <summary>How many of this you could make with the milk in your jugs.</summary>
    public int MaxMake(Catalog.Recipe r) =>
        r.Needs().Aggregate(r.MilkOz > 0 ? (int)(OzAtOrAbove(r.MinGrade) / r.MilkOz) : 999, (m, n) => Math.Min(m, IngredientCount(n.Id) / n.Count));

    /// <summary>
    /// Ingredients set aside for the bake you're running: taken from the dairy pantry when it started (so no other
    /// farmer can use them) and used up batch by batch.
    /// </summary>
    public int Reserved(string id)
    {
        if (F.Bake is not { } j || Catalog.RecipeById(j.Recipe) is not { } r) return 0;
        var per = r.Needs().Where(n => n.Id == id).Sum(n => n.Count);
        return Math.Min(Count(id), per * Math.Max(0, j.Count - j.Done));
    }

    /// <summary>Ingredients you can bake with: any of your own (from before they were shared) plus the dairy pantry.</summary>
    public int IngredientCount(string id) => Count(id) + (Networked && F.NetMember != null ? Net.DairyPantry.GetValueOrDefault(id) : 0);

    private bool takingIngredients;

    public bool StartBake(Catalog.Recipe r, int count)
    {
        var p = MakeProblem(r, count);
        if (p != null) return Fail(p);
        if (takingIngredients) return false;

        // Ingredients come from your own stock first, then the dairy pantry (taken now, so nobody else uses them meanwhile)
        var borrow = r.Needs().Select(n => (n.Id, Qty: Math.Max(0, n.Count * count - Count(n.Id)))).Where(b => b.Qty > 0).ToList();
        if (borrow.Count > 0)
        {
            takingIngredients = true;
            var got = new Dictionary<string, int>();
            void Next(int i)
            {
                if (i >= borrow.Count)
                {
                    takingIngredients = false;
                    BeginBake(r, count, got);
                    return;
                }

                var (id, qty) = borrow[i];
                Net.PantryTake(id, qty, () =>
                {
                    F.Pantry[id] = Count(id) + qty;
                    got[id] = qty;
                    Next(i + 1);
                }, e =>
                {
                    takingIngredients = false;
                    // Usually another farmer took them a moment ago: show the pantry as it is now
                    Net.RefreshPantry(true);
                    if (e.StartsWith("The dairy pantry doesn't have")) e += " Another farmer may have just used them.";
                    // Put back anything already taken for this bake
                    foreach (var (bid, bq) in got)
                    {
                        F.Pantry[bid] = Count(bid) - bq;
                        Net.PantryAdd(bid, bq, () => { }, _ => F.Pantry[bid] = Count(bid) + bq);
                    }

                    Fail(e);
                });
            }

            Next(0);
            return true;
        }

        BeginBake(r, count, new Dictionary<string, int>());
        return true;
    }

    private void BeginBake(Catalog.Recipe r, int count, Dictionary<string, int> borrowed)
    {
        F.Bake = new BakeJob { Recipe = r.Id, Count = count, BorrowedBy = borrowed };
        Touch();
        Say($"{r.Name}: {count} batch{(count == 1 ? "" : "es")}, about {Wait(TimeSpan.FromSeconds(Catalog.TotalSeconds(r, count) * BakeFactor))}. Stay in the dairy while it works.", 0);
        plugin.SaveConfig();
    }

    /// <summary>When a bake ends early, ingredients borrowed from the dairy pantry that weren't used go back to it.</summary>
    private void ReturnBorrowed(BakeJob j)
    {
        var r = Catalog.RecipeById(j.Recipe);
        if (r == null) return;
        var borrowed = new Dictionary<string, int>(j.BorrowedBy ?? new());
        if (j.Borrowed > 0 && r.UsesCount > 0 && !borrowed.ContainsKey(r.Uses)) borrowed[r.Uses] = j.Borrowed;   // a bake started on an older build
        foreach (var (id, per) in r.Needs())
        {
            if (!borrowed.TryGetValue(id, out var took) || took <= 0) continue;
            var left = Math.Min(Count(id), Math.Max(0, took - j.Done * per));
            if (left <= 0) continue;
            F.Pantry[id] = Count(id) - left;
            var item = id;
            Net.PantryAdd(item, left, () => { }, _ =>
            {
                F.Pantry[item] = Count(item) + left;   // couldn't put them back: keep them so nothing's lost
                plugin.SaveConfig();
            });
        }
    }

    /// <summary>Ingredients made before they were shared go to the dairy pantry (once, when you're a farmer of a dairy).</summary>
    private bool sharedOldIngredients;

    private void ShareOldIngredients()
    {
        if (sharedOldIngredients || !Networked || F.NetMember == null || !CanCarry || F.Bake != null) return;
        sharedOldIngredients = true;
        foreach (var ing in Catalog.Ingredients)
        {
            var n = Math.Min(50, Count(ing.Id));
            if (n <= 0) continue;
            var id = ing.Id;
            F.Pantry[id] = Count(id) - n;
            Net.PantryAdd(id, n, () => Say($"Your {n} {ing.Name.ToLowerInvariant()} went into the dairy pantry for every farmer to use.", 0), _ =>
            {
                F.Pantry[id] = Count(id) + n;
                plugin.SaveConfig();
            });
        }
    }

    public void CancelBake()
    {
        var j = F.Bake;
        if (j == null) return;
        F.Bake = null;
        ReturnBorrowed(j);
        Say(j.Done > 0 ? $"Stopped baking. You kept the {j.Done} you finished." : "Stopped baking.", 0);
        plugin.SaveConfig();
    }

    /// <summary>The job in progress: its recipe, how far into the current one (0-1), and time left for the whole batch.</summary>
    public (Catalog.Recipe Recipe, float Current, TimeSpan Left)? Baking
    {
        get
        {
            if (F.Bake is not { } j || Catalog.RecipeById(j.Recipe) is not { } r) return null;
            var cur = Catalog.BatchSeconds(r, j.Done) * BakeFactor;
            var left = Catalog.TotalSeconds(r, j.Count, j.Done) * BakeFactor - j.Elapsed;
            return (r, Math.Clamp(j.Elapsed / cur, 0f, 1f), TimeSpan.FromSeconds(Math.Max(0, left)));
        }
    }

    /// <summary>Baking only moves along while you're in the dairy (it waits while you're away or logged out).</summary>
    private void TickBake(float dt)
    {
        if (CanCarry && Networked && F.NetMember != null)
        {
            ShareOldIngredients();
            if (AtHome) Net.RefreshPantry();
        }

        if (F.Bake is not { } j) return;
        var r = Catalog.RecipeById(j.Recipe);
        if (r == null || j.Done >= j.Count)
        {
            F.Bake = null;
            return;
        }

        if (!AtHome || Blocked() != null) return;
        j.Elapsed += dt;
        if (j.Elapsed < Catalog.BatchSeconds(r, j.Done) * BakeFactor) return;

        // One finished: the milk comes out of your jugs now (lowest grade that qualifies first), and any ingredient
        var short_ = r.Needs().FirstOrDefault(n => Count(n.Id) < n.Count).Id;
        if (OzAtOrAbove(r.MinGrade) < r.MilkOz || short_ != null)
        {
            F.Bake = null;
            ReturnBorrowed(j);
            Fail($"Ran out of {(OzAtOrAbove(r.MinGrade) < r.MilkOz ? "milk" : Catalog.MadeName(short_!).ToLowerInvariant())}: you made {j.Done} of {j.Count}.");
            plugin.SaveConfig();
            return;
        }

        foreach (var (id, per) in r.Needs()) F.Pantry[id] = Count(id) - per;

        var left = (float)r.MilkOz;
        for (var g = 0; g < Grades.Count && left > 0; g++)
        {
            var take = Math.Min(left, F.Tank![g]);
            F.Tank[g] -= take;
            left -= take;
        }

        if (Networked && r.MilkOz > 0) Net.UseCarried(r.MilkOz);
        if (r.ToShelf)
        {
            // Onto the dairy shelf; if the server says no, they come to your pantry instead so nothing's lost
            var made = r.Makes;
            var amount = r.Amount;
            Net.StockShelf(made, amount, () => { }, e =>
            {
                F.Pantry[made] = Count(made) + amount;
                Fail($"Couldn't put them on the shelf ({e}), so they're in your pantry.");
                plugin.SaveConfig();
            });
        }
        else if (Networked && F.NetMember != null && Catalog.Ingredients.Any(i => i.Id == r.Makes))
        {
            // Ingredients go to the dairy pantry, shared by every farmer; if the server says no, they stay with you
            var made = r.Makes;
            var amount = r.Amount;
            Net.PantryAdd(made, amount, () => { }, e =>
            {
                F.Pantry[made] = Count(made) + amount;
                plugin.SaveConfig();
            });
        }
        else F.Pantry[r.Makes] = Count(r.Makes) + r.Amount;
        AddFarmerXp(r.Xp);
        j.Done++;
        j.Elapsed = 0;
        var name = Catalog.MadeName(r.Makes).ToLowerInvariant();
        if (j.Done >= j.Count)
        {
            F.Bake = null;
            Say($"Done: {j.Count * r.Amount} {name} {(r.ToShelf ? "on the dairy shelf" : Networked && F.NetMember != null ? "in the dairy pantry" : "in your pantry")}. +{j.Count * r.Xp} farmer xp", 1);
        }

        plugin.SaveConfig();
    }

    /// <summary>Creamery customer orders are gone (0.9.99): farmers deliver to other dairies instead. Old ones are cleared.</summary>
    private void RefillOrders()
    {
        if (F.Orders!.Count > 0) F.Orders.Clear();
    }

    /// <summary>Delivering is farmer work, so the daily delivery cap grows with your farmer level (the owner's with their best level).</summary>
    private int DeliveryLevel => IsFarmer ? FarmerLevel : Math.Max(Level, FarmerLevel);

    /// <summary>How much milk you can deliver to other dairies a day (buy orders and drop-offs together). Matches the server.</summary>
    public int DeliverCap => Catalog.DeliverOzBase + Catalog.DeliverOzPerLevel * (Math.Clamp(DeliveryLevel, 1, 100) - 1);
    public float DeliverLeft => Math.Max(0, DeliverCap - F.DayToOthersOz);

    // =================================================================
    // Network: members, invites, buy orders, deliveries
    // =================================================================

    // ----- Dairy levels: members earn XP together; the shared fund pays for stalls -----

    private float pendingDairyXp;
    private readonly float[] pendingPump = new float[5];

    /// <summary>Milk pumped at the dairy's stalls since the last heartbeat, by grade, for the dairy's tank (a copy; yours is kept).</summary>
    public float[]? TakePumped()
    {
        if (pendingPump.All(v => v <= 0)) return null;
        // The server takes at most PumpPerBeat oz a heartbeat and drops anything over it, so a big milking (a hand
        // milking can be 700 oz) goes in over several heartbeats instead of being cut to 120
        var room = PumpPerBeat;
        var r = new float[pendingPump.Length];
        for (var i = 0; i < pendingPump.Length && room > 0; i++)
        {
            var take = (float)Math.Floor(Math.Min(pendingPump[i], room) * 100) / 100;
            r[i] = take;
            pendingPump[i] = Math.Max(0, pendingPump[i] - take);
            room -= take;
        }

        if (pendingPump.All(v => v < 0.01f)) Array.Clear(pendingPump);
        return r.All(v => v <= 0) ? null : r;
    }

    /// <summary>A heartbeat that failed: what it was carrying goes with the next one.</summary>
    public void GiveBack(int dairyXp, float[]? pumped, float seed)
    {
        pendingDairyXp += dairyXp;
        if (pumped != null)
            for (var i = 0; i < Math.Min(pumped.Length, pendingPump.Length); i++) pendingPump[i] += pumped[i];
        GiveBackSeed(seed);
    }

    /// <summary>The most oz one heartbeat can add to the dairy tank (the server's PUMP_PER_BEAT).</summary>
    private const float PumpPerBeat = 120f;

    /// <summary>The most oz of seed one heartbeat can add to the seed tank (the server's SEED_PER_BEAT).</summary>
    internal const float SeedPumpPerBeat = 24f;

    public int DairyLevel => Net.Progress?.Level ?? F.NetMember?.Level ?? 1;

    /// <summary>XP for your dairy from what you do inside it (the server checks you're there and caps it per day).</summary>
    private void EarnDairyXp(float amount)
    {
        if (Networked && F.NetMember != null && Where.InDairy && Wake == Wakefulness.Awake) pendingDairyXp += amount;
    }

    /// <summary>Hands the next heartbeat what's built up (whole points, at most 60).</summary>
    public int TakeDairyXp()
    {
        var n = (int)Math.Min(60, Math.Floor(pendingDairyXp));
        pendingDairyXp = Math.Max(0, pendingDairyXp - n);
        if (pendingDairyXp > 600) pendingDairyXp = 600;
        return n;
    }

    public string? DonateProblem(int coins)
    {
        if (!Networked || F.NetMember == null) return "Join a dairy first.";
        if (coins < 1) return "Donate at least 1 coin.";
        if (coins > F.Coins) return "You don't have that many coins.";
        return null;
    }

    public void Donate(int coins)
    {
        var p = DonateProblem(coins);
        if (p != null)
        {
            Fail(p);
            return;
        }

        F.Coins -= coins;
        plugin.SaveConfig();
        Net.Donate(coins, fund => Say($"You put {coins} coins into {DairyName}'s fund ({fund:N0} now).", 1), e =>
        {
            F.Coins += coins;
            plugin.SaveConfig();
            Fail(e);
        });
    }

    /// <summary>Roles you can invite: owners invite farmers, cows and bulls; farmers invite cows and bulls.</summary>
    public string[] InvitableRoles => !CanInvite ? Array.Empty<string>() : new[] { "cow", "bull", "farmer" };

    public void InvitePlayer(string name, uint world, string role)
    {
        if (!InvitableRoles.Contains(role))
        {
            Fail(F.NetMember?.IsOwner == true ? "You can't invite that role." : "Only owners and farmers can invite, and only owners can invite farmers.");
            return;
        }

        Net.Invite(name, world, role, () => Say($"Invited {name} to {DairyName} as a {role}. They'll see it next time their plugin checks in.", 1), e => Fail(e));
    }

    public MemberInfo? MemberNamed(string name, string world) =>
        Net.Mine?.Members.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (world.Length == 0 || m.World.Equals(world, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Owners can remove anyone but themselves; farmers can remove cows and bulls.</summary>
    public bool CanRemove(MemberInfo m)
    {
        var me = F.NetMember;
        if (me == null || m.IsOwner || m.Id == Net.Mine?.You?.Id) return false;
        return me.IsOwner || (IsFarmer && !m.Has("farmer"));
    }

    public void RemoveMember(MemberInfo m)
    {
        if (!CanRemove(m))
        {
            Fail("You can't remove them.");
            return;
        }

        Net.RemoveMember(m.Id, e => Fail(e));
        Say($"{m.Name} was removed from {DairyName}.", 0);
    }

    // ----- Roles: several at once. Anyone adds cow or bull to themselves; farmer is given by a farmer or the owner;
    //       only the owner takes roles away. -----

    public string? AddRoleProblem(MemberInfo? m, string role)
    {
        var me = F.NetMember;
        if (!Networked || me == null) return "Join a dairy first.";
        var self = m == null || m.Id == Net.Mine?.You?.Id;
        var has = self ? MyRoles.Contains(role) : m!.Has(role);
        if (has) return null;
        if (me.IsOwner) return null;
        if (role == "farmer") return self ? "Farmer is given by a farmer or the owner." : IsFarmer ? null : "Only farmers and the owner give the farmer role.";
        return self || IsFarmer ? null : "Only the owner and farmers give others a role.";
    }

    public void AddRole(MemberInfo? m, string role)
    {
        var p = AddRoleProblem(m, role);
        if (p != null)
        {
            Fail(p);
            return;
        }

        var id = m?.Id ?? Net.Mine?.You?.Id;
        if (id == null) return;
        Net.ChangeRole(id, role, null, r => Say(r.Asked ? $"You asked {m?.Name} to be a farmer. They're one once they accept." :
            m == null ? $"You're now a {Roles.Text(r.Roles)}." : $"{m.Name} is now a {Roles.Text(r.Roles)}.", 1), e => Fail(e));
    }

    public void RemoveRole(MemberInfo? m, string role)
    {
        var mine = m == null;
        if (!mine && role is "cow" or "bull")
        {
            Fail($"{Roles.Title(role)} is theirs in every dairy; only they can drop it. You can remove them from your dairy instead.");
            return;
        }

        if (F.NetMember?.IsOwner != true && !mine)
        {
            Fail("Only the owner can take a role away.");
            return;
        }

        var id = m?.Id ?? Net.Mine?.You?.Id;
        if (id == null) return;
        Net.ChangeRole(id, null, role, r => Say(m == null ? $"Your roles: {Roles.Text(r.Roles)}." : $"{m.Name}: {Roles.Text(r.Roles)}.", 1), e => Fail(e));
    }

    public void AcceptInvite(InviteInfo inv)
    {
        if (Blocked() is { } why)
        {
            Say(why, 2);
            return;
        }

        Net.Accept(inv, r => Say(r.Left != null ? $"You left {r.Left} and joined {r.Dairy} as a {r.Role}." : $"You joined {r.Dairy} as a {r.Role}. Your other dairies are kept; switch between them on the Dairy tab.", 1), e => Fail(e));
    }

    public void DeclineInvite(InviteInfo inv) => Net.Decline(inv, e => Fail(e));

    /// <summary>Every dairy you belong to (you can be in several, and own one).</summary>
    public List<MyDairyEntry> MyDairies => Net.Last?.Dairies ?? new List<MyDairyEntry>();

    /// <summary>The dairy you own, if any (whichever you're playing in now).</summary>
    public MyDairyEntry? OwnedDairy => MyDairies.FirstOrDefault(d => d.IsOwner) ??
                                       (F.NetMember is { IsOwner: true } m ? new MyDairyEntry { Id = m.DairyId, Name = m.Dairy, IsOwner = true } : null);

    /// <summary>Play in another of your dairies (walking into one of them switches too).</summary>
    public void SwitchDairy(MyDairyEntry d)
    {
        Stop();
        Net.SwitchDairy(d.Id, name => Say($"Switching to {name}...", 0), e => Fail(e));
    }

    public void LeaveDairy()
    {
        Stop();
        var name = F.NetMember?.Dairy ?? "the dairy";
        Net.Leave(() => Say($"You left {name}.", 0), e => Fail(e));
    }

    public void CloseDairy()
    {
        Stop();
        Net.CloseDairy(() => Say("Your dairy is closed. Its members were told.", 0), e => Fail(e));
    }

    // ----- Owner buy orders: you put up coins, other players' cows deliver milk in person -----

    public const int MaxOrderOz = 400;   // the biggest farmer tank: a farmer delivers an order in one go

    /// <summary>Fair coins for an order: a bit over what the creamery pays, so it's worth the trip.</summary>
    public static int SuggestedOrderCoins(int oz, int grade) => (int)Math.Round(oz * Grades.All[grade].Price * 1.5f);

    public string? PostOrderProblem(int oz, int grade, int coins)
    {
        if (!Networked || F.NetMember?.IsOwner != true) return "Only a dairy owner can post buy orders.";
        if (oz < 1 || oz > MaxOrderOz) return $"Ask for 1 to {Units.Oz(MaxOrderOz)}.";
        if (coins < oz) return "Offer at least 1 coin per oz.";
        if (coins > oz * 40) return "That's more than 40 coins per oz.";
        if (F.Coins < coins) return $"You need {coins} coins.";
        return null;
    }

    public void PostBuyOrder(int oz, int grade, int coins)
    {
        var p = PostOrderProblem(oz, grade, coins);
        if (p != null)
        {
            Fail(p);
            return;
        }

        // The coins are held by the network until the order is filled or cancelled (then they come back in your inbox)
        F.Coins -= coins;
        plugin.SaveConfig();
        Net.PostOrder(oz, grade, coins, () => Say($"Posted: {Units.Oz(oz)} of milk for {coins} coins.", 1), e =>
        {
            F.Coins += coins;
            plugin.SaveConfig();
            Fail(e);
        });
    }

    public void CancelBuyOrder(BuyOrder o) => Net.CancelOrder(o.Id, e => Fail(e));

    /// <summary>The dairy you're standing in if it's someone else's on the network.</summary>
    public HereInfo? VisitingDairy => Networked && Net.Last?.Here is { Mine: false } h && h.Id != F.NetMember?.DairyId ? h : null;

    public string? DeliverProblem(BuyOrder o)
    {
        if (Blocked() != null) return Blocked();
        if (!CanCarry) return "Only farmers and owners deliver milk.";
        if (RuleMilkTo("orders") is { } rule) return rule;
        // From inside your own dairy, or in person at the buyer's public area (which pays a bonus)
        if (VisitingDairy?.Id != o.DairyId && !Where.InDairy)
            return o.DairyPublic ? $"Deliver from inside your own dairy, or in person at {o.DairyName}." : "Deliver from inside your own dairy.";
        if (Carried < o.Oz) return $"You need {Units.Oz(o.Oz)} of milk in your jugs.";
        if (o.Oz > DeliverLeft) return $"You can deliver {Units.Oz(DeliverLeft, "0")} more to other dairies today (the limit grows with your farmer level).";
        if (F.DayDeliveries >= Catalog.DeliveriesPerDay) return $"You've made your {Catalog.DeliveriesPerDay} deliveries for today.";
        return null;
    }

    public void Deliver(BuyOrder o)
    {
        var p = DeliverProblem(o);
        if (p != null)
        {
            Fail(p);
            return;
        }

        // Take the milk now; give it back if the delivery fails
        var taken = new float[Grades.Count];
        var left = (float)o.Oz;
        for (var g = 0; g < Grades.Count && left > 0; g++)
        {
            var take = Math.Min(left, F.Tank![g]);
            if (take <= 0) continue;
            F.Tank[g] -= take;
            taken[g] = take;
            left -= take;
        }

        plugin.SaveConfig();
        Net.Fill(o, 0, DeliveryLevel, r =>
        {
            F.Stats.OrdersFilled++;
            F.DayOrders++;
            F.DayDelivered++;
            F.DayDeliveredOz += r.Oz;
            F.DayToOthersOz += r.Oz;
            F.DayDeliveries++;
            EaseTaint(Catalog.TaintPerOrder);
            AddQuality(Grades.QualityPerOrder);
            Say($"Delivered {Units.Oz(r.Oz)} to {r.Dairy}. Your {r.Coins} coins are on the way{(r.Bonus > 0 ? $" (+{r.Bonus} for coming in person)" : "")}.", 1);
            Net.RefreshBoard(true);
            plugin.SaveConfig();
        }, e =>
        {
            for (var g = 0; g < Grades.Count; g++) F.Tank![g] += taken[g];
            plugin.SaveConfig();
            Fail(e);
        });
    }

    // ----- Drop-offs: bring milk to any other dairy and leave it in their tank (the Grand Creamery pays you) -----

    /// <summary>What a drop-off of this much milk pays you (the server works it out the same way).</summary>
    public const float NeedBonus = 0.5f;   // the server's NEED_BONUS: a delivery to a dairy in need of it pays 50% more

    public static int DropPay(float oz, bool needed = false) => (int)Math.Round(Math.Floor(oz) * Grades.All[0].Price * Catalog.DeliverPay * (needed ? 1 + NeedBonus : 1));

    /// <summary>Seed delivered to another dairy: 5 times milk's pay an oz, and it counts 5 times toward the daily limit.</summary>
    public static int SeedDropPay(float oz, bool needed = false) =>
        (int)Math.Round(MathF.Round(oz * 10) / 10 * Grades.All[0].Price * SeedPriceMult * Catalog.DeliverPay * (needed ? 1 + NeedBonus : 1), MidpointRounding.AwayFromZero);

    public float SeedDeliverLeft => MathF.Floor(DeliverLeft / SeedPriceMult * 10) / 10;

    public string? SeedDropProblem(float oz)
    {
        if (Blocked() != null) return Blocked();
        if (!CanCarry) return "Only farmers and owners deliver seed.";
        if (RuleSeed(oz, true) is { } rule) return rule;
        if (VisitingDairy == null) return "Go to another dairy to deliver seed there.";
        if (F.DayDeliveredTo!.Contains(VisitingDairy.Id)) return $"You already delivered to {VisitingDairy.Name} today. Try another dairy, or come back after the daily reset.";
        if (F.DayDeliveries >= Catalog.DeliveriesPerDay) return $"You've made your {Catalog.DeliveriesPerDay} deliveries for today.";
        if (oz < 1) return "Deliver at least 1 oz of seed.";
        var tank = Net.Progress?.Tank?.Seed ?? 0;
        if (tank < oz - 0.05f) return $"Your dairy's seed tank has {Units.Oz(tank, "0.#")}.";
        if (oz > SeedDeliverLeft + 0.001f) return $"You can deliver {Units.Oz(SeedDeliverLeft, "0.#")} more seed to other dairies today (an oz of seed counts as {SeedPriceMult:0} of milk toward your daily limit).";
        return null;
    }

    public void SeedDropOff(float oz)
    {
        oz = MathF.Round(oz * 10) / 10;
        var p = SeedDropProblem(oz);
        if (p != null)
        {
            Fail(p);
            return;
        }

        var dairyId = VisitingDairy!.Id;
        Net.DeliverSeed(oz, DeliveryLevel, r =>
        {
            F.DayDeliveredTo!.Add(dairyId);
            F.DayDeliveries++;
            F.Stats.OrdersFilled++;
            F.DayOrders++;
            F.DayDelivered++;
            F.DayToOthersOz += r.Oz * SeedPriceMult;
            var xp = (int)(r.Oz * SeedPriceMult * Catalog.DeliverXpPerOz);
            AddFarmerXp(xp);
            Say($"Delivered {Units.Oz(r.Oz, "0.#")} of seed to {r.Dairy}{(r.Needed ? " (they needed seed: +50%)" : "")}. {r.Coins} coins are on the way from the Grand Creamery, and your dairy fund gets {r.Fund}. +{xp} farmer xp", 1);
            plugin.SaveConfig();
        }, e => Fail(e));
    }

    public string? DropProblem(float oz)
    {
        if (Blocked() != null) return Blocked();
        if (!CanCarry) return "Only farmers and owners deliver milk.";
        if (RuleMilkTo("drops") is { } rule) return rule;
        if (VisitingDairy == null) return "Go to another dairy to drop milk off there.";
        if (F.DayDeliveredTo!.Contains(VisitingDairy.Id)) return $"You already delivered to {VisitingDairy.Name} today. Try another dairy, or come back after the daily reset.";
        if (F.DayDeliveries >= Catalog.DeliveriesPerDay) return $"You've made your {Catalog.DeliveriesPerDay} deliveries for today.";
        if (oz < 1) return "Deliver at least 1 oz.";
        if (Carried < oz) return $"You have {Units.Oz(Carried, "0.#")} in your jugs.";
        if (oz > DeliverLeft) return $"You can deliver {Units.Oz(DeliverLeft, "0")} more to other dairies today (the limit grows with your farmer level).";
        return null;
    }

    public void DropOff(float oz)
    {
        oz = MathF.Floor(oz);
        var p = DropProblem(oz);
        if (p != null)
        {
            Fail(p);
            return;
        }

        var taken = new float[Grades.Count];
        var left = oz;
        for (var g = 0; g < Grades.Count && left > 0; g++)
        {
            var take = Math.Min(left, F.Tank![g]);
            if (take <= 0) continue;
            F.Tank[g] -= take;
            taken[g] = take;
            left -= take;
        }

        plugin.SaveConfig();
        var dairyId = VisitingDairy!.Id;
        Net.DeliverHere((int)oz, DeliveryLevel, r =>
        {
            F.DayDeliveredTo!.Add(dairyId);
            F.DayDeliveries++;
            F.Stats.OrdersFilled++;
            F.DayOrders++;
            F.DayDelivered++;
            F.DayDeliveredOz += r.Oz;
            F.DayToOthersOz += r.Oz;
            AddFarmerXp((int)(r.Oz * Catalog.DeliverXpPerOz));
            EaseTaint(Catalog.TaintPerOrder);
            AddQuality(Grades.QualityPerOrder);
            Say($"Delivered {Units.Oz(r.Oz)} to {r.Dairy}{(r.Needed ? " (they needed milk: +50%)" : "")}. {r.Coins} coins are on the way from the Grand Creamery, and your dairy fund gets {r.Fund}. +{(int)(r.Oz * Catalog.DeliverXpPerOz)} farmer xp", 1);
            plugin.SaveConfig();
        }, e =>
        {
            for (var g = 0; g < Grades.Count; g++) F.Tank![g] += taken[g];
            plugin.SaveConfig();
            Fail(e);
        });
    }

    // =================================================================
    // Daily goals
    // =================================================================

    /// <summary>A daily goal. Coins: what it pays (0 = the usual GoalCoins); quota goals pay more and don't count toward "all four".</summary>
    public sealed record Goal(string Name, float Have, float Need, int Bit, bool Farmer, int Coins = 0);

    // ----- Daily quota -----

    /// <summary>Your quota size: a farmer or the owner sets it (Steady until they do, and off the network).</summary>
    private MemberInfo? MeInDairy => Net.Mine?.Members.FirstOrDefault(m => m.Id == Net.Mine.You?.Id);

    /// <summary>Your cow quota (oz of milk) and bull quota (oz of seed): a farmer or the owner types each in (12 and 2 until they do).</summary>
    // Once a quota is reached it's fixed for the rest of the day: a farmer changing it after can't make the same milk pay
    // as quota and again as overtime (or the other way round)
    public float CowQuotaNeed => F.DayQuotaLock > 0 ? F.DayQuotaLock
        : Math.Clamp(MeInDairy?.QuotaOz ?? Catalog.QuotaDefaultOz, Catalog.QuotaMinOz, Catalog.QuotaMaxOz);
    public float BullQuotaNeed => F.DaySeedQuotaLock > 0 ? F.DaySeedQuotaLock
        : Math.Clamp(MeInDairy?.BullQuotaOz ?? Catalog.QuotaDefaultSeed, Catalog.QuotaMinSeed, Catalog.QuotaMaxSeed);

    /// <summary>Fixes today's quotas once they're reached (called after milkings and before claiming).</summary>
    private void LockQuotas()
    {
        if (F.DayQuotaLock <= 0 && CowQuotaReached) F.DayQuotaLock = CowQuotaNeed;
        if (F.DaySeedQuotaLock <= 0 && BullQuotaReached) F.DaySeedQuotaLock = BullQuotaNeed;
    }
    public bool CowQuotaReached => ProducesMilk && F.DayOz >= CowQuotaNeed - 0.001f;
    public bool BullQuotaReached => ProducesSeed && F.DaySeedOz >= BullQuotaNeed - 0.0001f;

    /// <summary>What a quota pays: its size, your grade, your wearables and the dairy's level.</summary>
    public int CowQuotaCoins => (int)Math.Round(CowQuotaNeed * Catalog.QuotaCoinsPerOz * Catalog.QuotaGradeMult[Math.Clamp(CurrentGrade, 0, 4)] * PriceBonus * DairyPayBonus * BothRolesPay);
    public int BullQuotaCoins => (int)Math.Round(BullQuotaNeed * Catalog.QuotaCoinsPerSeedOz * Catalog.QuotaGradeMult[Math.Clamp(SeedGrade, 0, 4)] * SeedPayBonus * DairyPayBonus * BothRolesPay);

    /// <summary>A cow who's also a bull gets half pay for each (quota and overtime): two roles aren't twice the pay.</summary>
    public const float BothRolesShare = 0.5f;
    public float BothRolesPay => ProducesMilk && ProducesSeed ? BothRolesShare : 1f;

    /// <summary>Your main quota (the one Today, the HUD and Your pay lead with): milk for a cow, seed for a bull who isn't one.</summary>
    public bool QuotaInSeed => !ProducesMilk && ProducesSeed;
    public float QuotaNeed => QuotaInSeed ? BullQuotaNeed : CowQuotaNeed;
    public float QuotaHave => QuotaInSeed ? F.DaySeedOz : F.DayOz;
    public bool QuotaReached => QuotaInSeed ? BullQuotaReached : CowQuotaReached;
    public int QuotaCoins => QuotaInSeed ? BullQuotaCoins : CowQuotaCoins;
    public const int CowQuotaBit = 4, BullQuotaBit = 12;
    public int QuotaBit => QuotaInSeed ? BullQuotaBit : CowQuotaBit;

    /// <summary>Someone who's both a cow and a bull also has a bull quota in seed, on top of their milk quota.</summary>
    public bool HasSecondQuota => ProducesMilk && ProducesSeed;

    private string QuotaNote(bool before) => !before && QuotaReached ? $" Quota reached: claim {QuotaCoins} coins in Goals." : "";

    /// <summary>Your daily goals: a set for cows and a separate set for farmers (you get both if you're both).</summary>
    public IReadOnlyList<Goal> Goals()
    {
        var list = new List<Goal>();
        if (Producer)
        {
            list.Add(new Goal($"Spend {Catalog.DairyGoalMinutes} minutes in a dairy", MathF.Floor(F.DayInDairyMinutes), Catalog.DairyGoalMinutes, 0, false));
            list.Add(new Goal("Get milked at a stall", F.DayStall, 1, 1, false));
            list.Add(new Goal("Do 3 care tasks", F.DayCare, 3, 2, false));
            list.Add(new Goal("Get hand milked", F.DayHand, 1, 3, false));
            if (ProducesMilk)
                list.Add(new Goal($"Cow quota: give {Units.Oz(CowQuotaNeed, "0.#")} of milk", F.DayOz, CowQuotaNeed, CowQuotaBit, false, CowQuotaCoins));
            if (ProducesSeed)
                list.Add(new Goal($"Bull quota: give {Units.Oz(BullQuotaNeed, "0.##")} of seed", F.DaySeedOz, BullQuotaNeed, BullQuotaBit, false, BullQuotaCoins));
        }

        if (IsFarmer)
        {
            list.Add(new Goal("Groom 2 cows", F.DayGrooms, 2, 8, true));
            list.Add(new Goal("Clean a stall", F.DayCleans, 1, 9, true));
            list.Add(new Goal("Deliver to another dairy or ship to the contract", F.DayDelivered, 1, 10, true));
            list.Add(new Goal("Hand milk a cow until they're empty", F.DayCowsMilked, 1, 11, true));
        }

        return list;
    }

    public bool Claimed(Goal g) => (F.DayClaimed & (1 << g.Bit)) != 0;
    public const int GoalCoins = 20;       // 30 before 0.9.99 (the quota is the main pay now)
    public const int GoalXp = 40;
    public const int AllGoalsCoins = 40;   // 60 before 0.9.99

    public bool Claim(Goal g)
    {
        LockQuotas();
        if (Claimed(g) || g.Have < g.Need) return false;
        F.DayClaimed |= 1 << g.Bit;
        var goalPaid = Earn(g.Coins > 0 ? g.Coins : GoalCoins);
        if (g.Farmer) AddFarmerXp(GoalXp);
        else if (g.Bit == BullQuotaBit || (!ProducesMilk && ProducesSeed)) AddBullXp(GoalXp);   // the bull quota, and a bull who isn't a cow, level as a bull
        else AddXp(GoalXp);
        F.Stats.DailiesDone++;
        // Each set has its own bonus for finishing all four
        var all = g.Coins == 0 && Goals().Where(x => x.Farmer == g.Farmer && x.Coins == 0).All(Claimed);
        if (all) goalPaid += Earn(AllGoalsCoins);
        var set = g.Farmer ? "farmer" : "cow";
        Say(all ? $"All {set} goals done! +{goalPaid} coins" : $"Daily goal done. +{goalPaid} coins, +{GoalXp} {set} xp", 1);
        plugin.SaveConfig();
        return true;
    }

    /// <summary>Claims a finished goal without its own message (the daily reset pays them together).</summary>
    private void ClaimQuietly(Goal g)
    {
        if (Claimed(g) || g.Have < g.Need) return;
        F.DayClaimed |= 1 << g.Bit;
        Earn(g.Coins > 0 ? g.Coins : GoalCoins);
        if (g.Farmer) AddFarmerXp(GoalXp);
        else if (g.Bit == BullQuotaBit || (!ProducesMilk && ProducesSeed)) AddBullXp(GoalXp);
        else AddXp(GoalXp);
        F.Stats.DailiesDone++;
        if (g.Coins == 0 && Goals().Where(x => x.Farmer == g.Farmer && x.Coins == 0).All(Claimed)) Earn(AllGoalsCoins);
    }

    public TimeSpan UntilReset => DayClock.UntilReset;

    private void RollDay()
    {
        var key = DayClock.Today;
        if (F.DayKey == key) return;
        // The day only ever moves forward: setting the PC's date back (then forward again) can't give another fresh day
        // (a saved day more than a year ahead is from another calendar setting, not a clock change: let that one go)
        if (!string.IsNullOrEmpty(F.DayKey) && string.CompareOrdinal(key, F.DayKey) < 0 &&
            !(DateTime.TryParseExact(F.DayKey, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                  System.Globalization.DateTimeStyles.None, out var saved) && saved > DayClock.Now.AddYears(1))) return;
        // Yesterday's finished goals that weren't claimed (the quota above all) are paid now, not lost
        if (!string.IsNullOrEmpty(F.DayKey))
        {
            var unclaimed = Goals().Where(g => !Claimed(g) && g.Have >= g.Need).ToList();
            if (unclaimed.Count > 0)
            {
                var before = F.Coins;
                foreach (var g in unclaimed) ClaimQuietly(g);
                Say($"Yesterday's finished goals you hadn't claimed were paid: +{F.Coins - before} coins.", 1);
            }
        }

        F.DayKey = key;
        F.DayOz = 0;
        F.DayQuotaLock = F.DaySeedQuotaLock = 0;
        F.DayOvertimeOzPaid = F.DaySeedOvertimeOzPaid = 0;
        F.DayToOthersOz = 0;
        F.DayDeliveries = 0;
        F.DayDeliveredTo!.Clear();
        F.DayEarned = 0;
        F.DaySeedEarned = 0;
        F.DayOrders = 0;
        F.DayCare = 0;
        F.DayHand = 0;
        F.DayAwakeMinutes = 0;
        F.DayInDairyMinutes = 0;
        F.DayStall = 0;
        F.DayClaimed = 0;
        F.DayGrooms = 0;
        F.DayCleans = 0;
        F.DayDelivered = 0;
        F.DayDeliveredOz = 0;
        F.DayCowsMilked = 0;
        F.DayBreeds = 0;
        F.DayCowsBred = 0;
        F.DayTimesBred = 0;
        F.DaySeedOz = 0;
        F.DayOvertimeCoins = 0;
        F.DaySeedOvertimeCoins = 0;
    }

    // ----- Overtime: what you give past your quota pays a smaller rate, up to a limit a day -----

    /// <summary>Oz of milk past your quota today that pay overtime (0 to OvertimeMaxOz).</summary>
    public float OvertimeOz => ProducesMilk ? Math.Clamp(F.DayOz - CowQuotaNeed, 0, Catalog.OvertimeMaxOz) : 0;
    public float SeedOvertimeOz => ProducesSeed ? Math.Clamp(F.DaySeedOz - BullQuotaNeed, 0, Catalog.OvertimeMaxSeed) : 0;

    /// <summary>Coins one oz of overtime pays right now (your grade, wearables, the dairy's level).</summary>
    private float OvertimeRate => Catalog.OvertimeCoinsPerOz * Catalog.QuotaGradeMult[Math.Clamp(CurrentGrade, 0, 4)] * PriceBonus * DairyPayBonus * BothRolesPay;
    private float SeedOvertimeRate => Catalog.OvertimeCoinsPerSeedOz * Catalog.QuotaGradeMult[Math.Clamp(SeedGrade, 0, 4)] * SeedPayBonus * DairyPayBonus * BothRolesPay;

    /// <summary>
    /// Pays the overtime earned since last time (called after each milking): only the new oz, at the rate right now, so
    /// a grade change later neither pays earlier oz again nor holds new ones back. Returns the coins, for the message.
    /// </summary>
    private int PayOvertime(bool seed)
    {
        LockQuotas();
        var oz = seed ? SeedOvertimeOz : OvertimeOz;
        var paidOz = seed ? F.DaySeedOvertimeOzPaid : F.DayOvertimeOzPaid;
        var paid = seed ? F.DaySeedOvertimeCoins : F.DayOvertimeCoins;
        // Saves from before this kept only coins: count what those coins covered as paid
        if (paidOz <= 0 && paid > 0) paidOz = Math.Min(oz, paid / Math.Max(0.01f, seed ? SeedOvertimeRate : OvertimeRate));
        var newOz = oz - paidOz;
        var coins = (int)Math.Floor(newOz * (seed ? SeedOvertimeRate : OvertimeRate));
        if (coins <= 0)
        {
            if (seed) F.DaySeedOvertimeOzPaid = paidOz;
            else F.DayOvertimeOzPaid = paidOz;
            return 0;
        }

        // The oz those coins paid for (whole coins only; the rest waits for the next milking)
        var covered = coins / (seed ? SeedOvertimeRate : OvertimeRate);
        var first = paid == 0;
        if (seed)
        {
            F.DaySeedOvertimeOzPaid = paidOz + covered;
            F.DaySeedOvertimeCoins = paid + coins;
        }
        else
        {
            F.DayOvertimeOzPaid = paidOz + covered;
            F.DayOvertimeCoins = paid + coins;
        }

        var due = paid + coins;
        Earn(coins);
        if (first)
            Say(seed ? $"Bull quota met: seed past it now pays overtime, up to {Units.Oz(Catalog.OvertimeMaxSeed, "0")} more today."
                     : $"Quota met: milk past it now pays overtime ({Catalog.OvertimeCoinsPerOz:0} coins an oz at Grade C), up to {Units.Oz(Catalog.OvertimeMaxOz, "0")} more today.", 1);
        return due - paid;
    }

    // =================================================================
    // XP, coins, awards, messages
    // =================================================================

    /// <summary>Coins the game pays you (no daily limit); returns what you got.</summary>
    private int Earn(int coins)
    {
        if (coins <= 0) return 0;
        var got = coins;
        F.DayEarned += coins;
        F.Coins += got;
        F.Stats.CoinsEarned += got;
        return got;
    }

    /// <summary>Coins a bull's seed earns (counted on its own for the day; no daily limit).</summary>
    private int EarnSeed(int coins)
    {
        if (coins <= 0) return 0;
        var got = coins;
        F.DaySeedEarned += coins;
        F.Coins += got;
        F.Stats.CoinsEarned += got;
        return got;
    }

    /// <summary>Coins from another player (shelf sales, buy orders) or paid back: not counted as the game's pay.</summary>
    private void Receive(int coins)
    {
        F.Coins += coins;
        F.Stats.CoinsEarned += coins;
    }

    /// <summary>Raises your milk quality score and announces any grade it unlocks.</summary>
    private void AddQuality(float amount)
    {
        var before = Grades.Cap(F.Quality);
        F.Quality += amount;
        var after = Grades.Cap(F.Quality);
        for (var g = before + 1; g <= after; g++)
            Say($"Milk quality up! You can now be a Grade {Grades.Name(g)} cow ({Grades.All[g].Blurb}): faster milking, more milk and better pay.", 1);
    }

    /// <summary>Quality needed for the next grade, or null at the top.</summary>
    public float? NextQuality => GradeCap + 1 < Grades.QualityNeed.Length ? Grades.QualityNeed[GradeCap + 1] : null;

    // ----- XP ticks while making milk -----
    private float madeSinceTick;      // milk made since the last +1 xp
    private float gradeExtra;         // the grade bonus's extra xp, paid out in whole points

    /// <summary>The last XP tick, for the HUD's little "+xp" (amount, when).</summary>
    public (int Amount, double At) LastXpTick { get; private set; }

    public double Now => now;

    /// <summary>+1 xp for every 0.1 oz made, right away. Better grades add a little extra on top.</summary>
    private void TickXp()
    {
        if (madeSinceTick < Leveling.OzPerXpTick) return;
        var n = (int)(madeSinceTick / Leveling.OzPerXpTick);
        madeSinceTick -= n * Leveling.OzPerXpTick;
        gradeExtra += n * (Leveling.GradeBonus(CurrentGrade) - 1f);
        var extra = (int)gradeExtra;
        gradeExtra -= extra;
        AddXp(n + extra);
        LastXpTick = (n + extra + (now - LastXpTick.At < 3 ? LastXpTick.Amount : 0), now);
    }

    private void AddXp(int amount)
    {
        if (!ProducesMilk) return;   // cow xp is only for cows; farmer work gives farmer xp
        amount = Boosted(amount);
        var before = Level;
        var had = RewardsNow();
        F.Xp += amount;
        var after = Level;
        if (after == before) return;
        // What actually became yours (bull things, other roles' foods and the network's feed bin aren't listed)
        var unlocks = RewardsNow().Except(had).Concat(Leveling.CowPerks.Where(p => p.Level > before && p.Level <= after).Select(p => p.Name)).ToList();
        for (var l = before + 1; l <= after; l++)
            Say($"Cow level {l}! You're a {Leveling.Rank(l)}." + (l == after && unlocks.Count > 0 ? " Unlocked: " + string.Join(", ", unlocks) : ""), 1);
    }

    /// <summary>Level rewards and Shop foods you have right now, by name (for "Unlocked: ..." on level up).</summary>
    private HashSet<string> RewardsNow()
    {
        var set = new HashSet<string>();
        foreach (var u in Catalog.Upgrades.Where(u => u.LevelReward))
        {
            var n = Owned(u.Id);
            if (u.Id == "bottle") { if (n > 0) set.Add($"{BottleName} ({Units.Oz(BottleSize, "0")} bottles)"); continue; }
            if (u.Id == "rack") { if (n > 0) set.Add(n == 1 ? "a 2nd bottle" : "a 3rd bottle"); continue; }
            for (var i = 0; i < n; i++) set.Add(u.MaxLevel > 1 ? $"{u.Name} {i + 1}" : u.Name);
        }

        foreach (var f in Catalog.Feed.Where(f => !f.Baked && f.Unlock > 1 && FeedUnlocked(f))) set.Add(f.Name);
        return set;
    }

    /// <summary>What a cow level will unlock for you (Today > Cow > Coming up): your rewards and foods, not a bull's.</summary>
    public IEnumerable<string> CowUnlocksAt(int level)
    {
        foreach (var f in Catalog.Feed.Where(f => !f.Baked && f.Unlock == level && level > 1 && FeedForYou(f) && FeedUnlockLevel(f) != 99 && f.Role is "" or "both"))
            yield return f.Name;
        foreach (var u in Catalog.Upgrades.Where(u => u.LevelReward && !u.Bull))
            for (var i = 0; i < u.Unlocks.Length; i++)
                if (u.Unlocks[i] == level)
                    yield return u.Id == "bottle" ? $"{Catalog.BottleNames[Math.Min(Catalog.BottleNames.Length - 1, i + 2)]} ({Units.Oz(Catalog.BottleSizes[Math.Min(Catalog.BottleSizes.Length - 1, i + 2)], "0")} bottles)"
                        : u.Id == "rack" ? (i == 0 ? "a 2nd bottle" : "a 3rd bottle") : u.MaxLevel > 1 ? $"{u.Name} {i + 1}" : u.Name;
        if (Networked) yield break;
        for (var t = 2; t < Catalog.StallTierUnlock.Length; t++)
            if (Catalog.StallTierUnlock[t] == level) yield return Catalog.StallTierNames[t];
    }

    /// <summary>Everything a farmer level unlocks: bigger tanks to buy, recipes and perks.</summary>
    public IEnumerable<(int Level, string Name)> FarmerUnlocks()
    {
        var tank = Catalog.Upgrades.First(u => u.Id == "farmtank");
        for (var i = 0; i < tank.Unlocks.Length && i + 1 < Catalog.FarmerTankSizes.Length; i++)
            yield return (tank.Unlocks[i], $"{Catalog.FarmerTankNames[i + 1]} ({Units.Oz(Catalog.FarmerTankSizes[i + 1])}) in the Shop");
        foreach (var r in Catalog.Recipes.Where(r => r.FarmerLevel > 1 && !Catalog.IsLabTreat(r.Id) && !Leveling.FarmerPerks.Any(p => p.Name.EndsWith(r.Name, StringComparison.Ordinal))))
            yield return (r.FarmerLevel, $"Recipe: {r.Name}");
        yield return (Catalog.LabLevel, "the Experimental lab (Kitchen)");
        foreach (var p in Leveling.FarmerPerks) yield return p;
    }

    /// <summary>Farmer xp: care, hand milking pay, filling jugs, baking, deliveries, contracts and goals.</summary>
    private void AddFarmerXp(int amount)
    {
        if (amount <= 0) return;
        var before = FarmerLevel;
        F.FarmerXp += amount;
        for (var l = before + 1; l <= FarmerLevel; l++)
        {
            var perks = FarmerUnlocks().Where(x => x.Level == l).Select(x => x.Name).ToList();
            Say($"Farmer level {l}!" + (Leveling.FarmerRank(l) is { } title && l == 100 ? $" You're a {title}." : "") + (perks.Count > 0 ? " Unlocked: " + string.Join(", ", perks) + "." : ""), 1);
        }
    }

    private void CheckAwards()
    {
        foreach (var a in Awards.All)
        {
            if (F.Awards.Contains(a.Id) || !a.Earned(F)) continue;
            F.Awards.Add(a.Id);
            var awardPaid = Earn(25);
            Say($"Award: {a.Name}. +{awardPaid} coins", 1);
        }
    }

    private string lastFail = "";
    private DateTime lastFailAt;

    private bool Fail(string text)
    {
        text = Units.Text(text);
        // The same problem again within a few seconds (clicking a button repeatedly) shows once, not stacked
        if (text == lastFail && DateTime.UtcNow - lastFailAt < TimeSpan.FromSeconds(4)) return false;
        lastFail = text;
        lastFailAt = DateTime.UtcNow;
        Diag.Info("game", "Problem: " + text);
        Toast?.Invoke(text, 2);
        return false;
    }

    private void Say(string text, int kind)
    {
        text = Units.Text(text);
        Diag.Info("game", text);
        Toast?.Invoke(text, kind);
        var log = F.Log!;
        log.Insert(0, $"{DateTime.Now:HH:mm}  {text}");
        if (log.Count > 60) log.RemoveRange(60, log.Count - 60);
        if (F.ChatEcho && kind != 2) Plugin.ChatGui.Print(text, "Eorzea Milkers");
    }

    // ----- Dev helpers -----

    public void DevFillUp()
    {
        if (!Dev) return;
        Cow.Milk = Capacity;
        plugin.SaveConfig();
    }

    public void DevQuality(float amount)
    {
        if (!Dev) return;
        AddQuality(amount);
    }

    public void DevLevel()
    {
        if (!Dev) return;
        var (_, into, need) = Leveling.FromXp(F.Xp);
        if (need > 0) AddXp(need - into);
    }

    /// <summary>Testing: fill every bottle and jump the spoil clock to the end.</summary>
    public void DevSpoil()
    {
        if (!Dev) return;
        Stop();
        Cow.Milk = Capacity;
        Cow.FullSinceUtc = DateTime.UtcNow.AddHours(-SpoilHours).AddSeconds(-1);
    }

    /// <summary>Testing: fill every bottle with only a minute left before it spoils.</summary>
    public void DevNearlySpoiled()
    {
        if (!Dev) return;
        Stop();
        Cow.Milk = Capacity;
        Cow.FullSinceUtc = DateTime.UtcNow.AddHours(-SpoilHours).AddMinutes(1);
        spoilWarned = 1;
    }

    public void DevCoins()
    {
        if (!Dev) return;
        Receive(500);
    }

    public void DevResetNeeds()
    {
        if (!Dev) return;
        Cow.Hunger = Cow.Thirst = Cow.Comfort = Cow.Mood = 100;
        Cow.FedBonus = 0.07f;
        Cow.WaterBonus = Catalog.TroughBonus;
        Cow.ComfortBonus = ComfyNow;
        Cow.HappyBonus = 0.05f;
    }

    public void DevStroke()
    {
        if (!Dev) return;
        if (Active?.Kind == SessionKind.Hand) Stroke(Active.Hand!);
    }
}
