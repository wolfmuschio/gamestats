namespace GameStats;

/// <summary>
/// Decides when a game has started. Pure logic, fed once a second: the foreground process,
/// whether its window fills the screen, and how busy it keeps the GPU's 3D engine.
/// A process must qualify for <see cref="StartAfter"/> seconds; short dips (loading screens,
/// a quick alt-tab) are forgiven up to <see cref="MissesAllowed"/> seconds in a row.
/// </summary>
internal sealed class GameDetector
{
    public int StartAfter { get; init; } = 8;
    public int MissesAllowed { get; init; } = 3;
    public double MinFullscreen3D { get; init; } = 10;
    public double MinWindowed3D { get; init; } = 50;
    public double MinAlways3D { get; init; } = 1;

    private uint? _candidate;
    private int _count, _misses;

    /// <returns>The process id when a game session should start, otherwise null.</returns>
    public uint? Update(uint? pid, bool fullscreen, bool ignored, bool always, double gpu3D)
    {
        double needed = always ? MinAlways3D : fullscreen ? MinFullscreen3D : MinWindowed3D;
        bool qualifies = pid is not null && !ignored && gpu3D >= needed;

        if (!qualifies)
        {
            if (_candidate is not null && ++_misses > MissesAllowed) Reset();
            return null;
        }

        if (pid != _candidate) { _candidate = pid; _count = 0; }
        _misses = 0;
        if (++_count < StartAfter) return null;

        uint? start = _candidate;
        Reset();
        return start;
    }

    public void Reset()
    {
        _candidate = null;
        _count = 0;
        _misses = 0;
    }
}
