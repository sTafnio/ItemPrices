using System.Globalization;
using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

try
{
    var config = await PoEApiConfig.LoadAsync();

    // A WireGuard .conf next to appsettings.json routes all traffic through wireproxy; no .conf means
    // a direct connection. Start it before any client exists, so nothing can go out directly first.
    using var tunnel = await WireGuardTunnel.StartIfConfiguredAsync(config);
    using var api = new PoEApiClient(config, tunnel?.Proxy);
    var statsService = new TradeStatsService();
    var ninjaService = new PoeNinjaService(config, tunnel?.Proxy);
    var searchService = new SearchService(api, statsService, config.ActualMaxFiltersPerSearch);

    await RunMenuAsync(config, api, searchService, ninjaService, statsService, tunnel);
}
catch (WireGuardTunnelException ex)
{
    // A tunnel was asked for and can't run: stop rather than connect directly.
    Console.WriteLine($"\n{ex.Message}");
    Console.WriteLine("\nPress any key to exit...");
    SafeReadKey();
}
catch (Exception ex)
{
    Console.WriteLine($"Error: {ex.Message}");
    Console.WriteLine($"Details: {ex.StackTrace}");
    Console.WriteLine("\nPress any key to exit...");
    SafeReadKey();
}

static async Task RunMenuAsync(
    PoEApiConfig config,
    PoEApiClient api,
    SearchService searchService,
    IPoeNinjaService ninjaService,
    TradeStatsService statsService,
    WireGuardTunnel? tunnel)
{
    while (true)
    {
        SafeClear();
        Console.WriteLine("PoE Trade Tool");
        Console.WriteLine(tunnel is null
            ? "Connection: direct (put a WireGuard .conf next to appsettings.json to tunnel)"
            : $"Connection: WireGuard via {Path.GetFileName(tunnel.ConfigPath)}, exit IP {tunnel.ExitIp}");
        Console.WriteLine($"Leagues:    PoE1 {config.League} | PoE2 {config.LeagueFor(GameVersion.Poe2)}\n");
        Console.WriteLine("Select game version:");
        Console.WriteLine("  1. Path of Exile 1");
        Console.WriteLine("  2. Path of Exile 2");
        Console.WriteLine("  3. Run Verification Tests");
        Console.WriteLine("  4. Update Trade Stat JSON Files");
        Console.WriteLine("  5. Settings (leagues, cookies, user agent)");
        Console.WriteLine("  0. Exit\n");
        Console.Write("Choice: ");

        var choice = Console.ReadLine();
        if (choice == "0") return;

        // wireproxy may have died since the last action; bring it back before anything connects.
        if (tunnel is not null) await tunnel.EnsureRunningAsync();

        if (choice == "3")
        {
            await RunTestsAsync(config, statsService);
            continue;
        }

        if (choice == "4")
        {
            await RunUpdateStatsAsync(api);
            continue;
        }

        if (choice == "5")
        {
            config = await RunSettingsAsync(config, api);
            continue;
        }

        var version = choice switch
        {
            "1" => GameVersion.Poe1,
            "2" => GameVersion.Poe2,
            _ => (GameVersion?)null
        };

        if (version is null)
        {
            Console.WriteLine("Invalid choice.");
            await Task.Delay(1000);
            continue;
        }

        // Besides the regular item search, each game has price checks that need a valid session but no
        // stats file. The Foulborn check (PoE1) shortlists on poe.ninja and searches by the stat IDs it
        // resolves; the combination price check searches by the IDs baked into its item configs.
        SafeClear();
        Console.WriteLine($"Path of Exile {(version == GameVersion.Poe1 ? 1 : 2)}\n");
        Console.WriteLine("  1. Item price search (combined trade URLs)");
        if (version == GameVersion.Poe1)
        {
            Console.WriteLine("  2. Foulborn verified price check (poe.ninja shortlist + trade)");
        }
        var combinationChoice = version == GameVersion.Poe1 ? "3" : "2";
        Console.WriteLine($"  {combinationChoice}. Combination price check (prices every mod combination, e.g. Split Personality)");
        Console.WriteLine("  0. Back\n");
        Console.Write("Choice: ");
        var mode = Console.ReadLine()?.Trim();

        if (version == GameVersion.Poe1 && mode == "2")
        {
            await RunFoulbornOverviewAsync(config, api, searchService, ninjaService);
            continue;
        }
        if (mode == combinationChoice)
        {
            await RunCombinationPriceCheckAsync(config, api, searchService, ninjaService, version.Value);
            continue;
        }
        if (mode != "1") continue; // back or invalid -> main menu

        // Verify the dynamic stats file exists before entering search routine
        var statsFileName = version.Value switch
        {
            GameVersion.Poe1 => "stats-poe1.json",
            GameVersion.Poe2 => "stats-poe2.json",
            _ => throw new ArgumentOutOfRangeException()
        };

        if (AppPaths.FindExisting(statsFileName) is null)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"\n[ERROR] Required stats template file '{statsFileName}' was not found.");
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("Please use option '4' from the main menu to download the latest trade stats files.");
            Console.ResetColor();
            Console.WriteLine("\nPress any key to exit...");
            SafeReadKey();
            Environment.Exit(1);
        }

        // Set the game version for API and stats lookups
        api.SetGameVersion(version.Value);
        statsService.SetGameVersion(version.Value);

        if (version == GameVersion.Poe2 && string.IsNullOrWhiteSpace(config.LeaguePoe2))
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"\n[WARNING] 'leaguePoe2' is not set in appsettings.json; using league '{config.League}' for PoE2.");
            Console.WriteLine("          PoE1 and PoE2 leagues run concurrently under different names. Set 'leaguePoe2' to the current PoE2 league.");
            Console.ResetColor();
        }

        // Items priced by mod combination can't go in the combined OR search; the combination price check covers them.
        var configs = ItemRegistry.GetAll(version.Value).Where(c => !c.PricedByCombination).ToArray();
        if (configs.Length == 0)
        {
            Console.WriteLine($"\nNo items configured for {version}.");
            Console.WriteLine("Press any key to continue...");
            SafeReadKey();
            continue;
        }

        await RunSearchAsync(config, searchService, ninjaService, statsService, configs, version.Value);
    }
}

