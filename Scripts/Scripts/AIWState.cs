// AIWState — Workshop-safe no-op stub (removes System.Reflection from dev scene state recorder).
using System.Collections.Generic;
using Unity.Entities;

public static class AIWState
{
    public sealed class Frame
    {
        public string Agent;
        public long Seq;
        public int CapSeq;
        public bool Reset;
    }

    public sealed class Done
    {
        public readonly List<string> Marks = new List<string>();
        public readonly List<string> Events = new List<string>();
        public double Ms;
        public AIJournal.Line StateLine;
        public AIJournal.Line MemLine;
        public long MemRev;
    }

    public const int KeepRevs = 0;
    public static double HookMs => 0;
    public static bool Ready(AIAgent a) => false;
    public static long SeqNow(string agent = null) => 0;
    public static long SeqNow(AIAgent agent) => 0;
    public static void Init() { }
    public static void Prewarm() { }
    public static void Warm(AIAgent a, World server, Entity player) { }
    public static void Note(string field, object key, object value, bool isSet = false) { }
    public static void ResetAll() { }
    public static void Forget(AIAgent a) { }
    public static void Unsync(string a) { }
    public static void Unsync(AIAgent a) { }
    public static void RequestReset(string a) { }
    public static void RequestReset(AIAgent a) { }
    public static void RequestFull(string a, string why = null) { }
    public static void RequestFull(AIAgent a, string why = null) { }
    public static List<KeyValuePair<string, string>> Defaults() => new List<KeyValuePair<string, string>>();
    public static string TopFields(int n) => "";
    public static string MemAt(object capture, string key) => null;
    public static long MemRevOfSeq(string a, long seq) => 0;
    public static long MemRevOfSeq(AIAgent a, long seq) => 0;
    public static string StateText(Frame f, string key = null) => "";
    public static Frame Freeze(AIAgent a, Entity player, SortedSet<string> marks, out double stateMs, out double memMs)
    { stateMs = 0; memMs = 0; return new Frame { Agent = a?.Id ?? "" }; }
    public static Frame Freeze(AIAgent a, World server, Entity player, long seq = 0, bool force = false) => new Frame { Agent = a?.Id ?? "", Seq = seq };
    public static Done Process(Frame f) => new Done();
    public static Frame Capture(AIAgent a, World server, Entity player, long seq, int capSeq) => new Frame { Agent = a?.Id ?? "", Seq = seq, CapSeq = capSeq };
}
