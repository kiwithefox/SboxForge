using System.Numerics;
using System.Text;

namespace SboxForge.SboxExport.Dmx;

/// <summary>Datamodel attribute types used by binary DMX 9 (same numbers as the engine's DATATYPE enum).</summary>
public enum DmxType : byte
{
    Element = 1,
    Int = 2,
    Float = 3,
    Bool = 4,
    String = 5,
    Binary = 6,
    Time = 7,
    Color = 8,
    Vector2 = 9,
    Vector3 = 10,
    Vector4 = 11,
    QAngle = 12,
    Quaternion = 13,
    Matrix = 14,
    UInt64 = 15,
    UInt8 = 16,
}

/// <summary>One typed DMX attribute value. Arrays use the same type tag with the array flag (32) set.</summary>
public readonly struct DmxValue
{
    public readonly DmxType Type;
    public readonly bool IsArray;
    public readonly object? Value;

    public DmxValue(DmxType type, bool isArray, object? value)
    {
        Type = type;
        IsArray = isArray;
        Value = value;
    }

    public static DmxValue Element(DmxElement? e) => new(DmxType.Element, false, e);
    public static DmxValue Elements(params DmxElement?[] e) => new(DmxType.Element, true, e);
    public static DmxValue Elements(IEnumerable<DmxElement?> e) => new(DmxType.Element, true, e.ToArray());
    public static DmxValue Int(int v) => new(DmxType.Int, false, v);
    public static DmxValue Ints(params int[] v) => new(DmxType.Int, true, v);
    public static DmxValue Float(float v) => new(DmxType.Float, false, v);
    public static DmxValue Floats(params float[] v) => new(DmxType.Float, true, v);
    public static DmxValue Bool(bool v) => new(DmxType.Bool, false, v);
    public static DmxValue String(string? v) => new(DmxType.String, false, v ?? "");
    public static DmxValue Strings(params string[] v) => new(DmxType.String, true, v);
    public static DmxValue Strings(IEnumerable<string> v) => new(DmxType.String, true, v.ToArray());
    public static DmxValue Binary(byte[] v) => new(DmxType.Binary, false, v);
    public static DmxValue Color(byte r, byte g, byte b, byte a = 255) => new(DmxType.Color, false, (uint)(r | (g << 8) | (b << 16) | (a << 24)));
    public static DmxValue Vector2(Vector2 v) => new(DmxType.Vector2, false, v);
    public static DmxValue Vector2s(Vector2[] v) => new(DmxType.Vector2, true, v);
    public static DmxValue Vector3(Vector3 v) => new(DmxType.Vector3, false, v);
    public static DmxValue Vector3s(Vector3[] v) => new(DmxType.Vector3, true, v);
    public static DmxValue Vector4(Vector4 v) => new(DmxType.Vector4, false, v);
    public static DmxValue Vector4s(Vector4[] v) => new(DmxType.Vector4, true, v);
    public static DmxValue QAngle(Vector3 v) => new(DmxType.QAngle, false, v);
    public static DmxValue UInt64(ulong v) => new(DmxType.UInt64, false, v);
    public static DmxValue UInt64s(ulong[] v) => new(DmxType.UInt64, true, v);
    public static DmxValue UInt8(byte v) => new(DmxType.UInt8, false, v);
}

/// <summary>A single DMX element (class name, instance name, GUID and ordered attributes).</summary>
public sealed class DmxElement
{
    public string ClassName { get; set; }
    public string Name { get; set; }
    public Guid Guid { get; set; } = Guid.NewGuid();
    public List<KeyValuePair<string, DmxValue>> Attributes { get; } = new();

    public DmxElement(string className, string name = "")
    {
        ClassName = className;
        Name = name;
    }

    public DmxElement Add(string name, DmxValue value)
    {
        Attributes.Add(new KeyValuePair<string, DmxValue>(name, value));
        return this;
    }

    public DmxElement Add(string name, DmxElement? child) => Add(name, DmxValue.Element(child));
}

/// <summary>Writes binary DMX 9 documents (the format s&amp;box uses for .vmap files).</summary>
public sealed class DmxDocument
{
    public string Format { get; set; }
    public int FormatVersion { get; set; }
    public DmxElement Root { get; set; }
    public List<KeyValuePair<string, DmxValue>> Prefix { get; } = new();

