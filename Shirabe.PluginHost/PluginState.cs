using System.Text.Json;

namespace Shirabe.PluginHost;

/// <summary>What Shirabe remembers about one installed plugin (a line of <c>plugins.json</c>).</summary>
public sealed class PluginRecord
{
    public string Id { get; set; } = "";

    public bool Enabled { get; set; }

    /// <summary>Permission id → what the user answered. An id that is missing has not been asked about yet.</summary>
    public Dictionary<string, bool> Answers { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The folder a developer plugin is loaded from; null for a plugin installed from a package.</summary>
    public string? DeveloperFolder { get; set; }

    /// <summary>The values the user set for the plugin's declared settings (never a secret).</summary>
    public Dictionary<string, string> Settings { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Names of the secrets kept for the plugin (those it saved and those the user typed into a secret setting), so removing the plugin can delete them.</summary>
    public List<string> SecretNames { get; set; } = [];

    /// <summary>Server-address setting key → the host of its value. The host is a network permission the user has to allow.</summary>
    public Dictionary<string, string> ServerHosts { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Hosts the user accepted to reach over plain http, after a warning.</summary>
    public List<string> PlainHttpHosts { get; set; } = [];

    /// <summary>The user accepted, after a warning, that the plugin runs without restrictions when there is no sandbox.</summary>
    public bool AllowUnsandboxed { get; set; }

    /// <summary>The user accepted, after a warning, that the plugin runs inside Shirabe, as its manifest asks.</summary>
    public bool AllowFullAccess { get; set; }
}

/// <summary><c>plugins.json</c>: the plugins in the order the user keeps them, and the answers to the permission prompts.</summary>
internal sealed class PluginStateFile(string path)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private sealed class Document
    {
        public List<PluginRecord> Plugins { get; set; } = [];
    }

    public List<PluginRecord> Plugins { get; private set; } = [];

    public void Load()
    {
        if (!File.Exists(path)) return;

        try
        {
            Plugins = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), Json)?.Plugins
                .Where(r => !string.IsNullOrWhiteSpace(r?.Id)).ToList() ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Keep the unreadable file for the user instead of writing over it with the next save.
            try
            {
                File.Copy(path, path + ".broken", overwrite: true);
            }
            catch (IOException)
            {
                // Nothing more can be done.
            }

            Plugins = [];
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(new Document { Plugins = Plugins }, Json));
        File.Move(temp, path, overwrite: true); // a crash in between leaves the old file whole
    }
}