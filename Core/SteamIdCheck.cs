namespace UmbrellaRanked.Core;

/// <summary>
/// Decides which SteamID a player's stats are stored under. CounterStrikeSharp reads the
/// authorized SteamID through a pointer into engine memory kept per slot, so it is only
/// trusted when the player's own controller agrees: loading the wrong one would hand the
/// player the stats of somebody else, and save their name and kills over that row.
/// </summary>
public static class SteamIdCheck
{
    /// <param name="authorized">The SteamID validated by Steam, 0 when there is none yet.</param>
    /// <param name="own">The SteamID in the player's controller, 0 when it is not set yet.</param>
    /// <param name="allowUnauthenticated">Whether <paramref name="own"/> is enough on its own (LAN servers).</param>
    /// <param name="mismatch">Both are known and belong to different players.</param>
    /// <returns>The SteamID to use, or 0 when the player cannot be identified for now.</returns>
    public static ulong Resolve(ulong authorized, ulong own, bool allowUnauthenticated, out bool mismatch)
    {
        mismatch = authorized != 0 && own != 0 && authorized != own;
        if (mismatch)
        {
            return 0;
        }

        if (authorized != 0)
        {
            return authorized;
        }

        return allowUnauthenticated ? own : 0;
    }
}
