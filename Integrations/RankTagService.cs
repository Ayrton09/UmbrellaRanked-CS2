using System.Globalization;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;
using UmbrellaRanked.Config;
using UmbrellaRanked.Core;

namespace UmbrellaRanked.Integrations;

// Puts the rank position of a player on the cs2-tags ScoreTag and ChatTag. Everything but
// the database query runs on the game thread. Every decision comes from RankTagPolicy and
// every call to cs2-tags goes through Cs2TagsBridge.
internal sealed class RankTagService
{
    private enum BridgeState
    {
        NotTried,
        Ready,
        Missing,
        TooOld,
        Unusable
    }

    private sealed class PlayerTagState
    {
        public int Slot;
        public int? UserId;
        public AppliedRankTag? Applied;
        public bool Yielded;
    }

    private const long MissingRetryMilliseconds = 60_000;

    // Refreshes asked for by events (a player loaded, a reset, a prune) are merged: at most
    // one database query per this long. The periodic refresh keeps its own interval.
    private const long RefreshCoalesceMilliseconds = 5_000;

    // Passes in a row in which every player we tried failed before the bridge gives up.
    private const int FailedPassesBeforeFault = 5;

    private readonly UmbrellaRankedConfig.Cs2TagsSettings _settings;
    private readonly RankService _rankService;
    private readonly PlayerSessionService _sessionService;
    private readonly ILogger _logger;
    private readonly Func<IReadOnlyList<CCSPlayerController>?> _getPlayers;
    private readonly Func<bool> _isActive;
    private readonly Func<int> _getMinimumKills;
    private readonly Func<RankingMode> _getRankingMode;
    private readonly Func<int> _getHiddenInactiveDays;
    private readonly Action<Func<Task>, string> _runBackground;
    private readonly Action<Action> _enqueueMainThread;
    private readonly CancellationToken _shutdownToken;
    private readonly double _refreshIntervalMilliseconds;

    private readonly Dictionary<ulong, PlayerTagState> _states = new();
    private Dictionary<string, int> _positions = new(StringComparer.Ordinal);

    private Cs2TagsBridge? _bridge;
    private BridgeState _bridgeState = BridgeState.NotTried;
    private long _nextCreateRetryMilliseconds;
    private bool _bound;
    private bool _wasInactive;
    private bool _disposed;
    private bool _refreshFailureLogged;
    private bool _missingLogged;
    private long _lastRefreshMilliseconds = -1;
    private long _nextRefreshMilliseconds;
    private long _lastQueryMilliseconds;
    private int _failedPasses;
    private volatile bool _refreshRequested;
    private volatile bool _applyRequested;
    private volatile bool _refreshInFlight;

    public RankTagService(
        UmbrellaRankedConfig.Cs2TagsSettings settings,
        RankService rankService,
        PlayerSessionService sessionService,
        ILogger logger,
        Func<IReadOnlyList<CCSPlayerController>?> getPlayers,
        Func<bool> isActive,
        Func<int> getMinimumKills,
        Func<RankingMode> getRankingMode,
        Func<int> getHiddenInactiveDays,
        Action<Func<Task>, string> runBackground,
        Action<Action> enqueueMainThread,
        CancellationToken shutdownToken)
    {
        _settings = settings;
        _rankService = rankService;
        _sessionService = sessionService;
        _logger = logger;
        _getPlayers = getPlayers;
        _isActive = isActive;
        _getMinimumKills = getMinimumKills;
        _getRankingMode = getRankingMode;
        _getHiddenInactiveDays = getHiddenInactiveDays;
        _runBackground = runBackground;
        _enqueueMainThread = enqueueMainThread;
        _shutdownToken = shutdownToken;
        _refreshIntervalMilliseconds = settings.RefreshIntervalSeconds * 1000.0;
        _nextRefreshMilliseconds = Environment.TickCount64;
    }

    public void RequestRefresh()
    {
        _refreshRequested = true;
    }

    public void RequestApply()
    {
        _applyRequested = true;
    }

    // Position the player just saw with !rank: same number, no wait for the next refresh.
    public void ReportPosition(string steamId, int position)
    {
        if (!_disposed)
        {
            _positions[steamId] = position;
        }
    }