static async Task RunSearchAsync(
    PoEApiConfig config,
    SearchService searchService,
    IPoeNinjaService ninjaService,
    TradeStatsService statsService,
    ItemSearchConfig[] configs,
    GameVersion version)
{
    SafeClear();
    Console.WriteLine("Combined Search Builder\n");

    // Select which searches to include
    var selected = SelectConfigs(configs);
    if (selected.Count == 0)
    {
        Console.WriteLine("\nNo searches selected. Press any key...");
        SafeReadKey();
        return;
    }

    // Get threshold. Accept both invariant ("1.5") and the current culture's decimal format.
    Console.Write("\nMinimum Divine threshold: ");
    var thresholdRaw = Console.ReadLine()?.Trim();
    if (!decimal.TryParse(thresholdRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out var threshold)
        && !decimal.TryParse(thresholdRaw, NumberStyles.Number, CultureInfo.CurrentCulture, out threshold))
    {
        threshold = 1m;
    }
    if (threshold <= 0) threshold = 1m;

    // Prepare stats cache before fetching rates
    Console.WriteLine("Initializing trade stats...");
    await statsService.EnsureInitializedAsync();

    // Fetch currency rates
    var league = config.LeagueFor(version);
    Console.WriteLine($"\nFetching currency rates for {league} ({version})...");
    var rates = await ninjaService.GetCurrencyRatesAsync(league, version);

    if (rates.Count == 0)
    {
        Console.WriteLine("Could not fetch rates. Press any key...");
        SafeReadKey();
        return;
    }

    // Allow Ctrl+C to cancel the (potentially long) search run without killing the whole app.
    using var cts = new CancellationTokenSource();
    ConsoleCancelEventHandler onCancel = (_, e) =>
    {
        if (!cts.IsCancellationRequested)
        {
            e.Cancel = true;
            cts.Cancel();
            Console.WriteLine("\n[CANCEL] Stopping after the current request...");
        }
    };
    Console.CancelKeyPress += onCancel;

    try
    {
        // Collect variations above threshold, grouped by the constraints they were searched under,
        // so each item's rarity/corruption intent is preserved in the combined snipe URL.
        var filtersByConstraint = new Dictionary<ItemConstraints, List<SearchFilter>>();
        var totalFilters = 0;
        foreach (var cfg in selected)
        {
            try
            {
                Console.WriteLine($"\nProcessing {cfg.Name}...");
                var filters = await searchService.CollectExpensiveVariationsAsync(cfg, rates, threshold, cts.Token);
                Console.WriteLine($"  Found {filters.Count} above {threshold} div");
                if (filters.Count == 0) continue;

                if (!filtersByConstraint.TryGetValue(cfg.Constraints, out var list))
                {
                    filtersByConstraint[cfg.Constraints] = list = [];
                }
                list.AddRange(filters);
                totalFilters += filters.Count;
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("  Cancelled.");
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  Error: {ex.Message}");
            }
        }

        if (totalFilters == 0)
        {
            Console.WriteLine("\nNo variations above threshold found. Press any key...");
            SafeReadKey();
            return;
        }

        // Build combined search URLs locally (one set per distinct constraint group). Trade search
        // IDs are the encoded query, so this costs no search requests.
        Console.WriteLine($"\nTotal: {totalFilters} variations above threshold");
        Console.WriteLine("Building search URL(s)...\n");

        var urls = new List<string>();
        foreach (var (constraints, filters) in filtersByConstraint)
        {
            urls.AddRange(searchService.BuildCombinedSearchUrls(
                filters, constraints, config.ActualMaxFiltersPerSearch));
        }

        foreach (var url in urls)
        {
            Console.WriteLine($"Search: {url}");
        }

        Console.WriteLine($"\nBuilt {urls.Count} search URL(s). Press any key...");
        SafeReadKey();
    }
    finally
    {
        Console.CancelKeyPress -= onCancel;
    }
}

