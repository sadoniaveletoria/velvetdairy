using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using VelvetDairy.Game;

namespace VelvetDairy.Windows;

/// <summary>Small always-on card: milk bottle, grade, needs and what's happening.</summary>
public sealed class HudWindow : Window
{
    private readonly Plugin plugin;
    private readonly Fonts fonts;
    private float shown = -1;
    private int seenDump;

    private FarmSave F => plugin.Config.Farm;
    private DairyGame G => plugin.Game;

    private static readonly Vector2 HudSize = new(360, 176);
    private const float ButtonRow = 46f;   // farmers get a row of buttons under the card: Herd Care and Kitchen

    private bool ShowHandMilk => G.IsFarmer;
    private bool ShowKitchen => false;   // the Kitchen is on Herd > Farmer; the HUD keeps Herd Care, Scan and Breed

    /// <summary>Targeting another player close by (with the network on): a Scan button for them.</summary>
    private Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter? ScanTarget
    {
        get
        {
            var me = Plugin.ObjectTable.LocalPlayer;
            if (!G.Networked || me == null || Plugin.TargetManager.Target is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter pc) return null;
            if (pc.GameObjectId == me.GameObjectId || Vector3.Distance(pc.Position, me.Position) > 15f) return null;
            return pc;
        }
    }

    private bool ShowButtons => ShowHandMilk || ShowKitchen || ScanTarget != null;

    /// <summary>The target is a cow of your dairy and you're a bull: a Breed button for them.</summary>
    private bool ShowBreed(Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter? pc) =>
        pc != null && G.CanBreedPlayer(pc.Name.TextValue, pc.HomeWorld.ValueNullable?.Name.ExtractText() ?? "");

    public HudWindow(Plugin plugin, Art art, Fonts fonts)
        : base("Eorzea Milkers HUD##VelvetDairyHud",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse |
            ImGuiWindowFlags.NoDocking)
    {
        this.plugin = plugin;
        this.fonts = fonts;
        Size = HudSize;
        SizeCondition = ImGuiCond.Always;
        Position = new Vector2(60, 320);
        PositionCondition = ImGuiCond.FirstUseEver;
        IsOpen = true;
        RespectCloseHotkey = false;
    }

    public override bool DrawConditions() =>
        F.ShowHud && F.Confirmed18 && !plugin.BackupSetupNeeded && Plugin.ObjectTable.LocalPlayer != null && !DairyGame.IsLalafell() && (!F.HudOnlyInDairy || G.HudPlaceNow);

    public override void PreDraw()
    {
        Size = F.HudFolded ? PillSize : HudSize + new Vector2(0, ShowButtons ? ButtonRow : 0);
        if (F.LockHud) Flags |= ImGuiWindowFlags.NoMove;
        else Flags &= ~ImGuiWindowFlags.NoMove;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
    }

    public override void PostDraw() => ImGui.PopStyleVar(2);

    private static readonly Vector2 PillSize = new(250, 46);

