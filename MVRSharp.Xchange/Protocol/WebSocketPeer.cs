using System.Net.WebSockets;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace MVRSharp.Xchange.Protocol;

/// <summary>
/// One end of a WebSocket connection; both sides may send requests at any time. Messages carry no identifiers, so there is
/// one own request at a time, and requests of the other side are answered in the order they arrive.
/// </summary>
internal sealed class WebSocketPeer(WebSocket socket, long maxFileSize, Func<JsonObject, Task<Reply?>> handle, ILogger logger) : IDisposable
{
    private sealed record Pending(string ReplyType, FileAssembler File, TaskCompletionSource<Reply> Result);

    private readonly WebSocketChannel _channel = new(socket, maxFileSize);
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private readonly CancellationTokenSource _closed = new();
    private volatile Pending? _pending;

    /// <summary>Receives until the connection ends.</summary>
    public async Task RunAsync(CancellationToken cancellation)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _closed.Token);
        var incoming = Channel.CreateBounded<JsonObject>(256);
        var worker = AnswerAsync(incoming.Reader, linked.Token);
        try
        {
            while (await _channel.ReceiveAsync(linked.Token).ConfigureAwait(false) is { } content)
            {
                var pending = _pending;
                if (content.File is { } piece)
                {
                    if (pending?.ReplyType == Messages.Request + Messages.ReplySuffix && pending.File.Add(piece, maxFileSize) is { } file)
                        pending.Result.TrySetResult(file);
                    continue;
                }

                var message = content.Message!;
                var type = Messages.Type(message);
                if (!type.EndsWith(Messages.ReplySuffix, StringComparison.Ordinal)) await incoming.Writer.WriteAsync(message, linked.Token).ConfigureAwait(false);
                else if (pending?.ReplyType == type) pending.Result.TrySetResult(message);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or MvrXchangeException or IOException or ObjectDisposedException)
        {
            if (!cancellation.IsCancellationRequested) logger.LogDebug(e, "The WebSocket connection ended");
        }
        finally
        {
            _closed.Cancel();
            incoming.Writer.TryComplete();
            await worker.ConfigureAwait(false);
            await _channel.CloseAsync().ConfigureAwait(false);
        }
    }

    private async Task AnswerAsync(ChannelReader<JsonObject> incoming, CancellationToken cancellation)
    {
        try
        {
            await foreach (var message in incoming.ReadAllAsync(cancellation).ConfigureAwait(false))
            {
                if (await handle(message).ConfigureAwait(false) is { } reply) await _channel.SendAsync(reply, cancellation).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The receive loop notices the end of the connection as well.
        }
    }

    /// <summary>Sends a message without waiting for the reply.</summary>
    public Task SendAsync(JsonObject message, CancellationToken cancellation) => _channel.SendAsync(message, cancellation);

    /// <summary>Sends a message and waits for its reply.</summary>
    public async Task<Reply> ExchangeAsync(JsonObject message, TimeSpan timeout, CancellationToken cancellation, long expectedSize = 0)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _closed.Token);
        try
        {
            await _exchange.WaitAsync(limit.Token).ConfigureAwait(false);
            try
            {
                var type = Messages.Type(message);
                var pending = new Pending(type + Messages.ReplySuffix, new FileAssembler(expectedSize), new(TaskCreationOptions.RunContinuationsAsynchronously));
                _pending = pending;
                limit.CancelAfter(timeout);
                try
                {
                    await _channel.SendAsync(message, limit.Token).ConfigureAwait(false);
                    return await pending.Result.Task.WaitAsync(limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (type == Messages.Request)
                {
                    // The file may still arrive and would be taken for the answer to the next request.
                    _closed.Cancel();
                    throw;
                }
            }
            finally
            {
                _pending = null;
                _exchange.Release();
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new MvrXchangeException("The other side did not answer or the connection was closed.");
        }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException)
        {
            throw new MvrXchangeException("The connection was lost.", e);
        }
    }

    public void Dispose()
    {
        _closed.Cancel();
        _channel.Dispose();
    }
}
