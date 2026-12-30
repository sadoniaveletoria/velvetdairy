using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using VelvetDairy.Game;

namespace VelvetDairy.Windows;

/// <summary>
/// Dairy > Overview (0.9.99): four totals across the top (level, fund, tanks, the week's contract), a line showing what
/// each dairy level unlocks, then your dairy on the left and, beside it, what the fund can buy next (the owner) above
/// the level, fund, donations and tanks.
/// </summary>
public sealed partial class MainWindow
{
    private void DrawDairyOverview(Vector2 min, Vector2 max)
    {
        // 0.9.99.25: the totals are one short strip and the unlocks one card, all in the page's scroll
        var p = G.Net.Progress;
        var main = new List<Card>();
        if (p != null)
        {
            var tank = p.Tank;
            var c = p.Contract;
            var tiles = new Tile[]
            {
                new("Dairy level", $"{p.Level}", p.NextXp is { } n ? $"{p.Xp:N0} / {n:N0} xp" : "Max level", p.LevelProgress, Theme.SageDeep),
                new("Dairy fund", $"{p.Fund:N0}", "coins", -1, Theme.HoneyDeep),
                new("Tanks", Units.Oz(tank?.Total ?? 0, "0"), $"milk · {Units.Oz(tank?.Seed ?? 0, "0.#")} seed", -1, Theme.BlueDeep),
                new("Contract", c == null ? "..." : c.Completed ? "Done!" : $"{Units.Num(c.OzDone, "0")} / {Units.Num(c.OzNeed)}",
                    c == null ? "" : c.Completed ? "paid at the week's end" : $"{Units.Unit} shipped this week", c == null ? -1 : c.OzNeed > 0 ? Math.Clamp(c.OzDone / c.OzNeed, 0f, 1f) : 1f, Theme.BlueDeep),
            };
            main.Add(new Card("", w => StatStrip(tiles, w)));
        }

        main.Add(new Card("Your dairy", DrawNetPlace));
        if (p != null) main.Add(new Card("What each dairy level unlocks", w => UnlockChips(p, w)));
        Flow("##overview", min, max, main, new[]
        {
            new Card(G.IsOwner ? "Spend the fund" : "Level, fund and tank", w =>
            {
                if (G.IsOwner)
                {
                    DrawSpendFund(w);
                    Gap(6);
                }

                DrawDairyLevel(w);
            }),
        }, 380);
    }

    /// <summary>A few totals side by side in one card: a small label, the number, a line under it and an optional bar.</summary>
    private void StatStrip(IReadOnlyList<Tile> tiles, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var o = ImGui.GetCursorScreenPos();
        const float gap = 20f;
        var tw = (width - gap * (tiles.Count - 1)) / tiles.Count;
        var bottom = o.Y;
        for (var i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            var x = o.X + i * (tw + gap);
            if (i > 0) dl.AddLine(new Vector2(x - gap / 2, o.Y + 2), new Vector2(x - gap / 2, o.Y + 58), Ui.U(Theme.Divider), 1f);
            var cap = Ui.Text(dl, fonts.Cap, t.Title.ToUpperInvariant(), new Vector2(x, o.Y), Theme.InkSoft);
            var font = Ui.Measure(fonts.Heading, t.Big).X <= tw ? fonts.Heading : null;
            var big = Ui.Text(dl, font, t.Big, new Vector2(x, o.Y + cap.Y + 4), Theme.Ink);
            var y = o.Y + cap.Y + 4 + big.Y + 2;
            if (t.Bar >= 0 && tw - big.X > 40)
                Ui.Bar(dl, new Vector2(x + big.X + 10, o.Y + cap.Y + 4 + big.Y / 2 - 3), new Vector2(x + tw, o.Y + cap.Y + 4 + big.Y / 2 + 3), Math.Clamp(t.Bar, 0f, 1f), t.Color);
            y += TextWrapped(dl, fonts.Small, t.Small, new Vector2(x, y), tw, Theme.InkSoft);
            bottom = Math.Max(bottom, y);
        }

        ImGui.SetCursorScreenPos(o);
        ImGui.Dummy(new Vector2(width, bottom - o.Y));
    }

    /// <summary>Totals one under the other in a side card (label, number, line, bar), with rules between them.</summary>
    private void StatList(IReadOnlyList<Tile> tiles, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            var o = ImGui.GetCursorScreenPos();
            if (i > 0)
            {
                dl.AddLine(o + new Vector2(0, -6), o + new Vector2(width, -6), Ui.U(Theme.Divider), 1f);
                o.Y += 6;
            }

            var cap = Ui.Text(dl, fonts.Cap, t.Title.ToUpperInvariant(), o, Theme.InkSoft);
            var big = Ui.Text(dl, fonts.Heading, t.Big, new Vector2(o.X + width, o.Y - 2), Theme.Ink, 1f);
            var y = o.Y + Math.Max(cap.Y, big.Y) + 2;
            if (t.Bar >= 0)
            {
                Ui.Bar(dl, new Vector2(o.X, y + 2), new Vector2(o.X + width, y + 7), Math.Clamp(t.Bar, 0f, 1f), t.Color);
                y += 12;
            }

            y += TextWrapped(dl, fonts.Small, t.Small, new Vector2(o.X, y), width, Theme.InkSoft);
            ImGui.SetCursorScreenPos(o);
            ImGui.Dummy(new Vector2(width, y - o.Y + 12));
            ImGui.SetCursorScreenPos(new Vector2(o.X, y + 12));
        }

        ImGui.Dummy(new Vector2(width, 1));
    }

