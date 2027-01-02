using System;
using System.Numerics;
using VelvetDairy.Game;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;

namespace VelvetDairy.Windows;

/// <summary>Game fonts. Jupiter is FFXIV's serif (fits the creamery look); TrumpGothic is used for small caps labels.</summary>
public sealed class Fonts : IDisposable
{
    public IFontHandle Title { get; }     // wordmark and big letters (TrumpGothic: big Jupiter lacks glyphs)
    public IFontHandle Heading { get; }   // card titles
    public IFontHandle Small { get; }     // small serif
    public IFontHandle Label { get; }     // small caps labels and buttons
    public IFontHandle Row { get; }       // list entry titles
    public IFontHandle Tiny { get; }      // the smallest print (the version under the plugins list)
    public IFontHandle Cap { get; }       // small capital labels over cards and columns
    public IFontHandle Button { get; }    // button labels, in normal case (Axis, the game's own UI font)

    // Jupiter has no "0" glyph, so text with numbers in it is drawn with Axis (the game's UI font) instead
    private readonly IFontHandle numTitle;
    private readonly IFontHandle numHeading;
    private readonly IFontHandle numSmall;

    public Fonts()
    {
        var atlas = Plugin.PluginInterface.UiBuilder.FontAtlas;
        Title = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.TrumpGothic34)); // big Jupiter is missing most letters
        Heading = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter23));
        Small = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter16));
        Label = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.TrumpGothic23));
        Row = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Jupiter20));
        Cap = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.TrumpGothic184));
        Tiny = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis12));
        Button = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis14));
        numTitle = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis36));
        numHeading = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis18));
        numSmall = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Axis14));
    }

    /// <summary>TrumpGothic (Label) has no middle dot, arrow or ellipsis; it draws them as "tt". Swap them for plain characters.</summary>
    public string Clean(IFontHandle? font, string text) =>
        font == Label || font == Cap ? text.Replace(" · ", " - ").Replace("·", "-").Replace("→", "-").Replace("…", "...") : text;

    /// <summary>The font to actually draw with: swaps a Jupiter font for Axis when the text has digits.</summary>
    public IFontHandle? For(IFontHandle? font, string text)
    {
        if (font == null || !HasDigit(text)) return font;
        if (font == Title) return numTitle;
        if (font == Heading || font == Row) return numHeading;
        if (font == Small) return numSmall;
        return font;
    }

    private static bool HasDigit(string text)
    {
        foreach (var ch in text)
            if (ch is >= '0' and <= '9') return true;
        return false;
    }

    public void Dispose()
    {
        Tiny.Dispose();
        Button.Dispose();
        Cap.Dispose();
        Title.Dispose();
        Heading.Dispose();
        Small.Dispose();
        Label.Dispose();
        Row.Dispose();
        numTitle.Dispose();
        numHeading.Dispose();
        numSmall.Dispose();
    }
}

