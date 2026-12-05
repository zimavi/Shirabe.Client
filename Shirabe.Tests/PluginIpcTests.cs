using System.IO.Pipes;
using System.Text;
using System.Text.Json;

using Shirabe.PluginHost.Ipc;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>The frames and the channel between Shirabe and a plugin runner, without a process.</summary>
public sealed class PluginIpcTests : IDisposable
{
    private readonly List<IDisposable> _open = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var item in Enumerable.Reverse(_open)) item.Dispose();
    }

    private (Stream Write, Stream Read) Pipe()
    {
        var write = new AnonymousPipeServerStream(PipeDirection.Out);
        var read = new AnonymousPipeClientStream(PipeDirection.In, write.ClientSafePipeHandle);
        _open.Add(write);
        return (write, read);
    }

    private static Task<object?> Nothing(string method, JsonElement body, CancellationToken ct) => Task.FromResult<object?>(null);

    private RpcChannel Channel(Stream input, Stream output, RpcLimits limits,
        Func<string, JsonElement, CancellationToken, Task<object?>>? onCall = null, Action<string, JsonElement>? onEvent = null)
    {
        var channel = new RpcChannel(input, output, limits);
        channel.Start(onCall ?? Nothing, onEvent ?? ((_, _) => { }));
        _open.Add(channel);
        return channel;
    }

    private (RpcChannel Host, RpcChannel Runner) Pair(
        Func<string, JsonElement, CancellationToken, Task<object?>>? hostAnswers = null,
        Func<string, JsonElement, CancellationToken, Task<object?>>? runnerAnswers = null,
        Action<string, JsonElement>? hostHears = null)
    {
        var up = Pipe();
        var down = Pipe();
        var host = Channel(up.Read, down.Write, RpcLimits.Host, hostAnswers, hostHears);
        var runner = Channel(down.Read, up.Write, RpcLimits.Runner, runnerAnswers);
        return (host, runner);
    }

    // The host's end, with a stream that a test writes to as a hostile runner would.
    private (RpcChannel Host, Stream Hostile) Attacked(Func<string, JsonElement, CancellationToken, Task<object?>>? onCall = null)
    {
        var up = Pipe();
        var down = Pipe();
        _open.Add(down.Read);
        return (Channel(up.Read, down.Write, RpcLimits.Host, onCall), up.Write);
    }

    private static async Task<ProtocolException?> Closing(RpcChannel channel) =>
        await channel.Closed.WaitAsync(TimeSpan.FromSeconds(5), Ct);

    private static void Send(Stream stream, string message) => Frames.Write(stream, Encoding.UTF8.GetBytes(message));

    [Fact]
    public void A_frame_comes_back_as_it_was_written_and_the_end_is_null()
    {
        var stream = new MemoryStream();
        Frames.Write(stream, "abc"u8);
        stream.Position = 0;

        Assert.Equal("abc"u8.ToArray(), Frames.Read(stream, 3));
        Assert.Null(Frames.Read(stream, 3));
    }

    [Theory]
    [InlineData(new byte[] { 1, 0 })] // the length is cut off
    [InlineData(new byte[] { 5, 0, 0, 0, 1 })] // the body is cut off
    [InlineData(new byte[] { 0, 0, 0, 0 })] // empty
    [InlineData(new byte[] { 11, 0, 0, 0 })] // larger than allowed
    [InlineData(new byte[] { 255, 255, 255, 255 })] // negative
    public void A_frame_that_is_cut_off_or_of_a_wrong_size_is_refused(byte[] bytes) =>
        Assert.Throws<ProtocolException>(() => Frames.Read(new MemoryStream(bytes), 10));

    [Theory]
    [InlineData("garbage")]
    [InlineData("null")]
    [InlineData("""{ "id": 1, "kind": "shout" }""")]
    [InlineData("""{ "id": 1, "kind": "call" }""")] // no method
    [InlineData("""{ "id": 1, "kind": "error" }""")] // no error
    [InlineData("""{ "kind": "event" }""")] // no id
    public async Task A_message_that_is_not_the_protocol_closes_the_channel(string message)
    {
        var (host, hostile) = Attacked();

        Send(hostile, message);

        Assert.NotNull(await Closing(host));
    }

    [Fact]
    public async Task A_message_nested_too_deeply_closes_the_channel()
    {
        var (host, hostile) = Attacked();

        Send(hostile, $$"""{ "id": 1, "kind": "event", "method": "x", "body": {{new string('[', 100)}}{{new string(']', 100)}} }""");

        Assert.NotNull(await Closing(host));
    }

    [Fact]
    public async Task A_frame_over_a_megabyte_from_a_runner_closes_the_channel()
    {
        var (host, hostile) = Attacked();

        hostile.Write([1, 0, 16, 0]); // 1 MiB and one byte
        hostile.Flush();

        Assert.Contains("1048577", (await Closing(host))!.Message);
    }

    [Fact]
    public async Task An_unknown_method_closes_the_channel()
    {
        var (host, hostile) = Attacked((method, _, _) => throw new ProtocolException($"An unknown call \"{method}\"."));

        Send(hostile, """{ "id": 1, "kind": "call", "method": "files.delete" }""");

        Assert.Contains("files.delete", (await Closing(host))!.Message);
    }

    [Fact]
    public async Task Too_many_calls_at_once_close_the_channel()
    {
        var (host, hostile) = Attacked((_, _, ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith(object? (_) => null, CancellationToken.None));

        for (var id = 1; id <= Wire.MaxRunnerCalls + 1; id++) Send(hostile, $$"""{ "id": {{id}}, "kind": "call", "method": "wait" }""");

        Assert.Contains("Too many", (await Closing(host))!.Message);
    }

    [Fact]
    public async Task A_runner_never_goes_beyond_the_limit_however_many_calls_its_plugin_makes()
    {
        var release = new TaskCompletionSource<object?>();
        var (host, runner) = Pair(hostAnswers: (_, _, _) => release.Task);

        var calls = Enumerable.Range(0, 200).Select(_ => runner.CallAsync("wait", null, Ct)).ToList();
        await Task.Delay(300, Ct);
        Assert.False(host.Closed.IsCompleted);
        release.SetResult(null);

        await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(host.Closed.IsCompleted);
    }

    [Fact]
    public async Task A_call_gets_the_answer_and_events_arrive_in_order()
    {
        var heard = new List<int>();
        var (_, runner) = Pair(
            hostAnswers: (_, body, _) => Task.FromResult<object?>(Wire.Read<int>(body) * 2),
            hostHears: (_, body) => heard.Add(Wire.Read<int>(body)));

        for (var i = 1; i <= 100; i++) runner.Send("count", i);
        var answer = await runner.CallAsync("double", 21, Ct);

        Assert.Equal(42, Wire.Read<int>(answer));
        Assert.Equal(Enumerable.Range(1, 100), heard);
    }

    [Fact]
    public async Task A_call_may_call_back_before_it_answers()
    {
        RpcChannel? runnerSide = null;
        var (host, runner) = Pair(
            hostAnswers: (_, _, _) => Task.FromResult<object?>("from the host"),
            runnerAnswers: async (_, _, ct) => Wire.Read<string>(await runnerSide!.CallAsync("inner", null, ct)));
        runnerSide = runner;

        var answer = await host.CallAsync("outer", null, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Equal("from the host", Wire.Read<string>(answer));
    }

    [Fact]
    public async Task Errors_arrive_as_their_kind()
    {
        var (_, runner) = Pair(hostAnswers: (method, _, _) => throw (method switch
        {
            "denied" => new PermissionDeniedException(PluginPermissions.Secrets),
            "argument" => new ArgumentException("bad"),
            "unsupported" => new NotSupportedException("no"),
            _ => new IOException("disk"),
        }));

        var denied = await Assert.ThrowsAsync<PermissionDeniedException>(() => runner.CallAsync("denied", null, Ct));
        Assert.Equal(PluginPermissions.Secrets, denied.Permission);
        await Assert.ThrowsAsync<ArgumentException>(() => runner.CallAsync("argument", null, Ct));
        await Assert.ThrowsAsync<NotSupportedException>(() => runner.CallAsync("unsupported", null, Ct));
        Assert.Equal("disk", (await Assert.ThrowsAsync<RemoteException>(() => runner.CallAsync("other", null, Ct))).Message);
    }

    [Fact]
    public async Task Giving_up_on_a_call_cancels_it_on_the_other_side()
    {
        var cancelled = new TaskCompletionSource();
        var (host, _) = Pair(runnerAnswers: async (_, _, ct) =>
        {
            using var registration = ct.Register(cancelled.SetResult);
            await cancelled.Task;
            return null;
        });
        using var give = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        give.CancelAfter(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.CallAsync("wait", null, give.Token));

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task When_the_other_side_goes_waiting_calls_fail()
    {
        var never = new TaskCompletionSource<object?>();
        var (host, runner) = Pair(runnerAnswers: (_, _, _) => never.Task);
        var waiting = host.CallAsync("wait", null, Ct);

        runner.Dispose();

        await Assert.ThrowsAsync<ChannelClosedException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.Null(await Closing(host));
        await Assert.ThrowsAsync<ChannelClosedException>(() => host.CallAsync("late", null, Ct));
    }

    [Fact]
    public async Task What_is_too_large_for_a_frame_is_refused_to_the_one_who_sends_it()
    {
        var large = new string('x', Wire.MaxFromRunner);
        var (host, runner) = Pair(runnerAnswers: (method, _, _) => Task.FromResult<object?>(method == "answer" ? large : "fine"));

        await Assert.ThrowsAsync<FrameTooLargeException>(() => runner.CallAsync("send", large, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CallAsync("answer", null, Ct)); // the answer is
        Assert.Equal("fine", Wire.Read<string>(await host.CallAsync("again", null, Ct))); // and the channel goes on
        Assert.False(host.Closed.IsCompleted);
    }

    [Fact]
    public void Search_results_that_do_not_fit_one_frame_together_are_left_out()
    {
        static MetadataCandidate Candidate(string title, int size) => new(title, null, new string('x', size));

        var fit = Wire.Fit([Candidate("a", 600_000), Candidate("b", 600_000), Candidate("c", 1000), Candidate("d", 2_000_000)], out var leftOut);

        Assert.Equal(["a", "c"], fit.Select(c => c.Title));
        Assert.Equal(2, leftOut);
    }
}