using System;
using System.Collections.Generic;

namespace VelvetDairy.Network;

// Shapes of what the Eorzea Milkers Network server sends back (see server/src/index.js). JSON is camelCase.

/// <summary>A short notice to everyone in your dairy (like a cow ready to be bred again).</summary>
public sealed class DairyNotice
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class HeartbeatReply
{
    public long Now { get; set; }                  // the server's clock (unix seconds); 0 from older servers
    public bool CharOwned { get; set; } = true;    // false: another install has this character (its invites go there)
    public List<DairyNotice> Notices { get; set; } = new();
    public int Online { get; set; }
    public HereInfo? Here { get; set; }
    public MembershipInfo? Membership { get; set; }
    public List<InviteInfo> Invites { get; set; } = new();
    public int Applications { get; set; }          // waiting for you to answer (owner, or farmers if allowed)
    public int Inbox { get; set; }
    public int DairyXp { get; set; }
    public CreameryInfo? Creamery { get; set; }
    public CreameryNow? CreameryHere { get; set; }   // standing at a Grand Creamery: who else is there (any world) and today's deliveries
    public List<CreameryInfo>? Creameries { get; set; }   // up to 3 (one per Grand Company); Creamery is the first
    public float Carried { get; set; }
    public List<MyDairyEntry> Dairies { get; set; } = new();   // every dairy you belong to (you can be in several, and own one)
    public SeasonBonus? Season { get; set; }        // the Breeding season's bonus for everyone right now
    public List<PumpNews> PumpNews { get; set; } = new();   // Velvet pumps just turned on (public dairies, and your own)
    public long? PumpNewsLast { get; set; }          // on the first check-in: the newest one, to catch up from
}

/// <summary>A dairy's owner just turned on the Velvet pump.</summary>
public sealed class PumpNews
{
    public long Id { get; set; }
    public string DairyId { get; set; } = "";
    public string Dairy { get; set; } = "";
    public string World { get; set; } = "";
    public long Until { get; set; }
    public bool Mine { get; set; }                   // one of your own dairies
}

/// <summary>The Breeding season's bonus to milk and seed for everyone on the network (percent), and until when.</summary>
public sealed class SeasonBonus
{
    public int Pct { get; set; }
    public long Until { get; set; }
}

/// <summary>The Breeding season: the network's seed meter, its tiers, your dairy's share and the top dairies.</summary>
public sealed class SeasonView
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Open { get; set; }
    public long Opens { get; set; }
    public long Closes { get; set; }
    public long BonusUntil { get; set; }
    public string NextName { get; set; } = "";
    public long NextOpens { get; set; }
    public float Total { get; set; }
    public List<SeasonTier> Tiers { get; set; } = new();
    public int Pct { get; set; }
    public float Mine { get; set; }
    public float Tank { get; set; }
    public bool CanPour { get; set; }
    public List<SeasonRow> Top { get; set; } = new();
    public int XpPerOz { get; set; } = 2;
}

public sealed class SeasonTier
{
    public float Oz { get; set; }
    public int Pct { get; set; }
}

public sealed class SeasonRow
{
    public int Rank { get; set; }
    public string Name { get; set; } = "";
    public float Oz { get; set; }
    public bool Mine { get; set; }
    public string Title { get; set; } = "";
}

public sealed class SeasonPourReply
{
    public float Oz { get; set; }
    public int Xp { get; set; }
    public float Total { get; set; }
    public int Pct { get; set; }
    public float Tank { get; set; }
}

/// <summary>The Experimental lab: the research going on (what it is stays a secret) and what the dairy has found.</summary>
public sealed class LabView
{
    public int Need { get; set; } = 20;
    public float SeedOz { get; set; } = 4;
    public float MilkOz { get; set; } = 40;
    public int PantryCost { get; set; } = 3;      // butter or flour as the catalyst: this many from the pantry
    public int WaitMinutes { get; set; } = 30;    // between your experiments
    public Dictionary<string, int[]> Gains { get; set; } = new();   // research an experiment adds, by catalyst ([low, high])
    public long ReadyAt { get; set; }             // your next experiment (unix seconds)
    public float Tank { get; set; }
    public bool CanTry { get; set; }
    public LabCurrent? Current { get; set; }
    public List<LabFind> Found { get; set; } = new();
    public int Left { get; set; }    // still to find at your farmer level
    public int Later { get; set; }   // waiting for higher farmer levels
    public int Total { get; set; }
}