/// <summary>Boutique creamery palette: warm cream, dusty rose, powder blue, sage, honey.</summary>
public static class Theme
{
    // The boutique creamery palette (the plugin's own look; 0.9.99.29 brought it back after the redesign tries)
    public static readonly Vector4 Paper = new(0.985f, 0.968f, 0.935f, 1f);
    public static readonly Vector4 CardBg = new(0.985f, 0.968f, 0.935f, 1f);    // plain buttons and tab trays
    public static readonly Vector4 Line = new(0.87f, 0.80f, 0.76f, 1f);         // fine borders
    public static readonly Vector4 Cream = new(0.955f, 0.925f, 0.875f, 1f);
    public static readonly Vector4 Linen = new(0.915f, 0.880f, 0.825f, 1f);
    public static readonly Vector4 Ink = new(0.36f, 0.23f, 0.26f, 1f);
    public static readonly Vector4 InkSoft = new(0.55f, 0.44f, 0.45f, 1f);
    public static readonly Vector4 Rose = new(0.87f, 0.67f, 0.69f, 1f);
    public static readonly Vector4 RoseDeep = new(0.66f, 0.38f, 0.44f, 1f);
    public static readonly Vector4 Blue = new(0.70f, 0.78f, 0.855f, 1f);
    public static readonly Vector4 BlueDeep = new(0.38f, 0.50f, 0.635f, 1f);
    public static readonly Vector4 Sage = new(0.72f, 0.80f, 0.705f, 1f);
    public static readonly Vector4 SageDeep = new(0.415f, 0.54f, 0.43f, 1f);
    public static readonly Vector4 Honey = new(0.895f, 0.80f, 0.61f, 1f);
    public static readonly Vector4 HoneyDeep = new(0.69f, 0.54f, 0.305f, 1f);
    public static readonly Vector4 Mauve = new(0.78f, 0.70f, 0.77f, 1f);
    public static readonly Vector4 Stone = new(0.84f, 0.815f, 0.785f, 1f);
    public static readonly Vector4 StoneDeep = new(0.54f, 0.51f, 0.49f, 1f);
    public static readonly Vector4 Warn = new(0.74f, 0.32f, 0.30f, 1f);
    public static readonly Vector4 Shadow = new(0.35f, 0.22f, 0.22f, 0.18f);
    public static readonly Vector4 Side = new(0.985f, 0.968f, 0.935f, 0.9f);    // the header and the sidebar, over the wallpaper
    public static readonly Vector4 Divider = new(0.88f, 0.80f, 0.78f, 1f);      // between rows in a card
    public static readonly Vector4 Title = new(0.494f, 0.231f, 0.302f, 1f);     // the window's title bar
    // Candy colours for bubbly buttons (0.9.99.27)
    public static readonly Vector4 Bubblegum = new(0.914f, 0.522f, 0.627f, 1f);
    public static readonly Vector4 Mint = new(0.788f, 0.910f, 0.792f, 1f);
    public static readonly Vector4 Sky = new(0.784f, 0.871f, 0.965f, 1f);
    public static readonly Vector4 Butter = new(0.988f, 0.886f, 0.647f, 1f);
    public static readonly Vector4 Lilac = new(0.894f, 0.851f, 0.957f, 1f);
    // Role chips: a soft fill and a deep text colour
    public static readonly Vector4 CowChip = new(0.953f, 0.867f, 0.886f, 1f), CowInk = new(0.557f, 0.247f, 0.333f, 1f);
    public static readonly Vector4 BullChip = new(0.961f, 0.910f, 0.812f, 1f), BullInk = new(0.478f, 0.329f, 0.094f, 1f);
    public static readonly Vector4 FarmerChip = new(0.886f, 0.925f, 0.867f, 1f), FarmerInk = new(0.247f, 0.400f, 0.286f, 1f);
    public static readonly Vector4 DairyChip = new(0.882f, 0.910f, 0.941f, 1f), DairyInk = new(0.243f, 0.353f, 0.471f, 1f);

    public static Vector4 Alpha(Vector4 c, float a) => new(c.X, c.Y, c.Z, c.W * a);
    public static Vector4 Lighten(Vector4 c, float k) => new(c.X + (1 - c.X) * k, c.Y + (1 - c.Y) * k, c.Z + (1 - c.Z) * k, c.W);
    public static Vector4 Darken(Vector4 c, float k) => new(c.X * (1 - k), c.Y * (1 - k), c.Z * (1 - k), c.W);

    /// <summary>Gauge colour: calm when fine, rose when getting low, red when urgent.</summary>
    public static Vector4 NeedColor(float v, Vector4 ok) => v >= 20 ? ok : RoseDeep;   // a need bonus running out (never a warning: plain is fine)

    public static Vector4 GradeColor(int g) => g switch
    {
        0 => StoneDeep,
        1 => SageDeep,
        2 => BlueDeep,
        3 => RoseDeep,
        _ => HoneyDeep,
    };
}

/// <summary>Drawing helpers shared by the main window and the HUD.</summary>
public static class Ui
{
    public static Art? Art { get; set; }
    public static Fonts? Fonts { get; set; }

    public static uint U(Vector4 c) => ImGui.GetColorU32(c);
    public static uint U(Vector4 c, float alpha) => ImGui.GetColorU32(Theme.Alpha(c, alpha));
    public static float EaseOut(float t) => 1f - MathF.Pow(1f - Math.Clamp(t, 0f, 1f), 3f);

    /// <summary>Draws text aligned around pos (0,0 = top-left, 0.5,0.5 = centered). Returns its size.</summary>
    public static Vector2 Text(ImDrawListPtr dl, IFontHandle? font, string text, Vector2 pos, Vector4 col, float alignX = 0f, float alignY = 0f)
    {
        text = Units.Text(text);
        text = Fonts?.Clean(font, text) ?? text;
        font = Fonts?.For(font, text) ?? font;
        IDisposable? pushed = font?.Push();
        try
        {
            var size = ImGui.CalcTextSize(text);
            var p = new Vector2(MathF.Round(pos.X - size.X * alignX), MathF.Round(pos.Y - size.Y * alignY));
            dl.AddText(p, U(col), text);
            return size;
        }
        finally
        {
            pushed?.Dispose();
        }
    }

    public static Vector2 Measure(IFontHandle? font, string text)
    {
        text = Units.Text(text);
        text = Fonts?.Clean(font, text) ?? text;
        font = Fonts?.For(font, text) ?? font;
        IDisposable? pushed = font?.Push();
        try { return ImGui.CalcTextSize(text); }
        finally { pushed?.Dispose(); }
    }