static async Task RunFoulbornOverviewAsync(
    PoEApiConfig config,
    PoEApiClient api,
    SearchService searchService,
    IPoeNinjaService ninjaService)
{
    SafeClear();
    Console.WriteLine("Foulborn Verified Price Check\n");
    Console.WriteLine("Select category:");
    Console.WriteLine("  1. Weapons");
    Console.WriteLine("  2. Armour");
    Console.WriteLine("  3. Accessories");
    Console.WriteLine("  4. Jewels");
    Console.WriteLine("  5. All\n");
    Console.Write("Choice: ");

    var types = Console.ReadLine()?.Trim() switch
    {
        "1" => new[] { "UniqueWeapon" },
        "2" => new[] { "UniqueArmour" },
        "3" => new[] { "UniqueAccessory" },
        "4" => new[] { "UniqueJewel" },
        "5" => PoeNinjaService.FoulbornItemTypes,
        _ => null
    };

    if (types is null)
    {
        Console.WriteLine("Invalid choice.");
        await Task.Delay(1000);
        return;
    }

    // poe.ninja is only the shortlist oracle here: it tells us which uniques/variants are worth
    // checking and hands us the trade stat IDs. The prices we display are all verified on trade.
    Console.Write("\nMinimum Divine threshold: ");
    var thresholdRaw = Console.ReadLine()?.Trim();
    if (!decimal.TryParse(thresholdRaw, NumberStyles.Number, CultureInfo.InvariantCulture, out var threshold)
        && !decimal.TryParse(thresholdRaw, NumberStyles.Number, CultureInfo.CurrentCulture, out threshold))
    {
        threshold = 1m;
    }
    if (threshold <= 0) threshold = 1m;

    var league = config.LeagueFor(GameVersion.Poe1);
    Console.WriteLine($"\nFetching poe.ninja shortlist for {league}...");
    var groups = await ninjaService.GetFoulbornOverviewAsync(league, GameVersion.Poe1, types);
    if (groups.Count == 0)
    {
        Console.WriteLine("\nNo Foulborn variants found. Press any key...");
        SafeReadKey();
        return;
    }

    Console.WriteLine($"Fetching currency rates for {league}...");
    var rates = await ninjaService.GetCurrencyRatesAsync(league, GameVersion.Poe1);
    if (rates.Count == 0)
    {
        Console.WriteLine("Could not fetch rates. Press any key...");
        SafeReadKey();
        return;
    }

    // Trade searches must hit the PoE1 endpoint (Foulborn is PoE1-only) and need a valid session.
    api.SetGameVersion(GameVersion.Poe1);

    // Divine-equivalent of a poe.ninja line: prefer its divineValue, else convert chaosValue.
    decimal? NinjaDivine(decimal? divine, decimal? chaos)
    {
        if (divine is { } d) return d;
        if (chaos is { } c && rates.TryGetValue("divine", out var divInChaos) && divInChaos > 0) return c / divInChaos;
        return null;
    }

    // Build the shortlist. A unique qualifies if its base OR any variant clears the threshold; when it
    // does, we always verify+show the base price (the reference point for judging the variants), plus
    // each qualifying variant. A variant above threshold counts toward qualifying the unique even if
    // poe.ninja gave no trade IDs for it — we just can't verify that variant precisely (skip-and-log).
    var candidates = new List<(FoulbornOverviewGroup Group, FoulbornOverviewVariant? Variant, string Kind, string Label)>();
    var skipped = new List<string>(); // above threshold but poe.ninja gave no trade IDs → can't verify precisely
    foreach (var group in groups)
    {
        var baseQualifies = NinjaDivine(group.BaseDivineValue, group.BaseChaosValue) >= threshold;
        var qualifyingVariants = group.Variants
            .Where(v => NinjaDivine(v.DivineValue, v.ChaosValue) >= threshold)
            .ToList();

        if (!baseQualifies && qualifyingVariants.Count == 0) continue;

        // Always show the base once the unique qualifies, regardless of the base's own value.
        candidates.Add((group, null, "base item", "(clean base, not foulborn)"));

        foreach (var variant in qualifyingVariants)
        {
            if (variant.TradeStatIds.Count == 0)
            {
                skipped.Add($"{group.BaseName} — {variant.Label}");
                continue;
            }

            var kind = variant.MutationCount == 1 ? "1 mutation" : $"{variant.MutationCount} mutations";
            candidates.Add((group, variant, kind, variant.Label));
        }
    }

    if (candidates.Count == 0)
    {
        Console.WriteLine($"\nNothing on the poe.ninja shortlist reaches {threshold} div. Press any key...");
        SafeReadKey();
        return;
    }

    Console.WriteLine($"\nVerifying {candidates.Count} candidate(s) on trade (this respects rate limits)...\n");

    // Allow Ctrl+C to stop the (potentially long) verification run without killing the app.
    using var cts = new CancellationTokenSource();
    ConsoleCancelEventHandler onCancel = (_, e) =>
    {
        if (!cts.IsCancellationRequested)
        {
            e.Cancel = true;
            cts.Cancel();
            Console.WriteLine("\n[CANCEL] Stopping after the current request...");
        }
    };
    Console.CancelKeyPress += onCancel;

    // Verified results grouped by unique, preserving poe.ninja's most-expensive-first ordering.
    var verified = new Dictionary<FoulbornOverviewGroup, List<(string Kind, string Label, VerifiedListing Listing)>>();
    var checkedCount = 0;

    try
    {
        foreach (var (group, variant, kind, label) in candidates)
        {
            cts.Token.ThrowIfCancellationRequested();
            checkedCount++;
            Console.Write($"\r  Checked {checkedCount}/{candidates.Count}   ");

            try
            {
                var query = variant is null
                    ? SearchService.BuildBaseQuery(group, GameVersion.Poe1)
                    : SearchService.BuildVariantIsolationQuery(group, variant, GameVersion.Poe1);

                var listing = await searchService.VerifyCheapestAsync(query, rates, cts.Token);
                if (listing is null) continue; // no live listing → not verified, so we don't show it

                if (!verified.TryGetValue(group, out var list))
                {
                    verified[group] = list = [];
                }
                list.Add((kind, label, listing));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\n  Error verifying {group.BaseName} ({label}): {ex.Message}");
            }
        }
    }
    catch (OperationCanceledException)
    {
        // Fall through and report whatever we verified before cancelling.
    }
    finally
    {
        Console.CancelKeyPress -= onCancel;
    }

    Console.WriteLine("\n");

    if (verified.Count == 0)
    {
        Console.WriteLine($"No candidates were confirmed on trade above {threshold} div.");
    }
    else
    {
        // Keep the original poe.ninja group order (priciest unique first).
        foreach (var group in groups)
        {
            if (!verified.TryGetValue(group, out var lines)) continue;

            Console.WriteLine($"{group.BaseName} ({group.BaseType})");
            foreach (var (kind, label, listing) in lines)
            {
                Console.WriteLine($"  {listing.DivinePrice,8:F2} div  ({listing.ListingCount,3} found)  [{kind,-12}]  {label}");
                Console.WriteLine($"      {listing.SearchUrl}");
            }
            Console.WriteLine();
        }
    }

    if (skipped.Count > 0)
    {
        Console.WriteLine($"Skipped {skipped.Count} above-threshold variant(s) poe.ninja gave no trade IDs for (can't verify precisely):");
        foreach (var s in skipped)
        {
            Console.WriteLine($"  - {s}");
        }
        Console.WriteLine();
    }

    Console.WriteLine("Press any key...");
    SafeReadKey();
}

