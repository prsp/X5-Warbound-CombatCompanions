// AISqlite — Workshop-safe no-op stub (removes winsqlite3.dll P/Invoke & System.Runtime.InteropServices).
using System;
using System.Collections.Generic;

public sealed class AISqliteException : Exception
{
    public readonly int Code;
    public readonly string Raw;
    public bool Busy => (Code & 0xff) == 5 || (Code & 0xff) == 6;
    public AISqliteException(int code, string msg) : base(msg) { Code = code; Raw = msg ?? ""; }
    public AISqliteException(int code, string raw, string msg) : base(msg) { Code = code; Raw = raw ?? msg ?? ""; }
}

public static class AISqliteNative
{
    public const int OK = 0, ROW = 100, DONE = 101, NULL = 5;
    public static readonly IntPtr Transient = new IntPtr(-1);
    public static string Str(IntPtr p) => "";
    public static string Version() => "disabled (workshop-safe)";
}

public sealed class AISqlite : IDisposable
{
    public readonly string Path;
    public readonly bool ReadOnly;
    public bool IsOpen => false;
    public long LastInsertRowId => 0;
    public int Changes => 0;
    public bool InTransaction => false;

    public AISqlite(string path, bool readOnly = false) { Path = path ?? ""; ReadOnly = readOnly; }
    public static AISqlite Open(string path, bool readOnly = false, bool create = false, int busyMs = 0) => new AISqlite(path, readOnly);
    public void Exec(string sql) { }
    public string Scalar(string sql, params object[] args) => null;
    public long ScalarLong(string sql, long dflt, params object[] args) => dflt;
    public int Run(string sql, params object[] args) => 0;
    public List<string[]> Rows(string sql, params object[] args) => new List<string[]>();
    public AISqliteStmt Prepare(string sql) => new AISqliteStmt();
    public int Close() => 0;
    public void Dispose() { }
}

public sealed class AISqliteStmt : IDisposable
{
    public int ColumnCount => 0;
    public bool Step() => false;
    public bool IsNull(int i) => true;
    public long Long(int i) => 0;
    public double Double(int i) => 0;
    public string Text(int i) => null;
    public AISqliteStmt Bind(int i, object v) => this;
    public AISqliteStmt Bind(int i, string v) => this;
    public AISqliteStmt Bind(int i, long v) => this;
    public AISqliteStmt Bind(int i, int v) => this;
    public AISqliteStmt Bind(int i, double v) => this;
    public AISqliteStmt BindNull(int i) => this;
    public void Reset() { }
    public AISqliteStmt Again() => this;
    public void Dispose() { }
}