    /// <summary>Text that wraps inside a width, drawn at the cursor. Returns the height used.</summary>
    public static void Wrapped(string text, Vector4 col, float width)
    {
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        ImGui.TextColored(col, Units.Text(text));
        ImGui.PopTextWrapPos();
    }

    // ---------------------------------------------------------------- surfaces

    /// <summary>Cream card with a fine double rule.</summary>
    public static void Card(ImDrawListPtr dl, Vector2 min, Vector2 max, bool blue = false, bool velvet = false)
    {
        // The plugin's own paper card texture
        var tex = Art?.Card(blue);
        if (tex != null)
        {
            Windows.Art.NineSlice(dl, tex, min, max, 48f, 34f);
            if (velvet) VelvetFrame(dl, min, max);
            return;
        }

        dl.AddRectFilled(min + new Vector2(0, 3), max + new Vector2(0, 3), U(Theme.Shadow), 14);
        dl.AddRectFilled(min, max, U(Theme.Paper), 14);
        dl.AddRect(min, max, U(blue ? Theme.BlueDeep : Theme.RoseDeep, 0.5f), 14, ImDrawFlags.None, 1.5f);
        dl.AddRect(min + new Vector2(9, 9), max - new Vector2(9, 9), U(blue ? Theme.BlueDeep : Theme.RoseDeep, 0.35f), 8, ImDrawFlags.None, 1f);
        if (velvet) VelvetFrame(dl, min, max);
    }

    /// <summary>Cow level 75: a velvet border with a thin gold line inside it around the HUD.</summary>
    public static void VelvetFrame(ImDrawListPtr dl, Vector2 min, Vector2 max)
    {
        dl.AddRect(min + new Vector2(3, 3), max - new Vector2(3, 3), U(Theme.RoseDeep, 0.85f), 13, ImDrawFlags.None, 3f);
        dl.AddRect(min + new Vector2(7, 7), max - new Vector2(7, 7), U(Theme.HoneyDeep, 0.7f), 10, ImDrawFlags.None, 1f);
    }

    /// <summary>A small gold star (cow level 75).</summary>
    public static void Star(ImDrawListPtr dl, Vector2 c, float r)
    {
        var pts = new Vector2[10];
        for (var i = 0; i < 10; i++)
        {
            var a = -MathF.PI / 2 + i * MathF.PI / 5;
            var rr = i % 2 == 0 ? r : r * 0.45f;
            pts[i] = c + new Vector2(MathF.Cos(a) * rr, MathF.Sin(a) * rr);
        }

        // A star isn't convex: fill it as triangles from the middle
        for (var i = 0; i < 10; i++) dl.AddTriangleFilled(c, pts[i], pts[(i + 1) % 10], U(Theme.Honey));
        for (var i = 0; i < 10; i++) dl.AddLine(pts[i], pts[(i + 1) % 10], U(Theme.HoneyDeep), 1f);
    }

    /// <summary>A small gold crown (cow or farmer level 100 with the Velvet crown).</summary>
    public static void Crown(ImDrawListPtr dl, Vector2 at, float h)
    {
        var w = h * 1.25f;
        var gold = U(Theme.Honey);
        var deep = U(Theme.HoneyDeep);
        // A band with three points on top
        var band0 = at + new Vector2(0.06f * w, 0.55f * h);
        var band1 = at + new Vector2(0.94f * w, h);
        dl.AddRectFilled(band0, band1, gold, 1.5f);
        foreach (var (l, tip, r) in new[] { (0.04f, 0.18f, 0.40f), (0.30f, 0.5f, 0.70f), (0.60f, 0.82f, 0.96f) })
            dl.AddTriangleFilled(at + new Vector2(l * w, 0.6f * h), at + new Vector2(tip * w, tip == 0.5f ? 0 : 0.12f * h), at + new Vector2(r * w, 0.6f * h), gold);
        dl.AddRect(band0, band1, deep, 1.5f, ImDrawFlags.None, 1f);
        dl.AddCircleFilled(at + new Vector2(0.5f * w, 0.55f * h), h * 0.1f, U(Theme.RoseDeep));
    }

    /// <summary>Small-caps label with a hairline after it, like a menu board heading.</summary>
    public static void Eyebrow(ImDrawListPtr dl, string text, Vector2 pos, float width, Vector4? color = null)
    {
        var c = color ?? Theme.RoseDeep;
        var size = Text(dl, Fonts?.Label, text.ToUpperInvariant(), pos, c);
        var y = pos.Y + size.Y * 0.55f;
        if (width > size.X + 12) dl.AddLine(new Vector2(pos.X + size.X + 10, y), new Vector2(pos.X + width, y), U(c, 0.35f), 1f);
    }

