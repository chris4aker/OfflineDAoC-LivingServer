using System.Collections.Generic;
using System.Collections.Immutable;
using System.Numerics;

namespace DOL.GS;

/// <summary>What happened in a fight that a member of the group could call out (#604 step 1). No text: the calls are step 2.</summary>
public enum RvrVoiceKind : byte
{
    /// <summary>Enemies of a realm came into view where the board held none of that realm ("inc 3 mids").</summary>
    Inc,
    /// <summary>The main assist called a new target that is on the board ("assist X").</summary>
    Assist,
    /// <summary>An enemy the group fought died ("rp").</summary>
    Kill,
    /// <summary>A member died ("rez pls").</summary>
    NeedRez,
    /// <summary>A member was mezzed, stunned or rooted.</summary>
    Controlled,
    /// <summary>A member's mez, stun or root ended ("was mezzed").</summary>
    Freed,
    /// <summary>A member who uses power ran low in a fight ("oom").</summary>
    Oom,
    /// <summary>The group took the retreat stance ("run").</summary>
    Retreat,
    /// <summary>The group took the regroup stance ("regroup at ...").</summary>
    Regroup,
}

/// <summary>
/// One callable fight event, read from two consecutive fight boards of the same group (#604 step 1). Every event comes
/// from a fact on the boards: an enemy or member on them, the plan's call or stance, or a death the builder saw.
/// </summary>
public sealed record RvrVoiceEvent(RvrVoiceKind Kind)
{
    /// <summary>The enemy (Assist, Kill) or member (NeedRez, Controlled, Freed, Oom) the event is about; null otherwise.</summary>
    public RvrCombatant Subject { get; init; }
    /// <summary>Assist: the main assist who called it, when he is on the board.</summary>
    public RvrCombatant Caller { get; init; }
    /// <summary>Inc: the enemies' realm.</summary>
    public eRealm Realm { get; init; }
    /// <summary>Inc: how many enemy heads of <see cref="Realm"/> (pets not counted) the board holds: the true count.</summary>
    public int Count { get; init; }
    /// <summary>Controlled: the control taken; Freed: the control that ended.</summary>
    public RvrControlState Control { get; init; }
    /// <summary>Inc: the centre of the incoming heads; Regroup: the rally point; null otherwise.</summary>
    public Vector3? At { get; init; }
    /// <summary>The check spot (milegate, camp, landmark) nearest <see cref="At"/> within <see cref="RvrFightVoice.PlaceRadius"/>; null: none.</summary>
    public RvrFrontierPoi Place { get; init; }
}

/// <summary>
/// #604 step 1: the fight events a group's calls may be made from. Pure: it reads two boards (plain snapshots), the keys
/// of the combatants the builder saw die and the region's check spots, and returns typed events. It never invents one: no
/// inc without an enemy on the board, no rez call without a dead member, no "rp" without a dead enemy the group fought.
/// The events are published on the board (<see cref="RvrFightBoard.Voice"/>) and logged as RVR_VOICE_EVENT; nothing
/// says them yet.
/// </summary>
public static class RvrFightVoice
{
    /// <summary>A board pair further apart than this is not compared member by member (deaths and control would be stale).</summary>
    public const long PairGapMilliseconds = 5_000;

    /// <summary>A check spot this close to an inc or a rally point names its place.</summary>
    public const int PlaceRadius = 6_000;

    /// <summary>A member below this power share in a fight is out of power (the group calls' own threshold).</summary>
    public const int OomPercent = AutonomousBotCombatCalls.OomPercent;

