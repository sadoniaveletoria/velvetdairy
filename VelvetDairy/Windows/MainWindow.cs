using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using VelvetDairy.Game;

namespace VelvetDairy.Windows;

/// <summary>Short messages shown at the bottom of the window (and on the HUD).</summary>
public static class Toasts
{
    public sealed record Toast(string Text, int Kind, double T0);

    public static readonly List<Toast> Items = new();

    public static void Add(string text, int kind)
    {
        Items.Insert(0, new Toast(text, kind, ImGui.GetTime()));
        if (Items.Count > 4) Items.RemoveRange(4, Items.Count - 4);
    }

    public static void Prune(double now) => Items.RemoveAll(t => now - t.T0 > 5);
}

public sealed partial class MainWindow : Window
{
    private bool discordChecked, discordBusy;   // Milkers Stats: the Discord link's status was asked for; a link is being made

    private readonly Plugin plugin;
    private readonly Art art;
    private readonly Fonts fonts;

    private FarmSave F => plugin.Config.Farm;
    private DairyGame G => plugin.Game;

    public const int TabBarn = 0, TabRoles = 1, TabPantry = 2, TabShop = 3, TabCreamery = 4, TabDairy = 5, TabDairies = 6, TabProgress = 7, TabSettings = 8;

    private int tab;
    private bool ticked18;
    private bool tickedNoBackup;
    private string typedCode = "";
    private double setupAskedAt = -100;
    private string dairyName = "";
    private string newEmote = "";
    private float shownMilk = -1;
    private bool showHiddenFeed;
    private int seenDump;
    private bool showOwnedUpgrades;
    private int lastWholeOz = -1;
    private readonly List<double> ozPops = new();

    /// <summary>What the bottle should be doing: filling while milk is coming in, draining while you're milked.</summary>
    private Ui.Flow FlowNow()
    {
        if (G.Active != null) return Ui.Flow.Draining;
        return G.MilkComing ? Ui.Flow.Filling : Ui.Flow.Still;
    }

    private const float Pad = 18f;
    private string creameryName = "";
    private float creameryRadius = 8f;

    /// <summary>Opens the window on a tab (used by the HUDs).</summary>
    public void OpenTab(int i)
    {
        tab = i;
        IsOpen = true;
    }

    /// <summary>Opens the Shop on Feed & treats with this item highlighted and scrolled into view (from the Kitchen's Buy buttons).</summary>
    public void OpenShopFor(string itemId)
    {
        tab = TabShop;
        subTabs["shop"] = 0;
        focusFeed = itemId;
        focusFeedUntil = ImGui.GetTime() + 4;
        focusScrolled = false;
        if (F.HiddenFeed!.Contains(itemId)) showHiddenFeed = true;
        IsOpen = true;
        BringToFront();
    }

    private string focusFeed = "";
    private double focusFeedUntil;
    private bool focusScrolled;

    /// <summary>Spoiled milk is tinted a sour yellow.</summary>
    public static readonly Vector4 SourMilk = new(0.93f, 0.88f, 0.60f, 1f);
    /// <summary>A bull's seed: pearly, a little grey-blue next to milk.</summary>
    public static readonly Vector4 SeedTint = new(0.88f, 0.90f, 0.95f, 1f);

    public MainWindow(Plugin plugin, Art art, Fonts fonts)
        : base("Eorzea Milkers" + Channel.TitleSuffix + "##VelvetDairyMain", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.plugin = plugin;
        this.art = art;
        this.fonts = fonts;

        Size = new Vector2(1240, 820);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            // Small enough for a 1280x720 screen (the pages scroll and the cards stack in a narrow window)
            MinimumSize = new Vector2(960, 620),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        plugin.Game.Toast += Toasts.Add;
        dairyName = plugin.Config.Farm.Dairy?.Name ?? "My Dairy";
    }

    /// <summary>Opening it brings your dairy's info up to date (it's checked less often while nothing shows it).</summary>
    public override void OnOpen() => plugin.Net.MineWithin(1);

    /// <summary>Another character logged in: listen to their game and forget what was typed or loaded for the last one.</summary>
    public void OnCharacterChanged()
    {
        plugin.Game.Toast += Toasts.Add;
        dairyName = F.Dairy?.Name ?? "My Dairy";
        creameryName = "";
        listDescription = "";
        listLoaded = false;
        shownMilk = -1;
        lastWholeOz = -1;
        seenDump = 0;
        ticked18 = false;
        tab = TabBarn;
    }

    // =====================================================================
    // Window style: light cream instead of the default dark ImGui
    // =====================================================================

    private int pushedColors;
    private int pushedVars;

    public override void PreDraw()
    {
        void C(ImGuiCol c, Vector4 v)
        {
            ImGui.PushStyleColor(c, v);
            pushedColors++;
        }

        void V(ImGuiStyleVar v, float f)
        {
            ImGui.PushStyleVar(v, f);
            pushedVars++;
        }

        C(ImGuiCol.WindowBg, Theme.Paper);
        C(ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0));
        C(ImGuiCol.PopupBg, Theme.Paper);
        C(ImGuiCol.Border, Theme.Line);
        C(ImGuiCol.TitleBg, Theme.Lighten(Theme.Title, 0.2f));
        C(ImGuiCol.TitleBgActive, Theme.Title);
        C(ImGuiCol.TitleBgCollapsed, Theme.Lighten(Theme.Title, 0.2f));
        C(ImGuiCol.Text, Theme.Ink);
        C(ImGuiCol.TextDisabled, Theme.InkSoft);
        C(ImGuiCol.FrameBg, Theme.CardBg);
        C(ImGuiCol.FrameBgHovered, Theme.Paper);
        C(ImGuiCol.FrameBgActive, Theme.Paper);
        C(ImGuiCol.Button, Theme.CardBg);
        C(ImGuiCol.ButtonHovered, Theme.Rose);
        C(ImGuiCol.ButtonActive, Theme.Rose);
        C(ImGuiCol.Header, Theme.Alpha(Theme.Rose, 0.6f));
        C(ImGuiCol.HeaderHovered, Theme.Rose);
        C(ImGuiCol.HeaderActive, Theme.RoseDeep);
        C(ImGuiCol.CheckMark, Theme.RoseDeep);
        C(ImGuiCol.SliderGrab, Theme.RoseDeep);
        C(ImGuiCol.SliderGrabActive, Theme.Ink);
        C(ImGuiCol.Separator, Theme.Divider);
        C(ImGuiCol.TableBorderLight, Theme.Divider);
        C(ImGuiCol.TableBorderStrong, Theme.Line);
        C(ImGuiCol.TableHeaderBg, new Vector4(0, 0, 0, 0));
        C(ImGuiCol.TableRowBgAlt, Theme.Alpha(Theme.Paper, 0.6f));
        C(ImGuiCol.ScrollbarBg, new Vector4(0, 0, 0, 0));
        C(ImGuiCol.ScrollbarGrab, Theme.Alpha(Theme.RoseDeep, 0.35f));
        C(ImGuiCol.ScrollbarGrabHovered, Theme.Alpha(Theme.RoseDeep, 0.55f));
        C(ImGuiCol.ScrollbarGrabActive, Theme.RoseDeep);
        C(ImGuiCol.ResizeGrip, Theme.Alpha(Theme.RoseDeep, 0.25f));
        C(ImGuiCol.ResizeGripHovered, Theme.Alpha(Theme.RoseDeep, 0.5f));
        C(ImGuiCol.ResizeGripActive, Theme.RoseDeep);