static async Task RunCombinationPriceCheckAsync(
    PoEApiConfig config,
    PoEApiClient api,
    SearchService searchService,
    IPoeNinjaService ninjaService,
    GameVersion version)
{
    SafeClear();
    Console.WriteLine("Combination Price Check\n");

    // Items opt in with "modsPerItem" in their Data/*.json: every combination of that many of their
    // mods gets its own search, so the list stays to small, combination-priced items.
    var items = ItemRegistry.GetAll(version).Where(c => c.ModsPerItem is > 0).ToList();
    if (items.Count == 0)
    {
        Console.WriteLine($"No {version} item sets \"modsPerItem\" in its Data file. Press any key...");
        SafeReadKey();
        return;
    }

    var item = items[0];
    if (items.Count > 1)
    {
        for (var i = 0; i < items.Count; i++)
        {
            Console.WriteLine($"  {i + 1}. {items[i].Name} ({SearchService.CombinationCount(items[i])} combinations)");
        }
        Console.Write("\nChoice: ");
        if (!int.TryParse(Console.ReadLine()?.Trim(), out var pick) || pick < 1 || pick > items.Count) return;
        item = items[pick - 1];
    }

    var count = SearchService.CombinationCount(item);
    var league = config.LeagueFor(version);
    Console.WriteLine($"{item.Name}: {item.ModsPerItem} of {item.Patterns.Length} mods per item, {count} combinations, league {league}.");
    Console.WriteLine("One search per combination, paced by the trade site's rate limit, so this can take a few minutes.");
    Console.WriteLine("Ctrl+C stops early and shows what was priced so far.\n");

    Console.WriteLine($"Fetching currency rates for {league}...");
    var rates = await ninjaService.GetCurrencyRatesAsync(league, version);
    if (rates.Count == 0)
    {
        Console.WriteLine("Could not fetch rates. Press any key...");
        SafeReadKey();
        return;
    }

    api.SetGameVersion(version);

    using var cts = new CancellationTokenSource();
    ConsoleCancelEventHandler onCancel = (_, e) =>
    {
        if (!cts.IsCancellationRequested)
        {
            e.Cancel = true;
            cts.Cancel();
            Console.WriteLine("\n[CANCEL] Stopping after the current request...");
        }
    };
    Console.CancelKeyPress += onCancel;

    var results = new List<CombinationPrice>();
    try
    {
        await foreach (var result in searchService.PriceCombinationsAsync(item, rates, cts.Token))
        {
            results.Add(result);
            Console.WriteLine($"  [{results.Count,3}/{count}] {FormatPriceCell(result, result.Cheapest, rates),10}  {string.Join(", ", result.Mods)}");
        }
    }
    catch (OperationCanceledException)
    {
        // Fall through and show what was priced.
    }
    finally
    {
        Console.CancelKeyPress -= onCancel;
    }

    if (results.Count == 0)
    {
        Console.WriteLine("\nNothing was priced. Press any key...");
        SafeReadKey();
        return;
    }

    // Priciest first by the cheapest listing (what one costs right now), then by the median;
    // none listed, then failed, last.
    var ordered = results
        .OrderByDescending(r => r.Cheapest ?? -1m)
        .ThenByDescending(r => r.Median ?? -1m)
        .ThenBy(r => r.Failed)
        .ToList();

    Console.WriteLine($"\n{item.Name}, {league}: {results.Count}/{count} combinations, priciest first.");
    Console.WriteLine("Instant-buyout listings. Median is of the 10 cheapest; listed caps at 100.\n");
    Console.WriteLine($"  {"#",3}  {"cheapest",10}  {"median",10}  {"listed",6}  combination");
    for (var i = 0; i < ordered.Count; i++)
    {
        var r = ordered[i];
        var listed = r.Failed ? "failed" : r.Listings >= 100 ? "100+" : r.Listings.ToString(CultureInfo.InvariantCulture);
        Console.WriteLine($"  {i + 1,3}  {FormatPriceCell(r, r.Cheapest, rates),10}  {FormatPriceCell(r, r.Median, rates),10}  {listed,6}  {string.Join(", ", r.Mods)}");
    }

    Console.WriteLine("\nPress any key...");
    SafeReadKey();
}

// A price for the combination table: divine from 1 div up, chaos below that, which reads better than
// "0.02 div". Chaos in PoE2 too: cheap PoE2 listings are mostly priced in chaos (Forbidden Rites,
// 2026-11-15), and 1 chaos there is ~56 exalted, so exalted would turn "1 chaos" into "56.3 ex".
static string FormatPriceCell(CombinationPrice result, decimal? divine, CurrencyRates rates)
{
    if (result.Failed) return "?";
    if (divine is not { } d) return "-";
    if (d >= 1m) return $"{d:F2} div";

    return rates.FromDivine(d, "chaos") is { } chaos ? $"{chaos:0.#} c" : $"{d:F2} div";
}

static List<ItemSearchConfig> SelectConfigs(ItemSearchConfig[] configs)
{
    Console.Write("Include all? (y/n): ");
    var all = Console.ReadLine()?.Trim().ToLowerInvariant();

    if (all == "y" || all == "yes")
    {
        Console.WriteLine($"Including all {configs.Length} searches.");
        return [.. configs];
    }

    var selected = new List<ItemSearchConfig>();
    foreach (var cfg in configs)
    {
        Console.Write($"Include {cfg.Name}? (y/n): ");
        var response = Console.ReadLine()?.Trim().ToLowerInvariant();
        if (response == "y" || response == "yes")
        {
            selected.Add(cfg);
        }
    }

    return selected;
}

static async Task RunTestsAsync(PoEApiConfig config, TradeStatsService statsService)
{
    SafeClear();
    Console.WriteLine("=== Running Verification Tests ===\n");
    int passed = 0;
    int failed = 0;

    void Assert(bool condition, string message)
    {
        if (condition)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[PASS] {message}");
            passed++;
        }
        else
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[FAIL] {message}");
            failed++;
        }
        Console.ResetColor();
    }

    // 1. Test MatchMod (Regex matches)
    Console.WriteLine("--- 1. Testing Regex MatchMod ---");
    Assert(SearchService.MatchMod("+# to Level of all Fireball Gems", "+3 to Level of all Fireball Gems"), "Exact positive number match");
    Assert(SearchService.MatchMod("+# to Level of all Fireball Gems", "+21 to Level of all Fireball Gems"), "Multi-digit positive number match");
    Assert(!SearchService.MatchMod("+# to Level of all Fireball Gems", "+3 to Level of all Fire Nova Gems"), "Different gem name should not match");
    Assert(SearchService.MatchMod("#% additional Physical Damage Reduction while affected by Determination", "8% additional Physical Damage Reduction while affected by Determination"), "Percent match");
    Assert(SearchService.MatchMod("Passive Skills in Radius also grant +# to maximum Life", "Passive Skills in Radius also grant +12 to maximum Life"), "Radius life positive match");
    Assert(SearchService.MatchMod("Passive Skills in Radius also grant +# to maximum Life", "Passive Skills in Radius also grant -5 to maximum Life"), "Radius life negative match");
    Assert(SearchService.MatchMod("Adds # to # Fire Damage to Spells", "Adds 10 to 20 Fire Damage to Spells"), "Multiple hashes match");
    Assert(!SearchService.MatchMod("Adds # to # Fire Damage to Spells", "Adds 10 to 20 Cold Damage to Spells"), "Multiple hashes with wrong text should not match");
    Assert(!SearchService.MatchMod("+# to Level of all Fireball Gems", "+3 to Level of all Fireball Gems and other text"), "Partial matches at end should fail due to anchors");
    Assert(!SearchService.MatchMod("+# to Level of all Fireball Gems", "Some extra +3 to Level of all Fireball Gems"), "Partial matches at start should fail due to anchors");

    // 1b. Test option attribution (the snipe-distinguishing core): longest whole-token wins,
    //     so a longer/rarer roll is never misattributed to a shorter (cheaper) option.
    Console.WriteLine("\n--- 1b. Testing Option Attribution (substring-collision fix) ---");
    string[] ringSizes = ["Small", "Medium", "Large", "Very Large", "Massive"];
    Assert(SearchService.BestOptionLabel("Only affects Passives in Very Large Ring", ringSizes) == "Very Large",
        "'Very Large Ring' resolves to 'Very Large', not 'Large'");
    Assert(SearchService.BestOptionLabel("Only affects Passives in Large Ring", ringSizes) == "Large",
        "'Large Ring' resolves to 'Large'");
    Assert(SearchService.BestOptionLabel("Only affects Passives in Small Ring", ringSizes) == "Small",
        "'Small Ring' resolves to 'Small'");

    string[] notables = ["Sanctuary", "Sanctuary of Thought", "Arcane Sanctuary"];
    Assert(SearchService.BestOptionLabel("Allocates Sanctuary of Thought", notables) == "Sanctuary of Thought",
        "'Sanctuary of Thought' resolves to the longest matching notable");
    Assert(SearchService.BestOptionLabel("Allocates Sanctuary", notables) == "Sanctuary",
        "'Allocates Sanctuary' resolves to 'Sanctuary' (shorter, exact whole-token)");

    Assert(!SearchService.ContainsWholeToken("Allocates Larger Vision", "Large"),
        "'Large' does not match inside the word 'Larger' (whole-token boundary)");
    Assert(SearchService.BestOptionLabel("Allocates Unrelated Notable", notables) is null,
        "A mod with no matching option resolves to null");

    // 2. Test dynamic loading of registries
    Console.WriteLine("\n--- 2. Testing Item Registries ---");
    var poe1Configs = ItemRegistry.GetAll(GameVersion.Poe1);
    var dragonfang = poe1Configs.FirstOrDefault(c => c.Name == "Replica Dragonfang");
    Assert(dragonfang != null, "Replica Dragonfang search config found");
    if (dragonfang != null)
    {
        Assert(dragonfang.Patterns.Length > 0, $"Replica Dragonfang loaded {dragonfang.Patterns.Length} patterns from JSON");
        Assert(dragonfang.Patterns.Any(p => p.Text.Contains("Fireball")), "Replica Dragonfang contains Fireball pattern");
    }

    var megalomaniac = poe1Configs.FirstOrDefault(c => c.Name == "Megalomaniac");
    Assert(megalomaniac != null, "Megalomaniac search config found");
    if (megalomaniac != null)
    {
        Assert(megalomaniac.Patterns.Length > 0, $"Megalomaniac loaded {megalomaniac.Patterns.Length} patterns from JSON");
    }

    // 3. Test that rarity/corrupted constraints serialize for BOTH game versions (PoE2 regression).
    Console.WriteLine("\n--- 3. Testing Constraint Serialization (PoE2 parity) ---");
    foreach (var ver in new[] { GameVersion.Poe1, GameVersion.Poe2 })
    {
        var query = TradeQueryBuilder
            .FromConstraints(ItemConstraints.UniqueUncorrupted)
            .WithStatFilter(StatFilter.Simple("explicit.stat_test"))
            .WithVersion(ver)
            .Build();
        var json = TradeQuerySerializer.ToJson(query);
        Assert(json.Contains("type_filters") && json.Contains("\"unique\""), $"{ver}: rarity=unique serialized");
        Assert(json.Contains("misc_filters") && json.Contains("corrupted"), $"{ver}: corrupted constraint serialized");
    }

    // 4. Validate every baked stat ID against the downloaded stats files. GGG renumbers/splits stats
    //    between leagues; run this after menu option 4 on league day to catch silently dead patterns.
    Console.WriteLine("\n--- 4. Validating config stat IDs against stats files ---");
    foreach (var ver in new[] { GameVersion.Poe1, GameVersion.Poe2 })
    {
        var statsFile = ver == GameVersion.Poe1 ? "stats-poe1.json" : "stats-poe2.json";
        if (AppPaths.FindExisting(statsFile) is null)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[SKIP] {statsFile} not found (download it with menu option 4).");
            Console.ResetColor();
            continue;
        }

        foreach (var cfg in ItemRegistry.GetAll(ver))
        {
            var ids = cfg.Patterns.Where(p => p.StatId is not null).Select(p => p.StatId!).Distinct().ToList();
            var unknown = await statsService.UnknownStatIdsAsync(ver, ids);
            Assert(unknown.Count == 0, $"{ver} {cfg.Name}: {ids.Count - unknown.Count}/{ids.Count} stat IDs present in {statsFile}");
            foreach (var id in unknown.Take(10))
            {
                var label = cfg.Patterns.First(p => p.StatId == id).Text;
                Console.WriteLine($"         missing: {id}  ({label})");
            }
            if (unknown.Count > 10)
            {
                Console.WriteLine($"         ... and {unknown.Count - 10} more");
            }
        }
    }

    Console.WriteLine($"\n=== Test Results: {passed} passed, {failed} failed ===");
    if (failed > 0)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine("Some tests failed!");
    }
    else
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("All tests passed successfully!");
    }
    Console.ResetColor();

    Console.WriteLine("\nPress any key to continue...");
    SafeReadKey();
}

