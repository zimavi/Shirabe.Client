using System.Security.Cryptography;
using System.Text.Json;

namespace Shirabe.Rooms;

/// <summary>Someone who was let into a room, or shut out of it, known by their identity key.</summary>
/// <param name="Permission">What the host set for this friend; null: the room's default.</param>
public sealed record Friend(string Nickname, string? PictureHash, bool Blocked, RoomPermission? Permission = null);

/// <summary>
/// The people this user has met in rooms and their pictures, kept in one folder. Not thread safe.
/// </summary>
public sealed class FriendList
{
    private readonly string _file;
    private readonly string _pictures;
    private readonly Dictionary<string, Friend> _friends = [];

    public FriendList(string folder)
    {
        _file = Path.Combine(folder, "friends.json");
        _pictures = Path.Combine(folder, "pictures");
        Directory.CreateDirectory(_pictures);
        if (!File.Exists(_file)) return;

        try
        {
            _friends = JsonSerializer.Deserialize<Dictionary<string, Friend>>(File.ReadAllBytes(_file)) ?? [];
        }
        catch (JsonException)
        {
            // Kept beside, not overwritten: it holds who is blocked.
            File.Move(_file, _file + ".broken", overwrite: true);
        }
    }

    public Friend? Find(string keyId) => _friends.GetValueOrDefault(keyId);

    public void Remember(string keyId, string nickname, string? pictureHash)
    {
        var old = Find(keyId);
        var friend = new Friend(nickname, pictureHash, old?.Blocked ?? false, old?.Permission);
        if (old == friend) return;
        _friends[keyId] = friend;
        Save();
    }

    public void Block(string keyId, bool blocked = true)
    {
        if (Find(keyId) is not { } friend) return;
        _friends[keyId] = friend with { Blocked = blocked };
        Save();
    }

    public void SetPermission(string keyId, RoomPermission level)
    {
        if (Find(keyId) is not { } friend) return;
        _friends[keyId] = friend with { Permission = level };
        Save();
    }

    public static string HashOf(byte[] picture) => Convert.ToHexStringLower(SHA256.HashData(picture));

    public byte[]? Picture(string? hash) =>
        PathOf(hash) is { } path && File.Exists(path) ? File.ReadAllBytes(path) : null;

    /// <summary>Keeps a picture; false if it is not the one the hash names.</summary>
    public bool SavePicture(string hash, byte[] image)
    {
        if (image.Length > RoomLimits.MaxPictureBytes || HashOf(image) != hash || PathOf(hash) is not { } path)
            return false;

        File.WriteAllBytes(path, image);
        return true;
    }

    // A hash comes from another computer and names a file here.
    private string? PathOf(string? hash) =>
        hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower) ? Path.Combine(_pictures, hash) : null;

    private void Save()
    {
        var next = _file + ".new";
        File.WriteAllBytes(next, JsonSerializer.SerializeToUtf8Bytes(_friends));
        File.Move(next, _file, overwrite: true);
    }
}