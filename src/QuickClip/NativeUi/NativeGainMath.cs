using System.Globalization;

namespace QuickClip.NativeUi;

/// <summary>Linear stem gain, shared by percent and dB fields. Zero is silence.</summary>
internal static class NativeGainMath
{
    // Presentation only: never feed these rounded strings back to stored gain.
    internal static string Percent(double gain) => Math.Round(gain*100,MidpointRounding.AwayFromZero).ToString("0",CultureInfo.InvariantCulture)+"%";
    internal static string Decibels(double gain) => gain==0?"Muted":
        Math.Round(20*Math.Log10(gain),1,MidpointRounding.AwayFromZero).ToString("+0.#;-0.#;0",CultureInfo.InvariantCulture)+" dB";

    internal static bool TryParse(string text, bool decibels, out double gain)
    {
        gain = 0;
        string value = text.Trim();
        string suffix = decibels ? "dB" : "%";
        if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            value = value[..^suffix.Length].Trim();
        if (decibels && (value.Equals("Muted", StringComparison.OrdinalIgnoreCase)||value.Equals("-inf", StringComparison.OrdinalIgnoreCase) || value == "-∞"))
            return true;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n))
            return false;
        if (decibels)
        {
            // Permit the displayed rounded maximum (6.02 dB), but reject excessive gain.
            if (n > 20 * Math.Log10(2)) return false;
            gain = Math.Round(Math.Pow(10, n / 20), 6);
        }
        else
        {
            if (n < 0 || n > 200) return false;
            gain = Math.Round(n / 100, 6);
        }
        return true;
    }
}
