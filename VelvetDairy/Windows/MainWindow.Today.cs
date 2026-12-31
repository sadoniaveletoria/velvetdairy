using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using VelvetDairy.Game;

namespace VelvetDairy.Windows;

/// <summary>
/// The main window's layout (0.9.99): six sections down the side (Today, Herd, Dairy, Market, Dairies, Progress, then
/// Settings and the Guide), each holding one or more pages shown as pills along the top. Every page from the old nine
/// tabs is still here: Barn became Today, Roles split into Today (Cow, Bull) and Herd (Farmer), and Shop, Pantry and
/// the Creamery live under Market.
/// </summary>
public sealed partial class MainWindow
{
    public const int TabToday = 9, TabHerd = 10, TabCow = 11, TabBull = 12, TabFarmer = 13;
    // 0.9.99.25: the Creamery's pages are Market pages of their own (TabCreamery is Your pay)
    public const int TabDeliveries = 14, TabSeedMarket = 15, TabSeason = 16;

    private sealed record Section(string Name, string Icon, int[] Pages, string[] Labels);

    private static readonly Section[] Sections =
    {
        new("Today", "bucket", new[] { TabToday, TabCow, TabBull }, new[] { "Today", "Cow", "Bull" }),
        new("Herd", "hay", new[] { TabHerd, TabFarmer }, new[] { "Herd", "Farmer" }),
        new("Dairy", "milk", new[] { TabDairy }, new[] { "Dairy" }),
        new("Market", "coin", new[] { TabShop, TabPantry, TabCreamery, TabDeliveries, TabSeedMarket, TabSeason },
            new[] { "Shop", "Pantry", "Your pay", "Deliveries", "Seed market", "Season" }),
        new("Dairies", "bell", new[] { TabDairies }, new[] { "Dairies" }),
        new("Progress", "starclover", new[] { TabProgress }, new[] { "Progress" }),
    };

    private static readonly Section SettingsSection = new("Settings", "gear", new[] { TabSettings }, new[] { "Settings" });

    /// <summary>Old tab numbers (from the HUD, tutorial and buttons) point at their new pages.</summary>
    private static int PageFor(int t) => t switch
    {
        TabBarn => TabToday,
        TabRoles => TabCow,
        _ => t,
    };

    private Section SectionOf(int page) => Sections.FirstOrDefault(s => s.Pages.Contains(page)) ?? SettingsSection;

    /// <summary>Pages that only some players have (deliveries for those who carry milk, the network pages for members).</summary>
    private bool PageShown(int page) => page switch
    {
        TabDeliveries => G.CanCarry && G.Networked,
        TabSeedMarket => G.Networked && F.NetMember != null,
        TabSeason => G.Networked,
        _ => true,
    };

    /// <summary>The page's title and its one row of tabs (0.9.99.25). Returns where the page starts.</summary>
    private Vector2 PageTop(Vector2 min, Vector2 max)
    {
        var dl = ImGui.GetWindowDrawList();
        var s = SectionOf(tab);
        var idx = Enumerable.Range(0, s.Pages.Length).Where(i => PageShown(s.Pages[i])).ToArray();
        if (idx.Length > 0 && !idx.Any(i => s.Pages[i] == tab)) tab = s.Pages[idx[0]];
        var title = Ui.Text(dl, fonts.Heading, s.Name, new Vector2(min.X, min.Y + 16), Theme.Ink, 0f, 0.5f);
        if (idx.Length < 2) return new Vector2(min.X, min.Y + 32 + 14);

        var labels = idx.Select(i => s.Labels[i]).ToArray();
        var sel = Array.FindIndex(idx, i => s.Pages[i] == tab);
        var at = new Vector2(min.X + title.X + 24, min.Y);
        var width = labels.Sum(l => Ui.Measure(fonts.Small, l).X + 30) + 6;
        var below = at.X + width > max.X;   // a narrow window: the tabs go under the title
        if (below) at = new Vector2(min.X, min.Y + 40);
        sel = Segmented($"page{s.Name}", labels, sel, at, out _);
        tab = s.Pages[idx[Math.Clamp(sel, 0, idx.Length - 1)]];
        return new Vector2(min.X, at.Y + 32 + 16);
    }

