using CommunityToolkit.Mvvm.ComponentModel;

namespace Shirabe.Client.ViewModels;

/// <summary>A playlist as the sidebar lists it.</summary>
public sealed partial class SidebarPlaylist(Guid id, string name, string? artworkPath = null) : ObservableObject
{
    public Guid Id => id;

    public string Name => name;

    public string? ArtworkPath => artworkPath;

    /// <summary>This playlist is the page being shown.</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}