using System.Runtime.InteropServices;
using System.Text;

namespace GameStats;

/// <summary>
/// NVIDIA's management library, loaded from System32 (installed with the driver).
/// Query functions only: nothing here can change clocks, power limits or fans (SECURITY-DESIGN.md 2).
/// </summary>
internal sealed class Nvml : IDisposable
{
    private const string Lib = "nvml.dll";

    [DllImport(Lib)] private static extern int nvmlInit_v2();
    [DllImport(Lib)] private static extern int nvmlShutdown();
    [DllImport(Lib)] private static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport(Lib)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Lib)] private static extern int nvmlDeviceGetName(IntPtr device, [Out] byte[] name, uint length);
    [DllImport(Lib)] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);
    [DllImport(Lib)] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);
    [DllImport(Lib)] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport(Lib)] private static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
    [DllImport(Lib)] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory memory);
    [DllImport(Lib)] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint mhz);

#pragma warning disable CS0649 // filled in by the native call
    private struct Utilization { public uint Gpu; public uint Memory; }
    private struct Memory { public ulong Total; public ulong Free; public ulong Used; }
#pragma warning restore CS0649

    public readonly record struct Reading(double? Load, double? Temp, double? PowerW, double? ClockMhz, double? VramUsedMb);

    private IntPtr _device;
    private readonly NvmlHealth _health = new();

    public string? Name { get; private set; }
    public double? PowerLimitW { get; private set; }
    public double? VramTotalMb { get; private set; }

    private Nvml() { }

    public static Nvml? TryOpen()
    {
        var n = new Nvml();
        return n.Init() ? n : null;
    }

    private bool Init()
    {
        try
        {
            if (nvmlInit_v2() != 0) return false;
            if (nvmlDeviceGetCount_v2(out uint count) != 0 || count == 0) { nvmlShutdown(); return false; }
            if (nvmlDeviceGetHandleByIndex_v2(0, out _device) != 0) { nvmlShutdown(); return false; }
            var buf = new byte[96];
            if (nvmlDeviceGetName(_device, buf, (uint)buf.Length) == 0)
            {
                int end = System.Array.IndexOf(buf, (byte)0);
                Name = Util.Clean(Encoding.UTF8.GetString(buf, 0, end < 0 ? buf.Length : end));
            }
            if (nvmlDeviceGetEnforcedPowerLimit(_device, out uint mw) == 0) PowerLimitW = mw / 1000.0;
            if (nvmlDeviceGetMemoryInfo(_device, out Memory m) == 0) VramTotalMb = m.Total / (1024.0 * 1024.0);
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    public Reading Read()
    {
        double? load = null, temp = null, power = null, clock = null, vram = null;
        try
        {
            if (nvmlDeviceGetUtilizationRates(_device, out Utilization u) == 0) load = u.Gpu;
            if (nvmlDeviceGetTemperature(_device, 0, out uint t) == 0) temp = t;
            if (nvmlDeviceGetPowerUsage(_device, out uint mw) == 0) power = mw / 1000.0;
            if (nvmlDeviceGetClockInfo(_device, 0, out uint mhz) == 0) clock = mhz;
            if (nvmlDeviceGetMemoryInfo(_device, out Memory m) == 0) vram = m.Used / (1024.0 * 1024.0);
        }
        catch (EntryPointNotFoundException) { }

        // After a driver update or GPU reset the old connection can stop giving some readings
        // while others carry on (load and power stopped, temperature didn't): reconnect.
        int present = (load is null ? 0 : NvmlHealth.Load) | (temp is null ? 0 : NvmlHealth.Temp) |
                      (power is null ? 0 : NvmlHealth.Power) | (clock is null ? 0 : NvmlHealth.Clock) |
                      (vram is null ? 0 : NvmlHealth.Vram);
        if (_health.Next(present))
        {
            try { nvmlShutdown(); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
            Init();
        }

        return new Reading(load, temp, power, clock, vram);
    }

    public void Dispose()
    {
        try { nvmlShutdown(); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
    }
}

/// <summary>
/// Decides when to reconnect to the driver. Only readings this GPU has given before count, so a
/// card that never reports power doesn't cause reconnects. When one of them goes missing for
/// <see cref="FirstWait"/> readings in a row it's time to reconnect; if that doesn't bring it back,
/// the wait doubles each time, up to <see cref="MaxWait"/> (about 5 minutes at one reading a second).
/// </summary>
internal sealed class NvmlHealth
{
    public const int Load = 1, Temp = 2, Power = 4, Clock = 8, Vram = 16;
    public const int FirstWait = 10, MaxWait = 300;

    private int _known, _missed, _wait = FirstWait;

    /// <param name="present">The readings given this time, as flags.</param>
    /// <returns>True when it's time to reconnect.</returns>
    public bool Next(int present)
    {
        _known |= present;
        if ((present & _known) == _known) { _missed = 0; _wait = FirstWait; return false; }
        if (++_missed < _wait) return false;
        _missed = 0;
        _wait = Math.Min(_wait * 2, MaxWait);
        return true;
    }
}
