using System.Globalization;
using System.Text.RegularExpressions;

using Shirabe.Plugins;

namespace Shirabe.PluginHost;

/// <summary>
/// The settings of one running plugin: what it declared, and the values the user set (kept in <c>plugins.json</c>, so they
/// survive the plugin being unloaded). Values of secret settings are not kept here; the manager puts them in secure storage.
/// </summary>
internal sealed partial class PluginSettings(PluginRecord record, object sync, Action persist, Action changed) : IPluginSettings
{
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex KeyPattern();

    private IReadOnlyList<SettingField> _fields = [];

    public event EventHandler<SettingEventArgs>? Changed;

    public event EventHandler<SettingEventArgs>? ButtonClicked;

    public IReadOnlyList<SettingField> Fields
    {
        get
        {
            lock (sync) return _fields;
        }
    }

    public Task DeclareAsync(IReadOnlyList<SettingField> fields, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (field is null || !KeyPattern().IsMatch(field.Key) || !seen.Add(field.Key))
                throw new ArgumentException($"A setting needs a key of letters, digits, - _ and . that is used once ({field?.Key}).", nameof(fields));
            if (field.Kind == SettingKind.Choice && field.Choices is not { Count: > 0 })
                throw new ArgumentException($"The choice setting \"{field.Key}\" has no choices.", nameof(fields));
            if (string.IsNullOrWhiteSpace(field.Label))
                throw new ArgumentException($"The setting \"{field.Key}\" has no label.", nameof(fields));
        }

        // Copied into our own objects: a list the plugin made (even a collection expression is a type of the plugin's
        // assembly) must not stay in the host after the plugin is unloaded.
        var copy = fields.Select(f => new SettingField(f.Key, f.Kind, f.Label, f.Description, f.Default,
            f.Choices?.Select(c => new SettingChoice(c.Id, c.Label)).ToList())).ToList();
        lock (sync) _fields = copy;
        changed();
        return Task.CompletedTask;
    }

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        lock (sync)
        {
            var field = _fields.FirstOrDefault(f => f.Key == key);
            if (field is null || field.Kind is SettingKind.Secret or SettingKind.Button) return Task.FromResult<string?>(null);

            return Task.FromResult(record.Settings.TryGetValue(key, out var value) ? value : field.Default);
        }
    }

    /// <summary>Checks and stores a value the user entered; null puts the default back.</summary>
    /// <exception cref="ArgumentException">The key is not declared, or the value does not fit the setting's kind.</exception>
    public void Set(string key, string? value)
    {
        lock (sync)
        {
            var field = _fields.FirstOrDefault(f => f.Key == key) ?? throw new ArgumentException($"No setting \"{key}\".", nameof(key));
            if (field.Kind is SettingKind.Secret or SettingKind.Button)
                throw new ArgumentException($"\"{key}\" is not kept as a setting value.", nameof(key));

            if (value is null)
            {
                record.Settings.Remove(key);
                record.ServerHosts.Remove(key);
            }
            else
            {
                record.Settings[key] = Validate(field, value);
                if (field.Kind == SettingKind.ServerAddress) record.ServerHosts[key] = new Uri(value).IdnHost.ToLowerInvariant();
            }

            // Plain http was accepted for a host; it ends as soon as no address is plain http to that host any more.
            record.PlainHttpHosts.RemoveAll(host => !PlainHttpAddressHosts(record).Contains(host));
            persist();
        }

        changed();
        Changed?.Invoke(this, new SettingEventArgs(key));
    }

    /// <summary>Tells the plugin that the value of a setting that is kept elsewhere (a secret) changed.</summary>
    public void NotifyChanged(string key)
    {
        changed();
        Changed?.Invoke(this, new SettingEventArgs(key));
    }

    /// <summary>The hosts of the plugin's server addresses that start with <c>http://</c>.</summary>
    public static IEnumerable<string> PlainHttpAddressHosts(PluginRecord record) =>
        record.ServerHosts.Where(pair => record.Settings.TryGetValue(pair.Key, out var address) &&
                                         address.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value);

    /// <summary>The user pressed the button of a <see cref="SettingKind.Button"/> setting.</summary>
    public void Press(string key)
    {
        lock (sync)
        {
            if (_fields.FirstOrDefault(f => f.Key == key) is not { Kind: SettingKind.Button })
                throw new ArgumentException($"No button \"{key}\".", nameof(key));
        }

        ButtonClicked?.Invoke(this, new SettingEventArgs(key));
    }

    private static string Validate(SettingField field, string value)
    {
        switch (field.Kind)
        {
            case SettingKind.Bool when value is not ("true" or "false"):
                throw new ArgumentException("A switch is true or false.");
            case SettingKind.Number when !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _):
                throw new ArgumentException("That is not a number.");
            case SettingKind.Choice when field.Choices!.All(c => c.Id != value):
                throw new ArgumentException("That is not one of the choices.");
            case SettingKind.ServerAddress when !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                                                 uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host):
                throw new ArgumentException("A server address starts with https:// (or http://) and names a host.");
            case SettingKind.Text when value.Length > 10_000:
                throw new ArgumentException("That text is too long.");
        }

        return value;
    }
}