using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Glar;

/// <summary>A decoded image: premultiplied BGRA pixels, turned into a GPU bitmap on first use.</summary>
internal sealed class IconImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }
    internal ID2D1Bitmap? Bitmap;
    internal int Generation;

    public IconImage(int width, int height, byte[] premultipliedBgra)
    {
        Width = width;
        Height = height;
        Pixels = premultipliedBgra;
        Glow = ColourOf(premultipliedBgra);
    }

    /// <summary>The icon's colour as it would tint glass: an average that favours vivid pixels.</summary>
    public System.Numerics.Vector3 Glow { get; }

    private static System.Numerics.Vector3 ColourOf(byte[] px)
    {
        double r = 0, g = 0, b = 0, w = 0;
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            int a = px[i + 3];
            if (a < 40) continue;
            double bb = px[i] / (double)a, gg = px[i + 1] / (double)a, rr = px[i + 2] / (double)a;
            double max = Math.Max(rr, Math.Max(gg, bb)), min = Math.Min(rr, Math.Min(gg, bb));
            double weight = (0.15 + (max - min) * 2) * (a / 255.0);
            r += rr * weight; g += gg * weight; b += bb * weight; w += weight;
        }
        if (w <= 0) return new(1, 1, 1);
        var c = new System.Numerics.Vector3((float)(r / w), (float)(g / w), (float)(b / w));
        // Lift it to full brightness: glass glows with the hue, not with the darkness.
        float m = Math.Max(c.X, Math.Max(c.Y, c.Z));
        return m > 0.01f ? c / m : new(1, 1, 1);
    }
}

internal enum HAlign { Left, Center, Right }

/// <summary>
/// Drawing helpers on top of Direct2D and DirectWrite. Views draw in DIPs; the
/// engine sets the transform for the DPI. Text uses Segoe UI Variable (or Segoe
/// UI), and icons come from Segoe Fluent Icons (or MDL2 Assets on Windows 10).
/// </summary>
internal sealed class DrawContext : IDisposable
{
    private readonly ID2D1DeviceContext _ctx;
    private readonly IDWriteFactory _dwrite;
    private readonly ID2D1SolidColorBrush _brush;
    private readonly Dictionary<(float, FontWeight, bool, HAlign, bool), (IDWriteTextFormat Format, IDWriteInlineObject Trim)> _formats = new();
    private readonly string _textFamily, _smallFamily, _displayFamily;
    private readonly string _iconFamily;
    private int _generation = 1;
    private readonly List<IconImage> _liveIcons = new();

    public ID2D1DeviceContext Context => _ctx;
    public float Scale { get; set; } = 1;
    /// <summary>Content colour: 0 = white ink (for dark backdrops), 1 = dark ink (for bright ones).</summary>
    public float Ink { get; set; }

    public DrawContext(ID2D1DeviceContext ctx, IDWriteFactory dwrite)
    {
        _ctx = ctx;
        _dwrite = dwrite;
        _brush = ctx.CreateSolidColorBrush(new Color4(1, 1, 1, 1));
        // Segoe UI Variable comes in optical sizes: Small is sturdier at caption sizes,
        // Display is tighter and crisper for headings.
        _textFamily = FirstInstalled("Segoe UI Variable Text", "Segoe UI");
        _smallFamily = FirstInstalled("Segoe UI Variable Small", _textFamily);
        _displayFamily = FirstInstalled("Segoe UI Variable Display", _textFamily);
        _iconFamily = FirstInstalled("Segoe Fluent Icons", "Segoe MDL2 Assets");
    }