    public static void Icon(ImDrawListPtr dl, string name, Vector2 center, float radius, float alpha = 1f)
    {
        var tex = Art?.Icon(name);
        if (tex == null)
        {
            dl.AddCircleFilled(center, radius, U(Theme.Cream, alpha));
            dl.AddCircle(center, radius, U(Theme.RoseDeep, 0.7f * alpha), 0, 1.5f);
            return;
        }

        var tint = ImGui.GetColorU32(new Vector4(1, 1, 1, alpha));
        dl.AddImage(tex.Handle, center - new Vector2(radius, radius), center + new Vector2(radius, radius), Vector2.Zero, Vector2.One, tint);
    }

    public static void Avatar(ImDrawListPtr dl, string name, Vector2 center, float radius)
    {
        var tex = Art?.Avatar(name);
        if (tex == null)
        {
            dl.AddCircleFilled(center, radius, U(Theme.Rose));
            return;
        }

        dl.AddImage(tex.Handle, center - new Vector2(radius, radius), center + new Vector2(radius, radius));
    }

    /// <summary>Round seal with a grade letter.</summary>
    public static void Seal(ImDrawListPtr dl, Vector2 center, float radius, string letter, Vector4 ink)
    {
        var tex = Art?.Seal;
        if (tex != null) dl.AddImage(tex.Handle, center - new Vector2(radius, radius), center + new Vector2(radius, radius));
        else
        {
            dl.AddCircleFilled(center, radius, U(Theme.Rose));
            dl.AddCircleFilled(center, radius * 0.78f, U(Theme.Paper));
        }

        var font = radius > 34 ? Fonts?.Title : Fonts?.Heading;
        Text(dl, font, letter, center + new Vector2(0, 1), ink, 0.5f, 0.5f);
    }

    public enum Flow { Still, Filling, Draining }

    /// <summary>
    /// The milk bottle gauge: glass, milk cropped to the fill level with a moving surface, then label and highlights on top.
    /// While filling, drops of milk fall in and splash; while draining, bubbles rise and the surface sloshes.
    /// </summary>
    /// <summary>
    /// Where milk sits in each bottle image (fractions of the image): how high it reaches when full, the bottom,
    /// where drops fall in, and the inside width of the body.
    /// </summary>
    private sealed record BottleStyle(float Top, float Bottom, float NeckY, float NeckX, bool Drops, float InX0, float InX1, bool Round = false);

    private static readonly BottleStyle[] Styles =
    {
        new(0.20f, 0.96f, 0.12f, 0.5f, true, 0.12f, 0.88f),           // 0 (unused)
        new(0.20f, 0.96f, 0.12f, 0.5f, true, 0.12f, 0.88f),           // 1 Quart
        new(0.27f, 0.96f, 0.19f, 0.5f, true, 0.08f, 0.92f),           // 2 Half gallon
        new(0.21f, 0.96f, 0.12f, 0.405f, true, 0.07f, 0.74f),         // 3 Gallon
        new(0.17f, 0.96f, 0.13f, 0.28f, true, 0.06f, 0.94f),          // 4 Big jug (big milk jug, cap on the left)
        new(0.444f, 0.902f, 0f, 0.5f, false, 0.41f, 0.59f),           // 5 Milk churn (milk shows in the window)
        new(0.444f, 0.902f, 0f, 0.5f, false, 0.41f, 0.59f),           // 6 Velvet churn (a golden milk churn)
    };

    private static BottleStyle StyleFor(int tier) => Styles[Math.Clamp(tier, 1, 6)];

    /// <summary>Inside width of the bottle at a height (fractions), for the surface line.</summary>
    private static (float X0, float X1) InsideAt(BottleStyle st, float y)
    {
        if (!st.Round) return (st.InX0, st.InX1);
        // Ellipse body centred at 0.6425 with half-height 0.3425; the neck above it is narrow
        if (y < 0.33f) return (0.44f, 0.56f);
        var dy = (y - 0.6425f) / 0.3425f;
        var half = 0.44f * MathF.Sqrt(Math.Max(0f, 1f - dy * dy));
        return (0.5f - half, 0.5f + half);
    }