public sealed class LabCurrent
{
    public int Points { get; set; }
    public int Tries { get; set; }
}

public sealed class LabFind
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";   // "treat" (a Kitchen recipe) or "find"
    public int Level { get; set; }
    public string What { get; set; } = "";
}

public sealed class LabTryReply
{
    public int Gain { get; set; }
    public int Points { get; set; }
    public bool Done { get; set; }
    public LabFind? Found { get; set; }
    public float Tank { get; set; }
    public long ReadyAt { get; set; }
}

public sealed class MuskReply
{
    public long Until { get; set; }
    public int Minutes { get; set; }
    public float Tank { get; set; }
}

/// <summary>One of the dairies you belong to.</summary>
public sealed class MyDairyEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsOwner { get; set; }
    public string Role { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public bool Home { get; set; }   // your home dairy: the only one that pays you weekly awards and contract shares
    public string RoleText => VelvetDairy.Game.Roles.Text(VelvetDairy.Game.Roles.From(Roles, Role));
}

/// <summary>Where the Grand Creamery is (set by the developer): weekly contracts are delivered there.</summary>
/// <summary>At a Grand Creamery right now: everyone else there on any world, and what's been shipped there today.</summary>
public sealed class CreameryNow
{
    public int Slot { get; set; }
    public List<CreameryPerson> Here { get; set; } = new();
    public int TodayOz { get; set; }
    public int TodayDairies { get; set; }
}

public sealed class CreameryPerson
{
    public string Name { get; set; } = "";
    public string World { get; set; } = "";
}

public sealed class CreameryInfo
{
    public string Name { get; set; } = "";
    public uint Territory { get; set; }
    public uint MapId { get; set; }
    public string Zone { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Radius { get; set; } = 8;
    public int Slot { get; set; }
}

public sealed class HereInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsPublic { get; set; }
    public bool Mine { get; set; }
    public bool Private { get; set; }   // you're in your dairy's private place
    public bool NeedsMilk { get; set; }  // another dairy asking for milk or seed: deliveries to it pay 50% more
    public bool NeedsSeed { get; set; }

    // A guest in someone else's public dairy: what your plugin needs to be milked and cared for there
    public bool Guest { get; set; }
    public string HouseId { get; set; } = "";
    public VelvetDairy.Game.DairyArea? Area { get; set; }
    public List<StallInfo> Stalls { get; set; } = new();
    public List<GuestFarmer> Farmers { get; set; } = new();
}

/// <summary>A farmer of the public dairy you're visiting, and whom they pressed Milk on.</summary>
public sealed class GuestFarmer
{
    public string Name { get; set; } = "";
    public string World { get; set; } = "";
    public string Milking { get; set; } = "";
    public string Refused { get; set; } = "";
}

/// <summary>Another player's roles and whom they've allowed to breed them (for breeding across dairies).</summary>
public sealed class PlayerLookup
{
    public bool Found { get; set; }
    public List<string> Roles { get; set; } = new();
    public string DairyId { get; set; } = "";
    public string Dairy { get; set; } = "";
    public string BreedOk { get; set; } = "";
    public string Breeding { get; set; } = "";   // both cow and bull: who they pressed Breed on (Name@World)
}