    /// <summary>
    /// The events between <paramref name="previous"/> (the board before, or null) and <paramref name="board"/>.
    /// <paramref name="dead"/> holds the keys of combatants on <paramref name="previous"/> that are now dead (the builder
    /// reads them from the live objects); <paramref name="spots"/> are the check spots of the board's region (may be
    /// empty). Order: stance, inc, assist, kill, rez, control, power. Pure.
    /// </summary>
    public static ImmutableArray<RvrVoiceEvent> Events(RvrFightBoard previous, RvrFightBoard board, IReadOnlySet<long> dead,
        IReadOnlyList<RvrFrontierPoi> spots)
    {
        if (board == null)
            return ImmutableArray<RvrVoiceEvent>.Empty;
        if (previous != null && previous.RegionId != board.RegionId)
            previous = null;
        // Members and enemies are compared only on a fresh pair; the plan's call and stance carry over between boards.
        RvrFightBoard pair = previous != null && board.BuiltAt - previous.BuiltAt <= PairGapMilliseconds ? previous : null;
        var events = ImmutableArray.CreateBuilder<RvrVoiceEvent>();

        Stance(previous, board, spots, events);
        Incs(pair, board, spots, events);
        Assist(previous, board, events);
        if (pair != null)
        {
            Deaths(pair, board, dead, events);
            Control(pair, board, events);
            Power(pair, board, events);
        }
        return events.ToImmutable();
    }

    private static void Stance(RvrFightBoard previous, RvrFightBoard board, IReadOnlyList<RvrFrontierPoi> spots,
        ImmutableArray<RvrVoiceEvent>.Builder events)
    {
        // Only the main body has a stance (RvrFightBoard.MainBody).
        if (!board.MainBody)
            return;
        RvrStance before = previous?.Plan?.Stance ?? RvrStance.Engage;
        RvrStance now = board.Plan?.Stance ?? RvrStance.Engage;
        if (now == before)
            return;
        if (now == RvrStance.Retreat)
            events.Add(new RvrVoiceEvent(RvrVoiceKind.Retreat));
        else if (now == RvrStance.Regroup)
        {
            Vector3? rally = board.Plan.RallyPoint.HasValue && board.Plan.RallyRegion == board.RegionId ? board.Plan.RallyPoint : null;
            events.Add(new RvrVoiceEvent(RvrVoiceKind.Regroup) { At = rally, Place = rally.HasValue ? PlaceNear(spots, board.RegionId, rally.Value) : null });
        }
    }

    private static void Incs(RvrFightBoard pair, RvrFightBoard board, IReadOnlyList<RvrFrontierPoi> spots,
        ImmutableArray<RvrVoiceEvent>.Builder events)
    {
        foreach (eRealm realm in new[] { eRealm.Albion, eRealm.Midgard, eRealm.Hibernia })
        {
            if (realm == board.Realm)
                continue;
            int heads = Heads(board.Enemies, realm, out Vector3 centre);
            if (heads == 0 || pair != null && Heads(pair.Enemies, realm, out _) > 0)
                continue;
            events.Add(new RvrVoiceEvent(RvrVoiceKind.Inc)
            {
                Realm = realm, Count = heads, At = centre, Place = PlaceNear(spots, board.RegionId, centre),
            });
        }
    }

    private static void Assist(RvrFightBoard previous, RvrFightBoard board, ImmutableArray<RvrVoiceEvent>.Builder events)
    {
        GameLiving called = board.Plan?.CalledTarget;
        if (called == null || board.Plan.MainAssist == null || ReferenceEquals(called, previous?.Plan?.CalledTarget))
            return;
        // Grounded: the called target is an enemy on this board.
        RvrCombatant target = ByLiving(board.Enemies, called);
        if (target == null)
            return;
        events.Add(new RvrVoiceEvent(RvrVoiceKind.Assist) { Subject = target, Caller = ByLiving(board.Members, board.Plan.MainAssist) });
    }

    private static void Deaths(RvrFightBoard pair, RvrFightBoard board, IReadOnlySet<long> dead,
        ImmutableArray<RvrVoiceEvent>.Builder events)
    {
        if (dead == null || dead.Count == 0)
            return;
        foreach (RvrCombatant enemy in pair.Enemies)
            // An enemy the group fought (it hit the group or the group had it targeted) that left the board dead.
            if (enemy is { IsPet: false } && (enemy.TargetsGroup || enemy.TargetedByGroup) && dead.Contains(enemy.Key) &&
                ByKey(board.Enemies, enemy.Key) == null)
                events.Add(new RvrVoiceEvent(RvrVoiceKind.Kill) { Subject = enemy });
        foreach (RvrCombatant member in pair.Members)
            if (member is { IsPet: false } && dead.Contains(member.Key) && ByKey(board.Members, member.Key) == null)
                events.Add(new RvrVoiceEvent(RvrVoiceKind.NeedRez) { Subject = member });
    }

