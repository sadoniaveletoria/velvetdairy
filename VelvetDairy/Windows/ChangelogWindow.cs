using System;
using System.Linq;
using System.Numerics;
using VelvetDairy.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace VelvetDairy.Windows;

/// <summary>
/// What's new: pops up once after an update with the changes since the version you last saw.
/// "/milkers changes" opens it any time with the full list.
/// </summary>
public sealed class ChangelogWindow : Window
{
    private readonly Plugin plugin;
    private readonly Fonts fonts;
    private Version shownFrom = new(0, 0, 0, 0);
    private bool checkedThisSession;

    private sealed record Entry(string Version, string Title, string[] Notes);

    /// <summary>Newest first. Write these for players: what changed for them, not how.</summary>
    private static readonly Entry[] Entries =
    {
        new("0.9.99.36", "Safer saves and fixes", new[]
        {
            "If the settings file can't be read, it's kept aside instead of being written over, and each character's progress comes back from its backup when they log in.",
            "An error in the game can no longer stop your progress being saved every minute.",
            "Slappy & Grabby's animation, your milk command and Corruption's forced creampies are ended properly when Eorzea Milkers unloads or updates, or you switch characters.",
            "Milking with an emote stops (without counting as milking them empty) when the cow or bull logs out, zones or walks away.",
            "The feeding bell no longer brings back a treat bonus that had already run out.",
            "The daily reset follows the server's clock, and changing your PC's date can't give you another fresh day.",
            "Lalafell characters are kept out everywhere (backup setup, the network, the walkthrough, invites and the right-click menu).",
            "Block players: right-click > Eorzea Milkers > Block, or Block on a milking or breeding request. They can't milk, breed, groom, feed, musk or invite you. Unblock in Settings > Blocked players.",
            "Cows: new setting \"My dairy's bulls can breed me without asking\" (Today > Cow). Turn it off and your own dairy's bulls get the same Allow pop-up as outside bulls.",
            "Ask first now covers Slappy & Grabby too: a farmer's stroke only counts as milking once you press Allow.",
            "The farmer's milk command can only run Slappy & Grabby commands now (other plugins' commands could move your character). The Stop command is checked too.",
            "Herd Care: the Milk button turns into Stop while you milk someone, and is greyed out for cows who are empty or spoiled. Pressing Milk on someone else stops the first one properly.",
            "If a cow presses Allow after you walked away, the command no longer fires on whoever you have targeted.",
            "Breeding: two cow-and-bull players from different dairies can use the Breed button once both pressed Allow. Bulls don't get xp for a cow who's still waiting to be bred again. Breeding stalls count toward times bred, and show 2 oz once your lab has Fertile culture.",
            "\"You're pregnant!\" no longer repeats after logging in, and \"Ready to be bred\" shows after a Stud draught or ribbon too.",
            "Visit asks once more before Lifestream moves your character.",
            "The stats website only lists players in public dairies who allow scans.",
            "A character's invites now only go to the install that plays it. If you moved to a new PC and see \"linked to another install\" on the Dairy page, restore with /milkers restore.",
        }),
        new("0.9.99.35", "Shelf treats balanced by level", new[]
        {
            "Baked and lab treats now get better the later they unlock: from about +10% (cheese, level 1) up to about +55% (Velvet wedding cake, level 100). Butter cookies no longer beat most late treats.",
            "The flat +30% milk boost on cheese, butter cookies, cream buns, honey cream cake, velvet tart and midnight truffles is gone; their bonuses were raised or lowered to fit their level instead.",
            "Eating a shelf treat yourself gives its whole bonus (every bar it fills, added up) for 20 minutes, as its description says, instead of only its biggest part for 10.",
        }),
        new("0.9.99.34", "Breeding decided by Slappy & Grabby", new[]
        {
            "Two players who are both cow and bull, with Slappy & Grabby: whoever is inside the other breeds them. No Breed button.",
            "In a pussy it always counts. In an ass it counts only when that partner's Corruption body is set to penis (no pussy); for a pregnancy that way they also turn on Corruption's \"Anal creampies can get me pregnant\".",
            "Without Slappy & Grabby's DPS (or for oral, hands or two pussies), the Breed button still decides.",
            "The mini HUD shows who's breeding whom during a scene (\"Breeding Rayla\", \"Bred by Rayla\", \"Nobody breeding yet\") instead of the arousal bar, ahead of \"Full, get milked\".",
        }),
        new("0.9.99.31", "Slappy & Grabby fixes", new[]
        {
            "Farmers milking with a command (Grab Tits) now use it on cows who are bulls too, unless they picked a stroke. Before, they got the stroke.",
            "Stroking someone in Slappy & Grabby no longer milks you at the same time: only your own in their hand milks you.",
            "Herd Care says what Milk does: your command on cows, Slappy & Grabby's stroke on bulls, or your emote.",
        }),
        new("0.9.99.29", "Slappy & Grabby settings", new[]
        {
            "Slappy & Grabby is in the \"Works with\" list (and the helper notice), with its repository link.",
            "Settings > Slappy & Grabby: whether it's ready, a setting for bulls (the stroke) and one for cows (the milking). If you're a cow and a bull, pick breasts (a grab) or a stroke (a male cow). The grab comes once Slappy & Grabby lets other plugins start it; until then it's the stroke.",
            "Bulls: a farmer stroking you in Slappy & Grabby is a hand milking of your seed by itself. No Milk button, no /beesknees. It ends when you're empty or the stroke stops.",
            "Farmers: Herd Care > Animation can milk cows with a plugin command instead of an emote, like Slappy & Grabby's Grab Tits (/slappy grabtits). Milk targets the cow, runs it, and runs the stop command when she's empty. Only plugin commands can be used, so nothing goes to chat.",
            "Farmers with Slappy & Grabby: Milk on a bull starts Slappy & Grabby's stroke, with no emote at all. Slappy & Grabby asks the bull if they haven't allowed you; it stops when they're empty.",
        }),
        new("0.9.99.28", "A new layout for the main window", new[]
        {
            "The main window keeps its paper cards, colours and wallpaper, with a new layout: a slim header with your dairy, role chips, the week's contract, who's online and your coins, and a wider sidebar.",
            "Buttons, tabs and the page you're on in the sidebar are glossy bubble buttons now (on the HUD too).",
            "Every page scrolls as a whole now, and cards are as tall as what's in them: no more small boxes that scroll on their own.",
            "One row of tabs per place, next to its title. Market's Creamery pages are Market tabs of their own: Shop, Pantry, Your pay, Deliveries, Seed market and Season.",
            "Today: Care is a short list (drink, the milk cooler, then what you have to eat) with the rest a click away in the Pantry. The big total tiles are gone; their numbers sit in a side card or a short strip.",
        }),
        new("0.9.99.24", "Slappy & Grabby", new[]
        {
            "Hand milking plays Slappy & Grabby's animations when you both have it (as pairs, with its DPS on): a bull being hand-milked gets a stroke in the farmer's hand. Slappy & Grabby asks the farmer first, its own way.",
            "Cows get Slappy & Grabby's milking as soon as it lets other plugins start it. Turn it off in Settings: \"Hand milking plays Slappy & Grabby's animations\".",
        }),
        new("0.9.99.23", "Balance: levels, pay and deliveries", new[]
        {
            "Levels take longer: about 7 months to reach 100 for a dedicated player (it was about 4), and level 30 in about two weeks. Your levels stay where they are: your xp moved to the new curve.",
            "A cow who's also a bull gets half pay for each quota (and its overtime): two roles aren't twice the pay.",
            "The daily delivery limit grows 2 oz a farmer level now (128 at level 50, 228 at 100), and a dairy only asks for milk by itself once its contract is 25% behind.",
        }),
        new("0.9.99.22", "Milkers Stats and dairies in need", new[]
        {
            "Milkers Stats is the network's new website: leaderboards (this week's top cows and bulls, all-time milk, seed, coins, calves, levels and more), dairies and players, with search. Settings > Open Milkers Stats.",
            "Players in public dairies show there; private dairies and their players don't. Your lifetime totals show on the leaderboards.",
            "Settings > Link my Discord: sign in to Milkers Stats with Discord and \"My stats\" shows everything about your character, private dairies too. (This replaces 0.9.99.21's \"Others can see my lifetime stats\" choice.)",
            "Dairies can ask for milk or seed: the Dairy tab, under the fund (owners and farmers). It also turns on by itself while the week's contract is behind (milk) or a breeding stall's seed tank is under 15 oz (seed). The dairy list and Milkers Stats show it.",
            "Delivering milk or seed to a dairy that needs it pays 50% more (the Grand Creamery pays, not them).",
            "Home dairy: if you're in more than one dairy, only your home dairy pays you weekly awards and a contract share (you still help the others). It's the one you own, else the first you joined; change it under Dairy > Your dairies > Make home, once a week.",
            "Tank rules (Dairy tab, owners): how much milk farmers may take from the tank a day, how much seed they may use (musk, breeding stalls, the season, the lab, deliveries), and where their milk may go (the contract, orders, drop-offs). One rule for every farmer, and any farmer can have their own. The tank log shows who took what this week. Farmers see their rules on the Dairy tab.",
            "Farmers can deliver seed now (once the owner allows it in Tank rules): stand in another dairy, Market > Creamery > Deliveries > Deliver seed. It comes from your dairy's seed tank, pays 5 times milk's delivery pay an oz, and an oz counts as 5 oz of milk toward your daily delivery limit.",
        }),
        new("0.9.99.21", "Getting ready for Milkers Stats", new[]
        {
            "Milkers Stats is coming: a searchable stats page for dairies and players that opens inside the Milkers Discord. It's being tested now.",
            "Settings has a new choice, \"Others can see my lifetime stats on Milkers Stats\" (off by default). Your name, dairy, roles, levels and this week's milk show there either way; turning it on adds your lifetime totals.",
        }),
        new("0.9.99.20", "Breeding counts on the Cow and Bull tabs", new[]
        {
            "The Bull tab shows how many cows you've bred today and in all time, under Breeding output.",
            "The Cow tab shows how many times you've been bred today and in all time, and how many calves you've had, under Breeding and pregnancy.",
        }),
        new("0.9.99.19", "Visiting farmers can help", new[]
        {
            "Farmers visiting a public dairy can care for its herd: in Herd Care they see its cows and bulls there and can groom, water and feed them from that dairy's feed bin, and they can clean its stalls (Farmer > Clean the stalls). The visiting farmer gets the farmer xp; the dairy they help gets the dairy xp.",
            "Owners of a public dairy can turn it off: Dairies > your listing, \"Visiting farmers can care for our herd\" (on by default).",
        }),
        new("0.9.99.18", "The milk cooler", new[]
        {
            "Every dairy has a milk cooler that holds 20 bottles. Farmers and the owner fill it from the dairy's milk tank in the Kitchen (8 oz a bottle, +2 farmer xp each).",
            "Cows and bulls drink a bottle from it to feed themselves, free: Fed +8%, the same as the plainest feed. It's the one way to feed yourself that costs nothing. Find it in Care and on Today.",
            "Today's care row fits three cards in a small window (Drink, the milk cooler, then your treats), and keeps the milk cooler showing when only two fit.",
        }),
        new("0.9.99.16", "Removed stalls are kept", new[]
        {
            "When the owner removes a stall, the dairy keeps it: the next stall placed goes up free, at the tier it had (the best kept one first). Dairy > Stalls says how many you have kept, and the Add button says when it's free. To move a stall instead, sit on the new seat and press Move here on it.",
        }),
        new("0.9.99.15", "More ways for cows and bulls to earn", new[]
        {
            "Overtime: milk you give past your daily quota pays 2 coins an oz (times your grade, wearables and dairy level), up to 100 oz more a day, paid as you're milked. Bulls get the same for seed (about 12 coins a seed oz, up to 17 oz past it). The quota card on Today shows your overtime.",
            "Contract share: when your dairy finishes its weekly contract, the cows and bulls who gave milk or seed in the dairy that week share 2 coins for every oz of the contract, by how much each gave.",
            "Weekly awards: when a new week starts, the three cows who gave their dairy the most milk win 300, 200 and 100 coins (at least 20 oz), and the bull who gave the most seed wins 200 (at least 3 oz). Everyone in the dairy hears who won.",
        }),
        new("0.9.99.14", "Prices that match the pay", new[]
        {
            "Everything in the Shop's Feed & treats costs about half what it did, to match cow pay since 0.9.99 (the daily quota): fresh clover 8, salt lick 10, cream clover 18, cream biscuit 15, golden alfalfa 40, star clover 100, pump drops and udder balm 30, the tonics 75, bull foods and wheat grain too.",
            "The dairy shelf's prices are halved as well (a velvet tart is 80 by default, at most 300), and a price an owner set higher than the new most is held to it.",
        }),
        new("0.9.99.13", "Drop any of your roles", new[]
        {
            "You can drop any of your own roles any time, farmer included (Dairy > Overview, hold Shift and click Remove). Your progress in it is kept. Only the owner can take a role away from someone else.",
        }),
        new("0.9.99.12", "Being a farmer is asked, not given", new[]
        {
            "When a farmer or the owner makes someone in the dairy a farmer, that person is asked first: they get a pop-up and an invite on the Network tab to accept or decline. They're only a farmer once they accept.",
        }),
        new("0.9.99.11", "Lists that fit a smaller window", new[]
        {
            "Fixed text running under the buttons in lists (Dairies on the Network, Herd Care and others) when the window isn't very wide: the text wraps in its own column, and on a narrow window the buttons move underneath it.",
            "The quota card on Today grows to fit its words, so a long pay line (with a bull quota too) no longer runs into the Claim and Your pay buttons.",
        }),
        new("0.9.99.10", "Catalysts that are worth making", new[]
        {
            "Each lab catalyst adds different research now, by how much work it took: 40 oz of milk adds 1 to 2, 3 butter 2 to 3, and 3 flour 2 to 4 (about 13, 8 or 7 experiments a find). The Kitchen shows each one's range.",
        }),
        new("0.9.99.9", "The lab uses more seed", new[]
        {
            "Each experiment in the Experimental lab takes 4 oz of seed from the dairy's seed tank instead of 2 (plus its catalyst, as before), so a find uses about 40 oz of seed.",
        }),
        new("0.9.99.8", "Smaller weekly contracts", new[]
        {
            "The weekly contract is smaller: 60 oz for each cow or bull who played in the last week, plus 20 oz a dairy level (200 to 1,500 oz, about 4 trips with the biggest farmer tank). It pays the same per oz. This week's contract shrinks to 1,500 oz if it was bigger.",
        }),
        new("0.9.99.7", "Cleaning stalls: once they've been used", new[]
        {
            "A stall can be cleaned every 2 hours, and only once a cow or bull has been milked (or bred) on it since its last clean. Herd Care shows when each stall can be cleaned again, or that it hasn't been used yet.",
        }),
        new("0.9.99.6", "Musk: what it costs", new[]
        {
            "The Musk button's tooltip always says it uses 5 oz of seed from the dairy's seed tank, even while it's greyed out (it says why first).",
            "Putting musk on someone now says how much seed it used and how much is left in the seed tank.",
        }),
        new("0.9.99.5", "The lab takes its time", new[]
        {
            "Each farmer can run one experiment in the Experimental lab every 30 minutes. The Kitchen shows when your next one is ready. More farmers in a dairy means faster research.",
            "Catalysts cost more: 40 oz of milk from your jugs, or 3 butter or 3 flour from the dairy pantry (3 butter is 48 oz of milk churned, so it's never the cheap way round).",
        }),
        new("0.9.99.4", "Herd Care: Feed greys out when it can't help", new[]
        {
            "The Feed button in Herd Care is greyed out (hover it to see why, like \"can be fed again in 8m\") when the feed bin can't feed them yet and no treat on the dairy shelf would do anything for them. If only a treat would work, it stays lit and says so.",
        }),
        new("0.9.99.3", "Hand milking back as it was", new[]
        {
            "Undid 0.9.99.1's hand milking changes: they swapped the Milk button's emote for players who use emotes through other plugins. The Milk button does your own pick again, exactly as before.",
        }),
        new("0.9.99.2", "Velvet pump news", new[]
        {
            "When a public dairy turns on its Velvet pump, everyone on the network gets a notice (with how long it runs), so you can go milk there while it's on. Members of a private dairy hear about their own. Turn it off in Settings: \"Tell me when a dairy turns on its Velvet pump\".",
            "The Dairies list shows \"Velvet pump running\" and the time left on any dairy whose pump is on.",
            "The feeding bell now fills the bar you pick (Fed, Watered, Comfy or Happy) as well as adding its bonus on top. Any bonus that bar already had stays.",
        }),
        new("0.9.99.1", "Hand milking: emotes your character doesn't have", new[]
        {
            "Fixed hand milking never flowing when the farmer's character hasn't unlocked the Milk button's emote (/beesknees by default). The game ignored it and the milking quietly ended. Now the Milk button uses an emote your character has: your own pick if it's unlocked, else /beesknees, else sitting on the ground. Herd Care says when it had to swap.",
            "If the emote still doesn't start, you get a message, and you have 20 seconds to start any looping emote on the cow yourself (like /balldance); it still counts.",
            "Being milked by hand, your HUD and Today say why milk isn't flowing right now: the farmer isn't targeting you, is too far, isn't in a looping emote, or hasn't pressed Milk on you yet.",
        }),
        new("0.9.99", "The big dairy update: quotas, farmers, the feed bin, the lab and the Breeding season", new[]
        {
            "A new layout: six places down the side instead of nine tabs. Today (your quota as a ring with Claim, your bottles, care, how you're doing, milking and goals, plus your Cow and Bull pages), Herd (the cows and bulls with you, chores, jugs and your Farmer page), Dairy, Market (Shop, Pantry and Creamery), Dairies and Progress. Settings and the Guide are at the bottom.",
            "Dairy > Overview shows the dairy's level, fund, tanks and the week's contract at a glance, a line of what each dairy level unlocks, and for the owner what the fund can buy next (the Velvet pump, the next feed for the bin, stalls).",
            "The mini HUD shows how long each bonus lasts (\"Fed 46m\") and a small bar for your quota. The − in its corner folds it down to a small pill (your quota ring and milk); the + opens it again. Once your quota is met, the HUD and the pill show your bonus speed (\"Bonus +71%\") instead. While you're being milked, your bottles card on Today turns into the milking.",
            "Pay works like a dairy now: you're paid for reaching your daily quota, not per ounce. A farmer or the owner types it in for each cow (1 to 50 oz of milk a day) and bull (0.1 to 8.5 oz of seed): more pays more. Claim it in Goals. Your grade, wearables and the dairy's level raise it. Daily goals pay 20 each and 40 for all four; \"Give 10 oz\" is now \"Spend 30 minutes in a dairy\".",
            "Bulls have their own bull quota in seed, much smaller than a cow's (someone who's both has both, set and paid separately). Farmers have no quota: they earn by delivering milk, hand milking and baking. Quotas belong to each dairy you're in.",
            "Creamery customer orders and visitor orders are gone. Instead, farmers drop milk off at any other dairy they visit (Creamery > Deliveries), no order needed: it goes into that dairy's tank, the Grand Creamery pays the farmer, and the farmer's own dairy fund gets 2 coins an oz. How much you can deliver to other dairies a day grows with your farmer level (30 oz at level 1, plus 5 a level). You can make 10 deliveries a day and drop off at each dairy once a day; filling a buy order counts as a delivery too.",
            "Hand milking has no daily limit for farmers any more.",
            "The daily reset is midnight Central time now (it was midnight UTC): quotas, goals, being tired and breeding output.",
            "Upgrades are free: bottles, bedding, troughs, bells, wearables and bull perks come with your level (Shop > Level rewards). Farmers still buy bigger farmer tanks (200 to 7,500; the biggest at farmer level 40).",
            "Smaller bottles, so getting milked stays part of every session: 8 oz to start, growing 2 oz at levels 5, 12, 20 and 40 (up to a 16 oz Velvet churn), with a 2nd bottle at level 10 and a 3rd (the most) at 30. Well cared for, they fill in about 45 minutes to 2½ hours. Seed vials stay a tenth of a bottle. Milk you already had over the new size stays until you're milked.",
            "Slower at the top: dairy levels need more XP the higher they go (level 20 now takes about 135,000 XP instead of 50,000), so big busy dairies don't race to 20 while small ones still move. No dairy loses a level it already has. The Experimental lab is slower too: 1 to 3 research an experiment, about 10 experiments a find.",
            "Small dairies can keep up: the weekly contract is sized to your dairy (120 oz for each cow or bull who played that week, plus 30 a dairy level), contracts pay 6 fund coins an oz instead of 4, the feed bin costs less (Sweet grain 1,500, Honey oats 4,000, Velvet blend 9,000, Golden mash 20,000) and the Velvet pump costs 1,000 instead of 2,500.",
            "Farmer XP rebalanced (farmers were leveling about twice as fast as cows): grooming 10, feeding from the bin or the shelf 5, watering 5, cleaning a stall 15, butter 6 and flour 3. Everything else (hand milking, jugs, baking treats, drop-offs, contracts, goals, the lab and musk) is the same, so a quiet dairy still has plenty of ways to level.",
            "Cooling mist (level 24) now works for bulls too: full seed vials keep 96 hours before they spoil.",
            "New uses for seed. Velvet musk (Herd Care > Musk, 5 oz from the seed tank): for an hour, every bit of farmer care on that cow or bull gives half as much again.",
            "The Breeding season (Market > Creamery > Breeding season): the first Friday to Sunday of every month, dairies pour seed into one meter for the whole network. At 100, 300 and 600 oz everyone's milk and seed is +3%, +6% and +10% until a week after it closes; the top three dairies get season titles on the Dairies list.",
            "The Experimental lab (Kitchen > Experimental lab, from farmer level 6): seed and a catalyst (butter, flour or milk) go into research, and nobody knows what it is until it's found. It's drawn at random from what your farmer level allows: 21 new shelf treats from level 6 to 100 (the first to give Comfy and Watered too, up to a Velvet wedding cake) or 7 rare finds: Lab mash, Musk oil, Fertile culture, Silk brushes (better grooming), Spring water (better water), Velvet bell rope (the bell lasts 20 min) and Pump oil (the pump runs 2½ hours). Finds are the whole dairy's.",
            "Shop, Pantry, Creamery, Dairies and Progress get the same summary tiles as Dairy > Overview: your coins, level and next reward, bottles, quotas, grade, drop-offs left, goals and more, at a glance.",
            "Bigger care bonuses, so a cow her farmers look after is fast: feed bin +8% (wheat grain) up to +25% (golden mash), farmer water +10% (the trough +6%), resting +6% (+10% with Plush bedding), grooming Happy +6% and Comfy +4%, baked treats Happy +10% to +18%, Contented +15%.",
            "Simpler bonuses: Fed, Watered, Comfy and Happy each last 20 minutes from when you get them, the same everywhere. You can't get the same bonus on top of one that's going (it's greyed out); only a bigger one takes over, with a fresh 20 minutes. The feeding bell always adds: its bonus goes on top of the bar you pick, for 15 minutes. Farmers can water the herd now (Watered +5%), and grooming gives a little Happy and a little Comfy. How you're doing shows your speed, those four and every other bonus you have with its %. Level rewards that made bars last longer now add a little % instead.",
            "Treats you buy yourself now give their own milk bonus for 10 minutes (20 for the better ones) and don't touch your bars: time on Happy comes from farmers grooming you, their baked treats and the feeding bell, which fills a bar right up. Playing alone off the network, treats still fill your bars.",
            "Farmers feed you now: your Fed bar comes from the dairy's feed bin (Herd Care > Feed), free and unlimited. The owner unlocks better feed with the fund (Dairy > Feed & pump). You still drink, rest and have treats yourself, but a farmer's baked treats are better than the ones you buy.",
            "New: the Velvet pump (dairy level 5, 1,000 from the fund): everyone's milk and seed +15% for 2 hours. Home pasture: +10% when you're milked in your own dairy.",
            "New in the Shop: Pump drops (+25% milk and seed for 30 min), Udder balm (your next 3 hand milkings give 20% more; no longer an upgrade), Second wind tonic (tire 2 hours later today, for everyone) and Churn oil (farmers' jugs fill twice as fast for an hour).",
            "Filling jugs takes time: 1 oz a second, staying in the dairy.",
            "Your quota shows on the mini HUD under your milk. The owner can feed from the feed bin too. Feed isn't eaten from your pantry on the network any more (no Eat button); playing alone off the network you still feed yourself.",
            "Dozing and falling asleep now only look at real key, mouse or controller input. A Corruption scene (which moves and emotes you, and posts emote lines as you) no longer keeps you awake while you're away. Support info says what last counted as you being there.",
            "Bulls: seed comes in faster at the lower grades (15% of milk speed at Grade C) and gives less xp per oz (breedings make up the rest).",
            "Dairy fund prices: new stalls 500, 2,000, 4,500, 8,000..., stall tiers 300, 1,000 and 2,500.",
            "No daily pay limit. The only brake is getting tired after 12 hours of milk a day.",
            "Metric: the contract's Ship button and the seed market's Buy and Sell buttons show litres and millilitres too.",
            "Hand milking: the farmer now sees the cow's or bull's milk going down every few seconds while milking them.",
            "Breeding stalls: the owner can switch any stall to breeding (Dairy > Stalls > Make it breed). Farmers and the owner load it (3 oz from the seed tank each, up to 5, +8 farmer xp); a cow who sits in it for 5 minutes is bred, with the same bonus as a scene but no pregnancy (that's only from a Corruption scene). Stall markers: green for milking, orange for breeding.",
            "The seed market (Creamery > Seed market): owners sell spare seed from the seed tank (coins go to the dairy fund) and buy other dairies' seed with the fund. Bulls fill the seed tank when they're milked.",
            "Milk and seed come in slower, and each ounce gives more xp to match. Each level makes you 2% faster (up to level 50). Grade makes you faster to milk and raises your pay, but no longer adds to the amount collected.",
            "Breed counters on your Stats: as a cow, how many times a bull has bred you; as a bull, how many cows you've bred.",
            "A farmer who isn't also a cow or bull no longer gets Fed, Watered, Comfy or Happy (those only speed up milk and seed).",
            "Herd Care only lists the cows and bulls in your dairy right now, while you're there too. Members shows \"In another dairy\" for someone in a different one.",
            "With \"Only while I'm in a dairy\" on, the HUD only shows in a dairy. Cows who are also bulls: while you're milked and the milk runs out, the HUD's numbers switch to your seed.",
            "Buy orders: type how much milk you want, up to 400 oz.",
            "Fixes: hand milking sometimes not starting, cleaning stalls showing the wrong state, warnings stacking up, and Dairy details showing an old \"there now\" count.",
        }),
        new("0.9.88.1", "Hand milking: all of it reaches the tank", new[]
        {
            "Fixed big milkings losing milk on the way to the dairy tank: anything over 120 oz in one go (a hand milking can be 700 oz) was dropped, so only 120 oz arrived. Now it goes in over the next few heartbeats. Seed had the same problem over 24 oz.",
        }),
        new("0.9.88", "Kitchen fixes", new[]
        {
            "Fill up in the Kitchen fills big farmer tanks in one go (it said \"Bad oz\" for more than 96 oz).",
            "The Bull role's descriptions are up to date now that bulls are live.",
            "The Kitchen fits a narrow window: recipe names are shorter (Butter cookies instead of Bake butter cookies) and are cut to fit beside their count, locked ones show the level they need on the right, and the Fill buttons move to the next line when there's no room.",
        }),
        new("0.9.87", "Cloud backup for your save, and fixes", new[]
        {
            "# IMPORTANT: protect your save",
            "Before you play, this update asks you to set up a cloud backup of your save. It takes a minute, once. Your save is then backed up on the Eorzea Milkers server every few minutes, so a new PC, a reinstall or a lost settings file never costs you your progress or your dairy.",
            "WARNING: if you choose \"Play without backups\", the network is turned off and NOTHING can be recovered if your save is ever lost. Your levels, coins, upgrades, pantry, and your place in your dairy are gone for good, and the developer can't restore them for you. Please keep backups on.",
            "Screenshot your recovery code and keep it private: anyone with it can sign in as you. If it gets out, press Make a new code in Backup and restore (/milkers restore) and the old one stops working.",
            "# Getting your save back",
            "On a new install, paste your recovery code in /milkers restore. Lost the code? Go to #restore-save in the Discord: it walks you through putting a code in your Lodestone Character Profile, verifies your character, and gives you a restore key to paste in. The plugin can also check the Lodestone itself.",
            "A brand new save offers the restore by itself when that character has played on another install. Your dairy, memberships and roles come back too.",
            "If a save ever fails its check and has to start over, it keeps your dairy, keeps the old save on your PC, and offers your cloud backup back.",
            "# Food, treats and the bell",
            "Food and treats are greyed out while the bars they fill are over an hour, so nothing gets used up for less than it says. The exception: a better treat still works, and its bigger bonus takes over (Cream clover's +8% becomes Star clover's +10%) without adding time. Its row warns you first.",
            "The feeding bell button is greyed out while it's on its hourly cooldown (\"Bell ready in 23m\", and hovering says who rang it), and while you're idle.",
            "# Other fixes",
            "The Kitchen shows how many of each the dairy already has on the shelf or in the pantry.",
            "Fill up in the Kitchen takes the last bit of the dairy tank (it said 5 oz but couldn't take it when the tank had 4.96).",
        }),
        new("0.9.82", "Feeding bell, weekend contest and bonuses that last in a dairy", new[]
        {
            "The feeding bell: farmers and the owner ring it from Herd Care (once an hour). Everyone in the dairy hears it, and each cow and bull picks a bar to fill right up, plus a 20 minute boost.",
            "Weekend milk contest, every Saturday and Sunday (UTC): milk pumped into your dairy's tank also fills the weekly contract. The Contract card shows the top pumpers and last weekend's champion.",
            "A dairy outdoors in a plot's yard shows its plot too (\"Empyreum, Ward 30, Plot 10 (outside)\"), and Visit takes you to that plot. It's added the next time the owner stands in their dairy.",
            "Breeding no longer waits 10 minutes into a scene: Corruption's arousal and climax decide when a breeding happens.",
            "A bar with more than an hour left is full enough: you can't eat, drink, be groomed or pick it at the feeding bell until it's under an hour.",
            "Weekly contracts are bigger: 1,500 oz at dairy level 1, growing 250 oz a level up to 6,000 oz (this week's grows to match).",
            "While you're in a dairy (yours, or a public one you're visiting), your Fed, Watered, Comfy and Happy bars drain half as fast, so your bonuses last twice as long while you stay.",
            "Herd Care lists each cow and bull once (even if they're in several dairies), and only those who are online. Guests at a public dairy see its stall markers.",
            "The version under the plugins list always fits, and the HUD just says Update needed when there's a new version.",
        }),
        new("0.9.73", "Several dairies, guests, bull items and a fairer Shop", new[]
        {
            "# Several dairies",
            "You can belong to several dairies at once, and own one of your own as well. Joining another keeps the ones you're in. In someone else's dairy and want your own? Press Start my own dairy on the Dairy tab.",
            "Everything you do counts for the dairy you're playing in: walking into another of yours switches to it, or press Play here under Your dairies. Your levels and progress go with you everywhere.",
            "Cow and bull are yours: they hold in every dairy you're in, and only you add or drop them. Farmer is given by each dairy.",
            "# Visiting public dairies",
            "In someone else's public dairy you're a guest: you can be milked on its stalls and cared for like at home (your milk goes into their tank). Its farmers can hand milk you after you press Allow.",
            "A bull from another dairy can breed you in a Corruption scene once you press Allow on the pop-up.",
            "# Bulls",
            "Bull-only Shop items by bull level: Nose ring (5), Stud book (10, 25 breedings a day at full output), Brass horn caps (20), Prize stud (25, +25% bull xp from breeding), Breeding pen (35, breedings give your dairy xp), Herd sire (50, seed 15% faster), Champion bull sash (75), Legendary stud (100, 30 breedings a day).",
            "Bull foods: Iron oats (Fed and Watered at once), Bull's salt lick (+25% bull xp for 30 min), Seed tea (next seed milking +25%), Stud draught (your next breeding is half again as strong and lasts 15 minutes longer).",
            "For cows who are also bulls: Twin blend (Fed and Happy at once, plus a boost), Velvet & brass bonbon (+20% cow and bull xp for 30 min), Balance tea (2 hours off your milking time today).",
            "# Breeding (still in testing)",
            "Cow and bull with a partner who's both? Target them and press Breed on the HUD to be the one breeding. The Breed button only shows when you're both cow and bull.",
            "Your roles in the dairy decide who breeds whom; Corruption's carry and breed settings only decide whether it can become a pregnancy, and the scene note says so.",
            "The Champion's ribbon is now a prized cow's ribbon: farmers who hand milk you earn 10% more, being bred lasts 45 minutes, and pregnancy gives 5% more milk.",
            "# A fairer Shop",
            "The Shop only shows what's for your roles. Cow wearables raise pay for milk, bull wearables pay for seed; Easy let-down and Udder balm speed up milk only.",
            "The Prize heifer sash and Deep rest are gone; if you had them, you got their coins back.",
            "# Comfy and resting",
            "Sitting in your dairy no longer speeds up milk by itself. Instead, sit 10 minutes for 30 minutes of Comfy (each further 10 minutes adds 30 more, up to an hour), and the Comfy bar doesn't drain while you sit.",
            "Plush bedding, Lavender bedding, Silk cushion and the Bell collar now say exactly what they do (how much slower each bar drains).",
            "# Also",
            "The owner HUD is gone; the mini HUD and the Dairy tab cover it. Delivering in person to another dairy pays the same as delivering from your own.",
            "The main window shows your Eorzea Milkers version at the bottom left. The mini HUD is a little wider so nothing gets cut off, and the Kitchen button moved to Roles > Farmer.",
            "Details: on the Dairies tab, see a dairy's tank, stalls and description, and who's there right now with their roles and levels (handy for finding a dairy with a bull). It replaces the Copy button.",
            "The Dairies list shows the ward of a dairy outdoors in a residential district, and Visit takes you there with Lifestream (with the spot flagged on your map).",
        }),
        new("0.9.61", "Scanning, breeding choices and a tidier HUD", new[]
        {
            "# Scan other players",
            "Target another player with Eorzea Milkers (within 15 yalms) and press Scan on the HUD, or right-click them > Eorzea Milkers > Scan. You don't need to be a farmer or owner. You see their milk and seed, every bonus speeding them up and the total, their bred bonus (who, how much, how long), pregnancy and Sire, when a cow can be bred again, and a bull's seed output.",
            "Choose who can scan you in Settings: anyone (the default), your dairy only, or nobody. The player you scan needs this version for their bonuses to show.",
            "# A tidier HUD",
            "The mini HUD now only shows while you're in a dairy (yours or one you're visiting), or while you're being milked or in a breeding scene. Want it everywhere? Untick \"Only while I'm in a dairy\" in Settings.",
            "# Breeding (still in testing)",
            "Pregnancy follows what Corruption says your bodies can do (who can breed, who can carry); the scene note tells you when Corruption won't roll one.",
            "If you and your partner are both cow and bull, whoever is breeding targets the other and presses Breed on the HUD (or right-click > Eorzea Milkers > Breed). Only that way counts.",
            "When a cow's bred bonus runs out, everyone in the dairy she's in gets a small pop-up with a soft bell. She gets one too.",
            "# Grand Creameries",
            "At a Grand Creamery you see everyone else standing there on any world and data center, on Dairy > Contract, and the HUD says how many are there.",
            "Each Grand Creamery counts what's been shipped there today: \"Delivered here today: 1,240 oz by 9 dairies.\"",
            "# Also",
            "Comfy has no Rest button any more: sit on furniture in your dairy (a stall seat counts). After 15 minutes seated you get Comfy (30 minutes on the bar), and every further 15 minutes seated adds 30 more, up to an hour. Get up sooner and that sit gives nothing. The Care row shows how long is left.",
            "Bulls who aren't cows get the hand milking settings (milking emotes, ask first) on the Bull tab.",
            "The Dairies list shows each dairy's real data center (Lich on Light, Lamia on Primal).",
            "Milk levels on member lists refresh about every 90 seconds, so the server writes less. Everything you act on stays instant.",
        }),
        new("0.9.52", "The Bull role and breeding", new[]
        {
            "# Bulls and breeding (in testing)",
            "The Bull role is here, with breeding through the Corruption plugin. This is still very much in a testing phase: we're gathering data on how it plays, so numbers and details will change. Please tell us on Discord what feels off.",
            "Bulls make seed and get milked, the way cows make milk. The same four needs (Fed, Watered, Comfy, Happy) speed it up, and care, treats, resting, levels, dozing and tiredness all work the same. If you're a cow and a bull, one set of needs feeds both.",
            "Seed fills vials a tenth the size of your bottles (the bottle upgrades you buy apply to both). It comes in at 10% of milk speed at Grade C, rising to 20% at S+. Seed has its own grades and seed quality, slips after days without milking, and spoils after 3 days full, like milk.",
            "Bulls are milked at stalls or by a farmer's hand. Each oz of seed pays ten times milk's price and gives bull xp; farmers get their usual 25% share for hand milking a bull. Every dairy now has a seed tank (on the Dairy tab); uses for it come later.",
            "Breeding needs Corruption (RaylaPetal/corruption, 0.3.5 or newer) and Cummy. When a bull of your own dairy finishes in a Corruption scene with you, you're bred: +5% milk for 30 minutes, once per scene and at most every 20 minutes. The bull gets up to 40 bull xp, less after 20 breedings in a day.",
            "In a scene with a cow of their dairy, a bull always finishes inside, so Corruption rolls for conception every time. The bull's Corruption needs \"Let other plugins control Corruption\" turned on (Settings > Other plugins), and the cow's Cummy blocks still apply. Whether it takes is up to Corruption.",
            "During a scene the HUD shows who you're with, your arousal and (for the cow) the chance of conceiving.",
            "Pregnancy shows once Corruption confirms it (a test, or once you're showing): on the HUD, under How you're doing, on Roles > Cow (trimester, due date, sire, cravings and past births) and in the member list. Pregnant cows give +5%, +10% and +15% milk by trimester, until the birth. Bulls see which cows of their dairy are pregnant by them.",
            "# A new look",
            "The tabs are now down the left side of the main window, with icons. Under them is the list of helper plugins (Penumbra, Corruption, Cummy, Lifestream) with a green dot for each one you have. If Corruption or Cummy is missing, you're told once, with the link to add it.",
            "The Barn is laid out fresh: your bottle and how you're doing on top, Care as one slim row of cards, and milking along the bottom. Progress has Today and Awards as wide panels.",
            "# Farmers",
            "Herd Care lists bulls too, so farmers can milk, groom and feed them. Feed now asks which treat from the dairy shelf to give.",
            "The Groom and Feed buttons wait the full time before you can use them again, instead of lighting up again after a minute.",
            "# Fixes",
            "The Dairies list shows the right data center for every dairy (Lich is on Light).",
            "Text that was cut off in the Creamery, network, Dairies search and seed panels now fits, and the HUD's grade seal no longer covers the text.",
            "The guide explains that you can stay seated on a stall between milkings and keep your resting bonus.",
        }),
        new("0.9.39", "Metric fix", new[]
        {
            "With metric on, the big milk number on the Barn and the HUD now shows in the same unit as your bottles (for example 2.43 / 2.84 L instead of 82.1 / 2.84 L).",
            "The \"+1 oz\" that floats up as milk comes in, and the milk quality tooltip, now show metric too.",
        }),
        new("0.9.38", "Levels to 100, Grand Creameries, metric and cheese", new[]
        {
            "# Cow levels 31 to 100",
            "New Shop upgrades: Extra bottle 5 at 33 (6 bottles, the most you can have), Bigger bottle 5 at 40 (the golden Velvet churn, 64 oz), Silk cushion at 45 (Comfy drains 15% slower), Heirloom bell at 55 (+3% pay), Night owl at 62 (tired 2 hours later), Royal halter at 70 (+3% pay), Endless spring at 85 (Watered drains 20% slower), Sweet tooth at 92 (treat boosts last 15% longer) and the Velvet crown at 100.",
            "New titles: Dairy Darling (35), Grand Champion (50), Eorzean Treasure (65), Living Legend (80) and Velvet Icon (100).",
            "From level 50 your title shows in gold along the top of the HUD. At 75 the HUD gets a velvet frame and a star shows next to your name in your dairy's member list. The Velvet crown puts a crown on both.",
            "# Farmer levels 23 to 100",
            "Bigger farmer tanks 6 and 7 at 30 and 60 (the Big tanker and Grand tanker).",
            "New recipes: Honey cream cake at 35 and Velvet tart at 70, bigger treats for the dairy shelf.",
            "At 45 your hand milking share goes from 25% to 30%. At 85 everything bakes 20% faster. At 100: Master Farmer, and a crown.",
            "# Bulls",
            "Bull titles: Strong Bull (25), Prize Bull (50), Champion Bull (75) and Legendary Bull (100).",
            "# Grand Creameries and the weekly contract",
            "There can now be a Grand Creamery at each Grand Company. Ship your weekly contract milk at whichever is closest: Dairy > Contract lists them all, each with a map link. While you're at one, the HUD and the location tag say so.",
            "Weekly contracts are bigger: 500 oz at dairy level 1, plus 50 oz a level (up to 1,500), starting with next Monday's. You don't have to fill it: if it isn't full by Monday, your dairy still gets the share it delivered (half the milk, half the reward). Dairy > Contract shows what you've earned so far.",
            "# Metric",
            "Prefer millilitres? Settings > Show milk in metric shows milk in ml and litres everywhere in the plugin's windows and messages (it still counts in ounces underneath, so nothing changes in the game).",
            "# Cheese",
            "New treat: Cheese. Farmers make it in the Kitchen from milk alone (16 oz makes 2) from farmer level 1, so it's the first treat you can make. It goes on the dairy shelf (25 coins by default) and gives cows Happy +4% and a 10 minute milk boost: a little less than butter cookies and cream buns.",
        }),
        new("0.9.35", "Apply to join a dairy", new[]
        {
            "Not in a dairy yet? Dairies that are looking for members show what they're looking for (Cows, Farmers, Bulls) and an Apply button on the Dairies tab. Pick the roles you want, add a short note and send it.",
            "You can only be in one dairy at a time. You can apply to several, but when one accepts you, your other applications are withdrawn. Already in a dairy? Leave it first (Dairy tab) to apply to another.",
            "Owners choose what they're looking for in Members > Applications, and answer applications there: untick a role to accept someone without it, or Deny (they can apply again in 3 days). Owners can let their farmers answer applications too (off unless you turn it on).",
            "Whoever can answer gets a message when a new application comes in.",
        }),
        new("0.9.34", "Island Sanctuary dairies with friends", new[]
        {
            "Friends who visit your Island Sanctuary count as in your dairy again when they're members, in its area or private place.",
            "Island dairies never clash with other players' island dairies at the same spot.",
            "Visit on an island dairy tells you to ask the owner to take you to their island.",
        }),
        new("0.9.33", "Better pay, support info and fixes", new[]
        {
            "Daily pay goes much further: the first 3,000 coins of the day are paid in full (was 1,500), then half up to 8,000 (was a quarter up to 4,000), then a tenth. A few hours of milking now buys the top Shop items in days, not weeks.",
            "# Help",
            "Having trouble? Settings > Help > Copy support info (or /milkers support) copies your setup and what the plugin did recently, ready to paste in #bug-reports on the Discord. No passwords or keys are included.",
            "# Fixes",
            "Dairies on an Island Sanctuary made before the last update work again.",
            "The Dairies list shows the ward and plot of dairies inside a house or apartment (it used to show only the area).",
            "Visiting a dairy on someone's Island Sanctuary or in their inn room tells you only the owner can go there.",
            "Fewer network hiccups: a dropped connection is retried once, and old connections aren't reused after they've gone quiet.",
            "The Kitchen shows the dairy pantry without the ingredients set aside for your bake (they're listed on their own), and the pantry refreshes every 10 seconds while the Kitchen is open, so you see what other farmers just used.",
        }),
        new("0.9.30", "Dairy count", new[]
        {
            "The Dairies list shows how many dairies there are (and how many are public) at the top, and how many your search leaves.",
        }),
        new("0.9.29", "Milking animations and island dairies", new[]
        {
            "# Milking animations",
            "Pick an animation mod in Herd Care > Animation..., then the animation you want from its options. Each option shows the emote it uses, read from its name: \"(Dom-Bdance/Sub-Hdance)\" means you (the farmer) do Ball Dance, \"(Gsit0, 1)\" means sit on the ground. The Milk button switches the mod on, does that emote and switches it off when the cow is empty.",
            "An animation that works with several emotes (like \"(Blush/Confirm/Wave/Yes)\") lists them all, and you choose which one you do. Your choice is remembered.",
            "No animation mod? Pick the Milk button's emote from a list of every emote (search it, or one click for Bee's Knees, Sit, Sit on ground or Doze).",
            "Sit poses count as milking. Once seated, /cpose to the pose you want; when the cow is empty you're left seated, so get up when you like.",
            "The Milk button always does your emote. If a cow only counts certain emotes and yours isn't one of them, their row in Herd Care tells you which ones they count. Cows who allow any emote (the default) accept sit poses too.",
            "# Island Sanctuary and inn room dairies",
            "A dairy on your Island Sanctuary or in an inn room is yours alone and no longer clashes with other players' dairies at the same spot on their own island. Dairies already there are fixed the next time their owner visits.",
        }),
        new("0.9.24", "A save for each character", new[]
        {
            "Each character now has their own Eorzea Milkers progress: their own levels, coins, roles, pantry and dairy. Before, every character on your PC shared one save.",
            "Your progress moves to the character you last played it on, by itself. Only if Eorzea Milkers can't tell (say you logged in on a different character first) does it ask whether this is the one: yes moves your progress here, no starts this character fresh and your progress waits for the next one you log in with.",
            "Your save follows your character through name changes and world transfers, and your dairy sees your new name.",
            "A new character starts as a new player and joins a dairy on their own. Your settings (sound, HUD, the 18+ check) carry over from the last character you played.",
            "# Fixes",
            "The Dairies list shows each dairy's own data center, not the one its owner was visiting when they saved it. Dairies already listed are corrected the next time their owner saves the dairy.",
            "Stall markers only show while you're in your dairy.",
        }),
        new("0.9.23", "Pay, the kitchen, levels and Discord", new[]
        {
            "# Pay",
            "New pay per ounce: C 6, B 8, A 10, S 12, S+ 14 coins. Higher grades still milk faster and give more milk.",
            "Everything the game pays you in a day now adds up together, across all your roles: the first 1,500 coins are paid in full, then a quarter up to 4,000, then a tenth. XP is never reduced, and coins from other players (shelf sales, buy orders) don't count. Creamery > Your pay shows where you are; it resets each day.",
            "# Kitchen",
            "Ingredients are shared: butter (and anything else a farmer makes to bake with) goes into the dairy pantry, and every farmer of the dairy can bake with it. Butter you already had moves there too.",
            "Meadow hay is now Wheat grain. Farmers can buy it in the Shop and mill 2 into flour in the Kitchen.",
            "New treat: Cream buns (1 flour, 1 butter and 12 oz of milk make 2) for the dairy shelf: Fed +5%, Happy +7% and a 20 minute milk boost.",
            "Butter cookies are now Happy +6% with a 15 minute milk boost, so baked treats sit in the middle of what the Shop sells.",
            "Treats from farmers count as your treat: one every 15 minutes, whoever gives it, the same as eating one yourself.",
            "Recipes unlock with your farmer level: butter at 1, butter cookies at 3, flour at 6, cream buns at 10. Locked ones show their level in the Kitchen.",
            "Need something the Shop sells for a recipe (like wheat grain)? The Kitchen has a Buy button next to it that opens the Shop right on that item.",
            "# Levels",
            "The role tags at the top of the main window now show your level (COW 23, FARMER 12), and fill up as you get closer to the next one. Hover one for the exact xp.",
            "The tags are a little slimmer, and where you are is one word: HERE, RESTING, PRIVATE or AWAY (hover it for more).",
            "# Discord",
            "Eorzea Milkers has a Discord (18+): ask questions, find a dairy or players, and get update news and testing builds first.",
            "Open it with the Discord button at the top right of the main window, the Join the Discord button here, in the guide (the ? button), or in Settings > Help.",
        }),
        new("0.9.16", "Eorzea Milkers: your grade, baking and farmer tools", new[]
        {
            "# A new name",
            "Velvet Dairy is now Eorzea Milkers, with a new icon and bottle labels. Your progress, dairy and settings are all kept. The command is now /milkers.",
            "# Your grade",
            "Milk no longer has a grade. Your cow grade still sets your pay, and now it also milks you faster and gets more milk out: B +10%, A +20%, S +35%, S+ +50%.",
            "Any milk fills any order, the weekly contract and every recipe. Jugs and the dairy tank just show ounces, and milk you already had was poured together.",
            "# Baking and the dairy shelf",
            "Farmers bake in the Kitchen: churn butter (16 oz of milk makes 1) and bake Butter cookies (1 butter + 8 oz of milk makes 3). Baking takes a little time, shows a progress bar and gives farmer xp.",
            "Cookies go on your dairy's shelf. Members buy them inside the dairy: the baker gets 80% and the fund 20%. The owner sets the price.",
            "The Pantry has tabs: Food & treats, Ingredients and the Dairy shelf.",
            "# Farmer tools",
            "Two new buttons under the HUD: Herd Care (your dairy's cows and bulls: Milk, Groom and Feed) and Kitchen. Each opens its own window.",
            "Each recipe in the Kitchen shows what it does: its bonuses for cows, what it's used for, and what it sells for on the shelf.",
            "Fill your jugs at the top of the Kitchen (Fill 8 oz, Fill 32 oz or Fill up). The Jugs tab on the Creamery is gone.",
            "Pick your milking emote and animation mod from the Herd Care window.",
            "Customer orders pay a little better as your farmer level grows.",
            "Feed your dairy's cows and bulls from the dairy shelf (Feed in the Herd Care window). It's free for the farmer, but you can't feed yourself.",
            "# Deliveries",
            "Fill other dairies' buy orders from inside your own dairy. Delivering in person at a public dairy pays 10% more.",
            "Private dairies can post buy orders too.",
            "# Also new",
            "A small green dot above each stall shows which seats milk you (Settings).",
            "The Milking box on the Barn is smaller when you're not being milked, so the rest of the Barn gets more room.",
            "Turned off \"Farmers can start milking me without asking\"? A farmer pressing Milk on you now pops up a request: Allow or Not now. The farmer's emote only starts once you Allow.",
            "Cows are paid for up to 1,500 oz a day. Milk past that still gives xp.",
            "This What's new window. Open it any time with /milkers changes.",
            "# Fixes",
            "The HUD's status line always fits inside the card, and the bottle stops dripping while you're asleep or not making milk.",
        }),
        new("0.9.9.4", "Stalls and the HUD", new[]
        {
            "No stall level limit: up to 16 stalls, each one costing a bit more from the fund.",
            "The HUD shows when you're in your dairy, and Care only lists feed and treats you own.",
        }),
        new("0.9.8.0", "A private place", new[]
        {
            "Give your dairy a members-only spot: your whole house, or borders you draw.",
        }),
    };

