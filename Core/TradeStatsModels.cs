namespace ItemPrices.Core;

public sealed record TradeStatsResponse(List<TradeStatsGroup> Result);

public sealed record TradeStatsGroup(string Id, string Label, List<TradeStatsEntry> Entries);

public sealed record TradeStatsEntry(string Id, string Text, string Type, TradeStatsOptionGroup? Option);

public sealed record TradeStatsOptionGroup(List<TradeStatsOption> Options);

public sealed record TradeStatsOption(int Id, string Text);
