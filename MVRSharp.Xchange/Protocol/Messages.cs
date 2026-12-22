using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MVRSharp.Xchange.Protocol;

/// <summary>
/// The JSON messages. Reading is lenient, because applications differ in how they write UUIDs, lists and optional fields.
/// </summary>
internal static class Messages
{
    public const string Join = "MVR_JOIN";
    public const string Leave = "MVR_LEAVE";
    public const string Commit = "MVR_COMMIT";
    public const string Request = "MVR_REQUEST";
    public const string NewSessionHost = "MVR_NEW_SESSION_HOST";
    public const string ReplySuffix = "_RET";

    private static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ---- Writing --------------------------------------------------------------------------------------------------

    public static byte[] ToBytes(JsonObject message) => JsonSerializer.SerializeToUtf8Bytes(message, WriteOptions);

    public static JsonObject CreateJoin(MvrStation station, IEnumerable<MvrCommit> commits, bool isReply)
    {
        var message = new JsonObject { ["Type"] = isReply ? Join + ReplySuffix : Join };
        if (isReply)
        {
            message["OK"] = true;
            message["Message"] = "";
        }

        message["Provider"] = station.Provider;
        message["StationName"] = station.Name;
        message["verMajor"] = station.Version.Major;
        message["verMinor"] = station.Version.Minor;
        message["StationUUID"] = Format(station.Uuid);
        message["Commits"] = new JsonArray(commits.Select(c => (JsonNode)CreateCommit(c)).ToArray());
        return message;
    }

    /// <summary>The spec names the field FromStationUUID, its example StationUUID; applications look for either.</summary>
    public static JsonObject CreateLeave(Guid station) => new()
    {
        ["Type"] = Leave,
        ["FromStationUUID"] = Format(station),
        ["StationUUID"] = Format(station)
    };

    public static JsonObject CreateCommit(MvrCommit commit) => new()
    {
        ["Type"] = Commit,
        ["verMajor"] = commit.Version.Major,
        ["verMinor"] = commit.Version.Minor,
        ["FileSize"] = commit.FileSize,
        ["FileUUID"] = Format(commit.FileUuid),
        ["StationUUID"] = Format(commit.StationUuid),
        ["ForStationsUUID"] = new JsonArray(commit.ForStations.Select(s => (JsonNode)Format(s)).ToArray()),
        ["Comment"] = commit.Comment,
        ["FileName"] = commit.FileName
    };

    public static JsonObject CreateRequest(Guid? file, Guid? station) => new()
    {
        ["Type"] = Request,
        ["FileUUID"] = file == null ? "" : Format(file.Value),
        ["FromStationUUID"] = station == null ? new JsonArray() : new JsonArray(Format(station.Value))
    };

    public static JsonObject CreateNewSessionHost(string serviceName, string serviceUrl) => new()
    {
        ["Type"] = NewSessionHost,
        ["ServiceName"] = serviceName,
        ["ServiceURL"] = serviceUrl
    };

    public static JsonObject CreateReply(string type, bool ok, string message = "") => new()
    {
        ["Type"] = type + ReplySuffix,
        ["OK"] = ok,
        ["Message"] = message
    };

    private static string Format(Guid uuid) => uuid.ToString("D").ToUpperInvariant();

    // ---- Reading --------------------------------------------------------------------------------------------------

    public static JsonObject Parse(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var node = JsonNode.Parse(utf8, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (node is JsonObject message)
            {
                _ = message.Count; // builds the dictionary, which reports duplicate keys here instead of later
                return message;
            }
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            throw new MvrXchangeException("A message is not valid JSON.", e);
        }

        throw new MvrXchangeException("A message is not a JSON object.");
    }

    public static string Type(JsonObject message) => Text(message, "Type").Trim();

    public static bool IsOk(JsonObject message) => message["OK"] is JsonValue value && (value.TryGetValue(out bool ok) ? ok : value.ToString().Equals("true", StringComparison.OrdinalIgnoreCase));

    public static string Text(JsonObject message, string name) => message[name] is JsonValue value ? value.ToString() : "";

    public static Guid? Uuid(JsonObject message, string name) => ParseUuid(message[name]);

    /// <summary>A list of UUIDs, or a single one.</summary>
    public static List<Guid> Uuids(JsonObject message, string name)
    {
        var nodes = message[name] is JsonArray array ? array.AsEnumerable() : [message[name]];
        return nodes.Select(ParseUuid).OfType<Guid>().ToList();
    }

    private static Guid? ParseUuid(JsonNode? node) =>
        node is JsonValue value && Guid.TryParse(value.ToString(), out var uuid) && uuid != Guid.Empty ? uuid : null;

    private static long Number(JsonObject message, string name) => long.TryParse(Text(message, name), out var number) && number > 0 ? number : 0;

    private static Version ReadVersion(JsonObject message) =>
        new((int)Math.Min(Number(message, "verMajor"), int.MaxValue), (int)Math.Min(Number(message, "verMinor"), int.MaxValue));

    public static MvrStation ReadStation(JsonObject message)
    {
        var uuid = Uuid(message, "StationUUID") ?? throw new MvrXchangeException("The station did not send its UUID.");
        return new MvrStation(uuid, Text(message, "StationName"), Text(message, "Provider"), ReadVersion(message));
    }

    public static List<MvrCommit> ReadCommits(JsonObject message, Guid station) =>
        message["Commits"] is JsonArray commits
            ? commits.OfType<JsonObject>().Select(c => ReadCommit(c, station)).OfType<MvrCommit>().ToList()
            : [];

    /// <param name="station">The sender, used when the commit does not name a station.</param>
    public static MvrCommit? ReadCommit(JsonObject message, Guid? station)
    {
        var owner = Uuid(message, "StationUUID") ?? station;
        if (Uuid(message, "FileUUID") is not { } file || owner == null) return null;
        return new MvrCommit
        {
            FileUuid = file,
            StationUuid = owner.Value,
            FileSize = Number(message, "FileSize"),
            Comment = Text(message, "Comment"),
            FileName = SafeFileName(Text(message, "FileName")),
            Version = ReadVersion(message),
            ForStations = Uuids(message, "ForStationsUUID")
        };
    }

    /// <summary>Removes folders and characters that are not allowed in file names on any system.</summary>
    internal static string SafeFileName(string name)
    {
        var last = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        var safe = string.Concat(last.Select(c => c < ' ' || ":*?\"<>|".Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        return safe.Length > 200 ? safe[^200..] : safe;
    }
}

/// <summary>An answer: either a JSON message or the content of a file.</summary>
internal readonly record struct Reply(JsonObject? Message, byte[]? File)
{
    public static implicit operator Reply(JsonObject message) => new(message, null);
    public static implicit operator Reply(byte[] file) => new(null, file);
}
