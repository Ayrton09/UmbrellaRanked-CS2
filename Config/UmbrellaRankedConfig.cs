using System.Text.Json.Serialization;
using CounterStrikeSharp.API.Core;

namespace UmbrellaRanked.Config;

public sealed class UmbrellaRankedConfig : BasePluginConfig
{
    [JsonPropertyName("Enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("DatabaseMode")]
    public DatabaseMode DatabaseMode { get; set; } = DatabaseMode.MySql;

    [JsonPropertyName("MinimumKillsRequired")]
    public int MinimumKillsRequired { get; set; } = 100;

    [JsonPropertyName("MinimumPlayersForStats")]
    public int MinimumPlayersForStats { get; set; } = 4;

    [JsonPropertyName("DisabledRankMapPatterns")]
    public List<string> DisabledRankMapPatterns { get; set; } =
    [
        "surf_*",
        "mg_*",
        "bhop_*",
        "jb_*",
        "dr_*",
        "deathrun_*"
    ];

    [JsonPropertyName("RankingMode")]
    public RankingMode RankingMode { get; set; } = RankingMode.Points;

    [JsonPropertyName("BotKillPoints")]
    public bool BotKillPoints { get; set; } = true;

    // Teammates who die in a molotov or incendiary fire are not teamkills when true.
    [JsonPropertyName("IgnoreFireTeamKills")]
    public bool IgnoreFireTeamKills { get; set; }

    [JsonPropertyName("NotifyPenalties")]
    public bool NotifyPenalties { get; set; }

    [JsonPropertyName("Points")]
    public PointsSettings Points { get; set; } = new();

    [JsonPropertyName("CommandCooldownSeconds")]
    public double CommandCooldownSeconds { get; set; } = 3.0;

    [JsonPropertyName("AutosaveIntervalSeconds")]
    public double AutosaveIntervalSeconds { get; set; } = 120.0;

    [JsonPropertyName("PruneInactiveDays")]
    public int PruneInactiveDays { get; set; } = 35;

    [JsonPropertyName("PruneMode")]
    public PruneMode PruneMode { get; set; } = PruneMode.Delete;

    [JsonPropertyName("PruneOnStartup")]
    public bool PruneOnStartup { get; set; } = false;

    [JsonPropertyName("PruneCheckIntervalHours")]
    public double PruneCheckIntervalHours { get; set; } = 6.0;

    [JsonPropertyName("AllowResetRank")]
    public bool AllowResetRank { get; set; } = true;

    [JsonPropertyName("ResetRankCooldownDays")]
    public int ResetRankCooldownDays { get; set; } = 30;

    [JsonPropertyName("TopAnnouncementThreshold")]
    public int TopAnnouncementThreshold { get; set; } = 5;

    [JsonPropertyName("LeaderboardLimit")]
    public int LeaderboardLimit { get; set; } = 50;

    [JsonPropertyName("TopCacheSeconds")]
    public double TopCacheSeconds { get; set; } = 20.0;

    [JsonPropertyName("MySql")]
    public MySqlConnectionSettings MySql { get; set; } = new();

    [JsonPropertyName("Sqlite")]
    public SqliteConnectionSettings Sqlite { get; set; } = new();

    [JsonPropertyName("Top1Sound")]
    public Top1SoundSettings Top1Sound { get; set; } = new();

    [JsonPropertyName("Cs2Tags")]
    public Cs2TagsSettings Cs2Tags { get; set; } = new();

    [JsonPropertyName("NearbyRanks")]
    public NearbyRanksSettings NearbyRanks { get; set; } = new();

    [JsonPropertyName("Targets")]
    public TargetsSettings Targets { get; set; } = new();

    [JsonPropertyName("RoundEnd")]
    public RoundEndSettings RoundEnd { get; set; } = new();

    public sealed class MySqlConnectionSettings
    {
        [JsonPropertyName("Host")]
        public string Host { get; set; } = "127.0.0.1";

        [JsonPropertyName("Port")]
        public uint Port { get; set; } = 3306;

        [JsonPropertyName("Database")]
        public string Database { get; set; } = "umbrella_ranked";

        [JsonPropertyName("Username")]
        public string Username { get; set; } = "root";

        [JsonPropertyName("Password")]
        public string Password { get; set; } = "change-me";

        [JsonPropertyName("ConnectionTimeoutSeconds")]
        public uint ConnectionTimeoutSeconds { get; set; } = 15;

        [JsonPropertyName("MinimumPoolSize")]
        public uint MinimumPoolSize { get; set; } = 0;

        [JsonPropertyName("MaximumPoolSize")]
        public uint MaximumPoolSize { get; set; } = 50;

        [JsonPropertyName("SslMode")]
        public DatabaseSslMode SslMode { get; set; } = DatabaseSslMode.Preferred;
    }

    public sealed class SqliteConnectionSettings
    {
        [JsonPropertyName("FilePath")]
        public string FilePath { get; set; } = "data/umbrella_ranked.sqlite";

        [JsonPropertyName("BusyTimeoutSeconds")]
        public int BusyTimeoutSeconds { get; set; } = 5;

        [JsonPropertyName("UseWriteAheadLogging")]
        public bool UseWriteAheadLogging { get; set; } = true;
    }

    public sealed class PointsSettings
    {
        [JsonPropertyName("Kill")]
        public int Kill { get; set; } = 2;

        [JsonPropertyName("HeadshotBonus")]
        public int HeadshotBonus { get; set; } = 1;

        [JsonPropertyName("KnifeKillBonus")]
        public int KnifeKillBonus { get; set; } = 3;

        [JsonPropertyName("TaserKillBonus")]
        public int TaserKillBonus { get; set; } = 2;

        [JsonPropertyName("Assist")]
        public int Assist { get; set; } = 1;

        [JsonPropertyName("DeathPenalty")]
        public int DeathPenalty { get; set; } = 2;

        [JsonPropertyName("SuicidePenalty")]
        public int SuicidePenalty { get; set; } = 3;

        [JsonPropertyName("TeamKillPenalty")]
        public int TeamKillPenalty { get; set; } = 5;

        [JsonPropertyName("TeamKillAssistPenalty")]
        public int TeamKillAssistPenalty { get; set; }

        [JsonPropertyName("Mvp")]
        public int Mvp { get; set; } = 1;

        [JsonPropertyName("BombPlant")]
        public int BombPlant { get; set; } = 2;

        [JsonPropertyName("BombDefuseStart")]
        public int BombDefuseStart { get; set; }

        [JsonPropertyName("BombDefuse")]
        public int BombDefuse { get; set; } = 3;

        [JsonPropertyName("BombExplode")]
        public int BombExplode { get; set; } = 3;

        [JsonPropertyName("HostageRescue")]
        public int HostageRescue { get; set; } = 3;

        [JsonPropertyName("HostagePickUp")]
        public int HostagePickUp { get; set; }

        [JsonPropertyName("HostageKillPenalty")]
        public int HostageKillPenalty { get; set; }

        [JsonPropertyName("C4PickUp")]
        public int C4PickUp { get; set; }

        [JsonPropertyName("C4DropPenalty")]
        public int C4DropPenalty { get; set; }

        [JsonPropertyName("ChickenKillPenalty")]
        public int ChickenKillPenalty { get; set; }

        [JsonPropertyName("TeamWin")]
        public int TeamWin { get; set; } = 1;

        [JsonPropertyName("TeamLossPenalty")]
        public int TeamLossPenalty { get; set; } = 1;
    }

    public sealed class Top1SoundSettings
    {
        [JsonPropertyName("PlaybackMode")]
        public SoundPlaybackMode PlaybackMode { get; set; } = SoundPlaybackMode.ClientCommand;

        [JsonPropertyName("Value")]
        public string Value { get; set; } = "sounds/training/bell_normal.vsnd_c";

        [JsonPropertyName("ResourcePath")]
        public string ResourcePath { get; set; } = string.Empty;

        [JsonPropertyName("Volume")]
        public float Volume { get; set; } = 0.3f;

        [JsonPropertyName("Pitch")]
        public float Pitch { get; set; } = 0.0f;
    }

    public sealed class Cs2TagsSettings
    {
        public const double MinRefreshIntervalSeconds = 15.0;
        public const double MaxRefreshIntervalSeconds = 3600.0;

        [JsonPropertyName("Enabled")]
        public bool Enabled { get; set; } = false;

        [JsonPropertyName("ScoreTag")]
        public string ScoreTag { get; set; } = "Top {position}";

        [JsonPropertyName("ChatTag")]
        public string ChatTag { get; set; } = string.Empty;

        [JsonPropertyName("MaxPosition")]
        public int MaxPosition { get; set; } = 0;

        [JsonPropertyName("RefreshIntervalSeconds")]
        public double RefreshIntervalSeconds { get; set; } = 60.0;

        // Fixes invalid values in place and returns the warnings to log. The templates are
        // never trimmed: a space around the position is a legitimate choice.
        public static IReadOnlyList<string> Normalize(Cs2TagsSettings settings)
        {
            var warnings = new List<string>();
            settings.ScoreTag ??= string.Empty;
            settings.ChatTag ??= string.Empty;

            if (settings.MaxPosition < 0)
            {
                settings.MaxPosition = 0;
            }

            var interval = settings.RefreshIntervalSeconds;
            if (double.IsNaN(interval) || double.IsInfinity(interval))
            {
                interval = 60.0;
            }

            settings.RefreshIntervalSeconds = Math.Clamp(interval, MinRefreshIntervalSeconds, MaxRefreshIntervalSeconds);

            if (settings.Enabled && settings.ScoreTag.Length == 0 && settings.ChatTag.Length == 0)
            {
                warnings.Add("Cs2Tags.Enabled is true but ScoreTag and ChatTag are both empty, so the integration is disabled.");
                settings.Enabled = false;
            }

            return warnings;
        }
    }

    public sealed class TargetsSettings
    {
        public const int MinMultiplier = 1;
        public const int MaxMultiplier = 10;

        [JsonPropertyName("Enabled")]
        public bool Enabled { get; set; }

        [JsonPropertyName("Multiplier")]
        public int Multiplier { get; set; } = 3;

        [JsonPropertyName("NemesisDeathPenalty")]
        public bool NemesisDeathPenalty { get; set; }

        [JsonPropertyName("Notify")]
        public bool Notify { get; set; } = true;

        [JsonPropertyName("TargetCommands")]
        public List<string> TargetCommands { get; set; } = ["target"];

        [JsonPropertyName("NemesisCommands")]
        public List<string> NemesisCommands { get; set; } = ["nemesis"];

        // Fixes invalid values in place and returns the warnings to log.
        public static IReadOnlyList<string> Normalize(TargetsSettings settings, RankingMode rankingMode, IReadOnlyCollection<string> usedCommands)
        {
            var warnings = new List<string>();
            var clamped = Math.Clamp(settings.Multiplier, MinMultiplier, MaxMultiplier);
            if (clamped != settings.Multiplier)
            {
                warnings.Add($"Targets.Multiplier must be between {MinMultiplier} and {MaxMultiplier}. Clamping {settings.Multiplier} to {clamped}.");
                settings.Multiplier = clamped;
            }

            if (settings.Enabled && rankingMode != RankingMode.Points)
            {
                warnings.Add("Targets only works with RankingMode Points, because points do not move the ranking in Kda mode. Disabling it.");
                settings.Enabled = false;
            }

            if (settings.Enabled)
            {
                settings.TargetCommands = NearbyRanksSettings.NormalizeCommands("Targets.TargetCommands", settings.TargetCommands, "target", usedCommands, warnings);
                settings.NemesisCommands = NearbyRanksSettings.NormalizeCommands("Targets.NemesisCommands", settings.NemesisCommands, "nemesis", [.. usedCommands, .. settings.TargetCommands], warnings);
            }

            return warnings;
        }
    }

    public sealed class RoundEndSettings
    {
        [JsonPropertyName("UpdateRanks")]
        public bool UpdateRanks { get; set; }

        [JsonPropertyName("NotifyRankChange")]
        public bool NotifyRankChange { get; set; }

        [JsonPropertyName("AnnounceNewTop1")]
        public bool AnnounceNewTop1 { get; set; }

        // The messages compare saved positions, so either of them needs the update too.
        [JsonIgnore]
        public bool IsActive => UpdateRanks || NotifyRankChange || AnnounceNewTop1;
    }

    public sealed class NearbyRanksSettings
    {
        public const int MinRange = 1;
        public const int MaxRange = 5;
        public const int MaxNameLength = 32;

        // Commands the plugin or CounterStrikeSharp already owns (without the css_ prefix).
        // Update this list when a command is added to the plugin: the harness compares it
        // with the AddCommand calls in UmbrellaRankedPlugin.cs.
        public static readonly IReadOnlySet<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "rank", "top", "topkda", "topassist", "toptime", "toptk", "topweapons", "toparmas", "resetrank", "rrank",
            "rank_prunenow", "rank_status", "rank_enabled",
            "plugins", "admins_reload", "groups_reload", "tags_reload",
            "admins_list", "groups_list", "overrides_list", "overrides_reload", "core_reload",
            "dump_leaks", "dump_schema", "lang",
            "1", "2", "3", "4", "5", "6", "7", "8", "9"
        };

        [JsonPropertyName("Commands")]
        public List<string> Commands { get; set; } = ["points"];

        [JsonPropertyName("Range")]
        public int Range { get; set; } = 1;

        /// <summary>
        /// Cleans a list of command names and adds what was wrong to <paramref name="warnings"/>.
        /// An empty list is valid and disables the command.
        /// </summary>
        public static List<string> NormalizeCommands(
            string setting,
            List<string>? names,
            string defaultName,
            IReadOnlyCollection<string> alreadyUsed,
            List<string> warnings)
        {
            if (names == null)
            {
                warnings.Add($"{setting} is null. Using the default [\"{defaultName}\"]. Use [] to disable the command.");
                names = [defaultName];
            }

            var result = new List<string>();
            foreach (var entry in names)
            {
                var typed = (entry ?? string.Empty).Trim();
                var name = typed.ToLowerInvariant();
                var original = entry ?? "null";

                if (!string.Equals(typed, name, StringComparison.Ordinal))
                {
                    warnings.Add($"{setting} entry \"{original}\": the name was lower-cased.");
                }

                if (name.Length > 0 && (name[0] == '!' || name[0] == '/'))
                {
                    name = name[1..];
                    warnings.Add($"{setting} entry \"{original}\": the leading '!' or '/' was removed.");
                }

                if (name.StartsWith("css_", StringComparison.Ordinal))
                {
                    name = name[4..];
                    warnings.Add($"{setting} entry \"{original}\": the css_ prefix was removed.");
                }

                if (name.Length == 0)
                {
                    warnings.Add($"{setting} entry \"{original}\" is empty and was ignored.");
                    continue;
                }

                if (!IsValidName(name))
                {
                    warnings.Add($"{setting} entry \"{original}\" is invalid (use 1 to {MaxNameLength} characters from a-z, 0-9 and _) and was ignored.");
                    continue;
                }

                if (ReservedNames.Contains(name) || alreadyUsed.Contains(name, StringComparer.Ordinal))
                {
                    warnings.Add($"{setting} entry \"{original}\" is reserved (css_{name} already exists) and was ignored.");
                    continue;
                }

                if (result.Contains(name, StringComparer.Ordinal))
                {
                    warnings.Add($"{setting} entry \"{original}\" is a duplicate and was ignored.");
                    continue;
                }

                result.Add(name);
            }

            if (names.Count > 0 && result.Count == 0)
            {
                warnings.Add($"{setting} has no valid command left: the command is disabled.");
            }

            return result;
        }

        // Fixes invalid values in place and returns the warnings to log. An empty list is
        // valid and disables the command.
        public static IReadOnlyList<string> Normalize(NearbyRanksSettings settings)
        {
            var warnings = new List<string>();

            settings.Commands = NormalizeCommands("NearbyRanks.Commands", settings.Commands, "points", [], warnings);

            if (settings.Range < MinRange || settings.Range > MaxRange)
            {
                var clamped = Math.Clamp(settings.Range, MinRange, MaxRange);
                warnings.Add($"NearbyRanks.Range must be between {MinRange} and {MaxRange}. Clamping {settings.Range} to {clamped}.");
                settings.Range = clamped;
            }

            return warnings;
        }

        private static bool IsValidName(string name)
        {
            if (name.Length == 0 || name.Length > MaxNameLength)
            {
                return false;
            }

            foreach (var c in name)
            {
                var ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