    public void Forget(int slot)
    {
        if (_states.Count == 0)
        {
            return;
        }

        List<ulong>? gone = null;
        foreach (var pair in _states)
        {
            if (pair.Value.Slot == slot)
            {
                (gone ??= []).Add(pair.Key);
            }
        }

        if (gone != null)
        {
            foreach (var key in gone)
            {
                _states.Remove(key);
                _positions.Remove(key.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    // Logs the state once so a missing or old cs2-tags shows up at boot, not at the first player.
    public void EnsureBridgeForStatus()
    {
        EnsureBridge(Environment.TickCount64);
    }

    public string StatusLine()
    {
        switch (_bridgeState)
        {
            case BridgeState.Missing:
                return "missing";
            case BridgeState.TooOld:
                return "too old";
            case BridgeState.Unusable:
                return "incompatible";
        }

        if (!_bound || _bridge == null || !_bridge.PeekAvailable())
        {
            return "waiting for cs2-tags";
        }

        var applied = 0;
        foreach (var state in _states.Values)
        {
            if (state.Applied != null)
            {
                applied++;
            }
        }

        var last = _lastRefreshMilliseconds < 0
            ? "never"
            : $"{Math.Max(0, (Environment.TickCount64 - _lastRefreshMilliseconds) / 1000)}s ago";
        return $"bound, applied {applied}, positions {_positions.Count}, last refresh {last}";
    }

    public void OnTick()
    {
        if (_disposed)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (_bridgeState == BridgeState.Missing && now >= _nextCreateRetryMilliseconds)
        {
            _applyRequested = true;
        }

        var terminal = _bridgeState is BridgeState.TooOld or BridgeState.Unusable or BridgeState.Missing;
        var due = !terminal
            && !_refreshInFlight
            && ((_refreshRequested && now - _lastQueryMilliseconds >= RefreshCoalesceMilliseconds)
                || now >= _nextRefreshMilliseconds);

        if (due)
        {
            // Runs the pending apply as part of the refresh, so it is not done twice in a tick.
            StartRefresh(now);
        }
        else if (_applyRequested)
        {
            ApplyAll();
        }
    }

    // Takes back every tag this service put on a player. Called when the plugin unloads. It
    // is tried even when the bridge gave up on cs2-tags, as long as an instance is there.
    public void ReleaseAll()
    {
        var bridge = _bridge;
        if (bridge == null)
        {
            return;
        }

        bridge.TryAcquire(out var rebound);
        if (rebound)
        {
            // Not the instance the tags were put on (or none): nothing of ours is in it.
            ForgetApplied();
        }
        else if (bridge.HasInstance)
        {
            var players = _getPlayers();
            if (players != null)
            {
                foreach (var player in players)
                {
                    if (TryGetState(player, out var state) && state.Applied != null)
                    {
                        Release(bridge, player, state, force: true);
                    }
                }
            }
        }

        _states.Clear();
    }

    public void Dispose()
    {
        _disposed = true;
        _bridge?.Detach();
        _bridge = null;
        _bound = false;
        _states.Clear();
        _positions.Clear();
    }

    private void StartRefresh(long now)
    {
        _refreshRequested = false;
        _lastQueryMilliseconds = now;
        _nextRefreshMilliseconds = now + (long)_refreshIntervalMilliseconds;

        // Also the periodic check that notices cs2-tags being unloaded or reloaded, which
        // gives no event, and that takes tags back when ranking was paused.
        ApplyAll();

        // No cs2-tags to put positions on (TagsApi is there but cs2-tags is not loaded): do
        // not ask the database. Binding again requests a refresh.
        if (!_bound)
        {
            return;
        }

        if (!_isActive())
        {
            _wasInactive = true;
            return;
        }

        var players = _getPlayers();
        if (players == null)
        {
            return;
        }

        var ids = new List<string>();
        foreach (var player in players)
        {
            if (TryGetEligibleSession(player, out var session))
            {
                ids.Add(session.SteamId);
            }
        }

        if (ids.Count == 0)
        {
            return;
        }

        _refreshInFlight = true;
        var minimumKills = _getMinimumKills();
        var rankingMode = _getRankingMode();
        var hiddenDays = _getHiddenInactiveDays();

        _runBackground(
            async () =>
            {
                IReadOnlyDictionary<string, int>? result = null;
                Exception? failure = null;

                try
                {
                    result = await _rankService.GetRankPositionsAsync(ids, minimumKills, rankingMode, hiddenDays, _shutdownToken);
                }
                catch (OperationCanceledException) when (_shutdownToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception)
                {
                    // Any other cancellation is a failure too, so the refresh is not left in flight.
                    failure = exception;
                }

                _enqueueMainThread(() => CompleteRefresh(ids, result, failure));
            },
            "cs2-tags position refresh");
    }

    private void CompleteRefresh(List<string> ids, IReadOnlyDictionary<string, int>? result, Exception? failure)
    {
        _refreshInFlight = false;
        if (_disposed)
        {
            return;
        }

        if (failure != null || result == null)
        {
            // The old positions stay in use. One warning, then debug, so a database that
            // is down does not flood the log once per interval.
            if (!_refreshFailureLogged)
            {
                _refreshFailureLogged = true;
                _logger.LogWarning(failure, "cs2-tags integration could not refresh rank positions. Keeping the previous ones.");
            }
            else
            {
                _logger.LogDebug(failure, "cs2-tags integration could not refresh rank positions.");
            }

            return;
        }

        _refreshFailureLogged = false;
        _lastRefreshMilliseconds = Environment.TickCount64;

        // A player with no row is not ranked: 0, which releases a tag that was applied.
        // Positions of players who were not in the query (they loaded or ran !rank meanwhile)
        // are kept.
        var queried = new HashSet<string>(ids, StringComparer.Ordinal);
        var fresh = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in _positions)
        {
            if (!queried.Contains(pair.Key))
            {
                fresh[pair.Key] = pair.Value;
            }
        }

        foreach (var id in ids)
        {
            fresh[id] = result.TryGetValue(id, out var position) ? position : 0;
        }

        _positions = fresh;
        ApplyAll();
    }

    private bool EnsureBridge(long now)
    {
        if (_bridgeState == BridgeState.Ready)
        {
            return true;
        }

        if (_bridgeState is BridgeState.TooOld or BridgeState.Unusable)
        {
            return false;
        }

        if (_bridgeState == BridgeState.Missing && now < _nextCreateRetryMilliseconds)
        {
            return false;
        }

        _bridge = Cs2TagsBridge.TryCreate(_logger, out var reason);
        if (_bridge != null)
        {
            _bridgeState = BridgeState.Ready;
            return true;
        }

        switch (reason)
        {
            case "missing":
                _bridgeState = BridgeState.Missing;
                _nextCreateRetryMilliseconds = now + MissingRetryMilliseconds;
                if (!_missingLogged)
                {
                    _missingLogged = true;
                    _logger.LogWarning("Cs2Tags is enabled but Umbrella Tags (TagsApi) is not installed. The integration stays off until it is installed.");
                }

                break;
            case "too old":
                _bridgeState = BridgeState.TooOld;
                _logger.LogWarning("The installed cs2-tags is too old: the Cs2Tags integration needs Umbrella Tags (https://github.com/Ayrton09/UmbrellaTags-CS2). The integration is off until the server restarts.");
                break;
            default:
                _bridgeState = BridgeState.Unusable;
                _logger.LogWarning("The installed cs2-tags API does not have what the Cs2Tags integration needs. The integration is off until the server restarts.");
                break;
        }

        return false;
    }

    private void ApplyAll()
    {
        _applyRequested = false;
        if (_disposed)
        {
            return;
        }

        var now = Environment.TickCount64;
        var active = _isActive();
        if (!active)
        {
            _wasInactive = true;
        }
        else if (_wasInactive)
        {
            _wasInactive = false;
            _refreshRequested = true;
        }

        if (!EnsureBridge(now) || _bridge == null)
        {
            _bound = false;
            ForgetApplied();
            return;
        }

        var bridge = _bridge;
        var available = bridge.TryAcquire(out var rebound);
        if (rebound)
        {
            // New instance or none: cs2-tags drops its overrides when it unloads.
            ForgetApplied();
            _failedPasses = 0;
            if (available)
            {
                _refreshRequested = true;
            }
        }

        _bound = available;
        if (!available)
        {
            return;
        }

        var players = _getPlayers();
        if (players == null)
        {
            return;
        }

        var attempted = 0;
        var failed = 0;
        foreach (var player in players)
        {
            var outcome = ApplyPlayer(bridge, player, active);
            if (outcome != PlayerOutcome.NotTried)
            {
                attempted++;
                if (outcome == PlayerOutcome.Failed)
                {
                    failed++;
                }
            }
        }

        // One failing player is skipped for the pass. Only when every player we tried failed,
        // pass after pass, is cs2-tags considered broken and left alone.
        if (attempted > 0)
        {
            _failedPasses = failed == attempted ? _failedPasses + 1 : 0;
            if (_failedPasses >= FailedPassesBeforeFault)
            {
                bridge.MarkFaulted();
            }
        }
    }

    private enum PlayerOutcome
    {
        NotTried,
        Done,
        Failed
    }

    private PlayerOutcome ApplyPlayer(Cs2TagsBridge bridge, CCSPlayerController player, bool active)
    {
        if (!TryGetState(player, out var state) || state.Yielded)
        {
            return PlayerOutcome.NotTried;
        }

        var steamId = _sessionService.TryGetSessionBySlot(player.Slot, out var session) ? session.SteamId : null;
        if (steamId == null)
        {
            return PlayerOutcome.NotTried;
        }

        int? position = _positions.TryGetValue(steamId, out var known) ? known : null;

        // Nothing to decide and nothing to take back: no need to touch cs2-tags.
        if (state.Applied == null && (position == null || !active))
        {
            return PlayerOutcome.NotTried;
        }

        var failuresBefore = bridge.FailureCount;
        var probed = bridge.TryProbeRole(player, out var role);
        if (bridge.FailureCount != failuresBefore)
        {
            return PlayerOutcome.Failed;
        }

        if (!probed)
        {
            // The player has no tag identity in cs2-tags yet: decide nothing.
            return PlayerOutcome.Done;
        }

        bool? hasOwnTag = !string.IsNullOrWhiteSpace(role);
        var currentScore = state.Applied?.ScoreTag != null ? bridge.GetAttribute(player, chat: false) : null;
        var currentChat = state.Applied?.ChatTag != null ? bridge.GetAttribute(player, chat: true) : null;
        if (bridge.FailureCount != failuresBefore)
        {
            return PlayerOutcome.Failed;
        }

        var decision = RankTagPolicy.Decide(
            active,
            hasOwnTag,
            position,
            _settings.MaxPosition,
            _settings.ScoreTag,
            _settings.ChatTag,
            state.Applied,
            currentScore,
            currentChat);

        switch (decision.Action)
        {
            case RankTagAction.Apply:
                var desired = decision.Desired!;
                if (desired.ScoreTag != null && desired.ScoreTag != state.Applied?.ScoreTag)
                {
                    bridge.Set(player, chat: false, desired.ScoreTag);
                }

                if (desired.ChatTag != null && desired.ChatTag != state.Applied?.ChatTag && bridge.FailureCount == failuresBefore)
                {
                    bridge.Set(player, chat: true, desired.ChatTag);
                }

                if (bridge.FailureCount != failuresBefore)
                {
                    return PlayerOutcome.Failed;
                }

                state.Applied = desired;
                break;
            case RankTagAction.Release:
                bridge.Reset(player, decision.ResetScore, decision.ResetChat);
                if (bridge.FailureCount != failuresBefore)
                {
                    return PlayerOutcome.Failed;
                }

                state.Applied = null;
                break;
            case RankTagAction.Yield:
                // Another plugin owns a value now. Put back only the fields that still hold
                // ours, then leave the player alone until they reconnect or cs2-tags reloads.
                bridge.Reset(player, decision.ResetScore, decision.ResetChat);
                if (bridge.FailureCount != failuresBefore)
                {
                    return PlayerOutcome.Failed;
                }

                state.Yielded = true;
                state.Applied = null;
                break;
        }

        return PlayerOutcome.Done;
    }

    // Used on unload, outside Decide: same rule, only fields that still hold our value.
    private static void Release(Cs2TagsBridge bridge, CCSPlayerController player, PlayerTagState state, bool force)
    {
        var applied = state.Applied;
        state.Applied = null;
        if (applied == null)
        {
            return;
        }

        var currentScore = applied.ScoreTag != null ? bridge.GetAttribute(player, chat: false, force) : null;
        var currentChat = applied.ChatTag != null ? bridge.GetAttribute(player, chat: true, force) : null;
        var (score, chat) = RankTagPolicy.FieldsToReset(applied, currentScore, currentChat);
        bridge.Reset(player, score, chat, force);
    }

    private void ForgetApplied()
    {
        foreach (var state in _states.Values)
        {
            state.Applied = null;
            state.Yielded = false;
        }
    }

    // A player is only tagged once cs2-tags would accept the call (authorized SteamID that
    // matches the session) and their stats are loaded, so a stale or guessed id never gets a tag.
    private bool TryGetEligibleSession(CCSPlayerController player, out PlayerSession session)
    {
        session = null!;
        if (player == null || !player.IsValid || player.IsBot)
        {
            return false;
        }

        var authorized = player.AuthorizedSteamID?.SteamId64;
        if (authorized == null || authorized.Value == 0 || authorized.Value != player.SteamID)
        {
            return false;
        }

        if (!_sessionService.TryGetSessionBySlot(player.Slot, out var found) || !found.IsLoaded || found.SteamId64 != authorized.Value)
        {
            return false;
        }

        session = found;
        return true;
    }

    private bool TryGetState(CCSPlayerController player, out PlayerTagState state)
    {
        state = null!;
        if (!TryGetEligibleSession(player, out var session))
        {
            return false;
        }

        var key = session.SteamId64;
        var userId = player.UserId;
        if (!_states.TryGetValue(key, out var existing) || existing.Slot != player.Slot || existing.UserId != userId)
        {
            // New connection of the same account: cs2-tags built a fresh tag for it.
            existing = new PlayerTagState { Slot = player.Slot, UserId = userId };
            _states[key] = existing;
        }

        state = existing;
        return true;
    }
}
