using System.Runtime.CompilerServices;

namespace QuickClip.Mpv;

/// <summary>
/// A decoded luma plane (or RGB-derived luma). 8-bit, or 9-16-bit little-endian in a 16-bit container; or a
/// borrowed view of packed 8-bit RGB (bgr0/rgb0, full range) in native memory that is valid only while the
/// owner's callback runs (see <c>MpvPlayer.WithVideoFrame</c>): luma is computed per sample, nothing is copied.
/// </summary>
internal sealed class AutoCropFrame
{
    internal AutoCropFrame(byte[] data, int width, int height, int stride, int bytesPerSample = 1,
        int bitDepth = 8, bool fullRange = true)
    {
        if (width <= 0 || height <= 0 || bytesPerSample is not (1 or 2) || bitDepth < 8 || bitDepth > 8 * bytesPerSample ||
            stride < width * bytesPerSample || data.LongLength < (long)stride * (height - 1) + (long)width * bytesPerSample)
            throw new ArgumentException("Invalid luma plane.");
        Data = data; Width = width; Height = height; Stride = stride;
        BytesPerSample = bytesPerSample; Shift = bitDepth - 8; Black = fullRange ? 0 : 16;
    }

    /// <summary>Borrowed packed 4-byte RGB (first byte blue when <paramref name="bgr"/>), full range, 8-bit.</summary>
    internal AutoCropFrame(IntPtr rgb, long size, int width, int height, int stride, bool bgr)
    {
        if (rgb == IntPtr.Zero || width <= 0 || height <= 0 || stride < width * 4 || size < (long)stride * (height - 1) + width * 4L)
            throw new ArgumentException("Invalid RGB frame.");
        Data = []; Native = rgb; Width = width; Height = height; Stride = stride; BytesPerSample = 4; Bgr = bgr;
    }

    internal byte[] Data { get; }
    private IntPtr Native { get; }
    private bool Bgr { get; }
    internal int Width { get; }
    internal int Height { get; }
    internal int Stride { get; }
    internal int BytesPerSample { get; }
    private int Shift { get; }
    private int Black { get; }

    /// <summary>Level above video black on a 0-255 scale (limited range 16 and full range 0 both map to 0).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int Level(int x, int y)
    {
        int o = y * Stride + x * BytesPerSample;
        if (BytesPerSample == 4)
        {
            // BT.709 weights on display-referred RGB, as rendered by mpv.
            int px = System.Runtime.InteropServices.Marshal.ReadInt32(Native, o), c0 = px & 255, g = (px >> 8) & 255, c2 = (px >> 16) & 255;
            return (54 * (Bgr ? c2 : c0) + 183 * g + 19 * (Bgr ? c0 : c2)) >> 8;
        }
        int raw = BytesPerSample == 1 ? Data[o] : Data[o] | (Data[o + 1] << 8);
        int v = (raw >> Shift) - Black;
        return v < 0 ? 0 : v;
    }
}

internal enum AutoCropKind
{
    /// <summary>No usable evidence (fade, all-black, unreadable): callers hold prior state.</summary>
    Blank,
    /// <summary>Edges are full of picture: nothing to remove.</summary>
    NoBars,
    /// <summary>Verified baked-in bars; <see cref="AutoCropObservation.Active"/> is the picture rectangle.</summary>
    Bars,
    /// <summary>Bar-like edges without a clear picture boundary or an unpaired edge: preserve picture.</summary>
    Ambiguous,
}

/// <param name="Active">Picture rectangle for <see cref="AutoCropKind.Bars"/>; the full frame otherwise.</param>
/// <param name="Revealed">The previously applied rectangle hides real picture (dense non-bar lines outside it).</param>
internal readonly record struct AutoCropObservation(AutoCropKind Kind, AutoCropRect Active, bool Revealed);

