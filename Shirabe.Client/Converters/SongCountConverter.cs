using System.Globalization;

using Avalonia.Data.Converters;

using Shirabe.Client.Localization;

namespace Shirabe.Client.Converters;

/// <summary>"Songs: 12" for a number of songs, in the app's language.</summary>
public sealed class SongCountConverter : IValueConverter
{
    public static readonly SongCountConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int count ? Loc.Get("Albums_SongCount", count) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}