// --- Settings menu ---------------------------------------------------------------
// Edits the live appsettings.json (the one this run loaded) and applies the change to the trade
// client right away. The parsing lives in Core/SettingsInput.cs.

static async Task<PoEApiConfig> RunSettingsAsync(PoEApiConfig config, PoEApiClient api)
{
    while (true)
    {
        SafeClear();
        Console.WriteLine("=== Settings ===");
        Console.WriteLine($"Saved to {config.FilePath}\n");
        Console.WriteLine($"  1. PoE1 league    {config.League}");
        Console.WriteLine($"  2. PoE2 league    {(string.IsNullOrWhiteSpace(config.LeaguePoe2) ? "(not set: uses the PoE1 league)" : config.LeaguePoe2)}");
        Console.WriteLine($"  3. POESESSID      {SettingsInput.Mask(config.SessionId)}");
        Console.WriteLine($"  4. cf_clearance   {SettingsInput.Mask(config.CfClearance)}");
        Console.WriteLine($"  5. User-Agent     {config.UserAgent}");
        Console.WriteLine("  6. Check login (does the trade site see this account as logged in?)");
        Console.WriteLine("  0. Back\n");
        Console.Write("Choice: ");

        PoEApiConfig? updated;
        switch (Console.ReadLine()?.Trim())
        {
            case "1": updated = await PickLeagueAsync(config, api, GameVersion.Poe1); break;
            case "2": updated = await PickLeagueAsync(config, api, GameVersion.Poe2); break;
            case "3": updated = EditCookies(config, SettingsInput.SessionCookie); break;
            case "4": updated = EditCookies(config, SettingsInput.ClearanceCookie); break;
            case "5": updated = EditUserAgent(config); break;
            case "6":
                await ReportLoginAsync(api);
                Console.WriteLine("\nPress any key...");
                SafeReadKey();
                continue;
            case "0" or "" or null: return config;
            default: continue;
        }

        if (updated is null || updated == config)
        {
            Console.WriteLine("\nNothing changed. Press any key...");
            SafeReadKey();
            continue;
        }

        try
        {
            await updated.SaveAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"\n[ERROR] Couldn't save {updated.FilePath}: {ex.Message}");
            Console.WriteLine("Nothing changed. Press any key...");
            SafeReadKey();
            continue;
        }

        var identityChanged = updated.SessionId != config.SessionId
                              || updated.CfClearance != config.CfClearance
                              || updated.UserAgent != config.UserAgent;
        api.ApplyConfig(updated);
        config = updated;
        Console.WriteLine("\nSaved. It applies right away, no restart needed.");
        if (identityChanged) await ReportLoginAsync(api);
        Console.WriteLine("\nPress any key...");
        SafeReadKey();
    }
}