    public static void Bottle(ImDrawListPtr dl, Vector2 min, Vector2 size, float fill, Flow flow = Flow.Still, Vector4? milkTint = null, int tier = 1)
    {
        fill = Math.Clamp(fill, 0f, 1f);
        var max = min + size;
        var back = Art?.BottleBack(tier);
        var milk = Art?.BottleMilk(tier);
        var front = Art?.BottleFront(tier);
        var t = (float)ImGui.GetTime();
        var st = StyleFor(tier);

        // How high the milk is, between this bottle's bottom and its full line
        var top = st.Top;
        var bottom = st.Bottom;
        var level = bottom - (bottom - top) * fill;
        var surfaceY = min.Y + size.Y * level;

        if (back == null || milk == null || front == null)
        {
            var bmin = new Vector2(min.X + size.X * 0.1f, min.Y + size.Y * top);
            var bmax = new Vector2(max.X - size.X * 0.1f, min.Y + size.Y * bottom);
            dl.AddRectFilled(bmin, bmax, U(Theme.Cream), 16);
            dl.AddRectFilled(new Vector2(bmin.X, surfaceY), bmax, U(Theme.Paper), 16);
            dl.AddRect(bmin, bmax, U(Theme.StoneDeep, 0.6f), 16, ImDrawFlags.None, 2f);
            return;
        }

        dl.AddImage(back.Handle, min, max);

        if (fill > 0.001f)
        {
            var tint = ImGui.GetColorU32(milkTint ?? Vector4.One);

            // Wavy surface: the milk is drawn in thin vertical slices, each cut at its own wave height
            var amp = size.Y * (flow == Flow.Draining ? 0.010f : flow == Flow.Filling ? 0.006f : 0.003f);
            var speed = flow == Flow.Draining ? 3.2f : 1.8f;
            const int slices = 36;
            var surface = new Vector2[slices + 1];
            for (var i = 0; i <= slices; i++)
            {
                var u = i / (float)slices;
                var wave = MathF.Sin(t * speed + u * 9f) * amp + MathF.Sin(t * speed * 1.7f - u * 15f) * amp * 0.45f;
                var y = Math.Clamp(surfaceY + wave, min.Y + size.Y * top, max.Y);
                surface[i] = new Vector2(min.X + size.X * u, y);
            }

            for (var i = 0; i < slices; i++)
            {
                var u0 = i / (float)slices;
                var u1 = (i + 1) / (float)slices;
                var y = Math.Min(surface[i].Y, surface[i + 1].Y);
                var v0 = (y - min.Y) / size.Y;
                dl.AddImage(milk.Handle, new Vector2(min.X + size.X * u0, y), new Vector2(min.X + size.X * u1, max.Y),
                    new Vector2(u0, v0), new Vector2(u1, 1f), tint);
            }

            // A soft cream line along the surface, inside the glass
            var (ix0, ix1) = InsideAt(st, level);
            for (var i = 0; i < slices; i++)
            {
                var u = (i + 0.5f) / slices;
                if (u < ix0 + 0.03f || u > ix1 - 0.03f) continue;
                dl.AddLine(surface[i], surface[i + 1], U(Theme.Linen, 0.95f), 2f);
            }

            if (flow == Flow.Draining) Bubbles(dl, min, size, surfaceY, t, st);
        }

        if (flow == Flow.Filling && st.Drops) Drops(dl, min, size, surfaceY, t, st);

        dl.AddImage(front.Handle, min, max);
    }

    /// <summary>Drops of milk falling from the neck into the bottle, with a small splash.</summary>
    private static void Drops(ImDrawListPtr dl, Vector2 min, Vector2 size, float surfaceY, float t, BottleStyle st)
    {
        const float period = 1.6f;
        var cx = min.X + size.X * st.NeckX;
        var startY = min.Y + size.Y * st.NeckY;
        var r = Math.Max(2f, size.X * 0.028f);
        var milkCol = U(new Vector4(1f, 0.995f, 0.975f, 1f));
        var edge = U(Theme.StoneDeep, 0.35f);

        for (var k = 0; k < 2; k++)
        {
            var phase = (t / period + k * 0.5f) % 1f;
            var x = cx + (k == 0 ? -1 : 1) * size.X * 0.03f;
            const float fall = 0.62f;
            if (phase < fall)
            {
                var p = phase / fall;
                var y = startY + (surfaceY - startY - r) * p * p;   // speeds up as it falls
                var stretch = 1f + p * 0.8f;
                dl.AddCircleFilled(new Vector2(x, y), r, milkCol);
                dl.AddTriangleFilled(new Vector2(x - r * 0.9f, y - r * 0.2f), new Vector2(x, y - r * 2.2f * stretch), new Vector2(x + r * 0.9f, y - r * 0.2f), milkCol);
                dl.AddCircle(new Vector2(x, y), r, edge, 0, 1f);
            }
            else
            {
                // Splash: a few droplets jump up and fall back, and a ring spreads out
                var p = (phase - fall) / (1f - fall);
                for (var j = -2; j <= 2; j++)
                {
                    if (j == 0) continue;
                    var dx = j * size.X * 0.035f * p;
                    var dy = -MathF.Sin(p * MathF.PI) * size.Y * 0.03f * (1.2f - Math.Abs(j) * 0.3f);
                    dl.AddCircleFilled(new Vector2(x + dx, surfaceY + dy), r * 0.45f * (1 - p * 0.5f), U(new Vector4(1f, 0.995f, 0.975f, 1f - p)));
                }

                var ring = size.X * 0.04f + size.X * 0.14f * p;
                dl.AddLine(new Vector2(x - ring, surfaceY + 1), new Vector2(x + ring, surfaceY + 1), U(Theme.StoneDeep, 0.35f * (1 - p)), 1.5f);
            }
        }
    }