    private void DrawPage(Vector2 min, Vector2 max)
    {
        tab = PageFor(tab);
        var top = PageTop(min, max);
        switch (tab)
        {
            case TabToday: DrawToday(top, max); break;
            case TabCow: DrawRolePage(top, max, 0); break;
            case TabBull: DrawRolePage(top, max, 2); break;
            case TabFarmer: DrawRolePage(top, max, 1); break;
            case TabHerd: DrawHerd(top, max); break;
            case TabPantry: DrawPantry(top, max); break;
            case TabShop: DrawShop(top, max); break;
            case TabCreamery or TabDeliveries or TabSeedMarket or TabSeason: DrawCreamery(top, max); break;
            case TabDairy: DrawDairy(top, max); break;
            case TabDairies: DrawNetwork(top, max); break;
            case TabProgress: DrawProgress(top, max); break;
            default: DrawSettings(top, max); break;
        }
    }

    /// <summary>The sections down the left side, then Settings and the Guide, then the plugins Eorzea Milkers works with.</summary>
    private void DrawSidebar(ImDrawListPtr dl, Vector2 o, float h)
    {
        dl.AddRectFilled(o, o + new Vector2(SideW, h), Ui.U(Theme.Side));
        dl.AddLine(o + new Vector2(SideW, 0), o + new Vector2(SideW, h), Ui.U(Theme.Line), 1f);

        const float rowH = 40f;
        var y = o.Y + 14;
        var current = SectionOf(PageFor(tab));
        foreach (var s in Sections)
        {
            if (SidebarRow(dl, o, ref y, rowH, s.Name, s.Icon, current == s, SectionTip(s))) tab = s.Pages[0];
        }

        y += 8;
        dl.AddLine(new Vector2(o.X + 16, y), new Vector2(o.X + SideW - 16, y), Ui.U(Theme.Line), 1f);
        y += 10;
        if (SidebarRow(dl, o, ref y, 36f, "Settings", "gear", current == SettingsSection, "Settings, backups and support.", small: true)) tab = TabSettings;
        if (SidebarRow(dl, o, ref y, 36f, "Guide", "ribbon", false, "How everything works (/milkers guide).", small: true)) plugin.Guide.Open();

        DrawCompanions(dl, o, h, y);
    }

    private static string SectionTip(Section s) => s.Name switch
    {
        "Today" => "Your quota, bottles, care and goals. Cow and Bull settings are here too.",
        "Herd" => "Farm work: care for and milk the herd, chores, jugs. Your farmer level.",
        "Dairy" => "Your dairy: stalls, the fund, the feed bin and pump, the contract.",
        "Market" => "The Shop, your pantry, your pay, deliveries, the seed market and the breeding season.",
        "Dairies" => "Every dairy, invites, and visiting.",
        _ => "Levels, goals, awards and stats.",
    };

    private bool SidebarRow(ImDrawListPtr dl, Vector2 o, ref float y, float rowH, string name, string icon, bool sel, string tip, bool small = false)
    {
        var min = new Vector2(o.X + 12, y);
        var size = new Vector2(SideW - 24, rowH);
        ImGui.SetCursorScreenPos(min);
        var clicked = ImGui.InvisibleButton($"##side{name}", size);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetTooltip(tip);
        // A pink bubble for the page you're on, a soft one under the mouse; each icon sits in a little round bubble
        var r = size.Y / 2;
        if (sel)
        {
            dl.AddRectFilled(min + new Vector2(0, 2.5f), min + size + new Vector2(0, 2.5f), Ui.U(Theme.Darken(Theme.Bubblegum, 0.18f)), r);
            dl.AddRectFilled(min, min + size, Ui.U(Theme.Bubblegum), r);
            dl.AddRectFilled(min + new Vector2(r * 0.6f, 2), new Vector2(min.X + size.X - r * 0.6f, min.Y + size.Y * 0.42f), Ui.U(new Vector4(1, 1, 1, 1), 0.3f), r);
        }
        else if (hovered) dl.AddRectFilled(min, min + size, Ui.U(Theme.Rose, 0.45f), r);

        var ic = min + new Vector2(r, size.Y / 2);
        dl.AddCircleFilled(ic, small ? 12 : 15, Ui.U(sel ? new Vector4(1, 1, 1, 1) : Theme.Rose, sel ? 0.9f : 0.8f));
        Ui.Icon(dl, icon, ic, small ? 9 : 11, 1f);
        Ui.Text(dl, small ? fonts.Small : fonts.Row, name, min + new Vector2(r * 2 + 6, size.Y / 2),
            sel ? new Vector4(1, 1, 1, 1) : small ? Theme.InkSoft : Theme.CowInk, 0f, 0.5f);
        y += rowH + 2;
        return clicked;
    }