static async Task ReportLoginAsync(PoEApiClient api)
{
    Console.WriteLine("\nChecking the login with the trade site (one search request)...");
    var (state, detail) = await api.CheckLoginAsync();
    Console.WriteLine(state switch
    {
        LoginState.LoggedIn => "Logged in: the trade site sees this account (full filter limits).",
        LoginState.Anonymous => "NOT logged in: the trade site treats these cookies as anonymous. The POESESSID has expired\n" +
                                "or been logged out. Log into this tool's account again and paste the new POESESSID (option 3).",
        _ => $"Couldn't check: {detail}"
    });
}

static async Task<PoEApiConfig?> PickLeagueAsync(PoEApiConfig config, PoEApiClient api, GameVersion version)
{
    var game = version == GameVersion.Poe1 ? "PoE1" : "PoE2";
    var current = version == GameVersion.Poe1 ? config.League : config.LeaguePoe2;

    SafeClear();
    Console.WriteLine($"=== {game} league ===\n");
    Console.WriteLine("Fetching the active leagues from the trade site...\n");
    var leagues = await api.GetLeaguesAsync(version) ?? [];

    if (leagues.Count == 0)
    {
        Console.WriteLine("Couldn't get the league list. You can still type the name (it's case-sensitive).");
    }
    else
    {
        for (var i = 0; i < leagues.Count; i++)
            Console.WriteLine($"  {i + 1}. {leagues[i]}{(leagues[i] == current ? "   <- current" : "")}");

        if (!string.IsNullOrWhiteSpace(current) && !leagues.Contains(current))
            Console.WriteLine($"\nCurrent: {current} (not in the active list, so it has probably ended)");
    }

    Console.WriteLine("\nEnter a number, or type a league name. Empty keeps the current one.");
    Console.Write("League: ");
    var pick = SettingsInput.ResolveLeague(Console.ReadLine(), leagues);
    if (pick is null || pick == current) return null;

    if (leagues.Count > 0 && !leagues.Contains(pick))
        Console.WriteLine($"[WARNING] '{pick}' isn't in the active list. Saving it anyway, in case it isn't live yet.");
    Console.WriteLine($"{game} league -> {pick}");

    return version == GameVersion.Poe1 ? config with { League = pick } : config with { LeaguePoe2 = pick };
}

