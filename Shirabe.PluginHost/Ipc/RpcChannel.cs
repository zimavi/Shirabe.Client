using System.Collections.Concurrent;
using System.Text.Json;

namespace Shirabe.PluginHost.Ipc;

/// <param name="MaxReceive">The largest frame accepted.</param>
/// <param name="MaxSend">The largest frame sent.</param>
/// <param name="MaxIncomingCalls">Calls of the other side worked on at once; one more is a protocol violation.</param>
/// <param name="CallSlots">Own calls that may wait for an answer at once; further ones wait their turn.</param>
internal sealed record RpcLimits(int MaxReceive, int MaxSend, int MaxIncomingCalls, int CallSlots)
{
    public static RpcLimits Host { get; } = new(Wire.MaxFromRunner, Wire.MaxFromHost, Wire.MaxRunnerCalls, int.MaxValue);

    public static RpcLimits Runner { get; } = new(Wire.MaxFromHost, Wire.MaxFromRunner, int.MaxValue, Wire.RunnerCallSlots);
}

internal sealed class ChannelClosedException() : IOException("The connection between Shirabe and the plugin's process is closed.");

internal sealed class FrameTooLargeException() : InvalidOperationException("It is too large to pass between Shirabe and the plugin.");

/// <summary>
/// Calls, answers and events over two one-way streams. Anonymous pipes have no real asynchronous I/O on Windows, so one
/// thread reads and one writes; neither runs a call, so a call may call back without a deadlock, and sending never blocks
/// the caller. Any message that breaks the protocol closes the channel.
/// </summary>
internal sealed class RpcChannel(Stream input, Stream output, RpcLimits limits) : IDisposable
{
    // What may wait to be written when the other side stops reading.
    private const long MaxQueued = 2L * Wire.MaxFromHost;

    private sealed record Message(long Id, string Kind, string? Method = null, JsonElement? Body = null);

    private readonly BlockingCollection<byte[]> _outbox = [];
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentDictionary<long, CancellationTokenSource> _incoming = new();
    private readonly SemaphoreSlim _slots = new(limits.CallSlots);
    private readonly TaskCompletionSource<ProtocolException?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<string, JsonElement, CancellationToken, Task<object?>> _onCall = null!;
    private Action<string, JsonElement> _onEvent = null!;
    private long _lastId;
    private long _queued;

    /// <summary>Completes when the channel closes: with null when either side ended it, or with what broke the protocol.</summary>
    public Task<ProtocolException?> Closed => _closed.Task;

    /// <param name="onCall">Answers a call; runs on a pool thread. The token is cancelled when the caller gives up.</param>
    /// <param name="onEvent">Told an event, in the order they were sent, on the reading thread: it must not block.</param>
    public void Start(Func<string, JsonElement, CancellationToken, Task<object?>> onCall, Action<string, JsonElement> onEvent)
    {
        (_onCall, _onEvent) = (onCall, onEvent);
        new Thread(Read) { IsBackground = true, Name = "Plugin channel (read)" }.Start();
        new Thread(Write) { IsBackground = true, Name = "Plugin channel (write)" }.Start();
    }

    /// <summary>Sends an event: no answer comes. Does nothing when the channel is closed.</summary>
    /// <exception cref="FrameTooLargeException">The event does not fit a frame.</exception>
    public void Send(string method, object? body) => Post(new Message(0, "event", method, Element(body)));

    /// <param name="abandoned">Told an answer that arrives after the caller gave up, so that what it holds can be let go.</param>
    /// <exception cref="OperationCanceledException">The token was cancelled; the other side is told to give up.</exception>
    /// <exception cref="ChannelClosedException">The channel closed before the answer came.</exception>
    /// <exception cref="FrameTooLargeException">The call does not fit a frame.</exception>
    /// <remarks>Also throws what the other side's error says, see <see cref="ErrorBody"/>.</remarks>
    public Task<JsonElement> CallAsync(string method, object? body, CancellationToken cancellationToken = default,
        Action<JsonElement>? abandoned = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Not an async method up to here: when a slot is free, the call is queued before this returns, in order with Send.
        return _slots.Wait(0, CancellationToken.None)
            ? SendCallAsync(method, body, cancellationToken, abandoned)
            : WaitForSlotAsync();

        async Task<JsonElement> WaitForSlotAsync()
        {
            await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            return await SendCallAsync(method, body, cancellationToken, abandoned).ConfigureAwait(false);
        }
    }

    /// <summary>Closes after what is queued has been written: the other side then sees the end of the stream.</summary>
    public void Dispose() => Close(null);

