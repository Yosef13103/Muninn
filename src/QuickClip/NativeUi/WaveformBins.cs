using System;

namespace QuickClip.NativeUi;

internal static class WaveformBins
{
    internal static void Fill(ReadOnlySpan<float> source, double start, double end, Span<float> dest)
    {
        if (dest.IsEmpty)
        {
            return;
        }

        if (source.IsEmpty ||
            !double.IsFinite(start) ||
            !double.IsFinite(end) ||
            start < 0.0 ||
            end > 1.0 ||
            start >= end)
        {
            dest.Clear();
            return;
        }

        int sourceLength = source.Length;
        int destLength = dest.Length;
        double visibleSpan = end - start;

        for (int i = 0; i < destLength; i++)
        {
            double binStart = i == 0 ? start : start + visibleSpan * ((double)i / destLength);
            double binEnd = i + 1 == destLength ? end : start + visibleSpan * ((double)(i + 1) / destLength);

            double left = binStart * sourceLength;
            double right = binEnd * sourceLength;

            int startIdx = Math.Clamp((int)Math.Floor(left), 0, sourceLength - 1);
            int endIdx = Math.Clamp((int)Math.Ceiling(right), startIdx + 1, sourceLength);

            float peak = 0f;
            for (int k = startIdx; k < endIdx; k++)
            {
                float sample = source[k];
                if (float.IsFinite(sample) && sample > peak)
                {
                    peak = sample;
                }
            }

            dest[i] = peak > 1f ? 1f : peak;
        }
    }
}
