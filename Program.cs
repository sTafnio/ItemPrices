using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.Services;

try
{
    var config = await PoEApiConfig.LoadAsync();
    using var api = new PoEApiClient(config);
    var statsService = new TradeStatsService();
    var ninjaService = new PoeNinjaService(config);
    var searchService = new SearchService(api, statsService);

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

        // Verify the dynamic stats file exists before entering search routine
        var statsFileName = version.Value switch
        {
            GameVersion.Poe1 => "stats-poe1.json",
            GameVersion.Poe2 => "stats-poe2.json",
            _ => throw new ArgumentOutOfRangeException()
        };

        var statsFilePath = Path.Combine(Directory.GetCurrentDirectory(), statsFileName);
        if (!File.Exists(statsFilePath))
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

    // Get threshold
    Console.Write("\nMinimum Divine threshold: ");
    _ = decimal.TryParse(Console.ReadLine(), out var threshold);
    if (threshold <= 0) threshold = 1;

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

    // Collect variations above threshold
    var allFilters = new List<SearchFilter>();
    foreach (var cfg in selected)
    {
        try
        {
            Console.WriteLine($"\nProcessing {cfg.Name}...");
            var filters = await searchService.CollectExpensiveVariationsAsync(cfg, rates, threshold);
            Console.WriteLine($"  Found {filters.Count} above {threshold} div");
            allFilters.AddRange(filters);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  Error: {ex.Message}");
        }
    }

    if (allFilters.Count == 0)
    {
        Console.WriteLine("\nNo variations above threshold found. Press any key...");
        SafeReadKey();
        return;
    }

    // Create combined searches
    Console.WriteLine($"\nTotal: {allFilters.Count} variations above threshold");
    Console.WriteLine("Creating search(es)...\n");

    var urls = await searchService.CreateCombinedSearchesAsync(allFilters, maxFiltersPerSearch: config.ActualMaxFiltersPerSearch);

    foreach (var url in urls)
    {
        Console.WriteLine($"Search: {url}");
    }

    Console.WriteLine($"\nCreated {urls.Count} search(es). Press any key...");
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
