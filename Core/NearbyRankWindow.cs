using UmbrellaRanked.Models;

namespace UmbrellaRanked.Core;

public sealed record NearbyRankRow(int Position, RankWindowEntry Entry, bool IsCaller);

public sealed record NearbyRanksResult(int Position, IReadOnlyList<NearbyRankRow> Rows);

public static class NearbyRankWindow
{
    // Picks the rows shown to the caller out of a larger ordered slice. The window has a
    // constant size, min(2 * range + 1, rows), and slides at the edges of the ranking.
    // offset is the zero based position of rows[0] in the full ordered ranking.
    public static IReadOnlyList<NearbyRankRow> Select(IReadOnlyList<RankWindowEntry> rows, int offset, string callerSteamId, int range)
    {
        var index = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (string.Equals(rows[i].SteamId, callerSteamId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return [];
        }

        var size = Math.Min(2 * range + 1, rows.Count);
        var start = Math.Clamp(index - range, 0, rows.Count - size);
        var selected = new List<NearbyRankRow>(size);
        for (var i = start; i < start + size; i++)
        {
            selected.Add(new NearbyRankRow(offset + i + 1, rows[i], i == index));
        }

        return selected;
    }
}
