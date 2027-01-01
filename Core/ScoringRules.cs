namespace UmbrellaRanked.Core;

public static class ScoringRules
{
    /// <summary>
    /// With <c>BotKillPoints</c> off, a kill or assist on a bot still counts in the
    /// statistics but is worth no points.
    /// </summary>
    public static int ApplyBotRule(int points, bool victimIsBot, bool botKillPoints)
    {
        return victimIsBot && !botKillPoints ? 0 : points;
    }

    /// <summary>
    /// How much of what a death really cost is the nemesis' part. Points stop at 0, so the
    /// normal death penalty is counted first and the nemesis only gets what is left.
    /// </summary>
    public static int NemesisLoss(int totalLost, int deathPenalty)
    {
        return Math.Max(0, totalLost - deathPenalty);
    }
}