    /// <summary>Little bubbles rising through the milk while it drains.</summary>
    private static void Bubbles(ImDrawListPtr dl, Vector2 min, Vector2 size, float surfaceY, float t, BottleStyle st)
    {
        var bottomY = min.Y + size.Y * (st.Bottom - 0.02f);
        if (bottomY - surfaceY < 8) return;
        for (var k = 0; k < 7; k++)
        {
            var seed = k * 0.618f;
            var phase = (t * (0.35f + (k % 3) * 0.12f) + seed) % 1f;
            var span = st.InX1 - st.InX0;
            var x = min.X + size.X * (st.InX0 + span * (0.15f + ((k * 0.37f) % 1f) * 0.7f)) + MathF.Sin(t * 2f + k) * size.X * span * 0.02f;
            var y = bottomY - (bottomY - surfaceY) * phase;
            var r = Math.Max(1.5f, size.X * (0.012f + (k % 2) * 0.008f));
            dl.AddCircle(new Vector2(x, y), r, U(Theme.StoneDeep, 0.35f * (1 - phase * 0.7f)), 0, 1f);
        }
    }

    /// <summary>Labelled need gauge with an icon. Returns its height.</summary>
    public static float Gauge(ImDrawListPtr dl, Vector2 pos, float width, string icon, string label, float value, Vector4 color, string? valueText = null)
    {
        const float r = 17f;
        Icon(dl, icon, pos + new Vector2(r, r + 2), r);
        var x = pos.X + r * 2 + 10;
        var w = width - (x - pos.X);
        Text(dl, Fonts?.Label, label.ToUpperInvariant(), new Vector2(x, pos.Y - 1), Theme.InkSoft);
        Text(dl, Fonts?.Small, valueText ?? $"{value:0}", new Vector2(x + w, pos.Y), Theme.Ink, 1f);
        var barMin = new Vector2(x, pos.Y + 24);
        var barMax = new Vector2(x + w, pos.Y + 32);
        dl.AddRectFilled(barMin, barMax, U(Theme.Linen), 4);
        var c = Theme.NeedColor(value, color);
        var fillMax = new Vector2(barMin.X + (barMax.X - barMin.X) * Math.Clamp(value / 100f, 0f, 1f), barMax.Y);
        if (fillMax.X > barMin.X + 1) dl.AddRectFilled(barMin, fillMax, U(c), 4);
        dl.AddRect(barMin, barMax, U(Theme.StoneDeep, 0.25f), 4, ImDrawFlags.None, 1f);
        return r * 2 + 6;
    }

    /// <summary>
    /// Rounded progress bar. At least minH tall (grown evenly around the space given), so bars read as bars: 8 in the
    /// windows, the mini HUD passes less where it's tight.
    /// </summary>
    public static void Bar(ImDrawListPtr dl, Vector2 min, Vector2 max, float t, Vector4 color, float minH = 8f)
    {
        if (max.Y - min.Y < minH)
        {
            var grow = (minH - (max.Y - min.Y)) / 2;
            min.Y -= grow;
            max.Y += grow;
        }

        var r = (max.Y - min.Y) / 2;
        dl.AddRectFilled(min, max, U(Theme.Linen), r);
        dl.AddRect(min, max, U(Theme.Line, 0.7f), r, ImDrawFlags.None, 1f);
        var fx = min.X + (max.X - min.X) * Math.Clamp(t, 0f, 1f);
        if (fx > min.X + 1)
        {
            dl.AddRectFilled(min, new Vector2(Math.Max(fx, min.X + r * 2), max.Y), U(color), r);
            // A little shine along the top, like a jelly bar
            if (max.Y - min.Y >= 6 && fx - min.X > r * 2)
                dl.AddRectFilled(min + new Vector2(r * 0.6f, 1), new Vector2(fx - r * 0.6f, min.Y + (max.Y - min.Y) * 0.4f), U(new Vector4(1, 1, 1, 1), 0.35f), r);
        }
    }

    // ---------------------------------------------------------------- buttons

