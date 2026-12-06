using System.Globalization;
using System.IO;
using System.Text;

namespace SECS_GEM_Host.Secs;

public enum SecsFormat : byte
{
    L = 0x00, B = 0x20, Boolean = 0x24, A = 0x40,
    I8 = 0x60, I1 = 0x64, I2 = 0x68, I4 = 0x70,
    F8 = 0x80, F4 = 0x90,
    U8 = 0xA0, U1 = 0xA4, U2 = 0xA8, U4 = 0xB0,
}

/// <summary>SECS-II item. Value is List&lt;SecsItem&gt; (L), string (A), or a primitive array (all others).</summary>
public sealed class SecsItem
{
    const int MaxDepth = 64;

    public SecsFormat Format { get; }
    public object Value { get; }
    public IReadOnlyList<SecsItem> Items => (List<SecsItem>)Value;

    public SecsItem(SecsFormat format, object value)
    {
        bool ok = format switch
        {
            SecsFormat.L => value is List<SecsItem>,
            SecsFormat.A => value is string,
            _ => value.GetType().GetElementType() == Element(format).Type,
        };
        if (!ok) throw new ArgumentException($"{value.GetType().Name} is not valid for {format}");
        Format = format;
        Value = value;
    }

    public static SecsItem L(params SecsItem[] items) => new(SecsFormat.L, items.ToList());
    public static SecsItem A(string s) => new(SecsFormat.A, s);
    public static SecsItem B(params byte[] v) => new(SecsFormat.B, v);

    static (Type Type, int Size) Element(SecsFormat f) => f switch
    {
        SecsFormat.B or SecsFormat.U1 => (typeof(byte), 1),
        SecsFormat.Boolean => (typeof(bool), 1),
        SecsFormat.I1 => (typeof(sbyte), 1),
        SecsFormat.I2 => (typeof(short), 2),
        SecsFormat.U2 => (typeof(ushort), 2),
        SecsFormat.I4 => (typeof(int), 4),
        SecsFormat.U4 => (typeof(uint), 4),
        SecsFormat.F4 => (typeof(float), 4),
        SecsFormat.I8 => (typeof(long), 8),
        SecsFormat.U8 => (typeof(ulong), 8),
        SecsFormat.F8 => (typeof(double), 8),
        _ => throw new FormatException($"Unknown SECS format 0x{(byte)f:X2}"),
    };

    // ---------- binary ----------

    public byte[] Encode()
    {
        var ms = new MemoryStream();
        Encode(ms);
        return ms.ToArray();
    }

    void Encode(MemoryStream ms)
    {
        byte[]? data = null;
        int length;
        if (Format == SecsFormat.L) length = Items.Count;
        else { data = GetBytes(); length = data.Length; }
        if (length > 0xFFFFFF) throw new InvalidOperationException("Item too long");

        int nlb = length <= 0xFF ? 1 : length <= 0xFFFF ? 2 : 3;
        ms.WriteByte((byte)((byte)Format | nlb));
        for (int i = nlb - 1; i >= 0; i--) ms.WriteByte((byte)(length >> (8 * i)));
        if (data != null) ms.Write(data);
        else foreach (var item in Items) item.Encode(ms);
    }

    byte[] GetBytes()
    {
        if (Format == SecsFormat.A) return Encoding.Latin1.GetBytes((string)Value);
        var a = (Array)Value;
        int size = Element(Format).Size;
        var r = new byte[Buffer.ByteLength(a)];
        Buffer.BlockCopy(a, 0, r, 0, r.Length);
        if (size > 1 && BitConverter.IsLittleEndian)
            for (int i = 0; i < r.Length; i += size) Array.Reverse(r, i, size);
        return r;
    }

    public static SecsItem Decode(byte[] data)
    {
        int p = 0;
        var item = Decode(data, ref p, 0);
        if (p != data.Length) throw new FormatException("Trailing bytes after item");
        return item;
    }

    static SecsItem Decode(byte[] d, ref int p, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("List nesting too deep");
        if (p >= d.Length) throw new FormatException("Unexpected end of message");
        byte fb = d[p++];
        var f = (SecsFormat)(fb & 0xFC);
        int nlb = fb & 3;
        if (nlb == 0) throw new FormatException("Length byte count is 0");
        if (p + nlb > d.Length) throw new FormatException("Unexpected end of message");
        int len = 0;
        for (int i = 0; i < nlb; i++) len = (len << 8) | d[p++];

        if (f == SecsFormat.L)
        {
            var list = new List<SecsItem>(Math.Min(len, 1024));
            for (int i = 0; i < len; i++) list.Add(Decode(d, ref p, depth + 1));
            return new(f, list);
        }

        if (p + len > d.Length) throw new FormatException("Item exceeds message length");
        if (f == SecsFormat.A)
        {
            var s = Encoding.Latin1.GetString(d, p, len);
            p += len;
            return new(f, s);
        }

        var (type, size) = Element(f);
        if (len % size != 0) throw new FormatException($"{f} length {len} is not a multiple of {size}");
        var bytes = d.AsSpan(p, len).ToArray();
        p += len;
        if (size > 1 && BitConverter.IsLittleEndian)
            for (int i = 0; i < len; i += size) Array.Reverse(bytes, i, size);
        var a = Array.CreateInstance(type, len / size);
        Buffer.BlockCopy(bytes, 0, a, 0, len);
        return new(f, a);
    }

    // ---------- SML text ----------

    public override string ToString() => ToSml();

