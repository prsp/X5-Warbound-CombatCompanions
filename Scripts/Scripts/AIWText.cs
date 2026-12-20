// AIWText — Workshop-safe no-op stub (removes System.Reflection and System.Reflection.Emit).
using System;
using System.Collections.Generic;
using System.Text;

public static class AIWText
{
    public sealed class Getter { public bool Fast => false; }
    public static Getter GetterOf(object f) => new Getter();
    public static void Warm(Type t, int depth = 0, HashSet<Type> seen = null) { }

    [ThreadStatic] private static List<string> _marksT;
    public static List<string> Marks => _marksT ?? (_marksT = new List<string>());

    public sealed class RefEq : IEqualityComparer<object>
    {
        public static readonly RefEq I = new RefEq();
        public new bool Equals(object a, object b) => ReferenceEquals(a, b);
        public int GetHashCode(object o) => o == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
    }

    public static string Of(object v) => v == null ? "null" : v.ToString();
    public static void Write(StringBuilder sb, object v, int depth) { sb?.Append(v == null ? "null" : v.ToString()); }
    public static bool IsHandle(Type t) => false;
    public static bool ValueOnly(Type t) => true;
    public static int? VersionOf(object c) => null;
    public static int EntriesRange(object v, int offset, int n, List<KeyValuePair<string, string>> into) => 0;
    public static void Entries(object v, List<KeyValuePair<string, string>> into) { }
    public static string StateParts(object frozen, List<KeyValuePair<string, string>> entries, out string marker, out bool truncated)
    { marker = ""; truncated = false; return ""; }
    public static object Freeze(object v) => v;
    public static object FreezeEntries(object v) => null;
    public static int CountOf(object v) => 0;
    public sealed class Snap { public string Json; }
    public sealed class DiffRow { public string Kind, Key, Value, Desc; }
}