/// <summary>
/// Per-frame baked-in bar evidence. Independent implementation: a bar line must be uniformly near black
/// (mean, spread and outlier share), the bar must end at a clear picture boundary (content-positive step),
/// letter/pillar bars must be paired, and dark but textured picture never qualifies. Everything uncertain
/// resolves to the uncropped frame. Thresholds are 8-bit levels above video black, so range and bit depth
/// are normalised by <see cref="AutoCropFrame"/>.
/// <para>
/// Overlays baked into a matte (HUD, chat/voice overlay, notification, logo, burned-in subtitle) are only
/// pixels: they cannot be identified semantically. A line is treated as "matte with overlay" when its
/// non-overlay part is itself a bar line and the rest is a compact minority. Such lines are bridged only by a
/// second walk that is accepted when the strict walk failed and the bars are then symmetric, end at a clear
/// boundary and enclose real picture. With <c>preserveOverlays</c> the crop keeps every such line visible.
/// </para>
/// </summary>
internal static class AutoCropDetector
{
    internal const int BarMeanMax = 14;      // line mean above black (raised/crushed mattes are common; uniformity is what matters)
    internal const int BarSpreadMax = 5;     // line standard deviation (compression noise, not texture)
    internal const int BarPixelMax = 22;     // a bar pixel
    internal const double BarOutlier = .012; // share of non-bar pixels tolerated on a bar line
    internal const int ContentLevel = 24;    // clearly picture, well above bar noise
    internal const int BoundaryStep = 10;    // picture must step this far above the bar
    internal const double BoundaryShare = .35;
    internal const double MaxBarShare = .45;
    internal const double MinBarShare = .02;
    internal const double PairRatio = .5;
    internal const double OverlayShare = .4;   // most of an overlay line is still matte
    internal const double OverlaySpan = .75;   // and its overlay pixels sit inside a compact stretch of the line
    internal const double SymmetryShare = .015; // bars bridged across an overlay must mirror the opposite bar
    internal const double MatteDrift = 6;      // a bar keeps one level: lines drifting further are picture, however dark
    internal const double MatteNoise = 2;      // nor much noisier than where the bar started,
    internal const double RingingSpread = 4;   // except codec ringing in the block row next to the picture (measured: mean ~4, spread ~3.6)
    internal const double FlatSpread = 2.5;    // a bar may start from its own edge line only when that line is this flat

    private readonly record struct Line(int Samples, int Outliers, double Mean, double Spread, int Bright,
        double MatteMean, double MatteSpread, int InkSpan)
    {
        internal bool IsBar => Samples > 0 && Mean <= BarMeanMax && Spread <= BarSpreadMax &&
                               Outliers <= Math.Max(1, (int)(Samples * BarOutlier));
        /// <summary>Matte plus a localized overlay: the matte part alone is a bar line, the overlay a compact minority.</summary>
        internal bool IsOverlay => Samples > 0 && !IsBar && Outliers > 0 && Outliers <= Samples * OverlayShare &&
                                   MatteMean <= BarMeanMax && MatteSpread <= BarSpreadMax && InkSpan <= Samples * OverlaySpan;
        // Broad picture: a lit majority, or a dim but broad uniform area. Sparse bright ink (subtitle, HUD, logo) has high spread and low coverage.
        internal bool IsDense => Samples > 0 && !IsBar && (Bright >= Samples * .3 || (Mean > 18 && Spread < 20));
    }

    internal static (int W, int H) AnalysisSize(int width, int height)
    {
        double scale = Math.Min(1, 640d / Math.Max(width, height));
        return (Math.Max(64, (int)(width * scale) & ~1), Math.Max(64, (int)(height * scale) & ~1));
    }

    internal static AutoCropRect ToSource(AutoCropRect rect, int w, int h, int width, int height)
    {
        // Round each removed margin down to even source pixels to keep the picture inside the crop.
        static int Margin(int sampled, int size, int original) => (int)((long)sampled * original / size) & ~1;
        int x = Margin(rect.X, w, width), y = Margin(rect.Y, h, height);
        return new(x, y, width - x - Margin(w - rect.Right, w, width), height - y - Margin(h - rect.Bottom, h, height));
    }

