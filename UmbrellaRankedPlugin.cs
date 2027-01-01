using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using UmbrellaRanked.Config;
using UmbrellaRanked.Core;
using UmbrellaRanked.Data;
using UmbrellaRanked.Integrations;
using UmbrellaRanked.Menus;
using UmbrellaRanked.Models;
using UmbrellaRanked.Utils;
using CssTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace UmbrellaRanked;

[MinimumApiVersion(380)]
public sealed class UmbrellaRankedPlugin : BasePlugin, IPluginConfig<UmbrellaRankedConfig>
{
    private const int ConfigVersion = 1;
    private const int MinimumAllowedKillsRequired = 100;
    private const int MaximumAllowedPruneInactiveDays = 3650;
    private const int LeaderboardNameCharacters = 20;
    private const double MinimumAllowedAutosaveIntervalSeconds = 10.0;
    private const double MinimumAllowedPruneCheckIntervalHours = 0.1;
    private const double MaximumAllowedTopCacheSeconds = 3600.0;
    private const int MaximumAllowedPointValue = 10000;
    private const int MaxPlayerSlots = 64;
    private const int MaximumAllowedListSize = 500;
    private const int MaximumAllowedSqliteBusyTimeoutSeconds = SqliteRankRepository.MaxBusyTimeoutSeconds;
    private const double LoadRetryScanIntervalMilliseconds = 1000.0;
    private const double MissingSteamIdWarningSeconds = 60.0;
    // The MVP and the round result are paid around round_end, in no fixed order.
    private const long RoundUpdateDelayMilliseconds = 1000;
    private const double MapEndFlushTimeoutSeconds = 10.0;
    private const double UnloadFlushTimeoutSeconds = 30.0;
    private const string TopPlayersMenuContext = "ranked.top.players";
    private const string TopKdaMenuContext = "ranked.top.kda";
    private const string TopAssistsMenuContext = "ranked.top.assists";
    private const string TopTimeMenuContext = "ranked.top.time";
    private const string TopTeamkillsMenuContext = "ranked.top.teamkills";
    private const string TopWeaponsMenuContext = "ranked.top.weapons";
    private const string ResetRankMenuContext = "ranked.reset";
    private static readonly IReadOnlyList<WeaponCategoryDefinition> WeaponCategoryDefinitions =
    [
        new("rifles", "weapon.category.rifles"),
        new("snipers", "weapon.category.snipers"),
        new("pistols", "weapon.category.pistols"),
        new("smgs", "weapon.category.smgs"),
        new("heavy", "weapon.category.heavy"),
        new("grenades", "weapon.category.grenades"),
        new("melee", "weapon.category.melee"),
        new("other", "weapon.category.other")
    ];

    private IRankRepository? _repository;
    private PlayerSessionService? _sessionService;
    private WeaponStatsService? _weaponStatsService;
    private CommandCooldownService? _commandCooldownService;
    private PlaytimeService? _playtimeService;
    private RankService? _rankService;
    private AutosaveService? _autosaveService;
    private WasdMenuService? _wasdMenuService;
    private CssTimer? _pruneTimer;
    private CancellationTokenSource _shutdown = new();
    private CancellationToken _shutdownToken;
    private bool _loadConnectedPlayersWhenGlobalsAreReady;
    private readonly Queue<Action> _mainThreadActions = new();
    private readonly object _mainThreadActionsLock = new();
    private string _currentMapName = string.Empty;
    private bool _isUnloading;
    private bool _entitySystemReady;
    private bool _matchResultRecorded;
    private bool _shutdownFlushed;
    private bool _startupPrunePending;
    private readonly RoundParticipation _roundParticipation = new();
    private Dictionary<string, string>? _englishFallback;

    // Objective rewards that can be farmed are paid once per round. Game thread only.
    private readonly HashSet<int> _rewardedHostagesThisRound = new();
    private readonly HashSet<int> _c4PickUpRewardedSlotsThisRound = new();
    private readonly HashSet<int> _defuseStartRewardedSlotsThisRound = new();
    private readonly FireDamageTracker _fireDamage = new();

    // Pending round update: TickCount64 at which it runs, null when there is none.
    private readonly RoundRankTracker _roundRankTracker = new();
    private readonly TargetBoard _targetBoard = new();
    private long? _roundUpdateDueTick;
    private volatile bool _roundUpdateInFlight;
    private CachedBoolCvar? _teammatesAreEnemiesCvar;
    private CachedBoolCvar? _svLanCvar;

    // Players who reached connect_full without an authorized SteamID yet. Only touched
    // on the game thread.
    private readonly Dictionary<int, PendingIdentity> _pendingIdentitySlots = new();
    private long _lastLoadRetryScanTick;

    // Null unless Cs2Tags.Enabled is true: with the integration off nothing of it runs.
    private RankTagService? _rankTagService;

    public override string ModuleName => "Umbrella Ranked System";
    // Names registered for the nearby ranks command (without css_), for the status line and
    // the bare chat words. Filled once in RegisterPluginCallbacks.
    private IReadOnlyList<string> _nearbyCommandNames = [];
    private readonly HashSet<string> _nearbyChatWords = new(StringComparer.Ordinal);
    // The bare chat words of the target and nemesis commands; true for the nemesis ones.
    private readonly Dictionary<string, bool> _targetChatWords = new(StringComparer.Ordinal);

    public override string ModuleVersion => "1.8.0";
    public override string ModuleAuthor => "Ayrton09";
    public override string ModuleDescription => string.Empty;

    // Must stay a public field: CSSharp's RegisterFakeConVars only scans fields, so
    // a property here is silently never registered as a console command.
    public readonly FakeConVar<bool> CompetitiveEnabledCvar = new(
        "css_rank_enabled",
        "Enables competitive rank tracking. 0 pauses it; playtime keeps counting.",
        true);

    public UmbrellaRankedConfig Config { get; set; } = new();

