using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using DOL.Logging;
using VC = DOL.GS.AutonomousBotVoiceCorpus;

namespace DOL.GS;

/// <summary>
/// #604 steps 2 and 4: what a group says in an RvR fight, read from step 1's grounded events (<see cref="RvrFightVoice"/>)
/// and nothing else. Step 2 is the player's group in the frontier, a battleground or Darkness Falls: an inc with realm,
/// count and place ("inc 3 mids", "4 hibs at mmg"), the main assist's target call when a gamebot leads the party, a member
/// calling his own mez, stun or root, a dead member's "rez pls", and "rp" after a kill the group fought for. Step 4 is a
/// bot battlegroup lead's calls (<see cref="RvrBattlegroupChat"/>). The rules here are pure: which events a channel says,
/// who says each, the slots the line is filled with, and the fight budget (busy in a fight, nothing out of one). Every
/// call that goes out writes its own RVR_VOICE_EVENT row (said=1), so a played hour's transcript can be checked against
/// it (session_transcript.py --rvr-calls). Tests only until a PC log shows it.
/// </summary>
public static class RvrFightCalls
{
    private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

    /// <summary>At most one RvR call of a group (or a battlegroup's chat) this often: a fight is busy, but one line at a time.</summary>
    public const long GapMilliseconds = 2_000;
    /// <summary>At most this many RvR calls of a group in <see cref="BudgetWindowMilliseconds"/>.</summary>
    public const int BudgetPerMinute = 12;
    public const long BudgetWindowMilliseconds = 60_000;
    /// <summary>One inc of an enemy realm per group this often (step 1 already says it only when the realm comes into view).</summary>
    public const long IncRepeatMilliseconds = 20_000;
    /// <summary>One RvR call by the same bot this often.</summary>
    public const long BotGapMilliseconds = 4_000;

    /// <summary>A group's (or a battlegroup chat's) calls: the call board before, and the budget's clock.</summary>
    public sealed class Budget
    {
        internal readonly Queue<long> Said = new();
        internal long Last = long.MinValue / 2;
        internal readonly long[] LastInc = [long.MinValue / 2, long.MinValue / 2, long.MinValue / 2, long.MinValue / 2];
        /// <summary>The group's last call board (the player's group; null outside RvR).</summary>
        public RvrFightBoard Previous { get; set; }
        /// <summary>The last call board held an enemy head (the PvE "pull" and "add" lines stay quiet then: the inc is said).</summary>
        public bool EnemiesInView { get; set; }
        /// <summary>The group is in RvR (its last call board was built): its PvE calls count in the budget too.</summary>
        public bool InRvr { get; set; }
        /// <summary>The calls said in the window (tests and the meter).</summary>
        public int SaidInWindow => Said.Count;
    }

    private static int RealmIndex(eRealm realm) => realm is eRealm.Albion or eRealm.Midgard or eRealm.Hibernia ? (int)realm : 0;

    /// <summary>
    /// Whether a call of <paramref name="voice"/> may go out at <paramref name="now"/>: the gap since the last call, the
    /// budget of the window and, for an inc, the realm's own repeat. Drops calls older than the window. Pure but for that.
    /// </summary>
    public static bool Allows(Budget budget, RvrVoiceEvent voice, long now)
    {
        if (budget == null || voice == null)
            return false;
        while (budget.Said.Count > 0 && now - budget.Said.Peek() >= BudgetWindowMilliseconds)
            budget.Said.Dequeue();
        if (budget.Said.Count >= BudgetPerMinute || now - budget.Last < GapMilliseconds)
            return false;
        return voice.Kind != RvrVoiceKind.Inc || now - budget.LastInc[RealmIndex(voice.Realm)] >= IncRepeatMilliseconds;
    }

