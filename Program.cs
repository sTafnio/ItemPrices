using System.Globalization;
using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

try
{
    var config = await PoEApiConfig.LoadAsync();
    using var api = new PoEApiClient(config);
    var statsService = new TradeStatsService();
    var ninjaService = new PoeNinjaService(config);
    var searchService = new SearchService(api, statsService, config.ActualMaxFiltersPerSearch);

    await RunMenuAsync(config, api, searchService, ninjaService, statsService);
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
    TradeStatsService statsService)
{
    while (true)
    {
        SafeClear();
        Console.WriteLine("PoE Trade Tool\n");
        Console.WriteLine("Select game version:");
        Console.WriteLine("  1. Path of Exile 1");
        Console.WriteLine("  2. Path of Exile 2");
        Console.WriteLine("  3. Run Verification Tests");
        Console.WriteLine("  4. Update Trade Stat JSON Files");
        Console.WriteLine("  0. Exit\n");
        Console.Write("Choice: ");

        var choice = Console.ReadLine();
        if (choice == "0") return;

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

        // PoE1 has two modes: the regular item search, and the Foulborn verified price check.
        // The Foulborn mode uses poe.ninja to shortlist, then confirms prices on trade, so it
        // needs a valid session but no stats file (it searches by poe.ninja's resolved stat IDs).
        if (version == GameVersion.Poe1)
        {
            SafeClear();
            Console.WriteLine("Path of Exile 1\n");
            Console.WriteLine("  1. Item price search (combined trade URLs)");
            Console.WriteLine("  2. Foulborn verified price check (poe.ninja shortlist + trade)");
            Console.WriteLine("  0. Back\n");
            Console.Write("Choice: ");
            var mode = Console.ReadLine()?.Trim();

            if (mode == "2")
            {
                await RunFoulbornOverviewAsync(config, api, searchService, ninjaService);
                continue;
            }
            if (mode != "1") continue; // back or invalid -> main menu
        }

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

        var configs = ItemRegistry.GetAll(version.Value);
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
    Console.WriteLine($"\nFetching currency rates for {config.League} ({version})...");
    var rates = await ninjaService.GetCurrencyRatesAsync(config.League, version);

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

        // Create combined searches (one set of URLs per distinct constraint group)
        Console.WriteLine($"\nTotal: {totalFilters} variations above threshold");
        Console.WriteLine("Creating search(es)...\n");

        var urls = new List<string>();
        foreach (var (constraints, filters) in filtersByConstraint)
        {
            urls.AddRange(await searchService.CreateCombinedSearchesAsync(
                filters, constraints, config.ActualMaxFiltersPerSearch, cts.Token));
        }

        foreach (var url in urls)
        {
            Console.WriteLine($"Search: {url}");
        }

        Console.WriteLine($"\nCreated {urls.Count} search(es). Press any key...");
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

    Console.WriteLine($"\nFetching poe.ninja shortlist for {config.League}...");
    var groups = await ninjaService.GetFoulbornOverviewAsync(config.League, GameVersion.Poe1, types);
    if (groups.Count == 0)
    {
        Console.WriteLine("\nNo Foulborn variants found. Press any key...");
        SafeReadKey();
        return;
    }

    Console.WriteLine($"Fetching currency rates for {config.League}...");
    var rates = await ninjaService.GetCurrencyRatesAsync(config.League, GameVersion.Poe1);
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
