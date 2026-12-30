using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using VelvetDairy.Game;

namespace VelvetDairy.Windows;

/// <summary>
/// The page layout (0.9.99.25): each page is one scrolling area with a main column of cards and, when it has one, a
/// narrower side column. A card is as tall as what's in it, so nothing sits in a small box of its own that scrolls.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>One card: a small caps title (optional), its body (gets the inner width) and an optional "i" tooltip.</summary>
    private sealed record Card(string Title, Action<float> Body, string? Tip = null);

    private const float CardGap = 14f, CardPadX = 20f, CardPadY = 16f;

    /// <summary>A scrolling page: the main cards on the left and the side cards on the right (sideW &lt; 0: half each).</summary>
    private void Flow(string id, Vector2 min, Vector2 max, IReadOnlyList<Card> main, IReadOnlyList<Card>? side = null, float sideW = 320f)
    {
        var size = max - min;
        if (size.X < 60 || size.Y < 60) return;
        ImGui.SetCursorScreenPos(min);
        if (ImGui.BeginChild(id, size, false))
        {
            var o = ImGui.GetCursorScreenPos();
            var w = ImGui.GetContentRegionAvail().X - 12;   // room for the scrollbar, so it never covers a card
            var hasSide = side is { Count: > 0 };
            var sw = !hasSide ? 0 : sideW < 0 ? (w - CardGap) / 2 : Math.Min(sideW, w * 0.45f);
            var mw = hasSide ? w - sw - CardGap : w;
            var y1 = Stack(id + "m", main, o, mw);
            var y2 = hasSide ? Stack(id + "s", side!, o + new Vector2(mw + CardGap, 0), sw) : o.Y;
            ImGui.SetCursorScreenPos(new Vector2(o.X, Math.Max(y1, y2)));
            ImGui.Dummy(new Vector2(1, 4));
        }

        ImGui.EndChild();
    }

    /// <summary>Cards one under the other from p. Returns the y under the last one.</summary>
    private float Stack(string id, IReadOnlyList<Card> cards, Vector2 p, float width)
    {
        var y = p.Y;
        for (var i = 0; i < cards.Count; i++)
        {
            ImGui.PushID($"{id}{i}");
            y = DrawCard(cards[i], new Vector2(p.X, y), width) + CardGap;
            ImGui.PopID();
        }

        return y;
    }

    /// <summary>A flat card at p that grows to fit its body. Returns its bottom edge.</summary>
    private float DrawCard(Card c, Vector2 p, float width)
    {
        var dl = ImGui.GetWindowDrawList();
        // The body goes on the top layer; the card is drawn under it once we know how tall the body was
        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);
        var inner = width - CardPadX * 2;
        var y = p.Y + CardPadY;
        if (c.Title.Length > 0)
        {
            // The title in a little pink pill with a heart before it
            var ts = Ui.Measure(fonts.Cap, c.Title.ToUpperInvariant());
            var a0 = new Vector2(p.X + CardPadX - 4, y - 2);
            var a1 = a0 + new Vector2(ts.X + 34, ts.Y + 6);
            dl.AddRectFilled(a0, a1, Ui.U(Theme.Rose), (a1.Y - a0.Y) / 2);
            Heart(dl, new Vector2(a0.X + 13, (a0.Y + a1.Y) / 2), 4.5f, Theme.Bubblegum);
            Ui.Text(dl, fonts.Cap, c.Title.ToUpperInvariant(), new Vector2(a0.X + 24, y + 1), Theme.CowInk);
            if (c.Tip != null) InfoDot(dl, new Vector2(a1.X + 12, (a0.Y + a1.Y) / 2), c.Tip);
            y = a1.Y + 10;
        }

        ImGui.SetCursorScreenPos(new Vector2(p.X + CardPadX, y));
        ImGui.BeginGroup();
        c.Body(inner);
        ImGui.EndGroup();
        var bottom = Math.Max(ImGui.GetItemRectMax().Y, y) + CardPadY - 4;
        dl.ChannelsSetCurrent(0);
        Ui.Card(dl, p, new Vector2(p.X + width, bottom));
        dl.ChannelsMerge();
        ImGui.SetCursorScreenPos(new Vector2(p.X, bottom));
        return bottom;
    }

    /// <summary>A tiny heart: two circles and a point.</summary>
    private static void Heart(ImDrawListPtr dl, Vector2 c, float s, Vector4 color)
    {
        var col = Ui.U(color);
        dl.AddCircleFilled(c + new Vector2(-s * 0.5f, -s * 0.25f), s * 0.58f, col, 12);
        dl.AddCircleFilled(c + new Vector2(s * 0.5f, -s * 0.25f), s * 0.58f, col, 12);
        dl.AddTriangleFilled(c + new Vector2(-s * 1.05f, 0), c + new Vector2(s * 1.05f, 0), c + new Vector2(0, s * 1.1f), col);
    }

    /// <summary>A small "i" that shows the longer explanation when hovered (instead of a paragraph on the card).</summary>
    private void InfoDot(ImDrawListPtr dl, Vector2 c, string tip)
    {
        var hov = ImGui.IsMouseHoveringRect(c - new Vector2(9, 9), c + new Vector2(9, 9));
        dl.AddCircle(c, 7.5f, Ui.U(hov ? Theme.RoseDeep : Theme.Line), 0, 1.2f);
        Ui.Text(dl, fonts.Tiny, "i", c + new Vector2(0.5f, 0), hov ? Theme.RoseDeep : Theme.InkSoft, 0.5f, 0.5f);
        if (hov) ImGui.SetTooltip(Units.Text(tip));
    }

    /// <summary>A small coloured chip with caps text at the cursor's line (for a stall's use, a role, a state). Returns its width.</summary>
    private float Chip(ImDrawListPtr dl, Vector2 at, string text, Vector4 fill, Vector4 ink)
    {
        var size = Ui.Measure(fonts.Cap, text.ToUpperInvariant());
        var a1 = at + new Vector2(size.X + 14, 20);
        dl.AddRectFilled(at, a1, Ui.U(fill), 99);
        Ui.Text(dl, fonts.Cap, text.ToUpperInvariant(), (at + a1) / 2, ink, 0.5f, 0.5f);
        return a1.X - at.X;
    }
}