    internal static AutoCropObservation AnalyzePreview(AutoCropFrame frame, bool preserve)
    {
        var (w, h) = AnalysisSize(frame.Width, frame.Height);
        if (w == frame.Width && h == frame.Height) return Analyze(frame, preserveOverlays: preserve);
        var pixels = System.Buffers.ArrayPool<byte>.Shared.Rent(w * h);
        try
        {
            for (int y = 0; y < h; y++)
            {
                int row = (2 * y + 1) * frame.Height / (2 * h);
                for (int x = 0; x < w; x++)
                    pixels[y * w + x] = (byte)frame.Level((2 * x + 1) * frame.Width / (2 * w), row);
            }
            var result = Analyze(new AutoCropFrame(pixels, w, h, w), preserveOverlays: preserve);
            return result.Kind == AutoCropKind.Bars
                ? result with { Active = ToSource(result.Active, w, h, frame.Width, frame.Height) } : result;
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(pixels); }
    }

    private readonly record struct Edges(int Top, int Bottom, int Left, int Right);

    /// <param name="Bars">Bar thickness per side.</param>
    /// <param name="Clean">Lines safe to remove when keeping overlays (zero on a side with overlay pixels, otherwise Bars).</param>
    /// <param name="Overlay">Strict walk: stopped at an overlay line. Tolerant walk: bridged at least one.</param>
    private readonly record struct Walk(Edges Bars, Edges Clean, bool Overlay);

    /// <param name="preserveOverlays">Keep overlay pixels in the matte visible: the crop retains them (or gains nothing).</param>
    internal static AutoCropObservation Analyze(AutoCropFrame f, AutoCropRect? applied = null, bool preserveOverlays = false)
    {
        var full = new AutoCropRect(0, 0, f.Width, f.Height);
        if (f.Width < 64 || f.Height < 64) return new(AutoCropKind.Blank, full, false);
        if (IsBlank(f)) return new(AutoCropKind.Blank, full, false);

        var strict = WalkBars(f, false);
        // Only when an overlay stopped the strict walk: bridge it and verify the result on this frame alone.
        AutoCropObservation? bridged = null;
        if (strict.Overlay && WalkBars(f, true) is { Overlay: true } t &&
            Verify(f, t.Bars, t.Bars, true, preserveOverlays ? t.Clean : null) is { Kind: AutoCropKind.Bars } v)
            bridged = v;

        bool revealed = false;
        if (applied is { } a && !a.Equals(full))
            revealed = preserveOverlays
                ? Hides(f, a, any: true)   // any non-matte line outside the crop, overlay or picture
                // Default: dense picture outside the crop reveals, unless this frame verifies the matte (with its overlay) reaches the crop.
                : Hides(f, a, any: false) && !(bridged is { } b && new AutoCropRect(a.X - 2, a.Y - 2, a.W + 4, a.H + 4).Contains(b.Active));

        // Overlay in a bar (burned-in subtitle, HUD, logo) breaks the consecutive-line walk early. With no real
        // picture in the applied bands, the applied bar is still the bar: keep it rather than half-reveal it.
        var seen = strict.Bars;
        var bars = seen;
        if (applied is { } held && !revealed)
            bars = new(Math.Max(seen.Top, held.Y), Math.Max(seen.Bottom, f.Height - held.Bottom),
                Math.Max(seen.Left, held.X), Math.Max(seen.Right, f.Width - held.Right));
        var o = Verify(f, bars, seen, false, null);
        if (o.Kind != AutoCropKind.Bars && bridged is { } br) o = br;
        return o with { Revealed = revealed };
    }

