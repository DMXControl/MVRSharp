using System.Net.WebSockets;

namespace MVRSharp.Xchange.Protocol;

/// <summary>Messages over a WebSocket: JSON as text frames, files as binary frames.</summary>
internal sealed class WebSocketChannel(WebSocket socket, long maxFileSize) : IDisposable
{
    private readonly SemaphoreSlim _sending = new(1, 1);

    public async Task SendAsync(Reply content, CancellationToken cancellation)
    {
        var payload = content.File ?? Messages.ToBytes(content.Message!);
        await _sending.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(payload, content.File == null ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>The next message, or <c>null</c> when the other side closed the connection.</summary>
    public async Task<Reply?> ReceiveAsync(CancellationToken cancellation)
    {
        var buffer = new byte[81920];
        using var content = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            content.Write(buffer, 0, result.Count);
            var isText = result.MessageType == WebSocketMessageType.Text;
            if (content.Length > (isText ? Package.MaxJsonSize : Math.Min(maxFileSize, Array.MaxLength))) throw new MvrXchangeException("The message is too large.");
            if (!result.EndOfMessage) continue;
            var bytes = content.ToArray();
            return isText ? Messages.Parse(bytes) : bytes;
        }
    }

    public async Task CloseAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            // The connection is gone, which is what we wanted.
        }
    }

    public void Dispose() => socket.Dispose();
}

/// <summary>
/// Collects a file that arrives as binary messages. Usually it is one message, but some applications send the file in
/// pieces and expect the receiver to notice the end.
/// </summary>
internal sealed class FileAssembler(long expectedSize)
{
    private readonly MemoryStream _content = new();

    /// <summary>Adds a piece; returns the file when it is complete.</summary>
    public byte[]? Add(byte[] piece, long maxFileSize)
    {
        if (_content.Length + piece.Length > maxFileSize) throw new MvrXchangeException("The file is too large.");
        _content.Write(piece);
        var bytes = _content.GetBuffer().AsSpan(0, (int)_content.Length);
        return IsComplete(bytes, expectedSize) ? bytes.ToArray() : null;
    }

    internal static bool IsComplete(ReadOnlySpan<byte> bytes, long expectedSize)
    {
        if (expectedSize > 0 && bytes.Length >= expectedSize) return true;
        if (!bytes.StartsWith("PK"u8)) return true; // not a zip archive: nothing to wait for
        // The end record of a zip archive: 22 bytes, the last two are the length of the comment that follows.
        for (var i = bytes.Length - 22; i >= 0 && i >= bytes.Length - 22 - ushort.MaxValue; i--)
        {
            if (bytes[i..].StartsWith("PK\x05\x06"u8) && i + 22 + (bytes[i + 20] | bytes[i + 21] << 8) == bytes.Length) return true;
        }

        return false;
    }
}