    public DmxDocument(string format, int formatVersion, DmxElement root)
    {
        Format = format;
        FormatVersion = formatVersion;
        Root = root;
    }

    public static string Header(string format, int formatVersion) => $"<!-- dmx encoding binary 9 format {format} {formatVersion} -->\n";

    public void Save(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, ToBytes());
    }

    public byte[] ToBytes()
    {
        ArgumentNullException.ThrowIfNull(Root);
        foreach (var kv in Prefix)
            if (kv.Value.Type == DmxType.Element) throw new InvalidOperationException("Prefix attributes cannot hold elements.");

        // Elements in depth-first order; the root is always element 0.
        var elements = new List<DmxElement>();
        var index = new Dictionary<DmxElement, int>();
        void Collect(DmxElement e)
        {
            if (index.ContainsKey(e)) return;
            index[e] = elements.Count;
            elements.Add(e);
            foreach (var kv in e.Attributes)
            {
                var v = kv.Value;
                if (v.Type != DmxType.Element) continue;
                if (v.IsArray)
                {
                    foreach (var c in (DmxElement?[])v.Value!) if (c != null) Collect(c);
                }
                else if (v.Value is DmxElement c) Collect(c);
            }
        }
        Collect(Root);

        // String table: element class/name, attribute names and single string values.
        var strings = new Dictionary<string, int>(StringComparer.Ordinal);
        var table = new List<string>();
        void Intern(string? s)
        {
            s ??= "";
            if (strings.ContainsKey(s)) return;
            strings[s] = table.Count;
            table.Add(s);
        }
        foreach (var e in elements)
        {
            Intern(e.ClassName);
            Intern(e.Name);
            foreach (var kv in e.Attributes)
            {
                Intern(kv.Key);
                if (kv.Value.Type == DmxType.String && !kv.Value.IsArray) Intern((string?)kv.Value.Value);
            }
        }

        using var ms = new MemoryStream(1 << 16);
        using var w = new BinaryWriter(ms, new UTF8Encoding(false), leaveOpen: true);
        WriteRaw(w, Encoding.UTF8.GetBytes(Header(Format, FormatVersion)));
        w.Write((byte)0);

        w.Write(Prefix.Count);
        foreach (var kv in Prefix)
        {
            WriteCString(w, kv.Key);
            w.Write((byte)((byte)kv.Value.Type | (kv.Value.IsArray ? 32 : 0)));
            WriteValue(w, kv.Value, null, null, inlineStrings: true);
        }

        w.Write(table.Count);
        foreach (string s in table) WriteCString(w, s);

        w.Write(elements.Count);
        foreach (var e in elements)
        {
            w.Write(strings[e.ClassName]);
            w.Write(strings[e.Name]);
            WriteRaw(w, e.Guid.ToByteArray());
        }

        foreach (var e in elements)
        {
            w.Write(e.Attributes.Count);
            foreach (var kv in e.Attributes)
            {
                w.Write(strings[kv.Key]);
                w.Write((byte)((byte)kv.Value.Type | (kv.Value.IsArray ? 32 : 0)));
                WriteValue(w, kv.Value, index, strings, inlineStrings: false);
            }
        }
        w.Flush();
        return ms.ToArray();
    }

    private static void WriteRaw(BinaryWriter w, byte[] bytes) => w.Write(bytes);

    private static void WriteCString(BinaryWriter w, string s)
    {
        if (s.Length > 0) w.Write(Encoding.UTF8.GetBytes(s));
        w.Write((byte)0);
    }

    private static void WriteValue(BinaryWriter w, DmxValue v, Dictionary<DmxElement, int>? elementIndex,
        Dictionary<string, int>? strings, bool inlineStrings)
    {
        if (!v.IsArray)
        {
            WriteScalar(w, v.Type, v.Value, elementIndex, strings, inlineStrings);
            return;
        }
        switch (v.Type)
        {
            case DmxType.Element:
            {
                var arr = (DmxElement?[])v.Value!;
                w.Write(arr.Length);
                foreach (var e in arr) w.Write(e == null ? -1 : elementIndex![e]);
                break;
            }
            case DmxType.Int:
            case DmxType.Time:
            {
                int[] arr = (int[])v.Value!;
                w.Write(arr.Length);
                foreach (int x in arr) w.Write(x);
                break;
            }
            case DmxType.Float:
            {
                float[] arr = (float[])v.Value!;
                w.Write(arr.Length);
                foreach (float x in arr) w.Write(x);
                break;
            }
            case DmxType.Bool:
            {
                bool[] arr = (bool[])v.Value!;
                w.Write(arr.Length);
                foreach (bool x in arr) w.Write((byte)(x ? 1 : 0));
                break;
            }
            case DmxType.String:
            {
                string[] arr = (string[])v.Value!;
                w.Write(arr.Length);
                foreach (string s in arr) WriteCString(w, s ?? "");
                break;
            }
            case DmxType.Binary:
            {
                byte[][] arr = (byte[][])v.Value!;
                w.Write(arr.Length);
                foreach (var b in arr) { w.Write(b.Length); WriteRaw(w, b); }
                break;
            }
            case DmxType.Color:
            {
                uint[] arr = (uint[])v.Value!;
                w.Write(arr.Length);
                foreach (uint x in arr) w.Write(x);
                break;
            }
            case DmxType.Vector2:
            {
                var arr = (Vector2[])v.Value!;
                w.Write(arr.Length);
                foreach (var x in arr) { w.Write(x.X); w.Write(x.Y); }
                break;
            }
            case DmxType.Vector3:
            case DmxType.QAngle:
            {
                var arr = (Vector3[])v.Value!;
                w.Write(arr.Length);
                foreach (var x in arr) { w.Write(x.X); w.Write(x.Y); w.Write(x.Z); }
                break;
            }
            case DmxType.Vector4:
            case DmxType.Quaternion:
            {
                var arr = (Vector4[])v.Value!;
                w.Write(arr.Length);
                foreach (var x in arr) { w.Write(x.X); w.Write(x.Y); w.Write(x.Z); w.Write(x.W); }
                break;
            }
            case DmxType.UInt64:
            {
                ulong[] arr = (ulong[])v.Value!;
                w.Write(arr.Length);
                foreach (ulong x in arr) w.Write(x);
                break;
            }
            case DmxType.UInt8:
            {
                byte[] arr = (byte[])v.Value!;
                w.Write(arr.Length);
                WriteRaw(w, arr);
                break;
            }
            default:
                throw new NotSupportedException("Unsupported DMX array type " + v.Type);
        }
    }

    private static void WriteScalar(BinaryWriter w, DmxType type, object? value, Dictionary<DmxElement, int>? elementIndex,
        Dictionary<string, int>? strings, bool inlineStrings)
    {
        switch (type)
        {
            case DmxType.Element:
                w.Write(value is DmxElement e ? elementIndex![e] : -1);
                break;
            case DmxType.Int:
            case DmxType.Time:
                w.Write((int)value!);
                break;
            case DmxType.Float:
                w.Write((float)value!);
                break;
            case DmxType.Bool:
                w.Write((byte)((bool)value! ? 1 : 0));
                break;
            case DmxType.String:
            {
                string s = (string?)value ?? "";
                if (inlineStrings) WriteCString(w, s);
                else w.Write(strings![s]);
                break;
            }
            case DmxType.Binary:
            {
                var b = (byte[])value!;
                w.Write(b.Length);
                WriteRaw(w, b);
                break;
            }
            case DmxType.Color:
                w.Write((uint)value!);
                break;
            case DmxType.Vector2:
            {
                var x = (Vector2)value!;
                w.Write(x.X); w.Write(x.Y);
                break;
            }
            case DmxType.Vector3:
            case DmxType.QAngle:
            {
                var x = (Vector3)value!;
                w.Write(x.X); w.Write(x.Y); w.Write(x.Z);
                break;
            }
            case DmxType.Vector4:
            case DmxType.Quaternion:
            {
                var x = (Vector4)value!;
                w.Write(x.X); w.Write(x.Y); w.Write(x.Z); w.Write(x.W);
                break;
            }
            case DmxType.UInt64:
                w.Write((ulong)value!);
                break;
            case DmxType.UInt8:
                w.Write((byte)value!);
                break;
            default:
                throw new NotSupportedException("Unsupported DMX type " + type);
        }
    }
}