public sealed class MembershipInfo
{
    public string DairyId { get; set; } = "";
    public string Dairy { get; set; } = "";
    public string Role { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public bool IsOwner { get; set; }
    public int Level { get; set; } = 1;

    public List<string> AllRoles => VelvetDairy.Game.Roles.From(Roles, Role);
}

public sealed class InviteInfo
{
    public long Id { get; set; }
    public string Role { get; set; } = "";
    public string Dairy { get; set; } = "";
    public string World { get; set; } = "";
    public bool Member { get; set; }    // you're in that dairy already: accepting adds the role there
}

public sealed class DirectoryReply
{
    public int Online { get; set; }
    public List<DairyListing> Dairies { get; set; } = new();
    public List<MyApplication> Applications { get; set; } = new();
}

/// <summary>An application you sent: waiting, or denied lately (with when you can apply to that dairy again).</summary>
public sealed class MyApplication
{
    public long Id { get; set; }
    public string DairyId { get; set; } = "";
    public string Dairy { get; set; } = "";
    public string Status { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public long Sent { get; set; }
    public long RetryAt { get; set; }
}

/// <summary>An application to your dairy, waiting for an answer.</summary>
public sealed class ApplicationInfo
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string World { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public string Note { get; set; } = "";
    public string Levels { get; set; } = "";
    public long Sent { get; set; }
}

public sealed class ApplicationsReply
{
    public List<ApplicationInfo> Applications { get; set; } = new();
}

/// <summary>What your dairy is looking for, and whether you can answer its applications.</summary>
public sealed class ApplyingInfo
{
    public List<string> LookingFor { get; set; } = new();
    public bool FarmersAnswer { get; set; }
    public bool CanAnswer { get; set; }
    public int Pending { get; set; }
}

public sealed class DairyListing
{
    public string SeasonTitle { get; set; } = "";   // a top-3 finish in the last Breeding season
    public long PumpUntil { get; set; }               // the Velvet pump is running until then (0: off)
    public bool NeedsMilk { get; set; }               // asking for milk or seed: deliveries to it pay 50% more
    public bool NeedsSeed { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsPublic { get; set; }
    public bool Mine { get; set; }
    public string Owner { get; set; } = "";
    public string WorldName { get; set; } = "";
    public string DcName { get; set; } = "";
    public string? HouseId { get; set; }
    public uint? World { get; set; }
    public string District { get; set; } = "";
    public int DistrictKind { get; set; }
    public int? Ward { get; set; }
    public int? Plot { get; set; }
    public int? Room { get; set; }
    public int Members { get; set; }
    public List<string> LookingFor { get; set; } = new();   // roles it takes applications for (empty: not taking any)
    public int CowsHere { get; set; }
    public int OpenOrders { get; set; }
    public int Level { get; set; } = 1;
    public int WeekXp { get; set; }
    public VelvetDairy.Game.DairyArea? Area { get; set; }

    /// <summary>
    /// Where it is, for the list: a box inside a house or apartment shows that home's district, ward and plot (from the
    /// house's id, which always says the right one); outdoors, the zone.
    /// </summary>
    public string Address => Area != null ? AreaAddress(Area, Ward ?? 0)
        : HouseId != null && ulong.TryParse(HouseId, out var hid) && VelvetDairy.Game.Estate.FromId(hid) is { Ward: > 0 } home ? home.Describe
        : Ward is null ? "Private" : Room is > 0 && Plot is null ? $"{District}, Ward {Ward}, apartment {Room}" : $"{District}, Ward {Ward}, Plot {Plot}";

    private string AreaAddress(VelvetDairy.Game.DairyArea a, int ward)
    {
        // Outdoors in a residential district: the district and ward
        if (a.House.Length == 0 && ward > 0 && VelvetDairy.Game.Estate.DistrictKind(a.Territory) > 0)
            return $"{VelvetDairy.Game.Estate.DistrictName(a.Territory)}, Ward {ward}" + (Plot is > 0 ? $", Plot {Plot}" : "") + " (outside)";
        if (a.House.Length == 0 || VelvetDairy.Game.Estate.SoloPlace(a.Territory) || VelvetDairy.Game.Estate.Island(a.Territory) || !ulong.TryParse(a.House, out var id)) return a.Zone;
        var addr = VelvetDairy.Game.Estate.FromId(id);
        return addr.Ward > 0 ? addr.Describe : a.Zone;
    }
}

public sealed class MyDairyReply
{
    public MyDairyInfo? Dairy { get; set; }
    public YouInfo? You { get; set; }
    public List<MemberInfo> Members { get; set; } = new();
    public List<StallInfo> Stalls { get; set; } = new();
    public List<MemberInfo> Guests { get; set; } = new();   // players from other dairies visiting this public dairy now
    public List<SentInvite> Invites { get; set; } = new();
    public DairyProgress? Progress { get; set; }
    public ApplyingInfo? Applying { get; set; }
}

/// <summary>A dairy's level, XP, shared fund and what its level allows.</summary>
public sealed class DairyProgress
{
    public int Xp { get; set; }
    public int Level { get; set; } = 1;
    public int LevelXp { get; set; }
    public int? NextXp { get; set; }
    public int Fund { get; set; }
    public int WeekXp { get; set; }
    public int StallSlots { get; set; } = 2;
    public int MaxTier { get; set; } = 2;
    public int NextStallPrice { get; set; }
    public List<int> TierPrices { get; set; } = new();
    public List<StallSpare> StallSpares { get; set; } = new();
    public int Cooler { get; set; }                  // bottles in the dairy's milk cooler (free for its cows and bulls)
    public int CoolerMax { get; set; } = 20;
    public int CoolerOz { get; set; } = 8;           // milk from the tank for each bottle
    public DairyNeeds Needs { get; set; } = new();   // asking other dairies for milk or seed (by hand, or by itself)
    public bool VisitorCare { get; set; } = true;    // farmers visiting (a public dairy) can care for the herd   // stalls the owner removed: placing one again is free
    public List<Donor> Donors { get; set; } = new();
    public DairyTank? Tank { get; set; }
    public BellInfo? Bell { get; set; }
    public float PayBonus { get; set; } = 1f;
    public ContractInfo? Contract { get; set; }
    public List<string> FeedBin { get; set; } = new() { "hay" };       // feed types farmers can give from the dairy's bin
    public List<FeedBinOffer> FeedBinShop { get; set; } = new();      // every feed type, its dairy level and fund price
    public long PumpUntil { get; set; }                                // the Velvet pump runs until this (unix seconds)
    public int PumpCost { get; set; } = 2500;
    public int PumpLevel { get; set; } = 5;
    public int PumpMinutes { get; set; } = 120;
    public List<string> Lab { get; set; } = new();                    // Experimental lab discoveries this dairy has made