        V(ImGuiStyleVar.WindowRounding, 12f);
        V(ImGuiStyleVar.FrameRounding, 8f);
        V(ImGuiStyleVar.GrabRounding, 8f);
        V(ImGuiStyleVar.ScrollbarSize, 10f);
        V(ImGuiStyleVar.FrameBorderSize, 1f);
        // WindowPadding is a Vector2 style var: pushing a float here is a fatal ImGui error
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        pushedVars++;
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor(pushedColors);
        ImGui.PopStyleVar(pushedVars);
        pushedColors = 0;
        pushedVars = 0;
    }

    // =====================================================================
    // Frame
    // =====================================================================

    public override void Draw()
    {
        // Clicking in Eorzea Milkers's own windows counts as being awake (mouse movement alone doesn't)
        if (ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows) && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) G.Touch();

        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        var winMin = ImGui.GetWindowPos();
        var winMax = winMin + ImGui.GetWindowSize();

        // The plugin's wallpaper behind everything
        var bg = art.Background;
        if (bg != null)
        {
            var (uv0, uv1) = Art.Cover(bg, avail);
            dl.AddImage(bg.Handle, origin, origin + avail, uv0, uv1);
        }
        else dl.AddRectFilled(origin, origin + avail, Ui.U(Theme.Paper));

        var headerH = DrawHeader(dl, origin, avail.X);
        DrawSidebar(dl, origin + new Vector2(0, headerH), avail.Y - headerH);
        var bodyMin = origin + new Vector2(SideW + 24, headerH + 18);
        var bodyMax = origin + avail - new Vector2(16, 12);

        if (!F.Confirmed18) DrawGate(bodyMin, bodyMax);
        else if (plugin.BackupSetupNeeded) DrawBackupSetup(bodyMin, bodyMax);
        else
        {
            DrawPage(bodyMin, bodyMax);
        }

        DrawToasts(ImGui.GetForegroundDrawList(), winMin, winMax);
    }

    /// <summary>
    /// The slim header (0.9.99.25): you and your dairy on the left with your role chips and the week's contract,
    /// and on the right how many are playing, your coins, Discord and the "?" for the guide.
    /// </summary>
    private float DrawHeader(ImDrawListPtr dl, Vector2 o, float width)
    {
        const float h = 64f;
        dl.AddRectFilled(o, o + new Vector2(width, h), Ui.U(Theme.Side));
        dl.AddLine(o + new Vector2(0, h - 1), o + new Vector2(width, h - 1), Ui.U(Theme.RoseDeep, 0.22f), 1f);

        Ui.Avatar(dl, "you", o + new Vector2(18 + 21, h / 2), 21);
        var mx = o.X + 18 + 42 + 14;

        // Your dairy and you in it: name, your roles, the dairy's level and this week's contract
        var member = F.NetMember;
        var dairyTitle = G.Networked ? member?.Dairy ?? "No dairy yet" : F.Dairy?.Name ?? "No dairy yet";
        Ui.Text(dl, fonts.Heading, dairyTitle, new Vector2(mx, o.Y + 8), Theme.Ink);
        var px = mx;
        const float chipY = 37f;
        void Chip(string text, Vector4 fill, Vector4 ink, string? tip = null, float progress = -1)
        {
            var size = Ui.Measure(fonts.Cap, text);
            var a0 = new Vector2(px, o.Y + chipY);
            var a1 = a0 + new Vector2(size.X + 16, 20);
            dl.AddRectFilled(a0, a1, Ui.U(fill), 99);
            // A role's level: how far to the next one, as a darker fill inside the chip
            if (progress > 0) dl.AddRectFilled(a0, new Vector2(a0.X + (a1.X - a0.X) * Math.Clamp(progress, 0f, 1f), a1.Y), Ui.U(Theme.Darken(fill, 0.06f)), 99);
            Ui.Text(dl, fonts.Cap, text, (a0 + a1) / 2, ink, 0.5f, 0.5f);
            if (tip != null && ImGui.IsMouseHoveringRect(a0, a1)) ImGui.SetTooltip(Units.Text(tip));
            px = a1.X + 6;
        }

        foreach (var r in G.MyRoles)
        {
            var (fill, ink) = r switch
            {
                "farmer" => (Theme.FarmerChip, Theme.FarmerInk),
                "bull" => (Theme.BullChip, Theme.BullInk),
                _ => (Theme.CowChip, Theme.CowInk),
            };
            var xp = r switch { "cow" => F.Xp, "farmer" => F.FarmerXp, "bull" => F.BullXp, _ => -1 };
            if (xp < 0)
            {
                Chip(r.ToUpperInvariant(), fill, ink);
                continue;
            }

            var (lvl, into, need) = Leveling.FromXp(xp);
            var name = char.ToUpperInvariant(r[0]) + r[1..];
            var tip = lvl >= Leveling.MaxLevel ? $"{name} level {lvl} (the top level)"
                : $"{name} level {lvl}\n{into:N0} / {need:N0} xp to level {lvl + 1} ({(int)(100f * into / Math.Max(1, need))}%)";
            Chip($"{r.ToUpperInvariant()} {lvl}", fill, ink, tip, lvl >= Leveling.MaxLevel ? 1f : into / (float)Math.Max(1, need));
        }

        if (G.Networked && member != null) Chip($"DAIRY LV {G.DairyLevel}", Theme.DairyChip, Theme.DairyInk);
        // Where you are: in the dairy (or its private place) or away from it
        if (member != null || F.Dairy != null)
        {
            if (G.AtHome)
                Chip(G.InPrivatePlace ? "PRIVATE" : G.Where.Seated ? "RESTING" : "HERE", Theme.FarmerChip, Theme.FarmerInk,
                    (G.InPrivatePlace ? "In your dairy's private place. " : G.Where.Seated ? "Sitting in your dairy. " : "In your dairy. ") + G.Where.Why);
            else if (G.Where.Guest)
                Chip("VISITING", Theme.FarmerChip, Theme.FarmerInk, $"{G.Where.Why} You're a guest: you can be milked on its stalls and cared for here like at home, and your milk goes into its tank. Its farmers can hand milk you (you'll get an Allow first).");
            else if (G.CreameryHere is { } cr)
                Chip("CREAMERY", Theme.DairyChip, Theme.DairyInk, $"At {cr.Name}: ship your contract milk on Dairy > Contract. Milking, care and chores only work inside your dairy.");
            else Chip("AWAY", Theme.Cream, Theme.InkSoft, G.Where.Why + " Milking, care and chores only work inside the dairy.");
        }

        // The week's contract, after the chips
        var cx = px + 10;
        var con = G.Networked ? G.Net.Progress?.Contract : null;
        if (con != null)
        {
            var left = NextMonday() - DateTime.UtcNow;
            Ui.Bar(dl, new Vector2(cx, o.Y + chipY + 8), new Vector2(cx + 110, o.Y + chipY + 13), con.Progress, con.Completed ? Theme.SageDeep : Theme.BlueDeep);
            var ct = con.Completed ? "Contract done!" : $"Contract {Units.Num(con.OzDone, "0")} / {Units.Num(con.OzNeed)} {Units.Unit} · {(int)left.TotalDays}d {left.Hours}h";
            var cs = Ui.Text(dl, fonts.Small, ct, new Vector2(cx + 118, o.Y + chipY + 2), con.Completed ? Theme.SageDeep : Theme.InkSoft);
            if (ImGui.IsMouseHoveringRect(new Vector2(cx, o.Y + chipY), new Vector2(cx + 118 + cs.X, o.Y + chipY + 20)))
                ImGui.SetTooltip(Units.Text(con.Completed ? "Your dairy finished this week's Grand Creamery contract." : $"Your dairy's Grand Creamery contract this week: {Units.Num(con.OzDone, "0")} of {Units.Num(con.OzNeed)} {Units.Unit} shipped, {(int)left.TotalDays}d {left.Hours}h left (Dairy > Contract)."));
        }
        else if (G.Networked && member == null)
            Ui.Text(dl, fonts.Small, "Start your own dairy or get invited (Dairy)", new Vector2(cx, o.Y + chipY + 2), Theme.RoseDeep);
        else if (!G.Networked)
            Ui.Text(dl, fonts.Small, "Playing on your own", new Vector2(cx, o.Y + chipY + 2), Theme.InkSoft);

        // Right side, from the edge in: Discord, coins, online, "?"
        var right = o.X + width - 16;
        foreach (var (id, label, color, tip, open) in HeaderLinks)
        {
            var bw = Ui.Measure(fonts.Label, label.ToUpperInvariant()).X + 28;
            right -= bw;
            if (Ui.Button(id, label, new Vector2(bw, 30), color, true, tip, new Vector2(right, o.Y + (h - 30) / 2))) open();
            right -= 18;
        }

        var coins = $"{F.Coins:N0}";
        var cw = Ui.Measure(fonts.Heading, coins).X;
        Ui.Text(dl, fonts.Heading, coins, new Vector2(right, o.Y + h / 2), Theme.Ink, 1f, 0.5f);
        Ui.Icon(dl, "coin", new Vector2(right - cw - 14, o.Y + h / 2), 11);
        if (ImGui.IsMouseHoveringRect(new Vector2(right - cw - 26, o.Y + 12), new Vector2(right, o.Y + h - 12))) ImGui.SetTooltip("Your coins");
        right -= cw + 26 + 18;

        // How many people are playing right now
        if (G.Net.Last != null)
        {
            var online = $"{G.Net.Last.Online:N0} online";
            var ow = Ui.Measure(fonts.Small, online).X;
            Ui.Text(dl, fonts.Small, online, new Vector2(right, o.Y + h / 2), Theme.SageDeep, 1f, 0.5f);
            dl.AddCircleFilled(new Vector2(right - ow - 9, o.Y + h / 2), 4f, Ui.U(Theme.SageDeep));
            right -= ow + 18 + 16;
        }

        // "?" opens How to play
        var qc = new Vector2(right - 13, o.Y + h / 2);
        ImGui.SetCursorScreenPos(qc - new Vector2(13, 13));
        if (ImGui.InvisibleButton("##guidebtn", new Vector2(26, 26))) plugin.Guide.Open();
        var qh = ImGui.IsItemHovered();
        if (qh) ImGui.SetTooltip(Units.Text("How to play (/milkers guide)"));
        dl.AddCircleFilled(qc, 13f, Ui.U(qh ? Theme.Rose : Theme.CardBg));
        dl.AddCircle(qc, 13f, Ui.U(Theme.Line), 0, 1f);
        Ui.Text(dl, fonts.Label, "?", qc, Theme.RoseDeep, 0.5f, 0.5f);

        return h;
    }

    private const float SideW = 184f;

    /// <summary>The plugins Eorzea Milkers works with, at the bottom of the sidebar (a green dot and the name when installed), and the version.
    /// Hover a plugin for what it's for; click a missing one to copy its repository link.</summary>
    private void DrawCompanions(ImDrawListPtr dl, Vector2 o, float h, float y)
    {
        // The helper plugins, at the bottom
        var all = plugin.Companions.All(G.Now);
        var lineH = Ui.Measure(fonts.Small, "Ag").Y + 3;
        var top = o.Y + h - 12 - all.Count * lineH - 24 - lineH - 4;   // the plugins, then this plugin's version
        if (top < y + 8) return;   // a very short window
        dl.AddLine(new Vector2(o.X + 14, top), new Vector2(o.X + SideW - 14, top), Ui.U(Theme.Line), 1f);
        Ui.Text(dl, fonts.Cap, "WORKS WITH", new Vector2(o.X + 18, top + 6), Theme.InkSoft);
        var ly = top + 24;
        foreach (var c in all)
        {
            var center = new Vector2(o.X + 22, ly + lineH / 2 - 1);
            if (c.On) dl.AddCircleFilled(center, 4f, Ui.U(Theme.SageDeep));
            else dl.AddCircle(center, 4f, Ui.U(Theme.InkSoft), 0, 1.3f);
            Ui.Text(dl, fonts.Small, c.Name, new Vector2(o.X + 32, ly), c.On ? Theme.SageDeep : Theme.InkSoft);
            if (ImGui.IsMouseHoveringRect(new Vector2(o.X + 12, ly), new Vector2(o.X + SideW - 8, ly + lineH)))
            {
                ImGui.SetTooltip($"{c.Name}: {(c.On ? "installed" : "not installed")}\nFor {c.For}." +
                                 (c.On ? "" : c.Repo.Length > 0 ? $"\nClick to copy its repository link, then add it in /xlsettings > Experimental > Custom Plugin Repositories.\n{c.Repo}" : "\nInstall it from /xlplugins.") +
                                 "\nNone of these are needed to play; each one turns on more.");
                if (!c.On && c.Repo.Length > 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    ImGui.SetClipboardText(c.Repo);
                    G.Notify($"Copied the {c.Name} repository link.", 1);
                }
            }

            ly += lineH;
        }

        // Which version of Eorzea Milkers this is (handy when asking for help)
        // All four parts (0.9.99.36: the last one is the update), without a trailing .0
        var v = System.Version.TryParse(Plugin.Version, out var pv) ? (pv.Revision > 0 ? $"{pv.Major}.{pv.Minor}.{pv.Build}.{pv.Revision}" : $"{pv.Major}.{pv.Minor}.{pv.Build}") : Plugin.Version;
        // The longest that fits inside the sidebar's paper (measured, so it never spills over the edge)
        var room = SideW - 18 - 16;
        var text = new[] { $"Eorzea Milkers v{v}", $"Milkers v{v}", $"v{v}" }.First(t => Ui.Measure(fonts.Tiny, t).X <= room || t.StartsWith('v'));
        Ui.Text(dl, fonts.Tiny, text, new Vector2(o.X + 18, ly + 6), Theme.InkSoft);
        if (ImGui.IsMouseHoveringRect(new Vector2(o.X + 12, ly + 4), new Vector2(o.X + SideW - 8, ly + 4 + lineH)))
            ImGui.SetTooltip("Your Eorzea Milkers version. /milkers changes shows what's new.");
    }

    /// <summary>Link buttons in the header's bottom-right corner, from the right edge inwards (a Donate button can go here later).</summary>
    private static readonly (string Id, string Label, string Color, string Tip, Action Open)[] HeaderLinks =
    {
        ("##headdiscord", "Discord", "blue", "The Eorzea Milkers Discord (18+): questions, finding a dairy, update news and testing builds. Opens in your browser.", Plugin.OpenDiscord),
    };

    // ----- Sub-tabs: a row of small pills under the main tabs -----

    private readonly Dictionary<string, int> subTabs = new();

    private int Sub(string id) => subTabs.TryGetValue(id, out var v) ? v : 0;

    /// <summary>In-page filters as small chips (0.9.99.25). Returns where the content starts.</summary>
    private Vector2 SubTabs(string id, string[] labels, Vector2 min, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var sel = Math.Clamp(Sub(id), 0, labels.Length - 1);
        const float h = 28f;
        var x = min.X;
        for (var i = 0; i < labels.Length; i++)
        {
            var size = Ui.Measure(fonts.Small, labels[i]);
            var bw = size.X + 26;
            var p = new Vector2(x, min.Y);
            ImGui.SetCursorScreenPos(p);
            if (ImGui.InvisibleButton($"##sub{id}{i}", new Vector2(bw, h))) sel = i;
            var hov = ImGui.IsItemHovered();
            var on = sel == i;
            var fill = on ? Theme.Bubblegum : hov ? Theme.Lighten(Theme.Rose, 0.3f) : Theme.CardBg;
            dl.AddRectFilled(p + new Vector2(0, 2), p + new Vector2(bw, h + 2), Ui.U(Theme.Darken(on ? Theme.Bubblegum : Theme.Rose, 0.12f)), h / 2);
            dl.AddRectFilled(p, p + new Vector2(bw, h), Ui.U(fill), h / 2);
            Ui.Text(dl, fonts.Small, labels[i], p + new Vector2(bw / 2, h / 2), on ? new Vector4(1, 1, 1, 1) : Theme.CowInk, 0.5f, 0.5f);
            x += bw + 6;
        }

        subTabs[id] = sel;
        return new Vector2(min.X, min.Y + h + 12);
    }

    /// <summary>The page's one row of tabs (0.9.99.25): segments in a soft tray. Returns the picked index.</summary>
    private int Segmented(string id, string[] labels, int sel, Vector2 at, out float right)
    {
        var dl = ImGui.GetWindowDrawList();
        const float h = 32f, pad = 3f;
        var widths = labels.Select(l => Ui.Measure(fonts.Small, l).X + 30).ToArray();
        var total = widths.Sum() + pad * 2;
        dl.AddRectFilled(at, at + new Vector2(total, h), Ui.U(Theme.Cream), h / 2);
        var x = at.X + pad;
        for (var i = 0; i < labels.Length; i++)
        {
            var p = new Vector2(x, at.Y + pad);
            var sz = new Vector2(widths[i], h - pad * 2);
            ImGui.SetCursorScreenPos(p);
            if (ImGui.InvisibleButton($"##seg{id}{i}", sz)) sel = i;
            var hov = ImGui.IsItemHovered();
            if (i == sel)
            {
                dl.AddRectFilled(p + new Vector2(0, 1.5f), p + sz + new Vector2(0, 1.5f), Ui.U(Theme.Darken(Theme.Bubblegum, 0.15f)), sz.Y / 2);
                dl.AddRectFilled(p, p + sz, Ui.U(Theme.Bubblegum), sz.Y / 2);
                dl.AddRectFilled(p + new Vector2(sz.Y * 0.4f, 2), new Vector2(p.X + sz.X - sz.Y * 0.4f, p.Y + sz.Y * 0.42f), Ui.U(new Vector4(1, 1, 1, 1), 0.3f), sz.Y / 2);
            }
            else if (hov) dl.AddRectFilled(p, p + sz, Ui.U(Theme.CardBg, 0.6f), sz.Y / 2);

            Ui.Text(dl, fonts.Small, labels[i], p + sz / 2, i == sel ? new Vector4(1, 1, 1, 1) : Theme.CowInk, 0.5f, 0.5f);
            x += widths[i];
        }

        right = at.X + total;
        return sel;
    }

    /// <summary>A centered column at most maxWidth wide, for screens with one list.</summary>
    private static (Vector2 Min, Vector2 Max) Column(Vector2 min, Vector2 max, float maxWidth)
    {
        var w = Math.Min(max.X - min.X, maxWidth);
        var x = min.X + (max.X - min.X - w) / 2;
        return (new Vector2(x, min.Y), new Vector2(x + w, max.Y));
    }

    private void DrawToasts(ImDrawListPtr dl, Vector2 winMin, Vector2 winMax)
    {
        var now = ImGui.GetTime();
        Toasts.Prune(now);
        var y = winMax.Y - 24;
        foreach (var t in Toasts.Items)
        {
            var age = (float)(now - t.T0);
            var a = age < 0.25f ? age / 0.25f : age > 4.4f ? Math.Max(0, (5f - age) / 0.6f) : 1f;
            var size = Ui.Measure(null, t.Text);
            var min = new Vector2((winMin.X + winMax.X) / 2 - size.X / 2 - 18, y - size.Y - 14);
            var max = new Vector2((winMin.X + winMax.X) / 2 + size.X / 2 + 18, y);
            var c = t.Kind == 2 ? Theme.Warn : t.Kind == 1 ? Theme.SageDeep : Theme.BlueDeep;
            dl.AddRectFilled(min + new Vector2(0, 3), max + new Vector2(0, 3), Ui.U(Theme.Shadow, a), 99);
            dl.AddRectFilled(min, max, Ui.U(Theme.Paper, 0.98f * a), 99);
            dl.AddRect(min, max, Ui.U(c, 0.8f * a), 99, ImDrawFlags.None, 1.5f);
            dl.AddText(min + new Vector2(18, 7), Ui.U(Theme.Ink, a), t.Text);
            y = min.Y - 6;
        }
    }

    // =====================================================================
    // Layout helpers
    // =====================================================================

    /// <summary>A card with a heading and a scrolling body. body gets the usable width.</summary>
    private void Panel(string id, Vector2 min, Vector2 max, string title, Action<float> body, bool blue = false)
    {
        var dl = ImGui.GetWindowDrawList();
        Ui.Card(dl, min, max, blue);
        var inMin = min + new Vector2(20, 16);
        var inMax = max - new Vector2(14, 12);
        Ui.Eyebrow(dl, title, inMin, inMax.X - inMin.X);
        ImGui.SetCursorScreenPos(inMin + new Vector2(0, 28));
        var size = inMax - inMin - new Vector2(0, 28);
        if (size.X > 10 && size.Y > 10 && ImGui.BeginChild(id, size, false))
        {
            body(ImGui.GetContentRegionAvail().X);
            ImGui.Dummy(new Vector2(0, 4));
        }

        if (size.X > 10 && size.Y > 10) ImGui.EndChild();
    }

    private sealed record Btn(string Id, string Label, string Color, bool Enabled = true, string? Tip = null, float Width = 0);

    private sealed record Line(string Text, Vector4 Color);

    private float BtnWidth(Btn b) => b.Width > 0 ? b.Width : Math.Max(72, Ui.ButtonTextWidth(b.Label) + 28);

    /// <summary>
    /// One list entry that sizes itself: icon on the left, a title and wrapped lines of text, an optional progress bar,
    /// and buttons. Buttons sit on the right when there's room and move under the text when there isn't.
    /// Returns the index of the button that was clicked, or -1.
    /// </summary>
    private int ListRow(Action<Vector2>? icon, string title, Vector4 titleColor, IReadOnlyList<Line> lines, IReadOnlyList<Btn> buttons, float width,
        float barT = -1, Vector4? barColor = null)
    {
        const float gap = 6f, bh = 30f, iconR = 16f;
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var iconW = icon != null ? iconR * 2 + 12 : 0;
        var widths = buttons.Select(BtnWidth).ToArray();
        var btnW = widths.Sum() + gap * Math.Max(0, widths.Length - 1);
        // Keep buttons beside the text whenever the text still gets a sensible column (it wraps)
        // (a text column under 240 px squashes addresses into narrow stacks, so then the buttons go underneath)
        var inline = buttons.Count == 0 || width - iconW - btnW - 14 >= (buttons.Count == 1 ? 160 : 240);
        // A little slack on the right so text never runs right up to the button or the card's edge
        var textW = Math.Max(60, (inline ? width - iconW - (buttons.Count > 0 ? btnW + 14 : 0) : width - iconW) - 10);
        var tx = p.X + iconW;

        // Text, wrapped to its column. The group keeps every line indented past the icon
        // (without it, each new line jumps back to the left edge of the panel).
        ImGui.SetCursorScreenPos(new Vector2(tx, p.Y + 4));
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + textW);
        using (fonts.For(fonts.Row, title)!.Push()) WordLines(titleColor, title, textW);
        foreach (var l in lines)
            if (l.Text.Length > 0) WordLines(l.Color, Units.Text(l.Text), textW);
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
        var textBottom = ImGui.GetItemRectMax().Y + 2;
        if (barT >= 0)
        {
            Ui.Bar(dl, new Vector2(tx, textBottom + 3), new Vector2(tx + textW, textBottom + 13), barT, barColor ?? Theme.BlueDeep);
            textBottom += 18;
        }

        // Buttons beside the text, or under it (wrapping onto more lines) on narrow panels
        var pos = new Vector2[buttons.Count];
        if (inline)
        {
            var bx = p.X + width - btnW;
            var by = p.Y + Math.Max(4, (textBottom - p.Y - bh) / 2);
            for (var i = 0; i < buttons.Count; i++)
            {
                pos[i] = new Vector2(bx, by);
                bx += widths[i] + gap;
            }
        }
        else
        {
            float bx = tx, by = textBottom + 2;
            for (var i = 0; i < buttons.Count; i++)
            {
                if (bx > tx && bx + widths[i] > p.X + width)
                {
                    bx = tx;
                    by += bh + gap;
                }

                pos[i] = new Vector2(bx, by);
                bx += widths[i] + gap;
            }
        }

        var buttonsBottom = buttons.Count == 0 ? textBottom : pos.Max(v => v.Y) + bh;
        var bottom = Math.Max(textBottom, buttonsBottom) + 9;
        icon?.Invoke(new Vector2(p.X + iconR + 2, p.Y + Math.Min(iconR + 8, (bottom - p.Y) / 2)));

        var clicked = -1;
        for (var i = 0; i < buttons.Count; i++)
        {
            var b = buttons[i];
            if (Ui.Button(b.Id, b.Label, new Vector2(widths[i], bh), b.Color, b.Enabled, b.Tip, pos[i])) clicked = i;
        }

        // A soft line between rows, faded at both ends
        dl.AddRectFilledMultiColor(new Vector2(p.X, bottom), new Vector2(p.X + width / 2, bottom + 1),
            Ui.U(Theme.Divider, 0f), Ui.U(Theme.Divider, 0.8f), Ui.U(Theme.Divider, 0.8f), Ui.U(Theme.Divider, 0f));
        dl.AddRectFilledMultiColor(new Vector2(p.X + width / 2, bottom), new Vector2(p.X + width, bottom + 1),
            Ui.U(Theme.Divider, 0.8f), Ui.U(Theme.Divider, 0f), Ui.U(Theme.Divider, 0f), Ui.U(Theme.Divider, 0.8f));
        ImGui.SetCursorScreenPos(new Vector2(p.X, bottom + 8));
        ImGui.Dummy(new Vector2(width, 1));
        return clicked;
    }

    /// <summary>Simple list row with one button.</summary>
    /// <summary>What the Comfy care cell says: resting happens by itself when you sit on furniture in your dairy.</summary>
    private string RestLine(TimeSpan settle, TimeSpan cooldown, string? restProblem, bool careOk) =>
        settle > TimeSpan.Zero ? $"Getting comfy · stay seated {DairyGame.Wait(settle)} for +{G.ComfyNow * 100:0}%"
        : !careOk ? "Sit on furniture in your dairy"
        : restProblem != null ? "Sit on furniture in your dairy to get comfy"
        : F.Cow.Comfort >= 99.5f ? "Fully comfy"
        : "Settling in...";

    private bool Row(string id, string icon, string title, string sub, string button, string color, bool enabled, string? tip, float width)
    {
        var buttons = button.Length > 0 ? new[] { new Btn(id, button, color, enabled, tip) } : Array.Empty<Btn>();
        return ListRow(Ico(icon, enabled || button.Length == 0 ? 1f : 0.65f), title, Theme.Ink, new[] { new Line(sub, Theme.InkSoft) }, buttons, width) == 0;
    }

    private static Action<Vector2> Ico(string name, float alpha = 1f) => c => Ui.Icon(ImGui.GetWindowDrawList(), name, c, 16, alpha);

    /// <summary>A row of buttons at the cursor that wraps onto new lines when it runs out of room.</summary>
    private int Buttons(IReadOnlyList<Btn> buttons, float width)
    {
        const float gap = 6f, bh = 30f;
        var p = ImGui.GetCursorScreenPos();
        float x = p.X, y = p.Y;
        var clicked = -1;
        for (var i = 0; i < buttons.Count; i++)
        {
            var w = BtnWidth(buttons[i]);
            if (x > p.X && x + w > p.X + width)
            {
                x = p.X;
                y += bh + gap;
            }

            var b = buttons[i];
            if (Ui.Button(b.Id, b.Label, new Vector2(w, bh), b.Color, b.Enabled, b.Tip, new Vector2(x, y))) clicked = i;
            x += w + gap;
        }

        ImGui.SetCursorScreenPos(new Vector2(p.X, y + bh + 6));
        ImGui.Dummy(new Vector2(width, 1));
        return clicked;
    }

    private static void Gap(float h = 8) => ImGui.Dummy(new Vector2(0, h));

    private void SubHeading(string text, float width)
    {
        Gap(6);
        var dl = ImGui.GetWindowDrawList();
        Ui.Eyebrow(dl, text, ImGui.GetCursorScreenPos(), width);
        Gap(24);
    }

    private static string Mins(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds}s" : $"{Math.Max(0, t.Seconds)}s";

    // =====================================================================
    // 18+ gate
    // =====================================================================

    private void DrawGate(Vector2 min, Vector2 max)
    {
        var w = 560f;
        var h = 300f;
        var c = (min + max) / 2;
        var pmin = c - new Vector2(w / 2, h / 2);
        Panel("##gate", pmin, pmin + new Vector2(w, h), "Adults only", width =>
        {
            Ui.Wrapped("Eorzea Milkers is an adult roleplay dairy game. Play a cow or a bull who gets milked at stalls or by a farmer you trust, " +
                       "a farmer who cares for the herd and delivers the milk, or the owner who runs the dairy. Reach your daily quota to get paid.", Theme.Ink, width);
            Gap(10);
            Ui.Wrapped("Everything happens in this window and your own chat log. Nothing is ever said in public chat, and nothing moves your character for you.", Theme.InkSoft, width);
            Gap(14);
            Ui.Check("I'm 18 or older##gate18", ref ticked18);
            Gap(10);
            if (Ui.Button("##gateok", "Open the barn", new Vector2(200, 40), "rose", ticked18))
            {
                F.Confirmed18 = true;
                plugin.SaveConfig();
            }
        });
    }

    /// <summary>
    /// Before playing: back up once and confirm the recovery code (type its last 5 characters), so a lost save can
    /// always come back. Or choose to play without the network, knowing a lost save can't be recovered.
    /// </summary>
    private void DrawBackupSetup(Vector2 min, Vector2 max)
    {
        var w = Math.Min(620f, max.X - min.X);
        var h = Math.Min(F.NetEnabled ? 470f : 330f, max.Y - min.Y);
        var c = (min + max) / 2;
        var pmin = c - new Vector2(w / 2, h / 2);
        Panel("##backupsetup", pmin, pmin + new Vector2(w, h), "Protect your save", width =>
        {
            Ui.Wrapped("Before you play: your save is backed up on the Eorzea Milkers server, so a new PC, a reinstall or a lost settings file " +
                       "never costs you your progress or your dairy. This takes a minute, once.", Theme.Ink, width);
            Gap(10);

            if (!F.NetEnabled)
            {
                Ui.Wrapped("Backups need the Eorzea Milkers Network, which is off.", Theme.InkSoft, width);
                Gap(6);
                if (Ui.Button("##setupneton", "Turn on the network", new Vector2(220, 34), "rose"))
                {
                    F.NetEnabled = true;
                    plugin.SaveConfig();
                }

                DrawNoBackupChoice(width);
                return;
            }

            // 1. The first backup
            var net = plugin.Net;
            var backedUp = net.LastBackupUtc.HasValue;
            if (!backedUp && net.Active && ImGui.GetTime() - setupAskedAt > 30)
            {
                setupAskedAt = ImGui.GetTime();
                net.BackupNow();
            }

            TextLine(backedUp ? Theme.SageDeep : Theme.Ink,
                backedUp ? "1. Backed up." : net.Active ? "1. Backing up your save..." : "1. Connecting to the network...");
            if (!backedUp && net.BackupNote.Length > 0) Ui.Wrapped(net.BackupNote, Theme.Warn, width);
            Gap(8);

            // 2. The recovery code
            var code = net.RecoveryCode();
            TextLine(Theme.Ink, "2. Your recovery code. Screenshot it or write it down: with it, any new install gets everything back.");
            Ui.Wrapped(code, Theme.RoseDeep, width);
            if (Ui.Button("##setupcopy", "Copy", new Vector2(80, 26), "cream", code.Length > 0)) ImGui.SetClipboardText(code);
            ImGui.SameLine();
            TextLine(Theme.InkSoft, "Keep it private: anyone with it can sign in as you.");
            Gap(8);

            // 3. Prove it was saved
            var tail = new string(code.Where(char.IsLetterOrDigit).ToArray());
            tail = tail.Length >= 5 ? tail[^5..] : tail;
            TextLine(Theme.Ink, "3. To show you saved it, type its last 5 characters:");
            ImGui.SetNextItemWidth(120);
            ImGui.InputText("##setuptail", ref typedCode, 12);
            var typed = new string(typedCode.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            var match = tail.Length == 5 && typed == tail;
            if (typed.Length >= 5 && !match)
            {
                ImGui.SameLine();
                TextLine(Theme.Warn, "That doesn't match.");
            }

            Gap(10);
            if (Ui.Button("##setupdone", "Done, let me play", new Vector2(220, 38), "rose", backedUp && match,
                    !backedUp ? "Waiting for the first backup." : !match ? "Type the last 5 characters of your recovery code." : "You're protected."))
            {
                F.BackupReady = true;
                typedCode = "";
                plugin.SaveConfig();
                plugin.Tutorial.CheckFirstRun();
            }

            ImGui.SameLine();
            TextLine(Theme.InkSoft, "Lost the code later? #restore-save in the Discord.");
            DrawNoBackupChoice(width);
        });
    }

    private void DrawNoBackupChoice(float width)
    {
        Gap(14);
        ImGui.Separator();
        Gap(4);
        TextLine(Theme.InkSoft, "Rather play without the network?");
        Ui.Check("I understand that if I lose my save, it can't be recovered##setupnobackup", ref tickedNoBackup);
        ImGui.SameLine();
        if (Ui.Button("##setupoptout", "Play without backups", new Vector2(180, 26), "cream", tickedNoBackup,
                "Turns the network off: no backups, no dairies with other players. You can set backups up later in Settings."))
        {
            F.BackupOptOut = true;
            F.NetEnabled = false;
            tickedNoBackup = false;
            plugin.SaveConfig();
            plugin.Tutorial.CheckFirstRun();
        }
    }

    // =====================================================================
    // Barn
    // =====================================================================

    private void DrawFarmBarn(Vector2 min, Vector2 max)
    {
        Flow("##farmbarn", min, max, new[]
        {
            new Card("Farm work", w =>
            {
                DrawFarmerButtons(w);
                DrawCleanStalls(w);
            }),
        }, new[]
        {
            new Card(G.IsFarmer ? $"Farmer level {G.FarmerLevel}" : "Your work", DrawFarmerTankSummary),
            new Card("Today's goals", DrawDaily),
        }, -1);
    }

    private void DrawBottleCard(Vector2 min, Vector2 max)
    {
        var dl = ImGui.GetWindowDrawList();
        Ui.Card(dl, min, max);
        var cow = F.Cow;
        // A bull who isn't a cow sees his seed vials here; a cow who's also a bull gets a small vial in the corner
        var seedOnly = !G.ProducesMilk && G.ProducesSeed;
        var both = G.ProducesMilk && G.ProducesSeed;
        var cap = seedOnly ? G.SeedCapacity : G.Capacity;
        var size = seedOnly ? G.VialSize : G.BottleSize;
        var count = G.BottleCount;
        var spoiled = seedOnly ? G.SeedSpoiled : G.Spoiled;
        var overfull = seedOnly ? G.SeedFull : G.Overfull;
        var unit = seedOnly ? 0.1f : 1f;   // "+0.1 oz" pops for seed

        // Ease the shown level toward the real one so filling and draining animate
        var target = seedOnly ? cow.Seed : cow.Milk;
        var serial = G.DumpSerial + G.SeedDumpSerial * 1000;
        if (seenDump != serial)
        {
            seenDump = serial;
            shownMilk = target;
        }

        shownMilk = shownMilk < 0 ? target : shownMilk + (target - shownMilk) * Math.Min(1f, ImGui.GetIO().DeltaTime * 4f);

        // The big bottle is the one filling right now; full ones sit in the row underneath
        var full = Math.Min(count, (int)(shownMilk / size + 0.001f));
        var current = full >= count ? count - 1 : full;
        var frac = full >= count ? 1f : Math.Clamp((shownMilk - full * size) / size, 0f, 1f);

        var w = max.X - min.X;
        var rowH = count > 1 ? 58f : 0f;
        var bh = Math.Clamp(max.Y - min.Y - 150 - rowH, 80f, 380f);
        var bw = bh / 2f;
        var bmin = new Vector2(min.X + (w - bw) / 2 - 8, min.Y + 26);
        var milking = G.Active != null;
        var tint = spoiled ? SourMilk
            : seedOnly ? SeedTint
            : milking && G.Active!.Kind == SessionKind.Hand ? new Vector4(1f, 0.97f, 0.96f, 1f) : (Vector4?)null;
        Ui.Bottle(dl, bmin, new Vector2(bw, bh), frac, seedOnly ? (milking ? Ui.Flow.Draining : G.SeedComing ? Ui.Flow.Filling : Ui.Flow.Still) : FlowNow(), tint, G.BottleTier);
        if (both) DrawSeedVial(dl, new Vector2(min.X + 34, min.Y + 28), Math.Max(60f, bh * 0.4f));

        // "+1 oz" floats up from the surface each time another whole ounce comes in
        var whole = (int)MathF.Floor(target / unit);
        if (lastWholeOz >= 0 && whole > lastWholeOz && G.Active == null) ozPops.Add(ImGui.GetTime());
        lastWholeOz = whole;
        var nowT = ImGui.GetTime();
        ozPops.RemoveAll(t0 => nowT - t0 > 1.6);
        var surface = bmin.Y + bh * (0.96f - 0.70f * frac);
        foreach (var t0 in ozPops)
        {
            var a = (float)((nowT - t0) / 1.6);
            Ui.Text(dl, fonts.Label, seedOnly ? Units.Oz(0.1f, "0.0").ToUpperInvariant() : Units.Oz(1).ToUpperInvariant(), new Vector2(bmin.X + bw + 4, surface - 10 - a * 34), Theme.Alpha(Theme.SageDeep, 1f - a), 0f, 0.5f);
        }

        // Grade seal on the bottle's shoulder
        var grade = seedOnly ? G.SeedGrade : G.CurrentGrade;
        var sealC = new Vector2(bmin.X + bw + 6, bmin.Y + bh * 0.3f);
        Ui.Seal(dl, sealC, 28, Grades.Name(grade), Theme.GradeColor(grade));
        if (ImGui.IsMouseHoveringRect(sealC - new Vector2(28, 28), sealC + new Vector2(28, 28)) && seedOnly)
            ImGui.SetTooltip(SeedGradeTip());
        else if (ImGui.IsMouseHoveringRect(sealC - new Vector2(28, 28), sealC + new Vector2(28, 28)))
            ImGui.SetTooltip($"Grade {Grades.Name(grade)} ({Grades.All[grade].Blurb}) if you're milked now.\nHigher grades raise your quota pay and milk you faster.\nYour grade comes from your milk quality, and stays up as long as you're milked every few days." +
                (G.GradeSlip > 0 ? $"\nSlipped {G.GradeSlip} grade{(G.GradeSlip > 1 ? "s" : "")}: it's been a while since you were milked. Get milked to bring it back." : "") +
                (cow.Taint > 0 ? "\nOff taste from dumped milk: one grade lower until it wears off." : "") +
                "\nHand milking makes up one lost grade." + GradeCapNote());

        var y = bmin.Y + bh + 6;
        var cx = min.X + w / 2;
        Ui.Text(dl, fonts.Title, Units.NumLike(target, cap, seedOnly ? "0.##" : "0.#"), new Vector2(cx - 6, y), Theme.Ink, 1f);
        Ui.Text(dl, fonts.Heading, $"/ {Units.Oz(cap, seedOnly ? "0.#" : "0")}", new Vector2(cx, y + 14), Theme.InkSoft);
        y += 46;

        // Milk speed, with what goes into it on hover
        string line;
        Vector4 col = Theme.InkSoft;
        if (spoiled)
        {
            line = "Spoiled! Dump it";
            col = Theme.Warn;
        }
        else if (overfull)
        {
            var left = seedOnly ? G.SeedSpoilsIn : G.SpoilsIn;
            line = left.HasValue ? $"Full! Spoils in {Mins(left.Value)}" : count > 1 ? (seedOnly ? "All vials full! Get milked" : "All bottles full! Get milked") : "Full! Get milked soon";
            col = Theme.Warn;
        }
        else if (milking) line = "Being milked";
        else line = seedOnly ? $"+{Units.Oz(G.SeedPerMinute(), "0.000")} a minute" : $"+{Units.Oz(G.ProductionPerMinute(), "0.00")} a minute";
        var ls = Ui.Text(dl, fonts.Label, line.ToUpperInvariant(), new Vector2(cx, y), col, 0.5f);
        if (!milking && ImGui.IsMouseHoveringRect(new Vector2(cx - ls.X / 2, y), new Vector2(cx + ls.X / 2, y + ls.Y)))
        {
            var tip = (seedOnly ? "Seed speed\n" : "Milk speed\n") + string.Join("\n", (seedOnly ? G.SeedRateParts() : G.RateParts()).Select(r => $"  {r.Name}: x{r.Multiplier:0.00}"));
            tip += "\nFed, Watered, Comfy and Happy each add a bonus while their bar lasts; all four make you Contented. Level, treats and resting add more.";
            ImGui.SetTooltip(Units.Text(tip));
        }

        y += 24;
        if (spoiled)
        {
            if (Ui.Button("##dumpmain", seedOnly ? "Dump seed" : "Dump milk", new Vector2(150, 36), "rose", true,
                    seedOnly ? "Pour it all out. You get nothing for it, and your seed grade is one lower for a while." : "Pour it all out. You get nothing for it, and your milk tastes off for a while.", new Vector2(cx - 75, y)))
            {
                if (seedOnly) G.DumpSeed();
                else G.DumpMilk();
            }

            return;
        }

        // (Resting, Contented, treat boost and the like show under "How you're doing")
        y += 6;

        // Row of small bottles when you own more than one
        var label = seedOnly
            ? count > 1 ? $"Seed vial {current + 1} of {count}" : $"Seed vial · {Units.Oz(size, "0.#")}"
            : count > 1 ? $"{G.BottleName} · bottle {current + 1} of {count}" : $"{G.BottleName} bottle · {Units.Oz(size, "0")}";
        if (count == 1)
        {
            Ui.Text(dl, null, label, new Vector2(cx, y), Theme.InkSoft, 0.5f);
            return;
        }

        const float mh = 40f, mw = 20f, gap = 10f;
        var rowW = count * mw + (count - 1) * gap;
        var mx = cx - rowW / 2;
        for (var i = 0; i < count; i++)
        {
            var f = i < full ? 1f : i == full ? frac : 0f;
            var mmin = new Vector2(mx + i * (mw + gap), y);
            Ui.Bottle(dl, mmin, new Vector2(mw, mh), f, Ui.Flow.Still, seedOnly ? SeedTint : (Vector4?)null, G.BottleTier);
            if (i == current) dl.AddLine(new Vector2(mmin.X + 2, y + mh + 3), new Vector2(mmin.X + mw - 2, y + mh + 3), Ui.U(Theme.RoseDeep), 2f);
        }

        Ui.Text(dl, fonts.Small, label, new Vector2(cx, y + mh + 8), Theme.InkSoft, 0.5f);
    }

    /// <summary>What's going on with you right now, as one short green line: resting, contented, a treat boost, an off taste.</summary>
    private string StatusLine()
    {
        var cow = F.Cow;
        var seedOnly = !G.ProducesMilk && G.ProducesSeed;
        var extras = new List<string>();
        if (seedOnly ? cow.SeedTaint > 0 : cow.Taint > 0) extras.Add("Off taste");
        var slip = seedOnly ? G.SeedSlip : G.GradeSlip;
        if (slip > 0) extras.Add($"Grade slipped {slip}");
        if (G.Where.InDairy && G.Where.Seated && G.Active == null) extras.Add(G.RestSettleLeft > TimeSpan.Zero ? $"Getting comfy {Mins(G.RestSettleLeft)}" : "Sitting");
        if (G.Contented) extras.Add("Contented");
        if (G.BoostLeft > TimeSpan.Zero) extras.Add($"Treat boost {Mins(G.BoostLeft)}");
        return string.Join(" · ", extras);
    }

    private void DrawNeeds(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var cow = F.Cow;

        // Your speed: every bonus together, with the breakdown when you hover it
        var seedOnly = !G.ProducesMilk && G.ProducesSeed;
        var speed = G.SpeedBonus(seedOnly);
        var sp = ImGui.GetCursorScreenPos();
        var big = $"{(speed >= 0 ? "+" : "")}{speed * 100:0}%";
        var bs = Ui.Text(dl, fonts.Heading, big, sp, speed >= 0 ? Theme.SageDeep : Theme.RoseDeep);
        Ui.Text(dl, fonts.Small, seedOnly ? "seed speed" : "milk speed", sp + new Vector2(bs.X + 8, bs.Y - Ui.Measure(fonts.Small, "Ag").Y - 2), Theme.InkSoft);
        ImGui.Dummy(new Vector2(width, bs.Y + 4));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Units.Text("Everything speeding you up (or slowing you down) right now:\n" + string.Join("\n",
                G.RateParts(true, seedOnly).Where(p => !p.Name.StartsWith("Seed (", StringComparison.Ordinal))
                    .Select(p => $"{p.Name}: {(p.Multiplier >= 1 ? "+" : "")}{(p.Multiplier - 1) * 100:0}%"))));
        var status = StatusLine();
        if (status.Length > 0)
        {
            Ui.Wrapped(status, Theme.SageDeep, width);
            Gap(2);
        }

        var p = ImGui.GetCursorScreenPos();
        var y = p.Y;
        var rows = new (string Icon, string Label, float Value, float Bonus, Vector4 Color, string Tip)[]
        {
            ("hay", "Fed", cow.Hunger, cow.FedBonus, Theme.HoneyDeep, "Your farmers feed you from the dairy's feed bin (Herd Care > Feed). Better feed gives a bigger bonus: wheat grain +8% up to golden mash +25%, as the owner unlocks it."),
            ("water", "Watered", cow.Thirst, cow.WaterBonus, Theme.BlueDeep, $"Drink at the trough (free, +{Catalog.TroughBonus * 100:0}%), or a farmer brings you fresh water (+{Catalog.FarmerWater * 100:0}%)."),
            ("cushion", "Comfy", cow.Comfort, cow.ComfortBonus, Theme.RoseDeep, $"Sit in your dairy 10 minutes for {Catalog.NeedMinutes:0} minutes of Comfy. It doesn't run down while you sit."),
            ("clover", "Happy", cow.Mood, cow.HappyBonus, Theme.SageDeep, "A farmer grooming you (it gives a little Comfy too) or feeding you a baked treat, or the feeding bell. (Treats you buy give their own milk bonus instead, listed below.)"),
        };

        foreach (var r in rows)
        {
            var left = r.Value / 100f * Catalog.NeedMinutes;   // each bonus lasts 30 minutes; the bar is how much of that is left
            var text = r.Value > 0 && r.Bonus > 0 ? $"+{(r.Bonus + G.PerkBonus(r.Label)) * 100:0}% · {(left >= 1 ? $"{left:0}m" : "<1m")}" : "plain";
            // Comfy while sitting for it: how much longer until it's yours
            if (r.Label == "Comfy" && G.RestSettleLeft > TimeSpan.Zero)
                text = $"sit {Math.Max(1, (int)Math.Ceiling(G.RestSettleLeft.TotalMinutes))}m more";
            var h = Ui.Gauge(dl, new Vector2(p.X, y), width, r.Icon, r.Label, r.Value, r.Color, text);
            if (ImGui.IsMouseHoveringRect(new Vector2(p.X, y), new Vector2(p.X + width, y + h)))
                ImGui.SetTooltip(Units.Text(r.Label == "Comfy" && G.RestSettleLeft > TimeSpan.Zero ? $"Stay seated {DairyGame.Wait(G.RestSettleLeft)} more." : r.Tip));
            y += h + 10;
        }

        ImGui.SetCursorScreenPos(new Vector2(p.X, y + 2));

        // Every other bonus you have right now, with its %
        var others = G.RateParts(true, seedOnly).Where(x => !x.Name.StartsWith("Seed (", StringComparison.Ordinal)
                                                          && x.Name is not ("Fed" or "Watered" or "Comfy" or "Happy")).ToList();
        if (others.Count > 0)
        {
            SubHeading("Other bonuses", width);
            foreach (var o in others)
            {
                var pct = $"{(o.Multiplier >= 1 ? "+" : "")}{(o.Multiplier - 1) * 100:0}%";
                var rowY = ImGui.GetCursorScreenPos();
                var pw = Ui.Measure(fonts.Small, pct).X;
                // The name wraps before the % (a long one like the Breeding season's ran under it)
                var nameH = TextWrapped(dl, fonts.Small, o.Name, rowY, width - pw - 14, o.Multiplier >= 1 ? Theme.Ink : Theme.RoseDeep);
                Ui.Text(dl, fonts.Small, pct, rowY + new Vector2(width - pw, 0), o.Multiplier >= 1 ? Theme.SageDeep : Theme.RoseDeep);
                ImGui.Dummy(new Vector2(width, Math.Max(nameH, Ui.Measure(fonts.Small, "Ag").Y) + 4));
            }

            Gap(4);
        }

        if (G.MuskOn)
        {
            Ui.Wrapped($"Wearing Velvet musk ({DairyGame.Wait(G.MuskLeft)} left): farmer care on you gives half as much again.", Theme.RoseDeep, width);
            Gap(4);
        }

        var notes = new List<(string, Vector4)>();
        var where = G.Where;
        if (G.Paused) notes.Add(("The game is paused (Developer settings).", Theme.InkSoft));
        // Breeding and pregnancy (from Corruption), with their milk bonus
        if (G.BredLeft > TimeSpan.Zero)
            notes.Add(($"Bred by {F.BredBy}: +{G.BredBonusNow * 100:0.#}% milk for {Mins(G.BredLeft)} more.", Theme.RoseDeep));
        if (G.Pregnant && G.IsCow)
            notes.Add(($"Pregnant ({DairyGame.StageName(G.Preg.Stage)}): +{G.PregnancyBonus * 100:0}% milk until the birth." + (G.Preg.FatherName.Length > 0 ? $" Sire: {G.Preg.FatherName}." : ""), Theme.RoseDeep));
        if (G.InScene)
            notes.Add(($"Corruption: {G.SceneLine}." + (G.BothChoseToBreed ? " You both pressed Breed on the other: one of you presses it again to cancel, so only one of you breeds."
                : G.EitherWayScene && G.SlappyInside is { IBreed: true, TheyBreed: true } ? " Slappy & Grabby shows you both inside each other, so neither finish breeds."
                : G.EitherWayScene && !G.BreedingAsBull && !G.BredAsCow ? " You can breed each other: with Slappy & Grabby, whoever is inside the other (pussy, or ass for a body without one) breeds; otherwise whoever is breeding targets the other and presses Breed on the HUD. Until then, finishing doesn't breed."
                : G.BreedingAsBull ? (G.EitherWayScene && G.SlappyInside != null ? " You're inside them (Slappy & Grabby)." : "") + " When you finish, you breed them" + (G.ForcedCreampie ? " (always inside, so Corruption rolls for conception)." : ".")
                : G.BredAsCow ? (G.EitherWayScene && G.SlappyInside != null ? " They're inside you (Slappy & Grabby)." : "") + " When they finish, you're bred" + (G.ConceiveChance > 0 ? $", with a {G.ConceiveChance * 100:0}% chance of conceiving (from Corruption)." : ".") : "")
                + (G.BreedOneWayWhy.Length > 0 ? " " + G.BreedOneWayWhy : ""), Theme.RoseDeep));
        if (!where.InDairy) notes.Add((where.Why + " Care and milking wait until you're back.", Theme.RoseDeep));
        if (G.FreshHoldLeft > TimeSpan.Zero) notes.Add(($"Dry-off tonic: your grade won't slip for {DairyGame.Wait(G.FreshHoldLeft)}.", Theme.SageDeep));
        else if (G.GradeSlip > 0) notes.Add(($"Your grade slipped {G.GradeSlip} step{(G.GradeSlip > 1 ? "s" : "")} from going days without milking. One milking brings it back.", Theme.RoseDeep));
        else if (G.NextSlipUtc is { } slip && slip - DateTime.UtcNow < TimeSpan.FromDays(1))
            notes.Add(($"Get milked within {DairyGame.Wait(slip - DateTime.UtcNow)} or your grade slips. Going away? A Dry-off tonic holds it.", Theme.RoseDeep));
        if (G.Spoiled) notes.Add(("Your milk spoiled from sitting too long. Dump it (under the bottle or on the HUD) before you can be milked.", Theme.Warn));
        else if (G.Overfull)
        {
            var left = G.SpoilsIn;
            notes.Add((left.HasValue ? $"You're full and it's getting uncomfortable. It spoils in {Mins(left.Value)} if you don't get milked." : "You're full and it's getting uncomfortable.", Theme.Warn));
        }

        if (G.ProducesSeed)
        {
            if (G.SeedSpoiled) notes.Add(("Your seed spoiled from sitting too long. Dump it before you can be milked.", Theme.Warn));
            else if (G.SeedFull)
            {
                var left = G.SeedSpoilsIn;
                notes.Add((left.HasValue ? $"Your seed vials are full. They spoil in {Mins(left.Value)} if you don't get milked." : "Your seed vials are full.", Theme.Warn));
            }

            if (G.SeedSlip > 0 && G.FreshHoldLeft <= TimeSpan.Zero) notes.Add(($"Your seed grade slipped {G.SeedSlip} step{(G.SeedSlip > 1 ? "s" : "")} from going days without milking.", Theme.RoseDeep));
            if (cow.SeedTaint > 0) notes.Add(("Your seed is one grade lower after the dump. Care tasks and milkings wear it off.", Theme.RoseDeep));
        }

        if (cow.Taint > 0)
            notes.Add(("Your milk tastes off after the dump (one grade lower). Care tasks, milkings and creamery deliveries wear it off.", Theme.RoseDeep));
        if (notes.Count == 0) notes.Add((G.Contented ? "Contented! Every bonus is going." : "Each bonus lasts 20 minutes. The same one can't go on top while it's going; a bigger one takes over. The feeding bell always adds on top, for 15 minutes. They wait while you're asleep or away, and running out never hurts.", Theme.SageDeep));
        foreach (var (t, c) in notes) Ui.Wrapped(t, c, width);
    }

    /// <summary>Care as one slim row of cards: drink, rest, then what you have to eat. More than fits: a card to open the Pantry.</summary>
    /// <summary>Care as a short list (0.9.99.25): drink, the milk cooler, then what you have to eat, each with its button.</summary>
    private void DrawCareList(float width)
    {
        var problem = G.CareProblem();
        if (problem != null)
        {
            // The first sentence, in full (the rest when you hover it)
            var first = problem.Contains(". ") ? problem[..(problem.IndexOf(". ", StringComparison.Ordinal) + 1)] : problem;
            Ui.Wrapped(first, Theme.RoseDeep, width);
            if (ImGui.IsItemHovered() && first != problem) ImGui.SetTooltip(problem);
            Gap(4);
        }

        var ok = problem == null;
        var cells = new List<(string Id, string Icon, string Title, string Sub, string Btn, string Color, bool Enabled, string? Tip, Action Act)>();
        var wcd = G.DrinkWait;
        var wetFull = !G.CanTakeBonus("Watered", Catalog.TroughBonus);
        cells.Add(("##drink", "water", "Drink", wetFull ? "Watered bonus going" : wcd > TimeSpan.Zero ? $"Ready in {DairyGame.Wait(wcd)}" : $"Free · Watered +{Catalog.TroughBonus * 100:0}%",
            "Drink", "blue", ok && wcd <= TimeSpan.Zero && !wetFull, problem ?? (wetFull ? "Your Watered bonus is going. Drink again once it runs out (a bigger one, like a farmer's fresh water, can still take over)." : $"Free. Watered +{Catalog.TroughBonus * 100:0}% for {G.FillMinutesNow} minutes."), () => G.Drink()));
        if (G.Networked && G.Producer)
        {
            var cp = G.CoolerProblem();
            cells.Add(("##cooler", "bottle", "Milk cooler", G.CoolerBottles <= 0 ? "Empty" : $"{G.CoolerBottles} left · Free · Fed +{DairyGame.CoolerFed * 100:0}%",
                "Drink", "honey", cp == null, cp ?? $"Free: a bottle a farmer filled from the dairy's milk tank. Fed +{DairyGame.CoolerFed * 100:0}% (the same as the plainest feed).", () => G.DrinkCoolerBottle()));
        }
        foreach (var item in Catalog.Feed)
        {
            if (!G.FeedUnlocked(item) || F.HiddenFeed!.Contains(item.Id)) continue;
            if (G.Networked && Catalog.IsBinFeed(item.Id)) continue;   // farmers feed you from the feed bin (wheat grain is for the kitchen)
            var have = G.Count(item.Id);
            if (have <= 0) continue;
            var wait = item.HoldDays > 0 ? TimeSpan.Zero : G.FeedWait(item);
            var qwait = item.Quality > 0 ? G.QualityTreatWait : TimeSpan.Zero;
            var qualityHeld = qwait > wait;
            if (qualityHeld) wait = qwait;
            var full = G.NeedsFullFor(item);
            var upOnly = G.UpgradeOnly(item);
            var waiting = wait > TimeSpan.Zero || full != null;
            var tip = problem ?? full ?? (qualityHeld ? $"Quality treats share a {Grades.QualityTreatHours:0}-hour cooldown." :
                waiting ? $"Eating, drinking and treats each wait {Catalog.NeedCooldownMinutes:0} minutes between uses." : upOnly ?? $"{item.Desc}\n{Effects(item)}");
            var id = item.Id;
            cells.Add(($"##feed{id}", item.Icon, item.Name, full != null ? $"{have} left · bonus going" : waiting ? $"{have} left · ready in {DairyGame.Wait(wait)}"
                    : upOnly != null ? $"{have} left · bonus only, no time" : $"{have} left · {Effects(item, true)}",
                "Eat", "honey", ok && !waiting, tip, () => G.UseFeed(id)));
        }

        // Nothing to eat: the last card points at the Shop
        if (cells.Count == 1)
            cells.Add(("##careshop", "clover", "No treats", G.Networked ? "Buy treats in the Shop" : "Buy feed in the Shop", "Shop", "cream", true, G.Networked ? "Buy treats and tonics. Farmers feed you from the dairy's feed bin." : "Buy feed and treats.", () => tab = TabShop));

        // Drink and the milk cooler, then up to four things to eat; the rest are in the Pantry
        const int showFood = 4;
        var free = cells.Count(c => c.Id is "##drink" or "##cooler");
        var more = Math.Max(0, cells.Count - free - showFood);
        foreach (var c in cells.Take(free + showFood))
        {
            var btns = c.Btn.Length > 0 ? new[] { new Btn(c.Id, c.Btn, c.Color, c.Enabled, c.Tip, 92) } : Array.Empty<Btn>();
            if (ListRow(Ico(c.Icon, c.Enabled ? 1f : 0.65f), c.Title, Theme.Ink, new[] { new Line(c.Sub, Theme.InkSoft) }, btns, width) == 0) c.Act();
        }

        if (more > 0 && Row("##caremore", "hay", $"{more} more to eat", "in your pantry", "Pantry", "cream", true, "Everything you have to eat and drink.", width))
            tab = TabPantry;
    }

    /// <summary>
    /// Slappy &amp; Grabby during hand milking: whether it's ready, and the cow and bull animations as separate settings,
    /// with a choice for players who are both (one hand milking collects milk and seed together, so it plays one of them).
    /// </summary>
    /// <summary>Settings: the players you've blocked, with Unblock buttons.</summary>
    private void DrawBlockedPlayers(float w)
    {
        SubHeading("Blocked players", w);
        Ui.Wrapped("Blocked players can't milk, breed, groom, feed, musk or invite you. Block someone from right-click > Eorzea Milkers > Block, or the Block button on a request.", Theme.InkSoft, w);
        var list = G.BlockedPlayers;
        if (list.Count == 0)
        {
            ImGui.TextColored(Theme.InkSoft, "Nobody.");
            return;
        }

        foreach (var b in list.ToList())
        {
            ImGui.TextColored(Theme.Ink, b.Display);
            ImGui.SameLine();
            if (Ui.Button($"##unblock{b.Name}{b.WorldId}", "Unblock", new Vector2(90, 26), "cream", true, $"Let {b.Name} milk, breed, care for and invite you again.")) G.Unblock(b.Name, b.WorldId);
        }
    }

    private void DrawSlappySettings(float w, ref bool changed)
    {
        SubHeading("Slappy & Grabby (hand milking)", w);
        var sg = G.Slappy;
        var (state, col) = !sg.Installed ? ("Not installed. Copy its repository link and add it in /xlsettings > Experimental > Custom Plugin Repositories.", Theme.InkSoft)
            : !sg.Enabled ? ("Installed, but switched off in Slappy & Grabby.", Theme.Warn)
            : !sg.DpsOn ? ("Installed, but its DPS is off. Turn DPS on in Slappy & Grabby (/slappy).", Theme.Warn)
            : ("Ready. The farmer needs it too, and you have to be pairs in Slappy & Grabby.", Theme.SageDeep);
        Ui.Wrapped(state, col, w);
        if (!sg.Installed && Ui.Button("##sgrepo", "Copy its repository link", new Vector2(220, 30), "blue", true, SlappyGrabbyLink.Repo))
        {
            ImGui.SetClipboardText(SlappyGrabbyLink.Repo);
            G.Notify("Copied the Slappy & Grabby repository link. Add it in /xlsettings > Experimental > Custom Plugin Repositories.", 1);
        }

        var b = F.SlappyGrabby;
        if (Ui.Check("Bull: a farmer's stroke milks your seed", ref b)) { F.SlappyGrabby = b; changed = true; }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Units.Text("A farmer of your dairy (or of the public dairy you're visiting) strokes you with Slappy & Grabby: that's a hand milking by itself, "
                                        + "no Milk button and no emote. It ends when you're empty or the stroke stops. A farmer who presses Milk on you starts the stroke too "
                                        + "(Slappy & Grabby asks them first) and their emote stops once it's going."));
        // Only once Slappy & Grabby lets other plugins start its milking (until then the box would do nothing)
        var milkReady = sg.HasMilk;
        if (milkReady)
        {
            b = F.SlappyCow;
            if (Ui.Check("Cow: their milking when a farmer hand milks you", ref b))
            {
                F.SlappyCow = b;
                changed = true;
            }

            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Units.Text("Slappy & Grabby asks the farmer first, its own way. It ends when the milking does."));
        }

        // Both roles: one hand milking gets your milk and seed together, so pick which animation it plays
        if (G.IsCow && G.IsBull)
        {
            Ui.Wrapped("You're a cow and a bull. A farmer hand milks you with:", Theme.Ink, w);
            if (ImGui.RadioButton("Breasts (a grab)##sgboth", F.SlappyBoth != "bull")) { F.SlappyBoth = "cow"; changed = true; G.Net.BeatWithin(1); }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Units.Text("The farmer's hands on your breasts. Either way your milk and seed both flow."
                                            + (milkReady ? "" : " Until Slappy & Grabby lets other plugins start a grab, you get the stroke.")));
            ImGui.SameLine();
            if (ImGui.RadioButton("A stroke (no breasts)##sgboth", F.SlappyBoth == "bull")) { F.SlappyBoth = "bull"; changed = true; G.Net.BeatWithin(1); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Units.Text("For a male cow: the farmer strokes you, and your milk and seed both flow."));
        }
    }

    /// <summary>Shortens text with "..." to fit a width.</summary>
    /// <summary>A line of coloured text that wraps at the panel's edge instead of running off it.</summary>
    /// <summary>Text that wraps at the column pushed around it (TextLine wraps at the window's edge instead).</summary>
    /// <summary>
    /// Text wrapped at spaces only, in the current font (ImGui's own wrapping also breaks after a dot, which split
    /// numbers like "0.6" across two lines).
    /// </summary>
    private static void WordLines(Vector4 color, string text, float width)
    {
        foreach (var para in text.Split('\n'))
        {
            var line = "";
            foreach (var word in para.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var test = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && ImGui.CalcTextSize(test).X > width)
                {
                    ImGui.TextColored(color, line);
                    line = word;
                }
                else line = test;
            }

            ImGui.TextColored(color, line);
        }
    }

    private static void ColumnText(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>A line of text that wraps at the card's edge (the card sets where that is).</summary>
    private static void TextLine(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    /// <summary>Splits text into lines that fit the width (whole words; a word longer than the width gets its own line).</summary>
    private List<string> WrapText(string text, float width, Dalamud.Interface.ManagedFontAtlas.IFontHandle? font = null)
    {
        font ??= fonts.Small;
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var test = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && width > 10 && Ui.Measure(font, test).X > width)
            {
                lines.Add(line);
                line = word;
            }
            else line = test;
        }

        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    /// <summary>Draws text wrapped to the width, line under line. Returns the height used.</summary>
    private float TextWrapped(ImDrawListPtr dl, Dalamud.Interface.ManagedFontAtlas.IFontHandle? font, string text, Vector2 pos, float width, Vector4 color)
    {
        font ??= fonts.Small;
        var lineH = Ui.Measure(font, "Ag").Y + 1;
        var y = 0f;
        foreach (var l in WrapText(text, width, font))
        {
            Ui.Text(dl, font, l, pos + new Vector2(0, y), color);
            y += lineH;
        }

        return y;
    }

    private string FitText(string text, float width, Dalamud.Interface.ManagedFontAtlas.IFontHandle? font = null)
    {
        font ??= fonts.Small;
        if (width <= 10 || Ui.Measure(font, text).X <= width) return text;
        while (text.Length > 4 && Ui.Measure(font, text + "...").X > width) text = text[..^1];
        return text.TrimEnd(' ', '·') + "...";
    }

    private void DrawCare(float width)
    {
        var problem = G.CareProblem();
        if (problem != null)
        {
            Ui.Wrapped(problem, Theme.RoseDeep, width);
            Gap(6);
        }

        var ok = problem == null;
        var wcd = G.DrinkWait;
        if (Row("##drink", "water", "Drink", !G.CanTakeBonus("Watered", Catalog.TroughBonus) ? "Watered bonus going" : wcd > TimeSpan.Zero ? $"Ready in {DairyGame.Wait(wcd)}" : $"Free · Watered +{Catalog.TroughBonus * 100:0}% for {G.FillMinutesNow}m", "Drink", "blue",
                ok && wcd <= TimeSpan.Zero && G.CanTakeBonus("Watered", Catalog.TroughBonus), problem, width))
            G.Drink();
        if (G.Networked && G.Producer)
        {
            var cp = G.CoolerProblem();
            if (Row("##coolerc", "bottle", "Milk cooler", G.CoolerBottles <= 0 ? "Empty" : $"{G.CoolerBottles} left · Free · Fed +{DairyGame.CoolerFed * 100:0}%", "Drink", "honey", cp == null, cp, width))
                G.DrinkCoolerBottle();
        }

        var shown = 0;
        foreach (var item in Catalog.Feed)
        {
            if (!G.FeedUnlocked(item) || F.HiddenFeed!.Contains(item.Id)) continue;
            if (G.Networked && Catalog.IsBinFeed(item.Id)) continue;   // farmers feed you from the feed bin
            var have = G.Count(item.Id);
            if (have <= 0) continue;   // Care only lists what you have right now (the Pantry can show the rest)
            shown++;
            var wait = item.HoldDays > 0 ? TimeSpan.Zero : G.FeedWait(item);
            var qwait = item.Quality > 0 ? G.QualityTreatWait : TimeSpan.Zero;
            var qualityHeld = qwait > wait;
            if (qualityHeld) wait = qwait;
            var full = G.NeedsFullFor(item);
            var upOnly = G.UpgradeOnly(item);
            var waiting = wait > TimeSpan.Zero || full != null;
            var tip = problem ?? full ?? (have <= 0 ? "Buy more in the Shop." : qualityHeld ? $"Quality treats share a {Grades.QualityTreatHours:0}-hour cooldown." :
                waiting ? $"Eating, drinking and treats each wait {Catalog.NeedCooldownMinutes:0} minutes between uses." : upOnly ?? item.Desc);
            var sub = full != null ? $"{have} left · bonus going" : waiting ? $"{have} left · ready in {DairyGame.Wait(wait)}"
                : upOnly != null ? $"{have} left · {upOnly}" : $"{have} left · {Effects(item)}";
            if (Row($"##feed{item.Id}", item.Icon, item.Name, sub, "Eat", "honey", ok && have > 0 && !waiting, tip, width))
                G.UseFeed(item.Id);
        }

        if (shown == 0) Ui.Wrapped(G.Networked ? "No treats in your pantry. Buy them in the Shop (farmers feed you from the dairy's feed bin)." : "Your pantry is empty. Buy feed in the Shop.", Theme.InkSoft, width);
        Gap(4);
        if (Ui.Small("Open pantry##carepantry")) tab = TabPantry;
        ImGui.SameLine();
        if (Ui.Small("Shop##careshop")) tab = TabShop;
    }

    /// <summary>Tooltip line about how far your milk quality lets your grade go.</summary>
    private string GradeCapNote()
    {
        var cap = G.GradeCap;
        var next = G.NextQuality is { } need ? $" Grade {Grades.Name(cap + 1)} unlocks at {need:0} quality (you have {F.Quality:0})." : "";
        return $"\nBest grade your milk quality allows: {Grades.Name(cap)}.{next}";
    }

    /// <summary>Milk quality progress bar with what raises it.</summary>
    private void QualityBar(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var cap = G.GradeCap;
        var need = G.NextQuality;
        var from = Grades.QualityNeed[cap];
        var t = need is { } n ? (F.Quality - from) / (n - from) : 1f;
        Ui.Icon(dl, "ribbon", p + new Vector2(17, 22), 17);
        var x = p.X + 44;
        // Label on top, bar in the middle, numbers underneath, so nothing overlaps on narrow panels
        Ui.Text(dl, fonts.Label, $"MILK QUALITY - GRADE {Grades.Name(cap)}", new Vector2(x, p.Y - 1), Theme.InkSoft);
        Ui.Bar(dl, new Vector2(x, p.Y + 24), new Vector2(p.X + width, p.Y + 32), t, Theme.GradeColor(Math.Min(cap + 1, Grades.Count - 1)));
        var numbers = need is { } nn ? $"{F.Quality:0} / {nn:0} to Grade {Grades.Name(cap + 1)}" : $"{F.Quality:0} - every grade unlocked";
        Ui.Text(dl, null, numbers, new Vector2(x, p.Y + 36), Theme.InkSoft);
        if (ImGui.IsMouseHoveringRect(p, p + new Vector2(width, 56)))
            ImGui.SetTooltip((need is { } q ? $"Grade {Grades.Name(cap + 1)} unlocks at {q:0} quality.\n" : "Every grade is unlocked.\n") +
                             $"Each {Units.Oz(1)} you're milked: +{Grades.QualityPerOz:0} (+{Grades.QualityPerOzHand:0.#} by hand). Each delivery: +{Grades.QualityPerOrder:0}.\n" +
                             $"Quality treats in the Shop add more (one every hour): Cream biscuit +20, Golden alfalfa +50, Star clover +100.");
        ImGui.SetCursorScreenPos(p);
        ImGui.Dummy(new Vector2(width, 60));
    }

    /// <summary>What a food or treat does; short leaves out the extras (for the small Care cards; the tooltip has it all).</summary>
    private string Effects(FeedItem f, bool short_ = false, bool fedByFarmer = false)
    {
        // On the network a treat you buy is its own milk bonus for a while; your bars come from farmers, the bell, drinking and resting
        var ownBonus = G.InNetDairy && !fedByFarmer && !Catalog.IsBinFeed(f.Id) && (f.Baked || f.Water != 0 || f.Happy != 0);
        if (short_)
        {
            if (ownBonus) return $"milk +{Catalog.TreatPctOf(f) * 100:0}% {Catalog.TreatMinutes(f)}m";
            var main = f.Fed != 0 ? $"Fed +{f.Fed * 100:0}%" : f.Water != 0 ? $"Watered +{f.Water * 100:0}%" : f.Happy != 0 ? $"Happy +{f.Happy * 100:0}%"
                : f.Quality != 0 ? $"+{f.Quality:0} quality" : f.HoldDays != 0 ? $"holds grade {f.HoldDays}d" : f.BoostMinutes != 0 ? $"boost {f.BoostMinutes}m"
                : f.DropsMinutes != 0 ? $"+{Catalog.DropsBonus * 100:0}% {f.DropsMinutes}m" : f.BalmMilkings != 0 ? $"+{Catalog.BalmBonus * 100:0}% x{f.BalmMilkings}"
                : f.OilMinutes != 0 ? $"jugs x2 {f.OilMinutes}m" : f.RestHours != 0 ? $"tired {f.RestHours}h later" : "";
            return main;
        }

        var parts = new List<string>();
        if (ownBonus) parts.Add($"milk +{Catalog.TreatPctOf(f) * 100:0}% for {Catalog.TreatMinutes(f)}m (your bars aren't touched)");
        else
        {
            if (f.Fed != 0) parts.Add($"Fed +{f.Fed * 100:0}%");
            if (f.Water != 0) parts.Add($"Watered +{f.Water * 100:0}%");
            if (f.Happy != 0) parts.Add($"Happy +{f.Happy * 100:0}%");
            if (f.Fed != 0 || f.Water != 0 || f.Happy != 0) parts.Add($"for {G.FillMinutesNow}m");
        }
        if (f.BoostMinutes != 0 && !ownBonus) parts.Add($"milk +{Catalog.TreatBonus * 100:0}% for {f.BoostMinutes}m (not on top of another boost)");
        if (f.HoldDays != 0) parts.Add($"no grade slip for {f.HoldDays} days");
        if (f.Quality != 0) parts.Add($"+{f.Quality:0} milk quality");
        if (f.DropsMinutes != 0) parts.Add($"milk and seed +{Catalog.DropsBonus * 100:0}% for {f.DropsMinutes}m");
        if (f.BalmMilkings != 0) parts.Add($"next {f.BalmMilkings} hand milkings +{Catalog.BalmBonus * 100:0}%");
        if (f.OilMinutes != 0) parts.Add($"jugs fill twice as fast for {f.OilMinutes}m");
        if (f.RestHours != 0) parts.Add($"tired {f.RestHours} hours later today");
        return string.Join(", ", parts);
    }

    private void DrawMilking(float width)
    {
        var s = G.Active;
        if (s != null)
        {
            var who = s.Kind == SessionKind.Stall
                ? $"{s.Stall!.Name} · {Catalog.StallTierNames[s.Stall.Tier]}"
                : s.Hand!.IsTest ? "Test farmhand" : $"Farmhand {s.Hand.Name}";
            var hint = s.Kind == SessionKind.Stall
                ? "Stay seated. Getting up stops the stall."
                : s.Hand!.IsTest
                    ? $"The test farmhand milks you every few seconds. {s.Strokes} strokes so far."
                    : $"{s.Hand.Name} is milking you while they keep their Milk emote going (within {G.HandRange:0.#} y{(G.HandNeedsTarget ? ", targeting you" : "")}).";
            if (ListRow(Ico(s.Kind == SessionKind.Stall ? "bucket" : "ribbon"), who, Theme.Ink,
                    new[]
                    {
                        G.ProducesMilk
                            ? new Line($"{Units.Oz(s.Extracted * s.Yield, "0.#")} collected · Grade {Grades.Name(s.Grade)} cow" + (G.ProducesSeed ? $" · {Units.Oz(s.ExtractedSeed * s.SeedYield, "0.##")} seed (Grade {Grades.Name(s.SeedGrade)})" : ""), Theme.GradeColor(s.Grade))
                            : new Line($"{Units.Oz(s.ExtractedSeed * s.SeedYield, "0.##")} of seed collected · Grade {Grades.Name(s.SeedGrade)} bull", Theme.GradeColor(s.SeedGrade)),
                        new Line(hint, Theme.InkSoft),
                    },
                    new[] { new Btn("##stop", "Stop", "cream") }, width, s.Progress, Theme.BlueDeep) == 0)
                G.Stop();
            return;
        }

        // Not being milked: one short line, plus Start buttons only when you've turned off starting by itself
        var how = !G.Where.InDairy ? "Not being milked. Go to your dairy to get milked."
            : G.Stalls.Count == 0 ? "Not being milked. Your dairy has no stalls yet; a farmer can still hand milk you."
            : "Not being milked. Sit on a stall, or have a farmer stand close and press Milk on you.";
        Ui.Wrapped(how, Theme.InkSoft, width);
        var buttons = new List<Btn>();
        var starts = new List<Action>();
        if (!G.AutoStall)
        {
            var problem = G.StallProblem();
            buttons.Add(new Btn("##stall", "Start stall", "blue", problem == null, problem ?? "Starts the stall you're sitting on."));
            starts.Add(() => G.StartStall());
        }

        if (buttons.Count == 0) return;
        Gap(4);
        var clicked = Buttons(buttons, width);
        if (clicked >= 0) starts[clicked]();
    }

    // =====================================================================
    // Creamery
    // =====================================================================

    private void DrawCreamery(Vector2 min, Vector2 max)
    {
        // 0.9.99.25: each Creamery page is a Market tab of its own (the seed market is for every member)
        var side = new[] { new Card("", w => StatList(CreameryTiles(), w)) };
        switch (tab)
        {
            case TabDeliveries: Flow("##netorders", min, max, new[] { new Card("Deliveries to other dairies", DrawNetOrders) }, side, 300); return;
            case TabSeedMarket: Flow("##seedmarket", min, max, new[] { new Card("Seed market", DrawSeedMarket) }, side, 300); return;
            case TabSeason: Flow("##season", min, max, new[] { new Card("Breeding season", DrawSeason) }, side, 300); return;
            default: Flow("##pay", min, max, new[] { new Card("Your pay", DrawPay) }, side, 300); return;
        }
    }

    /// <summary>
    /// The Breeding season: the first Friday to Sunday of every month, dairies pour seed into one meter for the whole
    /// network. Its tiers give everyone milk and seed a bonus until a week after it closes.
    /// </summary>
    private void DrawSeason(float width)
    {
        G.Net.RefreshSeason();
        var s = G.Net.Season;
        if (s == null)
        {
            TextLine(G.Net.SeasonError != null ? Theme.Warn : Theme.InkSoft, G.Net.SeasonError != null ? $"Couldn't load the season: {G.Net.SeasonError} (trying again)" : "Loading...");
            return;
        }

        var now = DairyGame.UnixNow;
        using (fonts.For(fonts.Heading, s.Name)!.Push()) TextLine(Theme.Ink, s.Name);
        Ui.Wrapped(s.Open ? $"Open now, until {DayClock.Show(s.Closes)} (Central time)."
            : now < s.Opens ? $"Opens {DayClock.Show(s.Opens)} (Central time)."
            : $"Closed. The next one, {s.NextName}, opens {DayClock.Show(s.NextOpens)} (Central time).", s.Open ? Theme.SageDeep : Theme.InkSoft, width);
        Gap(6);

        // The network's meter, with its tiers marked
        var top = s.Tiers.Count > 0 ? s.Tiers[^1].Oz : 1;
        TextLine(Theme.Ink, $"{Units.Oz(s.Total, "0.#")} poured by every dairy" + (s.Pct > 0 ? $" · everyone's milk and seed +{s.Pct}%" : ""));
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        Ui.Bar(dl, p + new Vector2(0, 6), p + new Vector2(width, 16), Math.Clamp(s.Total / top, 0, 1), Theme.BlueDeep);
        foreach (var t in s.Tiers)
        {
            var x = p.X + width * Math.Clamp(t.Oz / top, 0, 1);
            dl.AddLine(new Vector2(x, p.Y + 2), new Vector2(x, p.Y + 20), Ui.U(s.Total >= t.Oz ? Theme.SageDeep : Theme.StoneDeep), 2f);
        }

        ImGui.Dummy(new Vector2(width, 24));
        foreach (var t in s.Tiers)
            TextLine(s.Total >= t.Oz ? Theme.SageDeep : Theme.InkSoft, $"{Units.Oz(t.Oz, "0")}: +{t.Pct}% milk and seed for everyone" + (s.Total >= t.Oz ? "  · reached" : ""));
        if (s.Pct > 0 && s.BonusUntil > now) TextLine(Theme.InkSoft, $"The bonus lasts until {DayClock.Show(s.BonusUntil)}.");

        SubHeading("Your dairy", width);
        TextLine(Theme.Ink, $"Poured this season: {Units.Oz(s.Mine, "0.#")} · seed tank: {Units.Oz(s.Tank, "0.#")}");
        if (s.CanPour && s.Open)
        {
            var amounts = new[] { 1f, 5f, 10f, (float)Math.Floor(s.Tank * 10) / 10 };
            foreach (var (oz, i) in amounts.Select((a, i) => (a, i)))
            {
                if (i == 3 && (oz < 0.5f || oz <= 10f)) continue;
                if (i > 0) ImGui.SameLine();
                var label = i == 3 ? $"Pour all ({Units.Oz(oz, "0.#")})" : $"Pour {Units.Oz(oz, "0")}";
                var ok = s.Tank >= oz;
                if (!ok) ImGui.BeginDisabled();
                if (Ui.Small($"{label}##pour{i}")) G.SeasonPour(oz);
                if (!ok) ImGui.EndDisabled();
            }

            TextLine(Theme.InkSoft, $"Each oz gives your dairy {s.XpPerOz} dairy xp, and you 1 farmer xp.");
        }
        else if (!s.CanPour) Ui.Wrapped("Farmers and the owner pour the dairy's seed.", Theme.InkSoft, width);

        SubHeading(s.Open || now < s.Closes ? "Top dairies" : "This season's champions", width);
        if (s.Top.Count == 0) Ui.Wrapped("No seed poured yet.", Theme.InkSoft, width);
        foreach (var r in s.Top)
            TextLine(r.Mine ? Theme.RoseDeep : r.Rank <= 3 ? Theme.HoneyDeep : Theme.Ink,
                $"{r.Rank}. {r.Name} · {Units.Oz(r.Oz, "0.#")}" + (r.Rank <= 3 && !string.IsNullOrEmpty(r.Title) ? $" · {r.Title}" : ""));

        Gap(6);
        Ui.Wrapped("Every month, the first Friday to Sunday (Central time). Pour seed from your dairy's seed tank into the meter for the whole network. " +
                   "Each tier it reaches gives everyone milk and seed a bonus, from then until a week after the season closes. " +
                   "When it closes, the top three dairies carry Season champion, runner-up and third on the Dairies list until the next one.", Theme.InkSoft, width);
    }

    /// <summary>How you're paid since 0.9.99: your daily quota and daily goals (milking itself doesn't pay).</summary>
    private void DrawPay(float width)
    {
        Ui.Wrapped("You're paid for reaching your daily quota, not per ounce. A farmer or the owner sets its size; reach it and claim it in Goals once a day. "
                   + "Your milk goes into the dairy's tank, and farmers deliver it to other dairies and the Grand Creamery (which pays them and the dairy fund).", Theme.InkSoft, width);
        Gap(6);
        void QuotaLine(string title, float have, float need, string fmt, string what, int coins)
        {
            SubHeading(title, width);
            Ui.Wrapped($"{Units.Oz(have, fmt)} / {Units.Oz(need, fmt)} {what} today · pays {coins:N0} coins", have >= need - 0.0001f ? Theme.SageDeep : Theme.Ink, width);
            var cur0 = ImGui.GetCursorScreenPos();
            Ui.Bar(ImGui.GetWindowDrawList(), cur0 + new Vector2(0, 4), cur0 + new Vector2(Math.Min(width, 360), 12), need > 0 ? Math.Clamp(have / need, 0, 1) : 0, Theme.HoneyDeep);
            ImGui.Dummy(new Vector2(width, 16));
        }

        if (G.ProducesMilk) QuotaLine("Your cow quota", F.DayOz, G.CowQuotaNeed, "0.#", "of milk", G.CowQuotaCoins);
        if (G.ProducesSeed) QuotaLine("Your bull quota", F.DaySeedOz, G.BullQuotaNeed, "0.##", "of seed", G.BullQuotaCoins);

        if (G.IsFarmer)
        {
            SubHeading("Farmers", width);
            Ui.Wrapped("Farmers don't make anything, so they have no quota: they earn by delivering milk. Drop it off at other dairies (the Grand Creamery pays you, and your dairy fund gets 2 coins an oz), "
                       + "fill other dairies' buy orders, and hand milk the herd (25% of what the milk is worth). Farmer goals pay too.", Theme.InkSoft, width);
        }

        Gap(4);
        SubHeading("How much", width);
        Ui.Wrapped($"A farmer or the owner types your quota in: {Catalog.QuotaMinOz} to {Catalog.QuotaMaxOz} oz of milk a day for a cow ({Catalog.QuotaDefaultOz} until they set it), "
                   + $"{Catalog.QuotaMinSeed:0.#} to {Catalog.QuotaMaxSeed:0.#} oz of seed for a bull ({Catalog.QuotaDefaultSeed:0} until they set it). "
                   + $"It pays {Catalog.QuotaCoinsPerOz:0} coins an oz of milk ({Catalog.QuotaCoinsPerSeedOz:0} an oz of seed) at Grade C, more at better grades.", Theme.InkSoft, width);
        Gap(4);
        SubHeading("Your grade raises it", width);
        var cur = G.CurrentGrade;
        for (var g = Grades.Count - 1; g >= 0; g--)
        {
            var grade = g;
            ListRow(c => Ui.Seal(ImGui.GetWindowDrawList(), c, 22, Grades.Name(grade), Theme.GradeColor(grade)),
                $"Grade {Grades.Name(g)} · {Grades.All[g].Blurb}" + (g == cur ? "  ·  yours now" : ""), g == cur ? Theme.RoseDeep : Theme.Ink,
                new[] { new Line($"Quota pays x{Catalog.QuotaGradeMult[g]:0.##}" + (g > 0 ? $" · you're milked {Catalog.GradeBoost[g] * 100:0}% faster" : ""), Theme.HoneyDeep) }, Array.Empty<Btn>(), width);
        }

        Gap(4);
        var bonus = (G.DairyPayBonus - 1) * 100;
        TextLine(Theme.InkSoft, $"Dairy level bonus: +{bonus:0}% · your looks bonus: +{(G.PriceBonus - 1) * 100:0}% (both raise your quota pay)");
        if (G.BothRolesPay < 1f) TextLine(Theme.HoneyDeep, "You're a cow and a bull: each quota (and its overtime) pays half.");
        TextLine(Theme.InkSoft, $"Milk given today: {Units.Oz(F.DayOz, "0.#")}");
        TextLine(Theme.InkSoft, $"Earned today: {F.DayEarned:N0}" + (G.ProducesSeed ? $" · seed: {F.DaySeedEarned:N0}" : ""));
        TextLine(G.Tired ? Theme.HoneyDeep : Theme.InkSoft, G.Tired
            ? $"Tired: after {G.TiredHours} hours of milk today, milk comes in at half speed until the daily reset (midnight Central time)."
            : $"No daily limit on pay. After {G.TiredHours} hours of milk in a day you get tired: milk comes in at half speed until the daily reset (midnight Central time).");
    }

    /// <summary>One line on what you carry, with a button to the Kitchen where jugs are filled.</summary>
    internal void JugsNote(float width)
    {
        TextLine(Theme.Ink, $"Your jugs: {Units.Num(G.Carried, "0.#")} / {Units.Num(G.MaxCarry)} {Units.Unit}");
        ImGui.SameLine();
        if (Ui.Small("Fill jugs##jugsnote")) plugin.Kitchen.IsOpen = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Units.Text("Jugs are filled from the dairy tank at the top of the Kitchen window."));
        Gap(4);
    }

    // Summary tiles for the Market and Progress pages (the same look as Dairy > Overview)
    private static Tile LevelTile(string title, int xp, Vector4 color)
    {
        var (lvl, into, need) = Leveling.FromXp(xp);
        return new Tile(title, $"{lvl}", need == 0 ? "Max level" : $"{into:N0} / {need:N0} xp to {lvl + 1}", need == 0 ? 1 : (float)into / need, color);
    }

    private Tile CoinsTile() => new("Coins", $"{F.Coins:N0}", "to spend in the Shop", -1, Theme.HoneyDeep);

    private Tile[] ShopTiles()
    {
        var list = new List<Tile> { CoinsTile() };
        if (G.ProducesMilk || G.ProducesSeed)
        {
            // The next level that unlocks something for you
            var lvl = G.ProducesMilk ? G.Level : G.BullLevel;
            var next = "";
            var at = 0;
            for (var l = lvl + 1; l <= Leveling.MaxLevel && at == 0; l++)
                if (G.CowUnlocksAt(l).FirstOrDefault() is { } n) { next = n; at = l; }
            list.Add(new(G.ProducesMilk ? "Cow level" : "Bull level", $"{lvl}", at > 0 ? $"Next reward at {at}: {next}" : "Every reward is yours", -1, Theme.RoseDeep));
            var milk = G.ProducesMilk ? F.Cow.Milk : F.Cow.Seed;
            var cap = G.ProducesMilk ? G.Capacity : G.SeedCapacity;
            list.Add(new(G.ProducesMilk ? "Bottles" : "Vials", $"{G.BottleCount} x {Units.Oz(G.ProducesMilk ? G.BottleSize : G.VialSize, G.ProducesMilk ? "0" : "0.#")}",
                G.ProducesMilk ? $"{G.BottleName}s · {Units.Oz(milk, "0.#")} in them now" : $"{Units.Oz(milk, "0.##")} of seed in them now", cap > 0 ? milk / cap : 0, Theme.BlueDeep));
        }

        if (G.CanCarry)
            list.Add(new("Farmer tank", Units.Oz(G.MaxCarry, "0"), $"{Units.Oz(G.Carried, "0.#")} in your jugs", G.MaxCarry > 0 ? G.Carried / G.MaxCarry : 0, Theme.SageDeep));
        return list.ToArray();
    }

    private Tile[] CreameryTiles()
    {
        var list = new List<Tile>();
        if (G.ProducesMilk)
            list.Add(new("Cow quota", $"{Units.Num(F.DayOz, "0.#")} / {Units.Num(G.CowQuotaNeed, "0.#")}", $"milk today · pays {G.CowQuotaCoins:N0}",
                G.CowQuotaNeed > 0 ? F.DayOz / G.CowQuotaNeed : 0, Theme.HoneyDeep));
        if (G.ProducesSeed)
            list.Add(new("Bull quota", $"{Units.Num(F.DaySeedOz, "0.##")} / {Units.Num(G.BullQuotaNeed, "0.##")}", $"seed today · pays {G.BullQuotaCoins:N0}",
                G.BullQuotaNeed > 0 ? F.DaySeedOz / G.BullQuotaNeed : 0, Theme.HoneyDeep));
        if (G.ProducesMilk || G.ProducesSeed)
        {
            var g = G.ProducesMilk ? G.CurrentGrade : G.SeedGrade;
            list.Add(new("Grade", Grades.Name(g), $"quota pays x{Catalog.QuotaGradeMult[g]:0.##}", -1, Theme.GradeColor(g)));
        }

        if (G.CanCarry && G.Networked)
            list.Add(new("Drop-offs left", Units.Oz(G.DeliverLeft, "0"), $"{Math.Max(0, Catalog.DeliveriesPerDay - F.DayDeliveries)} of {Catalog.DeliveriesPerDay} deliveries left", -1, Theme.SageDeep));
        list.Add(new("Earned today", $"{F.DayEarned:N0}", "coins", -1, Theme.HoneyDeep));
        return list.ToArray();
    }

    private Tile[] ProgressTiles()
    {
        var list = new List<Tile>();
        if (G.ProducesMilk) list.Add(LevelTile("Cow level", F.Xp, Theme.RoseDeep));
        if (G.ProducesSeed) list.Add(LevelTile("Bull level", F.BullXp, Theme.BlueDeep));
        if (G.IsFarmer) list.Add(LevelTile("Farmer level", F.FarmerXp, Theme.SageDeep));
        var goals = G.Goals();
        var done = goals.Count(x => x.Have >= x.Need - 0.0001f);
        list.Add(new("Goals today", $"{done} / {goals.Count}", done == goals.Count && goals.Count > 0 ? "all done: claim them on Today" : "resets at midnight Central time",
            goals.Count > 0 ? (float)done / goals.Count : 0, Theme.HoneyDeep));
        return list.ToArray();
    }

    // =====================================================================
    // Shop
    // =====================================================================

    private void DrawShop(Vector2 min, Vector2 max)
    {
        var sub = SubTabs("shop", G.CanCarry ? new[] { "Feed & treats", "Level rewards", "Farmer tank" } : new[] { "Feed & treats", "Level rewards" }, min, max.X - min.X);
        var side = new[] { new Card("", w => StatList(ShopTiles(), w)) };
        switch (Sub("shop"))
        {
            case 0:
                Flow("##shopfeed", sub, max, new[] { new Card("Feed", w => DrawFeedShop(w, false)), new Card("Quality treats", w => DrawFeedShop(w, true)) }, side, 300);
                break;
            case 1:
                Flow("##shoprewards", sub, max, new[] { new Card("Rewards by level", DrawLevelRewards) }, new[] { side[0], new Card("Your bottles now", DrawBottleSummary) }, 300);
                break;
            default:
                Flow("##shoptank", sub, max, new[] { new Card("Farmer tank", DrawFarmerTankShop) }, new[] { side[0], new Card("What you carry now", DrawFarmerTankSummary) }, 300);
                break;
        }
    }

    private static readonly string[] BottleUpgrades = { "bottle", "rack", "farmtank" };

    private void DrawFarmerTankShop(float width)
    {
        Ui.Wrapped("Farmers and owners carry milk from the dairy tank to other dairies and the Grand Creamery. A bigger tank carries more per trip. New sizes unlock with your farmer level.",
            Theme.InkSoft, width);
        Gap(6);
        UpgradeRow(Catalog.Upgrades.First(u => u.Id == "farmtank"), width);
        Gap(6);
        SubHeading("Sizes", width);
        var tank = Catalog.Upgrades.First(u => u.Id == "farmtank");
        for (var i = 0; i < Catalog.FarmerTankSizes.Length; i++)
        {
            var owned = i <= G.FarmerTankTier;
            TextLine(owned ? Theme.SageDeep : Theme.InkSoft,
                $"{Catalog.FarmerTankNames[i]} · {Units.Oz(Catalog.FarmerTankSizes[i])}" + (i == 0 ? " · everyone starts with it" : $" · farmer level {tank.Unlocks[i - 1]}, {tank.Prices[i - 1]:N0} coins"));
        }
    }

    private void DrawFarmerTankSummary(float width)
    {
        TextLine(Theme.Ink, $"{G.FarmerTankName} · holds {Units.Oz(G.MaxCarry)}");
        TextLine(Theme.InkSoft, $"Carrying {Units.Oz(G.Carried, "0.#")} · farmer level {G.FarmerLevel}");
        var cur = ImGui.GetCursorScreenPos();
        Ui.Bar(ImGui.GetWindowDrawList(), cur + new Vector2(0, 6), cur + new Vector2(Math.Min(width, 360), 14), G.MaxCarry > 0 ? Math.Clamp(G.Carried / G.MaxCarry, 0, 1) : 0, Theme.BlueDeep);
        ImGui.Dummy(new Vector2(width, 20));
        Ui.Wrapped("Fill it at your dairy (Herd > Kitchen). Farmer xp comes from hand milking, grooming, cleaning stalls, baking, filling jugs, deliveries and contracts.", Theme.InkSoft, width);
    }

    private void DrawBottleShop(float width)
    {
        Ui.Wrapped("Bigger bottles hold more each; extra bottles start filling when the one before is full.", Theme.InkSoft, width);
        Gap(6);
        foreach (var u in Catalog.Upgrades.Where(u => u.Id is "bottle" or "rack")) UpgradeRow(u, width);
    }

    private void DrawBottleSummary(float width)
    {
        TextLine(Theme.Ink, $"{G.BottleCount} × {G.BottleName} ({Units.Oz(G.BottleSize, "0")})");
        TextLine(Theme.InkSoft, $"Holds {Units.Oz(G.Capacity, "0")} in all");
        var rate = G.ProductionPerMinute();
        if (rate > 0) TextLine(Theme.InkSoft, $"Fills from empty in about {DairyGame.Wait(TimeSpan.FromMinutes(G.Capacity / rate))} at your current speed");
        Gap(6);
        var cur = ImGui.GetCursorScreenPos();
        var bh = 150f;
        for (var i = 0; i < G.BottleCount; i++)
        {
            var full = Math.Clamp((F.Cow.Milk - i * G.BottleSize) / G.BottleSize, 0f, 1f);
            Ui.Bottle(ImGui.GetWindowDrawList(), cur + new Vector2(i * (bh / 2 + 10), 0), new Vector2(bh / 2, bh), full, Ui.Flow.Still, null, G.BottleTier);
        }

        ImGui.Dummy(new Vector2(width, bh + 6));
    }

    private void DrawFeedShop(float width, bool treats)
    {
        Ui.Wrapped(treats
                ? $"Treats raise your milk quality toward the next grade. You can have one every hour."
                : "Bought anywhere, eaten only in your dairy. Manage what you own in the Pantry.", Theme.InkSoft, width);
        Gap(6);
        var hiddenCount = 0;
        foreach (var item in Catalog.Feed)
        {
            if (item.Baked || (item.Quality > 0) != treats || !G.FeedForYou(item)) continue;   // baked treats come off the dairy shelf
            var hidden = F.HiddenFeed!.Contains(item.Id);
            if (hidden) hiddenCount++;
            if (hidden && !showHiddenFeed) continue;

            var locked = G.FeedUnlockLevel(item) < item.Unlock;
            var have = G.Count(item.Id);
            var p1 = G.BuyFeedProblem(item, 1);
            var p5 = G.BuyFeedProblem(item, 5);
            var back = DairyGame.SellBackPrice(item);
            var lines = locked
                ? new[] { new Line($"Unlocks at {(item.Role == "bull" ? "bull " : item.Role == "both" ? "cow and bull " : "")}level {item.Unlock}", Theme.InkSoft) }
                : new[]
                {
                    new Line($"{item.Price} coins · you have {have}" + (have > 0 ? $" · sells back for {back}" : ""), Theme.InkSoft),
                    new Line(Effects(item), Theme.SageDeep),
                    new Line(item.Quality > 0
                        ? G.QualityTreatWait > TimeSpan.Zero
                            ? $"Quality treat · one every {Grades.QualityTreatHours:0} h · next in {DairyGame.Wait(G.QualityTreatWait)}"
                            : $"Quality treat · one every {Grades.QualityTreatHours:0} h · ready now"
                        : "", Theme.InkSoft),
                };

            var buttons = new List<Btn>();
            if (!locked)
            {
                buttons.Add(new Btn($"##buy1{item.Id}", "Buy 1", "honey", p1 == null, p1 ?? item.Desc));
                buttons.Add(new Btn($"##buy5{item.Id}", $"5 for {item.Price * 5}", "cream", p5 == null, p5));
            }

            var rowTop = ImGui.GetCursorScreenPos();
            var focused = item.Id == focusFeed && ImGui.GetTime() < focusFeedUntil;
            if (focused && !focusScrolled)
            {
                ImGui.SetScrollHereY(0.2f);
                focusScrolled = true;
            }

            var clicked = ListRow(Ico(item.Icon, locked || hidden ? 0.5f : 1f), item.Name + (hidden ? "  ·  hidden" : ""), locked || hidden ? Theme.InkSoft : Theme.Ink,
                lines, buttons, width);
            if (focused)
            {
                // The item you came to buy: a soft honey glow that fades out
                var a = (float)Math.Clamp((focusFeedUntil - ImGui.GetTime()) / 4, 0, 1);
                ImGui.GetWindowDrawList().AddRect(rowTop - new Vector2(4, 2), new Vector2(rowTop.X + width + 4, ImGui.GetCursorScreenPos().Y), Ui.U(Theme.HoneyDeep, 0.9f * a), 8, ImDrawFlags.None, 2.5f);
            }
            if (clicked < 0) continue;
            var id = buttons[clicked].Id;
            if (id.StartsWith("##buy1")) G.BuyFeed(item, 1);
            else if (id.StartsWith("##buy5")) G.BuyFeed(item, 5);
            else if (id.StartsWith("##sell1")) G.SellFeed(item, 1);
            else if (id.StartsWith("##sellall")) G.SellFeed(item, have);
            else if (id.StartsWith("##hide")) G.SetFeedHidden(item, !hidden);
        }

        if (hiddenCount > 0)
        {
            Gap(4);
            Ui.Check($"Show hidden ({hiddenCount})##showhiddenfeed{treats}", ref showHiddenFeed);
        }
    }

    /// <summary>Cow, bull and shared upgrades: free rewards at their level since 0.9.99 (only farmer tanks are bought).</summary>
    private void DrawLevelRewards(float width)
    {
        Ui.Wrapped("These come free as you level: no coins needed. Coins go on food, treats, tonics and your dairy's fund.", Theme.InkSoft, width);
        Gap(4);
        var rows = new List<(int Level, Upgrade U, int Step)>();
        foreach (var u in Catalog.Upgrades.Where(u => u.LevelReward && (!u.Bull || G.IsBull) && (!u.Cow || G.IsCow)))
            for (var i = 0; i < u.Unlocks.Length; i++) rows.Add((u.Unlocks[i], u, i));
        foreach (var (lvl, u, step) in rows.OrderBy(r => r.Level).ThenBy(r => r.U.Bull))
        {
            var have = G.Owned(u.Id) > step;
            var name = u.Name + (u.MaxLevel > 1 ? $" {step + 1}" : "");
            var who = u.Bull ? "Bull level" : "Level";
            ListRow(Ico(u.Icon, have ? 1f : 0.5f), name, have ? Theme.Ink : Theme.InkSoft,
                new[] { new Line(have ? $"Yours · {who.ToLowerInvariant()} {lvl}" : $"{who} {lvl}", have ? Theme.SageDeep : Theme.InkSoft), new Line(u.Desc, Theme.InkSoft) },
                Array.Empty<Btn>(), width);
        }
    }

    private void DrawUpgradeShop(float width, bool looks)
    {
        var list = Catalog.Upgrades.Where(u => u.Cosmetic == looks && !BottleUpgrades.Contains(u.Id) && !(u.Id == "stallkit" && G.Networked) && (!u.Bull || G.IsBull) && (!u.Cow || G.IsCow)).ToList();
        var owned = list.Where(u => G.Owned(u.Id) >= u.MaxLevel).ToList();
        foreach (var u in list)
        {
            if (G.Owned(u.Id) >= u.MaxLevel && !showOwnedUpgrades) continue;
            UpgradeRow(u, width);
        }

        if (owned.Count > 0)
        {
            Ui.Wrapped("Owned: " + string.Join(", ", owned.Select(u => u.Name)), Theme.SageDeep, width);
            Ui.Check($"List owned##showowned{looks}", ref showOwnedUpgrades);
        }
    }

    private void UpgradeRow(Upgrade u, float width)
    {
        {
            var have = G.Owned(u.Id);
            var maxed = have >= u.MaxLevel;
            var problem = G.UpgradeProblem(u);
            var levelText = u.MaxLevel > 1 ? $" {Math.Min(have + 1, u.MaxLevel)}/{u.MaxLevel}" : "";
            var desc = u.Id switch
            {
                "bottle" => maxed ? $"{G.BottleName}, {Units.Oz(G.BottleSize, "0")} each"
                    : $"Now {G.BottleName} ({Units.Oz(G.BottleSize, "0")}) → {Catalog.BottleNames[G.BottleTier + 1]} ({Units.Oz(Catalog.BottleSizes[G.BottleTier + 1], "0")})",
                "rack" => maxed ? $"{G.BottleCount} bottles" : $"Now {G.BottleCount} bottle{(G.BottleCount == 1 ? "" : "s")} → {G.BottleCount + 1}. {u.Desc}",
                _ => u.Desc,
            };
            var sub = maxed ? "Owned · " + desc
                : G.UnlockLevel(u) < u.Unlocks[have] ? $"Unlocks at {(u.Bull ? "bull " : u.Farmer ? "farmer " : "")}level {u.Unlocks[have]} · {desc}"
                : $"{u.Prices[have]} coins · {desc}";
            if (Row($"##up{u.Id}", u.Icon, u.Name + levelText + (u.Cosmetic ? "  ·  look" : ""), sub, maxed ? "Owned" : "Buy", "blue", problem == null,
                    maxed ? u.Desc : problem ?? u.Desc, width))
                G.BuyUpgrade(u);
        }
    }

    /// <summary>Stall upgrades (Dairy > Stalls). On the network only the owner, paid from the dairy fund.</summary>
    private void DrawStallUpgrades(float width)
    {
        if (G.Networked && !G.IsOwner) return;
        var prog = G.Networked ? G.Net.Progress : null;
        SubHeading(G.Networked ? "Dairy stalls (paid from the fund)" : "Your stalls", width);
        if (prog != null) TextLine(Theme.HoneyDeep, $"Dairy fund: {prog.Fund:N0} coins · best tier at level {prog.Level}: {Catalog.StallTierNames[prog.MaxTier]}");
        if (G.Stalls.Count == 0) Ui.Wrapped("No stalls yet. Set one up on the Dairy tab.", Theme.InkSoft, width);
        foreach (var s in G.Stalls.ToList())
        {
            var problem = G.StallUpgradeProblem(s);
            var next = Math.Min(4, s.Tier + 1);
            var sub = s.Tier >= 4 ? $"{Units.Oz(Catalog.StallSpeed[4], "0.##")}/s · {Catalog.StallYield[4]:0.00}x yield"
                : $"Now {Units.Oz(Catalog.StallSpeed[s.Tier], "0.##")}/s, {Catalog.StallYield[s.Tier]:0.00}x · next {Units.Oz(Catalog.StallSpeed[next], "0.##")}/s, {Catalog.StallYield[next]:0.00}x for {(prog != null ? $"{prog.TierPrice(next)} fund coins" : $"{Catalog.StallTierPrice[next]} coins")}";
            if (Row($"##stallup{s.Id}", "gear", $"{s.Name} · {Catalog.StallTierNames[s.Tier]}", sub, s.Tier >= 4 ? "Maxed" : "Upgrade", "blue",
                    problem == null, problem, width))
                G.UpgradeStall(s);
        }
    }

    // =====================================================================
    // Dairy (setup)
    // =====================================================================

    private void DrawDairy(Vector2 min, Vector2 max)
    {
        if (G.Networked)
        {
            DrawNetDairy(min, max);
            return;
        }

        var top = SubTabs("dairylocal", new[] { "Overview", "Stalls", "Farmhands" }, min, max.X - min.X);
        switch (Sub("dairylocal"))
        {
            case 0:
                var (cmin, cmax) = Column(top, max, 820);
                Flow("##place", cmin, cmax, new[] { new Card("Your dairy", DrawPlace) });
                break;
            case 1:
                Flow("##stalls", top, max, new[] { new Card("Stalls", DrawStalls) }, new[] { new Card("Stall upgrades", DrawStallUpgrades) }, 360);
                break;
            default:
                var (fmin, fmax) = Column(top, max, 820);
                Flow("##hands", fmin, fmax, new[] { new Card("Farmhands", DrawFarmhands) });
                break;
        }
    }

    private void DrawPlace(float width)
    {
        var d = F.Dairy;
        if (d == null)
        {
            Ui.Wrapped("Your dairy is a house you go inside: yours, your FC's, or a friend's. Care, rest and milking only work in there.", Theme.Ink, width);
        }
        else
        {
            TextLine(Theme.Ink, $"{d.Name}");
            TextLine(Theme.InkSoft, $"{Housing.Describe(d.Ward, d.Plot)}{(d.WorldName.Length > 0 ? " · " + d.WorldName : "")}");
            TextLine(G.Where.InDairy ? Theme.SageDeep : Theme.RoseDeep, G.Where.Why);
        }

        Gap(6);
        ImGui.SetNextItemWidth(Math.Min(240, width - 180));
        ImGui.InputText("##dairyname", ref dairyName, 40);
        ImGui.SameLine();
        var problem = G.DairyHereProblem();
        if (Ui.Button("##registerdairy", d == null ? "Register here" : "Move here", new Vector2(160, 30), "rose", problem == null,
                problem ?? (d == null ? "Make the house you're in your dairy." : "Move your dairy to this house. Your stalls are cleared.")))
            G.RegisterDairyHere(dairyName);
        if (d != null && dairyName != d.Name && dairyName.Trim().Length > 0)
        {
            if (Ui.Button("##rename", "Rename", new Vector2(110, 30), "cream")) G.RenameDairy(dairyName);
        }

        Gap(6);
        var radius = F.DairyRadius;
        ImGui.SetNextItemWidth(Math.Min(260, width - 10));
        if (Ui.Slider("##radius", ref radius, 0f, 40f, radius < 0.5f ? "Whole house counts" : "Within %.0f y of where you registered"))
        {
            F.DairyRadius = radius < 0.5f ? 0 : radius;
            plugin.SaveConfig();
        }

        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Units.Text("Limit the dairy to part of the house, like one room. Measured from where you stood when you registered."));
    }

    private void DrawStalls(float width)
    {
        if (G.Networked)
        {
            var pr = G.Net.Progress;
            Ui.Wrapped(G.IsOwner
                ? $"A stall is a seat in your dairy or its private place: a chair, bench or bed. Sit on it and press Add. " +
                  (G.SpareStalls > 0
                      ? $"Put as many as you like wherever you like (up to {G.MaxStalls}). You have {G.SpareStalls} you took down ({G.SpareStallsText}): the next {(G.SpareStalls == 1 ? "one goes" : "ones go")} up free, at {(G.SpareStalls == 1 ? "its" : "their")} tier, best first."
                      : $"Put as many as you like wherever you like (up to {G.MaxStalls}); the next costs {pr?.NextStallPrice ?? 0:N0} coins from the dairy fund, and each one costs more than the last. A stall you remove is kept: placing one again is free.")
                : "Your dairy's stalls. Sit on one to get milked.", Theme.InkSoft, width);
        }
        else Ui.Wrapped($"A stall is a seat in your dairy: a chair, bench or bed. Sit on it and press Add. You can have {G.MaxStalls}.", Theme.InkSoft, width);
        if (G.Networked)
        {
            Gap(4);
            var seed = G.Net.Progress?.Tank?.Seed ?? 0;
            Ui.Wrapped($"Breeding stalls: the owner switches a stall to breeding, and farmers or the owner load it with breedings ({Units.Oz(DairyGame.BreedStallSeedOz)} " +
                       $"of seed each, up to {DairyGame.BreedStallMaxLoaded}). A cow who sits in it for {DairyGame.BreedStallMinutes} minutes uses one and is bred (the same bonus as a scene, " +
                       $"no pregnancy). The seed tank has {Units.Oz(seed, "0.#")} now: bulls fill it, or buy seed on Market > Seed market.", seed < DairyGame.BreedStallSeedOz ? Theme.RoseDeep : Theme.InkSoft, width);
        }

        Gap(6);
        foreach (var s in G.Stalls.ToList())
        {
            var here = G.Where.AtStall == s;
            var inArea = !G.Networked || G.StallInArea(s);
            var owner = !G.Networked || G.IsOwner;
            var buttons = new List<Btn>();
            if (owner)
            {
                var mp = G.MoveStallProblem(s);
                buttons.Add(new Btn($"##mvstall{s.Id}", "Move here", "blue", mp == null, mp ?? "Move this stall to the seat you're sitting on. It keeps its name and tier."));
                buttons.Add(new Btn($"##rmstall{s.Id}", "Remove", "cream", true, G.Networked
                    ? "Take this stall down. It's kept: the next stall you place goes up free, at its tier. (To move it, sit on the new seat and use Move here.)"
                    : "Forget this stall."));
                if (G.Networked)
                    buttons.Add(new Btn($"##brstall{s.Id}", s.Breed ? "Make it milk" : "Make it breed", s.Breed ? "cream" : "rose", true,
                        s.Breed ? "Switch it back to a milking stall." : $"Switch it to a breeding stall: it stops milking, and a cow who sits in it for {DairyGame.BreedStallMinutes} minutes is bred, using {Units.Oz(DairyGame.BreedStallSeedOz)} of the dairy's seed."));
            }

            // Farmers and the owner load breeding stalls (and the owner can empty one)
            var loadAt = -1;
            var unloadAt = -1;
            if (G.Networked && s.Breed && G.CanCarry)
            {
                var lp = G.LoadStallProblem(s);
                loadAt = buttons.Count;
                buttons.Add(new Btn($"##ldstall{s.Id}", "Load 1", "sage", lp == null,
                    lp ?? $"Load one breeding: {Units.Oz(DairyGame.BreedStallSeedOz)} from the seed tank. Cows can only use loaded breedings (up to {DairyGame.BreedStallMaxLoaded}). +{DairyGame.BreedStallLoadXp} farmer xp."));
                if (G.IsOwner && s.Loaded > 0)
                {
                    unloadAt = buttons.Count;
                    buttons.Add(new Btn($"##ulstall{s.Id}", "Unload", "cream", true, "Put its loaded seed back into the tank."));
                }
            }

            var clicked = ListRow(Ico(s.Breed ? "ribbon" : "bucket"), s.Name + (s.Breed ? "  ·  breeding stall" : "") + (here ? "  ·  you're here" : ""), inArea ? Theme.Ink : Theme.InkSoft,
                new[]
                {
                    new Line(s.Breed ? $"{s.Loaded} of {DairyGame.BreedStallMaxLoaded} breedings loaded · a cow sits {DairyGame.BreedStallMinutes} min · doesn't milk"
                                     : $"{Catalog.StallTierNames[s.Tier]} · milked you {s.Sessions} time(s)", s.Breed ? (s.Loaded > 0 ? Theme.RoseDeep : Theme.Warn) : Theme.InkSoft),
                    new Line(inArea ? "" : "Outside the dairy's area: it won't work until you move it.", Theme.RoseDeep),
                }, buttons, width);
            if (clicked >= 0 && clicked == loadAt) G.LoadBreedingStall(s);
            else if (clicked >= 0 && clicked == unloadAt) G.UnloadBreedingStall(s);
            else if (!owner) { }
            else if (clicked == 0) G.MoveStall(s);
            else if (clicked == 1) G.RemoveStall(s);
            else if (clicked == 2) G.Net.SetBreedingStall(s.Id, !s.Breed, () => G.Notify(s.Breed ? $"{s.Name} milks again." : $"{s.Name} is a breeding stall now.", 0), e => G.Notify(e, 2));
        }

        if (G.Networked && !G.IsOwner) return;
        var problem = G.StallHereProblem();
        Gap(4);
        if (Ui.Button("##addstall", G.SpareStalls > 0 ? "Add the seat I'm on (free)" : "Add the seat I'm on", new Vector2(220, 36), "rose", problem == null,
                problem ?? (G.SpareStalls > 0 ? $"Puts back one you took down, free ({G.SpareStallsText}; the best first)." : null))) G.AddStallHere();
    }

    private void DrawFarmhands(float width)
    {
        Ui.Wrapped("Only a farmer of your dairy can hand milk you: they stand close, target you and press Milk (HUD > Herd Care). " +
                   "Just doing an emote near you never counts. It flows until you're empty.", Theme.InkSoft, width);
        Gap(6);
        var reg = G.RegisterProblem();
        var hasTest = F.Farmhands!.Any(f => f.IsTest);
        var topButtons = new List<Btn> { new("##addtarget", "Register my target", "sage", reg == null, reg ?? "Target the player you want, then press this.") };
        if (G.Dev)
            topButtons.Add(new Btn("##addtest", "Add test farmhand", "cream", !hasTest, hasTest ? "Already added." : "Developer: a pretend farmhand that milks you every few seconds."));
        var top = Buttons(topButtons, width);
        if (top == 0) G.AddFarmhandFromTarget();
        else if (top == 1) G.AddTestFarmhand();
        Gap(4);

        foreach (var fh in F.Farmhands!.Where(f => G.Dev || !f.IsTest).ToList())
        {
            string seen;
            Vector4 seenColor;
            if (fh.IsTest)
            {
                seen = "Always ready (testing only).";
                seenColor = Theme.SageDeep;
            }
            else
            {
                var s = G.Sight(fh);
                if (!s.Present)
                {
                    seen = "Not nearby.";
                    seenColor = Theme.InkSoft;
                }
                else
                {
                    var counts = s.Emote != 0 && G.HandEmoteIds().Contains(s.Emote);
                    seen = $"{s.Distance:0.0} y away · {(s.TargetingYou ? "targeting you" : "not targeting you")} · emote: {Emotes.Name(s.Emote)}{(counts ? " (milks)" : "")}";
                    seenColor = s.Distance <= G.HandRange ? Theme.SageDeep : Theme.RoseDeep;
                }
            }

            var avatar = fh.IsTest ? "test" : "farmhand";
            var buttons = fh.IsTest
                ? new[] { new Btn($"##rmhand{fh.Name}{fh.WorldId}", "Remove", "cream") }
                : new[]
                {
                    new Btn($"##rec{fh.Name}{fh.WorldId}", "Use their emote", "cream", true, "Have them do an emote, then press this to make it a milking emote."),
                    new Btn($"##rmhand{fh.Name}{fh.WorldId}", "Remove", "cream"),
                };
            var clicked = ListRow(c => Ui.Avatar(ImGui.GetWindowDrawList(), avatar, c, 20), fh.Display, Theme.Ink,
                new[] { new Line($"Milked you {fh.Sessions} time(s), {Units.Oz(fh.OzMilked, "0")}", Theme.InkSoft), new Line(seen, seenColor) }, buttons, width);
            if (clicked == buttons.Length - 1) G.RemoveFarmhand(fh);
            else if (clicked == 0 && !fh.IsTest) G.RecordEmote(fh);
        }

        DrawEmotes(width);
    }

    private void DrawEmotes(float width)
    {
        SubHeading("Milking emotes", width);
        string? remove = null;
        foreach (var e in F.HandEmotes!)
        {
            var id = Emotes.Find(e);
            TextLine(id == 0 ? Theme.Warn : Theme.Ink, id == 0 ? $"{e}  (the game has no such emote)" : $"{e}  ·  {Emotes.Name(id)}");
            ImGui.SameLine(width - 70);
            if (Ui.Small($"Remove##em{e}")) remove = e;
        }

        if (remove != null && F.HandEmotes.Count > 1)
        {
            F.HandEmotes.Remove(remove);
            plugin.SaveConfig();
        }

        ImGui.SetNextItemWidth(160);
        ImGui.InputText("##newemote", ref newEmote, 30);
        ImGui.SameLine();
        if (Ui.Small("Add emote") && newEmote.Trim().Length > 1)
        {
            var cmd = newEmote.Trim().StartsWith('/') ? newEmote.Trim() : "/" + newEmote.Trim();
            if (cmd.Equals("/kneel", StringComparison.OrdinalIgnoreCase)) G.Notify("/kneel doesn't work for hand milking. Try /beesknees or another dance.", 2);
            else if (!F.HandEmotes.Contains(cmd)) F.HandEmotes.Add(cmd);
            newEmote = "";
            plugin.SaveConfig();
        }

    }

    // =====================================================================
    // Progress
    // =====================================================================

    private void DrawProgress(Vector2 min, Vector2 max)
    {
        // Your levels down the left; Today and Awards wide on the right, one above the other, so their text fits on a line
        // Today's goals and awards wide in the main column; your levels at the side
        Flow("##progress", min, max, new[] { new Card("", w => StatStrip(ProgressTiles(), w)), new Card("Today's goals", DrawDaily), new Card("Awards", DrawAwards) },
            new[] { new Card("Your levels", DrawLevelsSummary) }, 380);
    }

    /// <summary>A small level line for one role (each role levels on its own).</summary>
    private void DrawRoleLevel(string title, int xp, Vector4 color, string about, float width)
    {
        var (lvl, into, need) = Leveling.FromXp(xp);
        SubHeading($"{title} {lvl}", width);
        var p = ImGui.GetCursorScreenPos();
        Ui.Bar(ImGui.GetWindowDrawList(), p + new Vector2(0, 4), p + new Vector2(width, 12), need == 0 ? 1 : (float)into / need, color);
        ImGui.Dummy(new Vector2(width, 16));
        TextLine(Theme.InkSoft, need == 0 ? "Max level" : $"{into} / {need} xp");
        Ui.Wrapped(about, Theme.InkSoft, width);
    }

    private void DrawCowLevel(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var (lvl, into, need) = Leveling.FromXp(F.Xp);
        var p = ImGui.GetCursorScreenPos();
        Ui.Seal(dl, p + new Vector2(44, 44), 42, $"{lvl}", Theme.RoseDeep);
        Ui.Text(dl, fonts.Heading, Leveling.Rank(lvl), p + new Vector2(100, 14), Theme.Ink);
        Ui.Text(dl, null, need == 0 ? "Max level" : $"{into} / {need} xp to level {lvl + 1}", p + new Vector2(100, 44), Theme.InkSoft);
        Ui.Bar(dl, p + new Vector2(100, 68), p + new Vector2(width, 76), need == 0 ? 1 : (float)into / need, Theme.RoseDeep);
        ImGui.SetCursorScreenPos(p);
        ImGui.Dummy(new Vector2(width, 96));
        var nextRank = Leveling.NextRank(lvl);
        if (nextRank != null) TextLine(Theme.InkSoft, $"Next rank: {nextRank}");

        SubHeading("Coming up", width);
        var shown = 0;
        for (var l = lvl + 1; l <= Leveling.MaxLevel && shown < 5; l++)
        {
            var u = G.CowUnlocksAt(l).ToList();
            if (u.Count == 0) continue;
            TextLine(Theme.Ink, $"Lv {l}");
            ImGui.SameLine(56);
            Ui.Wrapped(string.Join(", ", u), Theme.InkSoft, width - 56);
            shown++;
        }

        if (shown == 0) TextLine(Theme.InkSoft, "Everything is unlocked.");

        SubHeading("How to earn cow xp", width);
        Ui.Wrapped($"+1 xp for every {Units.Oz(Leveling.OzPerXpTick, "0.##")} of milk you make (more at better grades), a bonus when you're emptied at a stall or by hand, and daily goals.", Theme.InkSoft, width);
    }

    /// <summary>Progress: every role's level at a glance (details on your role pages (Today > Cow, Today > Bull, Herd > Farmer)), plus totals.</summary>
    private void DrawLevelsSummary(float width)
    {
        DrawRoleLevel("Cow level", F.Xp, Theme.RoseDeep, Leveling.Rank(G.Level), width);
        var nextPerk = Leveling.FarmerPerks.FirstOrDefault(p => p.Level > G.FarmerLevel);
        DrawRoleLevel("Farmer level", F.FarmerXp, Theme.SageDeep,
            (Leveling.FarmerRank(G.FarmerLevel) is { } ft ? ft + " · " : "") + $"{G.FarmerTankName} · carries {Units.Oz(G.MaxCarry)}" +
            (nextPerk.Name != null ? $" · next at {nextPerk.Level}: {nextPerk.Name}" : ""), width);
        DrawRoleLevel("Bull level", F.BullXp, Theme.HoneyDeep,
            Leveling.BullRank(G.BullLevel) is { } bt ? $"{bt} · titles at 25, 50, 75 and 100" : "Bull items unlock in the Shop as you level. Titles at 25, 50, 75 and 100.", width);
        Gap(4);
        if (Ui.Small("Role details##toroles")) tab = TabRoles;

        SubHeading("Totals", width);
        var st = F.Stats;
        void Stat(string k, string v)
        {
            TextLine(Theme.InkSoft, k);
            ImGui.SameLine(width * 0.6f);
            TextLine(Theme.Ink, v);
        }

        Stat("Milk given", $"{Units.Oz(st.TotalOz, "N0")}");
        Stat("Best milking", $"{Units.Oz(st.BestSessionOz, "0.#")}");
        Stat("Best grade", st.BestGrade < 0 ? "-" : Grades.Name(st.BestGrade));
        Stat("Stall milkings", $"{st.StallSessions}");
        Stat("Hand milkings", $"{st.HandSessions}");
        Stat("Orders filled", $"{st.OrdersFilled}");
        Stat("Bottles sold", $"{st.BottlesSold}");
        Stat("Coins earned", $"{st.CoinsEarned:N0}");
        Stat("Care tasks", $"{st.CareTasks}");
        Stat("Milk dumped", st.TimesDumped == 0 ? "never" : $"{st.TimesDumped} time(s), {Units.Oz(st.OzDumped, "0")}");
        // Breeding: as a cow, how often a bull bred you; as a bull, how many cows you've bred (scenes only)
        if (G.IsCow || st.TimesBred > 0) Stat("Times bred by a bull", $"{st.TimesBred}");
        if (G.IsBull || st.CowsBred > 0) Stat("Cows bred", $"{st.CowsBred}");
        if (F.EditsCaught > 0) Stat("Save edits undone", $"{F.EditsCaught}");
    }

    private void DrawDaily(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        TextLine(Theme.InkSoft, $"New goals in {Mins(G.UntilReset)}.");
        Gap(4);
        var goals = G.Goals();
        if (goals.Count == 0) Ui.Wrapped("Take a role (Today > Cow or Bull) to get daily goals.", Theme.InkSoft, width);
        foreach (var farmer in new[] { false, true })
        {
            var set = goals.Where(x => x.Farmer == farmer).ToList();
            if (set.Count == 0) continue;
            if (goals.Any(x => x.Farmer != farmer)) SubHeading(farmer ? "Farmer goals" : "Cow goals", width);
            foreach (var g in set)
            {
                var done = g.Have >= g.Need;
                var claimed = G.Claimed(g);
                var coins = g.Coins > 0 ? g.Coins : DairyGame.GoalCoins;
                var tip = claimed ? null : done ? $"+{coins} coins, +{DairyGame.GoalXp} {(g.Farmer ? "farmer" : "cow")} xp" : $"Not done yet. Pays {coins} coins.";
                var fmt = g.Need < 5 && g.Need != Math.Floor(g.Need) ? "0.##" : "0";
                if (ListRow(null, g.Name, claimed ? Theme.InkSoft : Theme.Ink, new[] { new Line($"{Math.Min(g.Have, g.Need).ToString(fmt)} / {g.Need.ToString(fmt)} · {coins} coins", g.Coins > 0 ? Theme.HoneyDeep : Theme.InkSoft) },
                        new[] { new Btn($"##claim{g.Bit}", claimed ? "Claimed" : "Claim", "sage", done && !claimed, tip) }, width,
                        g.Have / g.Need, done ? Theme.SageDeep : Theme.BlueDeep) == 0)
                    G.Claim(g);
            }

            Ui.Wrapped($"Finish the four {(farmer ? "farmer" : "cow")} goals above the quota for {DairyGame.AllGoalsCoins} bonus coins. The quota is your main pay: a farmer or the owner sets its size.", Theme.InkSoft, width);
        }

        SubHeading("Recent", width);
        foreach (var line in F.Log!.Take(14)) Ui.Wrapped(line, Theme.InkSoft, width);
    }

    private void DrawAwards(float width)
    {
        TextLine(Theme.InkSoft, $"{F.Awards.Count} of {Awards.All.Count} · 25 coins each");
        Gap(6);
        foreach (var a in Awards.All)
        {
            var have = F.Awards.Contains(a.Id);
            ListRow(Ico("ribbon", have ? 1f : 0.3f), a.Name, have ? Theme.Ink : Theme.InkSoft, new[] { new Line(a.Desc, Theme.InkSoft) }, Array.Empty<Btn>(), width);
        }
    }

    // =====================================================================
    // Settings
    // =====================================================================

    private void DrawSettings(Vector2 min, Vector2 max)
    {
        Flow("##settings", min, max, new[] { new Card("Settings", DrawPrefs) }, new[] { new Card(G.Dev ? "Developer" : "Help", DrawDev) }, -1);
    }

    private void DrawPrefs(float width)
    {
        var changed = false;
        var b = F.ShowHud;
        if (Ui.Check("Show the milk bottle HUD (/milkers hud)", ref b)) { F.ShowHud = b; changed = true; }
        if (F.ShowHud)
        {
            ImGui.Indent();
            b = F.HudOnlyInDairy;
            if (Ui.Check("Only while I'm in a dairy", ref b)) { F.HudOnlyInDairy = b; changed = true; }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Units.Text("Hides the HUD everywhere else: it only shows in your dairy or a dairy you're visiting, even when you're full or being milked somewhere else."));
            ImGui.Unindent();
        }
        b = F.LockHud;
        if (Ui.Check("Lock the HUD in place", ref b)) { F.LockHud = b; changed = true; }
        b = F.ChatEcho;
        if (Ui.Check("Echo events to my chat log (only you see it)", ref b)) { F.ChatEcho = b; changed = true; }
        b = F.PumpNews;
        if (Ui.Check("Tell me when a dairy turns on its Velvet pump", ref b)) { F.PumpNews = b; changed = true; }
        b = F.NetEnabled;
        if (Ui.Check("Join the Eorzea Milkers Network", ref b)) { F.NetEnabled = b; changed = true; }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Units.Text("Dairies, invites, deliveries and the online count. Shares only what the network needs: a random id for this install, your dairy's listing, your character name with the dairy you join, and a backup of your save (never your network key or developer phrase)."));

        // Who can scan you (target you and press Scan): your milk, bonuses, breeding and pregnancy
        TextLine(Theme.Ink, "Who can scan me:");
        foreach (var (key, label) in new[] { ("anyone", "Anyone"), ("dairy", "My dairy only"), ("nobody", "Nobody") })
        {
            ImGui.SameLine();
            if (ImGui.RadioButton($"{label}##scan{key}", F.ScanAllow == key)) { F.ScanAllow = key; changed = true; G.Net.BeatWithin(1); }
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Units.Text("A scan shows your milk and seed, what's speeding them up, your bred bonus, pregnancy and when you can be bred again."));

        DrawDisplaySettings(width, ref changed);
        DrawSlappySettings(width, ref changed);
        DrawBlockedPlayers(width);

        // Milkers Stats, the website: link this character to your Discord account to see "My stats" there
        if (F.NetEnabled)
        {
            SubHeading("Milkers Stats", width);
            if (!discordChecked) { discordChecked = true; G.Net.RefreshDiscord(); }
            var ds = G.Net.Discord;
            TextLine(Theme.Ink, ds?.Linked == true ? $"Milkers Stats: linked to Discord ({ds.Name})" : "Milkers Stats: not linked to Discord");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Units.Text("Milkers Stats is the network's website: leaderboards, dairies and players. Your levels, this week's milk and your lifetime totals show there for players in public dairies. Linking your Discord lets you sign in and see all of your own stats, private dairies too."));
            if (Ui.Button("##discordlink", ds?.Linked == true ? "Link again" : "Link my Discord", new Vector2(150, 26), "rose", !discordBusy))
            {
                discordBusy = true;
                G.Net.DiscordLink(url => { discordBusy = false; Dalamud.Utility.Util.OpenLink(url); G.Notify("Your browser opened Milkers Stats: sign in with Discord there to finish linking.", 1); discordChecked = false; },
                    e => { discordBusy = false; G.Notify(e, 2); });
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Units.Text("Opens Milkers Stats in your browser. Sign in with Discord there and this character is linked (the link works once, for 15 minutes)."));
            if (ds is { Page.Length: > 0 })
            {
                ImGui.SameLine();
                if (Ui.Button("##statspage", "Open Milkers Stats", new Vector2(150, 26), "sage")) Dalamud.Utility.Util.OpenLink(ds.Page);
            }
            if (ds?.Linked == true)
            {
                ImGui.SameLine();
                if (Ui.Button("##discordunlink", "Unlink", new Vector2(80, 26), "mauve")) G.Net.DiscordUnlink(e => G.Notify(e, 2));
            }
        }

        SubHeading("Backup and restore", width);
        DrawBackupPrivacy(width, ref changed);
        if (changed) plugin.SaveConfigSoon();   // (a slider being dragged changes it every frame)
    }

    /// <summary>Settings: stall markers, metric, sounds.</summary>
    private void DrawDisplaySettings(float width, ref bool changed)
    {
        SubHeading("Display and sound", width);
        var b = F.ShowStallMarkers;
        if (Ui.Check("Show stall markers (only you see them)", ref b)) { F.ShowStallMarkers = b; changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Units.Text("A small dot above each of your dairy's stalls while you're in the dairy: green for a stall that milks you, orange for a breeding stall."));
        if (F.ShowStallMarkers)
        {
            var here = G.StallsHere().Count();
            ImGui.Indent();
            TextLine(Theme.InkSoft, !G.AtHome ? "Markers show once you're in your dairy."
                : here > 0 ? $"Marking {here} stall{(here == 1 ? "" : "s")} here{(G.InPrivatePlace ? " (private place)" : "")}."
                : G.Stalls.Count == 0 ? "Your dairy has no stalls yet." : $"None of your {G.Stalls.Count} stall(s) are in this part of the dairy.");
            ImGui.Unindent();
        }

        b = F.Metric;
        if (Ui.Check("Show milk in metric (ml and litres)", ref b)) { F.Metric = b; Units.Metric = b; changed = true; }

        b = F.SoundOn;
        if (Ui.Check("Milking sounds (only you hear them)", ref b)) { F.SoundOn = b; changed = true; }
        var vol = F.SoundVolume;
        ImGui.SetNextItemWidth(200);
        if (Ui.Slider("Sound volume", ref vol, 0f, 1f, "%.2f")) { F.SoundVolume = vol; changed = true; }
        ImGui.SameLine();
        if (Ui.Small("Test")) plugin.Sounds.Play("pump_loop.wav");

        // Your own recordings
        if (Ui.Small("Open my sounds folder")) plugin.Sounds.OpenCustomFolder();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Put your own .wav or .mp3 files here, named pump_start, pump_loop, pump_stop or squirt.\n" +
                             "They replace the built-in sounds (the loop plays over and over while a stall milks you).\n" +
                             plugin.Sounds.CustomDir);
        var custom = Sounds.Names.Where(plugin.Sounds.IsCustom).ToList();
        Ui.Wrapped(custom.Count == 0 ? "Using the built-in sounds." : $"Your own: {string.Join(", ", custom.Select(n => n.Replace('_', ' ')))}.", Theme.InkSoft, width);
        // Play buttons, wrapping to the next line when the card is narrow
        var x0 = ImGui.GetCursorPosX();
        var first = true;
        foreach (var n in Sounds.Names)
        {
            var label = $"Play {n.Replace('_', ' ')}";
            var w = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
            if (!first)
            {
                ImGui.SameLine();
                if (ImGui.GetCursorPosX() + w > x0 + width) ImGui.NewLine();
            }

            first = false;
            if (Ui.Small($"{label}##snd{n}")) plugin.Sounds.Play(n + ".wav");
        }
    }

    /// <summary>Settings: backup and restore, privacy, and withdrawing the 18+ confirmation.</summary>
    private void DrawBackupPrivacy(float width, ref bool changed)
    {
        if (F.BackupOptOut)
        {
            Ui.Wrapped("Backups are off: you chose to play without them, so a lost save can't be recovered.", Theme.Warn, width);
            if (Ui.Small("Set up backups"))
            {
                F.BackupOptOut = false;
                F.NetEnabled = true;
                plugin.SaveConfig();
            }
        }
        else
            Ui.Wrapped("Your save is backed up on the Eorzea Milkers server every few minutes. New PC or lost settings? Get everything back with your recovery code, or a restore key from #restore-save in the Discord.", Theme.InkSoft, width);
        if (Ui.Small("Backup and restore...")) plugin.Restore.IsOpen = true;

        SubHeading("Privacy and safety", width);
        Ui.Wrapped("Everything stays in this window and your own chat log. Nothing is posted in public chat. The plugin only moves your character when you press Visit and confirm (Lifestream takes you there), and only does an emote for you when you press a button for it (like Milk on the farmer page). " +
                   "Farmhands are only ever people you registered yourself or your dairy invited. " +
                   "The network only shows your dairy's address when you make it public, and your name only if you choose to show it.", Theme.InkSoft, width);

        Gap(10);
        if (Ui.Small("Withdraw 18+ confirmation"))
        {
            F.Confirmed18 = false;
            ticked18 = false;
            G.Stop();
            changed = true;
        }
    }

    /// <summary>Developer-only: testing buttons and the settings players can't change.</summary>
    private void DrawDevTools(float width)
    {
        var changed = false;
        var why = Plugin.PluginInterface.IsDev ? "Dev build (loaded from Dev Plugin Locations)." : "Unlocked with your developer phrase. \"/milkers dev off\" turns it off.";
        Ui.Wrapped("Developer mode. " + why + " Players never see this panel.", Theme.BlueDeep, width);

        SubHeading("Shortcuts", width);
        if (Ui.Small("Fill me up")) G.DevFillUp();
        ImGui.SameLine();
        if (Ui.Small("+500 coins")) G.DevCoins();
        ImGui.SameLine();
        if (Ui.Small("Reset needs to 80")) G.DevResetNeeds();
        if (Ui.Small("Fake a farmhand stroke")) G.DevStroke();
        ImGui.SameLine();
        if (Ui.Small("Add test farmhand")) G.AddTestFarmhand();
        if (Ui.Small("Spoil my milk now")) G.DevSpoil();
        ImGui.SameLine();
        if (Ui.Small("Spoils in 1 minute")) G.DevNearlySpoiled();
        if (Ui.Small("+100 milk quality")) G.DevQuality(100);
        ImGui.SameLine();
        if (Ui.Small("+1 level")) G.DevLevel();

        SubHeading("Game rules (players always get the defaults)", width);
        var b = F.Paused;
        if (Ui.Check("Pause the game (needs and milk stop changing)", ref b))
        {
            F.Paused = b;
            if (b) G.Stop("Paused.");
            changed = true;
        }

        b = F.AutoStall;
        if (Ui.Check("Sitting in a stall starts milking by itself (default on)", ref b)) { F.AutoStall = b; changed = true; }
        var speed = F.MilkSpeed;
        ImGui.SetNextItemWidth(200);
        if (Ui.Slider("Milk speed (default 1x)", ref speed, 0.25f, 20f, "%.2fx")) { F.MilkSpeed = speed; changed = true; }
        var stall = F.StallRange;
        ImGui.SetNextItemWidth(200);
        if (Ui.Slider("Stall seat range (players: 0.9 y)", ref stall, 0.5f, 4f, "%.1f")) { F.StallRange = stall; changed = true; }
        // The Grand Creamery: where weekly contracts are delivered, for everyone
        ImGui.Spacing();
        Ui.Wrapped("Grand Creameries: weekly contract delivery points, up to 3 (one per Grand Company).", Theme.Ink, width);
        TextLine(Theme.InkSoft, "Name");
        ImGui.SetNextItemWidth(Math.Min(260, width));
        ImGui.InputTextWithHint("##creameryname", "The Grand Creamery", ref creameryName, 40);
        TextLine(Theme.InkSoft, "Radius");
        ImGui.SetNextItemWidth(Math.Min(260, width));
        Ui.Slider("##creameryradius", ref creameryRadius, 3f, 30f, "%.0f yalms");
        for (var slot = 0; slot < 3; slot++)
        {
            var cr = G.Creameries.FirstOrDefault(c => c.Slot == slot);
            ImGui.Spacing();
            Ui.Wrapped(cr != null ? $"{slot + 1}. {cr.Name} · {cr.Zone} · radius {cr.Radius:0} y" : $"{slot + 1}. (empty)", cr != null ? Theme.Ink : Theme.InkSoft, width);
            if (Ui.Small($"Set here##creamset{slot}") && G.Networked) G.SetCreameryHere(slot, creameryName, creameryRadius);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(Units.Text("Puts this Grand Creamery where you're standing, with the name and radius above, for every player. Takes effect within a minute."));
            if (cr != null)
            {
                ImGui.SameLine();
                if (Ui.Small($"Remove##creamdel{slot}") && G.Networked) G.RemoveCreamery(slot);
            }
        }

        if (G.Creameries.Count == 0) TextLine(Theme.InkSoft, "None set: contracts ship from each dairy.");
        ImGui.Spacing();

        var sleepy = F.DevCanSleep;
        if (Ui.Check("Let me doze and fall asleep (anti-AFK test)", ref sleepy)) { F.DevCanSleep = sleepy; changed = true; }
        TextLine(Theme.InkSoft, $"Idle {(int)G.IdleSeconds}s · {G.Wake} · milk-making today {F.DayAwakeMinutes / 60f:0.0} h");
        var range = F.HandRange;
        ImGui.SetNextItemWidth(200);
        if (Ui.Slider("Farmhand range (default 3 y)", ref range, 1f, 8f, "%.1f")) { F.HandRange = range; changed = true; }
        b = F.HandNeedsTarget;
        if (Ui.Check("Farmhand must be targeting me (default on)", ref b)) { F.HandNeedsTarget = b; changed = true; }
        var srv = F.NetServerOverride;
        ImGui.SetNextItemWidth(320);
        if (ImGui.InputText("Test network server (blank = live)", ref srv, 200)) { F.NetServerOverride = srv; changed = true; }
        TextLine(Theme.InkSoft, $"Network: {G.Net.Status}  ·  {G.Net.Api ?? "no address"}");
        if (Ui.Small("Reset rules to defaults"))
        {
            F.Paused = false;
            F.AutoStall = true;
            F.MilkSpeed = 1f;
            F.StallRange = 0.9f;
            F.HandRange = 3f;
            F.HandNeedsTarget = true;
            changed = true;
        }

        if (changed) plugin.SaveConfigSoon();   // (a slider being dragged changes it every frame)
    }

    private void DrawDev(float width)
    {
        if (G.Dev) DrawDevTools(width);

        SubHeading("What the plugin sees", width);
        var w = G.Where;
        var me = Plugin.ObjectTable.LocalPlayer;
        var (ward, plot) = Housing.Current();
        TextLine(Theme.Ink, $"In a house: {(w.InHouse ? Housing.Describe(ward, plot) : "no")}   Territory {Plugin.ClientState.TerritoryType}");
        TextLine(Theme.Ink, $"In your dairy: {(w.InDairy ? "yes" : "no")}  ·  {w.Why}");
        TextLine(Theme.Ink, $"Seated: {(w.Seated ? "yes" : "no")} (mode {Emotes.Mode(me)})  ·  Stall: {w.AtStall?.Name ?? "none"}");
        TextLine(Theme.Ink, $"Your emote: {Emotes.Name(Emotes.Current(me))}");
        if (me != null) TextLine(Theme.Ink, $"Position: {me.Position.X:0.0}, {me.Position.Y:0.0}, {me.Position.Z:0.0}");

        SubHeading("How to play", width);
        Ui.Wrapped("1. Join a dairy (Dairies tab, ask the owner for an invite) or start your own on the Dairy tab.\n" +
                   "2. Cows: milk fills up over time, faster with Fed, Watered, Comfy and Happy (Today > Care).\n" +
                   "3. Get milked on one of your dairy's stalls, or by a farmer pressing Milk on you. You're paid by your grade.\n" +
                   "4. Farmers: Herd Care is on the HUD and the Kitchen is on Herd > Farmer. Fill jugs in the Kitchen, then deliver on Market > Deliveries.\n" +
                   "5. Spend coins in the Shop. The full guide is the ? at the top, or /milkers guide.", Theme.Ink, width);

        SubHeading("Having trouble?", width);
        Ui.Wrapped("Copy your support info and paste it in #bug-reports on the Discord: it has your setup and what the plugin did recently (no passwords or keys). Also: /milkers support.", Theme.Ink, width);
        if (Ui.Small("Copy support info##helpsupport")) plugin.CopySupportInfo();

        SubHeading("Community", width);
        Ui.Wrapped("Questions, finding a dairy, update news and testing builds: join the Eorzea Milkers Discord (18+).", Theme.Ink, width);
        if (Ui.Small("Join the Discord##helpdiscord")) Plugin.OpenDiscord();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(Units.Text(Plugin.DiscordUrl));

        SubHeading("Credits", width);
        Ui.Wrapped("Milking machine sound: \"Milk Pump Step02\" by Erdie, freesound.org/s/49877 (cut into start, loop and stop).", Theme.InkSoft, width);
    }
}