    /// <summary>
    /// Pairing, size, picture and boundary evidence for candidate bars. <paramref name="seen"/> are the bars this
    /// frame actually walked (larger merged values were inherited from the applied crop, already verified).
    /// <paramref name="keep"/>: per-side limits that keep overlay lines inside the crop.
    /// </summary>
    private static AutoCropObservation Verify(AutoCropFrame f, Edges bars, Edges seen, bool symmetric, Edges? keep)
    {
        var full = new AutoCropRect(0, 0, f.Width, f.Height);
        int top = bars.Top, bottom = bars.Bottom, left = bars.Left, right = bars.Right;
        int minV = Math.Max(4, (int)(f.Height * MinBarShare)), minH = Math.Max(4, (int)(f.Width * MinBarShare));
        bool hasV = top >= minV || bottom >= minV, hasH = left >= minH || right >= minH;
        if (!hasV && !hasH) return new(AutoCropKind.NoBars, full, false);
        if (hasV && !Paired(top, bottom, minV)) return new(AutoCropKind.Ambiguous, full, false);
        if (hasH && !Paired(left, right, minH)) return new(AutoCropKind.Ambiguous, full, false);
        if (symmetric && (hasV && Math.Abs(top - bottom) > Math.Max(4, f.Height * SymmetryShare) ||
                          hasH && Math.Abs(left - right) > Math.Max(4, f.Width * SymmetryShare)))
            return new(AutoCropKind.Ambiguous, full, false);
        if (!hasV) top = bottom = 0;
        if (!hasH) left = right = 0;

        int ax = left, ay = top, aw = f.Width - left - right, ah = f.Height - top - bottom;
        if (aw < f.Width / 4 || ah < f.Height / 4) return new(AutoCropKind.Ambiguous, full, false);

        // Content-positive: the picture rectangle must contain real picture and every claimed bar must end at a
        // clear boundary. A dark scene next to black has neither and stays uncropped.
        if (!HasPicture(f, ax, ay, aw, ah)) return new(AutoCropKind.Blank, full, false);
        // An edge inherited from the applied crop (overlay in the bar) was already verified at its boundary.
        static bool Inherited(int merged, int walked) => merged > walked + 2;
        if (top >= minV && !Inherited(top, seen.Top) && !Boundary(f, true, false, top, left, f.Width - right) ||
            bottom >= minV && !Inherited(bottom, seen.Bottom) && !Boundary(f, true, true, bottom, left, f.Width - right) ||
            left >= minH && !Inherited(left, seen.Left) && !Boundary(f, false, false, left, top, f.Height - bottom) ||
            right >= minH && !Inherited(right, seen.Right) && !Boundary(f, false, true, right, top, f.Height - bottom))
            return new(AutoCropKind.Ambiguous, full, false);

        if (keep is { } k)
        {
            top = Math.Min(top, k.Top); bottom = Math.Min(bottom, k.Bottom);
            left = Math.Min(left, k.Left); right = Math.Min(right, k.Right);
        }
        // Keep a 1 px safety margin, round crop amounts down to even so source coordinates stay chroma aligned.
        static int Trim(int v) => v <= 1 ? 0 : (v - 1) & ~1;
        int t = Trim(top), b = Trim(bottom), l = Trim(left), r = Trim(right);
        var active = new AutoCropRect(l, t, f.Width - l - r, f.Height - t - b);
        return new(active.Equals(full) ? AutoCropKind.NoBars : AutoCropKind.Bars, active, false);
    }

    private static bool Paired(int a, int b, int min)
    {
        if (a < min || b < min) return false;
        return Math.Min(a, b) >= Math.Max(a, b) * PairRatio;
    }

