using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace VelvetDairy.Windows;

/// <summary>
/// The smaller windows (Kitchen, Herd Care, Guide, What's new and the pop-ups) dressed like the main window: paper,
/// the rose title bar, rounded frames, and paper cards around each part (<see cref="BeginPanel"/>).
/// </summary>
public static class PaperStyle
{
    private static readonly (ImGuiCol Col, Vector4 Color)[] Colors =
    {
        (ImGuiCol.WindowBg, Theme.Paper), (ImGuiCol.ChildBg, new Vector4(0, 0, 0, 0)),
        (ImGuiCol.TitleBg, Theme.Lighten(Theme.Title, 0.2f)), (ImGuiCol.TitleBgActive, Theme.Title), (ImGuiCol.TitleBgCollapsed, Theme.Lighten(Theme.Title, 0.2f)),
        (ImGuiCol.Text, Theme.Ink), (ImGuiCol.TextDisabled, Theme.InkSoft),
        (ImGuiCol.FrameBg, Theme.CardBg), (ImGuiCol.FrameBgHovered, Theme.Paper), (ImGuiCol.FrameBgActive, Theme.Paper),
        (ImGuiCol.Button, Theme.CardBg), (ImGuiCol.ButtonHovered, Theme.Alpha(Theme.Rose, 0.6f)), (ImGuiCol.ButtonActive, Theme.Rose),
        (ImGuiCol.Header, Theme.Alpha(Theme.Rose, 0.45f)), (ImGuiCol.HeaderHovered, Theme.Alpha(Theme.Rose, 0.6f)), (ImGuiCol.HeaderActive, Theme.Rose),
        (ImGuiCol.Separator, Theme.Divider), (ImGuiCol.Border, Theme.Line),
        (ImGuiCol.PopupBg, Theme.Paper), (ImGuiCol.CheckMark, Theme.RoseDeep),
        (ImGuiCol.SliderGrab, Theme.RoseDeep), (ImGuiCol.SliderGrabActive, Theme.Ink),
        (ImGuiCol.PlotHistogram, Theme.BlueDeep),
        (ImGuiCol.ScrollbarBg, new Vector4(0, 0, 0, 0)), (ImGuiCol.ScrollbarGrab, Theme.Alpha(Theme.RoseDeep, 0.35f)),
        (ImGuiCol.ScrollbarGrabHovered, Theme.Alpha(Theme.RoseDeep, 0.55f)), (ImGuiCol.ScrollbarGrabActive, Theme.RoseDeep),
        (ImGuiCol.ResizeGrip, Theme.Alpha(Theme.RoseDeep, 0.25f)), (ImGuiCol.ResizeGripHovered, Theme.Alpha(Theme.RoseDeep, 0.5f)), (ImGuiCol.ResizeGripActive, Theme.RoseDeep),
    };

    private static readonly (ImGuiStyleVar Var, float Value)[] Vars =
    {
        (ImGuiStyleVar.WindowRounding, 12f), (ImGuiStyleVar.ChildRounding, 10f), (ImGuiStyleVar.FrameRounding, 8f),
        (ImGuiStyleVar.GrabRounding, 8f), (ImGuiStyleVar.PopupRounding, 8f), (ImGuiStyleVar.ScrollbarSize, 10f),
        (ImGuiStyleVar.FrameBorderSize, 1f),
    };

    public static void Push()
    {
        foreach (var (col, color) in Colors) ImGui.PushStyleColor(col, color);
        foreach (var (v, f) in Vars) ImGui.PushStyleVar(v, f);
        // (Vector2 style vars need the Vector2 overload: a float there is a fatal ImGui error)
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));
    }

    public static void Pop()
    {
        ImGui.PopStyleVar(Vars.Length + 1);
        ImGui.PopStyleColor(Colors.Length);
    }

    // ---------------------------------------------------------------- paper cards inside a window

    private static ImDrawListPtr panelList;
    private static Vector2 panelStart;
    private const float PanelPad = 12f;

    /// <summary>Starts a paper card around what follows (up to <see cref="EndPanel"/>), with an optional heading.</summary>
    public static void BeginPanel(string? title = null)
    {
        panelList = ImGui.GetWindowDrawList();
        panelList.ChannelsSplit(2);
        panelList.ChannelsSetCurrent(1);
        panelStart = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(panelStart + new Vector2(PanelPad, PanelPad - 2));
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(panelStart.X + ImGui.GetContentRegionAvail().X - PanelPad);
        if (title != null) Heading(title, ImGui.GetContentRegionAvail().X - PanelPad);
    }

    /// <summary>Ends the card: draws its paper behind everything in it, the full width of the window.</summary>
    public static void EndPanel()
    {
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
        var end = ImGui.GetItemRectMax();
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        var max = new Vector2(right, end.Y + PanelPad - 2);
        panelList.ChannelsSetCurrent(0);
        DrawPaper(panelList, panelStart, max);
        panelList.ChannelsMerge();
        ImGui.SetCursorScreenPos(new Vector2(panelStart.X, max.Y + 8));
        ImGui.Dummy(Vector2.Zero);
    }

    /// <summary>A card's paper: cream, a hairline edge and a soft lip under it (like the main window's cards).</summary>
    public static void DrawPaper(ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        dl.AddRectFilled(min + new Vector2(0, 2), max + new Vector2(0, 2), Ui.U(Theme.Alpha(Theme.RoseDeep, 0.10f)), 10);
        dl.AddRectFilled(min, max, Ui.U(Theme.CardBg), 10);
        dl.AddRect(min, max, Ui.U(Theme.Line), 10, ImDrawFlags.None, 1f);
    }

    /// <summary>A card heading: small capitals in rose with a hairline to the right, like the main window's.</summary>
    public static void Heading(string text, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = Ui.Text(dl, Ui.Fonts?.Cap, text.ToUpperInvariant(), p, Theme.RoseDeep);
        var y = p.Y + size.Y / 2 + 1;
        if (width > size.X + 16) dl.AddLine(new Vector2(p.X + size.X + 8, y), new Vector2(p.X + width, y), Ui.U(Theme.Line), 1f);
        ImGui.Dummy(new Vector2(Math.Max(1, width), size.Y + 4));
    }

    /// <summary>A rounded progress bar at the cursor (the same as the main window's).</summary>
    public static void Bar(float t, Vector4 color, float width, float height = 10f)
    {
        var p = ImGui.GetCursorScreenPos();
        Ui.Bar(ImGui.GetWindowDrawList(), p, p + new Vector2(width, height), t, color);
        ImGui.Dummy(new Vector2(width, height));
    }
}
