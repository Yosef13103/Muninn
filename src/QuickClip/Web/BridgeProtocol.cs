using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickClip.Web;

/// <summary>
/// BRIDGE-V1 envelope rules shared by every transport. The parser is strict:
/// exactly {v,id,method,params}, no unknown or duplicate properties, bounded sizes.
/// </summary>
internal static class BridgeProtocol
{
    public const int Version = 1;
    public const int MaxRequestBytes = 64 * 1024;
    public const int MaxIdLength = 80;
    public const int MaxMethodLength = 64;
    public const string CancelMethod = "request.cancel";

    /// <summary>Exact document allowed to talk to the bridge; no query, fragment or other path.</summary>
    public const string Host = "muninn.local";
    public const string Origin = "https://" + Host;
    public const string Document = Origin + "/index.html";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
        MaxDepth = 16,
    };

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 16,
    };

    public static bool IsAllowedSource(string? source) =>
        string.Equals(source, Document, StringComparison.Ordinal);

    public static bool IsValidId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength) return false;
        foreach (char c in id)
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')) return false;
        return true;
    }

    private static bool IsValidMethodName(string method)
    {
        if (method.Length is 0 or > MaxMethodLength) return false;
        foreach (char c in method)
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.')) return false;
        return true;
    }

    /// <summary>
    /// Parses one request. On failure <paramref name="error"/> is set and
    /// <paramref name="replyId"/> is the id to answer, or null when the
    /// message is too malformed to address a reply safely.
    /// </summary>
    public static bool TryParse(string json, out BridgeRequest? request, out BridgeError? error, out string? replyId)
    {
        request = null;
        error = null;
        replyId = null;
        if (json is null || Encoding.UTF8.GetByteCount(json) > MaxRequestBytes)
        {
            error = BridgeError.InvalidRequest("Request is too large.");
            return false;
        }
        JsonDocument document;
        try { document = JsonDocument.Parse(json, ParseOptions); }
        catch (JsonException)
        {
            error = BridgeError.InvalidRequest("Request is not valid JSON.");
            return false;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = BridgeError.InvalidRequest("Request must be an object.");
                return false;
            }
            JsonElement? v = null, id = null, method = null, parameters = null;
            foreach (var property in root.EnumerateObject())
            {
                ref JsonElement? slot = ref v;
                switch (property.Name)
                {
                    case "v": slot = ref v; break;
                    case "id": slot = ref id; break;
                    case "method": slot = ref method; break;
                    case "params": slot = ref parameters; break;
                    default:
                        error = BridgeError.InvalidRequest("Request has an unknown property.");
                        replyId = PeekId(root);
                        return false;
                }
                if (slot.HasValue)
                {
                    error = BridgeError.InvalidRequest("Request has a duplicate property.");
                    replyId = null; // ambiguous id: do not answer either copy
                    return false;
                }
                slot = property.Value;
            }
            if (id is not { ValueKind: JsonValueKind.String } || !IsValidId(id.Value.GetString()))
            {
                error = BridgeError.InvalidRequest("Request id is missing or invalid.");
                return false;
            }
            replyId = id.Value.GetString();
            if (v is not { ValueKind: JsonValueKind.Number } || !v.Value.TryGetInt32(out int version) || version != Version)
            {
                error = BridgeError.InvalidRequest("Unsupported protocol version.");
                return false;
            }
            if (method is not { ValueKind: JsonValueKind.String } || method.Value.GetString() is not { } name || !IsValidMethodName(name))
            {
                error = BridgeError.InvalidRequest("Request method is missing or invalid.");
                return false;
            }
            if (parameters is not { ValueKind: JsonValueKind.Object })
            {
                error = BridgeError.InvalidRequest("Request params must be an object.");
                return false;
            }
            if (!HasUniqueProperties(parameters.Value, 0))
            {
                error = BridgeError.InvalidParams("Request params contain duplicate properties.");
                return false;
            }
            request = new BridgeRequest(replyId!, name, parameters.Value.Clone());
            return true;
        }
    }

    private static string? PeekId(JsonElement root)
    {
        string? found = null;
        foreach (var property in root.EnumerateObject())
            if (property.Name == "id")
            {
                if (found != null) return null;
                found = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                if (found == null) return null;
            }
        return IsValidId(found) ? found : null;
    }

    private static bool HasUniqueProperties(JsonElement element, int depth)
    {
        if (depth > 8) return false;
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                    if (!names.Add(property.Name) || !HasUniqueProperties(property.Value, depth + 1)) return false;
                return true;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    if (!HasUniqueProperties(item, depth + 1)) return false;
                return true;
            default:
                return true;
        }
    }

    public static string Success(string id, object result) =>
        JsonSerializer.Serialize(new SuccessEnvelope(Version, id, true, result), Json);

    public static string Failure(string id, BridgeError error) =>
        JsonSerializer.Serialize(new FailureEnvelope(Version, id, false, new(error.Code, error.Message)), Json);

    public static string Event(string name, long revision, object data) =>
        JsonSerializer.Serialize(new EventEnvelope(Version, name, revision, data), Json);

    private sealed record SuccessEnvelope(int V, string Id, bool Ok, object Result);
    private sealed record FailureEnvelope(int V, string Id, bool Ok, ErrorBody Error);
    private sealed record ErrorBody(string Code, string Message);
    private sealed record EventEnvelope(int V, string Event, long Revision, object Data);
}