    /// <summary>Nested bars: rows over the full width, then columns over the picture rows, then rows again.</summary>
    private static Walk WalkBars(AutoCropFrame f, bool bridge)
    {
        // The frame's matte signature: the flattest full-length edge line that is bar (or bar with an overlay).
        Line? matte = null;
        foreach (var edge in new[] { LineAt(f, true, 0, 0, f.Width), LineAt(f, true, f.Height - 1, 0, f.Width),
                                     LineAt(f, false, 0, 0, f.Height), LineAt(f, false, f.Width - 1, 0, f.Height) })
            if ((edge.IsBar || edge.IsOverlay) && (matte is not { } m || edge.MatteSpread < m.MatteSpread)) matte = edge;
        Run v = default, h = default;
        for (int pass = 0; pass < 2; pass++)
        {
            v = Bars(f, true, h.Near, f.Width - h.Far, 0, f.Height, bridge, matte);
            h = Bars(f, false, v.Near, f.Height - v.Far, 0, f.Width, bridge, matte);
        }
        return new(new(v.Near, v.Far, h.Near, h.Far), new(v.NearClean, v.FarClean, h.NearClean, h.FarClean), v.Overlay || h.Overlay);
    }

    private readonly record struct Run(int Near, int Far, int NearClean, int FarClean, bool Overlay);

    /// <summary>Consecutive bar lines from each end of the axis, over the sampling window [from,to) × [lo,hi).</summary>
    private static Run Bars(AutoCropFrame f, bool rows, int from, int to, int lo, int hi, bool bridge, Line? matte)
    {
        int span = hi - lo;
        if (to - from < 16 || span < 16) return default;
        int max = (int)(span * MaxBarShare);
        var near = Side(f, rows, from, to, lo, 1, max, bridge, matte);
        var far = Side(f, rows, from, to, hi - 1, -1, max, bridge, matte);
        return new(near.Lines, far.Lines, near.Clean, far.Clean, near.Overlay || far.Overlay);
    }

    // Overlay lines are matched on level only: halos and ringing around overlay edges are part of their matte pixels.
    private static bool Matches(Line l, Line reference) =>
        Math.Abs(l.MatteMean - reference.MatteMean) <= MatteDrift &&
        (l.IsOverlay || l.MatteSpread <= Math.Max(reference.MatteSpread + MatteNoise, RingingSpread));

    /// <summary>
    /// Bar lines from one edge. The bar keeps the signature of its first line, which itself must be very flat or match
    /// the frame's matte: dark but textured picture next to a clean matte (or a dark edge column of a letterboxed
    /// picture) is not a continuation of the bar.
    /// </summary>
    private static (int Lines, int Clean, bool Overlay) Side(AutoCropFrame f, bool rows, int from, int to, int origin, int dir, int max, bool bridge, Line? matte)
    {
        int n = 0;
        bool overlay = false;
        Line? start = null;
        while (n < max)
        {
            var line = LineAt(f, rows, origin + dir * n, from, to);
            if (!line.IsBar && !line.IsOverlay) break;
            if (start is not { } r)
            {
                if (line.MatteSpread > FlatSpread && !(matte is { } m && Matches(line, m))) break;
                start = r = line;
            }
            if (!Matches(line, r)) break;
            if (line.IsBar) { n++; continue; }
            if (!bridge) return (n, n, true);
            overlay = true;
            n++;
        }
        // Visible ink cannot bound the dark panel or padding around a HUD or subtitle.
        // Preserve its entire side of the matte, still allowing the opposite side to fit.
        return (n, overlay ? 0 : n, overlay);
    }

    private static Line LineAt(AutoCropFrame f, bool row, int index, int from, int to)
    {
        int step = Math.Max(1, (to - from) / 480);
        int n = 0, outliers = 0, bright = 0, first = -1, last = -1;
        long sum = 0, sq = 0, matteSum = 0, matteSq = 0;
        for (int p = from; p < to; p += step)
        {
            int v = row ? f.Level(p, index) : f.Level(index, p);
            sum += v; sq += (long)v * v;
            if (v > BarPixelMax) { outliers++; if (first < 0) first = n; last = n; }
            else { matteSum += v; matteSq += (long)v * v; }
            if (v > ContentLevel) bright++;
            n++;
        }
        if (n == 0) return default;
        double mean = (double)sum / n;
        int matte = n - outliers;
        double mm = matte > 0 ? (double)matteSum / matte : 0;
        return new(n, outliers, mean, Math.Sqrt(Math.Max(0, (double)sq / n - mean * mean)), bright,
            mm, matte > 0 ? Math.Sqrt(Math.Max(0, (double)matteSq / matte - mm * mm)) : 0, first < 0 ? 0 : last - first + 1);
    }