    /// <summary>
    /// A bubble button sized to its words, for the places that used a plain ImGui button: "Label" or "Label##id"
    /// (cream unless a colour is given). A size with a width of 0 fits the words; a height of 0 is 26.
    /// </summary>
    /// <summary>A checkbox in the plugin's look: a rounded rose box with a white tick when on, a soft white box when off.</summary>
    public static bool Check(string label, ref bool value)
    {
        var cut = label.IndexOf("##", StringComparison.Ordinal);
        var text = cut >= 0 ? label[..cut] : label;
        const float box = 16f;
        var ts = text.Length > 0 ? ImGui.CalcTextSize(text) : Vector2.Zero;
        var h = Math.Max(ImGui.GetFrameHeight() - 4, Math.Max(box, ts.Y));
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(box + (text.Length > 0 ? 8 + ts.X : 0), h);
        var pressed = ImGui.InvisibleButton(label.Length > 0 ? label : "##check", size);
        if (pressed) value = !value;
        var hov = ImGui.IsItemHovered();
        var a = ImGui.GetStyle().Alpha;
        var dl = ImGui.GetWindowDrawList();
        var b0 = new Vector2(p.X, p.Y + (h - box) / 2);
        var b1 = b0 + new Vector2(box, box);
        if (value)
        {
            var fill = hov ? Theme.Lighten(Theme.Rose, 0.12f) : Theme.Rose;
            dl.AddRectFilled(b0, b1, U(fill, a), 4f);
            var c = U(new Vector4(1, 1, 1, 1), a);
            dl.AddLine(b0 + new Vector2(3.8f, 8.2f), b0 + new Vector2(6.8f, 11.2f), c, 2f);
            dl.AddLine(b0 + new Vector2(6.8f, 11.2f), b0 + new Vector2(12.2f, 4.8f), c, 2f);
        }
        else
        {
            dl.AddRectFilled(b0, b1, U(new Vector4(1, 0.99f, 0.97f, 1), a), 4f);
            dl.AddRect(b0, b1, U(hov ? Theme.Rose : Theme.RoseDeep, (hov ? 0.9f : 0.45f) * a), 4f, ImDrawFlags.None, 1.4f);
        }

        if (text.Length > 0)
            dl.AddText(new Vector2(b1.X + 8, p.Y + (h - ts.Y) / 2), ImGui.GetColorU32(ImGuiCol.Text), text);
        return pressed;
    }

    /// <summary>
    /// A slider in the plugin's look: a thin rounded track, a round knob, and the label and value after it.
    /// fmt is the printf-style text ImGui used ("%.2f", "%.0f y"); a fmt with no number is shown as it is.
    /// </summary>
    public static bool Slider(string label, ref float value, float min, float max, string fmt = "%.2f")
    {
        var cut = label.IndexOf("##", StringComparison.Ordinal);
        var text = cut >= 0 ? label[..cut] : label;
        var w = Math.Max(80f, ImGui.CalcItemWidth());
        const float h = 22f, r = 8f;
        var p = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(label.Length > 0 ? label : "##slider", new Vector2(w, h));
        var hov = ImGui.IsItemHovered();
        var changed = false;
        if (ImGui.IsItemActive() && max > min)
        {
            var t = Math.Clamp((ImGui.GetIO().MousePos.X - p.X - r) / Math.Max(1f, w - 2 * r), 0f, 1f);
            var nv = min + t * (max - min);
            if (Math.Abs(nv - value) > 1e-6f) { value = nv; changed = true; }
        }

        var a = ImGui.GetStyle().Alpha;
        var dl = ImGui.GetWindowDrawList();
        var frac = max > min ? Math.Clamp((value - min) / (max - min), 0f, 1f) : 0f;
        var cy = p.Y + h / 2;
        var t0 = new Vector2(p.X + r, cy - 4);
        var t1 = new Vector2(p.X + w - r, cy + 4);
        dl.AddRectFilled(t0, t1, U(new Vector4(0.94f, 0.89f, 0.86f, 1), a), 4f);
        var kx = t0.X + (t1.X - t0.X) * frac;
        if (kx > t0.X + 1) dl.AddRectFilled(t0, new Vector2(kx, t1.Y), U(Theme.Rose, 0.75f * a), 4f);
        dl.AddCircleFilled(new Vector2(kx, cy + 1.5f), r + 1, U(Theme.RoseDeep, 0.15f * a));
        dl.AddCircleFilled(new Vector2(kx, cy), r, U(hov ? new Vector4(1, 1, 1, 1) : new Vector4(1, 0.97f, 0.97f, 1), a));
        dl.AddCircle(new Vector2(kx, cy), r, U(Theme.Rose, a), 0, 2f);

        var shown = FormatValue(fmt, value);
        var after = text.Length > 0 ? $"{text}  {shown}" : shown;
        ImGui.SameLine(0, 8);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(after);
        return changed;
    }

