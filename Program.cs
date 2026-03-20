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
    Console.ReadKey();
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
        Console.Clear();
        Console.WriteLine("PoE Trade Tool\n");
        Console.WriteLine("Select game version:");
        Console.WriteLine("  1. Path of Exile 1");
        Console.WriteLine("  2. Path of Exile 2");
        Console.WriteLine("  0. Exit\n");
        Console.Write("Choice: ");

        var choice = Console.ReadLine();
        if (choice == "0") return;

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

        // Set the game version for API and stats lookups
        api.SetGameVersion(version.Value);
        statsService.SetGameVersion(version.Value);

        var configs = ItemRegistry.GetAll(version.Value);
        if (configs.Length == 0)
        {
            Console.WriteLine($"\nNo items configured for {version}.");
            Console.WriteLine("Press any key to continue...");
            Console.ReadKey();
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
    Console.Clear();
    Console.WriteLine("Combined Search Builder\n");

    // Select which searches to include
    var selected = SelectConfigs(configs);
    if (selected.Count == 0)
    {
        Console.WriteLine("\nNo searches selected. Press any key...");
        Console.ReadKey();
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
        Console.ReadKey();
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
        Console.ReadKey();
        return;
    }

    // Create combined searches
    Console.WriteLine($"\nTotal: {allFilters.Count} variations above threshold");
    Console.WriteLine("Creating search(es)...\n");

    var urls = await searchService.CreateCombinedSearchesAsync(allFilters);

    foreach (var url in urls)
    {
        Console.WriteLine($"Search: {url}");
    }

    Console.WriteLine($"\nCreated {urls.Count} search(es). Press any key...");
    Console.ReadKey();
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