    /// <summary>What each dairy level unlocks, as chips that wrap (green: yours, rose: next, grey: later).</summary>
    private void UnlockChips(Network.DairyProgress p, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var marks = new SortedDictionary<int, List<string>>();
        void Add(int level, string what)
        {
            if (!marks.TryGetValue(level, out var l)) marks[level] = l = new List<string>();
            l.Add(what);
        }

        foreach (var f in p.FeedBinShop) Add(Math.Max(1, f.Level), f.Name);
        Add(5, "Velvet stalls");
        Add(12, "Gilded stalls");
        Add(p.PumpLevel, "Velvet pump");
        var next = marks.Keys.FirstOrDefault(l => l > p.Level);
        var o = ImGui.GetCursorScreenPos();
        Ui.Text(dl, fonts.Small, next > 0 ? $"Level {p.Level} · next unlock at level {next}" : $"Level {p.Level} · everything unlocked", o, Theme.InkSoft);
        const float chipH = 26f, chipGap = 6f;
        float cx = 0, cy = 24;
        foreach (var (level, what) in marks)
        {
            var text = $"Lv {level} · {string.Join(", ", what)}";
            var w = Ui.Measure(fonts.Small, text).X + 22;
            if (cx > 0 && cx + w > width)
            {
                cx = 0;
                cy += chipH + chipGap;
            }

            var a0 = o + new Vector2(cx, cy);
            var a1 = a0 + new Vector2(w, chipH);
            var owned = p.Level >= level;
            var (fill, ink) = owned ? (Theme.Sage, Theme.FarmerInk) : level == next ? (Theme.Rose, Theme.CowInk) : (Theme.Cream, Theme.InkSoft);
            dl.AddRectFilled(a0, a1, Ui.U(fill), chipH / 2);
            Ui.Text(dl, fonts.Small, text, a0 + new Vector2(11, chipH / 2), ink, 0f, 0.5f);
            cx += w + chipGap;
        }

        ImGui.SetCursorScreenPos(o);
        ImGui.Dummy(new Vector2(width, cy + chipH));
    }

    /// <summary>One summary tile: a small title, a big number, a line under it and an optional bar (Bar &lt; 0: none).</summary>
    private readonly record struct Tile(string Title, string Big, string Small, float Bar, Vector4 Color);


    /// <summary>The owner's next buys from the fund: the Velvet pump, the next feed for the bin, a new stall and stall tiers.</summary>
    private void DrawSpendFund(float width)
    {
        var p = G.Net.Progress;
        if (p == null) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // The Velvet pump
        var running = p.PumpUntil > now;
        var pumpWhy = p.Level < p.PumpLevel ? $"Needs dairy level {p.PumpLevel}." : running ? null : p.Fund < p.PumpCost ? $"The fund needs {p.PumpCost:N0} coins." : null;
        var pumpLine = running ? $"Running: {DairyGame.Wait(TimeSpan.FromSeconds(p.PumpUntil - now))} left. Starting it again adds 2 hours."
            : $"Everyone's milk and seed +15% for {p.PumpMinutes / 60} hours · {p.PumpCost:N0} coins";
        if (ListRow(Ico("milk"), "Velvet pump", Theme.Ink, new[] { new Line(pumpLine, running ? Theme.SageDeep : Theme.InkSoft) },
                new[] { new Btn("##spendpump", running ? "Add 2h" : "Start", "honey", pumpWhy == null && p.Fund >= p.PumpCost && p.Level >= p.PumpLevel, pumpWhy ?? $"{p.PumpCost:N0} from the fund.") }, width) == 0)
            G.StartPump();

        // The next feed for the bin
        var feed = p.FeedBinShop.Where(f => !p.FeedBin.Contains(f.Item)).OrderBy(f => f.Level).FirstOrDefault();
        if (feed != null)
        {
            var why = p.Level < feed.Level ? $"Needs dairy level {feed.Level}." : p.Fund < feed.Price ? $"The fund needs {feed.Price:N0} coins." : null;
            if (ListRow(Ico("grain"), $"{feed.Name} for the feed bin", Theme.Ink, new[] { new Line($"A bigger Fed bonus for everyone farmers feed · {feed.Price:N0} coins", Theme.InkSoft) },
                    new[] { new Btn("##spendfeed", p.Level < feed.Level ? $"Level {feed.Level}" : "Buy", "honey", why == null, why ?? $"{feed.Price:N0} from the fund.") }, width) == 0)
                G.BuyFeedBin(feed.Item, feed.Name);
        }

        // Stalls: a new one, and better tiers (both on the Stalls page, where you pick the seat or the stall)
        if (ListRow(Ico("bucket"), "Stalls", Theme.Ink, new[]
                {
                    new Line($"A new stall {p.NextStallPrice:N0} coins · tiers {string.Join(", ", p.TierPrices.Skip(2).Select(x => x.ToString("N0")))} · best now: {Catalog.StallTierNames[Math.Clamp(p.MaxTier, 1, 4)]}", Theme.InkSoft),
                },
                new[] { new Btn("##spendstalls", "Stalls", "cream", true, "Add a stall or raise one's tier on Dairy > Stalls.") }, width) == 0)
            subTabs["dairynet"] = 2;
    }
}
