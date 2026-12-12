using System.Globalization;

namespace GameStats;

/// <summary>One frame from PresentMon: which swap chain presented it, and the time since its previous frame.</summary>
internal readonly record struct Frame(string SwapChain, double Ms);

/// <summary>
/// Reads PresentMon's CSV output. Columns are found by their header names, so a PresentMon update that
/// adds or reorders columns still works. Lines that don't match the header's column count are skipped.
/// </summary>
internal sealed class PresentMonCsv
{
    /// <summary>Frame-time columns, best first: time between presents, then older and newer names.</summary>
    private static readonly string[] FrameTimeColumns = ["MsBetweenPresents", "FrameTime", "MsBetweenAppStart"];

    private int _ms = -1, _swap = -1, _columns;

    public bool HasHeader => _ms >= 0;
    public string? FrameTimeColumn { get; private set; }

    /// <returns>A frame, or null for the header, other lines and anything malformed.</returns>
    public Frame? Parse(string line)
    {
        if (line.Length == 0 || line.Length > 4096) return null;
        string[] cols = line.Split(',');
        if (!HasHeader)
        {
            foreach (string name in FrameTimeColumns)
            {
                int i = Array.FindIndex(cols, c => c.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
                if (i < 0) continue;
                _ms = i;
                FrameTimeColumn = name;
                _swap = Array.FindIndex(cols, c => c.Trim().Equals("SwapChainAddress", StringComparison.OrdinalIgnoreCase));
                _columns = cols.Length;
                break;
            }
            return null;
        }
        if (cols.Length != _columns) return null;
        if (!double.TryParse(cols[_ms], NumberStyles.Float, CultureInfo.InvariantCulture, out double ms) ||
            !double.IsFinite(ms) || ms <= 0 || ms > 5000) return null;
        string swap = _swap >= 0 ? cols[_swap].Trim() : "";
        return new Frame(swap.Length > 32 ? swap[..32] : swap, ms);
    }
}

/// <summary>
/// Frame times for a whole session, kept as a histogram (0.1 ms steps up to 2 s), so even a long
/// session at a high frame rate costs a fixed 80 KB.
/// </summary>
internal sealed class FrameStats
{
    private const double BinMs = 0.1;
    private const int Bins = 20000;
    private const int MinFramesForLow = 100;
    private readonly int[] _bins = new int[Bins + 1];

    public long Count { get; private set; }
    public double TotalMs { get; private set; }

    public void Add(double ms)
    {
        if (!double.IsFinite(ms) || ms <= 0) return;
        _bins[(int)Math.Min(Bins, Math.Round(ms / BinMs))]++;
        Count++;
        TotalMs += ms;
    }

    /// <summary>Frames divided by time: the true average, not an average of per-second rates.</summary>
    public double? AverageFps => Count > 0 && TotalMs > 0 ? Count * 1000.0 / TotalMs : null;

    /// <summary>
    /// "1% low": the frame rate at the 99th-percentile frame time, so only 1% of frames were slower.
    /// Shows stutter that an average hides. Needs at least 100 frames.
    /// </summary>
    public double? OnePercentLowFps
    {
        get
        {
            if (Count < MinFramesForLow) return null;
            long target = (long)Math.Ceiling(Count * 0.99), seen = 0;
            for (int b = 0; b <= Bins; b++)
            {
                seen += _bins[b];
                if (seen >= target) return 1000.0 / Math.Max(BinMs, b * BinMs);
            }
            return null;
        }
    }
}