    private static string FormatValue(string fmt, float value)
    {
        var m = System.Text.RegularExpressions.Regex.Match(fmt, @"%\.?(\d*)f");
        if (!m.Success) return fmt.Replace("%%", "%");
        var digits = m.Groups[1].Value.Length > 0 ? int.Parse(m.Groups[1].Value) : 6;
        var num = value.ToString("F" + digits, System.Globalization.CultureInfo.CurrentCulture);
        return (fmt[..m.Index] + num + fmt[(m.Index + m.Length)..]).Replace("%%", "%");
    }

    /// <summary>How wide a button's words are (normal case, the button font).</summary>
    public static float ButtonTextWidth(string text) => Measure(Fonts?.Button, text).X;

    public static bool Small(string label, Vector2 size = default, string color = "cream", bool enabled = true, string? tooltip = null)
    {
        var cut = label.IndexOf("##", StringComparison.Ordinal);
        var text = cut >= 0 ? label[..cut] : label;
        var id = cut >= 0 ? label[cut..] : "##" + label;
        var w = size.X > 0 ? size.X : ButtonTextWidth(text) + 30;
        var h = size.Y > 0 ? size.Y : 26f;
        return Button(id, text, new Vector2(w, h), color, enabled, tooltip);
    }

    /// <summary>
    /// Matte pill button drawn at the cursor (or at pos). Colours: rose, blue, sage, honey, mauve, cream.
    /// Disabled buttons still show their tooltip so you can see why.
    /// </summary>
    public static bool Button(string id, string label, Vector2 size, string color = "rose", bool enabled = true, string? tooltip = null, Vector2? pos = null)
    {
        if (pos.HasValue) ImGui.SetCursorScreenPos(pos.Value);
        var p = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        var dl = ImGui.GetWindowDrawList();

        // Soft bubbles (0.9.99.41): a tint with a light top, a faint edge and a small lip under it; words in normal case
        var bh = size.Y;
        var top = p.Y + (size.Y - bh) / 2 + (enabled && held ? 1f : 0f);
        var min = new Vector2(p.X, top);
        var max = new Vector2(p.X + size.X, top + bh);
        Vector4 fill, ink;
        if (!enabled) (fill, ink) = (new Vector4(0.95f, 0.93f, 0.90f, 1f), Theme.Alpha(Theme.InkSoft, 0.8f));
        else (fill, ink) = color switch
        {
            "rose" => (new Vector4(0.93f, 0.72f, 0.77f, 1f), new Vector4(0.48f, 0.21f, 0.27f, 1f)),
            "sage" => (new Vector4(0.78f, 0.88f, 0.79f, 1f), new Vector4(0.25f, 0.42f, 0.28f, 1f)),
            "blue" => (new Vector4(0.78f, 0.86f, 0.94f, 1f), new Vector4(0.25f, 0.37f, 0.53f, 1f)),
            "honey" => (new Vector4(0.96f, 0.86f, 0.58f, 1f), new Vector4(0.48f, 0.35f, 0.10f, 1f)),
            "mauve" => (new Vector4(0.86f, 0.81f, 0.91f, 1f), new Vector4(0.38f, 0.29f, 0.45f, 1f)),
            _ => (new Vector4(0.97f, 0.94f, 0.90f, 1f), new Vector4(0.54f, 0.35f, 0.39f, 1f)),
        };
        if (enabled && hovered) fill = Theme.Lighten(fill, 0.2f);
        var rr = (max.Y - min.Y) / 2;
        if (enabled && !held) dl.AddRectFilled(min + new Vector2(0, 2f), max + new Vector2(0, 2f), U(Theme.RoseDeep, 0.16f), rr);
        dl.AddRectFilled(min, max, U(fill), rr);
        // The light top half (the "gradient")
        if (enabled) dl.AddRectFilled(min + new Vector2(1, 1), new Vector2(max.X - 1, min.Y + (max.Y - min.Y) * 0.5f), U(Theme.Lighten(fill, 0.45f)), rr, ImDrawFlags.RoundCornersTop);
        dl.AddRect(min, max, U(Theme.Ink, enabled ? 0.10f : 0.08f), rr, ImDrawFlags.None, 1f);
        // Normal-case words in Axis; a label too wide for its button falls back to the narrow capitals
        var label2 = label;
        var font = Fonts?.Button;
        if (ButtonTextWidth(label) > size.X - 14)
        {
            font = Fonts?.Cap;
            label2 = label.ToUpperInvariant();
        }

        Text(dl, font, label2, (min + max) / 2 + new Vector2(0, 0.5f), ink, 0.5f, 0.5f);

        if (tooltip != null && hovered) ImGui.SetTooltip(Units.Text(tooltip));
        return clicked && enabled;
    }
}
