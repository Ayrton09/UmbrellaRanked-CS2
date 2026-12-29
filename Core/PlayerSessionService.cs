using System.Collections.Concurrent;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;
using UmbrellaRanked.Models;
using UmbrellaRanked.Utils;

namespace UmbrellaRanked.Core;

public sealed class PlayerSessionService
{
    private readonly ConcurrentDictionary<string, PlayerSession> _sessionsBySteamId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<int, string> _steamIdsBySlot = new();
    private readonly ConcurrentDictionary<int, (ulong Authorized, ulong Own)> _reportedMismatches = new();
    private readonly ILogger _logger;
    private readonly Func<bool> _allowUnauthenticatedSteamId;
    private int _connectedPlayerCount;

    /// <param name="allowUnauthenticatedSteamId">
    /// Whether a player without an authorized SteamID may be identified by the raw
    /// <c>SteamID</c> field. Only meant for <c>sv_lan 1</c> servers, where Steam never
    /// authorizes anybody. Read on the game thread.
    /// </param>
    public PlayerSessionService(ILogger logger, Func<bool>? allowUnauthenticatedSteamId = null)
    {
        _logger = logger;
        _allowUnauthenticatedSteamId = allowUnauthenticatedSteamId ?? (() => false);
    }

    public PlayerSession Attach(PlayerIdentity identity, DateTimeOffset nowUtc)
    {
        while (true)
        {
            var session = _sessionsBySteamId.GetOrAdd(
                identity.SteamId,
                _ => new PlayerSession(identity.SteamId, identity.SteamId64, identity.Name));

            if (!session.TryAttach(identity, nowUtc, out var newlyConnected))
            {
                // Evicted between GetOrAdd and the attach: drop the stale entry (if it is
                // still stored) and build a fresh session on the next pass.
                _sessionsBySteamId.TryRemove(new KeyValuePair<string, PlayerSession>(identity.SteamId, session));
                continue;
            }

            // A save of the previous connection, finishing on another thread, may have
            // evicted this session between GetOrAdd and Attach. Once attached it can no
            // longer be evicted, so it only has to be put back if it is missing.
            if (IsStored(identity.SteamId, session) || _sessionsBySteamId.TryAdd(identity.SteamId, session))
            {
                if (newlyConnected)
                {
                    Interlocked.Increment(ref _connectedPlayerCount);
                }

                _steamIdsBySlot[identity.Slot] = identity.SteamId;
                return session;
            }

            // Another session was stored meanwhile; the orphan had nothing pending
            // (it was evicted), so it can be dropped and the stored one attached.
        }
    }

    private bool IsStored(string steamId, PlayerSession session)
    {
        return _sessionsBySteamId.TryGetValue(steamId, out var stored) && ReferenceEquals(stored, session);
    }

    public bool TryResolveIdentity(CCSPlayerController? player, out PlayerIdentity identity)
    {
        identity = null!;

        if (!IsRealPlayer(player))
        {
            return false;
        }

        var steamId64 = TryGetSteamId64(player!);
        if (steamId64 == 0)
        {
            return false;
        }

        identity = new PlayerIdentity(
            steamId64,
            SteamIdConverter.ToStorageId(steamId64),
            StringSanitizer.SanitizePlayerName(player!.PlayerName),
            player.Slot,
            player.UserId);

        return true;
    }

    public bool TryGetSession(CCSPlayerController? player, out PlayerSession session)
    {
        session = null!;

        if (player == null || !player.IsValid)
        {
            return false;
        }

        if (_steamIdsBySlot.TryGetValue(player.Slot, out var steamId) &&
            steamId != null &&
            _sessionsBySteamId.TryGetValue(steamId, out var existingSession))
        {
            if (IsSameLivePlayer(player, existingSession))
            {
                session = existingSession;
                return true;
            }

            _steamIdsBySlot.TryRemove(player.Slot, out _);
        }

        if (!TryResolveIdentity(player, out var identity))
        {
            return false;
        }

        if (!_sessionsBySteamId.TryGetValue(identity.SteamId, out var matchedSession))
        {
            return false;
        }

        session = matchedSession;
        if (!session.TryAttach(identity, DateTimeOffset.UtcNow, out var newlyConnected))
        {
            session = null!;
            return false;
        }

        if (newlyConnected)
        {
            Interlocked.Increment(ref _connectedPlayerCount);
        }

        _steamIdsBySlot[player.Slot] = identity.SteamId;
        return true;
    }

