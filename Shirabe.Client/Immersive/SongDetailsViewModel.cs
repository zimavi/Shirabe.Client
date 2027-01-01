using System.Globalization;
using System.Text.Json;

using CommunityToolkit.Mvvm.ComponentModel;

using Shirabe.Client.Localization;
using Shirabe.Client.ViewModels;
using Shirabe.Core.Library;
using Shirabe.Core.Metadata;
using Shirabe.Metadata;

namespace Shirabe.Client.Immersive;

/// <summary>One thing known about the song: what it is, and its value or values.</summary>
public sealed record DetailRow(string Label, IReadOnlyList<DetailValue> Values);

/// <param name="Url">The https address the value leads to; null when it is only text.</param>
public sealed record DetailValue(string Text, string? Url = null)
{
    public bool IsLink => Url is not null;
}

/// <summary>
/// The details panel of immersive mode: what the library knows about the song that is loaded, and the person's own fields.
/// Read only; the properties dialog is where they are edited. Loaded only while <see cref="IsActive"/>, and again every
/// time it becomes so, because the fields may have been edited meanwhile.
/// </summary>
public partial class SongDetailsViewModel : ViewModelBase
{
    private readonly PlayerViewModel _player;
    private readonly IMetadataStore? _store;
    private IReadOnlyList<FieldValue> _fields = [];
    private Guid? _fieldsOf;
    private CancellationTokenSource? _loading;

    /// <param name="store">Null: there is no library, and so no fields.</param>
    public SongDetailsViewModel(PlayerViewModel player, IMetadataStore? store)
    {
        _player = player;
        _store = store;
        player.TrackLoaded += (_, _) => _ = RefreshAsync();
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.RoomDetails)) OnUiThread(Show);
        };
        if (player.Video is not null)
            player.Video.VideoChanged += (_, _) => OnUiThread(() =>
            {
                // Not while the fields are still those of the song before.
                if (_player.CurrentTrack?.RecordingId == _fieldsOf) Show();
            });
        Loc.Instance.LanguageChanged += (_, _) => OnUiThread(Show);
    }

    /// <summary>The panel can be seen; whoever shows it says so.</summary>
    [ObservableProperty]
    public partial bool IsActive { get; set; }

    partial void OnIsActiveChanged(bool value) => _ = RefreshAsync();

    [ObservableProperty]
    public partial IReadOnlyList<DetailRow> Rows { get; private set; } = [];

    /// <summary>The person's custom fields of the song.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFields))]
    public partial IReadOnlyList<DetailRow> Fields { get; private set; } = [];

    public bool HasFields => Fields.Count > 0;

    /// <summary>The tags of a room's song this user has no copy of, as its sender's file has them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTags))]
    public partial IReadOnlyList<DetailRow> Tags { get; private set; } = [];

    public bool HasTags => Tags.Count > 0;

    /// <summary>What that song's metadata documents say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMetadata))]
    public partial IReadOnlyList<DetailRow> Metadata { get; private set; } = [];

    public bool HasMetadata => Metadata.Count > 0;

    /// <summary>Why the fields could not be loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    private async Task RefreshAsync()
    {
        _loading?.Cancel();
        if (!IsActive) return;

        var track = _player.CurrentTrack;
        if (track?.RecordingId != _fieldsOf) _fields = []; // never one song's fields under another's name
        _fieldsOf = track?.RecordingId;
        Error = null;
        Show();
        if (track is null || _store is null) return;

        var loading = _loading = new CancellationTokenSource();
        try
        {
            var fields = await _store.GetFieldsAsync(track.RecordingId, loading.Token);
            if (loading.IsCancellationRequested) return; // the song changed, or the panel closed

            _fields = fields;
            Show();
        }
        catch (Exception ex)
        {
            // A broken database must not take the app down: say what happened.
            if (!loading.IsCancellationRequested) Error = Loc.Get("Details_LoadFailed", ex.Message);
        }
    }

    private void Show()
    {
        var track = _player.CurrentTrack;
        Rows = track is null ? [] : [.. Describe(track)];
        if (track is not null && _player.Video?.UnplayableFile is { } file)
            Rows = [.. Rows, Row("Details_Video", Loc.Get("Details_VideoUnplayable", file))];
        if (track is not null && _player.Video?.DownloadFailed == true)
            Rows = [.. Rows, Row("Details_Video", Loc.Get("Details_VideoNotDownloaded"))];
        // Another user's text: shown, never made into links.
        var room = track is null ? null : _player.RoomDetails;
        Tags = [.. (room?.Tags ?? []).Select(t => new DetailRow(t.Name, [new DetailValue(t.Value)]))];
        Metadata = [.. (room?.Documents ?? []).SelectMany(Read)];
        Fields =
        [
            .. _fields.OrderBy(f => f.Definition.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new DetailRow(f.Definition.DisplayName, [.. Values(f)]))
        ];
    }

    private static IEnumerable<DetailRow> Describe(TrackSummary track)
    {
        yield return Row("Details_Title", track.Title);

        var featured = track.Artists.Where(a => a.Role == "featured").Select(a => new DetailValue(a.Name)).ToList();
        var others = track.Artists.Where(a => a.Role != "featured").Select(a => new DetailValue(a.Name)).ToList();
        if (others.Count > 0) yield return new DetailRow(Loc.Get("Details_Artists"), others);
        else if (track.Artists.Count == 0 && track.Artist is { } artist) yield return Row("Details_Artists", artist);
        if (featured.Count > 0) yield return new DetailRow(Loc.Get("Details_Featured"), featured);

        if (!string.IsNullOrEmpty(track.Album)) yield return Row("Details_Album", track.Album);
        if (track.Duration is { } length)
            yield return Row("Details_Length", length.ToString(length.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss",
                CultureInfo.InvariantCulture));
        if (track.LinkUrl is { } url)
            yield return new DetailRow(Loc.Get("Details_Link"), [Link(url, track.LinkLabel ?? url)]);
    }

    private static IEnumerable<DetailRow> Read(string json) =>
        MetadataDocument.TryParseFile(json, out var documents, out _)
            ? documents.SelectMany(d => d.Fields).Select(f => new DetailRow(f.Key,
            [
                new DetailValue(f.Value.ValueKind == JsonValueKind.String ? f.Value.GetString()! : f.Value.GetRawText())
            ]))
            : [];

    private static DetailRow Row(string key, string value) => new(Loc.Get(key), [new DetailValue(value)]);

    // Only https addresses can be pressed, see LinkLauncher.
    private static DetailValue Link(string url, string text) => new(text,
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? url : null);

    private static IEnumerable<DetailValue> Values(FieldValue field)
    {
        IEnumerable<JsonElement> items =
            field.Definition.Multiple ? field.Value.EnumerateArray() : [field.Value];
        foreach (var item in items)
            yield return field.Definition.Type switch
            {
                FieldType.Link when item.TryGetProperty("url", out var url) && url.GetString() is { } address =>
                    Link(address, item.TryGetProperty("label", out var label) && label.GetString() is { } named
                        ? named
                        : address),
                FieldType.Boolean => new DetailValue(Loc.Get(
                    item.ValueKind == JsonValueKind.True ? "Details_Yes" : "Details_No")),
                FieldType.Number => new DetailValue(item.GetRawText()),
                _ => new DetailValue(item.ValueKind == JsonValueKind.String ? item.GetString()! : item.GetRawText()),
            };
    }
}