static PoEApiConfig? EditCookies(PoEApiConfig config, string asked)
{
    Console.WriteLine($"\nPaste the {asked} value, or the whole Cookie header from DevTools (that sets both");
    Console.WriteLine("cookies at once). Empty keeps the current value.");
    Console.Write($"{asked}: ");
    var input = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(input)) return null;

    var cookies = SettingsInput.ParseCookies(asked, input);
    cookies.TryGetValue(SettingsInput.SessionCookie, out var sessionId);
    cookies.TryGetValue(SettingsInput.ClearanceCookie, out var clearance);
    if (sessionId is null && clearance is null)
    {
        Console.WriteLine("No POESESSID or cf_clearance found in that.");
        return null;
    }

    // Masked, but with the length and last characters, so a truncated paste is easy to spot.
    if (sessionId is not null)
    {
        Console.WriteLine($"POESESSID    -> {SettingsInput.Mask(sessionId)}" +
                          (SettingsInput.LooksLikeSessionId(sessionId) ? "" : "  [WARNING] it's usually 32 hex characters; check the paste"));
    }
    if (clearance is not null)
        Console.WriteLine($"cf_clearance -> {SettingsInput.Mask(clearance)}");

    return config with { SessionId = sessionId ?? config.SessionId, CfClearance = clearance ?? config.CfClearance };
}