    public string ToSml()
    {
        var sb = new StringBuilder();
        ToSml(sb, 0);
        return sb.ToString();
    }

    void ToSml(StringBuilder sb, int indent)
    {
        sb.Append(' ', indent * 2);
        switch (Format)
        {
            case SecsFormat.L:
                sb.Append("<L [").Append(Items.Count).Append(']');
                if (Items.Count == 0) { sb.Append('>'); return; }
                sb.AppendLine();
                foreach (var item in Items) { item.ToSml(sb, indent + 1); sb.AppendLine(); }
                sb.Append(' ', indent * 2).Append('>');
                return;
            case SecsFormat.A:
                sb.Append("<A \"").Append((string)Value).Append("\">");
                return;
            default:
                sb.Append('<').Append(Format == SecsFormat.Boolean ? "BOOLEAN" : Format.ToString());
                foreach (var v in (Array)Value)
                {
                    sb.Append(' ').Append(v switch
                    {
                        byte b when Format == SecsFormat.B => $"0x{b:X2}",
                        bool b => b ? "T" : "F",
                        IFormattable n => n.ToString(null, CultureInfo.InvariantCulture),
                        _ => v.ToString(),
                    });
                }
                sb.Append('>');
                return;
        }
    }

    /// <summary>Parses SML like &lt;L &lt;U4 1&gt; &lt;A "x"&gt;&gt;. Empty text means no body (null).</summary>
    public static SecsItem? ParseSml(string text)
    {
        int p = 0;
        SkipWs(text, ref p);
        if (p == text.Length) return null;
        var item = Parse(text, ref p);
        SkipWs(text, ref p);
        if (p != text.Length) throw new FormatException($"Unexpected text at position {p}");
        return item;
    }

    static SecsItem Parse(string s, ref int p)
    {
        if (Peek(s, ref p) != '<') throw new FormatException($"Expected '<' at position {p}");
        p++;
        var name = ReadToken(s, ref p);
        if (!char.IsLetter(name[0]) || !Enum.TryParse<SecsFormat>(name, true, out var f))
            throw new FormatException($"Unknown item type '{name}'");
        if (Peek(s, ref p) == '[')
        {
            int end = s.IndexOf(']', p);
            if (end < 0) throw new FormatException("Missing ']'");
            p = end + 1;
        }

        if (f == SecsFormat.L)
        {
            var list = new List<SecsItem>();
            while (Peek(s, ref p) != '>') list.Add(Parse(s, ref p));
            p++;
            return new(f, list);
        }

        if (f == SecsFormat.A)
        {
            var sb = new StringBuilder();
            while (Peek(s, ref p) != '>')
            {
                if (s[p] != '"') throw new FormatException($"Expected '\"' at position {p}");
                int end = s.IndexOf('"', p + 1);
                if (end < 0) throw new FormatException("Missing closing '\"'");
                sb.Append(s, p + 1, end - p - 1);
                p = end + 1;
            }
            p++;
            return A(sb.ToString());
        }

        var words = new List<string>();
        while (Peek(s, ref p) != '>') words.Add(ReadToken(s, ref p));
        p++;
        return new(f, ParseValues(f, words));
    }

    static Array ParseValues(SecsFormat f, List<string> w) => f switch
    {
        SecsFormat.B or SecsFormat.U1 => w.Select(x => checked((byte)Int(x))).ToArray(),
        SecsFormat.Boolean => w.Select(x => x.ToUpperInvariant() switch
        {
            "T" or "TRUE" or "1" => true,
            "F" or "FALSE" or "0" => false,
            _ => throw new FormatException($"Bad BOOLEAN value '{x}'"),
        }).ToArray(),
        SecsFormat.I1 => w.Select(x => checked((sbyte)Int(x))).ToArray(),
        SecsFormat.I2 => w.Select(x => checked((short)Int(x))).ToArray(),
        SecsFormat.U2 => w.Select(x => checked((ushort)Int(x))).ToArray(),
        SecsFormat.I4 => w.Select(x => checked((int)Int(x))).ToArray(),
        SecsFormat.U4 => w.Select(x => checked((uint)Int(x))).ToArray(),
        SecsFormat.I8 => w.Select(Int).ToArray(),
        SecsFormat.U8 => w.Select(x => IsHex(x) ? Convert.ToUInt64(x[2..], 16) : ulong.Parse(x, CultureInfo.InvariantCulture)).ToArray(),
        SecsFormat.F4 => w.Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray(),
        SecsFormat.F8 => w.Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray(),
        _ => throw new FormatException($"Unsupported format {f}"),
    };

    static bool IsHex(string x) => x.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
    static long Int(string x) => IsHex(x) ? Convert.ToInt64(x[2..], 16) : long.Parse(x, CultureInfo.InvariantCulture);

    static void SkipWs(string s, ref int p) { while (p < s.Length && char.IsWhiteSpace(s[p])) p++; }

    static char Peek(string s, ref int p)
    {
        SkipWs(s, ref p);
        if (p >= s.Length) throw new FormatException("Unexpected end of SML (missing '>'?)");
        return s[p];
    }

    static string ReadToken(string s, ref int p)
    {
        Peek(s, ref p);
        int start = p;
        while (p < s.Length && !char.IsWhiteSpace(s[p]) && s[p] is not ('<' or '>' or '[' or '"')) p++;
        if (p == start) throw new FormatException($"Unexpected '{s[p]}' at position {p}");
        return s[start..p];
    }
}
