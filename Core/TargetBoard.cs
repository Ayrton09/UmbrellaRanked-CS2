namespace UmbrellaRanked.Core;

/// <summary>The players ranked right above (target) and right below (nemesis), null when there is none.</summary>
public sealed record TargetPair(int Position, string? TargetSteamId, string? NemesisSteamId);

/// <summary>
/// Who hunts whom this round. The pairs are replaced as a whole when a round ends, so they
/// never change in the middle of one, except for a player who resets their rank. Game thread only, except <see cref="Build"/>.
/// </summary>
public sealed class TargetBoard
{
    private Dictionary<string, TargetPair> _pairs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? Target, string? Nemesis)> _announced = new(StringComparer.Ordinal);

    public int Count => _pairs.Count;

    /// <param name="ranking">Every ranked SteamID, first place first.</param>
    /// <param name="players">Players who need a pair. The ones who are not ranked get none.</param>
    public static Dictionary<string, TargetPair> Build(IReadOnlyList<string> ranking, IReadOnlyCollection<string> players)
    {
        var wanted = new HashSet<string>(players, StringComparer.Ordinal);
        var pairs = new Dictionary<string, TargetPair>(StringComparer.Ordinal);
        for (var index = 0; index < ranking.Count && pairs.Count < wanted.Count; index++)
        {
            if (wanted.Contains(ranking[index]))
            {
                pairs[ranking[index]] = new TargetPair(
                    index + 1,
                    index > 0 ? ranking[index - 1] : null,
                    index + 1 < ranking.Count ? ranking[index + 1] : null);
            }
        }

        return pairs;
    }

    public void Replace(Dictionary<string, TargetPair> pairs)
    {
        _pairs = pairs;
    }

    /// <summary>For a player who is no longer ranked: leaves them without target and nemesis.</summary>
    public void Remove(string steamId)
    {
        _pairs.Remove(steamId);
    }

    public TargetPair? Get(string steamId)
    {
        return _pairs.GetValueOrDefault(steamId);
    }

    public bool IsTarget(string? steamId, string? other)
    {
        return steamId != null && other != null &&
            string.Equals(_pairs.GetValueOrDefault(steamId)?.TargetSteamId, other, StringComparison.Ordinal);
    }

    public bool IsNemesis(string? steamId, string? other)
    {
        return steamId != null && other != null &&
            string.Equals(_pairs.GetValueOrDefault(steamId)?.NemesisSteamId, other, StringComparison.Ordinal);
    }

    /// <summary>
    /// Records what the player can see now (null for an absent player) and tells whether it is
    /// worth a message: something changed and at least one of the two is here.
    /// </summary>
    public bool ShouldAnnounce(string steamId, string? visibleTarget, string? visibleNemesis)
    {
        var current = (visibleTarget, visibleNemesis);
        var changed = !_announced.TryGetValue(steamId, out var previous) || previous != current;
        _announced[steamId] = current;
        return changed && (visibleTarget != null || visibleNemesis != null);
    }

    public void ForgetAnnounced(string steamId)
    {
        _announced.Remove(steamId);
    }
}