static PoEApiConfig? EditUserAgent(PoEApiConfig config)
{
    Console.WriteLine("\nPaste the browser's exact User-Agent (DevTools > Network > any request > Request Headers).");
    Console.WriteLine("It must be the browser the cf_clearance came from. Empty keeps the current one.");
    Console.Write("User-Agent: ");
    var userAgent = SettingsInput.CleanUserAgent(Console.ReadLine());
    return userAgent is null ? null : config with { UserAgent = userAgent };
}

static void SafeClear()
{
    try
    {
        if (!Console.IsOutputRedirected)
        {
            Console.Clear();
        }
    }
    catch
    {
        // Ignore Console.Clear errors when redirected
    }
}

static void SafeReadKey()
{
    try
    {
        if (!Console.IsInputRedirected)
        {
            Console.ReadKey();
        }
        else
        {
            Console.Read(); // Fallback for redirected input
        }
    }
    catch
    {
        // Ignore readkey errors when redirected
    }
}

static async Task RunUpdateStatsAsync(PoEApiClient api)
{
    SafeClear();
    Console.WriteLine("=== Update Trade Stat JSON Files ===\n");
    Console.WriteLine("This will download the latest stat templates from the official Path of Exile API.");
    Console.WriteLine("This is useful if GGG has added new mod types, leagues, or skill stats.\n");

    Console.Write("Proceed? (y/n): ");
    var response = Console.ReadLine()?.Trim().ToLowerInvariant();
    if (response != "y" && response != "yes")
    {
        Console.WriteLine("\nUpdate cancelled. Press any key to return...");
        SafeReadKey();
        return;
    }

    Console.WriteLine();
    var successPoe1 = await api.DownloadStatsFileAsync(GameVersion.Poe1, "stats-poe1.json");
    var successPoe2 = await api.DownloadStatsFileAsync(GameVersion.Poe2, "stats-poe2.json");

    if (successPoe1 && successPoe2)
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("\n[SUCCESS] Both stats-poe1.json and stats-poe2.json have been successfully updated!");
    }
    else
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine("\n[WARNING] One or both updates failed. Please check the error details above.");
    }
    Console.ResetColor();

    Console.WriteLine("\nPress any key to continue...");
    SafeReadKey();
}
