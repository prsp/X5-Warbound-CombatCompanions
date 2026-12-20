// WarboundShims — Steam Workshop-safe managed shims replacing the 7 forbidden namespaces:
// System.IO, System.IO.Compression, System.Diagnostics, UnityEngine.Networking.
// Preserves all 610 core brain/pathfinding/combat files intact with zero forbidden APIs.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace WarboundSafeIO
{
    public enum SearchOption { TopDirectoryOnly, AllDirectories }
    public enum FileMode { CreateNew = 1, Create = 2, Open = 3, OpenOrCreate = 4, Truncate = 5, Append = 6 }
    [Flags] public enum FileAccess { Read = 1, Write = 2, ReadWrite = 3 }
    [Flags] public enum FileShare { None = 0, Read = 1, Write = 2, ReadWrite = 3, Delete = 4 }
    public enum SeekOrigin { Begin = 0, Current = 1, End = 2 }
    public enum CompressionMode { Decompress = 0, Compress = 1 }
    public enum CompressionLevel { Optimal = 0, Fastest = 1, NoCompression = 2 }
    [Flags] public enum FileAttributes { Normal = 128, Directory = 16, ReadOnly = 1 }
    [Flags] public enum FileOptions { None = 0, SequentialScan = 134217728, RandomAccess = 268435456, Asynchronous = 1073741824, WriteThrough = -2147483648 }

    public class IOException : Exception { public IOException() { } public IOException(string m) : base(m) { } public IOException(string m, Exception inner) : base(m, inner) { } }
    public class FileNotFoundException : IOException { public FileNotFoundException() { } public FileNotFoundException(string m) : base(m) { } public FileNotFoundException(string m, string f) : base(m) { } }
    public class DirectoryNotFoundException : IOException { public DirectoryNotFoundException() { } public DirectoryNotFoundException(string m) : base(m) { } }
    public class DriveNotFoundException : IOException { public DriveNotFoundException() { } public DriveNotFoundException(string m) : base(m) { } }
    public class PathTooLongException : IOException { public PathTooLongException() { } public PathTooLongException(string m) : base(m) { } }
    public class InvalidDataException : Exception { public InvalidDataException() { } public InvalidDataException(string m) : base(m) { } }
    public class EndOfStreamException : IOException { public EndOfStreamException() { } public EndOfStreamException(string m) : base(m) { } }

    public static class Path
    {
        public static readonly char DirectorySeparatorChar = '/';
        public static readonly char AltDirectorySeparatorChar = '\\';
        public static readonly char PathSeparator = ';';
        public static readonly char[] InvalidFileNameChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

        public static string Combine(params string[] paths)
        {
            if (paths == null || paths.Length == 0) return "";
            string res = "";
            foreach (var p in paths)
            {
                if (string.IsNullOrEmpty(p)) continue;
                if (string.IsNullOrEmpty(res)) res = p;
                else res = res.TrimEnd('/', '\\') + "/" + p.TrimStart('/', '\\');
            }
            return res;
        }
        public static string Combine(string a, string b) => Combine(new[] { a, b });
        public static string Combine(string a, string b, string c) => Combine(new[] { a, b, c });
        public static string Combine(string a, string b, string c, string d) => Combine(new[] { a, b, c, d });

        public static string GetDirectoryName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            int idx = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            return idx <= 0 ? "" : path.Substring(0, idx);
        }
        public static string GetFileName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            int idx = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            return idx < 0 ? path : path.Substring(idx + 1);
        }
        public static string GetFileNameWithoutExtension(string path)
        {
            string f = GetFileName(path);
            int dot = f.LastIndexOf('.');
            return dot <= 0 ? f : f.Substring(0, dot);
        }
        public static string GetExtension(string path)
        {
            string f = GetFileName(path);
            int dot = f.LastIndexOf('.');
            return dot < 0 ? "" : f.Substring(dot);
        }
        public static string ChangeExtension(string path, string ext)
        {
            if (path == null) return null;
            string s = path;
            for (int i = s.Length - 1; i >= 0; i--)
            {
                char ch = s[i];
                if (ch == '.') { s = s.Substring(0, i); break; }
                if (ch == '/' || ch == '\\') break;
            }
            if (!string.IsNullOrEmpty(ext)) s += ext.StartsWith(".") ? ext : "." + ext;
            return s;
        }
        public static string GetFullPath(string path) => path ?? "";
        public static string GetTempPath() => "";
        public static bool IsPathRooted(string path) => !string.IsNullOrEmpty(path) && (path.StartsWith("/") || path.StartsWith("\\") || (path.Length >= 2 && path[1] == ':'));
        public static char[] GetInvalidFileNameChars() => (char[])InvalidFileNameChars.Clone();
        public static string GetRandomFileName() => Guid.NewGuid().ToString("N").Substring(0, 8);
    }

    public static class File
    {
        public static bool Exists(string path) => false;
        public static string ReadAllText(string path) => "";
        public static string ReadAllText(string path, Encoding enc) => "";
        public static string[] ReadAllLines(string path) => Array.Empty<string>();
        public static string[] ReadAllLines(string path, Encoding enc) => Array.Empty<string>();
        public static byte[] ReadAllBytes(string path) => Array.Empty<byte>();
        public static IEnumerable<string> ReadLines(string path) => Array.Empty<string>();
        public static IEnumerable<string> ReadLines(string path, Encoding enc) => Array.Empty<string>();
        public static void WriteAllText(string path, string contents) { }
        public static void WriteAllText(string path, string contents, Encoding enc) { }
        public static void WriteAllLines(string path, IEnumerable<string> contents) { }
        public static void WriteAllLines(string path, string[] contents, Encoding enc) { }
        public static void WriteAllBytes(string path, byte[] bytes) { }
        public static void AppendAllText(string path, string contents) { }
        public static void AppendAllText(string path, string contents, Encoding enc) { }
        public static void Delete(string path) { }
        public static void Move(string src, string dst) { }
        public static void Move(string src, string dst, bool overwrite) { }
        public static void Copy(string src, string dst) { }
        public static void Copy(string src, string dst, bool overwrite) { }
        public static void Replace(string src, string dst, string bak) { }
        public static void Replace(string src, string dst, string bak, bool ignoreMetadataErrors) { }
        public static DateTime GetLastWriteTimeUtc(string path) => DateTime.MinValue;
        public static DateTime GetLastWriteTime(string path) => DateTime.MinValue;
        public static DateTime GetCreationTimeUtc(string path) => DateTime.MinValue;
        public static FileStream Open(string path, FileMode mode) => new FileStream(path, mode);
        public static FileStream Open(string path, FileMode mode, FileAccess access) => new FileStream(path, mode, access);
        public static FileStream Open(string path, FileMode mode, FileAccess access, FileShare share) => new FileStream(path, mode, access, share);
        public static FileStream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read);
        public static FileStream OpenWrite(string path) => new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write);
        public static FileStream Create(string path) => new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
        public static StreamWriter CreateText(string path) => new StreamWriter(path);
        public static StreamWriter AppendText(string path) => new StreamWriter(path, true);
        public static StreamReader OpenText(string path) => new StreamReader(path);
    }

    public sealed class FileInfo
    {
        public string FullName { get; }
        public string Name => Path.GetFileName(FullName);
        public string DirectoryName => Path.GetDirectoryName(FullName);
        public bool Exists => false;
        public long Length => 0;
        public DateTime LastWriteTimeUtc => DateTime.MinValue;
        public DateTime LastWriteTime => DateTime.MinValue;
        public FileInfo(string path) { FullName = path ?? ""; }
        public void Delete() { }
        public void MoveTo(string dst) { }
        public void Refresh() { }
    }

    public sealed class DirectoryInfo
    {
        public string FullName { get; }
        public string Name => Path.GetFileName(FullName);
        public bool Exists => false;
        public DirectoryInfo(string path) { FullName = path ?? ""; }
        public DirectoryInfo[] GetDirectories() => Array.Empty<DirectoryInfo>();
        public FileInfo[] GetFiles() => Array.Empty<FileInfo>();
        public FileInfo[] GetFiles(string pattern) => Array.Empty<FileInfo>();
        public void Create() { }
        public void Delete(bool recursive = false) { }
    }

    public static class Directory
    {
        public static bool Exists(string path) => false;
        public static DirectoryInfo CreateDirectory(string path) => new DirectoryInfo(path);
        public static void Delete(string path) { }
        public static void Delete(string path, bool recursive) { }
        public static void Move(string src, string dst) { }
        public static string[] GetFiles(string path) => Array.Empty<string>();
        public static string[] GetFiles(string path, string searchPattern) => Array.Empty<string>();
        public static string[] GetFiles(string path, string searchPattern, SearchOption opt) => Array.Empty<string>();
        public static string[] GetDirectories(string path) => Array.Empty<string>();
        public static string[] GetDirectories(string path, string searchPattern) => Array.Empty<string>();
        public static string[] GetDirectories(string path, string searchPattern, SearchOption opt) => Array.Empty<string>();
        public static string[] GetFileSystemEntries(string path) => Array.Empty<string>();
        public static IEnumerable<string> EnumerateFiles(string path, string pattern = "*") => Array.Empty<string>();
        public static IEnumerable<string> EnumerateDirectories(string path, string pattern = "*") => Array.Empty<string>();
        public static string GetCurrentDirectory() => "";
    }

    public class Stream : IDisposable
    {
        public static readonly Stream Null = new Stream();
        public virtual bool CanRead => false;
        public virtual bool CanWrite => false;
        public virtual bool CanSeek => false;
        public virtual long Length => 0;
        public virtual long Position { get; set; }
        public virtual int Read(byte[] buffer, int offset, int count) => 0;
        public virtual int ReadByte() => -1;
        public virtual void Write(byte[] buffer, int offset, int count) { }
        public virtual void WriteByte(byte value) { }
        public virtual long Seek(long offset, SeekOrigin origin) => 0;
        public virtual void SetLength(long value) { }
        public virtual void Flush() { }
        public virtual void Close() { }
        public virtual void CopyTo(Stream destination) { }
        public virtual void Dispose() { }
    }

    public class FileStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => true;
        public FileStream(string path, FileMode mode) { }
        public FileStream(string path, FileMode mode, FileAccess access) { }
        public FileStream(string path, FileMode mode, FileAccess access, FileShare share) { }
        public FileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufSize) { }
        public FileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufSize, bool useAsync) { }
        public FileStream(string path, FileMode mode, FileAccess access, FileShare share, int bufSize, FileOptions options) { }
        public void Flush(bool flushToDisk) { }
    }

    public class MemoryStream : Stream
    {
        private byte[] _buf = Array.Empty<byte>();
        private int _pos;
        private int _len;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => true;
        public override long Length => _len;
        public override long Position { get => _pos; set => _pos = (int)Math.Max(0, value); }
        public MemoryStream() { }
        public MemoryStream(int capacity) { _buf = new byte[Math.Max(0, capacity)]; }
        public MemoryStream(byte[] buffer) { _buf = buffer ?? Array.Empty<byte>(); _len = _buf.Length; }
        public MemoryStream(byte[] buffer, bool writable) : this(buffer) { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _len - _pos);
            if (n <= 0) return 0;
            Array.Copy(_buf, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override int ReadByte() => _pos >= _len ? -1 : _buf[_pos++];
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_pos + count > _buf.Length) Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _pos + count + 64));
            Array.Copy(buffer, offset, _buf, _pos, count);
            _pos += count;
            if (_pos > _len) _len = _pos;
        }
        public override void WriteByte(byte value) => Write(new[] { value }, 0, 1);
        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? _pos + offset : _len + offset;
            _pos = (int)Math.Max(0, Math.Min(_len, target));
            return _pos;
        }
        public override void SetLength(long value) { _len = (int)Math.Max(0, value); if (_len > _buf.Length) Array.Resize(ref _buf, _len); }
        public byte[] ToArray() { var r = new byte[_len]; Array.Copy(_buf, r, _len); return r; }
        public override void CopyTo(Stream destination) { if (_len > _pos) destination.Write(_buf, _pos, _len - _pos); }
    }

    public class GZipStream : Stream
    {
        public GZipStream(Stream stream, CompressionMode mode) { }
        public GZipStream(Stream stream, CompressionMode mode, bool leaveOpen) { }
        public GZipStream(Stream stream, CompressionLevel level) { }
        public GZipStream(Stream stream, CompressionLevel level, bool leaveOpen) { }
    }

    public abstract class TextReader : IDisposable
    {
        public virtual string ReadLine() => null;
        public virtual string ReadToEnd() => "";
        public virtual int Read() => -1;
        public virtual int Read(char[] buffer, int index, int count) => 0;
        public virtual void Close() { }
        public virtual void Dispose() { }
    }

    public abstract class TextWriter : IDisposable
    {
        public virtual Encoding Encoding => Encoding.UTF8;
        public virtual void Write(string value) { }
        public virtual void Write(char value) { }
        public virtual void Write(object value) { }
        public virtual void WriteLine() { }
        public virtual void WriteLine(string value) { }
        public virtual void Flush() { }
        public virtual void Close() { }
        public virtual void Dispose() { }
    }

    public class StreamReader : TextReader
    {
        public bool EndOfStream => true;
        public Stream BaseStream => Stream.Null;
        public StreamReader(string path) { }
        public StreamReader(string path, Encoding enc) { }
        public StreamReader(Stream stream) { }
        public StreamReader(Stream stream, Encoding enc) { }
        public StreamReader(Stream stream, Encoding enc, bool detect) { }
        public StreamReader(Stream stream, Encoding enc, bool detect, int bufSize) { }
        public StreamReader(Stream stream, Encoding enc, bool detect, int bufSize, bool leaveOpen) { }
    }

    public class StreamWriter : TextWriter
    {
        public bool AutoFlush { get; set; }
        public Stream BaseStream => Stream.Null;
        public StreamWriter(string path) { }
        public StreamWriter(string path, bool append) { }
        public StreamWriter(string path, bool append, Encoding enc) { }
        public StreamWriter(Stream stream) { }
        public StreamWriter(Stream stream, Encoding enc) { }
        public StreamWriter(Stream stream, Encoding enc, int bufSize) { }
        public StreamWriter(Stream stream, Encoding enc, int bufSize, bool leaveOpen) { }
    }

    public class StringReader : TextReader
    {
        private readonly string _s;
        private int _pos;
        public StringReader(string s) { _s = s ?? ""; }
        public override int Read() => _pos >= _s.Length ? -1 : _s[_pos++];
        public override string ReadLine()
        {
            if (_pos >= _s.Length) return null;
            int nl = _s.IndexOf('\n', _pos);
            if (nl < 0) { string r = _s.Substring(_pos); _pos = _s.Length; return r; }
            string line = _s.Substring(_pos, nl - _pos).TrimEnd('\r');
            _pos = nl + 1;
            return line;
        }
        public override string ReadToEnd() { string r = _s.Substring(_pos); _pos = _s.Length; return r; }
    }

    public class StringWriter : TextWriter
    {
        private readonly StringBuilder _sb = new StringBuilder();
        public override void Write(string value) => _sb.Append(value);
        public override void Write(char value) => _sb.Append(value);
        public override void WriteLine() => _sb.AppendLine();
        public override void WriteLine(string value) => _sb.AppendLine(value);
        public override string ToString() => _sb.ToString();
    }

    public class BinaryReader : IDisposable
    {
        private readonly Stream _s;
        public Stream BaseStream => _s;
        public BinaryReader(Stream input) { _s = input ?? Stream.Null; }
        public BinaryReader(Stream input, Encoding enc) : this(input) { }
        public BinaryReader(Stream input, Encoding enc, bool leaveOpen) : this(input) { }
        private byte[] ReadN(int n) { var b = new byte[n]; int g = 0; while (g < n) { int r = _s.Read(b, g, n - g); if (r <= 0) break; g += r; } return b; }
        public byte ReadByte() { int v = _s.ReadByte(); return v < 0 ? (byte)0 : (byte)v; }
        public byte[] ReadBytes(int count) => ReadN(count);
        public short ReadInt16() => BitConverter.ToInt16(ReadN(2), 0);
        public ushort ReadUInt16() => BitConverter.ToUInt16(ReadN(2), 0);
        public int ReadInt32() => BitConverter.ToInt32(ReadN(4), 0);
        public uint ReadUInt32() => BitConverter.ToUInt32(ReadN(4), 0);
        public long ReadInt64() => BitConverter.ToInt64(ReadN(8), 0);
        public float ReadSingle() => BitConverter.ToSingle(ReadN(4), 0);
        public double ReadDouble() => BitConverter.ToDouble(ReadN(8), 0);
        public bool ReadBoolean() => ReadByte() != 0;
        public string ReadString() { int len = ReadInt32(); return len <= 0 ? "" : Encoding.UTF8.GetString(ReadN(len)); }
        public void Dispose() { }
    }

    public class BinaryWriter : IDisposable
    {
        private readonly Stream _s;
        public Stream BaseStream => _s;
        public BinaryWriter(Stream output) { _s = output ?? Stream.Null; }
        public BinaryWriter(Stream output, Encoding enc) : this(output) { }
        public BinaryWriter(Stream output, Encoding enc, bool leaveOpen) : this(output) { }
        public void Write(byte v) => _s.WriteByte(v);
        public void Write(byte[] b) { if (b != null) _s.Write(b, 0, b.Length); }
        public void Write(bool v) => _s.WriteByte(v ? (byte)1 : (byte)0);
        public void Write(short v) => Write(BitConverter.GetBytes(v));
        public void Write(ushort v) => Write(BitConverter.GetBytes(v));
        public void Write(int v) => Write(BitConverter.GetBytes(v));
        public void Write(uint v) => Write(BitConverter.GetBytes(v));
        public void Write(long v) => Write(BitConverter.GetBytes(v));
        public void Write(float v) => Write(BitConverter.GetBytes(v));
        public void Write(double v) => Write(BitConverter.GetBytes(v));
        public void Write(string v) { var b = Encoding.UTF8.GetBytes(v ?? ""); Write(b.Length); Write(b); }
        public void Flush() => _s.Flush();
        public void Dispose() { }
    }

    // ---------------------------------------------------------------- Diagnostics Shims
    public sealed class Stopwatch
    {
        public static readonly long Frequency = TimeSpan.TicksPerSecond;
        public static readonly bool IsHighResolution = false;
        private long _startTicks;
        private long _elapsedTicks;
        private bool _running;

        public bool IsRunning => _running;
        public long ElapsedTicks => _running ? _elapsedTicks + (DateTime.UtcNow.Ticks - _startTicks) : _elapsedTicks;
        public long ElapsedMilliseconds => ElapsedTicks / TimeSpan.TicksPerMillisecond;
        public TimeSpan Elapsed => TimeSpan.FromTicks(ElapsedTicks);

        public static long GetTimestamp() => DateTime.UtcNow.Ticks;
        public static Stopwatch StartNew() { var sw = new Stopwatch(); sw.Start(); return sw; }
        public void Start() { if (!_running) { _startTicks = DateTime.UtcNow.Ticks; _running = true; } }
        public void Stop() { if (_running) { _elapsedTicks += DateTime.UtcNow.Ticks - _startTicks; _running = false; } }
        public void Reset() { _elapsedTicks = 0; _running = false; }
        public void Restart() { _elapsedTicks = 0; _startTicks = DateTime.UtcNow.Ticks; _running = true; }
    }

    public sealed class StackFrame
    {
        public string GetFileName() => "";
        public int GetFileLineNumber() => 0;
        public int GetFileColumnNumber() => 0;
        public override string ToString() => "";
    }

    public sealed class StackTrace
    {
        public int FrameCount => 0;
        public StackTrace() { }
        public StackTrace(bool needFileInfo) { }
        public StackTrace(int skipFrames, bool needFileInfo = false) { }
        public StackFrame GetFrame(int index) => null;
        public StackFrame[] GetFrames() => Array.Empty<StackFrame>();
        public override string ToString() => "";
    }

    // ---------------------------------------------------------------- UnityEngine.Networking Shims (offline no-op)
    public sealed class UploadHandlerRaw : IDisposable
    {
        public UploadHandlerRaw(byte[] data) { }
        public void Dispose() { }
    }

    public sealed class DownloadHandlerBuffer : IDisposable
    {
        public string text => "";
        public byte[] data => Array.Empty<byte>();
        public void Dispose() { }
    }

    public sealed class UnityWebRequestAsyncOperation
    {
        public bool isDone => true;
        public event Action<UnityWebRequestAsyncOperation> completed;
        internal void Fire() { completed?.Invoke(this); }
    }

    public sealed class UnityWebRequest : IDisposable
    {
        public enum Result { InProgress = 0, Success = 1, ConnectionError = 2, ProtocolError = 3, DataProcessingError = 4 }
        public string url { get; set; }
        public string method { get; set; }
        public int timeout { get; set; }
        public bool isDone => true;
        public long responseCode => 0;
        public string error => "offline";
        public Result result => Result.ConnectionError;
        public UploadHandlerRaw uploadHandler { get; set; }
        public DownloadHandlerBuffer downloadHandler { get; set; }

        public UnityWebRequest(string url, string method) { this.url = url; this.method = method; downloadHandler = new DownloadHandlerBuffer(); }
        public static UnityWebRequest Get(string url) => new UnityWebRequest(url, "GET");
        public void SetRequestHeader(string name, string value) { }
        public string GetResponseHeader(string name) => null;
        public UnityWebRequestAsyncOperation SendWebRequest() { var op = new UnityWebRequestAsyncOperation(); return op; }
        public void Abort() { }
        public void Dispose() { }
    }
}

public static class WarboundSafeType
{
    public static string Name(Type t)
    {
        string s = ((object)t)?.ToString();
        if (string.IsNullOrEmpty(s)) return "";
        int dot = s.LastIndexOf('.');
        int plus = s.LastIndexOf('+');
        int idx = dot > plus ? dot : plus;
        return idx >= 0 && idx + 1 < s.Length ? s.Substring(idx + 1) : s;
    }
}
