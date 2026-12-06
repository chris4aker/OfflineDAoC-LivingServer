using System;
using System.Text.RegularExpressions;

namespace DOL.GS;

/// <summary>
/// Realism 2d (#481): every bot chat line goes through a style check that knows what kind of line it is.
/// The say gate's Style step (BotSayGate, step 6) runs it: a line whose contract names its act is held when it breaks
/// the act's rules (a CHAT_HELD row, rule=style); a line with no contract yet is only checked in shadow (a CHAT_STYLE row,
/// the count in BotSayGate.StyleShadow) so the labels can be inferred and reviewed before the check enforces on them.
/// fourth_wall.py enforces the lore rules in CI for the corpus; this catches lines at runtime.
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
        /// <summary>A question ("anyone seen the tank?").</summary>
        Question,
        /// <summary>A direction ("pull to the hallway", "wait here").</summary>
        Direction,
        /// <summary>A condolence ("sorry for your loss", "rip").</summary>
        Condolence,
        /// <summary>A plain fact ("the boat leaves at the dock").</summary>
        Fact,
    }

    /// <summary>
    /// The kinds that never carry a laugh or an emoticon (#481: "no laugh or emoticon on a question, a call, a direction,
    /// a condolence or a fact"). Pure.
    /// </summary>
    public static bool Serious(LineKind kind) =>
        kind is LineKind.CombatCall or LineKind.Question or LineKind.Direction or LineKind.Condolence or LineKind.Fact;

    /// <summary>
    /// The kind a line's contract act names (<see cref="BotSayGate.Utterance.Act"/>), or null when the act names none the
    /// check knows (the line then goes through the shadow check only). Pure.
    /// </summary>
    public static LineKind? KindOfAct(string act) => act?.Trim().ToLowerInvariant() switch
    {
        "rvr_call" or "call" or "combat_call" => LineKind.CombatCall,
        "question" => LineKind.Question,
        "direction" or "order" => LineKind.Direction,
        "condolence" => LineKind.Condolence,
        "fact" => LineKind.Fact,
        "lore" => LineKind.Lore,
        "advice" => LineKind.Advice,
        "howto" or "how_to" or "guide" => LineKind.HowTo,
        "greeting" => LineKind.Greeting,
        "farewell" => LineKind.Farewell,
        "trade" => LineKind.Trade,
        "remark" or "idle" or "banter" => LineKind.IdleChat,
        _ => null,
    };

    private static readonly Regex Condolences = new(
        @"\b(?:sorry for your loss|rip|condolences|my sympathies|sorry to hear)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The shadow check's guess at a line with no contract: a question (ends with "?"), a direction or call (starts with
    /// one), a condolence, else idle chat. Only for counting what the contract will hold once lines carry it; never
    /// used to hold a line. Pure.
    /// </summary>
    public static LineKind Infer(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return LineKind.IdleChat;
        string trimmed = text.Trim();
        if (DirectionOrCall.IsMatch(trimmed))
            return LineKind.Direction;
        if (Condolences.IsMatch(trimmed))
            return LineKind.Condolence;
        if (trimmed.TrimEnd(')', ' ', 'D', 'P', ':', ';', '-').EndsWith('?'))
            return LineKind.Question;
        return LineKind.IdleChat;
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

        // Questions, calls, directions, condolences and facts: no laughs or emoticons.
        if (Serious(kind) && LaughOrEmoticon.IsMatch(text))
            return $"laugh or emoticon on a {kind}";

        // Any line that starts with a direction word: no laughs either.
        if (DirectionOrCall.IsMatch(text) && LaughOrEmoticon.IsMatch(text))
            return "laugh or emoticon on a direction";

        return null;
    }

}
