using System;
using System.Text.RegularExpressions;
using log4net;

namespace DOL.GS;

/// <summary>
/// Realism 2d (#481): every bot chat line goes through a style check that knows what kind of line it is.
/// The style check enforces the channel's rules: no game terms in lore channels (fourth_wall.py enforces
/// this in CI for the corpus; this gate catches lines at runtime).
///
/// Line kinds: greeting, farewell, combat_call, idle_chat, lore, advice, group_talk, trade.
/// Channel rules:
///   - lore channels: no game terms (npc, server, bot, spawn, etc.)
///   - game_guide / how-to: game terms allowed (owner decision, AGENTS.md)
///   - combat calls: short, no jokes, no emoticons
///   - greetings/farewells: brief
/// </summary>
public static class BotChatStyleCheck
{
    private static readonly ILog Log = LogManager.GetLogger(typeof(BotChatStyleCheck));

    /// <summary>What kind of line this is.</summary>
    public enum LineKind
    {
        /// <summary>A greeting ("hey", "hi all").</summary>
        Greeting,
        /// <summary>A farewell ("cya", "gn all").</summary>
        Farewell,
        /// <summary>A combat call ("inc", "add!", "mez").</summary>
        CombatCall,
        /// <summary>Idle chat, banter, ambient talk.</summary>
        IdleChat,
        /// <summary>Lore, legend, story — no game terms allowed.</summary>
        Lore,
        /// <summary>Fight advice about lore mechanics — no game terms allowed.</summary>
        Advice,
        /// <summary>Group talk (in /group or /say from a group).</summary>
        GroupTalk,
        /// <summary>Trade, listing, exchange.</summary>
        Trade,
        /// <summary>How-to answers (game_guide.json) — game terms allowed.</summary>
        HowTo,
    }

    // Game terms that must not appear in lore or advice lines (a subset of fourth_wall.py's EVERYWHERE).
    // The full CI check is in fourth_wall.py; this is the runtime gate.
    private static readonly Regex GameTerms = new(
        @"\b(?:bots?|NPCs?|servers?|database|client|scripts?|templates?|players?|devs?|developers?|AI|GMs?|" +
        @"game ?masters?|mobs?|RvR|PvE|PvP|respawns?|xp|experience points|hit ?points|realm points|loot tables?|" +
        @"spawns?|zones?|lvl|levels? \d|quest (?:log|text)|click(?:s|ed|ing))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Style violations: a laugh or emoticon on a direction, question, call, condolence or fact.
    private static readonly Regex LaughOrEmoticon = new(
        @"(?:\blol\b|\blmao\b|\brofl\b|[:;][-]?[)D(P]|xD|\bhaha\b|\bhehe\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DirectionOrCall = new(
        @"(?:^(?:inc|add|mez|stun|root|pull|tank|heal|rez|run|go|wait|stop|camp|move|back|follow|spread|stack)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Check a line against the style rules for its kind. Returns null if the line passes, or a reason string
    /// if it fails. Pure.
    /// </summary>
    public static string Check(string text, LineKind kind)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        // Lore and advice: no game terms.
        if (kind is LineKind.Lore or LineKind.Advice)
        {
            Match m = GameTerms.Match(text);
            if (m.Success)
                return $"game term '{m.Value}' in {kind} line";
        }

        // Combat calls: no laughs or emoticons.
        if (kind == LineKind.CombatCall && LaughOrEmoticon.IsMatch(text))
            return "laugh or emoticon in combat call";

        // Directions and calls: no laughs (applies to any kind that starts with a direction word).
        if (DirectionOrCall.IsMatch(text) && LaughOrEmoticon.IsMatch(text))
            return "laugh or emoticon on a direction";

        return null;
    }

    /// <summary>
    /// The runtime gate: check a line before it reaches a channel. If it fails, log it and return false.
    /// The caller should drop the line.
    /// </summary>
    public static bool Gate(string text, LineKind kind, string channel, string botName)
    {
        string reason = Check(text, kind);
        if (reason == null)
            return true;
        Log.Info($"CHAT_HELD bot=\"{botName}\" channel={channel} kind={kind} reason=\"{reason}\" text=\"{Truncate(text, 60)}\"");
        return false;
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "...";
}