    public bool TryGetSessionBySteamId(string steamId, out PlayerSession session)
    {
        return _sessionsBySteamId.TryGetValue(steamId, out session!);
    }

    public bool TryGetSessionBySlot(int slot, out PlayerSession session)
    {
        session = null!;

        if (_steamIdsBySlot.TryGetValue(slot, out var steamId) &&
            steamId != null &&
            _sessionsBySteamId.TryGetValue(steamId, out var matchedSession) &&
            // A player can get another slot on a map change, and the old one still points at
            // them until somebody else is identified there.
            matchedSession.Slot == slot)
        {
            session = matchedSession;
            return true;
        }

        return false;
    }

    public bool TryGetConnectedPlayer(PlayerSession session, out CCSPlayerController player)
    {
        player = null!;

        if (session.Slot < 0)
        {
            return false;
        }

        CCSPlayerController? current;
        try
        {
            current = Utilities.GetPlayerFromSlot(session.Slot);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Unable to resolve connected player for slot {Slot}.", session.Slot);
            return false;
        }

        if (!IsRealPlayer(current))
        {
            return false;
        }

        if (current!.UserId != session.UserId)
        {
            return false;
        }

        var steamId64 = TryGetSteamId64(current);
        if (steamId64 == 0 || steamId64 != session.SteamId64)
        {
            return false;
        }

        player = current;
        return true;
    }

    public void MarkPlayerLoaded(PlayerSession session, PlayerRankStats? stats, IReadOnlyCollection<WeaponStatEntry> weapons, DateTimeOffset nowUtc)
    {
        session.ApplyLoadedData(stats, weapons, nowUtc);
        RemoveIfCompleted(session);
    }

    public void MarkPlayerLoadFailed(PlayerSession session)
    {
        session.MarkLoadFailed(DateTimeOffset.UtcNow);

        // A failed load never becomes a save candidate, so this is the only place
        // that can evict the session of a player who left while it was loading.
        RemoveIfCompleted(session);
    }

    public void HandleDisconnect(int slot, DateTimeOffset nowUtc)
    {
        _reportedMismatches.TryRemove(slot, out _);

        var isCurrent = TryGetSessionBySlot(slot, out var session);
        _steamIdsBySlot.TryRemove(slot, out _);

        if (isCurrent && session.MarkDisconnected(nowUtc))
        {
            Interlocked.Decrement(ref _connectedPlayerCount);
        }
    }

    public int GetConnectedPlayerCount()
    {
        return Math.Max(0, Volatile.Read(ref _connectedPlayerCount));
    }

    public SessionServiceStatus GetStatus()
    {
        var sessions = _sessionsBySteamId.Values.ToArray();
        return new SessionServiceStatus(
            GetConnectedPlayerCount(),
            sessions.Length,
            sessions.Count(session => session.IsLoaded),
            sessions.Count(session => session.IsLoading),
            sessions.Count(session => session.HasPendingSave));
    }

    public void UpdateName(CCSPlayerController? player, string? name)
    {
        if (!TryGetSession(player, out var session))
        {
            return;
        }

        session.UpdateName(StringSanitizer.SanitizePlayerName(name));
    }

    public IReadOnlyList<PlayerSession> GetSaveCandidates(bool includeDisconnected, bool force)
    {
        return _sessionsBySteamId.Values
            .Where(session => session.IsLoaded)
            .Where(session => !session.IsResetInProgress)
            .Where(session => includeDisconnected || session.IsConnected)
            .Where(session => force || session.HasPendingSave)
            .ToList();
    }

