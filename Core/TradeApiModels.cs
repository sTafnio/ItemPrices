using System.Text.Json;
using System.Text.Json.Serialization;

namespace ItemPrices.Core;

/// <summary>
/// API response models for the PoE Trade API.
/// </summary>
/// <summary><c>GET api/trade[2]/data/leagues</c>: every active league, across realms.</summary>
public sealed record LeaguesResponse(List<LeagueEntry>? Result);

/// <param name="Id">The exact (case-sensitive) name the API and config use.</param>
/// <param name="Realm">"pc", "xbox", "sony" for PoE1; "poe2" for PoE2.</param>
public sealed record LeagueEntry(string? Id, string? Realm, string? Text);

public sealed record SearchResponse(
    string? Id,
    List<string>? Result,
    int Total
);

public sealed record FetchResponse(
    ResultItem[]? Result
);

/// <summary>
/// Outcome of a fetch request, distinguishing a hard request failure from a
/// successful-but-empty response so callers don't conflate "blocked" with "nothing here".
/// </summary>
public enum FetchStatus
{
    /// <summary>The request succeeded and returned at least one item.</summary>
    Success,
    /// <summary>The request succeeded but the server returned no items.</summary>
    Empty,
    /// <summary>The request failed (HTTP error, block, timeout, or unparseable body).</summary>
    Failed
}

/// <summary>
/// Discriminated fetch result. <see cref="Items"/> is only populated for <see cref="FetchStatus.Success"/>.
/// </summary>
public readonly record struct FetchResult(FetchStatus Status, IReadOnlyList<ResultItem> Items)
{
    public static readonly FetchResult Empty = new(FetchStatus.Empty, []);
    public static readonly FetchResult Failed = new(FetchStatus.Failed, []);
    public static FetchResult FromItems(IReadOnlyList<ResultItem> items) =>
        items.Count == 0 ? Empty : new FetchResult(FetchStatus.Success, items);
}

public sealed record ResultItem(
    string Id,
    ItemData Item,
    ListingData Listing
);

public sealed record ItemData(
    string? Name,
    string? TypeLine,
    ItemMod[]? ExplicitMods,
    bool Verified,
    ItemExtended? Extended = null,
    ItemMod[]? ImplicitMods = null,
    ItemMod[]? EnchantMods = null
)
{
    /// <summary>
    /// Rendered text of every explicit, implicit and enchant mod line. Some uniques carry their
    /// variation outside <c>explicitMods</c> (PoE2 Megalomaniac's notables arrive as enchants),
    /// so text-based matching must look at all of them.
    /// </summary>
    public IEnumerable<string> AllModTexts()
    {
        foreach (var group in new[] { ExplicitMods, ImplicitMods, EnchantMods })
        {
            if (group is null) continue;
            foreach (var mod in group)
            {
                if (mod.Description is { Length: > 0 } text) yield return text;
            }
        }
    }

    /// <summary>
    /// The exact set of trade stat IDs present on this item, taken from the API's own
    /// <c>extended.hashes</c> data (e.g. "explicit.stat_40907696"). This is authoritative —
    /// it is what the item actually has, so matching by these IDs avoids re-parsing mod text.
    /// Returns empty if the response carried no hash data (caller should fall back to text).
    /// </summary>
    public IReadOnlyList<string> StatIds()
    {
        var hashes = Extended?.Hashes;
        if (hashes is null || hashes.Count == 0) return [];

        var ids = new List<string>();
        foreach (var group in hashes.Values)
        {
            if (group is null) continue;
            foreach (var entry in group)
            {
                // Each entry is a [ "explicit.stat_x", [magnitudeIndices] ] tuple.
                if (entry.ValueKind != JsonValueKind.Array) continue;
                var e = entry.EnumerateArray();
                if (!e.MoveNext()) continue;
                if (e.Current.ValueKind == JsonValueKind.String &&
                    e.Current.GetString() is { Length: > 0 } statId)
                {
                    ids.Add(statId);
                }
            }
        }
        return ids;
    }
}

/// <summary>
/// One mod line of a fetched item. The trade API has sent these both as plain strings
/// (pre-2026-07 and again since Allflame league) and as objects whose <c>description</c>
/// carries the rendered text (Mirage league); the converter accepts either so a format flip
/// doesn't break fetch deserialization. The object form's hash/magnitude fields are left
/// unmodeled: stat identity comes from <c>extended.hashes</c> (see <see cref="ItemData.StatIds"/>).
/// </summary>
[JsonConverter(typeof(ItemModConverter))]
public sealed record ItemMod(string? Description);

/// <summary>Reads an <see cref="ItemMod"/> from either a JSON string or a {description, ...} object.</summary>
public sealed class ItemModConverter : JsonConverter<ItemMod>
{
    public override ItemMod Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new ItemMod(reader.GetString());
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            string? description = null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var isDescription = reader.ValueTextEquals("description");
                reader.Read();
                if (isDescription && reader.TokenType == JsonTokenType.String)
                {
                    description = reader.GetString();
                }
                else
                {
                    reader.Skip();
                }
            }
            return new ItemMod(description);
        }

        reader.Skip();
        return new ItemMod(null);
    }

    public override void Write(Utf8JsonWriter writer, ItemMod value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Description);
}

/// <summary>
/// The <c>extended</c> block of a fetched item. <c>hashes</c> is keyed by mod kind
/// ("explicit", "implicit", "enchant", ...); each value is a list of [statId, [indices]] tuples.
/// </summary>
public sealed record ItemExtended(
    Dictionary<string, List<JsonElement>>? Hashes
);

public sealed record ListingData(
    PriceData? Price,
    string? Whisper
);

public sealed record PriceData(
    string Currency,
    decimal Amount
);
