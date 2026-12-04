using System.Globalization;

namespace DOL.GS;

/// <summary>
/// #1084: a gamebot's personality and skill tier, written into its status row (offline_world_bots) whenever the row is
/// saved, so the launcher's roster reads one source of truth instead of copying the server's formulas.
/// <list type="bullet">
/// <item><c>PersonalityType</c>: <see cref="AutonomousBotPersonality.DisplayName"/> of <see cref="AutonomousBotPersonality.TypeFor"/>:
/// Leveler, Socialite, Daredevil, Explorer, Crafter or "No Lifer".</item>
/// <item><c>PersonalityTraits</c>: "curiosity,risk,sociability,patience,chattiness", each 0-9, from
/// <see cref="AutonomousBotPersonality.For(long)"/> (e.g. "2,5,4,8,3"; invariant digits, no spaces).</item>
/// <item><c>SkillTier</c>: Casual, Average or Veteran: the bot's current grown tier (<see cref="BotSkill.SavedTierOf"/>).</item>
/// </list>
/// Autonomous gamebots only (<see cref="BotPersonKey.Of(GameBot)"/>): a companion's row is set to NULL, and players have no
/// row here. A row stays NULL until the bot is next saved. The values are deterministic and cheap; nothing reads them back.
/// </summary>
public static class BotRosterProfile
{
    /// <summary>"c,r,s,p,ch". Pure.</summary>
    public static string TraitsText(BotPersonalityTraits traits) => string.Join(",",
        traits.Curiosity.ToString(CultureInfo.InvariantCulture), traits.Risk.ToString(CultureInfo.InvariantCulture),
        traits.Sociability.ToString(CultureInfo.InvariantCulture), traits.Patience.ToString(CultureInfo.InvariantCulture),
        traits.Chattiness.ToString(CultureInfo.InvariantCulture));

    /// <summary>Writes a person's values into the row (or clears them when <paramref name="personality"/> is null). Pure.</summary>
    public static void Write(OfflineWorldBotRecord record, BotPersonality? personality, RvrSkillTier tier)
    {
        if (record == null)
            return;
        if (personality is not { } p)
        {
            record.PersonalityType = null;
            record.PersonalityTraits = null;
            record.SkillTier = null;
            return;
        }
        record.PersonalityType = AutonomousBotPersonality.DisplayName(p.Type);
        record.PersonalityTraits = TraitsText(p.Traits);
        record.SkillTier = tier.ToString();
    }

    /// <summary>The bot's values into its own status row (GameBot.PrepareAutonomousStateSnapshot).</summary>
    public static void Write(OfflineWorldBotRecord record, GameBot bot)
    {
        if (BotPersonKey.Of(bot).IsNone)
        {
            Write(record, null, default);
            return;
        }
        Write(record, AutonomousBotPersonality.For(bot.DatabaseID), BotSkill.SavedTierOf(bot));
    }
}
