using System.Text.Encodings.Web;
using System.Text.Json;

using Shirabe.Plugins;

namespace Shirabe.PluginHost.Ipc;

/// <summary>
/// The private protocol between Shirabe and its plugin runner. Both ship together, so it has no compatibility rules: the
/// runner's first message names <see cref="Version"/> and anything else is refused.
/// </summary>
internal static class Wire
{
    public const int Version = 1;

    /// <summary>The largest frame accepted from a runner, which runs a plugin and is not trusted.</summary>
    public const int MaxFromRunner = 1024 * 1024;

    /// <summary>The largest frame Shirabe sends; the queue of a large library does not fit <see cref="MaxFromRunner"/>.</summary>
    public const int MaxFromHost = 64 * 1024 * 1024;

    /// <summary>Calls of a runner that Shirabe works on at once; a runner that goes beyond is stopped.</summary>
    public const int MaxRunnerCalls = 64;

    /// <summary>What the runner allows itself, below the limit, so that an ordinary plugin never reaches it.</summary>
    public const int RunnerCallSlots = 32;

    /// <summary>The largest body of a plugin's web request.</summary>
    public const int MaxRequestBody = 512 * 1024;

    /// <summary>The largest piece of a web answer's body passed at once.</summary>
    public const int HttpChunk = 64 * 1024;

    /// <summary>Web answers of a plugin that Shirabe keeps at once, counting the requests still being sent.</summary>
    public const int MaxOpenResponses = 16;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Not for HTML: the default would write every Japanese character of a song's title or lyrics as six bytes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 32,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>A body that must be there.</summary>
    /// <exception cref="ProtocolException">It is missing or is not a <typeparamref name="T"/>.</exception>
    public static T Read<T>(JsonElement body) where T : notnull =>
        ReadOptional<T>(body) ?? throw new ProtocolException($"A {typeof(T).Name} is missing.");

    /// <exception cref="ProtocolException">The body is not a <typeparamref name="T"/>.</exception>
    public static T? ReadOptional<T>(JsonElement body)
    {
        if (body.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return default;

        try
        {
            return body.Deserialize<T>(Json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            throw new ProtocolException($"A {typeof(T).Name} could not be read: {ex.Message}");
        }
    }

    /// <summary>The results that fit one frame from a runner together, in their order; one that does not fit is left out.</summary>
    public static List<MetadataCandidate> Fit(IEnumerable<MetadataCandidate> candidates, out int leftOut)
    {
        var size = 1024; // the envelope around them
        var fit = new List<MetadataCandidate>();
        leftOut = 0;
        foreach (var candidate in candidates)
        {
            var added = JsonSerializer.SerializeToUtf8Bytes(candidate, Json).Length + 1;
            if (added > MaxFromRunner - size)
            {
                leftOut++;
                continue;
            }

            size += added;
            fit.Add(candidate);
        }

        return fit;
    }
}

/// <summary>The bodies of the messages that are not types of the plugin contract.</summary>
internal sealed record HelloBody(int Protocol);

internal sealed record InitBody(string PluginId, string DataFolder, string[] Granted, string Language);

internal sealed record StartBody(string EntryPath);

internal sealed record GrantedBody(string[] Granted);

internal sealed record TextBody(string Text);

internal sealed record RegisterBody(string Kind, int Index);

internal sealed record FindBody(int Provider, TrackInfo Track);

internal sealed record SeekBody(TimeSpan Position);

internal sealed record VolumeBody(double Volume);

internal sealed record EntryBody(string EntryId, int Index = 0);

internal sealed record KeyBody(string Key);

internal sealed record DeclareBody(SettingField[] Fields);

internal sealed record SecretBody(string Name, string? Secret = null);

internal sealed record HttpHeader(string Name, string Value);

internal sealed record HttpSendBody(string Method, string Url, HttpHeader[] Headers, HttpHeader[] ContentHeaders, byte[]? Content);

/// <param name="Response">The number Shirabe keeps the answer under, for reading and closing it.</param>
/// <param name="Url">The address that answered, after redirects.</param>
internal sealed record HttpResponseBody(long Response, int Status, string? Reason, string Version, string Url,
    HttpHeader[] Headers, HttpHeader[] ContentHeaders);

internal sealed record HttpIdBody(long Response);

/// <summary>
/// An error as it crosses the pipe: one of a few kinds, never a serialized exception type. The receiving side makes an
/// exception of its own from it.
/// </summary>
internal sealed record ErrorBody(string Code, string Message, string? Permission = null)
{
    private const int MaxMessage = 4000;

    public static ErrorBody From(Exception exception)
    {
        var message = exception.Message.Length <= MaxMessage ? exception.Message : exception.Message[..MaxMessage];
        return exception switch
        {
            PermissionDeniedException denied => new("permission", message, denied.Permission),
            ArgumentException => new("argument", message),
            InvalidOperationException => new("invalid", message),
            NotSupportedException => new("unsupported", message),
            HttpRequestException => new("http", message),
            OperationCanceledException => new("cancelled", message),
            _ => new("other", message),
        };
    }

    public Exception ToException() => Code switch
    {
        "permission" when Permission is not null => new PermissionDeniedException(Permission),
        "argument" => new ArgumentException(Message),
        "invalid" => new InvalidOperationException(Message),
        "unsupported" => new NotSupportedException(Message),
        "http" => new HttpRequestException(Message),
        "cancelled" => new OperationCanceledException(Message),
        _ => new RemoteException(Message),
    };
}

/// <summary>The other side failed in a way that has no kind of its own.</summary>
internal sealed class RemoteException(string message) : Exception(message);