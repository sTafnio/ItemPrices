using System.Globalization;
using System.Net.Http.Headers;

namespace ItemPrices.Core;

/// <summary>
/// Tracks PoE API rate limits per policy (search vs fetch).
/// </summary>
public sealed class RateLimiter
{
    private readonly Dictionary<string, PolicyState> _policies = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private DateTime _forcedWaitUntil = DateTime.MinValue;

    /// <summary>
    /// Wait if we're at capacity for any rule in the specified policy (or all if null).
    /// </summary>
    public async Task WaitForSlotAsync(string? policyNameFilter = null, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TimeSpan waitTime;
            string? waitReason;

            lock (_lock)
            {
                var now = DateTime.UtcNow;
                if (_forcedWaitUntil > now)
                {
                    waitTime = _forcedWaitUntil - now;
                    waitReason = "429 Rate Limit - Forced Wait";
                }
                else
                {
                    (waitTime, waitReason) = GetRequiredWait(policyNameFilter);
                }
            }

            if (waitTime <= TimeSpan.Zero)
                break;

            if (waitTime > TimeSpan.FromSeconds(1))
            {
                Console.WriteLine($"  [RATE LIMIT] Waiting {waitTime.TotalSeconds:F1}s for {waitReason}...");
            }

            await Task.Delay(waitTime, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Update rate limits from response headers.
    /// Tracks each policy (search, fetch) separately.
    /// </summary>
    public void UpdateFromHeaders(HttpResponseHeaders headers)
    {
        // Check for Retry-After header (429 response). Per RFC, it may be either a delay in
        // seconds or an absolute HTTP-date; handle both rather than silently ignoring the date form.
        if (headers.TryGetValues("Retry-After", out var retryValues))
        {
            var raw = retryValues.FirstOrDefault();
            int? retrySeconds = null;

            if (int.TryParse(raw, out var seconds))
            {
                retrySeconds = seconds;
            }
            else if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                         DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when))
            {
                retrySeconds = (int)Math.Ceiling(Math.Max(0, (when - DateTimeOffset.UtcNow).TotalSeconds));
            }

            if (retrySeconds is not null)
            {
                lock (_lock)
                {
                    _forcedWaitUntil = DateTime.UtcNow.AddSeconds(retrySeconds.Value + 1); // +1s buffer
                    Console.WriteLine($"[ERROR] 429 Too Many Requests! Waiting {retrySeconds}s...");
                }
            }
        }

        // Get policy name (e.g., "trade-search-request-limit" or "trade-fetch-request-limit")
        if (!headers.TryGetValues("x-rate-limit-policy", out var policyValues))
            return;

        var policyName = policyValues.FirstOrDefault();
        if (string.IsNullOrEmpty(policyName))
            return;

        if (!headers.TryGetValues("x-rate-limit-rules", out var rulesValues))
            return;

        var rulesString = rulesValues.FirstOrDefault();
        if (string.IsNullOrEmpty(rulesString))
            return;

        var ruleNames = rulesString.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var newRules = new List<RateLimitRule>();

        foreach (var ruleName in ruleNames)
        {
            var ruleLower = ruleName.ToLowerInvariant();
            var limitKey = $"x-rate-limit-{ruleLower}";
            var stateKey = $"{limitKey}-state";

            if (!headers.TryGetValues(limitKey, out var limitValues) ||
                !headers.TryGetValues(stateKey, out var stateValues))
                continue;

            var limitStr = limitValues.FirstOrDefault();
            var stateStr = stateValues.FirstOrDefault();

            if (string.IsNullOrEmpty(limitStr) || string.IsNullOrEmpty(stateStr))
                continue;

            // Parse all tiers (e.g., "8:10:60,15:60:120")
            var limits = limitStr.Split(',');
            var states = stateStr.Split(',');

            for (var i = 0; i < Math.Min(limits.Length, states.Length); i++)
            {
                var rule = ParseRule(ruleName, limits[i], states[i]);
                if (rule is not null)
                {
                    newRules.Add(rule);
                }
            }
        }

        lock (_lock)
        {
            // Update this specific policy's rules
            _policies[policyName] = new PolicyState(newRules, DateTime.UtcNow);
        }
    }

    private static RateLimitRule? ParseRule(string ruleName, string limitPart, string statePart)
    {
        // Limit format: max:period:timeout (e.g., "8:10:60")
        // State format: current:period:timeout (e.g., "1:10:0")
        var lParts = limitPart.Split(':');
        var sParts = statePart.Split(':');

        if (lParts.Length < 2 || sParts.Length < 1)
            return null;

        if (!int.TryParse(lParts[0], out var max) ||
            !int.TryParse(lParts[1], out var periodSeconds) ||
            !int.TryParse(sParts[0], out var current))
            return null;

        // Check if there's an active timeout (3rd field in state > 0)
        var activeTimeout = sParts.Length >= 3 && int.TryParse(sParts[2], out var timeout) && timeout > 0
            ? timeout
            : 0;

        return new RateLimitRule(ruleName, max, current, periodSeconds, activeTimeout);
    }

    private (TimeSpan Wait, string? Reason) GetRequiredWait(string? policyNameFilter = null)
    {
        var maxWait = TimeSpan.Zero;
        string? reason = null;
        var now = DateTime.UtcNow;

        foreach (var (policyName, state) in _policies)
        {
            // If filter provided, only check matching policies
            if (policyNameFilter != null && !policyName.Contains(policyNameFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            var elapsed = now - state.LastUpdated;

            foreach (var rule in state.Rules)
            {
                TimeSpan ruleWait;
                string ruleReason;

                // If there's an active timeout, wait that duration
                if (rule.ActiveTimeoutSeconds > 0)
                {
                    ruleWait = TimeSpan.FromSeconds(rule.ActiveTimeoutSeconds) - elapsed;
                    ruleReason = $"Timeout active for {rule.RuleName} ({rule.ActiveTimeoutSeconds}s) [{policyName}]";
                }
                // If at or over capacity, wait for the period to reset
                else if (rule.Current >= rule.Max)
                {
                    ruleWait = TimeSpan.FromSeconds(rule.PeriodSeconds) - elapsed;
                    ruleReason = $"Hit {rule.RuleName} limit ({rule.Current}/{rule.Max} in {rule.PeriodSeconds}s) [{policyName}]";
                }
                else
                {
                    continue;
                }

                // Add a small buffer (500ms) to ensure we actually clear the window on the server
                if (ruleWait > TimeSpan.Zero)
                {
                    ruleWait = ruleWait.Add(TimeSpan.FromMilliseconds(500));
                }

                if (ruleWait > maxWait)
                {
                    maxWait = ruleWait;
                    reason = ruleReason;
                }
            }
        }

        return (maxWait, reason);
    }
}

internal sealed record PolicyState(List<RateLimitRule> Rules, DateTime LastUpdated);

internal sealed record RateLimitRule(
    string RuleName,
    int Max,
    int Current,
    int PeriodSeconds,
    int ActiveTimeoutSeconds
);