    // ----- Today -----

    /// <summary>
    /// Today: the daily quota and Care with your bottles beside them, then how you're doing and today's goals across the
    /// width; while you're being milked the bottles card turns into the milking. Someone who isn't a cow or bull sees their farm work instead.
    /// </summary>
    private void DrawToday(Vector2 min, Vector2 max)
    {
        if (!G.Producer)
        {
            if (G.Networked && (G.IsFarmer || F.NetMember?.IsOwner == true)) DrawFarmBarn(min, max);
            else
            {
                var (a, b) = Column(min, max, 820);
                Flow("##todaynone", a, b, new[]
                {
                    new Card("Today", w => Ui.Wrapped("You're not a cow or a bull, so nothing fills up for you. Become one on Today > Cow or Today > Bull, or play a farmer (Herd).", Theme.Ink, w)),
                    new Card("Today's goals", DrawDaily),
                });
            }

            return;
        }

        // 0.9.99.25: one scrolling page. The quota, Care and today's goals down the main column; your bottles (or the
        // milking while it's on) and how you're doing at the side.
        var blocked = G.Blocked();
        var top = min;
        if (blocked != null && blocked != "Not logged in.")
        {
            Ui.Text(ImGui.GetWindowDrawList(), fonts.Small, blocked, min, Theme.Warn);
            top.Y += 22;
        }

        var main = new[]
        {
            new Card("", QuotaCard),
            new Card("Care", DrawCareList, "Drinking, eating and treats each wait a while between uses. Farmers can also feed you from the dairy's feed bin."),
            new Card("Today's goals", DrawDaily),
        };
        var side = new[]
        {
            G.Active != null ? new Card("Milking now", DrawMilking) : new Card("", BottleCard),
            new Card("How you're doing", DrawNeeds),
        };
        Flow("##today", top, max, main, side, 340);
    }

    /// <summary>The quota card drawn inside a flow card (it lays itself out at a fixed height for its width).</summary>
    private void QuotaCard(float w)
    {
        var p = ImGui.GetCursorScreenPos() - new Vector2(CardPadX, CardPadY);
        var full = w + CardPadX * 2;
        var h = Math.Max(196f, QuotaHeroHeight(full));
        DrawQuotaHero(p, p + new Vector2(full, h));
        ImGui.SetCursorScreenPos(p + new Vector2(CardPadX, CardPadY));   // its buttons moved the cursor
        ImGui.Dummy(new Vector2(w, h - CardPadY * 2 + 4));
    }

    /// <summary>Your bottles drawn inside a flow card, with Start stall when stalls don't start by themselves.</summary>
    private void BottleCard(float w)
    {
        var p = ImGui.GetCursorScreenPos() - new Vector2(CardPadX, CardPadY);
        var full = w + CardPadX * 2;
        const float h = 330f;
        DrawBottleCard(p, p + new Vector2(full, h));
        if (!G.AutoStall)
        {
            var problem = G.StallProblem();
            if (Ui.Button("##todaystall", "Start stall", new Vector2(120, 30), "blue", problem == null, problem ?? "Starts the stall you're sitting on.",
                    new Vector2(p.X + 16, p.Y + h - 46)))
                G.StartStall();
        }

        ImGui.SetCursorScreenPos(p + new Vector2(CardPadX, CardPadY));
        ImGui.Dummy(new Vector2(w, h - CardPadY * 2 + 4));
    }

