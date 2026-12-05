using ItemPrices.Core;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ItemPrices.Items;

namespace ItemPrices.Services;

public interface IPoeNinjaService
{
    Task<CurrencyRates> GetCurrencyRatesAsync(string league, GameVersion version = GameVersion.Poe1);

    Task<List<FoulbornOverviewGroup>> GetFoulbornOverviewAsync(
        string league,
        GameVersion version = GameVersion.Poe1,
        IEnumerable<string>? types = null);
}

/// <param name="proxy">The WireGuard tunnel's SOCKS5 proxy, or null to connect directly.</param>
public sealed class PoeNinjaService(PoEApiConfig config, IWebProxy? proxy = null) : IPoeNinjaService
{
    private readonly HttpClient _client = CreateClient(config, proxy);

    private static HttpClient CreateClient(PoEApiConfig config, IWebProxy? proxy)
    {
        // Force IPv4 to avoid VPN/IPv6 routing issues (Error 10049)
        var handler = new SocketsHttpHandler
        {
            Proxy = proxy,
            UseProxy = true,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectCallback = Ipv4Connect.CallbackAsync
        };

        var client = new HttpClient(handler);
        client.DefaultRequestHeaders.Add("User-Agent", config.UserAgent);
        client.DefaultRequestHeaders.Add("Accept", "application/json");
        return client;
    }

    public async Task<CurrencyRates> GetCurrencyRatesAsync(string league, GameVersion version = GameVersion.Poe1)
    {
        var rates = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        string? url = null;

        try
        {
            url = version switch
            {
                GameVersion.Poe1 => $"https://poe.ninja/poe1/api/economy/exchange/current/overview?league={Uri.EscapeDataString(league)}&type=Currency",
                GameVersion.Poe2 => $"https://poe.ninja/poe2/api/economy/exchange/current/overview?league={Uri.EscapeDataString(league)}&type=Currency",
                _ => throw new ArgumentOutOfRangeException(nameof(version))
            };

            var response = await _client.GetFromJsonAsync<PoeNinjaResponse>(url);

            if (response?.Lines is not null)
            {
                foreach (var line in response.Lines)
                {
                    if (!string.IsNullOrEmpty(line.Id) && line.PrimaryValue > 0)
                    {
                        rates[line.Id] = line.PrimaryValue;
                    }
                }
            }

            // Anchor chaos = 1 only for PoE1, whose poe.ninja exchange overview is chaos-based.
            // PoE2's overview is divine-based (chaos != 1); fabricating chaos = 1 there would
            // ~1.8x over-value every chaos-priced listing and create false snipes.
            if (version == GameVersion.Poe1)
            {
                rates.TryAdd("chaos", 1.0m);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] PoeNinja failed to fetch from: {url}");
            Console.WriteLine($"[ERROR] Exception: {ex.Message}");
            if (ex.InnerException != null)
            {
                Console.WriteLine($"[ERROR] Inner Exception: {ex.InnerException.Message}");
            }
        }

        return new CurrencyRates(rates);
    }

    /// <summary>
    /// Item-overview unique types that can carry Foulborn (mutated) variants.
    /// </summary>
    public static readonly string[] FoulbornItemTypes =
        ["UniqueArmour", "UniqueWeapon", "UniqueAccessory", "UniqueJewel"];

    /// <summary>
    /// Fetch Foulborn (mutated) unique variants from poe.ninja's item overview, across the given types.
    /// poe.ninja prices each foulborn variant separately and hands us the resolved trade stat IDs
    /// (tradeInfo) and a fair price (divineValue), so this is the value oracle for the foulborn snipe.
    /// </summary>
    public async Task<List<FoulbornVariant>> GetFoulbornVariantsAsync(
        string league,
        GameVersion version = GameVersion.Poe1,
        IEnumerable<string>? types = null)
    {
        var results = new List<FoulbornVariant>();
        await foreach (var json in GetItemOverviewsAsync(league, version, types).ConfigureAwait(false))
        {
            results.AddRange(ParseFoulbornVariants(json));
        }
        return results;
    }

