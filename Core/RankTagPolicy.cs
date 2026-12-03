using System.Globalization;

namespace UmbrellaRanked.Core;

public sealed record AppliedRankTag(string? ScoreTag, string? ChatTag);

public enum RankTagAction
{
    None,
    Apply,
    Release,
    Yield
}

// ResetScore and ResetChat tell Release and Yield which of the fields we applied are still
// ours and so must be put back. A field another plugin changed is left alone.
public readonly record struct RankTagDecision(RankTagAction Action, AppliedRankTag? Desired, bool ResetScore = false, bool ResetChat = false);

// Pure decision logic for the cs2-tags integration. No CSSharp or TagsApi types, so the
// whole table can be tested without a server.
public static class RankTagPolicy
{
    public const string PositionPlaceholder = "{position}";

    public static string? Format(string template, int position)
    {
        if (string.IsNullOrEmpty(template))
        {
            return null;
        }

        return template.Replace(PositionPlaceholder, position.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    // Which fields of what we applied still hold our value, so a Reset only touches those.
    public static (bool Score, bool Chat) FieldsToReset(AppliedRankTag applied, string? currentScore, string? currentChat)
    {
        return (
            applied.ScoreTag != null && string.Equals(currentScore, applied.ScoreTag, StringComparison.Ordinal),
            applied.ChatTag != null && string.Equals(currentChat, applied.ChatTag, StringComparison.Ordinal));
    }

    private static RankTagDecision MakeStop(RankTagAction action, AppliedRankTag applied, string? currentScore, string? currentChat)
    {
        var (score, chat) = FieldsToReset(applied, currentScore, currentChat);
        return new RankTagDecision(action, null, score, chat);
    }

    // hasOwnTag: true when cs2-tags gave the player a tag of their own (SteamID, #group,
    // @permission), false when it is the [Default] tag, null when it could not be told.
    public static RankTagDecision Decide(
        bool active,
        bool? hasOwnTag,
        int? position,
        int maxPosition,
        string scoreTemplate,
        string chatTemplate,
        AppliedRankTag? applied,
        string? currentScore,
        string? currentChat)
    {
        if (hasOwnTag is null)
        {
            return new RankTagDecision(RankTagAction.None, null);
        }

        var releaseOrNothing = applied != null
            ? MakeStop(RankTagAction.Release, applied, currentScore, currentChat)
            : new RankTagDecision(RankTagAction.None, null);

        if (hasOwnTag.Value || !active)
        {
            return releaseOrNothing;
        }

        if (position is null)
        {
            return new RankTagDecision(RankTagAction.None, null);
        }

        if (position.Value <= 0 || (maxPosition > 0 && position.Value > maxPosition))
        {
            return releaseOrNothing;
        }

        var desired = new AppliedRankTag(Format(scoreTemplate, position.Value), Format(chatTemplate, position.Value));

        if (applied != null)
        {
            // Another plugin changed a field we own: do not fight it.
            if ((applied.ScoreTag != null && !string.Equals(currentScore, applied.ScoreTag, StringComparison.Ordinal))
                || (applied.ChatTag != null && !string.Equals(currentChat, applied.ChatTag, StringComparison.Ordinal)))
            {
                return MakeStop(RankTagAction.Yield, applied, currentScore, currentChat);
            }

            if (desired == applied)
            {
                return new RankTagDecision(RankTagAction.None, null);
            }
        }

        return new RankTagDecision(RankTagAction.Apply, desired);
    }
}