    /// <summary>The daily quota as a ring: how far along, how long to go, what it pays, and Claim.</summary>
    private void DrawQuotaHero(Vector2 min, Vector2 max)
    {
        var dl = ImGui.GetWindowDrawList();
        Ui.Card(dl, min, max);
        var h = max.Y - min.Y;
        var have = G.QuotaHave;
        var need = Math.Max(0.001f, G.QuotaNeed);
        var frac = Math.Clamp(have / need, 0f, 1f);
        var goal = G.Goals().FirstOrDefault(g => g.Bit == G.QuotaBit);
        var claimed = goal != null && G.Claimed(goal);

        // The ring
        var r = Math.Min(62f, h / 2 - 24);
        var c = new Vector2(min.X + 28 + r, min.Y + h / 2);
        Arc(dl, c, r, 0f, 1f, Ui.U(Theme.Linen), 14f);
        if (frac > 0.001f) Arc(dl, c, r, 0f, frac, Ui.U(G.QuotaReached ? Theme.SageDeep : Theme.RoseDeep), 14f);

        Ui.Text(dl, fonts.Title, $"{frac * 100:0}%", c - new Vector2(0, 8), Theme.Ink, 0.5f, 0.5f);
        var fmt = G.QuotaInSeed ? "0.##" : "0.#";
        // Inside the ring: the unit only when it fits
        var amount = $"{Units.Num(have, fmt)} / {Units.Num(need, fmt)} {Units.Unit}";
        if (Ui.Measure(fonts.Small, amount).X > r * 1.45f) amount = $"{Units.Num(have, fmt)} / {Units.Num(need, fmt)}";
        Ui.Text(dl, fonts.Small, amount, c + new Vector2(0, 20), Theme.InkSoft, 0.5f, 0.5f);

        // The words
        var x = c.X + r + 30;
        var w = max.X - x - 24;
        var y = min.Y + 22;
        Ui.Eyebrow(dl, $"Today's {(G.QuotaInSeed ? "bull" : "cow")} quota", new Vector2(x, y), w, Theme.RoseDeep);
        y += 28;
        var (title, body) = QuotaHeroWords(claimed, have, need);
        y += TextWrapped(dl, fonts.Heading, title, new Vector2(x, y), w, Theme.Ink) + 4;
        y += TextWrapped(dl, fonts.Small, body, new Vector2(x, y), w, Theme.InkSoft);
        y = Math.Max(y + 12, max.Y - 22 - 34);   // the buttons sit along the bottom, below the words
        var label = claimed ? "Claimed" : $"Claim {G.QuotaCoins:N0} coins";
        if (goal != null && Ui.Button("##heroclaim", label, new Vector2(200, 34), "sage", G.QuotaReached && !claimed,
                claimed ? "Already claimed today." : G.QuotaReached ? $"+{G.QuotaCoins} coins" : "Reach your quota first.", new Vector2(x, y)))
            G.Claim(goal);
        if (Ui.Button("##herohow", "Your pay", new Vector2(120, 34), "cream", true, "How your pay is worked out (Market > Your pay).", new Vector2(x + 212, y)))
        {
            tab = TabCreamery;
        }
    }

