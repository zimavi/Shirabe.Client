using System.Text.Json;
using System.Text.Json.Serialization;

using Shirabe.Client.Localization;
using Shirabe.Core.Playback;

namespace Shirabe.Client.Services;

/// <summary>A saved equalizer: the bands and the preamp under a name. One JSON file in the presets folder.</summary>
public sealed record EqualizerPreset(string Name, double Preamp, EqualizerBand[] Bands)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string ToJson() => JsonSerializer.Serialize(new File(Name, Preamp, Bands), Options);

    /// <summary>The preset in <paramref name="json"/>, with its values brought within the limits; null and an <paramref name="error"/> when there is none.</summary>
    public static EqualizerPreset? Parse(string json, out string? error)
    {
        error = null;
        try
        {
            var file = JsonSerializer.Deserialize<File>(json, Options);
            if (file is null || string.IsNullOrWhiteSpace(file.Name))
            {
                error = Loc.Get("Preset_NeedsName");
                return null;
            }

            if (file.Bands is null)
            {
                error = Loc.Get("Preset_NeedsBands");
                return null;
            }

            var preamp = Math.Clamp(file.Preamp, -ParametricEq.MaxPreamp, ParametricEq.MaxPreamp);
            return new EqualizerPreset(file.Name.Trim(), preamp, ParametricEq.Fit(file.Bands));
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    // What the file holds; null values are what a hand-written file may leave out or get wrong.
    private sealed record File(string? Name, double Preamp, EqualizerBand?[]? Bands);
}

/// <summary>
/// The presets found in a folder, one JSON file each, and the saving and deleting of them. Files that cannot be used are
/// listed in <see cref="Problems"/>, and are never touched.
/// </summary>
public sealed class EqualizerPresetStore(string folder)
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<EqualizerPreset> Presets { get; private set; } = [];

    /// <summary>One line per file that could not be used: its name and why.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>Reads every *.json in the folder; a missing folder just means no presets.</summary>
    public void Reload()
    {
        var presets = new List<EqualizerPreset>();
        var problems = new List<string>();
        _files.Clear();

        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                var label = Path.GetFileName(file);
                try
                {
                    if (EqualizerPreset.Parse(File.ReadAllText(file), out var error) is not { } preset)
                        problems.Add($"{label}: {error}");
                    else if (!_files.TryAdd(preset.Name, file))
                        problems.Add($"{label}: {Loc.Get("Preset_NameTaken", preset.Name)}");
                    else presets.Add(preset);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    problems.Add($"{label}: {ex.Message}");
                }
            }
        }

        Presets = [.. presets.OrderBy(preset => preset.Name, StringComparer.CurrentCultureIgnoreCase)];
        Problems = problems;
    }

    public bool Exists(string name) => _files.ContainsKey(name.Trim());

    /// <summary>Writes the preset, replacing the one with the same name (any case) if there is one.</summary>
    /// <exception cref="IOException">The folder or file cannot be written.</exception>
    public void Save(EqualizerPreset preset)
    {
        preset = preset with { Name = preset.Name.Trim() };
        Directory.CreateDirectory(folder);
        var path = _files.TryGetValue(preset.Name, out var existing) ? existing : NewPath(preset.Name);

        var temp = path + ".tmp"; // write beside, then swap, so a crash cannot leave half a file
        File.WriteAllText(temp, preset.ToJson());
        File.Move(temp, path, overwrite: true);
        Reload();
    }

    /// <exception cref="IOException">The file cannot be deleted.</exception>
    public void Delete(string name)
    {
        if (!_files.TryGetValue(name.Trim(), out var path)) return;

        File.Delete(path);
        Reload();
    }

    private string NewPath(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var stem = new string([.. name.Select(c => invalid.Contains(c) ? '_' : c)]).Trim(' ', '.');
        if (stem.Length > 80) stem = stem[..80].TrimEnd(' ', '.');
        // Windows will not make a file called CON, NUL, COM1... whatever its extension.
        if (stem.Length == 0 || IsReservedOnWindows(stem)) stem = "preset-" + stem;

        var path = Path.Combine(folder, stem + ".json");
        for (var n = 2; Path.Exists(path); n++) path = Path.Combine(folder, $"{stem}-{n}.json"); // another name, same file
        return path;
    }

    private static bool IsReservedOnWindows(string stem) =>
        stem.Split('.')[0].Trim().ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL"
            or "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or "COM6" or "COM7" or "COM8" or "COM9"
            or "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9";
}