    public IReadOnlyList<PlayerSession> GetSessionsDueForLoadRetry(DateTimeOffset nowUtc)
    {
        return _sessionsBySteamId.Values
            .Where(session => session.IsDueForLoadRetry(nowUtc))
            .ToList();
    }

    public IReadOnlyCollection<string> GetConnectedSteamIds()
    {
        return _sessionsBySteamId.Values
            .Where(session => session.IsConnected)
            .Select(session => session.SteamId)
            .ToArray();
    }

    public void RemoveIfCompleted(PlayerSession session)
    {
        // Check and eviction flag are one atomic step; see PlayerSession.TryMarkEvicted.
        if (!session.TryMarkEvicted())
        {
            return;
        }

        // Remove only if this exact session is still the one stored under the key.
        // A late-completing save of an old session must never evict the live
        // session created by a reconnect under the same SteamID.
        _sessionsBySteamId.TryRemove(new KeyValuePair<string, PlayerSession>(session.SteamId, session));
    }

    public IEnumerable<PlayerSession> GetAllSessions()
    {
        return _sessionsBySteamId.Values;
    }

    private static bool IsRealPlayer(CCSPlayerController? player)
    {
        return player != null && player.IsValid && !player.IsBot;
    }

    private ulong TryGetSteamId64(CCSPlayerController player)
    {
        var own = ReadOwnSteamId64(player);

        // Steam already vouched for this connection when its session was attached, so the
        // session keeps its player even if the authorized SteamID starts to read as another.
        if (own != 0 &&
            TryGetSessionBySlot(player.Slot, out var session) &&
            session.SteamId64 == own &&
            IsSessionOfConnection(session, player))
        {
            return own;
        }

        var authorized = ReadAuthorizedSteamId64(player);

        // The controller's SteamID is whatever the client claimed and has not been checked
        // against Steam, so alone it is only trusted when the server has no Steam auth at all.
        var steamId64 = SteamIdCheck.Resolve(authorized, own, _allowUnauthenticatedSteamId(), out var mismatch);
        if (mismatch)
        {
            ReportMismatch(player, authorized, own);
        }

        return steamId64;
    }

    private ulong ReadAuthorizedSteamId64(CCSPlayerController player)
    {
        try
        {
            return player.AuthorizedSteamID?.SteamId64 ?? 0;
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "AuthorizedSteamID lookup failed for slot {Slot}", player.Slot);
            return 0;
        }
    }

    private ulong ReadOwnSteamId64(CCSPlayerController player)
    {
        try
        {
            return player.SteamID;
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "SteamID lookup failed for slot {Slot}", player.Slot);
            return 0;
        }
    }

    // Once per slot and pair: this runs on every kill and every retry.
    private void ReportMismatch(CCSPlayerController player, ulong authorized, ulong own)
    {
        if (_reportedMismatches.TryGetValue(player.Slot, out var reported) && reported == (authorized, own))
        {
            return;
        }

        _reportedMismatches[player.Slot] = (authorized, own);
        _logger.LogWarning(
            "SteamID mismatch for {Name} in slot {Slot}: authorized as {Authorized}, but the player is {Own}. " +
            "Their stats are neither loaded nor saved until both match, so they cannot mix with another player's.",
            player.PlayerName,
            player.Slot,
            authorized,
            own);
    }

    private static bool IsSessionOfConnection(PlayerSession session, CCSPlayerController player)
    {
        return session.IsConnected && session.Slot == player.Slot && session.UserId == player.UserId;
    }

    private bool IsSameLivePlayer(CCSPlayerController player, PlayerSession session)
    {
        if (!IsRealPlayer(player) || !IsSessionOfConnection(session, player))
        {
            return false;
        }

        var steamId64 = TryGetSteamId64(player);
        return steamId64 != 0 && steamId64 == session.SteamId64;
    }
}