    /// <summary>
    /// Fetch a price overview of every unique with Foulborn variants: the clean base item
    /// (unlinked, uncorrupted) next to each of its foulborn variants. Display-only — variants
    /// are included even when poe.ninja carries no trade stat IDs for them (unlike
    /// <see cref="GetFoulbornVariantsAsync"/>, whose output must be searchable).
    /// </summary>
    public async Task<List<FoulbornOverviewGroup>> GetFoulbornOverviewAsync(
        string league,
        GameVersion version = GameVersion.Poe1,
        IEnumerable<string>? types = null)
    {
        var results = new List<FoulbornOverviewGroup>();
        await foreach (var json in GetItemOverviewsAsync(league, version, types).ConfigureAwait(false))
        {
            results.AddRange(BuildFoulbornOverview(json));
        }
        // Most interesting first: order by the priciest variant across all fetched types.
        return results.OrderByDescending(g => g.Variants.Max(v => v.ChaosValue ?? 0)).ToList();
    }

    /// <summary>Yields the raw item-overview response body per requested type; failures are logged and skipped.</summary>
    private async IAsyncEnumerable<string> GetItemOverviewsAsync(
        string league, GameVersion version, IEnumerable<string>? types)
    {
        var versionSegment = version == GameVersion.Poe2 ? "poe2" : "poe1";

        foreach (var type in types ?? FoulbornItemTypes)
        {
            var url = $"https://poe.ninja/{versionSegment}/api/economy/stash/current/item/overview" +
                      $"?league={Uri.EscapeDataString(league)}&type={type}";
            string json;
            try
            {
                json = await _client.GetStringAsync(url).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERROR] PoeNinja item overview failed ({type}): {ex.Message}");
                continue;
            }
            yield return json;
        }
    }

    /// <summary>
    /// Extract foulborn variants from a poe.ninja item-overview response body.
    /// Separated from the HTTP call so it can be unit-tested against a captured response.
    /// </summary>
    internal static List<FoulbornVariant> ParseFoulbornVariants(string json)
    {
        var response = System.Text.Json.JsonSerializer.Deserialize<NinjaItemResponse>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        var variants = new List<FoulbornVariant>();
        foreach (var line in response?.Lines ?? [])
        {
            var name = line.Name ?? string.Empty;
            var isFoulborn = name.StartsWith("Foulborn", StringComparison.OrdinalIgnoreCase)
                             || (line.MutatedModifiers?.Count > 0);
            if (!isFoulborn) continue;

            var statIds = TradeStatIdsOf(line);
            if (statIds.Count == 0) continue; // can't build a trade search without stat ids

            // Strip the "Foulborn " prefix to recover the real unique name for the trade `name` field.
            var baseName = name.StartsWith("Foulborn ", StringComparison.OrdinalIgnoreCase)
                ? name["Foulborn ".Length..]
                : name;

            variants.Add(new FoulbornVariant(
                Name: name,
                BaseName: baseName,
                BaseType: line.BaseType ?? string.Empty,
                Variant: line.Variant ?? string.Empty,
                MutatedMods: line.MutatedModifiers?.Select(m => m.Text ?? string.Empty).ToList() ?? [],
                TradeStatIds: statIds,
                DivineValue: line.DivineValue,
                ListingCount: line.ListingCount ?? 0));
        }

        return variants;
    }

    /// <summary>
    /// Build the per-unique price overview from one item-overview response body.
    /// Only unlinked, uncorrupted lines are considered — linked/corrupted versions are priced
    /// separately by poe.ninja and would distort the base-vs-foulborn comparison.
    /// poe.ninja omits <c>divineValue</c> on cheap lines but always sets <c>chaosValue</c>,
    /// so chaos is the canonical unit for sorting (and for ratios at the display layer).
    /// Separated from the HTTP call so it can be unit-tested against a captured response.
    /// </summary>
    internal static List<FoulbornOverviewGroup> BuildFoulbornOverview(string json)
    {
        var response = System.Text.Json.JsonSerializer.Deserialize<NinjaItemResponse>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        var lines = (response?.Lines ?? [])
            .Where(l => (l.Links ?? 0) == 0 && l.Corrupted != true)
            .ToList();

        var groups = new List<FoulbornOverviewGroup>();
        foreach (var group in lines.Where(IsFoulbornLine).GroupBy(BaseKeyOf))
        {
            // The "default" price line: same unique, not foulborn. If the base unique itself has
            // several variants, take the most-listed one as the representative price.
            var baseLine = lines
                .Where(l => !IsFoulbornLine(l) && BaseKeyOf(l) == group.Key)
                .OrderByDescending(l => l.ListingCount ?? 0)
                .FirstOrDefault();

            var variants = group
                .Select(l => new FoulbornOverviewVariant(
                    Label: VariantLabelOf(l),
                    MutationCount: MutationCountOf(l),
                    DivineValue: l.DivineValue,
                    ChaosValue: l.ChaosValue,
                    ListingCount: l.ListingCount ?? 0,
                    TradeStatIds: TradeStatIdsOf(l)))
                .OrderBy(v => v.MutationCount)
                .ThenByDescending(v => v.ChaosValue ?? 0)
                .ToList();

            groups.Add(new FoulbornOverviewGroup(
                BaseName: group.Key.Name,
                BaseType: group.Key.BaseType,
                BaseDivineValue: baseLine?.DivineValue,
                BaseChaosValue: baseLine?.ChaosValue,
                BaseListingCount: baseLine?.ListingCount ?? 0,
                Variants: variants));
        }

        return groups.OrderByDescending(g => g.Variants.Max(v => v.ChaosValue ?? 0)).ToList();
    }

    private static bool IsFoulbornLine(NinjaItemLine line) =>
        (line.Name ?? string.Empty).StartsWith("Foulborn", StringComparison.OrdinalIgnoreCase)
        || (line.MutatedModifiers?.Count > 0);

    private static (string Name, string BaseType) BaseKeyOf(NinjaItemLine line)
    {
        var name = line.Name ?? string.Empty;
        if (name.StartsWith("Foulborn ", StringComparison.OrdinalIgnoreCase))
        {
            name = name["Foulborn ".Length..];
        }
        return (name, line.BaseType ?? string.Empty);
    }

    private static string VariantLabelOf(NinjaItemLine line)
    {
        // Prefer the actual mutated mod text (poe.ninja provides it in full); fall back to its
        // short variant nickname (e.g. "Suppress") only when the mod array is missing.
        var mods = line.MutatedModifiers?.Select(m => m.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();
        if (mods is { Count: > 0 }) return string.Join(", ", mods);
        return string.IsNullOrWhiteSpace(line.Variant) ? "(unknown mutation)" : line.Variant;
    }

    private static List<string> TradeStatIdsOf(NinjaItemLine line) =>
        line.TradeInfo?
            .Where(t => !string.IsNullOrEmpty(t.Mod))
            .Select(t => t.Mod!)
            .ToList() ?? [];

    private static int MutationCountOf(NinjaItemLine line)
    {
        if (line.MutatedModifiers?.Count > 0) return line.MutatedModifiers.Count;
        // Fallback: ninja's variant label lists mutations comma-separated.
        return string.IsNullOrWhiteSpace(line.Variant) ? 1 : line.Variant.Split(',').Length;
    }
}