internal sealed record BridgeRequest(string Id, string Method, JsonElement Params);

/// <summary>Sanitized error: fixed codes and short messages, never exception text, stacks or paths.</summary>
internal sealed record BridgeError(string Code, string Message)
{
    public static BridgeError InvalidRequest(string message) => new("invalid_request", message);
    public static BridgeError InvalidParams(string message) => new("invalid_params", message);
    public static BridgeError UnsupportedMethod() => new("unsupported_method", "Method is not supported.");
    public static BridgeError DuplicateId() => new("duplicate_id", "Request id was already used.");
    public static BridgeError TooManyRequests() => new("too_many_requests", "Too many outstanding requests.");
    public static BridgeError Cancelled() => new("cancelled", "Request was cancelled.");
    public static BridgeError NotFound() => new("not_found", "No pending request has that id.");
    public static BridgeError Unavailable(string message) => new("unavailable", message);
    public static BridgeError Closed() => new("closed", "The window is closing.");
    public static BridgeError Internal() => new("internal", "The request failed.");
}

/// <summary>Thrown by handlers to return a specific sanitized error.</summary>
internal sealed class BridgeException(BridgeError error) : Exception(error.Message)
{
    public BridgeError Error { get; } = error;
}

/// <summary>Strict reader for one method's params object.</summary>
internal readonly struct BridgeParams
{
    private readonly JsonElement _element;
    private readonly HashSet<string> _allowed;

    public BridgeParams(JsonElement element, params string[] allowed)
    {
        _element = element;
        _allowed = new(allowed, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!_allowed.Contains(property.Name))
                throw new BridgeException(BridgeError.InvalidParams("Unknown parameter."));
    }

    private JsonElement? Get(string name) =>
        _element.TryGetProperty(name, out var value) ? value : null;

    public int Int(string name, int min, int max, int? fallback = null)
    {
        if (Get(name) is not { } value)
            return fallback ?? throw new BridgeException(BridgeError.InvalidParams($"Missing {name}."));
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int result) || result < min || result > max)
            throw new BridgeException(BridgeError.InvalidParams($"Invalid {name}."));
        return result;
    }

    public string String(string name, int maxLength, string? fallback = null)
    {
        if (Get(name) is not { } value)
            return fallback ?? throw new BridgeException(BridgeError.InvalidParams($"Missing {name}."));
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text || text.Length > maxLength)
            throw new BridgeException(BridgeError.InvalidParams($"Invalid {name}."));
        return text;
    }

    public bool Bool(string name, bool? fallback = null)
    {
        if (Get(name) is not { } value)
            return fallback ?? throw new BridgeException(BridgeError.InvalidParams($"Missing {name}."));
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new BridgeException(BridgeError.InvalidParams($"Invalid {name}.")),
        };
    }

    public static void Empty(JsonElement element) => _ = new BridgeParams(element);
}
