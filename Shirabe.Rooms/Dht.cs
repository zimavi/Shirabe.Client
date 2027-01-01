using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Shirabe.Rooms;

/// <summary>
/// One room's entries in the BitTorrent DHT (BEP 5 and BEP 44): a few signed, encrypted texts, each in a named slot.
/// The keys come from the invite's secret, so only those with the link can find, read or write them.
/// </summary>
internal sealed class Dht
{
    // The most a node stores is 1000 bytes: nonce, text and tag.
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    public const int MaxText = 1000 - NonceBytes - TagBytes;

    private const int Closest = 8;
    private const int InFlight = 8;
    private const int MaxQueries = 80;
    private const int MaxKnown = 64;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);

    public static IReadOnlyList<string> BuiltIn { get; } =
        ["router.bittorrent.com:6881", "dht.transmissionbt.com:6881", "router.utorrent.com:6881"];

    /// <summary>A node close to one slot, with the token it wants back when something is put there.</summary>
    public sealed record Node(byte[] Id, IPEndPoint At, byte[] Token);

    public sealed record Entry(long Sequence, string Text);

    private readonly UdpMux _mux;
    private readonly IReadOnlyList<string> _bootstrap;
    private readonly byte[] _id = RandomNumberGenerator.GetBytes(20);
    private readonly byte[] _cipher;
    private readonly Ed25519PrivateKeyParameters _sign;
    private readonly byte[] _public;
    // Nodes that answered before: the next lookup starts from them.
    private readonly ConcurrentDictionary<IPEndPoint, byte[]> _known = new();
    private long _sequence;

    public Dht(UdpMux mux, byte[] secret, IReadOnlyList<string> bootstrap)
    {
        _mux = mux;
        _bootstrap = bootstrap;
        _cipher = Derive(secret, "dht-seal");
        _sign = new Ed25519PrivateKeyParameters(Derive(secret, "dht-sign"));
        _public = _sign.GeneratePublicKey().GetEncoded();
    }

    private static byte[] Derive(byte[] secret, string label) => HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32,
        info: Encoding.ASCII.GetBytes("shirabe-room-1 " + label));

    /// <summary>Walks towards a slot: the closest nodes that answer.</summary>
    public async Task<List<Node>> LookupAsync(string slot, CancellationToken stop)
    {
        var target = Target(Encoding.ASCII.GetBytes(slot));
        var distance = Comparer<byte[]>.Create((x, y) =>
        {
            for (var i = 0; i < 20; i++)
                if (x[i] != y[i])
                    return (x[i] ^ target[i]) - (y[i] ^ target[i]);
            return 0;
        });

        var candidates = _known.ToDictionary(k => k.Key, k => k.Value);
        var farthest = target.Select(b => (byte)~b).ToArray();
        foreach (var at in await ResolveAsync(stop).ConfigureAwait(false)) candidates.TryAdd(at, farthest);

        var asked = new HashSet<IPEndPoint>();
        var answered = new List<Node>();
        var waiting = new List<Task<(IPEndPoint At, Dictionary<string, object>? Reply)>>();
        while (!stop.IsCancellationRequested)
        {
            // Never waiting for a whole round: a silent node holds up one place only.
            foreach (var (at, id) in candidates.Where(c => !asked.Contains(c.Key)).OrderBy(c => c.Value, distance))
            {
                if (waiting.Count >= InFlight || asked.Count >= MaxQueries) break;
                // Enough answered, and what is left is no closer.
                if (answered.Count >= Closest &&
                    distance.Compare(id, answered.Select(n => n.Id).Order(distance).ElementAt(Closest - 1)) >= 0) break;

                asked.Add(at);
                waiting.Add(AskAsync(at));
            }

            if (waiting.Count == 0) break;

            var done = await Task.WhenAny(waiting).ConfigureAwait(false);
            waiting.Remove(done);
            var (from, reply) = await done.ConfigureAwait(false);
            if (reply?.GetValueOrDefault("id") is not byte[] { Length: 20 } node) continue;

            if (_known.Count < MaxKnown) _known[from] = node;
            if (reply.GetValueOrDefault("token") is byte[] token) answered.Add(new Node(node, from, token));
            foreach (var (at, id) in Nodes(reply)) candidates.TryAdd(at, id);
        }

        return answered.OrderBy(n => n.Id, distance).Take(Closest).ToList();

        async Task<(IPEndPoint, Dictionary<string, object>?)> AskAsync(IPEndPoint at) =>
            (at, await QueryAsync(at, "get", new() { ["target"] = target }).ConfigureAwait(false));
    }

    /// <summary>Stores a text in a slot; how many nodes took it.</summary>
    public async Task<int> PutAsync(string slot, string text, CancellationToken stop)
    {
        var salt = Encoding.ASCII.GetBytes(slot);
        var plain = Encoding.UTF8.GetBytes(text);
        if (plain.Length > MaxText) throw new ArgumentException("Too long for the DHT.", nameof(text));

        var nodes = await LookupAsync(slot, stop).ConfigureAwait(false);

        var value = new byte[NonceBytes + plain.Length + TagBytes];
        RandomNumberGenerator.Fill(value.AsSpan(0, NonceBytes));
        using (var aes = new AesGcm(_cipher, TagBytes))
            aes.Encrypt(value.AsSpan(0, NonceBytes), plain, value.AsSpan(NonceBytes, plain.Length),
                value.AsSpan(value.Length - TagBytes), salt);

        // Nodes keep the highest number. The time, so that a later writer of the same slot wins.
        var sequence = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Interlocked.Increment(ref _sequence));
        Interlocked.Exchange(ref _sequence, sequence);
        var signer = new Ed25519Signer();
        signer.Init(true, _sign);
        var message = Signed(salt, sequence, value);
        signer.BlockUpdate(message, 0, message.Length);
        var signature = signer.GenerateSignature();

        var stored = await Task.WhenAll(nodes.Select(n => QueryAsync(n.At, "put", new()
        {
            ["k"] = _public,
            ["salt"] = salt,
            ["seq"] = sequence,
            ["sig"] = signature,
            ["token"] = n.Token,
            ["v"] = value,
        }))).ConfigureAwait(false);
        return stored.Count(reply => reply is not null);
    }

    /// <summary>The newest text in a slot, as the given nodes have it; null when none holds a good one.</summary>
    public async Task<Entry?> ReadAsync(string slot, IReadOnlyList<Node> nodes)
    {
        var salt = Encoding.ASCII.GetBytes(slot);
        var target = Target(salt);
        var replies = await Task.WhenAll(nodes.Select(n => QueryAsync(n.At, "get", new() { ["target"] = target })))
            .ConfigureAwait(false);
        return replies.Select(reply => Open(reply, salt)).Where(e => e is not null).MaxBy(e => e!.Sequence);
    }

    private Entry? Open(Dictionary<string, object>? reply, byte[] salt)
    {
        if (reply?.GetValueOrDefault("v") is not byte[] { Length: >= NonceBytes + TagBytes and <= 1000 } value ||
            reply.GetValueOrDefault("sig") is not byte[] { Length: 64 } signature ||
            reply.GetValueOrDefault("seq") is not long sequence) return null;

        var verifier = new Ed25519Signer();
        verifier.Init(false, _sign.GeneratePublicKey());
        var message = Signed(salt, sequence, value);
        verifier.BlockUpdate(message, 0, message.Length);
        if (!verifier.VerifySignature(signature)) return null;

        var plain = new byte[value.Length - NonceBytes - TagBytes];
        try
        {
            using var aes = new AesGcm(_cipher, TagBytes);
            aes.Decrypt(value.AsSpan(0, NonceBytes), value.AsSpan(NonceBytes, plain.Length),
                value.AsSpan(value.Length - TagBytes), plain, salt);
        }
        catch (CryptographicException)
        {
            return null;
        }

        return new Entry(sequence, Encoding.UTF8.GetString(plain));
    }

    private byte[] Target(byte[] salt) => SHA1.HashData([.. _public, .. salt]);

    private static byte[] Signed(byte[] salt, long sequence, byte[] value) =>
    [
        .. Encoding.ASCII.GetBytes($"4:salt{salt.Length}:"), .. salt,
        .. Encoding.ASCII.GetBytes($"3:seqi{sequence}e1:v"), .. Bencode.Encode(value),
    ];

    private async Task<Dictionary<string, object>?> QueryAsync(IPEndPoint to, string name,
        Dictionary<string, object> arguments)
    {
        arguments["id"] = _id;
        var transaction = RandomNumberGenerator.GetBytes(4);
        var packet = Bencode.Encode(new Dictionary<string, object>
        {
            ["a"] = arguments,
            ["q"] = name,
            ["t"] = transaction,
            ["y"] = "q",
        });
        var answer = await _mux.AskDhtAsync(transaction, packet, to, Patience).ConfigureAwait(false);
        return answer?.GetValueOrDefault("r") as Dictionary<string, object>;
    }

    private static IEnumerable<(IPEndPoint, byte[])> Nodes(Dictionary<string, object> reply)
    {
        if (reply.GetValueOrDefault("nodes") is not byte[] nodes) yield break;

        for (var i = 0; i + 26 <= nodes.Length; i += 26)
        {
            var port = BinaryPrimitives.ReadUInt16BigEndian(nodes.AsSpan(i + 24));
            var address = new IPAddress(nodes.AsSpan(i + 20, 4));
            if (port != 0 && address.GetAddressBytes()[0] is > 0 and < 224)
                yield return (new IPEndPoint(address, port), nodes[i..(i + 20)]);
        }
    }

    private async Task<IPEndPoint[]> ResolveAsync(CancellationToken stop)
    {
        var found = await Task.WhenAll(_bootstrap.Select(async name =>
        {
            if (Stun.Parse(name) is not var (host, port)) return null;

            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, stop)
                    .WaitAsync(TimeSpan.FromSeconds(3), stop).ConfigureAwait(false);
                return addresses.Length > 0 ? new IPEndPoint(addresses[0], port) : null;
            }
            catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException)
            {
                return null;
            }
        })).ConfigureAwait(false);
        return found.OfType<IPEndPoint>().ToArray();
    }
}