    /// <summary>
    /// PR #980 review: whether an ordinary PvE call of a group in RvR (AutonomousBotCombatCalls) may go out at
    /// <paramref name="now"/>: the same gap and minute's budget as the RvR calls, so the group's calls of both kinds stay
    /// under <see cref="BudgetPerMinute"/> together. A group out of RvR is not held. Drops old calls; pure but for that.
    /// </summary>
    public static bool AllowsPve(Budget budget, long now)
    {
        if (budget is not { InRvr: true })
            return true;
        while (budget.Said.Count > 0 && now - budget.Said.Peek() >= BudgetWindowMilliseconds)
            budget.Said.Dequeue();
        return budget.Said.Count < BudgetPerMinute && now - budget.Last >= GapMilliseconds;
    }

    /// <summary>Books a PvE call of a group in RvR in its budget (nothing out of RvR).</summary>
    public static void NotePve(Budget budget, long now)
    {
        if (budget is not { InRvr: true })
            return;
        budget.Said.Enqueue(now);
        budget.Last = now;
    }

    /// <summary>Books a call that went out.</summary>
    public static void Book(Budget budget, RvrVoiceEvent voice, long now)
    {
        if (budget == null || voice == null)
            return;
        budget.Said.Enqueue(now);
        budget.Last = now;
        if (voice.Kind == RvrVoiceKind.Inc)
            budget.LastInc[RealmIndex(voice.Realm)] = now;
    }

    /// <summary>Whether a bot that last made an RvR call at <paramref name="last"/> may make another now. Pure.</summary>
    public static bool BotMaySpeak(long now, long last) => now - last >= BotGapMilliseconds;

    /// <summary>
    /// The voice-corpus topic (kind combat) a channel says an event with, or null when the channel leaves it unsaid. The
    /// player's group: inc, the target call, a kill, a rez call and its own crowd control; its "oom" stays the PvE call's
    /// (AutonomousBotCombatCalls.SelfEvent, the same fact), and it has no stance. A battlegroup lead (<paramref name="battlegroup"/>):
    /// inc, target, regroup and retreat. Pure.
    /// </summary>
    public static string Topic(RvrVoiceEvent voice, bool battlegroup)
    {
        if (voice == null)
            return null;
        if (battlegroup)
            return voice.Kind switch
            {
                RvrVoiceKind.Inc => "bg_inc",
                RvrVoiceKind.Assist => "bg_assist",
                RvrVoiceKind.Regroup => "bg_regroup",
                RvrVoiceKind.Retreat => "bg_retreat",
                _ => null,
            };
        return voice.Kind switch
        {
            RvrVoiceKind.Inc => "rvr_inc",
            RvrVoiceKind.Assist => "rvr_assist",
            RvrVoiceKind.Kill => "rvr_kill",
            RvrVoiceKind.NeedRez => "rvr_rez",
            // A mez is the one to call first: it is the one a healer can cure.
            RvrVoiceKind.Controlled when (voice.Control & RvrControlState.Mezzed) != 0 => "rvr_mezzed",
            RvrVoiceKind.Controlled when (voice.Control & RvrControlState.Stunned) != 0 => "rvr_stunned",
            RvrVoiceKind.Controlled when (voice.Control & RvrControlState.Rooted) != 0 => "rvr_rooted",
            _ => null,
        };
    }

    /// <summary>
    /// Who in the group says an event, of those <paramref name="canSpeak"/> allows: an inc the member nearest the incoming
    /// heads (he saw them first), a target call its caller (the main assist), a mez, stun or root and a rez call the member
    /// it happened to, a kill the member in the fight nearest the dead enemy. Null: nobody may (a player called it, or no
    /// gamebot was there). Pure.
    /// </summary>
    public static RvrCombatant Speaker(RvrVoiceEvent voice, RvrFightBoard board, Func<RvrCombatant, bool> canSpeak)
    {
        if (voice == null || board == null || canSpeak == null)
            return null;
        switch (voice.Kind)
        {
            case RvrVoiceKind.Assist:
                return voice.Caller != null && canSpeak(voice.Caller) ? voice.Caller : null;
            case RvrVoiceKind.NeedRez:
            case RvrVoiceKind.Controlled:
                return voice.Subject != null && !voice.Subject.IsPet && canSpeak(voice.Subject) ? voice.Subject : null;
            case RvrVoiceKind.Inc when voice.At.HasValue:
                return Nearest(board.Members, voice.At.Value.X, voice.At.Value.Y, canSpeak, fightingOnly: false);
            case RvrVoiceKind.Kill when voice.Subject != null:
                return Nearest(board.Members, voice.Subject.X, voice.Subject.Y, canSpeak, fightingOnly: true) ??
                       Nearest(board.Members, voice.Subject.X, voice.Subject.Y, canSpeak, fightingOnly: false);
            default:
                return null;
        }
    }

