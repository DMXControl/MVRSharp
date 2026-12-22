using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace MVRSharp.Xchange.Discovery;

/// <summary>The record types mDNS service discovery needs.</summary>
internal enum DnsType : ushort
{
    A = 1,
    PTR = 12,
    TXT = 16,
    AAAA = 28,
    SRV = 33,
    ANY = 255,
}

internal sealed record DnsQuestion(string Name, DnsType Type, bool UnicastResponse = false);

/// <summary>A resource record. <see cref="Data"/> holds the decoded value: a name (PTR), <see cref="DnsSrv"/>, the TXT strings or an address.</summary>
internal sealed record DnsRecord(string Name, DnsType Type, uint Ttl, object Data, bool CacheFlush = false);

internal sealed record DnsSrv(ushort Priority, ushort Weight, ushort Port, string Target);

/// <summary>
/// A DNS message as mDNS (RFC 6762) and DNS-SD (RFC 6763) use it: questions and records of the types in <see cref="DnsType"/>.
/// Other record types are read past and kept with their raw data.
/// </summary>
internal sealed class DnsMessage
{
    public ushort Id { get; init; }
    public bool IsResponse { get; init; }
    public bool IsAuthoritative { get; init; }
    public List<DnsQuestion> Questions { get; } = [];
    public List<DnsRecord> Answers { get; } = [];
    public List<DnsRecord> Authorities { get; } = [];
    public List<DnsRecord> Additionals { get; } = [];

    public IEnumerable<DnsRecord> AllRecords => Answers.Concat(Authorities).Concat(Additionals);

    public byte[] ToBytes()
    {
        var w = new Writer();
        w.U16(Id);
        w.U16((ushort)((IsResponse ? 0x8000 : 0) | (IsAuthoritative ? 0x0400 : 0)));
        w.U16((ushort)Questions.Count);
        w.U16((ushort)Answers.Count);
        w.U16((ushort)Authorities.Count);
        w.U16((ushort)Additionals.Count);
        foreach (var q in Questions)
        {
            w.Name(q.Name);
            w.U16((ushort)q.Type);
            w.U16((ushort)(1 | (q.UnicastResponse ? 0x8000 : 0)));
        }
        foreach (var r in AllRecords)
            w.Record(r);
        return w.ToArray();
    }