    private static bool IsBlank(AutoCropFrame f)
    {
        int sx = Math.Max(1, f.Width / 96), sy = Math.Max(1, f.Height / 96), n = 0, bright = 0;
        for (int y = 0; y < f.Height; y += sy)
            for (int x = 0; x < f.Width; x += sx) { n++; if (f.Level(x, y) > ContentLevel) bright++; }
        return bright * 200 < n; // <0.5 % picture-level pixels: fade, all black, or a title card of nothing
    }

    private static bool HasPicture(AutoCropFrame f, int x, int y, int w, int h)
    {
        int sx = Math.Max(1, w / 96), sy = Math.Max(1, h / 96), n = 0, bright = 0;
        for (int j = y; j < y + h; j += sy)
            for (int i = x; i < x + w; i += sx) { n++; if (f.Level(i, j) > ContentLevel) bright++; }
        return n > 0 && bright * 100 >= n * 2; // >=2 % clearly-lit pixels inside the claimed picture
    }

    /// <summary>
    /// Picture must step up across the bar edge on a meaningful share of the boundary: a dark scene, vignette
    /// or fade shows bar-like lines but no step. <paramref name="size"/> is the bar thickness on that side.
    /// </summary>
    private static bool Boundary(AutoCropFrame f, bool rows, bool far, int size, int from, int to)
    {
        int span = rows ? f.Height : f.Width;
        int step = Math.Max(1, (to - from) / 160), n = 0, strong = 0;
        for (int p = from; p < to; p += step)
        {
            int bar1 = far ? span - size : size - 1, bar2 = far ? span - size + 1 : size - 2;
            int in1 = far ? span - size - 1 : size, in2 = far ? span - size - 2 : size + 1;
            if (bar2 < 0 || bar2 >= span || in2 < 0 || in2 >= span) return false;
            int bar = rows ? f.Level(p, bar1) + f.Level(p, bar2) : f.Level(bar1, p) + f.Level(bar2, p);
            int inner = rows ? f.Level(p, in1) + f.Level(p, in2) : f.Level(in1, p) + f.Level(in2, p);
            n++;
            if ((inner - bar) / 2 >= BoundaryStep) strong++;
        }
        return n > 0 && strong >= n * BoundaryShare;
    }

    /// <summary>
    /// True when picture lies outside the applied rectangle: dense lines (sparse light on a mostly dark band, such
    /// as a subtitle, HUD or logo, is not picture), or with <paramref name="any"/> every non-matte line, overlays too.
    /// </summary>
    private static bool Hides(AutoCropFrame f, AutoCropRect a, bool any) =>
        Lines(f, true, 0, a.Y, a.X, a.Right, any) || Lines(f, true, a.Bottom, f.Height, a.X, a.Right, any) ||
        Lines(f, false, 0, a.X, 0, f.Height, any) || Lines(f, false, a.Right, f.Width, 0, f.Height, any);

    private static bool Lines(AutoCropFrame f, bool rows, int lo, int hi, int from, int to, bool any)
    {
        if (hi <= lo || to <= from) return false;
        int need = Math.Min(2, hi - lo), found = 0;
        for (int i = lo; i < hi; i++)
        {
            var line = LineAt(f, rows, i, from, to);
            if ((any ? !line.IsBar : line.IsDense) && ++found >= need) return true;
        }
        return false;
    }
}