/// <summary>
/// One unique item's Foulborn price overview: the clean (unlinked, uncorrupted, non-foulborn)
/// base price next to every foulborn variant poe.ninja prices for it. Chaos values are always
/// present; divine values only above roughly a tenth of a divine (poe.ninja omits them below).
/// </summary>
public sealed record FoulbornOverviewGroup(
    string BaseName,
    string BaseType,
    decimal? BaseDivineValue,
    decimal? BaseChaosValue,
    int BaseListingCount,
    IReadOnlyList<FoulbornOverviewVariant> Variants
)
{
    /// <summary>
    /// Trade stat IDs of every *other* variant's mutations — the mods that must be absent to isolate
    /// <paramref name="variant"/> from siblings that share one of its mods (e.g. a two-mutation item
    /// that also carries a single-mutation variant's mod). Best-effort: only spans variants poe.ninja
    /// resolved trade IDs for, so it is not a provably exhaustive exclusion.
    /// </summary>
    public IReadOnlyList<string> OtherMutationStatIds(FoulbornOverviewVariant variant)
    {
        var own = new HashSet<string>(variant.TradeStatIds, StringComparer.Ordinal);
        return Variants
            .SelectMany(v => v.TradeStatIds)
            .Where(id => !own.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>A single foulborn variant line in the overview (display-only; <see cref="TradeStatIds"/>
/// is empty when poe.ninja carried no trade IDs for it, meaning it can't be precisely searched).</summary>
public sealed record FoulbornOverviewVariant(
    string Label,
    int MutationCount,
    decimal? DivineValue,
    decimal? ChaosValue,
    int ListingCount,
    IReadOnlyList<string> TradeStatIds
);

/// <summary>
/// A single Foulborn (mutated) unique variant as priced by poe.ninja, with the trade stat IDs
/// needed to search for it. <see cref="TradeStatIds"/> count = number of mutated mods (1 = single
/// mutation, the usually-valuable kind; 2+ = multi-mutation).
/// </summary>
public sealed record FoulbornVariant(
    string Name,
    string BaseName,
    string BaseType,
    string Variant,
    IReadOnlyList<string> MutatedMods,
    IReadOnlyList<string> TradeStatIds,
    decimal? DivineValue,
    int ListingCount
);

// poe.ninja item-overview response models (subset)
internal sealed record NinjaItemResponse(
    [property: JsonPropertyName("lines")] List<NinjaItemLine>? Lines
);

internal sealed record NinjaItemLine(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("baseType")] string? BaseType,
    [property: JsonPropertyName("variant")] string? Variant,
    [property: JsonPropertyName("links")] int? Links,
    [property: JsonPropertyName("corrupted")] bool? Corrupted,
    [property: JsonPropertyName("mutatedModifiers")] List<NinjaItemMod>? MutatedModifiers,
    [property: JsonPropertyName("tradeInfo")] List<NinjaTradeInfo>? TradeInfo,
    [property: JsonPropertyName("divineValue")] decimal? DivineValue,
    [property: JsonPropertyName("chaosValue")] decimal? ChaosValue,
    [property: JsonPropertyName("listingCount")] int? ListingCount
);

internal sealed record NinjaItemMod(
    [property: JsonPropertyName("text")] string? Text
);

internal sealed record NinjaTradeInfo(
    [property: JsonPropertyName("mod")] string? Mod,
    [property: JsonPropertyName("min")] decimal? Min,
    [property: JsonPropertyName("max")] decimal? Max
);

/// <summary>
/// Strongly-typed wrapper for currency rates with conversion helpers.
/// </summary>
public sealed class CurrencyRates
{
    private readonly IReadOnlyDictionary<string, decimal> _rates;

    public CurrencyRates(IDictionary<string, decimal> rates)
    {
        _rates = new Dictionary<string, decimal>(rates, StringComparer.OrdinalIgnoreCase);
    }

    public int Count => _rates.Count;

    public bool TryGetValue(string currency, out decimal value) =>
        _rates.TryGetValue(currency, out value);

    public decimal? ConvertToDivine(decimal amount, string fromCurrency)
    {
        if (!_rates.TryGetValue(fromCurrency, out var currencyInChaos))
            return null;

        if (!_rates.TryGetValue("divine", out var divineInChaos) || divineInChaos <= 0)
            return null;

        return amount * currencyInChaos / divineInChaos;
    }

    /// <summary>
    /// A divine amount expressed in <paramref name="toCurrency"/>, the inverse of <see cref="ConvertToDivine"/>.
    /// Null without a rate for both.
    /// </summary>
    public decimal? FromDivine(decimal divine, string toCurrency)
    {
        if (!_rates.TryGetValue(toCurrency, out var currencyRate) || currencyRate <= 0)
            return null;

        if (!_rates.TryGetValue("divine", out var divineRate) || divineRate <= 0)
            return null;

        return divine * divineRate / currencyRate;
    }

    public decimal GetDivineRate() =>
        _rates.TryGetValue("divine", out var rate) ? rate : 0m;
}

// poe.ninja API response models
internal sealed record PoeNinjaResponse(
    [property: JsonPropertyName("lines")] List<CurrencyLine>? Lines
);

internal sealed record CurrencyLine(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("primaryValue")] decimal PrimaryValue
);
