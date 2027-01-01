using System.Globalization;
using System.Text;

namespace Shirabe.Rooms;

/// <summary>
/// The DHT's data format: whole numbers (<see cref="long"/>), byte strings (<c>byte[]</c>), lists and dictionaries.
/// What is read comes from strangers, so reading refuses anything odd with a <see cref="FormatException"/>.
/// </summary>
internal static class Bencode
{
    private const int MaxDepth = 8;

    public static byte[] Encode(object value)
    {
        var to = new MemoryStream();
        Write(value, to);
        return to.ToArray();
    }

    private static void Write(object value, MemoryStream to)
    {
        switch (value)
        {
            case long number:
                to.Write(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"i{number}e")));
                break;
            case string text:
                Write(Encoding.UTF8.GetBytes(text), to);
                break;
            case byte[] bytes:
                to.Write(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{bytes.Length}:")));
                to.Write(bytes);
                break;
            case IReadOnlyList<object> list:
                to.WriteByte((byte)'l');
                foreach (var item in list) Write(item, to);
                to.WriteByte((byte)'e');
                break;
            case Dictionary<string, object> map:
                to.WriteByte((byte)'d');
                foreach (var (key, item) in map.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    Write(key, to);
                    Write(item, to);
                }

                to.WriteByte((byte)'e');
                break;
            default:
                throw new ArgumentException($"Not a bencode value: {value.GetType()}", nameof(value));
        }
    }

    /// <summary>The whole of <paramref name="data"/> as one dictionary; null when it is anything else.</summary>
    public static Dictionary<string, object>? TryDecode(ReadOnlySpan<byte> data)
    {
        if (data is not [(byte)'d', .., (byte)'e']) return null;

        try
        {
            var at = 0;
            return Read(data, ref at, 0) is Dictionary<string, object> map && at == data.Length ? map : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static object Read(ReadOnlySpan<byte> data, ref int at, int depth)
    {
        if (depth > MaxDepth || at >= data.Length) throw new FormatException();

        switch (data[at])
        {
            case (byte)'i':
                at++;
                return Number(data, ref at, (byte)'e');
            case (byte)'l':
                {
                    var list = new List<object>();
                    for (at++; At(data, at) != 'e';) list.Add(Read(data, ref at, depth + 1));
                    at++;
                    return list;
                }
            case (byte)'d':
                {
                    var map = new Dictionary<string, object>(StringComparer.Ordinal);
                    for (at++; At(data, at) != 'e';)
                    {
                        if (Read(data, ref at, depth + 1) is not byte[] key) throw new FormatException();
                        // Byte for byte, so that any key survives.
                        map[Encoding.Latin1.GetString(key)] = Read(data, ref at, depth + 1);
                    }

                    at++;
                    return map;
                }
            default:
                {
                    var length = Number(data, ref at, (byte)':');
                    if (length < 0 || length > data.Length - at) throw new FormatException();
                    var bytes = data.Slice(at, (int)length).ToArray();
                    at += (int)length;
                    return bytes;
                }
        }
    }

    private static byte At(ReadOnlySpan<byte> data, int at) => at < data.Length ? data[at] : throw new FormatException();

    private static long Number(ReadOnlySpan<byte> data, ref int at, byte end)
    {
        var length = data[at..].IndexOf(end);
        if (length is <= 0 or > 20 ||
            !long.TryParse(data.Slice(at, length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                out var number)) throw new FormatException();

        at += length + 1;
        return number;
    }
}