    private static void Control(RvrFightBoard pair, RvrFightBoard board, ImmutableArray<RvrVoiceEvent>.Builder events)
    {
        foreach (RvrCombatant member in board.Members)
        {
            if (member == null || member.IsPet)
                continue;
            RvrCombatant before = ByKey(pair.Members, member.Key);
            if (before == null)
                continue;
            if (!before.IsControlled && member.IsControlled)
                events.Add(new RvrVoiceEvent(RvrVoiceKind.Controlled) { Subject = member, Control = member.Control });
            else if (before.IsControlled && !member.IsControlled)
                events.Add(new RvrVoiceEvent(RvrVoiceKind.Freed) { Subject = member, Control = before.Control });
        }
    }

    private static void Power(RvrFightBoard pair, RvrFightBoard board, ImmutableArray<RvrVoiceEvent>.Builder events)
    {
        // Out of power matters only with enemies in view.
        if (board.Enemies.IsEmpty)
            return;
        foreach (RvrCombatant member in board.Members)
        {
            if (member is not { IsPet: false, UsesPower: true } || member.PowerPercent >= OomPercent)
                continue;
            RvrCombatant before = ByKey(pair.Members, member.Key);
            if (before is { UsesPower: true } && before.PowerPercent >= OomPercent)
                events.Add(new RvrVoiceEvent(RvrVoiceKind.Oom) { Subject = member });
        }
    }

    /// <summary>The check spot of <paramref name="region"/> nearest <paramref name="at"/> within <see cref="PlaceRadius"/>, or null. Pure.</summary>
    public static RvrFrontierPoi PlaceNear(IReadOnlyList<RvrFrontierPoi> spots, ushort region, Vector3 at)
    {
        if (spots == null)
            return null;
        RvrFrontierPoi best = null;
        double bestDistance = (double)PlaceRadius * PlaceRadius;
        foreach (RvrFrontierPoi spot in spots)
        {
            if (spot == null || spot.Region != region)
                continue;
            double dx = spot.Position.X - at.X, dy = spot.Position.Y - at.Y;
            double distance = dx * dx + dy * dy;
            if (distance <= bestDistance)
            {
                best = spot;
                bestDistance = distance;
            }
        }
        return best;
    }

    /// <summary>The combatant of <paramref name="side"/> whose live object is <paramref name="living"/>, or null. Pure.</summary>
    public static RvrCombatant ByLiving(ImmutableArray<RvrCombatant> side, GameLiving living)
    {
        if (living != null)
            foreach (RvrCombatant combatant in side)
                if (combatant != null && ReferenceEquals(combatant.Living, living))
                    return combatant;
        return null;
    }

    /// <summary>The combatant of <paramref name="side"/> with <paramref name="key"/>, or null. Pure.</summary>
    public static RvrCombatant ByKey(ImmutableArray<RvrCombatant> side, long key)
    {
        foreach (RvrCombatant combatant in side)
            if (combatant != null && combatant.Key == key)
                return combatant;
        return null;
    }

    /// <summary>The enemy heads (pets not counted) of <paramref name="realm"/> and their centre. Pure.</summary>
    public static int Heads(ImmutableArray<RvrCombatant> enemies, eRealm realm, out Vector3 centre)
    {
        double x = 0, y = 0, z = 0;
        int count = 0;
        foreach (RvrCombatant enemy in enemies)
        {
            if (enemy == null || enemy.IsPet || enemy.Realm != realm)
                continue;
            x += enemy.X;
            y += enemy.Y;
            z += enemy.Z;
            count++;
        }
        centre = count == 0 ? default : new Vector3((float)(x / count), (float)(y / count), (float)(z / count));
        return count;
    }

