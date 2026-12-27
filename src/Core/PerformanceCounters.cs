using System.Runtime.InteropServices;

namespace LowerPING;

internal sealed partial class PerformanceCounters : IDisposable
{
    private readonly nint query;
    private readonly nint cpu;
    private readonly nint dpc;
    private readonly nint interrupts;

    public PerformanceCounters()
    {
        if (PdhOpenQuery(null, 0, out query) != 0) { query = 0; return; }
        PdhAddEnglishCounter(query, @"\Processor(_Total)\% Processor Time", 0, out cpu);
        PdhAddEnglishCounter(query, @"\Processor(_Total)\% DPC Time", 0, out dpc);
        PdhAddEnglishCounter(query, @"\Processor(_Total)\Interrupts/sec", 0, out interrupts);
        PdhCollectQueryData(query);
    }

    public (double? Cpu, double? Dpc, double? Interrupts) Sample() => query != 0 && PdhCollectQueryData(query) == 0
        ? (Read(cpu), Read(dpc), Read(interrupts)) : (null, null, null);

    private static double? Read(nint counter) => counter != 0 && PdhGetFormattedCounterValue(counter, 0x200, 0, out var value) == 0 &&
        value.Status <= 1 && double.IsFinite(value.Value) && value.Value >= 0 ? value.Value : null;

    public void Dispose() { if (query != 0) PdhCloseQuery(query); }

    [StructLayout(LayoutKind.Sequential)] private struct CounterValue { public uint Status; public double Value; }
    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQuery(string? source, nuint userData, out nint query);
    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounter(nint query, string path, nuint userData, out nint counter);
    [LibraryImport("pdh.dll")] private static partial uint PdhCollectQueryData(nint query);
    [LibraryImport("pdh.dll")] private static partial uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out CounterValue value);
    [LibraryImport("pdh.dll")] private static partial uint PdhCloseQuery(nint query);
}
