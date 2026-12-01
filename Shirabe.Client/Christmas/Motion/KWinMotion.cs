using System.Diagnostics;
using System.Globalization;

using Avalonia;

using Tmds.DBus;

namespace Shirabe.Client.Christmas.Motion;

// The D-Bus interfaces used here. Public because the library generates the code that serves and calls them at run time.
// It names a D-Bus method after the C# one, without "Async": KWin's own are in lower case, so these are too.

[DBusInterface("org.kde.kwin.Scripting")]
public interface IKWinScripting : IDBusObject
{
    /// <returns>The number of the script, to find it by; -1 when it could not be loaded.</returns>
    Task<int> loadScriptAsync(string path, string pluginName);

    Task<bool> unloadScriptAsync(string pluginName);
}

[DBusInterface("org.kde.kwin.Script")]
public interface IKWinScript : IDBusObject
{
    Task runAsync();
}

/// <summary>What the script in KWin calls to tell where the window is.</summary>
[DBusInterface("org.shirabe.WindowMotion")]
public interface IWindowReport : IDBusObject
{
    /// <param name="position">"x;y", in logical pixels.</param>
    Task ReportAsync(string position);
}

/// <summary>
/// Learns the window's position from KWin (KDE Plasma): a small script is loaded into KWin, which calls back whenever
/// the window's frame moves. KWin does not offer this in any other way, and a Wayland application cannot see it itself.
/// </summary>
/// <remarks>
/// Started and stopped like the other sources: the script is in KWin only while the snow can be seen. It is loaded from
/// a file, and under that name, so that one left behind by a crash is replaced by the next start. How KWin behaves was
/// tried with a prototype on Plasma 6.8 (the signals, the load and unload calls, an event about every 8 ms during a
/// drag); other versions are untested.
/// </remarks>
/// <param name="scriptFolder">Where to write the script; KWin, which is outside any sandbox, must be able to read it.</param>
/// <param name="processId">Whose window is meant.</param>
/// <param name="serviceName">The name to take on the session bus, for the script to call.</param>
public sealed class KWinMotion(string scriptFolder, int processId, string serviceName)
    : IWindowMotionSource, IWindowReport
{
    private const string KWinService = "org.kde.KWin";
    private const string PluginName = "shirabe-window-motion";
    private const string ReportPath = "/WindowMotion";

    // It runs for as long as the window exists. Dropping a report that did not move the window keeps KWin from calling
    // on every resize from the right or bottom edge; the others arrive about every 8 ms during a drag.
    private const string Script = """
        const PID = @PID@;
        const SERVICE = "@SERVICE@";

        function follow(window) {
            if (window.pid !== PID) return;

            let lastX = NaN, lastY = NaN;
            const report = function () {
                const g = window.frameGeometry;
                if (g.x === lastX && g.y === lastY) return;

                lastX = g.x;
                lastY = g.y;
                callDBus(SERVICE, "@PATH@", "org.shirabe.WindowMotion", "Report", g.x + ";" + g.y);
            };
            window.frameGeometryChanged.connect(report);
            report();
        }

        for (const window of workspace.windowList()) follow(window);
        workspace.windowAdded.connect(follow);
        """;

    private readonly object _gate = new();
    private Connection? _connection;
    private Task _work = Task.CompletedTask; // loading and unloading, one after the other
    private volatile object? _position; // a boxed Point, so that it is replaced in one go
    private volatile bool _wanted;
    private bool _failed;

    ObjectPath IDBusObject.ObjectPath => ReportPath;

    public Point? Position => (Point?)_position;

    /// <summary>The source for this process, or null when there is no session bus to talk on.</summary>
    public static KWinMotion? Create(string scriptFolder, Func<string, string?> variable) =>
        string.IsNullOrEmpty(variable("DBUS_SESSION_BUS_ADDRESS"))
            ? null
            : new KWinMotion(scriptFolder, Environment.ProcessId,
                // Under Flatpak only a name made from the app id may be taken.
                $"{variable("FLATPAK_ID") ?? "org.shirabe.Client"}.WindowMotion.p{Environment.ProcessId}");

    /// <summary>The script that tells <paramref name="serviceName"/> where the window of the process is.</summary>
    public static string ScriptFor(int processId, string serviceName) =>
        Script.Replace("@PID@", processId.ToString(CultureInfo.InvariantCulture))
            .Replace("@SERVICE@", serviceName).Replace("@PATH@", ReportPath);

    /// <summary>Reads what the script sends: "x;y"; null when it is not that.</summary>
    public static Point? ParsePosition(string text)
    {
        var parts = text.Split(';');
        return parts.Length == 2
               && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
               && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
               && double.IsFinite(x) && double.IsFinite(y)
            ? new Point(x, y)
            : null;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_wanted || _failed) return;

            _wanted = true;
            _work = _work.ContinueWith(_ => LoadAsync(), TaskScheduler.Default).Unwrap();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_wanted) return;

            _wanted = false;
            _position = null;
            _work = _work.ContinueWith(_ => UnloadAsync(), TaskScheduler.Default).Unwrap();
        }
    }

    Task IWindowReport.ReportAsync(string position)
    {
        if (_wanted && ParsePosition(position) is { } point) _position = point;
        return Task.CompletedTask;
    }

    private async Task LoadAsync()
    {
        if (!_wanted) return; // stopped before it began

        try
        {
            if (_connection is null)
            {
                var connection = new Connection(new ClientConnectionOptions(Address.Session!));
                await connection.ConnectAsync().ConfigureAwait(false);
                await connection.RegisterObjectAsync(this).ConfigureAwait(false);
                await connection.RegisterServiceAsync(serviceName, ServiceRegistrationOptions.None)
                    .ConfigureAwait(false);
                _connection = connection;
            }

            Directory.CreateDirectory(scriptFolder);
            var path = Path.Combine(scriptFolder, "window-motion.js");
            await File.WriteAllTextAsync(path, ScriptFor(processId, serviceName)).ConfigureAwait(false);
            var scripting = _connection.CreateProxy<IKWinScripting>(KWinService, "/Scripting");
            await scripting.unloadScriptAsync(PluginName).ConfigureAwait(false); // one a crash left behind
            var number = await scripting.loadScriptAsync(path, PluginName).ConfigureAwait(false);
            if (number < 0) throw new InvalidOperationException("KWin did not load the script.");

            await _connection.CreateProxy<IKWinScript>(KWinService, $"/Scripting/Script{number}").runAsync()
                .ConfigureAwait(false);
        }
        catch (Exception ex) // an extra: whatever goes wrong with KWin or the bus, the player has to keep working
        {
            _failed = true;
            _wanted = false;
            _position = null;
            Trace.WriteLine($"KWin does not tell where the window is: {ex.Message}");
        }
    }

    private async Task UnloadAsync()
    {
        if (_wanted || _connection is null) return; // started again, or never begun

        try
        {
            await _connection.CreateProxy<IKWinScripting>(KWinService, "/Scripting").unloadScriptAsync(PluginName)
                .ConfigureAwait(false);
        }
        catch (Exception ex) // as above
        {
            Trace.WriteLine($"KWin did not unload the script: {ex.Message}");
        }
    }
}