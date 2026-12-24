using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dashboard.Api.Services;

/// <summary>
/// Shared normalization, RowKey validation, and sorting helpers ensuring parity across
/// <see cref="TableStorageUserItemsRepository"/> and <see cref="InMemoryUserItemsRepository"/>.
/// </summary>
internal static class UserItemStorageHelper
{
    public const int MaxRowKeyChars = 512;
    public const int MaxPayloadChars =
        TableStorageUserItemsRepository.MaxChunkChars * TableStorageUserItemsRepository.MaxChunkCount;

    public static string NormalizeDocumentJson(
        string partitionKey,
        JsonElement item,
        out string id,
        out string updatedAtUtc)
    {
        var node = JsonNode.Parse(item.GetRawText()) as JsonObject
                   ?? throw new ArgumentException("Document payload must be a JSON object.", nameof(item));

        if (node["id"] is JsonValue idVal &&
            idVal.TryGetValue<string>(out var existingId) &&
            !string.IsNullOrWhiteSpace(existingId))
        {
            id = existingId;
        }
        else
        {
            id = Guid.NewGuid().ToString("N");
            node["id"] = id;
        }

        ValidateRowKey(id);

        updatedAtUtc = DateTimeOffset.UtcNow.ToString("O");
        node["partitionKey"] = partitionKey;
        node["updatedAtUtc"] = updatedAtUtc;

        var normalizedJson = node.ToJsonString();
        ValidatePayloadLength(normalizedJson, nameof(item));
        return normalizedJson;
    }

    public static void ValidatePayloadLength(string json, string paramName)
    {
        if (json.Length > MaxPayloadChars)
        {
            throw new ArgumentException(
                $"Document payload length ({json.Length} chars) exceeds Azure Table Storage limit of {MaxPayloadChars} chars.",
                paramName);
        }
    }

    public static void ValidateRowKey(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("Item id cannot be null or whitespace.", nameof(id));
        }

        if (id.Length > MaxRowKeyChars)
        {
            throw new ArgumentException(
                $"Item id length ({id.Length} chars) exceeds Azure Table Storage RowKey limit of {MaxRowKeyChars} chars.",
                nameof(id));
        }

        foreach (var ch in id)
        {
            if (ch is '/' or '\\' or '#' or '?' || ch <= '\u001F' || (ch >= '\u007F' && ch <= '\u009F'))
            {
                throw new ArgumentException(
                    $"Item id '{id}' contains characters not allowed in Azure Table Storage RowKeys ('/', '\\', '#', '?', or control characters).",
                    nameof(id));
            }
        }
    }

    public static IReadOnlyList<JsonElement> OrderItems(IEnumerable<JsonElement> items) =>
        items
            .OrderBy(el => el.TryGetProperty("sortOrder", out var sortProp) && sortProp.TryGetInt32(out var sortVal)
                ? sortVal
                : int.MaxValue)
            .ThenByDescending(
                el => el.TryGetProperty("updatedAtUtc", out var updatedProp) && updatedProp.ValueKind == JsonValueKind.String
                    ? updatedProp.GetString()
                    : string.Empty,
                StringComparer.Ordinal)
            .ToList();

    public static JsonElement ParseClone(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
