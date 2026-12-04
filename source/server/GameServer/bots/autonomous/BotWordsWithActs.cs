using System;
using log4net;

namespace DOL.GS;

/// <summary>
/// Realism 3b (#486): when a bot says "brb" it actually goes idle; when it says "back" it resumes.
/// A bot that says "camp here" stops the group; a bot that says "thanks" after a heal does so because
/// it was healed. Words match acts.
///
/// The idle state is a TempProperty the brain reads: a bot with <see cref="IsIdle"/> true stops
/// moving, stops following, sits and does not start new pulls or fights until it says "back" or the
/// idle expires. The idle is set when the bot's own line is spoken (the caller is the chat coordinator
/// or the schedule goodbye), not from the text alone, so a player typing "brb" in /group never idles
/// a bot.
/// </summary>
public static class BotWordsWithActs
{
    private static readonly ILog Log = LogManager.GetLogger(typeof(BotWordsWithActs));

    /// <summary>The TempProperty key for the idle-until timestamp (GameLoop.GameLoopTime).</summary>
    public const string IdleUntilProperty = "BotBrbIdleUntil";

    /// <summary>How long a "brb" idle lasts at most: 5 minutes (then the bot resumes on its own).</summary>
    public const long MaxIdleMs = 5 * 60_000;

    /// <summary>The minimum idle: 30 seconds.</summary>
    public const long MinIdleMs = 30_000;

    /// <summary>
    /// Called when a bot speaks a line. If the line says "brb" or "afk", the bot goes idle; if it says "back",
    /// the idle ends. Pure decision, side-effecting state write.
    /// </summary>
    public static void OnBotSpoke(GameBot bot, string text, long now)
    {
        if (bot == null || string.IsNullOrWhiteSpace(text))
            return;
        if (AutonomousChatEngagement.SaysAway(text))
        {
            long duration = MinIdleMs + (long)(new Random((int)(bot.DatabaseID ^ now)).NextDouble() * (MaxIdleMs - MinIdleMs));
            GoIdle(bot, now + duration);
        }
        else if (AutonomousChatEngagement.SaysBack(text))
        {
            Resume(bot);
        }
    }

    /// <summary>Put the bot into idle state until the given time.</summary>
    public static void GoIdle(GameBot bot, long until)
    {
        if (bot == null)
            return;
        bot.TempProperties.SetProperty(IdleUntilProperty, until);
        bot.StopMoving();
        bot.StopFollowing();
        if (!bot.InCombat)
            bot.SitByHabit();
        Log.Info($"BOT_BRB_IDLE bot=\"{bot.Name}\" id={bot.DatabaseID} until={until}");
    }

    /// <summary>End the bot's idle state (it said "back" or the timer expired).</summary>
    public static void Resume(GameBot bot)
    {
        if (bot == null)
            return;
        if (bot.TempProperties.GetProperty<long>(IdleUntilProperty, 0) > 0)
        {
            bot.TempProperties.RemoveProperty(IdleUntilProperty);
            bot.StandFromHabit();
            Log.Info($"BOT_BRB_RESUME bot=\"{bot.Name}\" id={bot.DatabaseID}");
        }
    }

    /// <summary>Whether the bot is idle now (it said "brb" and hasn't said "back" yet, and the timer hasn't expired).</summary>
    public static bool IsIdle(GameBot bot)
    {
        if (bot == null)
            return false;
        long until = bot.TempProperties.GetProperty<long>(IdleUntilProperty, 0);
        if (until <= 0)
            return false;
        if (GameLoop.GameLoopTime >= until)
        {
            bot.TempProperties.RemoveProperty(IdleUntilProperty);
            return false;
        }
        return true;
    }

    /// <summary>Whether the bot is idle now, from plain values (for unit tests). Pure.</summary>
    public static bool IsIdle(long idleUntil, long now) => idleUntil > 0 && now < idleUntil;
}
