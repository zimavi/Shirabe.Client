using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

using Shirabe.PluginHost;
using Shirabe.Plugins;

using Xunit;

namespace Shirabe.Tests;

/// <summary>What is particular to a plugin in a runner process of its own.</summary>
public sealed class PluginRunnerTests : PluginHostTestBase
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DataFile(string name) => Path.Combine(_root, "plugin-data", Id, name);

    // What pid.txt says, empty while there is nothing; read so that the plugin can still be writing it.
    private string PluginNumber()
    {
        if (!File.Exists(DataFile("pid.txt"))) return "";

        using var reader = new StreamReader(new FileStream(DataFile("pid.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }

    // In a bubblewrap sandbox the plugin sees process numbers of its own; this finds the one the system uses.
    private int PluginProcess()
    {
        var seen = PluginNumber();
        if (!OperatingSystem.IsLinux()) return int.Parse(seen);

        var folder = Path.GetDirectoryName(DataFile("pid.txt"));
        foreach (var process in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(process), out var id)) continue;

            try
            {
                if (new FileInfo(process + "/cwd").LinkTarget == folder &&
                    File.ReadLines(process + "/status").First(line => line.StartsWith("NSpid:")).Split('\t')[^1] == seen)
                    return id;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // another user's, or gone meanwhile
            }
        }

        throw new InvalidOperationException("The plugin's process was not found.");
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), what);
            await Task.Delay(20, Ct);
        }
    }

    private bool Heard(string line) => EventLines().Contains(line);

    private bool Logged(string part)
    {
        lock (_services.Logs) return _services.Logs.Any(line => line.Contains(part));
    }

    [Fact]
    public async Task The_plugin_runs_in_a_process_of_its_own_which_ends_when_it_is_disabled()
    {
        var manager = await InstalledAndRunning();
        var pid = PluginProcess();
        Assert.NotEqual(Environment.ProcessId, pid);
        Assert.True(IsRunning(pid));

        await manager.DisableAsync(Id);

        Assert.False(IsRunning(pid));
        Assert.True(Heard("stopped")); // it was asked to stop first
        Assert.Empty(Directory.GetDirectories(Path.Combine(_root, "plugin-cache")));
    }

    [Fact]
    public async Task Every_member_of_the_host_works_across_the_pipe()
    {
        var manager = await InstalledAndRunning();
        Behave("lyrics-host");

        var lines = (await Ask(Assert.Single(manager.LyricsProviders)))!.Text.Split('\n');

        Assert.Equal(
        [
            "snapshot=Stopped", "playPause=done", "next=done", "previous=done", "seek=done", "volume=done",
            "queue=0", "jump=True", "remove=True", "move=True", "clear=done",
            "save=done", "secret=value", "forget=done", "gone=null", "unnamed=ArgumentException",
            "http=denied:network:unlisted.invalid",
            "language=en", "granted=True",
        ], lines);
        Assert.Equal(["play-pause", "next", "previous", "seek", "volume"], _services.FakePlayback.Calls);
        Assert.Equal(["jump", "remove", "move", "clear"], _services.FakeQueue.Calls);
        await Eventually(() => _services.Notifications.Count == 1, "no notification");
        Assert.True(Logged("a line from the plugin"));
    }

    [Fact]
    public async Task The_permissions_are_checked_in_shirabe_and_a_refusal_arrives_as_one()
    {
        var manager = await InstalledAndRunning();
        manager.SetPermission(Id, PluginPermissions.QueueEdit, false);
        manager.SetPermission(Id, PluginPermissions.Secrets, false);
        await Eventually(() => Heard("permissions:queue.edit=False"), "the plugin was not told");
        Behave("lyrics-host");

        var lines = (await Ask(Assert.Single(manager.LyricsProviders)))!.Text.Split('\n');

        Assert.Contains("jump=denied:queue.edit", lines);
        Assert.Contains("save=denied:secrets", lines);
        Assert.Contains("granted=False", lines);
        Assert.Empty(_services.FakeQueue.Calls);
        Assert.Empty(_services.FakeSecrets.Stored);
    }

    [Fact]
    public async Task A_web_request_goes_through_shirabe_and_its_answer_arrives_whole()
    {
        var manager = await InstalledAndRunning();
        var page = RandomNumberGenerator.GetBytes(300 * 1024); // several pieces
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var served = ServeOnce(listener, page);
        await manager.SetSettingAsync(Id, "server", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/page");
        manager.AllowPlainHttp(Id, "127.0.0.1");
        manager.SetPermission(Id, PluginPermissions.Network("127.0.0.1"), true);
        Behave("lyrics-fetch");

        var answer = await Ask(Assert.Single(manager.LyricsProviders));

        Assert.Equal($"200|{page.Length}|{Convert.ToHexString(SHA256.HashData(page))}", answer?.Text);
        var request = await served.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.StartsWith("POST /page HTTP/1.1", request);
        Assert.EndsWith("ping", request);
    }

    // A server for one request on this machine; returns what it was sent.
    private static async Task<string> ServeOnce(TcpListener listener, byte[] body)
    {
        using var client = await listener.AcceptTcpClientAsync(Ct);
        var stream = client.GetStream();
        var request = new StringBuilder();
        var buffer = new byte[4096];
        while (!request.ToString().EndsWith("ping", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer, Ct);
            Assert.NotEqual(0, read);
            request.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), Ct);
        await stream.WriteAsync(body, Ct);
        return request.ToString();
    }

    [Fact]
    public async Task Events_reach_the_plugin()
    {
        await InstalledAndRunning();

        _services.FakePlayback.Raise(PlaybackChangeReason.Seeked);
        _services.FakeQueue.Raise();
        _services.Language = "uk-UA";
        _services.RaiseLanguageChanged();

        await Eventually(() => Heard("Seeked") && Heard("queue:0") && Heard("language:uk-UA"), "an event is missing");
    }

    [Fact]
    public async Task A_plugin_that_ends_its_process_during_a_call_has_failed_and_can_be_reloaded()
    {
        var manager = await InstalledAndRunning();
        Behave("lyrics-crash");

        Assert.Null(await Ask(Assert.Single(manager.LyricsProviders)));

        await Eventually(() => manager.Find(Id)!.Status == PluginStatus.Failed, "not reported");
        Assert.Contains("exit code 42", manager.Find(Id)!.Error);
        Assert.True(manager.Find(Id)!.Enabled); // the user's choice stays
        Assert.Empty(manager.LyricsProviders);

        Behave("");
        await manager.ReloadAsync(Id);
        Assert.Equal(PluginStatus.Running, manager.Find(Id)!.Status);
        Assert.NotNull(await Ask(Assert.Single(manager.LyricsProviders)));
    }

    [Fact]
    public async Task A_plugin_that_ends_its_process_while_starting_fails_with_the_exit_code()
    {
        Behave("start-crash");
        var manager = await InstalledAndRunning();

        var info = manager.Find(Id)!;
        Assert.Equal(PluginStatus.Failed, info.Status);
        Assert.Contains("exit code 42", info.Error);
    }

    [Fact]
    public async Task A_runner_that_is_killed_during_a_call_ends_the_call_at_once()
    {
        var manager = await InstalledAndRunning();
        Behave("lyrics-hang");
        var asking = Ask(Assert.Single(manager.LyricsProviders));
        await Task.Delay(300, Ct);

        using (var runner = Process.GetProcessById(PluginProcess())) runner.Kill();

        Assert.Null(await asking.WaitAsync(TimeSpan.FromSeconds(5), Ct)); // well before the call timeout
        await Eventually(() => manager.Find(Id)!.Status == PluginStatus.Failed, "not reported");
    }

    [Fact]
    public async Task A_plugin_that_never_finishes_starting_leaves_no_process()
    {
        Behave("start-hang");
        var manager = NewManager(TimeSpan.FromSeconds(2));
        var info = await manager.InstallAsync(Pack());

        var enabling = manager.EnableAsync(Id, AllAllowed(info));
        await Eventually(() => PluginNumber().Length > 0, "never started");
        var pid = PluginProcess(); // while it lives: a sandboxed one cannot be found afterwards
        await enabling;

        Assert.Equal(PluginStatus.Failed, manager.Find(Id)!.Status);
        Assert.False(IsRunning(pid));
    }

    [Fact]
    public async Task What_a_plugin_writes_to_the_console_goes_to_its_log_in_pieces()
    {
        var manager = await InstalledAndRunning();
        Behave("lyrics-flood");

        Assert.NotNull(await Ask(Assert.Single(manager.LyricsProviders))); // the channel is not disturbed

        await Eventually(() => Logged("[output] written to the console"), "not logged");
        lock (_services.Logs) Assert.All(_services.Logs, line => Assert.True(line.Length < 2100));
    }

    [Fact]
    public async Task Without_the_runner_the_plugin_fails_and_says_why()
    {
        var manager = new PluginManager(_root, _services) { RunnerPath = Path.Combine(_work, "no-such-runner") };
        var info = await manager.InstallAsync(Pack());

        await manager.EnableAsync(Id, AllAllowed(info));

        Assert.Equal(PluginStatus.Failed, manager.Find(Id)!.Status);
        Assert.Contains("runner is missing", manager.Find(Id)!.Error);
    }
}