    public void OnConfigParsed(UmbrellaRankedConfig config)
    {
        config.Version = ConfigVersion;
        config.MySql ??= new UmbrellaRankedConfig.MySqlConnectionSettings();
        config.Sqlite ??= new UmbrellaRankedConfig.SqliteConnectionSettings();
        config.DisabledRankMapPatterns ??= [];
        config.Points ??= new UmbrellaRankedConfig.PointsSettings();
        config.Top1Sound ??= new UmbrellaRankedConfig.Top1SoundSettings();
        config.Cs2Tags ??= new UmbrellaRankedConfig.Cs2TagsSettings();
        foreach (var warning in UmbrellaRankedConfig.Cs2TagsSettings.Normalize(config.Cs2Tags))
        {
            Logger.LogWarning("{Warning}", warning);
        }
        config.NearbyRanks ??= new UmbrellaRankedConfig.NearbyRanksSettings();
        foreach (var warning in UmbrellaRankedConfig.NearbyRanksSettings.Normalize(config.NearbyRanks))
        {
            Logger.LogWarning("{Warning}", warning);
        }
        config.RoundEnd ??= new UmbrellaRankedConfig.RoundEndSettings();
        config.DisabledRankMapPatterns = config.DisabledRankMapPatterns
            .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
            .Select(pattern => pattern.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (config.MinimumKillsRequired < MinimumAllowedKillsRequired)
        {
            Logger.LogWarning(
                "MinimumKillsRequired cannot be lower than {Minimum}. Clamping to {Minimum}.",
                MinimumAllowedKillsRequired,
                MinimumAllowedKillsRequired);
            config.MinimumKillsRequired = MinimumAllowedKillsRequired;
        }

        if (config.MinimumPlayersForStats < 1)
        {
            Logger.LogWarning("MinimumPlayersForStats cannot be lower than 1. Clamping to 1.");
            config.MinimumPlayersForStats = 1;
        }

        if (config.CommandCooldownSeconds < 0)
        {
            Logger.LogWarning("CommandCooldownSeconds cannot be negative. Clamping to 0.");
            config.CommandCooldownSeconds = 0;
        }

        if (config.AutosaveIntervalSeconds < 0)
        {
            Logger.LogWarning("AutosaveIntervalSeconds cannot be negative. Clamping to 0.");
            config.AutosaveIntervalSeconds = 0;
        }
        else if (config.AutosaveIntervalSeconds > 0 && config.AutosaveIntervalSeconds < MinimumAllowedAutosaveIntervalSeconds)
        {
            // 0 keeps the autosave disabled; only positive values are clamped to the floor.
            Logger.LogWarning(
                "AutosaveIntervalSeconds cannot be lower than {Minimum} (0 disables it). Clamping to {Minimum}.",
                MinimumAllowedAutosaveIntervalSeconds,
                MinimumAllowedAutosaveIntervalSeconds);
            config.AutosaveIntervalSeconds = MinimumAllowedAutosaveIntervalSeconds;
        }

        if (!Enum.IsDefined(config.PruneMode))
        {
            Logger.LogWarning("PruneMode must be Delete or Hide. Falling back to Delete.");
            config.PruneMode = PruneMode.Delete;
        }

        if (config.PruneInactiveDays < 0)
        {
            Logger.LogWarning("PruneInactiveDays cannot be negative. Disabling the inactive player prune.");
            config.PruneInactiveDays = 0;
        }
        else if (config.PruneInactiveDays > MaximumAllowedPruneInactiveDays)
        {
            Logger.LogWarning(
                "PruneInactiveDays cannot be higher than {Maximum}. Clamping to {Maximum}.",
                MaximumAllowedPruneInactiveDays,
                MaximumAllowedPruneInactiveDays);
            config.PruneInactiveDays = MaximumAllowedPruneInactiveDays;
        }

        if (!Enum.IsDefined(config.RankingMode))
        {
            Logger.LogWarning("RankingMode must be Points or Kda. Falling back to Points.");
            config.RankingMode = RankingMode.Points;
        }

        // After RankingMode: Targets depends on it.
        config.Targets ??= new UmbrellaRankedConfig.TargetsSettings();
        foreach (var warning in UmbrellaRankedConfig.TargetsSettings.Normalize(config.Targets, config.RankingMode, config.NearbyRanks.Commands))
        {
            Logger.LogWarning("{Warning}", warning);
        }

        if (!Enum.IsDefined(config.Top1Sound.PlaybackMode))
        {
            Logger.LogWarning("Top1Sound.PlaybackMode must be Disabled, ClientCommand or SoundEvent. Falling back to ClientCommand.");
            config.Top1Sound.PlaybackMode = SoundPlaybackMode.ClientCommand;
        }

        if (!Enum.IsDefined(config.MySql.SslMode))
        {
            Logger.LogWarning("MySql.SslMode must be None, Preferred, Required, VerifyCA or VerifyFull. Falling back to Preferred.");
            config.MySql.SslMode = DatabaseSslMode.Preferred;
        }

        if (config.PruneCheckIntervalHours < 0)
        {
            Logger.LogWarning("PruneCheckIntervalHours cannot be negative. Clamping to 0.");
            config.PruneCheckIntervalHours = 0;
        }
        else if (config.PruneCheckIntervalHours > 0 && config.PruneCheckIntervalHours < MinimumAllowedPruneCheckIntervalHours)
        {
            Logger.LogWarning(
                "PruneCheckIntervalHours cannot be lower than {Minimum} (0 disables it). Clamping to {Minimum}.",
                MinimumAllowedPruneCheckIntervalHours,
                MinimumAllowedPruneCheckIntervalHours);
            config.PruneCheckIntervalHours = MinimumAllowedPruneCheckIntervalHours;
        }

        if (config.ResetRankCooldownDays < 0)
        {
            Logger.LogWarning("ResetRankCooldownDays cannot be negative. Clamping to 0.");
            config.ResetRankCooldownDays = 0;
        }

        if (config.TopAnnouncementThreshold < 0)
        {
            Logger.LogWarning("TopAnnouncementThreshold cannot be negative. Clamping to 0.");
            config.TopAnnouncementThreshold = 0;
        }
        else if (config.TopAnnouncementThreshold > MaximumAllowedListSize)
        {
            Logger.LogWarning(
                "TopAnnouncementThreshold cannot be higher than {Maximum}. Clamping to {Maximum}.",
                MaximumAllowedListSize,
                MaximumAllowedListSize);
            config.TopAnnouncementThreshold = MaximumAllowedListSize;
        }

        if (config.LeaderboardLimit <= 0)
        {
            Logger.LogWarning("LeaderboardLimit must be greater than 0. Resetting to 50.");
            config.LeaderboardLimit = 50;
        }
        else if (config.LeaderboardLimit > MaximumAllowedListSize)
        {
            Logger.LogWarning(
                "LeaderboardLimit cannot be higher than {Maximum}. Clamping to {Maximum}.",
                MaximumAllowedListSize,
                MaximumAllowedListSize);
            config.LeaderboardLimit = MaximumAllowedListSize;
        }

        if (config.TopCacheSeconds < 0)
        {
            Logger.LogWarning("TopCacheSeconds cannot be negative. Clamping to 0.");
            config.TopCacheSeconds = 0;
        }
        else if (config.TopCacheSeconds > MaximumAllowedTopCacheSeconds)
        {
            Logger.LogWarning(
                "TopCacheSeconds cannot be higher than {Maximum}. Clamping to {Maximum}.",
                MaximumAllowedTopCacheSeconds,
                MaximumAllowedTopCacheSeconds);
            config.TopCacheSeconds = MaximumAllowedTopCacheSeconds;
        }

        NormalizePointSettings(config.Points);

        if (config.DatabaseMode == DatabaseMode.MySql)
        {
            if (string.IsNullOrWhiteSpace(config.MySql.Host) ||
                string.IsNullOrWhiteSpace(config.MySql.Database) ||
                string.IsNullOrWhiteSpace(config.MySql.Username))
            {
                throw new InvalidOperationException("MySQL mode requires Host, Database, and Username to be configured.");
            }

            if (config.MySql.ConnectionTimeoutSeconds == 0)
            {
                Logger.LogWarning("MySql.ConnectionTimeoutSeconds must be greater than 0. Resetting to 15.");
                config.MySql.ConnectionTimeoutSeconds = 15;
            }

            if (config.MySql.MaximumPoolSize == 0)
            {
                Logger.LogWarning("MySql.MaximumPoolSize must be greater than 0. Resetting to 50.");
                config.MySql.MaximumPoolSize = 50;
            }

            if (config.MySql.MinimumPoolSize > config.MySql.MaximumPoolSize)
            {
                Logger.LogWarning("MySql.MinimumPoolSize cannot be greater than MaximumPoolSize. Clamping to MaximumPoolSize.");
                config.MySql.MinimumPoolSize = config.MySql.MaximumPoolSize;
            }
        }

        if (config.DatabaseMode == DatabaseMode.Sqlite &&
            string.IsNullOrWhiteSpace(config.Sqlite.FilePath))
        {
            throw new InvalidOperationException("SQLite mode requires Sqlite.FilePath to be configured.");
        }

        if (config.DatabaseMode == DatabaseMode.Sqlite &&
            (config.Sqlite.BusyTimeoutSeconds < 0 || config.Sqlite.BusyTimeoutSeconds > MaximumAllowedSqliteBusyTimeoutSeconds))
        {
            var clamped = Math.Clamp(config.Sqlite.BusyTimeoutSeconds, 0, MaximumAllowedSqliteBusyTimeoutSeconds);
            Logger.LogWarning(
                "Sqlite.BusyTimeoutSeconds must be between 0 and {Maximum}. Clamping {Value} to {Clamped}.",
                MaximumAllowedSqliteBusyTimeoutSeconds,
                config.Sqlite.BusyTimeoutSeconds,
                clamped);
            config.Sqlite.BusyTimeoutSeconds = clamped;
        }

        Config = config;
    }

    public override void Load(bool hotReload)
    {
        _shutdown.Dispose();
        _shutdown = new CancellationTokenSource();
        _shutdownToken = _shutdown.Token;
        _isUnloading = false;
        _shutdownFlushed = false;
        LoadEnglishFallback();

        // On a fresh boot Load runs before the first map: touching entities then would
        // poison CSSharp's cached entity list for every plugin until a restart. After a
        // hot reload, or a `css_plugins load` in the middle of a map (which passes
        // hotReload = false), the map is already running and OnMapStart will not fire
        // again, so the current map has to be read here or map-pattern blocking is lost.
        // Server.MapName only reads the global vars and is null before a map exists.
        var runningMap = Server.MapName;
        _entitySystemReady = hotReload || !string.IsNullOrEmpty(runningMap);
        _currentMapName = _entitySystemReady ? runningMap ?? string.Empty : string.Empty;

        _teammatesAreEnemiesCvar = new CachedBoolCvar("mp_teammates_are_enemies", Logger);
        _svLanCvar = new CachedBoolCvar("sv_lan", Logger);
        _sessionService = new PlayerSessionService(Logger, IsSvLanServer);
        _weaponStatsService = new WeaponStatsService();
        _commandCooldownService = new CommandCooldownService();
        _playtimeService = new PlaytimeService(T);
        _repository = CreateRepository();
        _rankService = new RankService(_repository, _sessionService, _weaponStatsService, Logger);
        _autosaveService = new AutosaveService(this, _sessionService, _rankService, Logger);
        _wasdMenuService = new WasdMenuService { CloseLabel = player => T(player, "menu.close") };
        _rankTagService = Config.Cs2Tags.Enabled ? CreateRankTagService() : null;

        try
        {
            _repository.InitializeAsync(_shutdownToken).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            Logger.LogCritical(exception, "Umbrella Ranked failed to initialize its {DatabaseMode} backend. No fallback was attempted.", Config.DatabaseMode);
            throw;
        }

        CompetitiveEnabledCvar.ValueChanged += OnCompetitiveEnabledCvarChanged;
        RegisterPluginCallbacks();

        _autosaveService.Restart(Config.AutosaveIntervalSeconds);
        RestartPruneTimer();

        _loadConnectedPlayersWhenGlobalsAreReady = true;
        _pendingIdentitySlots.Clear();
        _lastLoadRetryScanTick = 0;

        Logger.LogInformation(
            "Umbrella Ranked {Version} loaded with the {Backend} backend (map: {Map}, hot reload: {HotReload}).",
            ModuleVersion,
            Config.DatabaseMode,
            string.IsNullOrEmpty(_currentMapName) ? "not started yet" : _currentMapName,
            hotReload);

        if (Config.PruneMode == PruneMode.Hide && Config.PruneInactiveDays > 0)
        {
            Logger.LogInformation(
                "PruneMode is Hide: players unseen for {Days} days are hidden from the rankings and nothing is deleted.",
                Config.PruneInactiveDays);
        }
        else if (Config.PruneOnStartup && Config.PruneInactiveDays > 0)
        {
            // Deferred to the first tick with the players attached, so the players who
            // are already connected (hot reload) are excluded from the prune.
            _startupPrunePending = true;
        }
    }

    [GameEventHandler]
    public HookResult OnServerPreShutdown(EventServerPreShutdown @event, GameEventInfo info)
    {
        FlushOnServerShutdown("server_pre_shutdown event");
        return HookResult.Continue;
    }

    // `quit` and a restart never call Unload, and not every path fires the game event, but
    // the engine always deactivates the game server Steam API on the way out.
    private void OnGameServerSteamAPIDeactivated()
    {
        FlushOnServerShutdown("Steam API deactivation");
    }

    /// <summary>
    /// CounterStrikeSharp never calls Unload when the server quits or restarts, so this is
    /// the only chance to save what is still in memory. Both triggers can fire for the same
    /// shutdown, so only the first one flushes, and Unload skips its own flush afterwards.
    /// </summary>
    private void FlushOnServerShutdown(string trigger)
    {
        if (_isUnloading || _autosaveService == null)
        {
            return;
        }

        // One flush per shutdown. The flag is set before the flush starts: with the
        // database down the flush can block for its whole timeout, and every later
        // trigger (and Unload) must not wait that long again.
        if (_shutdownFlushed)
        {
            return;
        }

        _shutdownFlushed = true;
        Logger.LogInformation("Flushing Umbrella Ranked stats on server shutdown ({Trigger}).", trigger);
        FlushWithTimeout(UnloadFlushTimeoutSeconds, "Server shutdown flush", "Stats that were not saved yet are lost.");
    }

    public override void Unload(bool hotReload)
    {
        _isUnloading = true;
        CompetitiveEnabledCvar.ValueChanged -= OnCompetitiveEnabledCvarChanged;
        ClearMainThreadQueue();

        try
        {
            _shutdown.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _pruneTimer?.Kill();
        _pruneTimer = null;

        try
        {
            _rankTagService?.ReleaseAll();
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Failed to take back the cs2-tags rank tags on unload.");
        }
        finally
        {
            // Always, so the bridge unsubscribes from cs2-tags.
            try
            {
                _rankTagService?.Dispose();
            }
            catch (Exception exception)
            {
                Logger.LogWarning(exception, "Failed to detach the cs2-tags integration on unload.");
            }
        }

        _rankTagService = null;

        _wasdMenuService?.CloseAll();
        _autosaveService?.Stop();

        // Skipped when the server shutdown flush already ran; a plain unload or reload flushes here.
        if (!_shutdownFlushed)
        {
            FlushWithTimeout(UnloadFlushTimeoutSeconds, "Final Umbrella Ranked flush", "Stats that were not saved yet are lost.");
        }

        try
        {
            _repository?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "Failed to dispose the Umbrella Ranked repository cleanly.");
        }

        _autosaveService?.Dispose();
        _wasdMenuService?.Dispose();
        _shutdown.Dispose();
    }

    [GameEventHandler]
    public HookResult OnPlayerConnectFull(EventPlayerConnectFull @event, GameEventInfo info)
    {
        _rankTagService?.RequestApply();
        if (IsRealPlayer(@event.Userid))
        {
            StartPlayerLoad(@event.Userid!);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnPlayerChangename(EventPlayerChangename @event, GameEventInfo info)
    {
        _sessionService?.UpdateName(@event.Userid, @event.Newname);
        return HookResult.Continue;
    }

    // Only needed to tell a fire assist from any other on a teamkill.
    [GameEventHandler]
    public HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (Config.IgnoreFireTeamKills &&
            Config.Points.TeamKillAssistPenalty > 0 &&
            @event.Userid is { IsValid: true } victim &&
            @event.Attacker is { IsValid: true } attacker)
        {
            _fireDamage.Record(victim.Slot, attacker.Slot, @event.Weapon);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (IsRealPlayer(@event.Userid))
        {
            _wasdMenuService?.Close(@event.Userid!);
        }

        // Read before the damage of this life is forgotten, whatever happens below.
        var assistWasOnlyFire = false;
        if (@event.Userid is { IsValid: true } deadPlayer)
        {
            assistWasOnlyFire = @event.Assister is { IsValid: true } fireAssister &&
                _fireDamage.HurtOnlyWithFire(deadPlayer.Slot, fireAssister.Slot);
            _fireDamage.ClearVictim(deadPlayer.Slot);
        }

        if (!TryGetCompetitiveRankService(out var rankService))
        {
            return HookResult.Continue;
        }

        var attacker = @event.Attacker;
        var victim = @event.Userid;
        var assister = @event.Assister;
        var isSuicide = IsRealPlayer(attacker) && IsSamePlayer(attacker, victim);
        var victimIsBot = victim is { IsValid: true, IsBot: true };
        // The victim only has to be a valid controller: killing a teammate bot is still
        // a teamkill, it just records no death because bots have no rank.
        var isTeamKill = IsRealPlayer(attacker) &&
            victim is { IsValid: true } &&
            !isSuicide &&
            IsSameTeam(attacker!, victim);

        if (isTeamKill && Config.IgnoreFireTeamKills && FireDamageTracker.IsFire(@event.Weapon))
        {
            // The teammate chose to cross the fire: nobody is penalized and it is not a
            // teamkill. The death itself is still recorded below, as in any teamkill.
        }
        else if (isTeamKill)
        {
            rankService.TryRecordTeamKill(attacker!, Config.Points.TeamKillPenalty, out var teamKillLost);
            NotifyPenalty(attacker!, "penalty.teamkill", teamKillLost);

            // Only a teammate of the victim: an enemy who had hurt them did nothing wrong.
            if (Config.Points.TeamKillAssistPenalty > 0 &&
                !(Config.IgnoreFireTeamKills && assistWasOnlyFire) &&
                IsRealPlayer(assister) &&
                !IsSamePlayer(assister, attacker) &&
                !IsSamePlayer(assister, victim) &&
                IsSameTeam(assister!, victim!))
            {
                rankService.TryRecordPoints(assister!, -Config.Points.TeamKillAssistPenalty, out var assistLost);
                NotifyPenalty(assister!, "penalty.teamkill_assist", assistLost);
            }
        }
        else if (IsRealPlayer(attacker) && !isSuicide)
        {
            var killPoints = ScoringRules.ApplyBotRule(GetKillPointValue(@event), victimIsBot, Config.BotKillPoints);
            var killedTarget = IsTargetOf(attacker!, victim);
            if (killedTarget)
            {
                killPoints *= Config.Targets.Multiplier;
            }

            if (rankService.TryRecordKill(attacker!, @event.Weapon, @event.Headshot, killPoints) && killedTarget && killPoints > 0)
            {
                NotifyTarget(attacker!, "target.bonus", victim!, killPoints);
            }
        }

        // The game also credits a teammate of the victim who had hurt them: that is no assist.
        var isAssist = !isSuicide &&
            !isTeamKill &&
            IsRealPlayer(assister) &&
            !IsSamePlayer(assister, attacker) &&
            !IsSamePlayer(assister, victim) &&
            !(victim is { IsValid: true } && IsSameTeam(assister!, victim));
        if (isAssist)
        {
            var assistPoints = ScoringRules.ApplyBotRule(Config.Points.Assist, victimIsBot, Config.BotKillPoints);
            var assistedOnTarget = IsTargetOf(assister!, victim);
            if (assistedOnTarget)
            {
                assistPoints *= Config.Targets.Multiplier;
            }

            if (rankService.TryRecordAssist(assister!, assistPoints) && assistedOnTarget && assistPoints > 0)
            {
                NotifyTarget(assister!, "target.bonus", victim!, assistPoints);
            }
        }

        if (IsRealPlayer(victim))
        {
            var nemesis = isSuicide || isTeamKill ? null : GetNemesisInvolved(victim!, attacker, isAssist ? assister : null);
            var nemesisPenalty = nemesis == null
                ? 0
                : IsSamePlayer(nemesis, attacker) ? GetKillPointValue(@event) : Config.Points.Assist;

            var deathPenalty = GetDeathPenaltyValue(@event, isSuicide, isTeamKill);
            rankService.TryRecordDeath(victim!, deathPenalty + nemesisPenalty, out var lost);

            // One message per death. The nemesis one tells the whole loss when deaths are
            // announced too, and only the extra part when they are not.
            if (nemesisPenalty > 0 && Config.Targets.Notify)
            {
                var announced = Config.NotifyPenalties ? lost : ScoringRules.NemesisLoss(lost, deathPenalty);
                if (announced > 0)
                {
                    NotifyTarget(victim!, "nemesis.penalty", nemesis!, announced);
                }
            }
            else if (lost > 0 && Config.NotifyPenalties)
            {
                PrintLocalized(victim!, isSuicide ? "penalty.suicide" : "penalty.death", lost);
            }
        }

        return HookResult.Continue;
    }

    /// <summary>With NotifyPenalties, tells the player the points they just lost.</summary>
    private void NotifyPenalty(CCSPlayerController player, string key, int lost)
    {
        if (lost > 0 && Config.NotifyPenalties)
        {
            PrintLocalized(player, key, lost);
        }
    }

    private bool IsTargetOf(CCSPlayerController hunter, CCSPlayerController? victim)
    {
        return Config.Targets.Enabled &&
            IsRealPlayer(victim) &&
            _targetBoard.IsTarget(TryGetStorageSteamId(hunter), TryGetStorageSteamId(victim!));
    }

    /// <returns>The victim's nemesis when they made the kill or assisted in it.</returns>
    private CCSPlayerController? GetNemesisInvolved(CCSPlayerController victim, CCSPlayerController? attacker, CCSPlayerController? assister)
    {
        if (!Config.Targets.Enabled || !Config.Targets.NemesisDeathPenalty)
        {
            return null;
        }

        var victimId = TryGetStorageSteamId(victim);
        if (IsRealPlayer(attacker) && _targetBoard.IsNemesis(victimId, TryGetStorageSteamId(attacker!)))
        {
            return attacker;
        }

        return IsRealPlayer(assister) && _targetBoard.IsNemesis(victimId, TryGetStorageSteamId(assister!))
            ? assister
            : null;
    }

    private void NotifyTarget(CCSPlayerController player, string key, CCSPlayerController other, int points)
    {
        if (Config.Targets.Notify && _sessionService?.TryGetSession(other, out var session) == true)
        {
            PrintLocalized(player, key, session.LastKnownName, points);
        }
    }

    // Fired for whatever dies that is not a player.
    [GameEventHandler]
    public HookResult OnOtherDeath(EventOtherDeath @event, GameEventInfo info)
    {
        if (Config.Points.ChickenKillPenalty <= 0 ||
            !IsChicken(@event.Othertype) ||
            !IsAimedWeapon(@event.Weapon) ||
            !TryGetCompetitiveRankService(out var rankService))
        {
            return HookResult.Continue;
        }

        // The low byte of a user id is the slot. With no attacker it is out of range, and the
        // lookup would hand back an unrelated entity as if it were a player.
        var slot = @event.Attacker & 0xFF;
        if (slot >= MaxPlayerSlots)
        {
            return HookResult.Continue;
        }

        var player = Utilities.GetPlayerFromSlot(slot);
        if (!IsRealPlayer(player))
        {
            return HookResult.Continue;
        }

        // Always announced: nobody expects a chicken to cost points.
        rankService.TryRecordPoints(player!, -Config.Points.ChickenKillPenalty, out var lost);
        if (lost > 0)
        {
            PrintLocalized(player!, "chicken.penalty", lost);
        }

        return HookResult.Continue;
    }

    private static bool IsChicken(string? entityType)
    {
        return string.Equals(entityType, "chicken", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entityType, "CChicken", StringComparison.OrdinalIgnoreCase);
    }

    // Guns, knives and the zeus. A grenade, fire or the bomb can catch a chicken by accident.
    private bool IsAimedWeapon(string? rawWeapon)
    {
        return _weaponStatsService != null &&
            ResolveWeaponCategoryId(_weaponStatsService.NormalizeWeaponName(rawWeapon)) is not ("grenades" or "other");
    }

    [GameEventHandler]
    public HookResult OnRoundMvp(EventRoundMvp @event, GameEventInfo info)
    {
        if (TryGetCompetitiveRankService(out var rankService) && IsRealPlayer(@event.Userid))
        {
            rankService.TryRecordMvp(@event.Userid!, Config.Points.Mvp);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnBombPlanted(EventBombPlanted @event, GameEventInfo info)
    {
        if (TryGetCompetitiveRankService(out var rankService) && IsRealPlayer(@event.Userid))
        {
            rankService.TryRecordPoints(@event.Userid!, Config.Points.BombPlant);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnBombBeginDefuse(EventBombBegindefuse @event, GameEventInfo info)
    {
        // Once per player and round, so tapping the bomb again pays nothing more.
        var player = @event.Userid;
        if (Config.Points.BombDefuseStart > 0 &&
            TryGetCompetitiveRankService(out var rankService) &&
            IsRealPlayer(player) &&
            _defuseStartRewardedSlotsThisRound.Add(player!.Slot))
        {
            rankService.TryRecordPoints(player, Config.Points.BombDefuseStart);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnBombDefused(EventBombDefused @event, GameEventInfo info)
    {
        if (TryGetCompetitiveRankService(out var rankService) && IsRealPlayer(@event.Userid))
        {
            rankService.TryRecordPoints(@event.Userid!, Config.Points.BombDefuse);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnBombExploded(EventBombExploded @event, GameEventInfo info)
    {
        if (TryGetCompetitiveRankService(out var rankService) && IsRealPlayer(@event.Userid))
        {
            rankService.TryRecordPoints(@event.Userid!, Config.Points.BombExplode);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnHostageRescued(EventHostageRescued @event, GameEventInfo info)
    {
        if (TryGetCompetitiveRankService(out var rankService) && IsRealPlayer(@event.Userid))
        {
            rankService.TryRecordPoints(@event.Userid!, Config.Points.HostageRescue);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        ResetObjectiveRoundState();
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnHostageFollows(EventHostageFollows @event, GameEventInfo info)
    {
        // Paid once per hostage and round, so picking the same hostage up again (or
        // passing it between teammates) earns nothing more.
        if (Config.Points.HostagePickUp > 0 &&
            TryGetCompetitiveRankService(out var rankService) &&
            IsRealPlayer(@event.Userid) &&
            _rewardedHostagesThisRound.Add(@event.Hostage))
        {
            rankService.TryRecordPoints(@event.Userid!, Config.Points.HostagePickUp);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnHostageKilled(EventHostageKilled @event, GameEventInfo info)
    {
        if (Config.Points.HostageKillPenalty > 0 &&
            TryGetCompetitiveRankService(out var rankService) &&
            IsRealPlayer(@event.Userid))
        {
            rankService.TryRecordPoints(@event.Userid!, -Config.Points.HostageKillPenalty, out var lost);
            NotifyPenalty(@event.Userid!, "penalty.hostage", lost);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnBombPickup(EventBombPickup @event, GameEventInfo info)
    {
        // The bomb handed out at spawn fires bomb_pickup too, during the freeze period,
        // so freeze time is skipped. Each player is paid once per round at most.
        var player = @event.Userid;
        if (Config.Points.C4PickUp > 0 &&
            !IsFreezePeriod() &&
            TryGetCompetitiveRankService(out var rankService) &&
            IsRealPlayer(player) &&
            _c4PickUpRewardedSlotsThisRound.Add(player!.Slot))
        {
            rankService.TryRecordPoints(player, Config.Points.C4PickUp);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnBombDropped(EventBombDropped @event, GameEventInfo info)
    {
        // A carrier who is killed drops the bomb too, and that costs nothing: the event
        // fires with the pawn already dying. Freeze time handoffs are not counted either,
        // matching C4PickUp.
        var player = @event.Userid;
        if (Config.Points.C4DropPenalty > 0 &&
            !IsFreezePeriod() &&
            TryGetCompetitiveRankService(out var rankService) &&
            IsRealPlayer(player) &&
            IsPlayerAlive(player!))
        {
            rankService.TryRecordPoints(player!, -Config.Points.C4DropPenalty, out var lost);
            NotifyPenalty(player!, "penalty.c4_drop", lost);
        }

        return HookResult.Continue;
    }

    private static bool IsPlayerAlive(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn.Value;
        return pawn is { IsValid: true } && pawn.LifeState == (byte)LifeState_t.LIFE_ALIVE;
    }

    private bool IsFreezePeriod()
    {
        try
        {
            return Utilities.GetGameRules()?.FreezePeriod == true;
        }
        catch (Exception exception)
        {
            Logger.LogDebug(exception, "Unable to read the freeze period state.");
            return false;
        }
    }

    [GameEventHandler]
    public HookResult OnRoundFreezeEnd(EventRoundFreezeEnd @event, GameEventInfo info)
    {
        SnapshotRoundParticipants();
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        if (TryGetCompetitiveRankService(out var rankService))
        {
            RecordRoundResults(@event.Winner, rankService);
            if (Config.RoundEnd.IsActive || Config.Targets.Enabled)
            {
                _roundUpdateDueTick = Environment.TickCount64 + RoundUpdateDelayMilliseconds;
            }
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnCsWinPanelMatch(EventCsWinPanelMatch @event, GameEventInfo info)
    {
        if (!_matchResultRecorded && TryGetCompetitiveRankService(out var rankService))
        {
            RecordMatchResults(rankService);
        }

        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnBeginNewMatch(EventBeginNewMatch @event, GameEventInfo info)
    {
        _matchResultRecorded = false;
        _roundParticipation.ClearMatch();
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnPlayerTeam(EventPlayerTeam @event, GameEventInfo info)
    {
        if (IsRealPlayer(@event.Userid))
        {
            _wasdMenuService?.Close(@event.Userid!);
        }

        return HookResult.Continue;
    }

    private void OnClientDisconnect(int playerSlot)
    {
        _rankTagService?.Forget(playerSlot);
        _pendingIdentitySlots.Remove(playerSlot);
        _fireDamage.ClearPlayer(playerSlot);

        if (_sessionService == null)
        {
            return;
        }

        PlayerSession? session = null;
        if (_sessionService.TryGetSessionBySlot(playerSlot, out var matchedSession))
        {
            session = matchedSession;
        }

        _wasdMenuService?.HandleDisconnect(playerSlot);
        _sessionService.HandleDisconnect(playerSlot, DateTimeOffset.UtcNow);

        if (session != null)
        {
            _commandCooldownService?.Clear(session.SteamId);
            _roundRankTracker.Forget(session.SteamId);
            _targetBoard.ForgetAnnounced(session.SteamId);

            if (!session.IsResetInProgress)
            {
                RunBackground(() => _rankService!.SaveSessionAsync(session, force: true, _shutdownToken), "disconnect save");
            }
        }
    }

    private void OnMapEnd()
    {
        FlushWithTimeout(MapEndFlushTimeoutSeconds, "Map-end flush", "Unsaved stats stay in memory and are retried on the next autosave.");
    }

    /// <summary>
    /// Flush that blocks the game thread for at most <paramref name="timeoutSeconds"/>,
    /// so an unreachable or locked database cannot stall the server. The flush runs on
    /// the thread pool: SQLite executes synchronously, so a cancellation token alone
    /// could never interrupt a statement that is already running.
    /// </summary>
    private void FlushWithTimeout(double timeoutSeconds, string context, string unsavedOutcome)
    {
        if (_autosaveService == null)
        {
            return;
        }

        var autosaveService = _autosaveService;
        var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        var flush = Task.Run(() => autosaveService.FlushAsync(force: true, includeDisconnected: true, deadline.Token));

        bool finished;
        try
        {
            finished = flush.Wait(TimeSpan.FromSeconds(timeoutSeconds));
        }
        catch (AggregateException exception) when (exception.Flatten().InnerExceptions.All(inner => inner is OperationCanceledException))
        {
            finished = true;
        }
        catch (AggregateException exception)
        {
            Logger.LogError(exception.Flatten(), "{Context} failed. {Outcome}", context, unsavedOutcome);
            deadline.Dispose();
            return;
        }

        if (!finished || deadline.IsCancellationRequested)
        {
            // Not disposed when still running: the flush keeps observing the token.
            Logger.LogWarning(
                "{Context} did not finish within {TimeoutSeconds}s. {Outcome}",
                context,
                timeoutSeconds,
                unsavedOutcome);
            return;
        }

        if (!flush.Result)
        {
            Logger.LogWarning("{Context} could not save every session. {Outcome}", context, unsavedOutcome);
        }

        deadline.Dispose();
    }

    private void OnMapStart(string mapName)
    {
        _currentMapName = mapName ?? string.Empty;
        _entitySystemReady = true;
        _matchResultRecorded = false;
        _roundParticipation.ClearMatch();
        ResetObjectiveRoundState();
        _rankTagService?.RequestApply();
    }

    private void ResetObjectiveRoundState()
    {
        _rewardedHostagesThisRound.Clear();
        _c4PickUpRewardedSlotsThisRound.Clear();
        _defuseStartRewardedSlotsThisRound.Clear();
        _fireDamage.Clear();
        _roundParticipation.ClearRound();
    }

    /// <summary>
    /// Taken when the freeze time ends: the players on a team at that moment are the
    /// ones who play the round (see <see cref="RoundParticipation"/>).
    /// </summary>
    private void SnapshotRoundParticipants()
    {
        if (_sessionService == null || IsWarmupPeriod() || !TryGetRealPlayers(out var players))
        {
            return;
        }

        var participants = new List<KeyValuePair<string, int>>();
        foreach (var player in players)
        {
            var team = (int)player.TeamNum;
            if (team > 1 && _sessionService.TryResolveIdentity(player, out var identity))
            {
                participants.Add(new KeyValuePair<string, int>(identity.SteamId, team));
            }
        }

        _roundParticipation.BeginRound(participants);
    }

    private string? TryGetStorageSteamId(CCSPlayerController player)
    {
        return _sessionService != null && _sessionService.TryResolveIdentity(player, out var identity)
            ? identity.SteamId
            : null;
    }

    private void OnServerPrecacheResources(ResourceManifest manifest)
    {
        var resourcePath = GetSoundResourcePath();
        if (!string.IsNullOrEmpty(resourcePath))
        {
            NativeAPI.AddResource(resourcePath);
        }
    }

    private void OnTick()
    {
        if (!_entitySystemReady)
        {
            return;
        }

        DrainMainThreadQueue();
        _wasdMenuService?.OnTick();
        LoadConnectedPlayersWhenGlobalsAreReady();
        RetryPendingLoads();
        RunDueRoundUpdate();
        _rankTagService?.OnTick();
    }

    private void RunDueRoundUpdate()
    {
        // A slow database never stacks updates: the next one waits for the one running.
        if (_roundUpdateDueTick is not { } dueTick ||
            _roundUpdateInFlight ||
            _isUnloading ||
            Environment.TickCount64 < dueTick)
        {
            return;
        }

        _roundUpdateDueTick = null;
        if (_sessionService == null || !IsCompetitiveRankingEnabledForCurrentMap())
        {
            return;
        }

        var steamIds = _sessionService.GetConnectedSteamIds();
        _roundUpdateInFlight = true;
        RunBackground(() => ExecuteRoundUpdateAsync(steamIds), "round update");
    }

    private async Task ExecuteRoundUpdateAsync(IReadOnlyCollection<string> steamIds)
    {
        try
        {
            var saved = await _autosaveService!.FlushAsync(force: true, includeDisconnected: true, _shutdownToken);
            _rankService!.InvalidateLeaderboardCache();
            _rankTagService?.RequestRefresh();

            // With some stats missing from the database the positions would be wrong.
            if (!saved)
            {
                return;
            }

            var hiddenDays = GetHiddenInactiveDays();
            var positions = Config.RoundEnd.NotifyRankChange
                ? await _rankService.GetRankPositionsAsync(steamIds, Config.MinimumKillsRequired, Config.RankingMode, hiddenDays, _shutdownToken)
                : null;
            var leader = Config.RoundEnd.AnnounceNewTop1
                ? await _rankService.GetLeaderSteamIdAsync(Config.MinimumKillsRequired, Config.RankingMode, hiddenDays, _shutdownToken)
                : null;

            var pairs = Config.Targets.Enabled
                ? TargetBoard.Build(await _rankService.GetRankingAsync(Config.MinimumKillsRequired, Config.RankingMode, hiddenDays, _shutdownToken), steamIds)
                : null;

            EnqueueMainThreadAction(() =>
            {
                if (pairs != null)
                {
                    _targetBoard.Replace(pairs);
                }

                AnnounceRoundChanges(positions, leader, pairs);
            });
        }
        finally
        {
            _roundUpdateInFlight = false;
        }
    }

    // Only names players who are here: an absent target or nemesis is still in effect if
    // they join before the round ends, but there is nobody to look for yet.
    /// <returns>The players who got a message, which already tells them their position.</returns>
    private HashSet<string> AnnounceTargets(IReadOnlyDictionary<string, TargetPair> pairs)
    {
        var told = new HashSet<string>(StringComparer.Ordinal);
        if (_sessionService == null || !Config.Targets.Notify)
        {
            return told;
        }

        foreach (var (steamId, pair) in pairs)
        {
            if (!_sessionService.TryGetSessionBySteamId(steamId, out var session) ||
                !_sessionService.TryGetConnectedPlayer(session, out var player))
            {
                continue;
            }

            var target = GetConnectedName(pair.TargetSteamId);
            var nemesis = GetConnectedName(pair.NemesisSteamId);
            if (!_targetBoard.ShouldAnnounce(
                steamId,
                target != null ? pair.TargetSteamId : null,
                nemesis != null ? pair.NemesisSteamId : null))
            {
                continue;
            }

            told.Add(steamId);
            if (target != null && nemesis != null)
            {
                PrintLocalized(player, "target.announce.both", pair.Position, target, nemesis);
            }
            else if (target != null)
            {
                PrintLocalized(player, "target.announce.target", pair.Position, target);
            }
            else
            {
                PrintLocalized(player, "target.announce.nemesis", pair.Position, nemesis!);
            }
        }

        return told;
    }

    private string? GetConnectedName(string? steamId)
    {
        return steamId != null &&
            _sessionService!.TryGetSessionBySteamId(steamId, out var session) &&
            _sessionService.TryGetConnectedPlayer(session, out _)
            ? session.LastKnownName
            : null;
    }

    private void AnnounceRoundChanges(
        IReadOnlyDictionary<string, int>? positions,
        string? leader,
        IReadOnlyDictionary<string, TargetPair>? pairs)
    {
        if (_sessionService == null)
        {
            return;
        }

        // A leader who is not here did not just take the lead in this server (a reset or a
        // prune moved them up), so only a connected one is announced.
        string? announcedLeader = null;
        if (_roundRankTracker.UpdateLeader(leader) &&
            _sessionService.TryGetSessionBySteamId(leader!, out var leaderSession) &&
            _sessionService.TryGetConnectedPlayer(leaderSession, out _))
        {
            announcedLeader = leader;
            BroadcastLocalized("announce.new_top1", leaderSession.LastKnownName);
            PlayTop1Sound();
        }

        var toldTheirPosition = pairs != null ? AnnounceTargets(pairs) : [];
        if (positions == null)
        {
            return;
        }

        var connected = positions
            .Where(entry => _sessionService.TryGetSessionBySteamId(entry.Key, out var session) && session.IsConnected)
            .ToList();
        foreach (var change in _roundRankTracker.Update(connected))
        {
            if (string.Equals(change.SteamId, announcedLeader, StringComparison.Ordinal) ||
                toldTheirPosition.Contains(change.SteamId) ||
                !_sessionService.TryGetSessionBySteamId(change.SteamId, out var session) ||
                !_sessionService.TryGetConnectedPlayer(session, out var player))
            {
                continue;
            }

            if (change.Previous <= 0)
            {
                PrintLocalized(player, "rank.change.entered", change.Current);
            }
            else if (change.Current < change.Previous)
            {
                PrintLocalized(player, "rank.change.up", change.Current, change.Previous - change.Current);
            }
            else
            {
                PrintLocalized(player, "rank.change.down", change.Current, change.Current - change.Previous);
            }
        }
    }

    private void OnClientAuthorized(int playerSlot, SteamID steamId)
    {
        _rankTagService?.RequestApply();

        // A player who reached connect_full before Steam authorized them is loaded as
        // soon as the authorization arrives instead of waiting for the next scan.
        if (_isUnloading || !_pendingIdentitySlots.ContainsKey(playerSlot))
        {
            return;
        }

        try
        {
            var player = Utilities.GetPlayerFromSlot(playerSlot);
            if (IsRealPlayer(player))
            {
                StartPlayerLoad(player!);
            }
        }
        catch (Exception exception)
        {
            Logger.LogDebug(exception, "Unable to load the authorized player in slot {Slot}.", playerSlot);
        }
    }

    private void OnRankCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player!, "rank.disabled");
            return;
        }

        RunBackground(() => ExecuteRankCommandAsync(session), "rank command");
    }

    private static int IndexOfRow(IReadOnlyList<NearbyRankRow> rows, NearbyRankRow target)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (ReferenceEquals(rows[i], target))
            {
                return i;
            }
        }

        return -1;
    }

    private void OnNearbyRanksCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player!, "rank.disabled");
            return;
        }

        RunBackground(() => ExecuteNearbyRanksCommandAsync(session), "nearby ranks command");
    }

    /// <summary>Tells a player who their target (or nemesis) is, the points between them and where they are.</summary>
    private void ShowTarget(CCSPlayerController? player, bool nemesis)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (TryAnswerTarget(player!, session, nemesis, out var absentId))
        {
            return;
        }

        RunBackground(async () =>
        {
            try
            {
                var stats = await _rankService!.GetSavedStatsAsync(absentId, _shutdownToken);
                QueueForSession(session, caller =>
                {
                    // Everything is checked again: the round may have ended, the ranking may
                    // have been paused or the other player may have joined in the meantime.
                    if (TryAnswerTarget(caller, session, nemesis, out var currentId))
                    {
                        return;
                    }

                    if (!string.Equals(currentId, absentId, StringComparison.Ordinal))
                    {
                        // These stats are of the previous one. Not read again: asking once more is enough.
                        PrintLocalized(caller, "rank.position.error");
                    }
                    else if (stats == null)
                    {
                        // Gone since the round ended: a prune deleted them.
                        PrintLocalized(caller, "target.pending");
                    }
                    else
                    {
                        PrintTarget(caller, session, nemesis, currentId, stats.Name, stats.Points);
                    }
                });
            }
            catch (Exception exception) when (!IsExpectedShutdownException(exception))
            {
                Logger.LogError(exception, "Failed to read the target of a player.");
                QueueForSession(session, caller =>
                {
                    // What is in memory now may be enough to answer without the database.
                    if (!TryAnswerTarget(caller, session, nemesis, out _))
                    {
                        PrintLocalized(caller, "rank.position.error");
                    }
                });
            }
        }, "target command");
    }

    /// <summary>
    /// Answers with what is in memory. Returns false when the other player is not there, with
    /// their SteamID in <paramref name="absentId"/>, and then their saved stats are needed.
    /// </summary>
    private bool TryAnswerTarget(CCSPlayerController player, PlayerSession session, bool nemesis, out string absentId)
    {
        absentId = string.Empty;
        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player, "rank.disabled");
            return true;
        }

        // Before the pair, because a reset takes the kills away a moment earlier.
        var kills = _rankService!.CaptureCurrentStats(session).Kills;
        if (kills < Config.MinimumKillsRequired)
        {
            PrintLocalized(player, "nearby.unranked", Config.MinimumKillsRequired - kills, kills, Config.MinimumKillsRequired);
            return true;
        }

        var pair = _targetBoard.Get(session.SteamId);
        if (pair == null)
        {
            PrintLocalized(player, "target.pending");
            return true;
        }

        var otherId = nemesis ? pair.NemesisSteamId : pair.TargetSteamId;
        if (otherId == null)
        {
            PrintLocalized(player, nemesis ? "nemesis.none" : "target.none");
            return true;
        }

        // Somebody who is or was just here: their points in memory are newer than the saved ones.
        if (_sessionService!.TryGetSessionBySteamId(otherId, out var other) && other.IsLoaded)
        {
            PrintTarget(player, session, nemesis, otherId, other.LastKnownName, other.Points);
            return true;
        }

        absentId = otherId;
        return false;
    }

    private void PrintTarget(CCSPlayerController player, PlayerSession session, bool nemesis, string otherId, string name, int points)
    {
        var ownPosition = _targetBoard.Get(session.SteamId)?.Position ?? 0;
        var position = nemesis ? ownPosition + 1 : ownPosition - 1;

        // The pairs last the whole round, so a target can be passed before it ends.
        var gap = (long)points - session.Points;
        var gapText = gap == 0
            ? T(player, "target.gap.tied")
            : T(player, gap > 0 ? "target.gap.ahead" : "target.gap.behind", Math.Abs(gap));
        PrintLocalized(player, nemesis ? "nemesis.info" : "target.info", position, ShortName(name), gapText, GetTeamText(player, otherId));
    }

    private string GetTeamText(CCSPlayerController player, string steamId)
    {
        if (!_sessionService!.TryGetSessionBySteamId(steamId, out var session) ||
            !_sessionService.TryGetConnectedPlayer(session, out var other))
        {
            return T(player, "target.offline");
        }

        return (CsTeam)other.TeamNum switch
        {
            CsTeam.CounterTerrorist => "CT",
            CsTeam.Terrorist => "T",
            _ => T(player, "target.spectator")
        };
    }

    private void OnTopCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player!, "rank.disabled");
            return;
        }

        RunBackground(() => ExecuteTopCommandAsync(session, Config.RankingMode, "top.title", TopPlayersMenuContext), "top command");
    }

    private void OnTopKdaCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player!, "rank.disabled");
            return;
        }

        RunBackground(() => ExecuteTopCommandAsync(session, RankingMode.Kda, "topkda.title", TopKdaMenuContext), "topkda command");
    }

    private void OnTopAssistCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player!, "rank.disabled");
            return;
        }

        RunBackground(() => ExecuteTopAssistCommandAsync(session), "topassist command");
    }

    private void OnTopTkCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player!, "rank.disabled");
            return;
        }

        RunBackground(() => ExecuteTopTkCommandAsync(session), "toptk command");
    }

    private void OnTopTimeCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        RunBackground(() => ExecuteTopTimeCommandAsync(session), "toptime command");
    }

    private void OnTopWeaponsCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player!, "rank.disabled");
            return;
        }

        RunBackground(() => ExecuteTopWeaponsMenuAsync(session), "topweapons command");
    }

    private void OnResetRankCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!TryPrepareLoadedPlayerCommand(player, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            PrintLocalized(player!, "rank.disabled");
            return;
        }

        if (!Config.AllowResetRank)
        {
            PrintLocalized(player!, "reset.disabled");
            return;
        }

        if (session.IsResetInProgress)
        {
            PrintLocalized(player!, "reset.in_progress");
            return;
        }

        var stats = _rankService!.CaptureCurrentStats(session);
        var remaining = GetResetCooldownRemaining(stats.LastResetUnixTime);
        if (remaining.HasValue)
        {
            PrintResetCooldown(player!, remaining.Value);
            return;
        }

        QueueForSession(session, connectedPlayer => OpenResetConfirmMenu(connectedPlayer, session.SteamId));
    }

    // Console and RCON callers get raw bytes, so the chat color codes (below 0x20) are dropped for them.
    private static void Reply(CCSPlayerController? player, CommandInfo commandInfo, string text)
    {
        if (player == null)
        {
            text = new string(text.Where(character => character >= ' ').ToArray());
        }

        commandInfo.ReplyToCommand(text);
    }

    private void OnPruneNowCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            Reply(player, commandInfo, T(player, "admin.permission"));
            return;
        }

        if (_repository == null)
        {
            Reply(player, commandInfo, T(player, "prune.data_loading"));
            return;
        }

        if (Config.PruneInactiveDays <= 0)
        {
            Reply(player, commandInfo, T(player, "prune.disabled"));
            return;
        }

        if (Config.PruneMode != PruneMode.Delete)
        {
            Reply(player, commandInfo, T(player, "prune.hide_mode"));
            return;
        }

        Reply(player, commandInfo, T(player, "prune.started"));
        var steamId = TryGetCallerSteamId(player);
        var excluded = GetPruneExclusions();
        RunBackground(() => PruneNowAsync(showStartedMessage: true, steamIdForReply: steamId, excluded), "manual prune");
    }

    private void OnRankStatusCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            Reply(player, commandInfo, T(player, "admin.permission"));
            return;
        }

        var sessions = _sessionService?.GetStatus() ?? new SessionServiceStatus(0, 0, 0, 0, 0);
        var autosave = _autosaveService?.GetStatus() ?? new AutosaveStatus(false, null, null, string.Empty);
        var rankStatus = _rankService?.GetStatus() ?? new RankServiceStatus(0, null);
        var activeMenus = _wasdMenuService?.ActiveMenuCount ?? 0;
        var competitiveEnabled = IsCompetitiveRankingEnabledForCurrentMap();

        Reply(player, commandInfo, "[Umbrella Ranked] Status");
        Reply(player, commandInfo, $"Backend: {Config.DatabaseMode} | Config: {(Config.Enabled ? "on" : "off")} | CVar: {(IsRuntimeRankCvarEnabled() ? "on" : "off")} | Competitive: {(competitiveEnabled ? "on" : "off")} | Mode: {Config.RankingMode}");
        Reply(player, commandInfo, $"Map: {GetCurrentMapDisplayName()} | Map blocked: {(IsCurrentMapRankDisabled() ? "yes" : "no")}");
        Reply(player, commandInfo, $"Prune: {(Config.PruneInactiveDays > 0 ? Config.PruneMode.ToString() : "off")} | Inactive days: {Config.PruneInactiveDays}");
        Reply(player, commandInfo, $"Players: connected {sessions.ConnectedPlayers}, loaded {sessions.LoadedSessions}, loading {sessions.LoadingSessions}, sessions {sessions.TotalSessions}");
        Reply(player, commandInfo, $"Pending saves: {sessions.PendingSaveSessions} | Autosave: {(autosave.IsRunning ? "on" : "off")} | Menus: {activeMenus}");
        Reply(player, commandInfo, $"Top cache: {rankStatus.CachedLeaderboardCount} entries | TTL: {Config.TopCacheSeconds:n0}s | Last refresh: {FormatStatusTime(rankStatus.LastCacheRefreshUtc)}");
        Reply(player, commandInfo, $"Nearby: {(_nearbyCommandNames.Count > 0 ? string.Join(", ", _nearbyCommandNames.Select(name => "css_" + name)) : "off")} | Range: {Config.NearbyRanks.Range}");
        Reply(player, commandInfo, $"Round end: update {(Config.RoundEnd.IsActive || Config.Targets.Enabled ? "on" : "off")} | Rank change messages: {(Config.RoundEnd.NotifyRankChange ? "on" : "off")} | New top 1: {(Config.RoundEnd.AnnounceNewTop1 ? "on" : "off")}");
        Reply(player, commandInfo, $"Targets: {(Config.Targets.Enabled ? $"on (x{Config.Targets.Multiplier}), {_targetBoard.Count} assigned" : "off")} | Nemesis penalty: {(Config.Targets.Enabled && Config.Targets.NemesisDeathPenalty ? "on" : "off")}");
        Reply(player, commandInfo, $"Penalty messages: {(Config.NotifyPenalties ? "on" : "off")}");
        Reply(player, commandInfo, $"cs2-tags: {(Config.Cs2Tags.Enabled ? _rankTagService?.StatusLine() ?? "off" : "off")}");
        Reply(player, commandInfo, $"Last autosave OK: {FormatStatusTime(autosave.LastSuccessUtc)} | Last error: {(string.IsNullOrWhiteSpace(autosave.LastError) ? "none" : autosave.LastError)}");
    }

    private HookResult OnSayCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!IsRealPlayer(player))
        {
            return HookResult.Continue;
        }

        var message = NormalizeChatMessage(commandInfo.ArgString);
        if (string.IsNullOrEmpty(message))
        {
            return HookResult.Continue;
        }

        var lowerMessage = message.ToLowerInvariant();
        switch (lowerMessage)
        {
            case "rank":
                OnRankCommand(player, commandInfo);
                return HookResult.Handled;
            case "top":
                OnTopCommand(player, commandInfo);
                return HookResult.Handled;
            case "topkda":
                OnTopKdaCommand(player, commandInfo);
                return HookResult.Handled;
            case "topassist":
                OnTopAssistCommand(player, commandInfo);
                return HookResult.Handled;
            case "toparmas":
            case "topweapons":
                OnTopWeaponsCommand(player, commandInfo);
                return HookResult.Handled;
            case "toptime":
                OnTopTimeCommand(player, commandInfo);
                return HookResult.Handled;
            case "toptk":
                OnTopTkCommand(player, commandInfo);
                return HookResult.Handled;
            case "resetrank":
            case "rrank":
                OnResetRankCommand(player, commandInfo);
                return HookResult.Handled;
            default:
                if (_nearbyChatWords.Contains(lowerMessage))
                {
                    OnNearbyRanksCommand(player, commandInfo);
                    return HookResult.Handled;
                }

                if (_targetChatWords.TryGetValue(lowerMessage, out var nemesis))
                {
                    ShowTarget(player, nemesis);
                    return HookResult.Handled;
                }

                return HookResult.Continue;
        }
    }

    private async Task ExecuteRankCommandAsync(PlayerSession session)
    {
        try
        {
            var saveSucceeded = await _rankService!.SaveSessionAsync(session, force: true, _shutdownToken);
            if (!saveSucceeded)
            {
                QueueForSession(session, player => PrintLocalized(player, "rank.position.error"));
                return;
            }

            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                QueueForSession(session, player => PrintLocalized(player, "rank.disabled"));
                return;
            }

            var position = await _rankService.GetRankPositionAsync(session.SteamId, Config.MinimumKillsRequired, Config.RankingMode, GetHiddenInactiveDays(), _shutdownToken);
            var stats = _rankService.CaptureCurrentStats(session);
            var positionValue = position.GetValueOrDefault();

            QueueForSession(session, player =>
            {
                if (_rankTagService != null)
                {
                    _rankTagService.ReportPosition(session.SteamId, positionValue);
                    _rankTagService.RequestApply();
                }

                var playtime = _playtimeService!.Format(player, stats.PlaytimeSeconds);

                if (positionValue > 0)
                {
                    PrintLocalized(player, "rank.message", positionValue, stats.Points, stats.Kills, stats.Deaths, stats.Assists, stats.Kda, playtime);
                }
                else
                {
                    PrintLocalized(player, "rank.unranked", stats.Points, stats.Kills, stats.Deaths, stats.Assists, stats.Kda, playtime);
                }

                PrintLocalized(player, "rank.details", stats.HeadshotPercentage, stats.Mvps, stats.Teamkills, stats.TeamkillPercentage);
            });
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to execute the rank command.");
            QueueForSession(session, player => PrintLocalized(player, "rank.position.error"));
        }
    }

    private async Task ExecuteNearbyRanksCommandAsync(PlayerSession session)
    {
        try
        {
            var saveSucceeded = await _rankService!.SaveSessionAsync(session, force: true, _shutdownToken);
            if (!saveSucceeded)
            {
                QueueForSession(session, player => PrintLocalized(player, "rank.position.error"));
                return;
            }

            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                QueueForSession(session, player => PrintLocalized(player, "rank.disabled"));
                return;
            }

            var result = await _rankService.GetNearbyRanksAsync(session.SteamId, Config.MinimumKillsRequired, Config.RankingMode, GetHiddenInactiveDays(), Config.NearbyRanks.Range, _shutdownToken);
            var stats = _rankService.CaptureCurrentStats(session);

            QueueForSession(session, player =>
            {
                if (!IsCompetitiveRankingEnabledForCurrentMap())
                {
                    PrintLocalized(player, "rank.disabled");
                    return;
                }

                if (_rankTagService != null)
                {
                    _rankTagService.ReportPosition(session.SteamId, result.Position);
                    _rankTagService.RequestApply();
                }

                if (result.Position <= 0)
                {
                    PrintLocalized(player, "nearby.unranked", Math.Max(1, Config.MinimumKillsRequired - stats.Kills), stats.Kills, Config.MinimumKillsRequired);
                    return;
                }

                if (result.Rows.Count == 0)
                {
                    PrintLocalized(player, "rank.position.error");
                    return;
                }

                var kda = Config.RankingMode == RankingMode.Kda;
                PrintLocalized(player, "nearby.title", T(player, kda ? "top.mode.kda" : "top.mode.points"));
                var callerRow = result.Rows.FirstOrDefault(row => row.IsCaller);
                var callerIndex = callerRow == null ? -1 : IndexOfRow(result.Rows, callerRow);
                for (var i = 0; i < result.Rows.Count; i++)
                {
                    var row = result.Rows[i];
                    // Rows before the caller rank higher, rows after rank lower. The gap is how far
                    // that player is from the caller, always shown as a positive number.
                    var place = row.IsCaller ? "self" : (callerIndex >= 0 && i < callerIndex ? "above" : "below");
                    var key = (kda ? "nearby.line.kda." : "nearby.line.points.") + place;
                    if (kda)
                    {
                        var gap = callerRow == null ? 0.0 : Math.Abs(row.Entry.Kda - callerRow.Entry.Kda);
                        PrintLocalized(player, key, row.Position, ShortName(row.Entry.Name), row.Entry.Kda, gap);
                    }
                    else
                    {
                        var gap = callerRow == null ? 0 : Math.Abs((long)row.Entry.Points - callerRow.Entry.Points);
                        PrintLocalized(player, key, row.Position, ShortName(row.Entry.Name), row.Entry.Points, gap);
                    }
                }
            });
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to execute the nearby ranks command.");
            QueueForSession(session, player => PrintLocalized(player, "rank.position.error"));
        }
    }

    private async Task ExecuteTopCommandAsync(PlayerSession session, RankingMode mode, string titleKey, string menuContext)
    {
        try
        {
            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                QueueForSession(session, player => PrintLocalized(player, "rank.disabled"));
                return;
            }

            var entries = await _rankService!.GetTopPlayersCachedAsync(
                Config.MinimumKillsRequired,
                Config.LeaderboardLimit,
                mode,
                GetHiddenInactiveDays(),
                GetTopCacheTtl(),
                _shutdownToken);

            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                return;
            }

            QueueForSession(session, player => OpenTopPlayersMenu(player, entries, mode, titleKey, menuContext));
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to load top players.");
            QueueForSession(session, player => PrintLocalized(player, "top.load_error"));
        }
    }

    private async Task ExecuteTopAssistCommandAsync(PlayerSession session)
    {
        try
        {
            var entries = await _rankService!.GetTopAssistsCachedAsync(Config.LeaderboardLimit, GetHiddenInactiveDays(), GetTopCacheTtl(), _shutdownToken);
            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                return;
            }

            QueueForSession(session, player => OpenTopAssistMenu(player, entries));
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to load the assist top list.");
            QueueForSession(session, player => PrintLocalized(player, "top.load_error"));
        }
    }

    private async Task ExecuteTopTkCommandAsync(PlayerSession session)
    {
        try
        {
            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                QueueForSession(session, player => PrintLocalized(player, "rank.disabled"));
                return;
            }

            var entries = await _rankService!.GetTopTeamkillsCachedAsync(
                Config.MinimumKillsRequired,
                Config.LeaderboardLimit,
                GetHiddenInactiveDays(),
                GetTopCacheTtl(),
                _shutdownToken);

            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                return;
            }

            QueueForSession(session, player => OpenTopTkMenu(player, entries));
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to load the teamkill top list.");
            QueueForSession(session, player => PrintLocalized(player, "toptk.load_error"));
        }
    }

    private async Task ExecuteTopTimeCommandAsync(PlayerSession session)
    {
        try
        {
            var entries = await _rankService!.GetTopPlaytimeCachedAsync(Config.LeaderboardLimit, GetHiddenInactiveDays(), GetTopCacheTtl(), _shutdownToken);
            QueueForSession(session, player => OpenTopTimeMenu(player, entries));
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to load top playtime.");
            QueueForSession(session, player => PrintLocalized(player, "toptime.load_error"));
        }
    }

    private async Task ExecuteTopWeaponsMenuAsync(PlayerSession session)
    {
        try
        {
            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                QueueForSession(session, player => PrintLocalized(player, "rank.disabled"));
                return;
            }

            var weapons = await _rankService!.GetTrackedWeaponsCachedAsync(GetTopCacheTtl(), _shutdownToken);

            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                return;
            }

            QueueForSession(session, player => OpenWeaponMenu(player, session.SteamId, weapons));
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to load the weapon menu.");
            QueueForSession(session, player => PrintLocalized(player, "weapon.menu.load_error"));
        }
    }

    private async Task ExecuteTopWeaponAsync(string steamId, string weapon)
    {
        if (_sessionService == null || !_sessionService.TryGetSessionBySteamId(steamId, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            return;
        }

        try
        {
            var entries = await _rankService!.GetTopWeaponCachedAsync(weapon, Config.LeaderboardLimit, GetHiddenInactiveDays(), GetTopCacheTtl(), _shutdownToken);

            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                return;
            }

            QueueForSession(session, player =>
            {
                if (_wasdMenuService?.IsContextOpen(player, TopWeaponsMenuContext) == true)
                {
                    OpenTopWeaponMenu(player, steamId, weapon, entries);
                }
            });
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to load weapon ranking for {Weapon}.", weapon);
            QueueForSession(session, player => PrintLocalized(player, "weapon.top.load_error"));
        }
    }

    private async Task ExecuteTopWeaponCategoryAsync(string steamId, WeaponMenuCategory category)
    {
        if (_sessionService == null || !_sessionService.TryGetSessionBySteamId(steamId, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            return;
        }

        try
        {
            var entries = await _rankService!.GetTopWeaponCategoryCachedAsync(category.Weapons, Config.LeaderboardLimit, GetHiddenInactiveDays(), GetTopCacheTtl(), _shutdownToken);

            if (!IsCompetitiveRankingEnabledForCurrentMap())
            {
                return;
            }

            QueueForSession(session, player =>
            {
                if (_wasdMenuService?.IsContextOpen(player, TopWeaponsMenuContext) == true)
                {
                    OpenTopWeaponCategoryMenu(player, category, entries);
                }
            });
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Failed to load weapon category ranking for {Category}.", category.TitleKey);
            QueueForSession(session, player => PrintLocalized(player, "weapon.top.load_error"));
        }
    }

    private async Task ExecuteResetRankAsync(string steamId)
    {
        if (_sessionService == null || !_sessionService.TryGetSessionBySteamId(steamId, out var session))
        {
            return;
        }

        if (!IsCompetitiveRankingEnabledForCurrentMap())
        {
            QueueForSession(session, player => PrintLocalized(player, "rank.disabled"));
            return;
        }

        if (!Config.AllowResetRank)
        {
            QueueForSession(session, player => PrintLocalized(player, "reset.disabled"));
            return;
        }

        if (session.IsResetInProgress)
        {
            QueueForSession(session, player => PrintLocalized(player, "reset.in_progress"));
            return;
        }

        var stats = _rankService!.CaptureCurrentStats(session);
        var remaining = GetResetCooldownRemaining(stats.LastResetUnixTime);
        if (remaining.HasValue)
        {
            QueueForSession(session, player => PrintResetCooldown(player, remaining.Value));

            return;
        }

        var outcome = await _rankService.ResetRankAsync(session, Config.ResetRankCooldownDays, _shutdownToken);
        switch (outcome)
        {
            case ResetRankOutcome.Success:
                EnqueueMainThreadAction(() => _targetBoard.Remove(steamId));
                _rankTagService?.RequestRefresh();
                QueueForSession(session, player => PrintLocalized(player, "reset.success"));
                break;
            case ResetRankOutcome.OnCooldown:
                // A second confirmation that raced the first one: the cooldown is now
                // running because the first reset finished while this one was waiting.
                var lastResetUnixTime = _rankService.CaptureCurrentStats(session).LastResetUnixTime;
                var cooldownRemaining = GetResetCooldownRemaining(lastResetUnixTime) ?? 3600;
                QueueForSession(session, player => PrintResetCooldown(player, cooldownRemaining));
                break;
            case ResetRankOutcome.Busy:
                QueueForSession(session, player => PrintLocalized(player, "reset.in_progress"));
                break;
            case ResetRankOutcome.NotLoaded:
            default:
                QueueForSession(session, player => PrintLocalized(player, "reset.error"));
                break;
        }
    }

    private void PrintResetCooldown(CCSPlayerController player, int remainingSeconds)
    {
        var days = remainingSeconds / 86400;
        var hours = (remainingSeconds % 86400) / 3600;

        // The message shows whole days and hours, so the last stretch reads as one hour
        // instead of "0 days 0 hours".
        if (days == 0 && hours == 0)
        {
            hours = 1;
        }

        PrintLocalized(player, "reset.cooldown", days, hours);
    }

    private async Task ExecuteWelcomeAnnouncementAsync(string steamId)
    {
        if (_sessionService == null ||
            _rankService == null ||
            !_sessionService.TryGetSessionBySteamId(steamId, out var session) ||
            !session.IsLoaded ||
            !IsCompetitiveRankingEnabledForCurrentMap())
        {
            return;
        }

        var position = await _rankService.GetWelcomePositionAsync(
            session,
            Config.MinimumKillsRequired,
            Config.TopAnnouncementThreshold,
            Config.RankingMode,
            GetHiddenInactiveDays(),
            _shutdownToken);

        if (!position.HasValue)
        {
            return;
        }

        QueueForSteamId(steamId, _ =>
        {
            if (_rankService == null ||
                _sessionService == null ||
                !_sessionService.TryGetSessionBySteamId(steamId, out var connectedSession) ||
                !IsCompetitiveRankingEnabledForCurrentMap())
            {
                return;
            }

            var stats = _rankService.CaptureCurrentStats(connectedSession);
            if (position.Value == 1)
            {
                BroadcastLocalized("announce.top1", stats.Name);
                PlayTop1Sound();
            }
            else
            {
                BroadcastLocalized("announce.topn", position.Value, stats.Name);
            }
        });
    }

    // Read on the game thread: the players connected right now must never be pruned.
    private IReadOnlyCollection<string> GetPruneExclusions()
    {
        // Players still waiting for an authorized SteamID have no known id to exclude (the
        // raw SteamID is already used for sv_lan by the session service). A player pruned in
        // that window only loses stats that were unused for the whole prune period.
        return _sessionService?.GetConnectedSteamIds() ?? Array.Empty<string>();
    }

    private async Task PruneNowAsync(bool showStartedMessage, string? steamIdForReply, IReadOnlyCollection<string> excludedSteamIds)
    {
        if (_rankService == null || _sessionService == null || Config.PruneInactiveDays <= 0 || Config.PruneMode != PruneMode.Delete)
        {
            return;
        }

        try
        {
            var deletedPlayers = await _rankService.PruneInactivePlayersAsync(
                Config.PruneInactiveDays,
                excludedSteamIds,
                _shutdownToken);

            Logger.LogInformation("Inactive player prune completed. Removed {DeletedPlayers} player(s).", deletedPlayers);

            if (deletedPlayers > 0)
            {
                _rankTagService?.RequestRefresh();
            }

            if (showStartedMessage && steamIdForReply != null)
            {
                QueueForSteamId(steamIdForReply, player => PrintLocalized(player, "prune.completed", deletedPlayers));
            }
        }
        catch (Exception exception)
        {
            if (IsExpectedShutdownException(exception))
            {
                return;
            }

            Logger.LogError(exception, "Inactive player prune failed.");
        }
    }

    private void RestartPruneTimer()
    {
        _pruneTimer?.Kill();
        _pruneTimer = null;

        if (Config.PruneMode != PruneMode.Delete || Config.PruneInactiveDays <= 0 || Config.PruneCheckIntervalHours <= 0)
        {
            return;
        }

        _pruneTimer = AddTimer((float)(Config.PruneCheckIntervalHours * 3600.0), () =>
        {
            // The timer fires on the game thread, where the connected players can be read safely.
            var excluded = GetPruneExclusions();
            RunBackground(() => PruneNowAsync(showStartedMessage: false, steamIdForReply: null, excluded), "scheduled prune");
        }, TimerFlags.REPEAT);
    }

    private bool StartPlayerLoad(CCSPlayerController player)
    {
        if (_sessionService == null || _rankService == null)
        {
            return false;
        }

        if (!_sessionService.TryResolveIdentity(player, out var identity))
        {
            TrackPendingIdentity(player);
            return false;
        }

        _pendingIdentitySlots.Remove(identity.Slot);

        // Attached here, on the game thread, never in the background task: a task that
        // attaches after the player left would mark the session connected for good.
        var session = _sessionService.Attach(identity, DateTimeOffset.UtcNow);
        RunBackground(() => LoadPlayerAndMaybeAnnounceAsync(session), $"load {identity.SteamId}");
        return true;
    }

    private void TrackPendingIdentity(CCSPlayerController player)
    {
        if (!IsRealPlayer(player))
        {
            return;
        }

        _pendingIdentitySlots.TryAdd(player.Slot, new PendingIdentity(DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Runs on the game thread from OnTick, at most once a second and without extra
    /// timers: loads players whose SteamID got authorized late and retries the loads
    /// that failed, with the backoff each session keeps.
    /// </summary>
    private void RetryPendingLoads()
    {
        if (_isUnloading || _sessionService == null || _rankService == null)
        {
            return;
        }

        var nowTick = Environment.TickCount64;
        if (nowTick - _lastLoadRetryScanTick < LoadRetryScanIntervalMilliseconds)
        {
            return;
        }

        _lastLoadRetryScanTick = nowTick;
        var nowUtc = DateTimeOffset.UtcNow;

        if (_pendingIdentitySlots.Count > 0)
        {
            foreach (var (slot, pending) in _pendingIdentitySlots.ToArray())
            {
                CCSPlayerController? player = null;
                try
                {
                    player = Utilities.GetPlayerFromSlot(slot);
                }
                catch (Exception exception)
                {
                    Logger.LogDebug(exception, "Unable to resolve pending player slot {Slot}.", slot);
                }

                if (!IsRealPlayer(player))
                {
                    _pendingIdentitySlots.Remove(slot);
                    continue;
                }

                if (StartPlayerLoad(player!))
                {
                    continue;
                }

                if (!pending.Warned && (nowUtc - pending.Since).TotalSeconds >= MissingSteamIdWarningSeconds)
                {
                    pending.Warned = true;
                    Logger.LogWarning(
                        "Player in slot {Slot} has been connected for over {Seconds}s without a SteamID confirmed by Steam. Their stats are not tracked until they have one.",
                        slot,
                        MissingSteamIdWarningSeconds);
                }
            }
        }

        foreach (var session in _sessionService.GetSessionsDueForLoadRetry(nowUtc))
        {
            if (_sessionService.TryGetConnectedPlayer(session, out var player))
            {
                // Deferred first: the load only starts on the thread pool, and until it does
                // the session still looks due to the next scan.
                session.DeferLoadRetry(nowUtc, TimeSpan.FromSeconds(10));
                if (session.LoadFailureCount == 1)
                {
                    Logger.LogInformation("Retrying the failed rank data load of {SteamId}.", session.SteamId);
                }
                StartPlayerLoad(player);
            }
        }
    }

    private bool IsSvLanServer()
    {
        return _svLanCvar?.Read(_currentMapName) == true;
    }

    private const string TopValueColor = "#4ade80";
    private const string AssistValueColor = "#67e8f9";
    private const string PlaytimeValueColor = "#c4b5fd";
    private const string TeamkillValueColor = "#f87171";
    private const string WeaponValueColor = "#fb923c";

    // Colored leaderboard line: gold, silver and bronze for the podium, light blue below it,
    // then the name (highlighted when selected) and the value in the color of its board.
    private static IReadOnlyList<MenuTextSegment> RankLineSegments(int position, string name, string value, string valueColor)
    {
        var (label, color) = position switch
        {
            1 => ("\u2605 #1", "#fbbf24"),
            2 => ("#2", "#e5e7eb"),
            3 => ("#3", "#d97706"),
            _ => ($"#{position}", "#7dd3fc")
        };

        return
        [
            new MenuTextSegment(label, color, Bold: position <= 3),
            new MenuTextSegment(" " + name, "#f9fafb", Highlight: true),
            new MenuTextSegment(" - ", "#6b7280"),
            new MenuTextSegment(value, valueColor)
        ];
    }

    private static string PlainText(IReadOnlyList<MenuTextSegment> segments)
    {
        return string.Concat(segments.Select(segment => segment.Text));
    }

    private void OpenTopPlayersMenu(CCSPlayerController player, IReadOnlyList<TopEntry> entries, RankingMode mode, string titleKey, string menuContext)
    {
        var items = entries
            .Select((entry, index) =>
            {
                var position = index + 1;
                var value = mode == RankingMode.Kda
                    ? T(player, "top.value.kda", entry.Kda)
                    : T(player, "top.value.points", entry.Points);
                var segments = RankLineSegments(position, ShortName(entry.Name), value, TopValueColor);

                return new WasdMenuItem(
                    PlainText(segments),
                    selectedPlayer =>
                    {
                        _wasdMenuService!.Push(selectedPlayer, CreateTopPlayerDetailPage(selectedPlayer, entry, position, titleKey, menuContext));
                    },
                    segments: segments);
            })
            .ToList();

        _wasdMenuService!.Open(player, new WasdMenuPage(
            T(player, titleKey),
            items,
            $"{T(player, "top.subtitle", T(player, mode == RankingMode.Kda ? "top.mode.kda" : "top.mode.points"), Config.MinimumKillsRequired)}",
            T(player, "top.empty"),
            menuContext));
    }

    private void OpenTopAssistMenu(CCSPlayerController player, IReadOnlyList<TopEntry> entries)
    {
        var items = entries
            .Select((entry, index) =>
            {
                var position = index + 1;
                var segments = RankLineSegments(position, ShortName(entry.Name), T(player, "topassist.value", entry.Assists), AssistValueColor);

                return new WasdMenuItem(
                    PlainText(segments),
                    selectedPlayer =>
                    {
                        _wasdMenuService!.Push(selectedPlayer, CreateTopPlayerDetailPage(selectedPlayer, entry, position, "topassist.title", TopAssistsMenuContext));
                    },
                    segments: segments);
            })
            .ToList();

        _wasdMenuService!.Open(player, new WasdMenuPage(
            T(player, "topassist.title"),
            items,
            null,
            T(player, "topassist.empty"),
            TopAssistsMenuContext));
    }

    private void OpenTopTkMenu(CCSPlayerController player, IReadOnlyList<TeamkillTopEntry> entries)
    {
        var items = entries
            .Select((entry, index) =>
            {
                var position = index + 1;
                var value = T(player, "toptk.value", entry.TeamkillPercentage, entry.Teamkills, entry.Kills);
                var segments = RankLineSegments(position, ShortName(entry.Name), value, TeamkillValueColor);

                return new WasdMenuItem(
                    PlainText(segments),
                    selectedPlayer =>
                    {
                        _wasdMenuService!.Push(selectedPlayer, CreateTopTkDetailPage(selectedPlayer, entry, position));
                    },
                    segments: segments);
            })
            .ToList();

        _wasdMenuService!.Open(player, new WasdMenuPage(
            T(player, "toptk.title"),
            items,
            T(player, "toptk.subtitle", Config.MinimumKillsRequired),
            T(player, "toptk.empty"),
            TopTeamkillsMenuContext));
    }

    private void OpenTopTimeMenu(CCSPlayerController player, IReadOnlyList<PlaytimeTopEntry> entries)
    {
        var items = entries
            .Select((entry, index) =>
            {
                var position = index + 1;
                var playtime = _playtimeService!.Format(player, entry.PlaytimeSeconds);
                var segments = RankLineSegments(position, ShortName(entry.Name), playtime, PlaytimeValueColor);

                return new WasdMenuItem(
                    PlainText(segments),
                    selectedPlayer =>
                    {
                        _wasdMenuService!.Push(selectedPlayer, CreateTopPlaytimeDetailPage(selectedPlayer, entry, position));
                    },
                    segments: segments);
            })
            .ToList();

        _wasdMenuService!.Open(player, new WasdMenuPage(
            T(player, "toptime.title"),
            items,
            null,
            T(player, "toptime.empty"),
            TopTimeMenuContext));
    }

    private void OpenWeaponMenu(CCSPlayerController player, string steamId, IReadOnlyList<string> weapons)
    {
        var categories = BuildWeaponMenuCategories(weapons);
        var items = categories
            .Select(category => new WasdMenuItem(
                T(player, category.TitleKey),
                selectedPlayer =>
                {
                    _wasdMenuService!.Push(selectedPlayer, CreateWeaponCategoryPage(selectedPlayer, steamId, category));
                }))
            .ToList();

        _wasdMenuService!.Open(player, new WasdMenuPage(
            T(player, "weapon.menu.title"),
            items,
            T(player, "weapon.menu.subtitle"),
            T(player, "weapon.menu.empty"),
            TopWeaponsMenuContext));
    }

    private WasdMenuPage CreateWeaponCategoryPage(CCSPlayerController player, string steamId, WeaponMenuCategory category)
    {
        var items = new List<WasdMenuItem>
        {
            new(
                T(player, "weapon.category.top"),
                _ =>
                {
                    RunBackground(() => ExecuteTopWeaponCategoryAsync(steamId, category), $"weapon category top {category.TitleKey}");
                })
        };

        items.AddRange(category.Weapons
            .Select(weapon => new WasdMenuItem(
                weapon,
                _ =>
                {
                    RunBackground(() => ExecuteTopWeaponAsync(steamId, weapon), $"weapon top {weapon}");
                })));

        return new WasdMenuPage(
            T(player, category.TitleKey),
            items,
            T(player, "weapon.category.subtitle"),
            T(player, "weapon.menu.empty"),
            TopWeaponsMenuContext);
    }

    private void OpenTopWeaponCategoryMenu(CCSPlayerController player, WeaponMenuCategory category, IReadOnlyList<WeaponTopEntry> entries)
    {
        var items = entries
            .Select((entry, index) =>
            {
                var position = index + 1;
                var segments = RankLineSegments(position, ShortName(entry.Name), T(player, "weapon.top.value", entry.Kills), WeaponValueColor);

                return new WasdMenuItem(
                    PlainText(segments),
                    selectedPlayer =>
                    {
                        _wasdMenuService!.Push(selectedPlayer, CreateWeaponCategoryEntryDetailPage(selectedPlayer, category, entry, position));
                    },
                    segments: segments);
            })
            .ToList();

        _wasdMenuService!.PushIfContext(player, TopWeaponsMenuContext, new WasdMenuPage(
            T(player, "weapon.category.top.title", T(player, category.TitleKey)),
            items,
            null,
            T(player, "weapon.top.empty"),
            TopWeaponsMenuContext));
    }

    private void OpenTopWeaponMenu(CCSPlayerController player, string steamId, string weapon, IReadOnlyList<WeaponTopEntry> entries)
    {
        var items = entries
            .Select((entry, index) =>
            {
                var position = index + 1;
                var segments = RankLineSegments(position, ShortName(entry.Name), T(player, "weapon.top.value", entry.Kills), WeaponValueColor);

                return new WasdMenuItem(
                    PlainText(segments),
                    selectedPlayer =>
                    {
                        _wasdMenuService!.Push(selectedPlayer, CreateWeaponEntryDetailPage(selectedPlayer, weapon, entry, position));
                    },
                    segments: segments);
            })
            .ToList();

        _wasdMenuService!.PushIfContext(player, TopWeaponsMenuContext, new WasdMenuPage(
            T(player, "weapon.top.title", weapon),
            items,
            null,
            T(player, "weapon.top.empty"),
            TopWeaponsMenuContext));
    }

    private void OpenResetConfirmMenu(CCSPlayerController player, string steamId)
    {
        // Cancel comes first and is the preselected entry: pressing E by accident
        // (the menu is also used while playing) must never confirm the reset.
        var items = new[]
        {
            new WasdMenuItem(
                T(player, "reset.confirm.no"),
                selectedPlayer =>
                {
                    _wasdMenuService!.Close(selectedPlayer);
                }),
            new WasdMenuItem(
                T(player, "reset.confirm.yes"),
                selectedPlayer =>
                {
                    _wasdMenuService!.Close(selectedPlayer);
                    RunBackground(() => ExecuteResetRankAsync(steamId), $"reset {steamId}");
                })
        };

        _wasdMenuService!.Open(player, new WasdMenuPage(
            T(player, "reset.confirm.title"),
            items,
            // The renderer joins lines with <br> and HTML-encodes each one, so a
            // newline inside the title would render as a space: the "playtime is
            // kept" note has to be a real subtitle instead.
            T(player, "reset.confirm.subtitle"),
            contextTag: ResetRankMenuContext));
    }

    private WasdMenuPage CreateTopPlayerDetailPage(CCSPlayerController player, TopEntry entry, int position, string titleKey, string menuContext)
    {
        var playtime = _playtimeService!.Format(player, entry.PlaytimeSeconds);
        return new WasdMenuPage(
            $"#{position} {entry.Name}",
            new[]
            {
                InfoLine(T(player, "detail.points", entry.Points)),
                InfoLine(T(player, "detail.kills", entry.Kills)),
                InfoLine(T(player, "detail.deaths", entry.Deaths)),
                InfoLine(T(player, "detail.assists", entry.Assists)),
                InfoLine(T(player, "detail.kda", entry.Kda)),
                InfoLine(T(player, "detail.playtime", playtime))
            },
            T(player, titleKey),
            contextTag: menuContext);
    }

    private WasdMenuPage CreateTopTkDetailPage(CCSPlayerController player, TeamkillTopEntry entry, int position)
    {
        return new WasdMenuPage(
            $"#{position} {entry.Name}",
            new[]
            {
                InfoLine(T(player, "detail.kills", entry.Kills)),
                InfoLine(T(player, "detail.teamkills", entry.Teamkills)),
                InfoLine(T(player, "detail.teamkill_ratio", entry.TeamkillPercentage))
            },
            T(player, "toptk.title"),
            contextTag: TopTeamkillsMenuContext);
    }

    private WasdMenuPage CreateTopPlaytimeDetailPage(CCSPlayerController player, PlaytimeTopEntry entry, int position)
    {
        var playtime = _playtimeService!.Format(player, entry.PlaytimeSeconds);
        return new WasdMenuPage(
            $"#{position} {entry.Name}",
            new[]
            {
                InfoLine(T(player, "detail.playtime", playtime))
            },
            T(player, "toptime.title"),
            contextTag: TopTimeMenuContext);
    }

    private WasdMenuPage CreateWeaponEntryDetailPage(CCSPlayerController player, string weapon, WeaponTopEntry entry, int position)
    {
        return new WasdMenuPage(
            $"#{position} {entry.Name}",
            new[]
            {
                InfoLine(T(player, "detail.weapon", weapon)),
                InfoLine(T(player, "detail.kills", entry.Kills))
            },
            T(player, "weapon.top.title", weapon),
            contextTag: TopWeaponsMenuContext);
    }

    private WasdMenuPage CreateWeaponCategoryEntryDetailPage(CCSPlayerController player, WeaponMenuCategory category, WeaponTopEntry entry, int position)
    {
        return new WasdMenuPage(
            $"#{position} {entry.Name}",
            new[]
            {
                InfoLine(T(player, "detail.category", T(player, category.TitleKey))),
                InfoLine(T(player, "detail.kills", entry.Kills))
            },
            T(player, "weapon.category.top.title", T(player, category.TitleKey)),
            contextTag: TopWeaponsMenuContext);
    }

    private static IReadOnlyList<WeaponMenuCategory> BuildWeaponMenuCategories(IReadOnlyList<string> weapons)
    {
        var buckets = WeaponCategoryDefinitions
            .ToDictionary(definition => definition.Id, _ => new List<string>(), StringComparer.Ordinal);

        foreach (var weapon in weapons.OrderBy(weapon => weapon, StringComparer.OrdinalIgnoreCase))
        {
            var categoryId = ResolveWeaponCategoryId(weapon);
            buckets[categoryId].Add(weapon);
        }

        return WeaponCategoryDefinitions
            .Select(definition => new WeaponMenuCategory(definition.TitleKey, buckets[definition.Id]))
            .Where(category => category.Weapons.Count > 0)
            .ToList();
    }

    private static string ResolveWeaponCategoryId(string weapon)
    {
        var key = weapon.Trim().ToLowerInvariant();

        return key switch
        {
            "ak47" or "m4a1" or "m4a1-s" or "famas" or "galilar" or "aug" or "sg556" => "rifles",
            "awp" or "ssg08" or "scar20" or "g3sg1" => "snipers",
            "glock" or "hkp2000" or "usp-s" or "p250" or "deagle" or "elite" or "fiveseven" or "tec9" or "cz75a" or "revolver" => "pistols",
            "mac10" or "mp9" or "mp7" or "mp5sd" or "ump45" or "p90" or "bizon" => "smgs",
            "nova" or "xm1014" or "mag7" or "sawedoff" or "m249" or "negev" => "heavy",
            "he grenade" or "flashbang" or "smoke grenade" or "molotov/inc" or "decoy" or "fire" => "grenades",
            "knife" or "taser" or "zeus x27" => "melee",
            _ => "other"
        };
    }

    private static WasdMenuItem InfoLine(string text)
    {
        return new WasdMenuItem(text, isSelectable: false);
    }

    private bool TryPrepareLoadedPlayerCommand(CCSPlayerController? player, out PlayerSession session)
    {
        session = null!;

        if (!IsRealPlayer(player) || _sessionService == null || _commandCooldownService == null)
        {
            return false;
        }

        if (!_sessionService.TryResolveIdentity(player, out var identity))
        {
            PrintLocalized(player!, "data.loading");
            return false;
        }

        if (!_sessionService.TryGetSession(player, out session) || !session.IsLoaded)
        {
            // Rate limited on its own key so a command rejected while the data is
            // still loading does not consume the player's real command cooldown.
            if (_commandCooldownService.TryConsumeLoadingNotice(identity.SteamId, Config.CommandCooldownSeconds))
            {
                // Once a load has failed, the retry scan owns it, so spamming a command
                // during a database outage cannot bypass the backoff.
                if (session == null || session.LoadFailureCount == 0)
                {
                    StartPlayerLoad(player!);
                }

                PrintLocalized(player!, "data.loading");
            }

            return false;
        }

        if (!_commandCooldownService.TryConsume(identity.SteamId, Config.CommandCooldownSeconds, out var remainingSeconds))
        {
            PrintLocalized(player!, "cooldown.message", remainingSeconds);
            return false;
        }

        return true;
    }

    // Names in the leaderboard rows are cut so a long name cannot push the score out of the line.
    private static string ShortName(string name)
    {
        return name.Length <= LeaderboardNameCharacters
            ? name
            : StringSanitizer.Truncate(name, LeaderboardNameCharacters - 3) + "...";
    }

    /// <summary>
    /// Localized text for a player. A server language without a lang file (de, fr, tr...)
    /// would show the raw keys, so a missing translation falls back to lang/en.json.
    /// </summary>
    private string T(CCSPlayerController? player, string key, params object[] args)
    {
        string text;
        try
        {
            text = args.Length == 0
                ? Localizer.ForPlayer(player, key)
                : Localizer.ForPlayer(player, key, args);
        }
        catch (FormatException)
        {
            // An edited text with a color that does not exist, such as "{lightredd}". It is
            // shown as written, so whoever edited it sees the mistake.
            return TextTemplate.Format(Localizer.ForPlayer(player, key), args);
        }

        // CounterStrikeSharp returns the key itself when no culture has the string.
        if (!string.Equals(text, key, StringComparison.Ordinal) ||
            _englishFallback == null ||
            !_englishFallback.TryGetValue(key, out var english) ||
            english == null)
        {
            return text;
        }

        // Color tags are resolved in the template before the arguments go in, so a player
        // name such as "{red}" is never read as a color. Formatted with the current
        // culture, which is what CounterStrikeSharp's localizer uses.
        var template = english.ReplaceColorTags();

        return args.Length == 0 ? template : TextTemplate.Format(template, args);
    }

    private void LoadEnglishFallback()
    {
        _englishFallback = null;

        try
        {
            var path = Path.Combine(ModuleDirectory, "lang", "en.json");
            if (File.Exists(path))
            {
                _englishFallback = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
            }
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Could not read lang/en.json; missing translations will show their keys.");
        }
    }

    private void PrintLocalized(CCSPlayerController player, string key, params object[] args)
    {
        var text = T(player, key, args);

        // A text left empty in the language file turns that message off.
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // The game ignores a color at the very start of a chat line, so a space goes first.
        player.PrintToChat(char.IsControl(text[0]) ? " " + text : text);
    }

    private void BroadcastLocalized(string key, params object[] args)
    {
        if (!TryGetRealPlayers(out var players))
        {
            return;
        }

        foreach (var player in players)
        {
            PrintLocalized(player, key, args);
        }
    }

    private void QueueForSession(PlayerSession session, Action<CCSPlayerController> action)
    {
        EnqueueMainThreadAction(() =>
        {
            if (_sessionService != null && _sessionService.TryGetConnectedPlayer(session, out var player))
            {
                action(player);
            }
        });
    }

    private void QueueForSteamId(string steamId, Action<CCSPlayerController> action)
    {
        EnqueueMainThreadAction(() =>
        {
            if (_sessionService != null &&
                _sessionService.TryGetSessionBySteamId(steamId, out var session) &&
                _sessionService.TryGetConnectedPlayer(session, out var player))
            {
                action(player);
            }
        });
    }

    private void RunBackground(Func<Task> work, string operationName)
    {
        // Task.Run on purpose: Microsoft.Data.Sqlite implements its async methods
        // synchronously, so without it every SQLite query started from a command,
        // event or timer would run to completion on the game thread.
        _ = Task.Run(work).ContinueWith(
            continuation =>
            {
                var exception = continuation.Exception?.Flatten();
                if (exception == null || exception.InnerExceptions.All(IsExpectedShutdownException))
                {
                    return;
                }

                Logger.LogError(exception, "Umbrella Ranked background task failed during {Operation}.", operationName);
            },
            TaskContinuationOptions.OnlyOnFaulted);
    }

    private bool IsExpectedShutdownException(Exception exception)
    {
        if (exception is AggregateException aggregateException)
        {
            return aggregateException.Flatten().InnerExceptions.All(IsExpectedShutdownException);
        }

        return exception is OperationCanceledException ||
            (_isUnloading && exception is ObjectDisposedException);
    }

    private void RegisterPluginCallbacks()
    {
        AddCommand("css_rank", "Show your rank stats.", OnRankCommand);
        AddCommand("css_top", "Show the top ranked players.", OnTopCommand);
        AddCommand("css_topkda", "Show the players with the highest KDA.", OnTopKdaCommand);
        AddCommand("css_topassist", "Show the players with the most assists.", OnTopAssistCommand);
        AddCommand("css_toptime", "Show the top playtime leaderboard.", OnTopTimeCommand);
        AddCommand("css_toptk", "Show the players with the highest teamkill ratio.", OnTopTkCommand);
        AddCommand("css_topweapons", "Open the weapon leaderboard menu.", OnTopWeaponsCommand);
        AddCommand("css_toparmas", "Open the weapon leaderboard menu.", OnTopWeaponsCommand);
        AddCommand("css_resetrank", "Reset your rank stats.", OnResetRankCommand);
        AddCommand("css_rrank", "Reset your rank stats.", OnResetRankCommand);
        AddCommand("css_rank_prunenow", "Run an inactive player prune immediately.", OnPruneNowCommand);
        AddCommand("css_rank_status", "Show Umbrella Ranked internal status.", OnRankStatusCommand);

        // The same method group under several names is fine: CSSharp keys command
        // definitions by name and callback. A plugin reload disposes this instance and the
        // new one registers the current names.
        _nearbyChatWords.Clear();
        foreach (var name in Config.NearbyRanks.Commands)
        {
            AddCommand("css_" + name, "Show the players ranked around you.", OnNearbyRanksCommand);
            _nearbyChatWords.Add(name);
        }

        _nearbyCommandNames = Config.NearbyRanks.Commands.ToList();
        if (_nearbyCommandNames.Count == 0)
        {
            Logger.LogInformation("NearbyRanks.Commands is empty: the command is disabled.");
        }

        _targetChatWords.Clear();
        if (Config.Targets.Enabled)
        {
            foreach (var name in Config.Targets.TargetCommands)
            {
                AddCommand("css_" + name, "Show the player ranked right above you.", (player, _) => ShowTarget(player, nemesis: false));
                _targetChatWords[name] = false;
            }

            foreach (var name in Config.Targets.NemesisCommands)
            {
                AddCommand("css_" + name, "Show the player ranked right below you.", (player, _) => ShowTarget(player, nemesis: true));
                _targetChatWords[name] = true;
            }
        }

        // Distinct lambdas on purpose: CSSharp keys command listeners by delegate, and
        // two conversions of the same method group are equal, so the second
        // registration would overwrite the first and leave "say" hooked after unload.
        AddCommandListener("say", (player, info) => OnSayCommand(player, info), HookMode.Pre);
        AddCommandListener("say_team", (player, info) => OnSayCommand(player, info), HookMode.Pre);

        if (_rankTagService != null)
        {
            // cs2-tags rebuilds its tags on these reloads and may drop what was applied.
            // Distinct lambdas for the same reason as the say listeners above.
            AddCommandListener("css_tags_reload", (player, info) => OnCs2TagsReloaded(), HookMode.Post);
            AddCommandListener("css_admins_reload", (player, info) => OnCs2TagsReloaded(), HookMode.Post);
            AddCommandListener("css_groups_reload", (player, info) => OnCs2TagsReloaded(), HookMode.Post);
        }

        RegisterListener<Listeners.OnClientDisconnect>(OnClientDisconnect);
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
        RegisterListener<Listeners.OnServerPrecacheResources>(OnServerPrecacheResources);
        RegisterListener<Listeners.OnTick>(OnTick);
        RegisterListener<Listeners.OnClientAuthorized>(OnClientAuthorized);
        RegisterListener<Listeners.OnGameServerSteamAPIDeactivated>(OnGameServerSteamAPIDeactivated);
    }

    private void OnCompetitiveEnabledCvarChanged(object? sender, bool enabled)
    {
        if (!enabled)
        {
            CloseCompetitiveRankMenus();
        }

        Logger.LogInformation("Runtime CVar css_rank_enabled changed to {Enabled}.", enabled);
        _rankTagService?.RequestApply();
    }

    private HookResult OnCs2TagsReloaded()
    {
        _rankTagService?.RequestApply();
        return HookResult.Continue;
    }

    private RankTagService CreateRankTagService()
    {
        return new RankTagService(
            Config.Cs2Tags,
            _rankService!,
            _sessionService!,
            Logger,
            () => TryGetRealPlayers(out var players) ? players : null,
            IsCompetitiveRankingEnabledForCurrentMap,
            () => Config.MinimumKillsRequired,
            () => Config.RankingMode,
            GetHiddenInactiveDays,
            RunBackground,
            EnqueueMainThreadAction,
            _shutdownToken);
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        // Runs at boot and on a file watcher reload, not on a manual css_plugins load, so
        // the link to cs2-tags is also made lazily. This only logs the state early.
        if (_rankTagService != null)
        {
            _rankTagService.EnsureBridgeForStatus();
            _rankTagService.RequestApply();
        }
    }

    private void CloseCompetitiveRankMenus()
    {
        _wasdMenuService?.CloseByContext(TopPlayersMenuContext);
        _wasdMenuService?.CloseByContext(TopKdaMenuContext);
        _wasdMenuService?.CloseByContext(TopAssistsMenuContext);
        _wasdMenuService?.CloseByContext(TopTeamkillsMenuContext);
        _wasdMenuService?.CloseByContext(TopWeaponsMenuContext);
        _wasdMenuService?.CloseByContext(ResetRankMenuContext);
    }

    private void EnqueueMainThreadAction(Action action)
    {
        if (_isUnloading)
        {
            return;
        }

        lock (_mainThreadActionsLock)
        {
            if (!_isUnloading)
            {
                _mainThreadActions.Enqueue(action);
            }
        }
    }

    private void DrainMainThreadQueue()
    {
        while (true)
        {
            Action action;
            lock (_mainThreadActionsLock)
            {
                if (_mainThreadActions.Count == 0)
                {
                    return;
                }

                action = _mainThreadActions.Dequeue();
            }

            try
            {
                action();
            }
            catch (Exception exception)
            {
                Logger.LogError(exception, "Queued Umbrella Ranked main-thread action failed.");
            }
        }
    }

    private void ClearMainThreadQueue()
    {
        lock (_mainThreadActionsLock)
        {
            _mainThreadActions.Clear();
        }
    }

    private async Task LoadPlayerAndMaybeAnnounceAsync(PlayerSession session)
    {
        // Only the call that actually performed the load announces: a repeated request
        // for a session that is already loaded or loading must not announce again.
        if (!await _rankService!.EnsurePlayerLoadedAsync(session, _shutdownToken))
        {
            return;
        }

        _rankTagService?.RequestRefresh();

        if (!IsCompetitiveRankingEnabledForCurrentMap() || Config.TopAnnouncementThreshold <= 0 || _sessionService == null)
        {
            return;
        }

        if (!session.IsLoaded || !session.IsConnected)
        {
            return;
        }

        var stats = _rankService.CaptureCurrentStats(session);
        if (stats.Kills < Config.MinimumKillsRequired)
        {
            return;
        }

        await Task.Delay(TimeSpan.FromSeconds(3), _shutdownToken);
        await ExecuteWelcomeAnnouncementAsync(session.SteamId);
    }

    private IRankRepository CreateRepository()
    {
        return Config.DatabaseMode switch
        {
            DatabaseMode.MySql => new MySqlRankRepository(Config.MySql, Logger),
            DatabaseMode.Sqlite => new SqliteRankRepository(
                Config.Sqlite,
                ResolveSqlitePath(Config.Sqlite.FilePath),
                Path.Combine(ModuleDirectory, "sqlite"),
                Logger),
            _ => throw new InvalidOperationException($"Unsupported database mode: {Config.DatabaseMode}")
        };
    }

    private string ResolveSqlitePath(string configuredPath)
    {
        return Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.GetFullPath(Path.Combine(ModuleDirectory, configuredPath));
    }

    private static bool IsRealPlayer(CCSPlayerController? player)
    {
        return player != null && player.IsValid && !player.IsBot;
    }

    private static bool IsSamePlayer(CCSPlayerController? first, CCSPlayerController? second)
    {
        if (first == null || second == null || !first.IsValid || !second.IsValid)
        {
            return false;
        }

        if (first.UserId.HasValue && second.UserId.HasValue)
        {
            return first.UserId.Value == second.UserId.Value;
        }

        return first.Slot == second.Slot;
    }

    private bool IsSameTeam(CCSPlayerController first, CCSPlayerController second)
    {
        // Free-for-all modes keep players on T and CT but make everyone an enemy.
        if (AreTeammatesEnemies())
        {
            return false;
        }

        return first.TeamNum > 1 && first.TeamNum == second.TeamNum;
    }

    private bool AreTeammatesEnemies()
    {
        return _teammatesAreEnemiesCvar?.Read(_currentMapName) == true;
    }

    private bool IsWarmupPeriod()
    {
        try
        {
            // Cached by CounterStrikeSharp and null while the entity system or the map
            // are not ready, which reads as "not in warmup".
            return Utilities.GetGameRules()?.WarmupPeriod == true;
        }
        catch (Exception exception)
        {
            Logger.LogDebug(exception, "Unable to read the warmup state.");
            return false;
        }
    }

    private int GetKillPointValue(EventPlayerDeath deathEvent)
    {
        var points = Config.Points.Kill;

        if (deathEvent.Headshot)
        {
            points += Config.Points.HeadshotBonus;
        }

        points += GetSpecialWeaponPointBonus(deathEvent.Weapon);

        return points;
    }

    private int GetDeathPenaltyValue(EventPlayerDeath deathEvent, bool isSuicide, bool isTeamKill)
    {
        if (isTeamKill)
        {
            return 0;
        }

        var penalty = Config.Points.DeathPenalty;
        if (isSuicide)
        {
            return penalty + Config.Points.SuicidePenalty;
        }

        return GetSpecialWeaponPointBonus(deathEvent.Weapon) > 0
            ? GetKillPointValue(deathEvent)
            : penalty;
    }

    private int GetSpecialWeaponPointBonus(string? rawWeapon)
    {
        var weapon = _weaponStatsService?.NormalizeWeaponName(rawWeapon) ?? string.Empty;
        if (weapon.Equals("Knife", StringComparison.OrdinalIgnoreCase))
        {
            return Config.Points.KnifeKillBonus;
        }

        if (weapon.Equals("Zeus x27", StringComparison.OrdinalIgnoreCase))
        {
            return Config.Points.TaserKillBonus;
        }

        return 0;
    }

    private int? GetResetCooldownRemaining(int lastResetUnixTime)
    {
        if (Config.ResetRankCooldownDays <= 0 || lastResetUnixTime <= 0)
        {
            return null;
        }

        // 64-bit on purpose: in int arithmetic a cooldown of a few thousand days
        // overflowed to a negative timestamp and made the reset available at once.
        var nextResetUnix = lastResetUnixTime + (Config.ResetRankCooldownDays * 86400L);
        var currentUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (currentUnix >= nextResetUnix)
        {
            return null;
        }

        return (int)Math.Min(nextResetUnix - currentUnix, int.MaxValue);
    }

    private void RecordRoundResults(int winnerTeam, RankService rankService)
    {
        if (winnerTeam <= 1 || !TryGetRealPlayers(out var players))
        {
            return;
        }

        // With teammates as enemies the T and CT sides mean nothing, so only the round
        // points apply and the round is not recorded as won or lost.
        var recordRounds = !AreTeammatesEnemies();

        foreach (var player in players)
        {
            var team = (int)player.TeamNum;
            if (team <= 1)
            {
                continue;
            }

            // Only players who were on this team when the round started.
            if (!_roundParticipation.CountsForRound(TryGetStorageSteamId(player), team))
            {
                continue;
            }

            var won = team == winnerTeam;
            var points = won ? Config.Points.TeamWin : -Config.Points.TeamLossPenalty;

            int lost;
            if (recordRounds)
            {
                rankService.TryRecordRoundResult(player, team == (int)CsTeam.CounterTerrorist, won, points, out lost);
            }
            else
            {
                rankService.TryRecordPoints(player, points, out lost);
            }

            // A won round never takes points away.
            NotifyPenalty(player, "penalty.team_loss", lost);
        }
    }

    private void RecordMatchResults(RankService rankService)
    {
        if (AreTeammatesEnemies() ||
            !TryGetTeamOutcome(out var counterTerroristResult) ||
            !TryGetRealPlayers(out var players))
        {
            return;
        }

        _matchResultRecorded = true;

        foreach (var player in players)
        {
            // Only players who played at least one round of this match on the team they finish on.
            if (!_roundParticipation.CountsForMatch(TryGetStorageSteamId(player), player.TeamNum))
            {
                continue;
            }

            var result = (CsTeam)player.TeamNum switch
            {
                CsTeam.CounterTerrorist => counterTerroristResult,
                CsTeam.Terrorist => Invert(counterTerroristResult),
                _ => (MatchResult?)null
            };

            if (result is { } playerResult)
            {
                rankService.TryRecordMatchResult(player, playerResult);
            }
        }

        static MatchResult Invert(MatchResult result) => result switch
        {
            MatchResult.Won => MatchResult.Lost,
            MatchResult.Lost => MatchResult.Won,
            _ => MatchResult.Tied
        };
    }

    private bool TryGetTeamOutcome(out MatchResult counterTerroristResult)
    {
        counterTerroristResult = MatchResult.Tied;

        try
        {
            var teams = Utilities.FindAllEntitiesByDesignerName<CCSTeam>("cs_team_manager").ToArray();
            var counterTerrorists = teams.FirstOrDefault(team => team.TeamNum == (int)CsTeam.CounterTerrorist);
            var terrorists = teams.FirstOrDefault(team => team.TeamNum == (int)CsTeam.Terrorist);
            if (counterTerrorists == null || terrorists == null)
            {
                return false;
            }

            // A surrender ends the match on the spot, whatever the score was.
            if (counterTerrorists.Surrendered != terrorists.Surrendered)
            {
                counterTerroristResult = counterTerrorists.Surrendered ? MatchResult.Lost : MatchResult.Won;
                return true;
            }

            counterTerroristResult = counterTerrorists.Score.CompareTo(terrorists.Score) switch
            {
                > 0 => MatchResult.Won,
                < 0 => MatchResult.Lost,
                _ => MatchResult.Tied
            };

            return true;
        }
        catch (Exception exception)
        {
            Logger.LogDebug(exception, "Unable to read the team scores.");
            return false;
        }
    }

    private bool TryGetCompetitiveRankService(out RankService rankService)
    {
        rankService = null!;
        if (!IsCompetitiveRankingEnabledForCurrentMap() || _rankService == null)
        {
            return false;
        }

        if (_sessionService == null || _sessionService.GetConnectedPlayerCount() < Config.MinimumPlayersForStats)
        {
            return false;
        }

        // Warmup has instant respawns, so counting it would hand out free stats.
        if (IsWarmupPeriod())
        {
            return false;
        }

        rankService = _rankService;
        return true;
    }

    private void NormalizePointSettings(UmbrellaRankedConfig.PointsSettings points)
    {
        points.Kill = ClampPointValue(points.Kill, nameof(points.Kill));
        points.HeadshotBonus = ClampPointValue(points.HeadshotBonus, nameof(points.HeadshotBonus));
        points.KnifeKillBonus = ClampPointValue(points.KnifeKillBonus, nameof(points.KnifeKillBonus));
        points.TaserKillBonus = ClampPointValue(points.TaserKillBonus, nameof(points.TaserKillBonus));
        points.Assist = ClampPointValue(points.Assist, nameof(points.Assist));
        points.DeathPenalty = ClampPointValue(points.DeathPenalty, nameof(points.DeathPenalty));
        points.SuicidePenalty = ClampPointValue(points.SuicidePenalty, nameof(points.SuicidePenalty));
        points.TeamKillPenalty = ClampPointValue(points.TeamKillPenalty, nameof(points.TeamKillPenalty));
        points.TeamKillAssistPenalty = ClampPointValue(points.TeamKillAssistPenalty, nameof(points.TeamKillAssistPenalty));
        points.Mvp = ClampPointValue(points.Mvp, nameof(points.Mvp));
        points.BombPlant = ClampPointValue(points.BombPlant, nameof(points.BombPlant));
        points.BombDefuseStart = ClampPointValue(points.BombDefuseStart, nameof(points.BombDefuseStart));
        points.BombDefuse = ClampPointValue(points.BombDefuse, nameof(points.BombDefuse));
        points.BombExplode = ClampPointValue(points.BombExplode, nameof(points.BombExplode));
        points.HostageRescue = ClampPointValue(points.HostageRescue, nameof(points.HostageRescue));
        points.HostagePickUp = ClampPointValue(points.HostagePickUp, nameof(points.HostagePickUp));
        points.HostageKillPenalty = ClampPointValue(points.HostageKillPenalty, nameof(points.HostageKillPenalty));
        points.C4PickUp = ClampPointValue(points.C4PickUp, nameof(points.C4PickUp));
        points.C4DropPenalty = ClampPointValue(points.C4DropPenalty, nameof(points.C4DropPenalty));
        points.ChickenKillPenalty = ClampPointValue(points.ChickenKillPenalty, nameof(points.ChickenKillPenalty));
        points.TeamWin = ClampPointValue(points.TeamWin, nameof(points.TeamWin));
        points.TeamLossPenalty = ClampPointValue(points.TeamLossPenalty, nameof(points.TeamLossPenalty));
    }

    private int ClampPointValue(int value, string settingName)
    {
        if (value < 0)
        {
            Logger.LogWarning("Points.{SettingName} cannot be negative. Clamping to 0.", settingName);
            return 0;
        }

        if (value > MaximumAllowedPointValue)
        {
            Logger.LogWarning(
                "Points.{SettingName} cannot be higher than {Maximum}. Clamping to {Maximum}.",
                settingName,
                MaximumAllowedPointValue,
                MaximumAllowedPointValue);
            return MaximumAllowedPointValue;
        }

        return value;
    }

    // Days after which a player drops out of the lists in Hide mode, 0 when nothing is hidden.
    private int GetHiddenInactiveDays()
    {
        return Config.PruneMode == PruneMode.Hide && Config.PruneInactiveDays > 0 ? Config.PruneInactiveDays : 0;
    }

    private TimeSpan GetTopCacheTtl()
    {
        return TimeSpan.FromSeconds(Math.Max(0, Config.TopCacheSeconds));
    }

    private bool IsCompetitiveRankingEnabledForCurrentMap()
    {
        return Config.Enabled && IsRuntimeRankCvarEnabled() && !IsCurrentMapRankDisabled();
    }

    private bool IsRuntimeRankCvarEnabled()
    {
        return CompetitiveEnabledCvar.Value;
    }

    private bool IsCurrentMapRankDisabled()
    {
        if (string.IsNullOrWhiteSpace(_currentMapName) || Config.DisabledRankMapPatterns.Count == 0)
        {
            return false;
        }

        var mapName = NormalizeMapPattern(_currentMapName);
        var leafMapName = GetLeafMapName(mapName);

        return Config.DisabledRankMapPatterns.Any(pattern =>
        {
            var normalizedPattern = NormalizeMapPattern(pattern);
            return WildcardMatches(mapName, normalizedPattern) ||
                WildcardMatches(leafMapName, normalizedPattern);
        });
    }

    private string GetCurrentMapDisplayName()
    {
        return string.IsNullOrWhiteSpace(_currentMapName) ? "unknown" : _currentMapName;
    }

    private static string GetLeafMapName(string mapName)
    {
        var slashIndex = mapName.LastIndexOf('/');
        return slashIndex >= 0 && slashIndex < mapName.Length - 1
            ? mapName[(slashIndex + 1)..]
            : mapName;
    }

    private static string NormalizeMapPattern(string value)
    {
        return value.Trim().Replace('\\', '/').ToLowerInvariant();
    }

    private static bool WildcardMatches(string value, string pattern)
    {
        if (pattern.Length == 0)
        {
            return false;
        }

        if (!pattern.Contains('*', StringComparison.Ordinal))
        {
            return string.Equals(value, pattern, StringComparison.Ordinal);
        }

        var parts = pattern.Split('*', StringSplitOptions.None);
        var position = 0;

        if (parts[0].Length > 0)
        {
            if (!value.StartsWith(parts[0], StringComparison.Ordinal))
            {
                return false;
            }

            position = parts[0].Length;
        }

        for (var index = 1; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part.Length == 0)
            {
                continue;
            }

            var foundAt = value.IndexOf(part, position, StringComparison.Ordinal);
            if (foundAt < 0)
            {
                return false;
            }

            position = foundAt + part.Length;
        }

        var lastPart = parts[^1];
        return pattern.EndsWith('*') ||
            lastPart.Length == 0 ||
            value.EndsWith(lastPart, StringComparison.Ordinal);
    }

    private static string FormatStatusTime(DateTimeOffset? value)
    {
        return value.HasValue
            ? value.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", System.Globalization.CultureInfo.InvariantCulture)
            : "never";
    }

    private string? TryGetCallerSteamId(CCSPlayerController? player)
    {
        if (_sessionService == null || !IsRealPlayer(player))
        {
            return null;
        }

        return _sessionService.TryResolveIdentity(player, out var identity)
            ? identity.SteamId
            : null;
    }

    private static string NormalizeChatMessage(string? rawMessage)
    {
        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return string.Empty;
        }

        var message = rawMessage.Trim();
        if (message.Length >= 2 && message[0] == '"' && message[^1] == '"')
        {
            message = message[1..^1].Trim();
        }

        if (message.StartsWith('!') || message.StartsWith('/'))
        {
            return string.Empty;
        }

        return message;
    }

    private string GetSoundResourcePath()
    {
        if (Config.Top1Sound.PlaybackMode != SoundPlaybackMode.SoundEvent)
        {
            return string.Empty;
        }

        // An explicit ResourcePath is precached exactly as written.
        if (!string.IsNullOrWhiteSpace(Config.Top1Sound.ResourcePath))
        {
            return StringSanitizer.NormalizeOptionalSoundResource(Config.Top1Sound.ResourcePath);
        }

        // Without one, Value is only a resource when it names a compiled sound file; a
        // sound event name has nothing to precache.
        return StringSanitizer.IsSoundResourceFile(Config.Top1Sound.Value)
            ? StringSanitizer.NormalizeOptionalSoundResource(Config.Top1Sound.Value)
            : string.Empty;
    }

    private void PlayTop1Sound()
    {
        var soundSample = StringSanitizer.NormalizeSoundSample(Config.Top1Sound.Value);
        if (string.IsNullOrWhiteSpace(soundSample) ||
            Config.Top1Sound.PlaybackMode == SoundPlaybackMode.Disabled)
        {
            return;
        }

        try
        {
            if (Config.Top1Sound.PlaybackMode == SoundPlaybackMode.ClientCommand)
            {
                if (!TryGetRealPlayers(out var players))
                {
                    return;
                }

                var escapedSample = StringSanitizer.SanitizeSoundClientCommandArgument(soundSample);
                if (string.IsNullOrEmpty(escapedSample))
                {
                    return;
                }

                var volume = Math.Clamp(Config.Top1Sound.Volume, 0.0f, 1.0f).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                foreach (var player in players)
                {
                    player.ExecuteClientCommand($"playvol \"{escapedSample}\" {volume}");
                }

                return;
            }

            var worldspawn = Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("worldspawn").FirstOrDefault();
            worldspawn?.EmitSound(soundSample, null, Config.Top1Sound.Volume, Config.Top1Sound.Pitch);
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Failed to play the configured top-1 sound.");
        }
    }

    private void LoadConnectedPlayersWhenGlobalsAreReady()
    {
        if (!_loadConnectedPlayersWhenGlobalsAreReady)
        {
            return;
        }

        if (!TryGetRealPlayers(out var players))
        {
            return;
        }

        _loadConnectedPlayersWhenGlobalsAreReady = false;
        foreach (var player in players)
        {
            StartPlayerLoad(player);
        }

        if (_startupPrunePending)
        {
            _startupPrunePending = false;
            var excluded = GetPruneExclusions();
            RunBackground(() => PruneNowAsync(showStartedMessage: false, steamIdForReply: null, excluded), "initial prune");
        }
    }

    private bool TryGetRealPlayers(out IReadOnlyList<CCSPlayerController> players)
    {
        players = Array.Empty<CCSPlayerController>();

        try
        {
            players = Utilities.GetPlayers().Where(IsRealPlayer).ToArray();
            return true;
        }
        catch (InvalidOperationException exception) when (IsGlobalVariablesNotReady(exception))
        {
            return false;
        }
        catch (Exception exception)
        {
            Logger.LogDebug(exception, "Unable to enumerate players safely.");
            return false;
        }
    }

    private static bool IsGlobalVariablesNotReady(Exception exception)
    {
        return exception.Message.Contains("Global Variables not initialized yet", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A boolean console variable looked up once. When the lookup fails it is not repeated
    /// on every call: it is warned about once and tried again at most once per map.
    /// </summary>
    private sealed class CachedBoolCvar(string name, ILogger logger)
    {
        private ConVar<bool>? _cvar;
        private bool _lookupFailed;
        private string _failedOnMap = string.Empty;
        private bool _warned;

        public bool Read(string currentMap)
        {
            if (_cvar == null)
            {
                if (_lookupFailed && string.Equals(_failedOnMap, currentMap, StringComparison.Ordinal))
                {
                    return false;
                }

                try
                {
                    _cvar = ConVar<bool>.Find(name);
                }
                catch (Exception exception)
                {
                    logger.LogDebug(exception, "ConVar lookup for {Name} threw.", name);
                }

                if (_cvar == null)
                {
                    return MarkFailed(currentMap);
                }

                _lookupFailed = false;
            }

            try
            {
                return _cvar.Value;
            }
            catch (Exception exception)
            {
                // Find also returns a handle for a cvar of another type; reading it is what
                // throws, so this is a failed lookup too and is retried on the next map.
                logger.LogDebug(exception, "Reading {Name} failed.", name);
                _cvar = null;
                return MarkFailed(currentMap);
            }
        }

        private bool MarkFailed(string currentMap)
        {
            _lookupFailed = true;
            _failedOnMap = currentMap;
            if (!_warned)
            {
                _warned = true;
                logger.LogWarning("Console variable {Name} could not be resolved as a boolean; it is read as 0 until a later map finds it.", name);
            }

            return false;
        }
    }

    private sealed class PendingIdentity(DateTimeOffset since)
    {
        public DateTimeOffset Since { get; } = since;

        public bool Warned { get; set; }
    }

    private sealed record WeaponCategoryDefinition(string Id, string TitleKey);

    private sealed record WeaponMenuCategory(string TitleKey, IReadOnlyList<string> Weapons);
}

