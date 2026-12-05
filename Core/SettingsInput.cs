using System.Text.RegularExpressions;

namespace ItemPrices.Core;

/// <summary>
/// Parses what the user types or pastes into the settings menu. Kept apart from the console code so
/// it can be tested.
/// </summary>
internal static class SettingsInput
{
    public const string SessionCookie = "POESESSID";
    public const string ClearanceCookie = "cf_clearance";

    /// <summary>
    /// The trade cookies in pasted text. This accepts a bare value (taken as <paramref name="asked"/>),
    /// a single <c>name=value</c>, or the whole Cookie header copied from DevTools (with or without a
    /// leading <c>cookie:</c>). That last form carries POESESSID and cf_clearance at once. Other cookies
    /// in the header (POETOKEN, ...) are ignored.
    /// </summary>
    public static Dictionary<string, string> ParseCookies(string asked, string input)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var text = input.Trim();
        if (text.StartsWith("cookie:", StringComparison.OrdinalIgnoreCase)) text = text["cookie:".Length..];

        // Name=value pairs only when one of our names is spelled out. A bare value may itself contain '='.
        var hasPairs = text.Contains(SessionCookie + "=", StringComparison.OrdinalIgnoreCase)
                       || text.Contains(ClearanceCookie + "=", StringComparison.OrdinalIgnoreCase);
        if (!hasPairs)
        {
            var bare = Unquote(text);
            if (bare.Length > 0) found[asked] = bare;
            return found;
        }

        foreach (var part in text.Split(';'))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var name = part[..eq].Trim();
            var value = Unquote(part[(eq + 1)..]);
            if (value.Length == 0) continue;
            if (name.Equals(SessionCookie, StringComparison.OrdinalIgnoreCase)) found[SessionCookie] = value;
            else if (name.Equals(ClearanceCookie, StringComparison.OrdinalIgnoreCase)) found[ClearanceCookie] = value;
        }
        return found;
    }

    /// <summary>POESESSID is 32 hex characters; anything else is worth a warning (but is still saved).</summary>
    public static bool LooksLikeSessionId(string value) => Regex.IsMatch(value, "^[0-9a-fA-F]{32}$");

    /// <summary>A pasted User-Agent, minus a copied <c>user-agent:</c> label and quotes. Null when empty.</summary>
    public static string? CleanUserAgent(string? input)
    {
        var text = (input ?? "").Trim();
        if (text.StartsWith("user-agent:", StringComparison.OrdinalIgnoreCase)) text = text["user-agent:".Length..];
        text = Unquote(text);
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// The league the user picked: a number from <paramref name="leagues"/> (1-based), or a typed
    /// name. A name matching a listed league in any letter case becomes that league's exact spelling,
    /// since league names are case-sensitive. A name not in the list is kept as typed (a league may go
    /// live after the list was fetched). Null means keep the current league: empty input, 0, or a number
    /// out of range.
    /// </summary>
    public static string? ResolveLeague(string? input, IReadOnlyList<string> leagues)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0) return null;

        if (int.TryParse(text, out var number))
            return number >= 1 && number <= leagues.Count ? leagues[number - 1] : null;

        return leagues.FirstOrDefault(l => l.Equals(text, StringComparison.OrdinalIgnoreCase)) ?? Unquote(text);
    }

    /// <summary>A secret shown on screen: first and last 4 characters plus the length, enough to compare with the browser.</summary>
    public static string Mask(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return "(not set)";
        return secret.Length < 12
            ? $"{new string('*', secret.Length)} ({secret.Length} chars)"
            : $"{secret[..4]}...{secret[^4..]} ({secret.Length} chars)";
    }

    private static string Unquote(string value) => value.Trim().Trim('"', '\'').Trim();
}