    private Task<JsonElement> SendCallAsync(string method, object? body, CancellationToken cancellationToken, Action<JsonElement>? abandoned)
    {
        var id = Interlocked.Increment(ref _lastId);
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The slot is taken until the answer arrives, also when the caller gave up: the other side is still working on it.
        _ = answer.Task.ContinueWith(task =>
        {
            _ = task.Exception; // observed, also when nobody waits any more
            _slots.Release();
        }, TaskScheduler.Default);
        _pending[id] = answer;
        try
        {
            if (!Post(new Message(id, "call", method, Element(body)))) Fail(id);
        }
        catch (Exception ex)
        {
            if (_pending.TryRemove(id, out _)) answer.TrySetException(ex);
        }

        if (_closed.Task.IsCompleted) Fail(id); // closed while it was being added
        return AwaitAsync();

        async Task<JsonElement> AwaitAsync()
        {
            try
            {
                return await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Post(new Message(id, "cancel"));
                if (abandoned is not null)
                    _ = answer.Task.ContinueWith(task => abandoned(task.Result), CancellationToken.None,
                        TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
                throw;
            }
        }
    }

    private void Fail(long id)
    {
        if (_pending.TryRemove(id, out var answer)) answer.TrySetException(new ChannelClosedException());
    }

    private static JsonElement? Element(object? body) =>
        body is null ? null : JsonSerializer.SerializeToElement(body, body.GetType(), Wire.Json);

    private bool Post(Message message)
    {
        if (_closed.Task.IsCompleted) return false;

        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Wire.Json);
        if (bytes.Length > limits.MaxSend) throw new FrameTooLargeException();

        if (Interlocked.Add(ref _queued, bytes.Length) > MaxQueued)
        {
            Close(new ProtocolException("The other side stopped reading."));
            return false;
        }

        try
        {
            _outbox.Add(bytes);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false; // closed meanwhile
        }
    }

    private void Read()
    {
        try
        {
            while (Frames.Read(input, limits.MaxReceive) is { } frame && !_closed.Task.IsCompleted)
                Receive(frame);
            Close(null);
        }
        catch (ProtocolException ex)
        {
            Close(ex);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Close(null);
        }
        catch (Exception ex)
        {
            Close(new ProtocolException($"A message could not be handled: {ex.Message}"));
        }
        finally
        {
            input.Dispose();
        }
    }

    private void Receive(byte[] frame)
    {
        Message message;
        try
        {
            message = JsonSerializer.Deserialize<Message>(frame, Wire.Json) ?? throw new ProtocolException("An empty message.");
        }
        catch (JsonException ex)
        {
            throw new ProtocolException($"A message could not be read: {ex.Message}");
        }

        var body = message.Body ?? default;
        switch (message.Kind)
        {
            case "call" when message.Method is { } method:
                if (_incoming.Count >= limits.MaxIncomingCalls) throw new ProtocolException("Too many calls at once.");
                var cancel = new CancellationTokenSource();
                if (!_incoming.TryAdd(message.Id, cancel)) throw new ProtocolException("Two calls with one number.");
                _ = Task.Run(() => AnswerAsync(message.Id, method, body, cancel.Token));
                break;
            case "cancel":
                // Not Cancel(): that would run the callbacks, which may be a plugin's, on the reading thread.
                if (_incoming.TryGetValue(message.Id, out var running)) _ = running.CancelAsync();
                break;
            case "result":
                if (_pending.TryRemove(message.Id, out var answer)) answer.TrySetResult(body);
                break;
            case "error":
                var error = Wire.Read<ErrorBody>(body);
                if (_pending.TryRemove(message.Id, out var failed)) failed.TrySetException(error.ToException());
                break;
            case "event" when message.Method is { } name:
                _onEvent(name, body);
                break;
            default:
                throw new ProtocolException($"An unknown message \"{message.Kind}\".");
        }
    }

    private async Task AnswerAsync(long id, string method, JsonElement body, CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                var result = await _onCall(method, body, cancellationToken).ConfigureAwait(false);
                _incoming.TryRemove(id, out _); // before the answer leaves: its slot on the other side frees with it
                Post(new Message(id, "result", Body: Element(result)));
            }
            catch (ProtocolException ex)
            {
                Close(ex);
            }
            catch (Exception ex)
            {
                _incoming.TryRemove(id, out _);
                Post(new Message(id, "error", Body: Element(ErrorBody.From(ex))));
            }
        }
        catch (Exception ex)
        {
            Close(new ProtocolException($"An answer could not be sent: {ex.Message}"));
        }
    }

    private void Write()
    {
        try
        {
            foreach (var frame in _outbox.GetConsumingEnumerable())
            {
                Frames.Write(output, frame);
                Interlocked.Add(ref _queued, -frame.Length);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Close(null);
        }
        finally
        {
            try
            {
                output.Dispose();
            }
            catch (IOException)
            {
                // The other side is gone.
            }
        }
    }

    private void Close(ProtocolException? why)
    {
        if (!_closed.TrySetResult(why)) return;

        _outbox.CompleteAdding();
        foreach (var id in _pending.Keys) Fail(id);
        foreach (var running in _incoming.Values) _ = running.CancelAsync();
    }
}