    private static RvrCombatant Nearest(ImmutableArray<RvrCombatant> members, float x, float y, Func<RvrCombatant, bool> canSpeak, bool fightingOnly)
    {
        RvrCombatant best = null;
        double bestDistance = double.MaxValue;
        foreach (RvrCombatant member in members)
        {
            if (member == null || member.IsPet || fightingOnly && !member.Fighting || !canSpeak(member))
                continue;
            double dx = member.X - x, dy = member.Y - y, distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                best = member;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>
    /// The slots a call is filled with, and the count it says: an inc's {count} (#528's guess, give or take 30%, from the true
    /// count by <paramref name="roll"/>), its {enemy} ("mids", or "mid" for one) and {spot} (the check spot's short name, or
    /// none, so a line that names a place is not picked); a target call's {target} (the target's class, never a name); a
    /// regroup's {spot}. Pure.
    /// </summary>
    public static (Dictionary<string, string> Slots, int SaidCount) Slots(RvrVoiceEvent voice, double roll)
    {
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        int said = 0;
        if (voice == null)
            return (slots, said);
        switch (voice.Kind)
        {
            case RvrVoiceKind.Inc:
                said = AutonomousChatFieldTalk.IncCount(voice.Count, roll);
                slots["count"] = said.ToString();
                slots["enemy"] = AutonomousChatFieldTalk.RealmWord(GlobalConstants.RealmToName(voice.Realm), modifier: said == 1);
                slots["spot"] = RvrFightVoice.PlaceWord(voice.Place);
                break;
            case RvrVoiceKind.Assist:
                slots["target"] = ClassWord(voice.Subject?.Class ?? eCharacterClass.Unknown);
                break;
            case RvrVoiceKind.Regroup:
                slots["spot"] = RvrFightVoice.PlaceWord(voice.Place);
                break;
        }
        return (slots, said);
    }

    /// <summary>A class as a call names it ("cleric", "runemaster"); null for none. Pure.</summary>
    public static string ClassWord(eCharacterClass characterClass) => characterClass switch
    {
        eCharacterClass.Unknown => null,
        // PR #980 review: the spoken name, never the code name ("mauleralb", "albionrogue").
        eCharacterClass.MaulerAlb or eCharacterClass.MaulerMid or eCharacterClass.MaulerHib => "mauler",
        eCharacterClass.AlbionRogue or eCharacterClass.MidgardRogue => "rogue",
        _ => characterClass.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Whether a group's living leader makes the target call: only an autonomous gamebot leading (a party hosting the
    /// player). A group the player leads has the player as its main assist, so no bot calls a target there. Pure.
    /// </summary>
    public static bool BotCallsTarget(bool leaderIsGamebot, bool leaderAutonomous, bool leaderAlive) =>
        leaderIsGamebot && leaderAutonomous && leaderAlive;

    /// <summary>The distance within which a battlegroup lead stands at its rally point ("regroup on me" is true then).</summary>
    public const int AtRallyRadius = 500;

    /// <summary>
    /// PR #980 review: a regroup line fits the lead: one that says "on me" only when the lead stands at the rally point
    /// (<paramref name="leadToRally"/>: its distance to it, or null with no rally point). Pure.
    /// </summary>
    public static bool RegroupLineFits(string text, double? leadToRally) =>
        !string.IsNullOrEmpty(text) && (!text.Contains("on me", StringComparison.OrdinalIgnoreCase) ||
                                        leadToRally is { } distance && distance <= AtRallyRadius);

    /// <summary>
    /// The target call a party makes when a gamebot leads it (a party hosting the player): its leader is the main assist and
    /// his live enemy target is the call. A group the player leads has the player as its main assist, so its bots call no
    /// target (null).
    /// </summary>
    private static RvrFightPlan PlanOf(Group group)
    {
        GameLiving living = group?.LivingLeader;
        var leaderBot = living as GameBot;
        if (!BotCallsTarget(leaderBot != null, leaderBot?.IsAutonomousWorldBot == true, living?.IsAlive == true))
            return RvrFightPlan.None;
        GameBot leader = leaderBot;
        GameLiving target = leader.TargetObject as GameLiving;
        return target != null && (leader.IsAttacking || leader.InCombat) && RvrFightBoards.ListsEnemy(leader.Realm, target)
            ? RvrFightPlan.None with { MainAssist = leader, CalledTarget = target }
            : RvrFightPlan.None;
    }

    /// <summary>The group id the RVR_VOICE_EVENT rows use: the living leader's database id (a bot) or object id.</summary>
    public static long GroupIdOf(GameLiving asker)
    {
        GameLiving leader = asker?.Group?.LivingLeader ?? asker;
        return leader is GameBot leaderBot ? leaderBot.DatabaseID : leader?.ObjectID ?? 0;
    }

    private static readonly ConditionalWeakTable<GameBot, StrongBox<long>> LastCallOf = new();

    /// <summary>Whether <paramref name="bot"/> may make an RvR call now, and books it when it may.</summary>
    internal static bool TakeBotTurn(GameBot bot, long now)
    {
        StrongBox<long> last = LastCallOf.GetValue(bot, static _ => new StrongBox<long>(long.MinValue / 2));
        lock (last)
        {
            if (!BotMaySpeak(now, last.Value))
                return false;
            last.Value = now;
            return true;
        }
    }

    /// <summary>
    /// Step 2, from AutonomousBotCombatCalls.Observe once a second per group (under the group's lock): in RvR, the player's
    /// group's call board, its events and the calls they make. Returns whether a call went out (the PvE calls then wait
    /// their gap). Reads the game.
    /// </summary>
    internal static bool ObserveGroup(GameBot asker, Group group, Budget budget, long now)
    {
        if (asker == null || group == null || budget == null)
            return false;
        budget.InRvr = AutonomousWorldBotController.IsBattleground(asker);
        if (!budget.InRvr)
        {
            budget.Previous = null;
            budget.EnemiesInView = false;
            return false;
        }
        RvrFightBoard previous = budget.Previous;
        RvrFightBoard board = RvrFightBoards.CallBoard(asker, now, PlanOf(group));
        budget.Previous = board;
        budget.EnemiesInView = board != null && RvrFightBoard.Centroid(board.Enemies).HasValue;
        if (board == null)
            return false;
        ImmutableArray<RvrVoiceEvent> events = RvrFightVoice.Events(previous, board, RvrFightVoice.DeadOn(previous),
            RvrFightBoards.SpotsOf(board.RegionId));
        bool said = false;
        foreach (RvrVoiceEvent voice in events)
        {
            string topic = Topic(voice, battlegroup: false);
            if (topic == null || !Allows(budget, voice, now))
                continue;
            bool dead = voice.Kind == RvrVoiceKind.NeedRez;
            RvrCombatant who = Speaker(voice, board, member => CanSpeak(member, group, dead));
            if (who?.Living is not GameBot speaker || !TakeBotTurn(speaker, now))
                continue;
            (Dictionary<string, string> slots, int count) = Slots(voice, Random.Shared.NextDouble());
            if (!AutonomousBotVoices.TryLine(speaker, "combat", out VC.Picked picked, topic: topic, slots: slots, relax: true))
                continue;
            // The budget books the try; the row is written only for a line a player saw (PR #980 review).
            Book(budget, voice, now);
            if (!AutonomousBotGroupChatter.Send(speaker, picked.Text, "none", act: "rvr_call", lineId: "rvr:" + voice.Kind))
                continue;
            said = true;
            if (Log.IsInfoEnabled)
                Log.Info(RvrFightVoice.Describe(GroupIdOf(asker), board, voice, 0, "group", speaker.DatabaseID, count));
        }
        return said;
    }

    /// <summary>A member of the player's group that may say a call: an autonomous gamebot of the group (alive, or dead for a rez call).</summary>
    private static bool CanSpeak(RvrCombatant member, Group group, bool dead) =>
        member?.Living is GameBot { IsAutonomousWorldBot: true, IsTemporaryGroupHelper: false, DatabaseID: > 0 } bot &&
        ReferenceEquals(bot.Group, group) && bot.IsAlive != dead;

    /// <summary>
    /// Step 3: the RVR_VOICE_EVENT row of a field inc a bot said in /faction (AutonomousChatFieldTalk.FieldInc), so the
    /// transcript check finds it. Logs only.
    /// </summary>
    internal static void LogFieldInc(GameBot speaker, AutonomousChatFieldTalk.FieldSight sight)
    {
        if (speaker == null || sight == null || !Log.IsInfoEnabled)
            return;
        Log.Info(FactionIncRow(GameLoop.GameLoopTime, speaker.DatabaseID, speaker.CurrentRegionID, speaker.Realm, sight.Realm, sight.Heads,
            sight.SaidCount, sight.Spot));
    }

    /// <summary>
    /// #604 (rc.5 transcript, 19:11:49 and 22:29:15): the RVR_VOICE_EVENT row of any other /faction line that names an enemy
    /// realm and a count, said by <paramref name="speaker"/>: the frontier alarm ("6 mids at Hlidskialf Faste, who wants to
    /// fight") and a thread's answer off the realm's sightings ("heard 6 hibs at breifine, just now"). Without their own row the
    /// transcript check matched them to any inc of the speaker's realm in the same 5 s, another group's sighting of another
    /// realm, and listed them as contradicting. The row carries the realm and count the line was made from. Logs only.
    /// </summary>
    internal static void LogFactionInc(GameBot speaker, eRealm enemy, int heads, int saidCount)
    {
        if (speaker == null || !Log.IsInfoEnabled)
            return;
        Log.Info(FactionIncRow(GameLoop.GameLoopTime, speaker.DatabaseID, speaker.CurrentRegionID, speaker.Realm, enemy, heads, saidCount, null));
    }

    /// <summary>The RVR_VOICE_EVENT row of an inc said in /faction (kind=Inc channel=faction said=1), group id = the speaker's. Pure.</summary>
    public static string FactionIncRow(long now, long speakerId, ushort region, eRealm speakerRealm, eRealm enemy, int heads, int saidCount,
        RvrFrontierPoi place)
    {
        RvrFightBoard board = RvrFightBoard.Build(now, region, speakerRealm, null, null);
        var voice = new RvrVoiceEvent(RvrVoiceKind.Inc) { Realm = enemy, Count = heads, Place = place };
        return RvrFightVoice.Describe(speakerId, board, voice, 0, "faction", speakerId, saidCount);
    }

    /// <summary>Step 4: the row of a battlegroup lead's call said in its chat group. Logs only.</summary>
    internal static void LogChatGroupCall(GameBot lead, RvrFightBoard board, RvrVoiceEvent voice, int saidCount)
    {
        if (lead != null && board != null && voice != null && Log.IsInfoEnabled)
            Log.Info(RvrFightVoice.Describe(GroupIdOf(lead), board, voice, 0, "chatgroup", lead.DatabaseID, saidCount));
    }
}