    private string FirstInstalled(params string[] families)
    {
        try
        {
            using var collection = _dwrite.GetSystemFontCollection(false);
            foreach (var f in families)
            {
                if (collection.FindFamilyName(f, out _))
                {
                    return f;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Font lookup failed: {ex.Message}");
        }
        return families[^1];
    }

    // ------------------------------------------------------------------ colours

    /// <summary>The content colour for the current backdrop, at the given opacity.</summary>
    public Color4 InkColor(float alpha)
    {
        float v = 1f - Ink * 0.9f;
        return new Color4(v, v, v, alpha);
    }

    public static Color4 Rgba(float r, float g, float b, float a) => new(r, g, b, a);

    private ID2D1SolidColorBrush Brush(Color4 c)
    {
        _brush.Color = c;
        return _brush;
    }

    // ------------------------------------------------------------------ shapes

    public void FillRound(RectF r, float radius, Color4 c)
    {
        if (Collecting) return;
        _ctx.FillRoundedRectangle(new RoundedRectangle(r.Raw, radius, radius), Brush(c));
    }

    public void StrokeRound(RectF r, float radius, Color4 c, float width = 1f)
    {
        if (Collecting) return;
        _ctx.DrawRoundedRectangle(new RoundedRectangle(r.Raw, radius, radius), Brush(c), width);
    }

    public void FillRect(RectF r, Color4 c)
    {
        if (Collecting) return;
        _ctx.FillRectangle(r.Raw, Brush(c));
    }

    public void FillCircle(Vector2 center, float radius, Color4 c)
    {
        if (Collecting) return;
        _ctx.FillEllipse(new Ellipse(center, radius, radius), Brush(c));
    }

    public void StrokeCircle(Vector2 center, float radius, Color4 c, float width)
    {
        if (Collecting) return;
        _ctx.DrawEllipse(new Ellipse(center, radius, radius), Brush(c), width);
    }

    public void Line(Vector2 a, Vector2 b, Color4 c, float width = 1f)
    {
        if (Collecting) return;
        _ctx.DrawLine(a, b, Brush(c), width);
    }

    /// <summary>A vertical gradient brush over the rectangle: stops are (position 0…1, colour).</summary>
    private ID2D1LinearGradientBrush Vertical(RectF r, params (float Pos, Color4 Color)[] stops)
    {
        var gs = new GradientStop[stops.Length];
        for (int i = 0; i < stops.Length; i++) gs[i] = new GradientStop { Position = stops[i].Pos, Color = stops[i].Color };
        using var collection = _ctx.CreateGradientStopCollection(gs);
        return _ctx.CreateLinearGradientBrush(
            new LinearGradientBrushProperties { StartPoint = new Vector2(r.X, r.Y), EndPoint = new Vector2(r.X, r.Bottom) }, collection);
    }

    /// <summary>A rounded rectangle filled top to bottom.</summary>
    public void FillRoundGradient(RectF r, float radius, params (float Pos, Color4 Color)[] stops)
    {
        if (Collecting) return;
        using var b = Vertical(r, stops);
        _ctx.FillRoundedRectangle(new RoundedRectangle(r.Raw, radius, radius), b);
    }

    /// <summary>A rounded outline whose colour runs top to bottom (a lit rim).</summary>
    public void StrokeRoundGradient(RectF r, float radius, float width, params (float Pos, Color4 Color)[] stops)
    {
        if (Collecting) return;
        using var b = Vertical(r, stops);
        _ctx.DrawRoundedRectangle(new RoundedRectangle(r.Raw, radius, radius), b, width);
    }

    /// <summary>A soft halo around a rounded rectangle, made of a few widening layers.</summary>
    public void Glow(RectF r, float radius, Color4 c, float spread = 10, int layers = 6, float dy = 0)
    {
        if (Collecting) return;
        for (int i = layers; i >= 1; i--)
        {
            float k = i / (float)layers;
            float grow = spread * k;
            var g = new RectF(r.X - grow, r.Y - grow + dy, r.W + 2 * grow, r.H + 2 * grow);
            _ctx.FillRoundedRectangle(new RoundedRectangle(g.Raw, radius + grow, radius + grow),
                Brush(new Color4(c.R, c.G, c.B, c.A * (1 - k) * (1 - k) / layers * 2.2f)));
        }
    }

    public void PushClip(RectF r)
    {
        _clips.Push(r);
        if (!Collecting) _ctx.PushAxisAlignedClip(r.Raw, AntialiasMode.PerPrimitive);
    }

    public void PopClip()
    {
        if (_clips.Count > 0) _clips.Pop();
        if (!Collecting) _ctx.PopAxisAlignedClip();
    }

    // ------------------------------------------------------------------ glass shapes
    // Controls don't paint their surface: they raise (or press in) the glass itself, and
    // the glass shader bends light through them. The view draws once with Collecting on
    // to say where those shapes are, then again for real on top of the glass.

    public readonly record struct BumpShape(RectF Rect, float Radius, float Lift, Color4 Tint, float TintAmount);

    private readonly Stack<RectF> _clips = new();
    public bool Collecting { get; private set; }
    public List<BumpShape> Bumps { get; } = new();

    public void BeginCollect()
    {
        Collecting = true;
        Bumps.Clear();
        _clips.Clear();
    }

    public void EndCollect()
    {
        Collecting = false;
        _clips.Clear();
    }

    /// <summary>
    /// Raises the glass in this shape (lift above 0), or presses a well into it (below 0).
    /// A tint colours the glass there, like a piece of coloured glass fused in.
    /// </summary>
    public void Bump(RectF r, float radius, float lift, Color4 tint = default, float tintAmount = 0)
    {
        if (!Collecting || r.W < 2 || r.H < 2 || MathF.Abs(lift) < 0.01f && tintAmount < 0.01f) return;
        if (_clips.Count > 0)
        {
            var c = _clips.Peek();
            if (r.Right <= c.X || r.X >= c.Right || r.Bottom <= c.Y || r.Y >= c.Bottom) return;
            // The shader has no clip, so a control sliding out of view (a scrolled list, a panel
            // still growing) sinks back into the glass as it goes, instead of spilling over.
            float seen = MathF.Max(0, MathF.Min(r.Bottom, c.Bottom) - MathF.Max(r.Y, c.Y)) / r.H;
            if (seen < 0.999f)
            {
                float k = Math.Clamp((seen - 0.5f) * 2, 0, 1);
                lift *= k;
                tintAmount *= k;
                if (k < 0.01f) return;
            }
        }
        Bumps.Add(new BumpShape(r, Math.Min(radius, Math.Min(r.W, r.H) / 2), lift, tint, tintAmount));
    }

    // ------------------------------------------------------------------ text

    private (IDWriteTextFormat Format, IDWriteInlineObject Trim) Format(float size, FontWeight weight, bool icon, HAlign align, bool wrap)
    {
        var key = (size, weight, icon, align, wrap);
        if (_formats.TryGetValue(key, out var f))
        {
            return f;
        }
        string family = icon ? _iconFamily : size < 12.5f ? _smallFamily : size >= 19f ? _displayFamily : _textFamily;
        var format = _dwrite.CreateTextFormat(family, (IDWriteFontCollection?)null!, weight, FontStyle.Normal, FontStretch.Normal, size, L.Culture.Name);
        if (!icon) SetWeightAxis(format, weight);
        format.TextAlignment = align switch
        {
            HAlign.Center => TextAlignment.Center,
            HAlign.Right => TextAlignment.Trailing,
            _ => TextAlignment.Leading,
        };
        format.ParagraphAlignment = ParagraphAlignment.Center;
        format.WordWrapping = wrap ? WordWrapping.Wrap : WordWrapping.NoWrap;
        var trim = _dwrite.CreateEllipsisTrimmingSign(format);
        format.SetTrimming(new Trimming { Granularity = TrimmingGranularity.Character }, trim);
        f = (format, trim);
        _formats[key] = f;
        return f;
    }

    /// <summary>
    /// Text on glass looks thin at the standard weights, so each weight is drawn a touch
    /// heavier through the variable font's weight axis (Regular 400 becomes 460, and so on).
    /// </summary>
    private static void SetWeightAxis(IDWriteTextFormat format, FontWeight weight)
    {
        float w = weight switch
        {
            FontWeight.Normal => 460,
            FontWeight.SemiLight => 400,
            FontWeight.Medium => 540,
            FontWeight.SemiBold => 630,
            FontWeight.Bold => 720,
            _ => (float)weight,
        };
        try
        {
            using var f3 = format.QueryInterfaceOrNull<IDWriteTextFormat3>();
            f3?.SetFontAxisValues([new FontAxisValue { AxisTag = FontAxisTag.Weight, Value = w }], 1);
        }
        catch
        {
            // Older Windows: the plain weight is used.
        }
    }

    public void Text(string text, RectF r, float size, Color4 c, HAlign align = HAlign.Left,
        FontWeight weight = FontWeight.Normal, bool wrap = false)
    {
        if (Collecting) return;
        if (string.IsNullOrEmpty(text)) return;
        var (format, _) = Format(size, weight, false, align, wrap);
        // A soft contact shadow lifts light text off the glass (and a faint light edge sets
        // dark text into it), which keeps it crisp over busy backgrounds.
        float luma = 0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B;
        var shade = luma > 0.5f ? new Color4(0, 0, 0, 0.30f * c.A) : new Color4(1, 1, 1, 0.22f * c.A);
        float off = luma > 0.5f ? 0.9f : 0.7f;
        _ctx.DrawText(text, format, new RectF(r.X, r.Y + off, r.W, r.H).Raw, Brush(shade), DrawTextOptions.Clip);
        _ctx.DrawText(text, format, r.Raw, Brush(c), DrawTextOptions.Clip);
    }

    public float MeasureText(string text, float size, FontWeight weight = FontWeight.Normal)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var (format, _) = Format(size, weight, false, HAlign.Left, false);
        using var layout = _dwrite.CreateTextLayout(text, format, 10000, 1000);
        return layout.Metrics.WidthIncludingTrailingWhitespace;
    }

    /// <summary>Draws a symbol from the icon font, centred in the rectangle.</summary>
    public void Glyph(string glyph, RectF r, float size, Color4 c)
    {
        if (Collecting) return;
        var (format, _) = Format(size, FontWeight.Normal, true, HAlign.Center, false);
        _ctx.DrawText(glyph, format, r.Raw, Brush(c), DrawTextOptions.None);
    }

    // ------------------------------------------------------------------ images

    /// <summary>An image cut to a rounded rectangle (album art, thumbnails).</summary>
    public void ImageRound(IconImage? icon, RectF r, float radius, float opacity = 1f)
    {
        if (Collecting) return;
        if (icon is null || r.W <= 0 || r.H <= 0) return;
        var bmp = EnsureBitmap(icon);
        using var brush = _ctx.CreateBitmapBrush(bmp, new BitmapBrushProperties1
        {
            ExtendModeX = ExtendMode.Clamp,
            ExtendModeY = ExtendMode.Clamp,
            InterpolationMode = InterpolationMode.Linear,
        });
        brush.Transform = System.Numerics.Matrix3x2.CreateScale(r.W / icon.Width, r.H / icon.Height) * System.Numerics.Matrix3x2.CreateTranslation(r.X, r.Y);
        brush.Opacity = opacity;
        _ctx.FillRoundedRectangle(new RoundedRectangle(r.Raw, radius, radius), brush);
    }

    private ID2D1Bitmap EnsureBitmap(IconImage icon)
    {
        Image(icon, default, 0, drawNothing: true);
        return icon.Bitmap!;
    }

    public void Image(IconImage? icon, RectF r, float opacity = 1f, bool drawNothing = false)
    {
        if (icon is null) return;
        if (icon.Bitmap is null || icon.Generation != _generation)
        {
            icon.Bitmap?.Dispose();
            var handle = GCHandle.Alloc(icon.Pixels, GCHandleType.Pinned);
            try
            {
                icon.Bitmap = _ctx.CreateBitmap(new SizeI(icon.Width, icon.Height), handle.AddrOfPinnedObject(),
                    (uint)(icon.Width * 4), new BitmapProperties(new PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
                icon.Generation = _generation;
                _liveIcons.Add(icon);
            }
            finally
            {
                handle.Free();
            }
        }
        if (drawNothing || Collecting) return;
        _ctx.DrawBitmap(icon.Bitmap, r.Raw, opacity, BitmapInterpolationMode.Linear, null);
    }

    /// <summary>
    /// The image tipped forward around its bottom edge, in real perspective, like the lid
    /// of a folder opening toward you. angle in radians (negative tips it back).
    /// </summary>
    public void ImageTilted(IconImage? icon, RectF r, float angle, float opacity = 1f)
    {
        if (Collecting) return;
        if (icon is null || r.W <= 0 || r.H <= 0) return;
        var bmp = EnsureBitmap(icon);
        var pivot = new System.Numerics.Vector3(r.CenterX, r.Bottom, 0);
        float d = r.H * 4f; // viewing distance: smaller is more dramatic
        var perspective = System.Numerics.Matrix4x4.Identity;
        perspective.M34 = -1f / d;
        var m = System.Numerics.Matrix4x4.CreateTranslation(-pivot)
            * System.Numerics.Matrix4x4.CreateRotationX(-angle)
            * perspective
            * System.Numerics.Matrix4x4.CreateTranslation(pivot);
        _ctx.DrawBitmap(bmp, r.Raw, opacity, InterpolationMode.Linear, null, m);
    }

    public void Dispose()
    {
        foreach (var icon in _liveIcons)
        {
            icon.Bitmap?.Dispose();
            icon.Bitmap = null;
        }
        _liveIcons.Clear();
        _generation++;
        foreach (var f in _formats.Values)
        {
            f.Trim.Dispose();
            f.Format.Dispose();
        }
        _formats.Clear();
        _brush.Dispose();
    }
}

/// <summary>Symbols from Segoe Fluent Icons / Segoe MDL2 Assets.</summary>
internal static class Glyphs
{
    public const string ChevronUp = "\uE70E";
    public const string ChevronLeft = "\uE76B";
    public const string ChevronRight = "\uE76C";
    public const string Search = "\uE721";
    public const string Power = "\uE7E8";
    public const string Settings = "\uE713";
    public const string Lock = "\uE72E";
    public const string Sleep = "\uE708";
    public const string Restart = "\uE72C";
    public const string SignOut = "\uE748";
    public const string Pin = "\uE718";
    public const string Unpin = "\uE77A";
    public const string Close = "\uE711";
    public const string Calendar = "\uE787";
    public const string Camera = "\uE722";
    public const string TaskManager = "\uE9D9";
    public const string Wifi = "\uE701";
    public const string Ethernet = "\uE839";
    public const string Globe = "\uE774";
    public const string Mute = "\uE74F";
    public const string Volume0 = "\uE992";
    public const string Volume1 = "\uE993";
    public const string Volume2 = "\uE994";
    public const string Volume3 = "\uE995";
    public const string Previous = "\uE892";
    public const string Next = "\uE893";
    public const string Play = "\uE768";
    public const string Pause = "\uE769";
    public const string Music = "\uE8D6";
    public const string NewWindow = "\uE78B";
    public const string Shield = "\uEA18";
    public const string Folder = "\uE838";
    public const string Exit = "\uE7E8";
    public const string Open = "\uE8A7";
    public const string More = "\uE712";
    public const string Document = "\uE8A5";
    public const string User = "\uE77B";
    public const string Apps = "\uE71D";
    public const string Monitor = "\uE7F4";
    public const string Color = "\uE790";
    public const string Genie = "\uE73F";
    public const string Extras = "\uEA86";
    public const string Modes = "\uE71D";
    public const string Clipboard = "\uE77F";
    public const string Timer = "\uE916";
    public const string Lyrics = "\uE8BD";
    public const string PopOut = "\uE8A7";
    public const string Trash = "\uE74D";
    public const string Edit = "\uE70F";
    public const string Add = "\uE710";
    public const string Bell = "\uEA8F";
    public const string Switcher = "\uE7C4";

    public static string Battery(int percent, bool charging)
    {
        int step = Math.Clamp((int)Math.Round(percent / 10.0), 0, 10);
        if (charging)
        {
            return step >= 10 ? "\uEA93" : ((char)(0xE85A + step)).ToString();
        }
        return step >= 10 ? "\uE83F" : ((char)(0xE850 + step)).ToString();
    }
}