    /// <summary>
    /// The keys of the combatants on <paramref name="previous"/> that are dead now, read from their live objects (a
    /// combatant without one is skipped). Reads the game; the rule above stays pure.
    /// </summary>
    public static IReadOnlySet<long> DeadOn(RvrFightBoard previous)
    {
        if (previous == null)
            return null;
        HashSet<long> dead = null;
        foreach (RvrCombatant combatant in previous.Members)
            if (combatant?.Living is { IsAlive: false })
                (dead ??= new HashSet<long>()).Add(combatant.Key);
        foreach (RvrCombatant combatant in previous.Enemies)
            if (combatant?.Living is { IsAlive: false })
                (dead ??= new HashSet<long>()).Add(combatant.Key);
        return dead;
    }

    /// <summary>What a log row says a combatant is: player, bot or pet (never a name; AGENTS.md "Protect player data").</summary>
    public static string KindOf(RvrCombatant combatant) =>
        combatant == null ? "none" : combatant.IsPet ? "pet" : combatant.IsPlayer ? "player" : "bot";

    /// <summary>A control state as one log token: None, Mezzed, Mezzed+Stunned. Pure.</summary>
    public static string ControlLabel(RvrControlState control) => control.ToString().Replace(", ", "+");

    /// <summary>
    /// The RVR_VOICE_EVENT row of one event of the group <paramref name="groupId"/>. No names: kinds, classes, realms, counts
    /// and places. <paramref name="channel"/>: group, bg (a battlegroup lead's, #604 step 4), chatgroup or faction.
    /// <paramref name="speakerId"/> above 0: the row of a call a bot said (#604 steps 2-4), with the count it said, so the
    /// transcript check (session_transcript.py --rvr-calls) can match the chat line to it. Pure.
    /// </summary>
    public static string Describe(long groupId, RvrFightBoard board, RvrVoiceEvent voice, int skipped, string channel = "group",
        long speakerId = 0, int saidCount = 0)
    {
        RvrCombatant subject = voice.Subject;
        long subjectId = subject?.Living is GameBot { DatabaseID: > 0 } bot && !subject.IsPlayer ? bot.DatabaseID : 0;
        return $"RVR_VOICE_EVENT group={groupId} realm={GlobalConstants.RealmToName(board.Realm)} region={board.RegionId} " +
               $"kind={voice.Kind} channel={channel} subject={KindOf(subject)} subjectId={subjectId} class={subject?.Class ?? eCharacterClass.Unknown} " +
               $"caller={KindOf(voice.Caller)} enemyRealm={(voice.Realm == eRealm.None ? "none" : GlobalConstants.RealmToName(voice.Realm))} " +
               $"count={voice.Count} control={ControlLabel(voice.Control)} place={voice.Place?.Id ?? "none"} stance={board.Plan?.Stance ?? RvrStance.Engage} " +
               $"skipped={skipped}" + (speakerId > 0 ? $" said=1 speakerId={speakerId} saidCount={saidCount}" : "");
    }

    /// <summary>
    /// How a call names a check spot (#604 step 2): the label's short name before any comma, in lower case ("MMG, Hadrian's
    /// Wall" is "mmg", "Bledmeer road" is "bledmeer road"); null for a monster's spot or a dungeon door, which are no
    /// place a call points at. Pure.
    /// </summary>
    public static string PlaceWord(RvrFrontierPoi spot)
    {
        if (spot == null || spot.Kind is not (RvrSpotKind.Camp or RvrSpotKind.Chokepoint or RvrSpotKind.Fringe) ||
            string.IsNullOrWhiteSpace(spot.Label))
            return null;
        string label = spot.Label;
        int comma = label.IndexOf(',');
        if (comma > 0)
            label = label[..comma];
        label = label.Trim().ToLowerInvariant();
        return label.Length == 0 ? null : label;
    }
}
