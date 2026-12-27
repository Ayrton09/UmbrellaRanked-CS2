namespace UmbrellaRanked.Core;

public sealed record RankChange(string SteamId, int Previous, int Current);

/// <summary>
/// Remembers the last known position of the connected players and who is first, to tell
/// what changed between two round updates. Position 0 means not ranked. The first time a
/// player (or a leader) is seen only sets the baseline. Game thread only.
/// </summary>
public sealed class RoundRankTracker
{
    private readonly Dictionary<string, int> _positions = new(StringComparer.Ordinal);
    private string? _leaderSteamId;

    /// <summary>Stores the new positions and returns the ones that changed.</summary>
    public IReadOnlyList<RankChange> Update(IEnumerable<KeyValuePair<string, int>> positions)
    {
        var changes = new List<RankChange>();
        foreach (var (steamId, current) in positions)
        {
            // Dropping to 0 is a rank reset the player asked for: nothing to tell them.
            if (_positions.TryGetValue(steamId, out var previous) && previous != current && current > 0)
            {
                changes.Add(new RankChange(steamId, previous, current));
            }

            _positions[steamId] = current;
        }

        return changes;
    }

    /// <returns><c>true</c> when somebody else was first before.</returns>
    public bool UpdateLeader(string? steamId)
    {
        if (string.IsNullOrEmpty(steamId))
        {
            return false;
        }

        var changed = _leaderSteamId != null && !string.Equals(_leaderSteamId, steamId, StringComparison.Ordinal);
        _leaderSteamId = steamId;
        return changed;
    }

    public void Forget(string steamId)
    {
        _positions.Remove(steamId);
    }
}