    public float LevelProgress => NextXp is { } n && n > LevelXp ? Math.Clamp((Xp - LevelXp) / (float)(n - LevelXp), 0, 1) : 1;
    public int TierPrice(int tier) => tier >= 0 && tier < TierPrices.Count ? TierPrices[tier] : 0;
}

/// <summary>The dairy's milk tank: milk members pumped at its stalls, by grade.</summary>
public sealed class DairyTank
{
    public List<float> ByGrade { get; set; } = new();
    public float Total { get; set; }
    public List<Pumper> Pumpers { get; set; } = new();
    public float Seed { get; set; }              // the dairy's seed tank (bulls' seed, in oz)
    public List<Pumper> SeedPumpers { get; set; } = new();
}

/// <summary>The weekend milk contest (Saturday and Sunday, UTC): pumping into the tank also fills the contract.</summary>
public sealed class ContestInfo
{
    public bool On { get; set; }
    public long Start { get; set; }
    public long End { get; set; }
    public List<Pumper> Top { get; set; } = new();
    public Pumper? LastChampion { get; set; }
}

public sealed class Pumper
{
    public string Name { get; set; } = "";
    public float Oz { get; set; }
}

public sealed class Donor
{
    public string Name { get; set; } = "";
    public int Coins { get; set; }
}

public sealed class LeaderboardReply
{
    public string Week { get; set; } = "";
    public List<LeaderRow> Dairies { get; set; } = new();
}

public sealed class LeaderRow
{
    public int Rank { get; set; }
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsPublic { get; set; }
    public string WorldName { get; set; } = "";
    public int Level { get; set; }
    public int WeekXp { get; set; }
    public bool Mine { get; set; }
}

/// <summary>This week's creamery contract for the dairy.</summary>
public sealed class ContractInfo
{
    public string Week { get; set; } = "";
    public int OzNeed { get; set; }
    public float OzDone { get; set; }
    public int MinGrade { get; set; }
    public int RewardXp { get; set; }
    public int RewardFund { get; set; }
    public int EarnedXp { get; set; }     // what it pays if the week ends now (the share delivered)
    public int EarnedFund { get; set; }
    public bool Completed { get; set; }
    public List<Pumper> Shippers { get; set; } = new();
    public ContestInfo? Contest { get; set; }

