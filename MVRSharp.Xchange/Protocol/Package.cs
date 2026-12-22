using System.Buffers.Binary;

namespace MVRSharp.Xchange.Protocol;

/// <summary>The packages of the TCP mode: a header of 28 bytes in network byte order, followed by the payload.</summary>
internal static class Package
{
    public const int HeaderSize = 28;
    public const uint Magic = 778682;
    public const uint Version = 1;
    public const uint TypeJson = 0;
    public const uint TypeFile = 1;
    public const int MaxJsonSize = 16 << 20;

    public static async Task WriteAsync(Stream stream, Reply content, CancellationToken cancellation)
    {
        var payload = content.File ?? Messages.ToBytes(content.Message!);
        var header = new byte[HeaderSize];
        BinaryPrimitives.WriteUInt32BigEndian(header, Magic);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 0); // package number
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), 1); // package count
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16), content.File == null ? TypeJson : TypeFile);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(20), (ulong)payload.Length);
        await stream.WriteAsync(header, cancellation).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellation).ConfigureAwait(false);
        await stream.FlushAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Reads one message, which may consist of several packages. <c>null</c> when the other side closed the connection.</summary>
    public static async Task<Reply?> ReadAsync(Stream stream, long maxFileSize, CancellationToken cancellation)
    {
        var header = new byte[HeaderSize];
        using var content = new MemoryStream();
        uint type = 0;
        for (uint expected = 0, count = 1; expected < count; expected++)
        {
            var read = await stream.ReadAtLeastAsync(header, HeaderSize, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);
            if (read == 0 && expected == 0) return null;
            if (read < HeaderSize) throw new MvrXchangeException("The connection was closed in the middle of a message.");
            if (Field(0) != Magic) throw new MvrXchangeException("This is not an MVR-xchange message.");
            if (Field(1) != Version) throw new MvrXchangeException($"Package version {Field(1)} is not supported.");
            if (expected == 0) (count, type) = (Math.Max(Field(3), 1), Field(4));
            else if (Field(3) != count || Field(4) != type) throw new MvrXchangeException("The packages of a message do not match.");
            if (Field(2) != expected) throw new MvrXchangeException($"Expected package {expected}, but received {Field(2)}.");
            if (type is not (TypeJson or TypeFile)) throw new MvrXchangeException($"Package type {type} is unknown.");

            var length = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(20));
            var limit = type == TypeJson ? MaxJsonSize : Math.Min(maxFileSize, Array.MaxLength);
            if (length > (ulong)(limit - content.Length)) throw new MvrXchangeException($"The message is larger than the limit of {limit} bytes.");
            await CopyAsync(stream, content, (long)length, cancellation).ConfigureAwait(false);
        }

        var bytes = content.ToArray();
        return type == TypeJson ? Messages.Parse(bytes) : bytes;

        uint Field(int index) => BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(index * 4));
    }

    // Grows with the data received: the announced length alone must not allocate memory.
    private static async Task CopyAsync(Stream source, Stream target, long length, CancellationToken cancellation)
    {
        var buffer = new byte[Math.Min(length, 81920)];
        while (length > 0)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(length, buffer.Length)), cancellation).ConfigureAwait(false);
            if (read == 0) throw new MvrXchangeException("The connection was closed in the middle of a message.");
            target.Write(buffer, 0, read);
            length -= read;
        }
    }
}