    /// <summary>
    /// The folded HUD: a small pill with your quota as a ring and how much milk (or seed) you have, or a farmer's jugs.
    /// The + unfolds it; right-click or double-click opens the main window, as on the full HUD; drag it to move it.
    /// </summary>
    private void DrawFolded()
    {
        var dl = ImGui.GetWindowDrawList();
        var o = ImGui.GetWindowPos();
        var s = ImGui.GetWindowSize();
        var r = s.Y / 2;
        // Paper with a soft lip under it and a hairline edge (like the cards), not a dark pink outline
        dl.AddRectFilled(o + new Vector2(0, 2), o + s, Ui.U(Theme.RoseDeep, 0.12f), r);
        dl.AddRectFilled(o, o + s - new Vector2(0, 2), Ui.U(Theme.Paper), r);
        dl.AddRect(o, o + s - new Vector2(0, 2), Ui.U(Theme.Line), r, ImDrawFlags.None, 1f);

        var c = o + new Vector2(r, r);
        string text, sub;
        if (G.Producer)
        {
            // Quota ring
            var frac = G.QuotaNeed > 0 ? Math.Clamp(G.QuotaHave / G.QuotaNeed, 0f, 1f) : 0f;
            dl.AddCircle(c, r - 12, Ui.U(Theme.Linen), 32, 5f);
            var steps = Math.Max(2, (int)(40 * frac));
            for (var i = 0; i < steps && frac > 0.001f; i++)
            {
                var a0 = -MathF.PI / 2 + MathF.PI * 2 * frac * i / steps;
                var a1 = -MathF.PI / 2 + MathF.PI * 2 * frac * (i + 1) / steps;
                dl.AddLine(c + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * (r - 12), c + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * (r - 12),
                    Ui.U(G.QuotaReached ? Theme.SageDeep : Theme.RoseDeep), 5f);
            }

            var seedOnly = !G.ProducesMilk && G.ProducesSeed;
            text = Units.Oz(seedOnly ? F.Cow.Seed : F.Cow.Milk, seedOnly ? "0.##" : "0.#");
            sub = G.Active != null ? "being milked" : G.QuotaReached ? $"bonus +{G.SpeedBonus(seedOnly) * 100:0}%" : $"quota {frac * 100:0}%";
        }
        else
        {
            Ui.Icon(dl, "bucket", c, 12);
            text = $"Jugs {Units.Num(G.Carried, "0.#")} / {Units.Oz(G.MaxCarry, "0")}";
            sub = "";
        }

        var tx = o.X + s.Y + 4;
        var tw = Ui.Text(dl, fonts.Small, text, new Vector2(tx, o.Y + r), Theme.Ink, 0f, 0.5f).X;
        if (sub.Length > 0) Ui.Text(dl, fonts.Small, sub, new Vector2(tx + tw + 10, o.Y + r), G.QuotaReached ? Theme.SageDeep : Theme.InkSoft, 0f, 0.5f);

        // + unfolds
        var bp = o + new Vector2(s.X - 36, r - 13);
        ImGui.SetCursorScreenPos(bp);
        if (ImGui.InvisibleButton("##hudunfold", new Vector2(26, 26)))
        {
            F.HudFolded = false;
            plugin.SaveConfig();
        }

        var hov = ImGui.IsItemHovered();
        if (hov) ImGui.SetTooltip("Unfold the HUD");
        RoundButton(dl, bp + new Vector2(13, 13), hov, true);

        if (ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() && (ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)))
            plugin.MainWindow.Toggle();
    }

    /// <summary>The − in the full HUD's top-right corner folds it to the pill.</summary>
    private void DrawFoldButton(ImDrawListPtr dl, Vector2 o, Vector2 whole)
    {
        var bp = o + new Vector2(whole.X - 48, 16);   // inside the card's frame
        ImGui.SetCursorScreenPos(bp);
        if (ImGui.InvisibleButton("##hudfold", new Vector2(26, 26)))
        {
            F.HudFolded = true;
            plugin.SaveConfig();
        }

        var hov = ImGui.IsItemHovered();
        if (hov) ImGui.SetTooltip("Fold the HUD down to a small pill");
        RoundButton(dl, bp + new Vector2(13, 13), hov, false);
    }

    /// <summary>The fold and unfold buttons: a small white bubble with a soft shadow (pink under the mouse), − or +.</summary>
    private static void RoundButton(ImDrawListPtr dl, Vector2 c, bool hov, bool plus)
    {
        dl.AddCircleFilled(c + new Vector2(0, 1.5f), 12, Ui.U(Theme.RoseDeep, 0.15f));
        dl.AddCircleFilled(c, 12, Ui.U(hov ? Theme.Lighten(Theme.Rose, 0.35f) : new Vector4(1, 1, 1, 1)));
        dl.AddCircle(c, 12, Ui.U(Theme.Line), 0, 1f);
        dl.AddLine(c - new Vector2(5.5f, 0), c + new Vector2(5.5f, 0), Ui.U(Theme.RoseDeep), 2.2f);
        if (plus) dl.AddLine(c - new Vector2(0, 5.5f), c + new Vector2(0, 5.5f), Ui.U(Theme.RoseDeep), 2.2f);
    }

    /// <summary>Shortens a line with "..." so it always stays inside the card.</summary>
    private string Fit(string text, float width)
    {
        if (Ui.Measure(fonts.Small, text).X <= width) return text;
        while (text.Length > 4 && Ui.Measure(fonts.Small, text + "...").X > width) text = text[..^1];
        return text.TrimEnd(' ', '·') + "...";
    }

    public override void Draw()
    {
        // Clicking in Eorzea Milkers's own windows counts as being awake (mouse movement alone doesn't)
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) G.Touch();
        if (F.HudFolded)
        {
            DrawFolded();
            return;
        }

        var dl = ImGui.GetWindowDrawList();
        var o = ImGui.GetWindowPos();
        var whole = ImGui.GetWindowSize();
        Ui.Card(dl, o, o + whole, false, G.Level >= 75);   // cow level 75: velvet frame
        DrawFoldButton(dl, o, whole);

        // Cow level 50: your title in gold along the top edge (with the crown when you have it)
        if (G.Level >= 50 || G.Crowned)
        {
            var title = G.Level >= 50 ? Leveling.Rank(G.Level) : Leveling.FarmerRank(G.FarmerLevel) ?? "";
            var tw = Ui.Measure(fonts.Small, title).X;
            var cw = G.Crowned ? 16f : 0f;
            var tx = o.X + (whole.X - tw - cw) / 2;
            // On a little paper tab over the card's top edge, so the frame doesn't run through the words
            var th = Ui.Measure(fonts.Small, title).Y;
            var tabMin = new Vector2(tx - 10, o.Y + 1);
            var tabMax = new Vector2(tx + cw + tw + 10, o.Y + 3 + th);
            dl.AddRectFilled(tabMin + new Vector2(0, 1.5f), tabMax + new Vector2(0, 1.5f), Ui.U(Theme.RoseDeep, 0.12f), (tabMax.Y - tabMin.Y) / 2);
            dl.AddRectFilled(tabMin, tabMax, Ui.U(Theme.Paper), (tabMax.Y - tabMin.Y) / 2);
            dl.AddRect(tabMin, tabMax, Ui.U(Theme.Alpha(Theme.HoneyDeep, 0.6f)), (tabMax.Y - tabMin.Y) / 2, ImDrawFlags.None, 1f);
            if (G.Crowned) Ui.Crown(dl, new Vector2(tx, o.Y + 4), 12);
            Ui.Text(dl, fonts.Small, title, new Vector2(tx + cw, o.Y + 2), Theme.HoneyDeep);
        }
        var size = HudSize;   // the bottle, needs and status keep their place; buttons go below

        var cow = F.Cow;
        // A bull who isn't a cow shows his seed vials here instead of milk bottles; a cow who's also a bull gets a small vial beside the bottle
        var seedOnly = !G.ProducesMilk && G.ProducesSeed;
        var amount = seedOnly ? cow.Seed : cow.Milk;
        var cap = seedOnly ? G.SeedCapacity : G.Capacity;
        var spoiled = seedOnly ? G.SeedSpoiled : G.Spoiled;
        var overfull = seedOnly ? G.SeedFull : G.Overfull;
        var serial = G.DumpSerial + G.SeedDumpSerial * 1000;
        if (seenDump != serial)
        {
            seenDump = serial;
            shown = amount;
        }

        shown = shown < 0 ? amount : shown + (amount - shown) * Math.Min(1f, ImGui.GetIO().DeltaTime * 4f);

        // Bottle
        var bh = size.Y - 34;
        var bmin = o + new Vector2(20, 17);
        var flow = G.Active != null ? Ui.Flow.Draining
            : (seedOnly ? G.SeedComing : G.MilkComing) ? Ui.Flow.Filling
            : Ui.Flow.Still;
        var bSize = seedOnly ? G.VialSize : G.BottleSize;
        var bCount = G.BottleCount;
        var full = Math.Min(bCount, (int)(shown / bSize + 0.001f));
        var frac = full >= bCount ? 1f : Math.Clamp((shown - full * bSize) / bSize, 0f, 1f);
        Ui.Bottle(dl, bmin, new Vector2(bh / 2, bh), frac, flow, spoiled ? MainWindow.SourMilk : seedOnly ? MainWindow.SeedTint : (Vector4?)null, G.BottleTier);
        var milkAndSeed = G.ProducesMilk && G.ProducesSeed;
        if (milkAndSeed)
        {
            // The seed vial: small, beside the bottle
            var vf = Math.Clamp(cow.Seed / Math.Max(0.001f, G.SeedCapacity), 0f, 1f);
            var vmin = bmin + new Vector2(bh / 2 + 4, bh * 0.45f);
            Ui.Bottle(dl, vmin, new Vector2(bh * 0.55f / 2, bh * 0.55f), vf, G.SeedComing ? Ui.Flow.Filling : Ui.Flow.Still, G.SeedSpoiled ? MainWindow.SourMilk : MainWindow.SeedTint, G.BottleTier);
            if (ImGui.IsMouseHoveringRect(vmin, vmin + new Vector2(bh * 0.55f / 2, bh * 0.55f)))
                ImGui.SetTooltip(Units.Text($"Seed: {cow.Seed:0.##} / {G.SeedCapacity:0.#} oz · Grade {Grades.Name(G.SeedGrade)}" + (G.SeedSpoiled ? "\nSpoiled: dump it." : G.SeedFull ? "\nFull: get milked." : "")));
        }

        // "+xp" floats up beside the bottle when making milk ticks XP in
        var tick = G.LastXpTick;
        var age = G.Now - tick.At;
        if (tick.Amount > 0 && age < 3)
            Ui.Text(dl, fonts.Small, $"+{tick.Amount} xp", bmin + new Vector2(bh / 2 + 2, bh * 0.42f - (float)age * 10f),
                Theme.Alpha(Theme.HoneyDeep, (float)(1 - age / 3)));

        // Milk and grade
        var x = bmin.X + bh / 2 + 14 + (milkAndSeed ? bh * 0.55f / 2 + 4 : 0);
        // Being milked, the milk is gone but there's seed still coming out: the numbers switch to the seed as it empties
        var seedText = seedOnly || (milkAndSeed && G.Active != null && cow.Milk < 0.05f && cow.Seed > 0.005f);
        var tAmount = seedText ? cow.Seed : amount;
        var tCap = seedText ? G.SeedCapacity : cap;
        var tCount = seedText ? Math.Max(1, (int)Math.Round(G.SeedCapacity / Math.Max(0.001f, G.VialSize))) : bCount;
        var tFull = seedText ? Math.Min(tCount, (int)(cow.Seed / Math.Max(0.001f, G.VialSize) + 0.001f)) : full;
        var grade = seedText ? G.SeedGrade : G.CurrentGrade;
        var amountText = Units.NumLike(tAmount, tCap, seedText ? "0.##" : "0.#");
        Ui.Text(dl, fonts.Heading, amountText, new Vector2(x, o.Y + 18), seedText && !seedOnly ? Theme.BlueDeep : Theme.Ink);
        var mw = Ui.Measure(fonts.Heading, amountText).X;
        var capText = Units.Oz(tCap, seedText ? "0.#" : "0") + (seedText ? " seed" : "");
        // "/ 240 oz · 0 of 5 full", dropping the bottle count (then shortening) when it doesn't fit beside the amount
        var capRoom = o.X + size.X - 58 - (x + mw + 4);   // the fold button sits in the top-right corner
        var capLine = tCount > 1 ? $"/ {capText} · {tFull} of {tCount} full" : $"/ {capText}";
        if (Ui.Measure(fonts.Small, capLine).X > capRoom && tCount > 1) capLine = $"/ {capText} · {tFull}/{tCount}";
        if (Ui.Measure(fonts.Small, capLine).X > capRoom) capLine = $"/ {capText}";
        Ui.Text(dl, fonts.Small, Fit(capLine, capRoom), new Vector2(x + mw + 4, o.Y + 24), Theme.InkSoft);
        // Today's quota, under the amount ("Quota 12 / 18 oz", or claimable)
        if (G.Producer)
        {
            var qDone = G.QuotaReached;
            var claimed = G.Goals().FirstOrDefault(gl => gl.Bit == G.QuotaBit) is { } qg && G.Claimed(qg);
            var qFmt = G.QuotaInSeed ? "0.##" : "0";
            var room = o.X + size.X - 20 - x;
            // Once the quota is met, the line shows your bonus instead (all your bonuses together, as on Today)
            var bonus = $"+{G.SpeedBonus(!G.ProducesMilk && G.ProducesSeed) * 100:0}%";
            var qText = claimed ? $"Bonus {bonus} speed" : qDone ? $"Claim {G.QuotaCoins} · Bonus {bonus}"
                : $"Quota {Units.Num(G.QuotaHave, qFmt)} / {Units.Oz(G.QuotaNeed, qFmt)}{(G.QuotaInSeed ? " seed" : "")}";
            if (Ui.Measure(fonts.Small, qText).X > room) qText = claimed ? $"Bonus {bonus}" : qDone ? $"Claim · {bonus}" : $"{Units.Num(G.QuotaHave, qFmt)} / {Units.Num(G.QuotaNeed, qFmt)}";
            var qw = Ui.Text(dl, fonts.Small, qText, new Vector2(x, o.Y + 44), qDone ? Theme.SageDeep : Theme.HoneyDeep).X;
            // A thin bar after the words, filling as you go
            if (!qDone && room - qw > 40)
                Ui.Bar(dl, new Vector2(x + qw + 8, o.Y + 51), new Vector2(x + room, o.Y + 55), G.QuotaNeed > 0 ? Math.Clamp(G.QuotaHave / G.QuotaNeed, 0f, 1f) : 0f, qDone ? Theme.SageDeep : Theme.RoseDeep, 6f);
        }

        // The grade seal sits on the jug's shoulder, like the Barn's, so it never covers the text
        Ui.Seal(dl, new Vector2(bmin.X + bh / 2 - 4, bmin.Y + bh * 0.2f), 15, Grades.Name(grade), Theme.GradeColor(grade));

        // Needs as four thin bars
        var y = o.Y + 64;   // under the quota line
        var bw = size.X - (x - o.X) - 26;
        var needs = new (string Label, float V, Vector4 C)[]
        {
            ("Fed", cow.Hunger, Theme.HoneyDeep), ("Water", cow.Thirst, Theme.BlueDeep),
            ("Comfy", cow.Comfort, Theme.RoseDeep), ("Happy", cow.Mood, Theme.SageDeep),
        };
        var half = (bw - 10) / 2;
        // The bar sits under the label's full height (so it never cuts through the letters)
        var labelH = Ui.Measure(fonts.Small, "Ag").Y;
        // A farmer who isn't a cow or bull has no needs: no bars
        for (var i = 0; i < (G.Producer ? needs.Length : 0); i++)
        {
            var bx = x + (i % 2) * (half + 10);
            var by = y + (i / 2) * (labelH + 12);
            // "Fed 46m": how long the bonus lasts (twice as long in a dairy)
            var mins = needs[i].V / 100f * Catalog.NeedMinutes / (G.Where.InDairy ? Catalog.InDairyDrain : 1f);
            var label = needs[i].V > 0 ? $"{needs[i].Label} {(mins >= 1 ? $"{mins:0}m" : "<1m")}" : needs[i].Label;
            if (Ui.Measure(fonts.Small, label).X > half) label = needs[i].V > 0 ? $"{needs[i].Label[..1]} {(mins >= 1 ? $"{mins:0}m" : "<1m")}" : needs[i].Label;
            Ui.Text(dl, fonts.Small, label, new Vector2(bx, by), needs[i].V < 20 && needs[i].V > 0 ? Theme.RoseDeep : Theme.InkSoft);
            Ui.Bar(dl, new Vector2(bx, by + labelH + 2), new Vector2(bx + half, by + labelH + 6), needs[i].V / 100f, Theme.NeedColor(needs[i].V, needs[i].C), 6f);
        }

        // Status line
        string status;
        Vector4 col;
        var s = G.Active;
        if (G.Paused)
        {
            status = "Paused";
            col = Theme.InkSoft;
        }
        else if (G.OnBreedStall)
        {
            // In a breeding stall: a bar that fills over the 5 minutes
            status = $"Breeding stall · {DairyGame.Wait(G.BreedStallLeft)} left";
            col = Theme.RoseDeep;
            Ui.Bar(dl, new Vector2(x, o.Y + size.Y - 26), new Vector2(x + bw, o.Y + size.Y - 22), G.BreedStallProgress, Theme.RoseDeep, 6f);
        }
        else if (s != null)
        {
            // What's collected so far: more than what's taken when the stall or the grade adds a bonus
            var bonus = (seedOnly ? s.SeedYield : s.Yield) > 1.001f ? " (bonus)" : "";
            status = seedOnly ? $"Milking · {Units.Oz(s.ExtractedSeed * s.SeedYield, "0.##")} seed{bonus}"
                : $"Milking · {Units.Oz(s.Extracted * s.Yield, "0.#")}" + (s.ExtractedSeed > 0 ? $" + {Units.Oz(s.ExtractedSeed * s.SeedYield, "0.##")} seed" : "") + bonus;
            col = Theme.BlueDeep;
            Ui.Bar(dl, new Vector2(x, o.Y + size.Y - 26), new Vector2(x + bw, o.Y + size.Y - 22), s.Progress, Theme.BlueDeep, 6f);
        }
        else if (G.Spoiled || G.SeedSpoiled)
        {
            status = G.Spoiled && G.SeedSpoiled ? "Milk and seed spoiled!" : G.Spoiled ? "Spoiled!" : "Seed spoiled!";
            col = Theme.Warn;
        }
        else if (G.BreedDoneLine is { } done)
        {
            // Right after a breeding, for 30 seconds
            status = done;
            col = Theme.SageDeep;
        }
        else if (G.InScene)
        {
            // A Corruption scene: who's breeding whom (instead of arousal); before "Full", which can wait for the scene
            status = G.BreedStatusLine;
            col = Theme.RoseDeep;
        }
        else if (overfull || (milkAndSeed && G.SeedFull))
        {
            var left = overfull ? seedOnly ? G.SeedSpoilsIn : G.SpoilsIn : G.SeedSpoilsIn;
            status = left.HasValue && left.Value.TotalHours < 24 ? $"Full! Spoils in {(left.Value.TotalHours >= 1 ? $"{(int)left.Value.TotalHours}h {left.Value.Minutes}m" : $"{left.Value.Minutes}m")}" : "Full, get milked";
            col = Theme.Warn;
        }
        else if (G.Wake == DairyGame.Wakefulness.Asleep)
        {
            status = "Asleep · move to wake up";
            col = Theme.Warn;
        }
        else if (G.Wake == DairyGame.Wakefulness.Dozing)
        {
            status = "Dozing · half-speed milk";
            col = Theme.HoneyDeep;
        }
        else if (G.Tired && G.Producer)
        {
            status = "Tired · half speed today";
            col = Theme.HoneyDeep;
        }
        else if (G.BredLeft > TimeSpan.Zero)
        {
            status = $"Bred · +{G.BredBonusNow * 100:0.#}% for {(int)G.BredLeft.TotalMinutes + 1} min";
            col = Theme.RoseDeep;
        }
        else if (G.Pregnant && G.IsCow)
        {
            status = G.Preg.Stage switch { "first" => "Pregnant · 1st trimester", "second" => "Pregnant · 2nd trimester", "third" => "Pregnant · 3rd trimester", _ => "Pregnant" };
            col = Theme.RoseDeep;
        }
        else if (G.Where.Guest)
        {
            status = $"Visiting {G.GuestHere?.Name ?? "a dairy"}" + (G.Where.Seated ? " · resting" : "");
            col = Theme.SageDeep;
        }
        else if (G.Where.InDairy)
        {
            status = G.Where.Seated ? (G.RestSettleLeft > TimeSpan.Zero ? $"Getting comfy · {Math.Max(1, (int)Math.Ceiling(G.RestSettleLeft.TotalMinutes))}m" : "Sitting in the dairy") : "In the dairy";
            col = Theme.SageDeep;
        }
        else
        {
            status = "Away from the dairy";
            col = Theme.RoseDeep;
        }

        // Farmers and bulls don't make milk: say what they are instead
        if (!G.Producer && !G.Paused && s == null)
        {
            status = $"{char.ToUpperInvariant(G.Role[0])}{G.Role[1..]}{(G.DairyName.Length > 0 ? $" at {G.DairyName}" : "")}{(G.Where.InDairy ? " · here" : "")}";
            col = G.Where.InDairy ? Theme.SageDeep : Theme.InkSoft;
        }

        // At a Grand Creamery: say so the whole time you're there
        if (s == null && !G.Paused && G.CreameryHere is { } here)
        {
            var others = G.CreameryNow?.Here.Count ?? 0;
            status = $"At {here.Name}" + (others > 0 ? $" · {others} other{(others == 1 ? "" : "s")} here" : "");
            col = Theme.BlueDeep;
        }

        // A newer version is out
        if (G.Net.UpdateVersion is { } nv && s == null && !G.Spoiled && !G.SeedSpoiled && !overfull)
        {
            status = "Update needed";   // short so it fits; /xlplugins has the new version
            col = Theme.BlueDeep;
        }

        // Latest message briefly replaces the status
        var now = ImGui.GetTime();
        if (Toasts.Items.Count > 0 && now - Toasts.Items[0].T0 < 4)
        {
            status = Toasts.Items[0].Text;
            col = Toasts.Items[0].Kind == 2 ? Theme.Warn : Theme.Ink;
        }

        var dumpable = G.Spoiled || G.SeedSpoiled;
        var textRight = o.X + size.X - 20 - (dumpable ? 112 : 0);
        dl.PushClipRect(new Vector2(x, o.Y), new Vector2(textRight, o.Y + size.Y), true);
        Ui.Text(dl, fonts.Small, Fit(status, textRight - x), new Vector2(x, o.Y + size.Y - 46), col);
        dl.PopClipRect();

        // Spoiled milk: the only way forward is to pour it out
        if (dumpable &&
            Ui.Button("##huddump", G.Spoiled ? "Dump milk" : "Dump seed", new Vector2(104, 30), "rose", true,
                G.Spoiled ? "Your milk spoiled. Pour it all out (no xp or coins)." : "Your seed spoiled. Pour it all out (no xp or coins).", new Vector2(o.X + size.X - 124, o.Y + size.Y - 54)))
        {
            if (G.Spoiled) G.DumpMilk();
            else G.DumpSeed();
        }

        // Herd Care and Kitchen (each opening its own window), and Scan while you target someone
        var scan = ScanTarget;
        if (ShowHandMilk || ShowKitchen || scan != null)
        {
            var by = o.Y + size.Y - 12;   // (inside the card's frame, shadow included)
            var breed = ShowBreed(scan);
            var count = (ShowHandMilk ? 1 : 0) + (ShowKitchen ? 1 : 0) + (scan != null ? 1 : 0) + (breed ? 1 : 0);
            var bw2 = (size.X - 40 - 10 * (count - 1)) / count;
            var bx = o.X + 20;
            if (ShowHandMilk)
            {
                if (Ui.Button("##hudhandmilk", "Herd Care", new Vector2(bw2, 30), "rose", true, "Your dairy's cows and bulls: milk, groom and feed them.", new Vector2(bx, by)))
                    plugin.Milking.Toggle();
                bx += bw2 + 10;
            }

            if (ShowKitchen)
            {
                var tip = G.Baking is { } bk ? $"{Catalog.Doing(bk.Recipe)} {Catalog.MadeName(bk.Recipe.Makes).ToLowerInvariant()} ({F.Bake!.Done + 1} of {F.Bake.Count})." : "Fill your jugs from the dairy tank and bake.";
                if (Ui.Button("##hudkitchen", G.Baking is { } kb ? (count > 2 ? "Kitchen" : $"Kitchen ({Catalog.Doing(kb.Recipe).ToLowerInvariant()})") : "Kitchen", new Vector2(bw2, 30), "honey", true, tip, new Vector2(bx, by)))
                    plugin.Kitchen.Toggle();
                bx += bw2 + 10;
            }

            if (scan != null)
            {
                var who = scan.Name.TextValue;
                var label = count == 1 ? $"Scan {who}" : "Scan";
                if (Ui.Button("##hudscan", label, new Vector2(bw2, 30), "sage", true, $"See {who}'s milk, bonuses, breeding and pregnancy (if they allow scans).", new Vector2(bx, by)))
                    plugin.Scanner.Open(who, scan.HomeWorld.ValueNullable?.Name.ExtractText() ?? "");
                bx += bw2 + 10;
            }

            if (breed && scan != null)
            {
                var who = scan.Name.TextValue;
                var world = scan.HomeWorld.ValueNullable?.Name.ExtractText() ?? "";
                var on = G.BreedingPlayer(who, world);
                if (Ui.Button("##hudbreed", on ? "Breeding" : "Breed", new Vector2(bw2, 30), on ? "sage" : "rose", true,
                        on ? $"You're the one breeding {who}: when you finish in a scene with them, you breed them. Press again to cancel."
                           : $"Be the one breeding {who}: when you finish in a scene with them, you breed them" + (G.IsCow ? ", and their finish doesn't breed you." : "."),
                        new Vector2(bx, by)))
                    G.ToggleBreed(who, world);
            }
        }

        // Double-click or right-click the card to open the main window (dragging it still moves it)
        if (ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered())
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) plugin.MainWindow.Toggle();
        }
    }
}