    public float Left => Math.Max(0, OzNeed - OzDone);
    public float Progress => OzNeed > 0 ? Math.Clamp(OzDone / OzNeed, 0, 1) : 0;
}

public sealed class ShipReply
{
    public int Shipped { get; set; }
    public float OzDone { get; set; }
    public int OzNeed { get; set; }
    public bool Finished { get; set; }
}

public sealed class TakeReply
{
    public Allowance? Allowance { get; set; }   // what's left of a farmer's milk for today
    public int Oz { get; set; }
    public int Grade { get; set; }
    public float Left { get; set; }
}

public sealed class HandPayReply
{
    public int Coins { get; set; }
}

public sealed class RolesReply
{
    public List<string> Roles { get; set; } = new();
    public bool Asked { get; set; }    // farmer for someone else: they were asked, and are one once they accept
}

public sealed class FundReply
{
    public int Fund { get; set; }
}

public sealed class MyDairyInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsPublic { get; set; }
    public bool ShowOwner { get; set; }
    public string HouseId { get; set; } = "";
    public uint World { get; set; }
    public string WorldName { get; set; } = "";
    public string District { get; set; } = "";
    public int DistrictKind { get; set; }
    public int Ward { get; set; }
    public int Plot { get; set; }
    public int Room { get; set; }
    public VelvetDairy.Game.DairyArea? Area { get; set; }
    public VelvetDairy.Game.DairyArea? PrivateArea { get; set; }   // members only: the dairy's private place (a home or apartment)
}

public sealed class BotMilkReply
{
    public float Oz { get; set; }
    public bool Seed { get; set; }
    public int Coins { get; set; }
}

public sealed class FeedBinOffer
{
    public string Item { get; set; } = "";
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public int Price { get; set; }
}

public sealed class YouInfo
{
    public string Id { get; set; } = "";
    public string Role { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public bool IsOwner { get; set; }
    public Allowance? Allowance { get; set; }   // a farmer's tank rules today (none for the owner)
}

/// <summary>The owner's tank rules for farmers: oz a day (-1: no limit), where their milk may go, whether they deliver seed.</summary>
public class TankRule
{
    public float MilkDay { get; set; } = -1;
    public float SeedDay { get; set; } = -1;
    public bool ToContract { get; set; } = true;
    public bool ToOrders { get; set; } = true;
    public bool ToDrops { get; set; } = true;
    public bool SeedDrops { get; set; }
}

/// <summary>A farmer's tank rule, and what's left of it today (-1: no limit).</summary>
public sealed class Allowance : TankRule
{
    public float MilkUsed { get; set; }
    public float SeedUsed { get; set; }
    public float MilkLeft { get; set; } = -1;
    public float SeedLeft { get; set; } = -1;
}

public sealed class TankRulesReply
{
    public TankRule Defaults { get; set; } = new();
    public List<FarmerRule> Farmers { get; set; } = new();
    public string Today { get; set; } = "";
    public List<TankLogLine> Log { get; set; } = new();
}

public sealed class FarmerRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public TankRule? Rule { get; set; }   // null: the rule for every farmer
}

public sealed class TankLogLine
{
    public string Day { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public float Milk { get; set; }
    public float Seed { get; set; }
}

public sealed class MemberInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string World { get; set; } = "";
    public string Role { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public bool IsOwner { get; set; }
    public bool Online { get; set; }
    public long LastSeen { get; set; }      // unix seconds their plugin last checked in (0 = never)
    public string Version { get; set; } = "";   // their plugin version, as of their last check-in
    public bool Guest { get; set; }             // visiting from another dairy (not a member)
    public bool Here { get; set; }              // in this dairy right now (the server's view of where they are)
    public float? QuotaOz { get; set; }         // cow quota a farmer or the owner typed in (oz of milk a day); null = the default
    public float? BullQuotaOz { get; set; }     // bull quota (oz of seed a day)
    public long MuskUntil { get; set; }         // wearing Velvet musk until this (unix seconds)

    public List<string> AllRoles => VelvetDairy.Game.Roles.From(Roles, Role);
    public bool Has(string role) => AllRoles.Contains(role);
    public string RoleText => VelvetDairy.Game.Roles.Text(AllRoles);
    public MemberStatus? Status { get; set; }
}

/// <summary>What a member's plugin shares with their own dairy.</summary>
public sealed class MemberStatus
{
    public float Milk { get; set; }
    public float Cap { get; set; }
    public int Grade { get; set; }
    public bool Spoiled { get; set; }
    public bool InDairy { get; set; }
    public int Level { get; set; }          // cow level
    public int FarmerLevel { get; set; }
    public int BullLevel { get; set; }
    public bool Crown { get; set; }         // a crown next to their name in the member list
    public int Seed { get; set; }           // a bull: seed output for his next breeding (20 to 100; 0 = not a bull)
    public string Preg { get; set; } = "";  // a cow: pregnancy stage from Corruption (first, second, third), or empty
    public string PregFather { get; set; } = "";
    public string BreedOk { get; set; } = "";      // a cow: the bull from another dairy she allowed to breed her this scene
    public bool AskBreed { get; set; }             // a cow: her dairy's bulls ask before breeding her too
    public string GuestAt { get; set; } = "";      // a guest: the public dairy they're visiting   // a pregnant cow: the father's name (from Corruption), so he can see it
    public float SeedOz { get; set; }       // a bull: seed waiting to be milked
    public string SgHand { get; set; } = "";  // a cow and a bull: how Slappy & Grabby hand milks them ("grab" breasts, or "stroke")
    public float SeedCap { get; set; }      // a bull: what his vials hold (0 = not a bull)
    public int SeedGrade { get; set; }
    public bool SeedSpoiled { get; set; }
    // For a scan: what speeds them up now, their bred bonus, when a cow can be bred again, and who may scan them
    public List<ScanBonus> Bonuses { get; set; } = new();
    public float Speed { get; set; }
    public string BredBy { get; set; } = "";
    public float BredPct { get; set; }
    public long BredUntil { get; set; }
    public long BreedWait { get; set; }
    public string Scan { get; set; } = "anyone";
    public long W { get; set; }                         // when the server last stored this (unix seconds)
    public List<int> Needs { get; set; } = new();       // minutes left on Fed, Watered, Comfy, Happy
    public List<float> NeedPct { get; set; } = new();   // the bonus each of those gives (0.04 = +4%)
    public bool Bot { get; set; }                       // a dev server test bot (no character in the game world)
    public bool StudTonic { get; set; }          // a bull who had a Stud draught: his next breeding is stronger
    public string Breeding { get; set; } = "";   // both cow and bull: the scene partner (Name@World) they chose to breed this scene
    public int Quality { get; set; }        // milk quality score (cows)
    public int TotalOz { get; set; }        // all the milk they've ever given
    public List<string> Emotes { get; set; } = new();   // the emotes this cow's farmers milk her with
    public string HandBy { get; set; } = "";            // the farmer milking her right now, if any
    public bool AnyEmote { get; set; } = true;          // any looping emote milks them (not only their list)
    public string Milking { get; set; } = "";           // a farmer: the cow they pressed Milk on right now
    public bool Ask { get; set; }                       // a cow who presses Allow before each hand milking
    public string Refused { get; set; } = "";           // a cow: the farmer they just told "Not now"
    public long TreatAt { get; set; }                   // a cow: when she can have her next treat (unix seconds)
}

public sealed class ScanBonus
{
    public string N { get; set; } = "";
    public float P { get; set; }   // percent: +15 is 15% faster, -50 half speed
}

/// <summary>Who's at a dairy right now (Dairies list > Who's here).</summary>
public sealed class HereReply
{
    public string Dairy { get; set; } = "";
    public List<HerePerson> People { get; set; } = new();
    public int Hidden { get; set; }   // there, but they don't share (scan setting) or aren't in a dairy
    public long Now { get; set; }
    public float TankMilk { get; set; }
    public float TankSeed { get; set; }
    public int Stalls { get; set; }
}

public sealed class HerePerson
{
    public string Name { get; set; } = "";
    public string World { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public bool Member { get; set; }      // a member of this dairy (else visiting, from From)
    public string From { get; set; } = "";
    public int CowLevel { get; set; }
    public int BullLevel { get; set; }
    public int FarmerLevel { get; set; }
    public string Preg { get; set; } = "";
    public long BredUntil { get; set; }
    public long BreedWait { get; set; }
}

/// <summary>A scan of another player: their dairy and status, or why it can't be seen.</summary>
public sealed class ScanReply
{
    public bool Found { get; set; }
    public bool Hidden { get; set; }
    public string Why { get; set; } = "";
    public string Name { get; set; } = "";
    public string World { get; set; } = "";
    public string Dairy { get; set; } = "";
    public string Role { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public bool Online { get; set; }
    public string Version { get; set; } = "";
    public long Now { get; set; }
    public MemberStatus? Status { get; set; }
}

public sealed class StallInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    private int tier = 1;
    public int Tier { get => tier; set => tier = Math.Clamp(value, 1, 4); }   // kept in range (it picks from the tier tables)
    public long CleanUntil { get; set; }   // unix seconds; a farmer cleaned it and it's fresh until then (0 = not fresh)
    public long? CleanAgain { get; set; }  // when it can be cleaned again (0: now). Older servers don't say
    public bool? Used { get; set; }        // used (milked or bred on) since its last clean. Older servers don't say
    public bool Breed { get; set; }        // a breeding stall: it breeds cows instead of milking
    public int Loaded { get; set; }        // breedings a farmer or the owner loaded into it (3 oz of seed each)
}

public sealed class ShelfItem
{
    public string Item { get; set; } = "";
    public string Name { get; set; } = "";
    public int Qty { get; set; }
    public int Price { get; set; }
    public int Min { get; set; }
    public int Max { get; set; }
}

public sealed class ShelfReply
{
    public List<ShelfItem> Items { get; set; } = new();
}

public sealed class ShelfBuyReply
{
    public int Price { get; set; }
    public string Baker { get; set; } = "";
}

public sealed class CleanReply
{
    public long Until { get; set; }
}

public sealed class SentInvite
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
}

public sealed class OrdersReply
{
    public List<BuyOrder> Orders { get; set; } = new();
}

public sealed class BuyOrder
{
    public long Id { get; set; }
    public string DairyId { get; set; } = "";
    public int Oz { get; set; }
    public int MinGrade { get; set; }
    public int Coins { get; set; }
    public long Expires { get; set; }
    public string DairyName { get; set; } = "";   // board only
    public bool DairyPublic { get; set; }          // board only: can also be delivered in person for a bonus
}

public sealed class InboxReply
{
    public List<InboxItem> Items { get; set; } = new();
}

public sealed class InboxItem
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public int Coins { get; set; }
    public float Oz { get; set; }
    public int Grade { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>Stalls of one tier the owner removed and kept: the next ones placed go up free, at this tier.</summary>
public sealed class StallSpare
{
    public int Tier { get; set; }
    public int N { get; set; }
}

public sealed class AddStallReply
{
    public string Id { get; set; } = "";
    public int Tier { get; set; } = 1;
    public bool Free { get; set; }
}

public sealed class IdReply
{
    // Dairies and stalls have text ids, orders and invites have number ids
    public System.Text.Json.JsonElement Id { get; set; }

    public string IdText => Id.ValueKind == System.Text.Json.JsonValueKind.Number ? Id.GetRawText() : Id.GetString() ?? "";
}

public sealed class AcceptReply
{
    public string Dairy { get; set; } = "";
    public string Role { get; set; } = "";
    public string? Left { get; set; }
}

/// <summary>A public dairy you're visiting as a farmer: its herd there now, its feed bin and stalls (to care for them).</summary>
public sealed class VisitHerd
{
    public string Dairy { get; set; } = "";
    public bool Care { get; set; }                   // its owner lets visiting farmers care for the herd
    public List<MemberInfo> Members { get; set; } = new();
    public List<string> FeedBin { get; set; } = new();
    public List<StallInfo> Stalls { get; set; } = new();
}

public sealed class CoolerReply
{
    public int Filled { get; set; }
    public int Bottles { get; set; }
    public float Tank { get; set; }
}

/// <summary>A dairy asking for deliveries: Asked = turned on by the owner or a farmer; Auto = by itself (contract behind, seed low).</summary>
public sealed class DairyNeeds
{
    public bool Milk { get; set; }
    public bool Seed { get; set; }
    public bool MilkAuto { get; set; }
    public bool SeedAuto { get; set; }
    public bool MilkAsked { get; set; }
    public bool SeedAsked { get; set; }
}

public sealed class NeedsReply
{
    public DairyNeeds Needs { get; set; } = new();
}

public sealed class SeedDropReply
{
    public int Coins { get; set; }
    public int Fund { get; set; }
    public float Oz { get; set; }
    public bool Needed { get; set; }
    public string Dairy { get; set; } = "";
    public float Tank { get; set; }
}

public sealed class DiscordLinkReply
{
    public string Url { get; set; } = "";
}

public sealed class DiscordStatus
{
    public bool Linked { get; set; }
    public string Name { get; set; } = "";
    public string Page { get; set; } = "";
}

public sealed class DropReply
{
    public bool Needed { get; set; }                 // they needed milk: the pay had 50% more
    public int Coins { get; set; }
    public int Fund { get; set; }
    public int Oz { get; set; }
    public string Dairy { get; set; } = "";
    public int Left { get; set; }
    public int Cap { get; set; }
}

public sealed class FillReply
{
    public int Coins { get; set; }
    public int Bonus { get; set; }      // extra for delivering in person
    public bool InPerson { get; set; }
    public int Oz { get; set; }
    public string Dairy { get; set; } = "";
}

public sealed class NetworkFile
{
    public string Api { get; set; } = "";
}

public sealed class ErrorReply
{
    public string Error { get; set; } = "";
}

public sealed class PantryReply
{
    public Dictionary<string, int>? Items { get; set; }
}

// ----- Cloud backup and restore -----

public sealed class BackupPutReply
{
    public bool Ok { get; set; }
    public long Saved { get; set; }
    public bool Skipped { get; set; }
    public bool Kept { get; set; }     // the server kept a backup with more progress (this save was reset)
}

public sealed class BackupReply
{
    public bool Found { get; set; }
    public string Save { get; set; } = "";
    public long Saved { get; set; }
    public string Prev { get; set; } = "";
    public long PrevSaved { get; set; }
    public int Memberships { get; set; }
}

public sealed class RestoreAvailableReply
{
    public bool Available { get; set; }
    public long Saved { get; set; }
    public bool HasSave { get; set; }
}

public sealed class RestoreStartReply
{
    public string Code { get; set; } = "";
    public long Expires { get; set; }
}

public sealed class RestoreCheckReply
{
    public bool Ok { get; set; }
    public string Why { get; set; } = "";
    public string NetId { get; set; } = "";
    public string Save { get; set; } = "";
    public long Saved { get; set; }
    public string Prev { get; set; } = "";
    public long PrevSaved { get; set; }
}

public sealed class OkReply
{
    public bool Ok { get; set; }
}

/// <summary>The dairy's feeding bell: who rang it last and when it can ring again (unix seconds).</summary>
public sealed class BellInfo
{
    public string By { get; set; } = "";
    public long At { get; set; }
    public long ReadyAt { get; set; }
}

public sealed class BreedStallReply
{
    public bool Ok { get; set; }
    public float Oz { get; set; }
    public int Loaded { get; set; }     // breedings left in the stall
    public string Bull { get; set; } = "";
}

public sealed class SeedSale
{
    public long Id { get; set; }
    public string Dairy { get; set; } = "";
    public float Oz { get; set; }
    public float Sold { get; set; }
    public int Price { get; set; }
}

public sealed class SeedMarketReply
{
    public List<SeedSale> Sales { get; set; } = new();
    public List<SeedSale> Mine { get; set; } = new();
    public float Tank { get; set; }
    public int Fund { get; set; }
    public bool IsOwner { get; set; }
}

public sealed class SeedBuyReply
{
    public bool Ok { get; set; }
    public int Oz { get; set; }
    public int Cost { get; set; }
    public float Tank { get; set; }
}

public sealed class StallLoadReply
{
    public bool Ok { get; set; }
    public int Loaded { get; set; }
    public float Tank { get; set; }
    public float Returned { get; set; }
}