    /// <summary>The quota card's heading and the line under it.</summary>
    private (string Title, string Body) QuotaHeroWords(bool claimed, float have, float need)
    {
        string title;
        if (claimed) title = "Quota done for today";
        else if (G.QuotaReached) title = "Quota reached: claim your pay";
        else
        {
            var perMin = G.QuotaInSeed ? G.ProductionPerMinute() * DairyGame.SeedRatio : G.ProductionPerMinute();
            var mins = perMin > 0.0001f ? (need - have) / perMin : 0;
            title = mins > 0 ? $"About {Mins(TimeSpan.FromMinutes(mins))} of {(G.QuotaInSeed ? "seed" : "milk")} to go" : "Make milk and get milked to fill it";
        }

        var more = G.HasSecondQuota
            ? $" Bull quota: {Units.Oz(F.DaySeedOz, "0.##")} / {Units.Oz(G.BullQuotaNeed, "0.##")} of seed, pays {G.BullQuotaCoins:N0} (claim it in Today's goals)."
            : "";
        var overtime = G.QuotaReached
            ? G.QuotaInSeed
                ? $" Overtime: {Units.Oz(G.SeedOvertimeOz, "0.##")} of {Units.Oz(Catalog.OvertimeMaxSeed, "0")} past it, {F.DaySeedOvertimeCoins:N0} coins."
                : $" Overtime: {Units.Oz(G.OvertimeOz, "0.#")} of {Units.Oz(Catalog.OvertimeMaxOz, "0")} past it, {F.DayOvertimeCoins:N0} coins."
            : $" Past it, overtime pays {Catalog.OvertimeCoinsPerOz:0} coins an oz (up to {Units.Oz(Catalog.OvertimeMaxOz, "0")} more).";
        return (title, $"Pays {G.QuotaCoins:N0} coins when you claim it. A farmer or the owner sets how much; it resets at midnight Central.{overtime}{more}");
    }

    /// <summary>How tall the quota card needs to be for its words and buttons at this width (the ring at its biggest).</summary>
    private float QuotaHeroHeight(float width)
    {
        var goal = G.Goals().FirstOrDefault(g => g.Bit == G.QuotaBit);
        var (title, body) = QuotaHeroWords(goal != null && G.Claimed(goal), G.QuotaHave, Math.Max(0.001f, G.QuotaNeed));
        var w = width - (28 + 62 * 2 + 30) - 24;
        var headH = Ui.Measure(fonts.Heading, "Ag").Y + 1;
        var smallH = Ui.Measure(fonts.Small, "Ag").Y + 1;
        var text = WrapText(title, w, fonts.Heading).Count * headH + 4 + WrapText(body, w, fonts.Small).Count * smallH;
        return 22 + 28 + text + 12 + 34 + 22;
    }

    /// <summary>A ring arc from "from" to "to" (0..1 of a full turn, starting at the top, clockwise), as short lines.</summary>
    private static void Arc(ImDrawListPtr dl, Vector2 c, float r, float from, float to, uint col, float thick)
    {
        var steps = Math.Max(2, (int)(72 * (to - from)));
        var prev = Vector2.Zero;
        for (var i = 0; i <= steps; i++)
        {
            var t = from + (to - from) * i / steps;
            var a = -MathF.PI / 2 + MathF.PI * 2 * t;
            var p = c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
            if (i > 0) dl.AddLine(prev, p, col, thick);
            prev = p;
        }
    }

    // ----- Roles -----

    /// <summary>One role's page (0 cow, 1 farmer, 2 bull), without the old Roles pills.</summary>
    private void DrawRolePage(Vector2 min, Vector2 max, int role)
    {
        subTabs["roles"] = role;
        DrawRoles(min, max, false);
    }

    // ----- Herd -----

    /// <summary>
    /// Herd: the cows and bulls in the dairy with you (milk, groom, feed), and beside them your chores and jugs.
    /// Your farmer level, tank and goals are on the Farmer page.
    /// </summary>
    private void DrawHerd(Vector2 min, Vector2 max)
    {
        if (!G.Networked || !(G.IsFarmer || F.NetMember?.IsOwner == true))
        {
            var (a, b) = Column(min, max, 820);
            Flow("##herdnone", a, b, new[]
            {
                new Card("Herd", w =>
                {
                    Ui.Wrapped("Herd is farm work: feeding, grooming and hand milking your dairy's cows and bulls, cleaning stalls, filling jugs and delivering milk. "
                               + "A farmer or the owner can give you the farmer role.", Theme.Ink, w);
                    if (!G.Networked) Ui.Wrapped("You're playing off the network, so there's no herd here.", Theme.InkSoft, w);
                }),
            });
            return;
        }

        Flow("##herd", min, max, new[] { new Card("The herd", w => DrawHandMilkCows(w, false)) },
            new[] { new Card("Chores & jugs", w => { DrawFarmerButtons(w); DrawCleanStalls(w); }) }, 400);
    }
}