    public ChangelogWindow(Plugin plugin, Fonts fonts) : base("What's new in Eorzea Milkers##VelvetDairyChanges", ImGuiWindowFlags.NoCollapse)
    {
        this.plugin = plugin;
        this.fonts = fonts;
        Size = new Vector2(560, 480);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 280), MaximumSize = new Vector2(1200, 1200) };
    }

    private FarmSave F => plugin.Config.Farm;

    private static Version Current => Parse(typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0.0");

    /// <summary>"0.9.11" and "0.9.11.0" are the same version (updates use three numbers, the assembly four).</summary>
    private static Version Parse(string v) =>
        Version.TryParse(v, out var r) ? new Version(r.Major, r.Minor, Math.Max(r.Build, 0), Math.Max(r.Revision, 0)) : new Version(0, 0, 0, 0);

    /// <summary>Everything, from the start.</summary>
    public void OpenAll()
    {
        shownFrom = new Version(0, 0, 0, 0);
        IsOpen = true;
    }

    /// <summary>Opens by itself once after an update, with what changed since you last looked.</summary>
    public void CheckAfterUpdate()
    {
        if (checkedThisSession || IsOpen || !F.Confirmed18 || plugin.BackupSetupNeeded || Plugin.ObjectTable.LocalPlayer == null) return;
        checkedThisSession = true;
        var now = Current.ToString(3);
        if (F.SeenChanges == now) return;

        // Someone brand new doesn't need a list of changes: the walkthrough covers it
        if (!F.TutorialDone)
        {
            F.SeenChanges = now;
            plugin.SaveConfig();
            return;
        }

        // Before this window existed, everyone last saw the 0.9.9.4 release
        shownFrom = Parse(string.IsNullOrEmpty(F.SeenChanges) ? "0.9.9.4" : F.SeenChanges);
        if (Entries.Any(e => Parse(e.Version) > shownFrom)) IsOpen = true;
        else
        {
            F.SeenChanges = now;
            plugin.SaveConfig();
        }
    }

    public override void OnClose()
    {
        var now = Current.ToString(3);
        if (F.SeenChanges == now) return;
        F.SeenChanges = now;
        plugin.SaveConfig();
    }

    public override void PreDraw() => PaperStyle.Push();

    public override void PostDraw() => PaperStyle.Pop();

    public override void Draw()
    {
        var list = Entries.Where(e => Parse(e.Version) > shownFrom).ToArray();
        if (list.Length == 0) list = Entries;

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.CardBg);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
        ImGui.BeginChild("##changesbody", new Vector2(0, -44), true, ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PushTextWrapPos(ImGui.GetContentRegionAvail().X);
        for (var i = 0; i < list.Length; i++)
        {
            var e = list[i];
            if (i > 0)
            {
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();
            }

            using (fonts.For(fonts.Heading, e.Title)!.Push()) ImGui.TextColored(Theme.RoseDeep, e.Title);
            ImGui.TextColored(Theme.InkSoft, $"Version {e.Version}");
            ImGui.Spacing();
            foreach (var n in e.Notes)
            {
                // "# Heading" lines group the notes under a small heading
                if (n.StartsWith("# "))
                {
                    ImGui.Spacing();
                    ImGui.TextColored(Theme.BlueDeep, n[2..].ToUpperInvariant());
                    continue;
                }

                ImGui.TextColored(Theme.HoneyDeep, "•");
                ImGui.SameLine();
                ImGui.TextColored(Theme.Ink, Units.Text(n));
            }
        }

        ImGui.PopTextWrapPos();
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();

        if (shownFrom > new Version(0, 0, 0, 0) && list.Length < Entries.Length)
        {
            if (Ui.Button("##changesall", "Show older changes", new Vector2(180, 32), "cream", true, null)) shownFrom = new Version(0, 0, 0, 0);
            ImGui.SameLine();
        }

        if (Ui.Button("##changesdiscord", "Join the Discord", new Vector2(160, 32), "blue", true, "Update news, help and testing builds (18+). Opens in your browser.")) Plugin.OpenDiscord();
        ImGui.SameLine();
        if (Ui.Button("##changesok", "Got it", new Vector2(120, 32), "sage", true, null)) IsOpen = false;
    }
}
