using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Foundation;
using Windows.UI;

namespace PdfX.Viewer;

/// <summary>
/// Draws appearance-independent tile bitmaps through the colour transform of the current
/// <see cref="PageAppearance"/>. Effect graphs are built once and only their source is swapped per draw.
/// </summary>
internal sealed partial class AppearancePainter : IDisposable
{
    public static readonly Color SepiaPaper = Color.FromArgb(255, 0xF6, 0xEE, 0xDB);
    public static readonly Color SepiaInk = Color.FromArgb(255, 0x3B, 0x34, 0x26);
    public static readonly Color NightPaper = Color.FromArgb(255, 0x1E, 0x1F, 0x22);
    public static readonly Color NightInk = Color.FromArgb(255, 0xE3, 0xE4, 0xE6);

    private ColorMatrixEffect? _sepia;
    private ColorMatrixEffect? _invert;
    private ColorMatrixEffect? _nightMap;

    public PageAppearance Appearance { get; set; }

    public Color Paper => PaperOf(Appearance);

    public static Color PaperOf(PageAppearance appearance) => appearance switch
    {
        PageAppearance.Sepia => SepiaPaper,
        PageAppearance.Night => NightPaper,
        _ => Color.FromArgb(255, 255, 255, 255),
    };

    public void Draw(CanvasDrawingSession ds, CanvasBitmap bitmap, Rect dest, Rect source, CanvasImageInterpolation interpolation)
    {
        switch (Appearance)
        {
            case PageAppearance.Sepia:
            {
                var fx = _sepia ??= CreateSepia();
                fx.Source = bitmap;
                ds.DrawImage(fx, dest, source, 1f, interpolation);
                fx.Source = null;
                break;
            }
            case PageAppearance.Night:
            {
                if (_invert == null || _nightMap == null) CreateNight();
                _invert!.Source = bitmap;
                ds.DrawImage(_nightMap!, dest, source, 1f, interpolation);
                _invert.Source = null;
                break;
            }
            default:
                ds.DrawImage(bitmap, dest, source, 1f, interpolation);
                break;
        }
    }

    private const float wr = 0.2126f, wg = 0.7152f, wb = 0.0722f; // luminance

    /// <summary>The same as <see cref="Draw"/> for a picture in memory (BGRA), such as a thumbnail.</summary>
    public static void Tint(Span<byte> pixels, PageAppearance appearance)
    {
        if (appearance == PageAppearance.Original) return;
        bool night = appearance == PageAppearance.Night;
        var (paper, ink) = night ? (NightInk, NightPaper) : (SepiaPaper, SepiaInk); // what 1 and 0 become
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            float b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
            float lift = night ? 255 - 2 * (wr * r + wg * g + wb * b) : 0;
            pixels[i] = Map(b + lift, ink.B, paper.B);
            pixels[i + 1] = Map(g + lift, ink.G, paper.G);
            pixels[i + 2] = Map(r + lift, ink.R, paper.R);
        }

        static byte Map(float value, byte from, byte to) => (byte)(from + (to - from) * Math.Clamp(value, 0, 255) / 255 + 0.5f);
    }

    /// <summary>white → paper, black → ink, per channel (a multiply-like warm tint).</summary>
    private static ColorMatrixEffect CreateSepia()
    {
        float r0 = SepiaInk.R / 255f, g0 = SepiaInk.G / 255f, b0 = SepiaInk.B / 255f;
        float r1 = SepiaPaper.R / 255f, g1 = SepiaPaper.G / 255f, b1 = SepiaPaper.B / 255f;
        return new ColorMatrixEffect
        {
            ClampOutput = true,
            ColorMatrix = new Matrix5x4
            {
                M11 = r1 - r0, M22 = g1 - g0, M33 = b1 - b0, M44 = 1,
                M51 = r0, M52 = g0, M53 = b0,
            },
        };
    }

    /// <summary>
    /// Smart invert: u = c + (1 − 2Y)·[1,1,1] with Y = w·c, i.e. in Win2D's
    /// row-vector form M[i,j] = δij − 2·w[i] (row = input channel), offset 1. Luminance becomes 1 − Y
    /// while channel differences (hue) are preserved. The clamped result is then mapped linearly so that
    /// neutral 0 → paper and 1 → ink.
    /// </summary>
    private void CreateNight()
    {
        _invert = new ColorMatrixEffect
        {
            ClampOutput = true,
            ColorMatrix = new Matrix5x4
            {
                M11 = 1 - 2 * wr, M12 = -2 * wr, M13 = -2 * wr,
                M21 = -2 * wg, M22 = 1 - 2 * wg, M23 = -2 * wg,
                M31 = -2 * wb, M32 = -2 * wb, M33 = 1 - 2 * wb,
                M44 = 1,
                M51 = 1, M52 = 1, M53 = 1,
            },
        };
        float pr = NightPaper.R / 255f, pg = NightPaper.G / 255f, pb = NightPaper.B / 255f;
        float ir = NightInk.R / 255f, ig = NightInk.G / 255f, ib = NightInk.B / 255f;
        _nightMap = new ColorMatrixEffect
        {
            Source = _invert,
            ClampOutput = true,
            ColorMatrix = new Matrix5x4
            {
                M11 = ir - pr, M22 = ig - pg, M33 = ib - pb, M44 = 1,
                M51 = pr, M52 = pg, M53 = pb,
            },
        };
    }

    /// <summary>Drops device-bound effect realisations (device lost).</summary>
    public void Reset()
    {
        _sepia?.Dispose(); _sepia = null;
        _nightMap?.Dispose(); _nightMap = null;
        _invert?.Dispose(); _invert = null;
    }

    public void Dispose() => Reset();
}
