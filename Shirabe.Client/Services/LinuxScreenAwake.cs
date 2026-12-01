using Tmds.DBus;

namespace Shirabe.Client.Services;

// Public because the library generates the code that calls them at run time.

[DBusInterface("org.freedesktop.ScreenSaver")]
public interface IFreedesktopScreenSaver : IDBusObject
{
    Task<uint> InhibitAsync(string applicationName, string reason);
    Task UnInhibitAsync(uint cookie);
}

[DBusInterface("org.freedesktop.portal.Inhibit")]
public interface IPortalInhibit : IDBusObject
{
    Task<ObjectPath> InhibitAsync(string window, uint flags, IDictionary<string, object> options);
}

[DBusInterface("org.freedesktop.portal.Request")]
public interface IPortalRequest : IDBusObject
{
    Task CloseAsync();
}

/// <summary>
/// Asks over D-Bus: the freedesktop screen saver service, which desktops and idle daemons offer, and where there is none
/// (or a sandbox hides it) the desktop portal.
/// </summary>
/// <param name="screenSaver">The bus name of the screen saver service; another one for tests.</param>
/// <param name="portal">The bus name of the desktop portal; another one for tests.</param>
public sealed class LinuxScreenAwake(
    string screenSaver = "org.freedesktop.ScreenSaver",
    string portal = "org.freedesktop.portal.Desktop") : IScreenAwake, IDisposable
{
    private const uint InhibitIdle = 8; // the portal's flag for "the session may not be idle"
    private const string Reason = "Showing the song that is playing";

    private Connection? _connection;
    private uint? _cookie; // held with the screen saver service
    private ObjectPath? _request; // held with the portal

    public async Task SetAsync(bool awake)
    {
        if (awake == (_cookie is not null || _request is not null)) return;

        if (awake) await InhibitAsync();
        else await ReleaseAsync();
    }

    // The connection holds the request: closing it withdraws whatever is left.
    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
        _cookie = null;
        _request = null;
    }

    private async Task InhibitAsync()
    {
        if (_connection is null)
        {
            var connection = new Connection(Address.Session!);
            await connection.ConnectAsync();
            _connection = connection;
        }

        try
        {
            _cookie = await _connection
                .CreateProxy<IFreedesktopScreenSaver>(screenSaver, "/org/freedesktop/ScreenSaver")
                .InhibitAsync("Shirabe", Reason);
        }
        catch (DBusException) // no such service, or not allowed to talk to it
        {
            _request = await _connection.CreateProxy<IPortalInhibit>(portal, "/org/freedesktop/portal/desktop")
                .InhibitAsync("", InhibitIdle, new Dictionary<string, object> { ["reason"] = Reason });
        }
    }

    private async Task ReleaseAsync()
    {
        var (cookie, request) = (_cookie, _request);
        _cookie = null;
        _request = null;
        try
        {
            if (cookie is { } held)
                await _connection!.CreateProxy<IFreedesktopScreenSaver>(screenSaver, "/org/freedesktop/ScreenSaver")
                    .UnInhibitAsync(held);
            if (request is { } handle)
                await _connection!.CreateProxy<IPortalRequest>(portal, handle).CloseAsync();
        }
        catch (Exception)
        {
            Dispose(); // the sure way to withdraw it
            throw;
        }
    }
}