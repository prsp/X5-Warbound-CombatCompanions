// AIBuildProbe — Workshop-safe no-op stub (removes P/Invoke, System.Runtime.InteropServices, System.Diagnostics).
using System;
using System.Collections.Generic;
using System.Threading;

public sealed class AIBuildLap
{
    public System.Action<string, double> Sink;
    public void Start() { }
    public void Mark(string name) { }
    public string Top(int n) => "";
    public static string SentExtra(double buildMs, double cpuMs, int gc0, int gc1, int gc2, string top, double topFromMs = 50) => "";
}

public static class AISysProbe
{
    public static double ThreadCpuMs() => -1;
    public static bool Memory(out long pageFaults, out long workingSet) { pageFaults = -1; workingSet = -1; return false; }
}

public struct AIWaitSnap
{
    public long Ts;
    public long MainCyc, ProcCyc;
    public long ProcTime;
    public long SysIdleCyc;
    public int SysCpus;
    public long IoR, IoW, IoO, IoBytes;
    public long SysPageReads, SysPagesIn;
}

public sealed class AIWaitProbe
{
    public static readonly AIWaitProbe Main = new AIWaitProbe(IntPtr.Zero, IntPtr.Zero, true);
    public static readonly int Cpus = Math.Max(1, Environment.ProcessorCount);
    public bool MainOff => true;
    public bool ProcOff => true;

    public AIWaitProbe(IntPtr a, IntPtr b, bool c) { }
    public static bool SysPerf(out long availablePages, out long commitLimit, out long pagesIn, out long pageReads)
    { availablePages = -1; commitLimit = -1; pagesIn = -1; pageReads = -1; return false; }
    public void Take(ref AIWaitSnap s) { s = default; }
    public static double CyclesPerMs => 0;
    public static void SetCyclesPerMs(double v) { }
    public static double Calibrate(int windows = 8, double windowMs = 4) => 0;
    public static void StartCalibration() { }
    public static string Fields(in AIWaitSnap a, in AIWaitSnap b, double cyclesPerMs, string at) => "";
    public static string PagingFields(in AIWaitSnap a, in AIWaitSnap b) => "";
}

public static class AIHardFaults
{
    public struct Entry { public long HardFaults, CycleTime; public int Threads, ThreadsHigh; }
    public static bool Off => true;
    public static long LastT => -1;
    public static void Start() { }
    public static void ResetForTests() { }
    public static void PushForTests(long t, long n) { }
    public static bool Sample(out long hardFaults) { hardFaults = -1; return false; }
    public static bool Sample(out Entry e) { e = default; return false; }
    public static string Field() => "";
    public static string FieldOf(long t0, long n0, long t1, long n1, long now, long freq) => "";
    public static bool Covering(long start, long end, out long faults, out long tBefore, out long tAfter)
    { faults = -1; tBefore = -1; tAfter = -1; return false; }
    public static string CoverLine(string at, float frameMs, long faults, long start, long end, long tBefore, long tAfter, long freq) => "";
}