    public static DnsMessage Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < 12)
            throw new InvalidDataException("A DNS message has at least 12 bytes.");
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(d[2..]);
        var message = new DnsMessage
        {
            Id = BinaryPrimitives.ReadUInt16BigEndian(d),
            IsResponse = (flags & 0x8000) != 0,
            IsAuthoritative = (flags & 0x0400) != 0,
        };
        int qd = BinaryPrimitives.ReadUInt16BigEndian(d[4..]);
        int an = BinaryPrimitives.ReadUInt16BigEndian(d[6..]);
        int ns = BinaryPrimitives.ReadUInt16BigEndian(d[8..]);
        int ar = BinaryPrimitives.ReadUInt16BigEndian(d[10..]);
        int o = 12;
        for (int i = 0; i < qd; i++)
        {
            string name = ReadName(d, ref o);
            var type = (DnsType)BinaryPrimitives.ReadUInt16BigEndian(d[o..]);
            ushort cls = BinaryPrimitives.ReadUInt16BigEndian(d[(o + 2)..]);
            o += 4;
            message.Questions.Add(new DnsQuestion(name, type, (cls & 0x8000) != 0));
        }
        for (int i = 0; i < an + ns + ar; i++)
        {
            var record = readRecord(d, ref o);
            (i < an ? message.Answers : i < an + ns ? message.Authorities : message.Additionals).Add(record);
        }
        return message;
    }

    private static DnsRecord readRecord(ReadOnlySpan<byte> d, ref int o)
    {
        string name = ReadName(d, ref o);
        var type = (DnsType)BinaryPrimitives.ReadUInt16BigEndian(d[o..]);
        ushort cls = BinaryPrimitives.ReadUInt16BigEndian(d[(o + 2)..]);
        uint ttl = BinaryPrimitives.ReadUInt32BigEndian(d[(o + 4)..]);
        int length = BinaryPrimitives.ReadUInt16BigEndian(d[(o + 8)..]);
        o += 10;
        if (o + length > d.Length)
            throw new InvalidDataException("A DNS record is longer than its message.");
        int start = o;
        object data;
        switch (type)
        {
            case DnsType.PTR:
                data = ReadName(d, ref o);
                break;
            case DnsType.SRV:
                o += 6;
                data = new DnsSrv(BinaryPrimitives.ReadUInt16BigEndian(d[start..]), BinaryPrimitives.ReadUInt16BigEndian(d[(start + 2)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(d[(start + 4)..]), ReadName(d, ref o));
                break;
            case DnsType.TXT:
                var strings = new List<string>();
                for (int i = start; i < start + length;)
                {
                    int l = d[i];
                    if (l > 0)
                        strings.Add(Encoding.UTF8.GetString(d.Slice(i + 1, Math.Min(l, start + length - i - 1))));
                    i += 1 + l;
                }
                data = strings;
                break;
            case DnsType.A when length == 4:
            case DnsType.AAAA when length == 16:
                data = new IPAddress(d.Slice(start, length));
                break;
            default:
                data = d.Slice(start, length).ToArray();
                break;
        }
        o = start + length;
        return new DnsRecord(name, type, ttl, data, (cls & 0x8000) != 0);
    }

    /// <summary>Reads a name with its compression pointers; <paramref name="o"/> ends after the name.</summary>
    public static string ReadName(ReadOnlySpan<byte> d, ref int o)
    {
        var labels = new List<string>();
        int position = o;
        int end = -1;
        for (int jumps = 0; ; )
        {
            if (position >= d.Length)
                throw new InvalidDataException("A DNS name runs past its message.");
            int l = d[position];
            if (l == 0)
            {
                position++;
                break;
            }
            if ((l & 0xC0) == 0xC0)
            {
                if (++jumps > 32)
                    throw new InvalidDataException("A DNS name loops.");
                if (end < 0)
                    end = position + 2;
                position = ((l & 0x3F) << 8) | d[position + 1];
                continue;
            }
            labels.Add(Encoding.UTF8.GetString(d.Slice(position + 1, l)));
            position += 1 + l;
        }
        o = end >= 0 ? end : position;
        return string.Join('.', labels);
    }

    /// <summary>Writes names with compression, so the many repeats of "_mvrxchange._tcp.local" stay short.</summary>
    private sealed class Writer
    {
        private readonly List<byte> bytes = [];
        private readonly Dictionary<string, int> names = new(StringComparer.OrdinalIgnoreCase);

        public void U16(ushort v) { bytes.Add((byte)(v >> 8)); bytes.Add((byte)v); }
        public void U32(uint v) { U16((ushort)(v >> 16)); U16((ushort)v); }

        public void Name(string name)
        {
            // labels may contain dots only in the instance name: the instance is written as one label up to "._"
            var labels = SplitName(name);
            for (int i = 0; i < labels.Count; i++)
            {
                string rest = string.Join('.', labels.Skip(i));
                if (names.TryGetValue(rest, out int pointer))
                {
                    U16((ushort)(0xC000 | pointer));
                    return;
                }
                if (bytes.Count < 0x3FFF)
                    names[rest] = bytes.Count;
                var label = Encoding.UTF8.GetBytes(labels[i]);
                if (label.Length > 63)
                    throw new ArgumentException($"The DNS label '{labels[i]}' is longer than 63 bytes.");
                bytes.Add((byte)label.Length);
                bytes.AddRange(label);
            }
            bytes.Add(0);
        }

        public void Record(DnsRecord r)
        {
            Name(r.Name);
            U16((ushort)r.Type);
            U16((ushort)(1 | (r.CacheFlush ? 0x8000 : 0)));
            U32(r.Ttl);
            int lengthAt = bytes.Count;
            U16(0);
            int start = bytes.Count;
            switch (r.Data)
            {
                case string name:
                    Name(name);
                    break;
                case DnsSrv srv:
                    U16(srv.Priority);
                    U16(srv.Weight);
                    U16(srv.Port);
                    Name(srv.Target);
                    break;
                case IEnumerable<string> strings:
                    bool any = false;
                    foreach (var s in strings)
                    {
                        var b = Encoding.UTF8.GetBytes(s);
                        if (b.Length > 255)
                            throw new ArgumentException($"A TXT string has at most 255 bytes: '{s}'.");
                        bytes.Add((byte)b.Length);
                        bytes.AddRange(b);
                        any = true;
                    }
                    if (!any)
                        bytes.Add(0);
                    break;
                case IPAddress address:
                    bytes.AddRange(address.GetAddressBytes());
                    break;
                case byte[] raw:
                    bytes.AddRange(raw);
                    break;
                default:
                    throw new ArgumentException($"No DNS data of type {r.Data.GetType().Name}.");
            }
            int length = bytes.Count - start;
            bytes[lengthAt] = (byte)(length >> 8);
            bytes[lengthAt + 1] = (byte)length;
        }

        public byte[] ToArray() => bytes.ToArray();
    }

    /// <summary>
    /// The labels of a name. A DNS-SD instance name may contain dots ("Broker 1.2"), so a name of the form
    /// "instance._service._tcp.local" keeps everything before the first "._" as one label.
    /// </summary>
    internal static List<string> SplitName(string name)
    {
        name = name.TrimEnd('.');
        int service = name.IndexOf("._", StringComparison.Ordinal);
        if (service > 0 && !name.StartsWith('_'))
            return [name[..service], .. name[(service + 1)..].Split('.')];
        return [.. name.Split('.', StringSplitOptions.RemoveEmptyEntries)];
    }
}
