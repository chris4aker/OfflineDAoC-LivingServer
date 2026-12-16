using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace DOL.GS;

/// <summary>
/// #1072: what a class brings to an open-field fight, as a human can tell from the class at sight. A class may carry
/// several. Nothing decides anything from these yet (#1073 on).
/// </summary>
[Flags]
public enum RvrKitTag : ushort
{
    None = 0,
    /// <summary>A point-blank area bomber: the class's heaviest period build is its PBAoE build.</summary>
    Bomber = 1,
    /// <summary>A back-line nuker or bolter: a cloth caster who fights from range.</summary>
    Nuker = 2,
    Archer = 4,
    /// <summary>A main healer: Cleric, Healer, Druid.</summary>
    MainHealer = 8,
    /// <summary>A speed and crowd-control singer: Minstrel, Skald, Bard.</summary>
    Singer = 16,
    /// <summary>A shield (guard and slam) tank.</summary>
    ShieldTank = 32,
    /// <summary>Fights in melee (tanks included).</summary>
    Melee = 64,
    /// <summary>Can come out of stealth: the assassins and the archers.</summary>
    Stealther = 128,
    /// <summary>Fights through a pet or turrets.</summary>
    PetClass = 256,
    /// <summary>A hybrid healer or buffer that is not a main healer: Friar, Shaman, Warden. No rule counts it.</summary>
    Support = 512,
}

/// <summary>
/// #1072: the kit tags of each class the bots play (classic and Shrouded Isles, all three realms). Pure. Checked against
/// the server's own data, and pinned to it in UT_RvrEnemyBuild:
/// <list type="bullet">
/// <item>Bomber: the class's heaviest build in era-builds-165.json has the role "pbae" (Enchanter 0.65, Spiritmaster and
/// Mentalist 0.45, Eldritch 0.40). The Wizard, Theurgist, Runemaster and Bonedancer carry a cast-time point-blank spell too
/// (BotBrain.BestPointBlankSpell) but period groups rarely bombed with them (the Ice Wizard build is 0.15, "rarely seen" in
/// RvR through 2003: #603), so they are bombers only once seen bombing (<see cref="RvrBuildSeen.PbaoeCasters"/>).</item>
/// <item>Nuker: a cloth caster (<see cref="RvrRole.Caster"/>), unless it is a bomber whose ranged damage builds weigh
/// under a third (the Enchanter).</item>
/// <item>Archer: BotRangedCombat.IsDedicatedArcher. MainHealer: <see cref="RvrRole.Healer"/>. Singer:
/// BotBrain.IsClassicSongClass. Stealther: RvrStealthOpener.IsCampingStealther. PetClass:
/// AutonomousRvrPetCap.IsPetClass.</item>
/// <item>ShieldTank: a tank (<see cref="RvrRole.Tank"/>) with Shields 42 (slam) in half its era builds or more by
/// weight. Melee: the tanks, the melee damage classes, the Friar and the Skald.</item>
/// </list>
/// The Minstrel is a Singer only, though many could stealth: a visible Minstrel in a group is its speed class. Bots never
/// play class 63, so it has no row; a head whose class has no row (a base class, a later class, a player's class 63) is
/// tagged from its <see cref="RvrRole"/> (<see cref="OfRole"/>), so it is still counted.
/// </summary>
public static class RvrClassKit
{
    private const RvrKitTag Shield = RvrKitTag.ShieldTank | RvrKitTag.Melee;
    private const RvrKitTag Bow = RvrKitTag.Archer | RvrKitTag.Stealther;
    private const RvrKitTag PetNuker = RvrKitTag.Nuker | RvrKitTag.PetClass;

    public static ImmutableDictionary<eCharacterClass, RvrKitTag> Table { get; } = new Dictionary<eCharacterClass, RvrKitTag>
    {
        // Albion
        [eCharacterClass.Armsman] = Shield,
        [eCharacterClass.Paladin] = Shield,
        [eCharacterClass.Reaver] = Shield,
        [eCharacterClass.Mercenary] = RvrKitTag.Melee,
        [eCharacterClass.Cleric] = RvrKitTag.MainHealer,
        [eCharacterClass.Friar] = RvrKitTag.Support | RvrKitTag.Melee,
        [eCharacterClass.Minstrel] = RvrKitTag.Singer,
        [eCharacterClass.Infiltrator] = RvrKitTag.Stealther,
        [eCharacterClass.Scout] = Bow,
        [eCharacterClass.Wizard] = RvrKitTag.Nuker,
        [eCharacterClass.Sorcerer] = RvrKitTag.Nuker,
        [eCharacterClass.Theurgist] = PetNuker,
        [eCharacterClass.Cabalist] = PetNuker,
        [eCharacterClass.Necromancer] = PetNuker,
        // Midgard
        [eCharacterClass.Warrior] = Shield,
        [eCharacterClass.Thane] = Shield,
        [eCharacterClass.Berserker] = RvrKitTag.Melee,
        [eCharacterClass.Savage] = RvrKitTag.Melee,
        [eCharacterClass.Skald] = RvrKitTag.Singer | RvrKitTag.Melee,
        [eCharacterClass.Healer] = RvrKitTag.MainHealer,
        [eCharacterClass.Shaman] = RvrKitTag.Support,
        [eCharacterClass.Shadowblade] = RvrKitTag.Stealther,
        [eCharacterClass.Hunter] = Bow,
        [eCharacterClass.Runemaster] = RvrKitTag.Nuker,
        [eCharacterClass.Spiritmaster] = RvrKitTag.Bomber | PetNuker,
        [eCharacterClass.Bonedancer] = PetNuker,
        // Hibernia
        [eCharacterClass.Hero] = Shield,
        [eCharacterClass.Champion] = RvrKitTag.Melee,
        [eCharacterClass.Blademaster] = RvrKitTag.Melee,
        [eCharacterClass.Valewalker] = RvrKitTag.Melee,
        [eCharacterClass.Druid] = RvrKitTag.MainHealer,
        [eCharacterClass.Bard] = RvrKitTag.Singer,
        [eCharacterClass.Warden] = RvrKitTag.Support,
        [eCharacterClass.Nightshade] = RvrKitTag.Stealther,
        [eCharacterClass.Ranger] = Bow,
        [eCharacterClass.Eldritch] = RvrKitTag.Bomber | RvrKitTag.Nuker,
        [eCharacterClass.Mentalist] = RvrKitTag.Bomber | RvrKitTag.Nuker,
        [eCharacterClass.Enchanter] = RvrKitTag.Bomber | RvrKitTag.PetClass,
        [eCharacterClass.Animist] = PetNuker,
    }.ToImmutableDictionary();

    /// <summary>The class's tags; None for a class without a row.</summary>
    public static RvrKitTag For(eCharacterClass characterClass) =>
        Table.TryGetValue(characterClass, out RvrKitTag tags) ? tags : RvrKitTag.None;

    /// <summary>The tags of a head whose class has no row, from its board role.</summary>
    public static RvrKitTag OfRole(RvrRole role) => role switch
    {
        RvrRole.Tank or RvrRole.Melee => RvrKitTag.Melee,
        RvrRole.Stealther => RvrKitTag.Stealther,
        RvrRole.Archer => Bow,
        RvrRole.Caster => RvrKitTag.Nuker,
        RvrRole.Healer => RvrKitTag.MainHealer,
        RvrRole.Support => RvrKitTag.Support,
        _ => RvrKitTag.None,
    };

    /// <summary>The tags of one combatant on a board: its class's, else its role's; None for a pet.</summary>
    public static RvrKitTag Of(RvrCombatant combatant) =>
        combatant == null || combatant.IsPet ? RvrKitTag.None :
        Table.TryGetValue(combatant.Class, out RvrKitTag tags) ? tags : OfRole(combatant.Role);
}

/// <summary>#1072: what kind of group a side is. The owner may add more (HealerStack, PetHeavy: #1071).</summary>
public enum RvrGroupBuild : byte
{
    /// <summary>No head seen.</summary>
    Unknown,
    /// <summary>Everything no other rule matches: the period skeleton, hybrids and pick-up groups.</summary>
    Balanced,
    TankTrain,
    BombGroup,
    RangedCasters,
    StealthGroup,
    Zerg,
}

/// <summary>#1072: how sure a read is.</summary>
public enum RvrBuildConfidence : byte
{
    Low,
    Medium,
    High,
}

/// <summary>#1072: what an enemy was seen casting when a board was built.</summary>
public enum RvrCastSeen : byte
{
    None,
    /// <summary>A point-blank area damage spell with a cast time.</summary>
    Pbaoe,
    /// <summary>A bolt at a member from beyond <see cref="RvrEnemyBuild.LongBoltRange"/>.</summary>
    LongBolt,
}

/// <summary>#1072: one kind of thing a group saw an enemy do or be.</summary>
public enum RvrBuildSign : byte
{
    /// <summary>A stealth-class enemy was on the board.</summary>
    Stealther,
    /// <summary>A stealth-class enemy was swinging or shooting at a member.</summary>
    StealthStrike,
    PbaoeCast,
    LongBolt,
    /// <summary>#1230: an assassin (a stealther that is not an archer: Infiltrator, Shadowblade, Nightshade) was swinging at a member. The overlay's strike trigger reads this one; <see cref="StealthStrike"/> (every stealth-class head, archers too) still feeds the striking-stealther bonuses.</summary>
    AssassinStrike,
}

/// <summary>
/// #1072: what a group saw lately that bears on the enemy's build (the keys are <see cref="RvrCombatant.Key"/>), and how
/// many heads the group itself has. Only enemies that were on the group's board get in (<see cref="RvrBuildSightings"/>),
/// so a stealthed enemy nobody noticed is never here.
/// </summary>
public sealed record RvrBuildSeen
{
    /// <summary>The reading side's own heads, for the zerg ratio; 0: unknown (the ratio rule is off).</summary>
    public int OurHeads { get; init; }
    /// <summary>Stealth-class enemies seen within the window, whether still on the board or not.</summary>
    public ImmutableHashSet<long> Stealthers { get; init; } = ImmutableHashSet<long>.Empty;
    /// <summary>Stealth-class enemies seen striking a member within the window.</summary>
    public ImmutableHashSet<long> StealthStrikes { get; init; } = ImmutableHashSet<long>.Empty;
    /// <summary>#1230: assassins (not archers) seen striking a member within the window; a subset of <see cref="StealthStrikes"/>.</summary>
    public ImmutableHashSet<long> AssassinStrikes { get; init; } = ImmutableHashSet<long>.Empty;
    /// <summary>
    /// #1239 (owner, 2026-12-16): stealth-class enemies that left the board in view, not stealthed (a visible runner, an archer
    /// out of range included), or that were not stealthed at the first look off the board. They are in <see cref="Stealthers"/>
    /// but are not remembered (<see cref="RvrEnemyBuild.Count"/>). Empty: every off-board stealther counts as before.
    /// </summary>
    public ImmutableHashSet<long> Ran { get; init; } = ImmutableHashSet<long>.Empty;
    /// <summary>Enemies seen casting a point-blank area damage spell within the window.</summary>
    public ImmutableHashSet<long> PbaoeCasters { get; init; } = ImmutableHashSet<long>.Empty;
    /// <summary>Enemies seen casting a bolt at a member from beyond <see cref="RvrEnemyBuild.LongBoltRange"/> within the window.</summary>
    public ImmutableHashSet<long> LongBolters { get; init; } = ImmutableHashSet<long>.Empty;

    public static RvrBuildSeen None { get; } = new();
}

/// <summary>
/// #1072: one bot group's memory of what it saw, kept between boards for <see cref="RvrEnemyBuild.SeenMilliseconds"/>.
/// Immutable and pure: <see cref="Note"/> makes the next memory from a board's enemies, <see cref="Recent"/> hands the
/// classifier what is still fresh. It is fed from <see cref="RvrFightBoard.Enemies"/> only, which lists visible enemies.
/// #1230: a stealth-class enemy known to be dead is not remembered and not a striker (<see cref="Lives"/>: the memory keeps
/// the live object of each stealth-class enemy it noted, and <see cref="Recent"/> leaves out the dead, as
/// <see cref="RvrFightVoice.DeadOn"/> finds them). The other signs are keys only.
/// </summary>
public sealed record RvrBuildSightings
{
    public ImmutableDictionary<(long Key, RvrBuildSign Sign), (eRealm Realm, long At)> Seen { get; init; } =
        ImmutableDictionary<(long Key, RvrBuildSign Sign), (eRealm Realm, long At)>.Empty;

    /// <summary>
    /// #1230: a WEAK handle on the live object of each stealth-class enemy with a fresh <see cref="RvrBuildSign.Stealther"/>
    /// entry (kept while that entry is). Weak so a logged-out bot is never kept alive by a group's memory (#865); a collected
    /// object counts as gone. Only so <see cref="Note"/> and <see cref="Recent"/> can tell a dead enemy from one that merely
    /// left the board; a head noted without a live object (tests) counts as alive.
    /// </summary>
    public ImmutableDictionary<long, WeakReference<GameLiving>> Lives { get; init; } = ImmutableDictionary<long, WeakReference<GameLiving>>.Empty;

    /// <summary>
    /// #1230: stealth-class enemies seen dead (off the board and not alive when a board was noted). A sticky mark: it stays
    /// while the enemy's sightings are fresh and is cleared only when the enemy is listed on a board again, so a stealther that
    /// is killed and then revives or releases elsewhere does not count again until it is seen.
    /// </summary>
    public ImmutableHashSet<long> Dead { get; init; } = ImmutableHashSet<long>.Empty;

    /// <summary>
    /// #1239 (owner, 2026-12-16): stealth-class enemies that were STEALTHED when they left the board (read from the weak handle at
    /// the first <see cref="Note"/> that found them off it). Only these are remembered. A mark per key: it follows the entry's
    /// window and is cleared when the enemy is listed on a board again, as <see cref="Dead"/> is.
    /// </summary>
    public ImmutableHashSet<long> Hidden { get; init; } = ImmutableHashSet<long>.Empty;

    /// <summary>
    /// #1239: stealth-class enemies that were NOT stealthed at the first look off the board (visible and out of range, collected
    /// or not). They are not remembered, and a later stealth, still off the board, does not change that (it was not seen
    /// stealthing). Same life as <see cref="Hidden"/>. A key is in at most one of the two; one in neither was not yet looked at,
    /// or was noted without a live object (tests): it counts as remembered, as before.
    /// </summary>
    public ImmutableHashSet<long> Ran { get; init; } = ImmutableHashSet<long>.Empty;

    public static RvrBuildSightings Empty { get; } = new();

    public bool IsEmpty => Seen.IsEmpty;

    /// <summary>
    /// The memory after a board built at <paramref name="now"/>: every stealth-class head on it is noted, one swinging or
    /// shooting at a member is a strike, and <paramref name="castOf"/> (null: nothing) says what each head was seen casting.
    /// Entries older than the window are dropped. Pets are skipped. Pure when <paramref name="castOf"/> is.
    /// </summary>
    public RvrBuildSightings Note(IEnumerable<RvrCombatant> enemies, long now, Func<RvrCombatant, RvrCastSeen> castOf = null)
    {
        ImmutableDictionary<(long Key, RvrBuildSign Sign), (eRealm Realm, long At)>.Builder next = null;
        ImmutableDictionary<long, WeakReference<GameLiving>>.Builder lives = null;
        ImmutableHashSet<long>.Builder dead = null, hidden = null, ran = null;
        foreach (var pair in Seen)
            if (pair.Value.At <= now && now - pair.Value.At > RvrEnemyBuild.SeenMilliseconds)   // expired (a later sighting than this board's is kept: #1230)
            {
                (next ??= Seen.ToBuilder()).Remove(pair.Key);
                if (pair.Key.Sign == RvrBuildSign.Stealther)
                {
                    if (Lives.ContainsKey(pair.Key.Key))
                        (lives ??= Lives.ToBuilder()).Remove(pair.Key.Key);
                    if (Dead.Contains(pair.Key.Key))
                        (dead ??= Dead.ToBuilder()).Remove(pair.Key.Key);
                    if (Hidden.Contains(pair.Key.Key))
                        (hidden ??= Hidden.ToBuilder()).Remove(pair.Key.Key);
                    if (Ran.Contains(pair.Key.Key))
                        (ran ??= Ran.ToBuilder()).Remove(pair.Key.Key);
                }
            }
        // #1230: a stealther noted before, not on this board and not alive now is dead: mark it (sticky). Death is seen here,
        // while the object still says so; a stealther that is simply out of view stays alive and is not marked.
        if (!Lives.IsEmpty)
        {
            HashSet<long> onBoard = null;
            if (enemies != null)
                foreach (RvrCombatant enemy in enemies)
                    if (enemy != null)
                        (onBoard ??= new HashSet<long>()).Add(enemy.Key);
            foreach (var pair in Lives)
                if (!Dead.Contains(pair.Key) && (onBoard == null || !onBoard.Contains(pair.Key)) &&
                    Seen.TryGetValue((pair.Key, RvrBuildSign.Stealther), out var last) && !(last.At <= now && now - last.At > RvrEnemyBuild.SeenMilliseconds) && IsGone(pair.Value))
                {
                    (dead ??= Dead.ToBuilder()).Add(pair.Key);
                    // #1232: a killed stealther's old strike goes with it (both sets), so that it does not come back when the
                    // stealther is revived and listed again without striking.
                    if (Seen.ContainsKey((pair.Key, RvrBuildSign.StealthStrike)))
                        (next ??= Seen.ToBuilder()).Remove((pair.Key, RvrBuildSign.StealthStrike));
                    if (Seen.ContainsKey((pair.Key, RvrBuildSign.AssassinStrike)))
                        (next ??= Seen.ToBuilder()).Remove((pair.Key, RvrBuildSign.AssassinStrike));
                }
                // #1239 (owner, 2026-12-16): the FIRST look at a stealther that is off the board, alive and not yet looked at, says
                // whether it was stealthed when it left: stealthed now is a hidden mark (it counts for the rest of its window), not
                // stealthed is a ran mark (it never does, whatever it does off the board later). Not on a release sweep
                // (enemies == null: that only forgets), and never for a dead one (the dead mark above comes first).
                else if (enemies != null && !Hidden.Contains(pair.Key) && !Ran.Contains(pair.Key) &&
                         (onBoard == null || !onBoard.Contains(pair.Key)) &&
                         Seen.TryGetValue((pair.Key, RvrBuildSign.Stealther), out var fresh) && !(fresh.At <= now && now - fresh.At > RvrEnemyBuild.SeenMilliseconds) &&
                         !(dead != null ? dead.Contains(pair.Key) : Dead.Contains(pair.Key)) && (hidden == null || !hidden.Contains(pair.Key)) && (ran == null || !ran.Contains(pair.Key)))
                {
                    if (pair.Value.TryGetTarget(out GameLiving living) && living.IsStealthed)
                        (hidden ??= Hidden.ToBuilder()).Add(pair.Key);
                    else
                        (ran ??= Ran.ToBuilder()).Add(pair.Key);
                }
        }
        if (enemies != null)
            foreach (RvrCombatant enemy in enemies)
            {
                if (enemy == null || enemy.IsPet)
                    continue;
                if ((RvrClassKit.Of(enemy) & RvrKitTag.Stealther) != 0)
                {
                    Put(next ??= Seen.ToBuilder(), enemy.Key, RvrBuildSign.Stealther, enemy.Realm, now);
                    if (enemy.Living != null)
                        (lives ??= Lives.ToBuilder())[enemy.Key] = new WeakReference<GameLiving>(enemy.Living);
                    // Listed on a board: it is alive, whatever was marked before.
                    if (dead != null ? dead.Contains(enemy.Key) : Dead.Contains(enemy.Key))
                        (dead ??= Dead.ToBuilder()).Remove(enemy.Key);
                    // #1239: and it is looked at again the next time it leaves (the hidden and ran marks go as the dead mark does).
                    if (hidden != null ? hidden.Contains(enemy.Key) : Hidden.Contains(enemy.Key))
                        (hidden ??= Hidden.ToBuilder()).Remove(enemy.Key);
                    if (ran != null ? ran.Contains(enemy.Key) : Ran.Contains(enemy.Key))
                        (ran ??= Ran.ToBuilder()).Remove(enemy.Key);
                    if (enemy.Attacking && enemy.TargetsGroup)
                    {
                        Put(next, enemy.Key, RvrBuildSign.StealthStrike, enemy.Realm, now);
                        // #1230: only an assassin's strike is the overlay's trigger (an archer's shot is not).
                        if ((RvrClassKit.Of(enemy) & (RvrKitTag.Stealther | RvrKitTag.Archer)) == RvrKitTag.Stealther)
                            Put(next, enemy.Key, RvrBuildSign.AssassinStrike, enemy.Realm, now);
                    }
                }
                RvrBuildSign? cast = castOf?.Invoke(enemy) switch
                {
                    RvrCastSeen.Pbaoe => RvrBuildSign.PbaoeCast,
                    RvrCastSeen.LongBolt => RvrBuildSign.LongBolt,
                    _ => null,
                };
                if (cast is { } sign)
                    Put(next ??= Seen.ToBuilder(), enemy.Key, sign, enemy.Realm, now);
            }
        return next == null && lives == null && dead == null && hidden == null && ran == null ? this
            : this with
            {
                Seen = next?.ToImmutable() ?? Seen, Lives = lives?.ToImmutable() ?? Lives, Dead = dead?.ToImmutable() ?? Dead,
                Hidden = hidden?.ToImmutable() ?? Hidden, Ran = ran?.ToImmutable() ?? Ran,
            };
    }

    /// <summary>
    /// A sighting at <paramref name="now"/>, unless the memory already holds a later one (#1230: a member that holds an older
    /// board and records it after a newer one must not turn a sighting back).
    /// </summary>
    private static void Put(ImmutableDictionary<(long Key, RvrBuildSign Sign), (eRealm Realm, long At)>.Builder builder, long key,
        RvrBuildSign sign, eRealm realm, long now) =>
        builder[(key, sign)] = builder.TryGetValue((key, sign), out var old) && old.At > now ? old : (realm, now);

    /// <summary>#1230: a handle whose object was collected, or is not alive (<see cref="GameLiving.IsAlive"/> false). Reads the game.</summary>
    private static bool IsGone(WeakReference<GameLiving> handle) => !handle.TryGetTarget(out GameLiving living) || !living.IsAlive;

    /// <summary>#1230: the enemy with this key was marked dead, or was noted with a live object that is gone or not alive now.</summary>
    private bool IsDead(long key) => Dead.Contains(key) || Lives.TryGetValue(key, out WeakReference<GameLiving> handle) && IsGone(handle);

    /// <summary>
    /// What is still fresh at <paramref name="now"/> about enemies of <paramref name="realm"/> (every realm for
    /// <see cref="eRealm.None"/>), with the reading side's own heads, without the stealthers known dead (#1230). Pure but for
    /// the live objects' <see cref="GameLiving.IsAlive"/>.
    /// </summary>
    public RvrBuildSeen Recent(long now, int ourHeads, eRealm realm = eRealm.None)
    {
        if (Seen.IsEmpty)
            return ourHeads == 0 ? RvrBuildSeen.None : new RvrBuildSeen { OurHeads = ourHeads };
        var sets = new ImmutableHashSet<long>.Builder[5];
        foreach (var pair in Seen)
        {
            if (!RvrEnemyBuild.IsFresh(now, pair.Value.At) || realm != eRealm.None && pair.Value.Realm != realm)
                continue;
            int index = (int)pair.Key.Sign;
            if (index < 0 || index >= sets.Length)
                continue;
            // #1230: a dead stealther is neither remembered nor a striker. (Lives is empty unless stealth-class enemies were noted.)
            if (pair.Key.Sign is RvrBuildSign.Stealther or RvrBuildSign.StealthStrike or RvrBuildSign.AssassinStrike &&
                (!Dead.IsEmpty || !Lives.IsEmpty) && IsDead(pair.Key.Key))
                continue;
            (sets[index] ??= ImmutableHashSet.CreateBuilder<long>()).Add(pair.Key.Key);
        }
        return new RvrBuildSeen
        {
            OurHeads = ourHeads,
            Ran = Ran,
            Stealthers = sets[(int)RvrBuildSign.Stealther]?.ToImmutable() ?? ImmutableHashSet<long>.Empty,
            StealthStrikes = sets[(int)RvrBuildSign.StealthStrike]?.ToImmutable() ?? ImmutableHashSet<long>.Empty,
            AssassinStrikes = sets[(int)RvrBuildSign.AssassinStrike]?.ToImmutable() ?? ImmutableHashSet<long>.Empty,
            PbaoeCasters = sets[(int)RvrBuildSign.PbaoeCast]?.ToImmutable() ?? ImmutableHashSet<long>.Empty,
            LongBolters = sets[(int)RvrBuildSign.LongBolt]?.ToImmutable() ?? ImmutableHashSet<long>.Empty,
        };
    }
}

/// <summary>#1072: one side counted by kit tag. Heads are players and bots on the board; pets are never heads.</summary>
public readonly record struct RvrBuildCounts
{
    public int Heads { get; init; }
    public int Pets { get; init; }
    public int Healers { get; init; }
    public int ShieldTanks { get; init; }
    /// <summary>Tank and melee heads (<see cref="RvrKitTag.Melee"/>; assassins are counted as stealthers, not here).</summary>
    public int Melee { get; init; }
    /// <summary>Heads tagged <see cref="RvrKitTag.Bomber"/> or seen casting a point-blank spell.</summary>
    public int Bombers { get; init; }
    /// <summary>Heads who fight from range: <see cref="RvrKitTag.Nuker"/> or <see cref="RvrKitTag.Archer"/>.</summary>
    public int Ranged { get; init; }
    public int Archers { get; init; }
    /// <summary>Stealth-class heads on the board plus <see cref="Remembered"/>.</summary>
    public int Stealthers { get; init; }
    /// <summary>Stealth-class enemies seen within the window that are no longer on the board, not known dead (#1230) and stealthed when they left it (#1239, owner 2026-12-16; <see cref="RvrBuildSightings.Hidden"/>).</summary>
    public int Remembered { get; init; }
    public int Singers { get; init; }
    public int Support { get; init; }
    public int PetClasses { get; init; }
    /// <summary>Heads on the board seen casting a point-blank spell within the window.</summary>
    public int SeenBombing { get; init; }
    /// <summary>Stealth-class enemies seen striking a member within the window.</summary>
    public int SeenStrikes { get; init; }
    /// <summary>#1230: assassins (stealthers that are not archers) seen striking a member within the window and not known dead: what the overlay's strike trigger reads.</summary>
    public int SeenAssassinStrikes { get; init; }
    /// <summary>Heads on the board seen casting a long bolt at a member within the window.</summary>
    public int SeenBolts { get; init; }
    /// <summary>The reading side's own heads; 0: unknown.</summary>
    public int OurHeads { get; init; }

    /// <summary>The heads on the board and the remembered stealthers.</summary>
    public int SeenHeads => Heads + Remembered;
}

/// <summary>
/// #1072: one read of a side's build. <paramref name="Matches"/> lists every rule that matched, in precedence order (empty
/// for Balanced and Unknown); <paramref name="Build"/> is the first of them.
/// </summary>
public readonly record struct RvrBuildRead(RvrGroupBuild Build, RvrBuildConfidence Confidence, string Reason,
    RvrBuildCounts Counts, ImmutableArray<RvrGroupBuild> Matches)
{
    /// <summary>For the log: the other rules that matched, "BombGroup+TankTrain", or "-".</summary>
    public string Also
    {
        get
        {
            if (Matches.IsDefault || Matches.Length <= 1)
                return "-";
            var names = new List<string>(Matches.Length - 1);
            for (int i = 1; i < Matches.Length; i++)
                names.Add(Matches[i].ToString());
            return string.Join("+", names);
        }
    }
}

/// <summary>
/// #1072: what a group last logged about the enemy's build, so RVR_ENEMY_BUILD is written on a change only. #1230: with the
/// stealthers and remembered stealthers it counted, so stealthers coming and going under an unchanged read are logged too.
/// </summary>
public readonly record struct RvrBuildLedger(RvrGroupBuild Build, RvrBuildConfidence Confidence, long LoggedAt, int Unlogged,
    int Stealthers = 0, int Remembered = 0)
{
    public static RvrBuildLedger Empty { get; } = new(RvrGroupBuild.Unknown, RvrBuildConfidence.Low, long.MinValue / 2, 0);
}

/// <summary>#1072: the ledger after one read, whether the read is logged, the build logged before and the changes skipped since.</summary>
public readonly record struct RvrBuildStep(RvrBuildLedger Next, bool Log, RvrGroupBuild Was, int Unlogged);

/// <summary>
/// #1072 (part of #1071): reads what kind of group a side is, the way a player sizes up an inc. Pure, and it changes no
/// behaviour: the result is logged (RVR_ENEMY_BUILD, RvrEngagementRuntime) and nothing decides from it yet (#1073 on).
///
/// Period (docs/rvr-audit-1.2.3/reference.md 2.1, 2.2, 3.7; docs/research/rvr-field-1.2/ERA-RESEARCH.md section 1): the
/// tank group (Hibernia's 2 Bards, 2 Druids, 2 Blademasters, 2 Heroes; Midgard's "2-3 healers, a shammy and for the rest
/// tanks"), the caster group (3-4 Enchanters behind a slam tank), stealth groups of 3-8, the zerg, and the skeleton
/// everyone else ran. The period names the builds; it gives no numbers for telling them apart. EVERY THRESHOLD BELOW IS A
/// DESIGN VALUE, as proposed on #1072; the owner answered the open questions on #1072 on 2026-12-09 (the precedence and the
/// zerg ratio's floor changed: #1188; the rest stood as proposed).
/// </summary>
public static class RvrEnemyBuild
{
    // ---- thresholds (design values; #1072's proposed lines, answered by the owner on 2026-12-09) ------------------------------------------------------------
    /// <summary>A zerg is more than this many heads (a full group is eight) ...</summary>
    public const int ZergHeads = 8;
    /// <summary>... or this many percent of the reading side's own heads, or more (1.5x).</summary>
    public const int ZergRatioPercent = 150;
    /// <summary>The ratio counts only when the reading side sees at least this many enemy heads (owner, 2026-12-09, #1072 answer 4B: #1188).</summary>
    public const int ZergRatioMinHeads = 5;
    /// <summary>A stealth group is this many stealthers seen within <see cref="SeenMilliseconds"/> ...</summary>
    public const int StealthGroupStealthers = 3;
    /// <summary>... or this share of the seen heads, in percent.</summary>
    public const int StealthGroupPercent = 60;
    /// <summary>A bomb group has this many bombers (the line of owner answer 53A for our own bombers).</summary>
    public const int BombGroupBombers = RvrBombPlan.MinimumBombers;
    /// <summary>A tank train has at least this many heads ...</summary>
    public const int TankTrainHeads = 4;
    /// <summary>
    /// ... this share of tank and melee among the heads that are not main healers, in percent (of all heads the period's
    /// own tank group, 2 Bards, 2 Druids, 2 Blademasters and 2 Heroes, is only 4 of 8) ...
    /// </summary>
    public const int TankTrainMeleePercent = 60;
    /// <summary>... and at least this many main healers.</summary>
    public const int TankTrainHealers = 1;
    /// <summary>A ranged caster group has this share of nukers and archers among its heads, in percent ...</summary>
    public const int RangedCastersPercent = 50;
    /// <summary>... and at most this many tank and melee heads ("at most one tank").</summary>
    public const int RangedCastersMaxMelee = 1;
    /// <summary>How long a sighting counts ("seen or struck by within 30 s").</summary>
    public const long SeenMilliseconds = 30_000;
    /// <summary>A bolt from beyond this is a back-line caster's (nuke range; a bolt reaches 1,875: reference.md 3.2).</summary>
    public const int LongBoltRange = 1_500;
    /// <summary>With fewer heads seen than this, a read is Low ("three of eight seen") ...</summary>
    public const int MediumConfidenceHeads = 4;
    /// <summary>... and with a full group or more in view it is High.</summary>
    public const int HighConfidenceHeads = 8;
    /// <summary>RVR_ENEMY_BUILD at most this often per group (the rest are counted in the next row).</summary>
    public const long LogGapMilliseconds = 2_000;

    /// <summary>
    /// Which build a side is when two rules match, first wins (Balanced is what is left). The order is the owner's decision
    /// of 2026-12-09 (#1072 answer 2B, #1188): a zerg is a zerg whatever it is made of (#1071: it stays on the odds rules),
    /// then the bomb, then the tank train, then stealth, then the casters.
    /// </summary>
    public static ImmutableArray<RvrGroupBuild> Precedence { get; } =
    [
        RvrGroupBuild.Zerg, RvrGroupBuild.BombGroup, RvrGroupBuild.TankTrain, RvrGroupBuild.StealthGroup,
        RvrGroupBuild.RangedCasters,
    ];

    /// <summary>A sighting at <paramref name="at"/> still counts at <paramref name="now"/>. Pure.</summary>
    public static bool IsFresh(long now, long at) => at <= now && now - at <= SeenMilliseconds;

    /// <summary>
    /// What a cast seen on an enemy tells: a point-blank area damage spell with a cast time is a bomb; a bolt at a member
    /// from beyond <see cref="LongBoltRange"/> is a long bolt. Pure.
    /// </summary>
    public static RvrCastSeen CastSeen(bool pointBlankDamage, bool bolt, bool atMember, double distance) =>
        pointBlankDamage ? RvrCastSeen.Pbaoe :
        bolt && atMember && distance > LongBoltRange ? RvrCastSeen.LongBolt : RvrCastSeen.None;

    /// <summary>Counts one side by kit tag, with what the reading group saw. Pure.</summary>
    public static RvrBuildCounts Count(IEnumerable<RvrCombatant> side, RvrBuildSeen seen = null)
    {
        seen ??= RvrBuildSeen.None;
        int heads = 0, pets = 0, healers = 0, shields = 0, melee = 0, bombers = 0, ranged = 0, archers = 0, stealthers = 0;
        int singers = 0, support = 0, petClasses = 0, bombing = 0, bolts = 0;
        HashSet<long> onBoard = seen.Stealthers.IsEmpty ? null : new HashSet<long>();
        if (side != null)
            foreach (RvrCombatant combatant in side)
            {
                if (combatant == null)
                    continue;
                if (combatant.IsPet)
                {
                    pets++;
                    continue;
                }
                heads++;
                onBoard?.Add(combatant.Key);
                RvrKitTag tags = RvrClassKit.Of(combatant);
                bool seenBombing = seen.PbaoeCasters.Contains(combatant.Key);
                if (seenBombing)
                    bombing++;
                if (seenBombing || (tags & RvrKitTag.Bomber) != 0)
                    bombers++;
                if (seen.LongBolters.Contains(combatant.Key))
                    bolts++;
                if ((tags & RvrKitTag.MainHealer) != 0)
                    healers++;
                if ((tags & RvrKitTag.ShieldTank) != 0)
                    shields++;
                if ((tags & RvrKitTag.Melee) != 0)
                    melee++;
                if ((tags & (RvrKitTag.Nuker | RvrKitTag.Archer)) != 0)
                    ranged++;
                if ((tags & RvrKitTag.Archer) != 0)
                    archers++;
                if ((tags & RvrKitTag.Stealther) != 0)
                    stealthers++;
                if ((tags & RvrKitTag.Singer) != 0)
                    singers++;
                if ((tags & RvrKitTag.Support) != 0)
                    support++;
                if ((tags & RvrKitTag.PetClass) != 0)
                    petClasses++;
            }
        int remembered = 0;
        if (onBoard != null)
            foreach (long key in seen.Stealthers)
                if (!onBoard.Contains(key) && !seen.Ran.Contains(key))   // #1239: one that left in view is not remembered
                    remembered++;
        return new RvrBuildCounts
        {
            Heads = heads,
            Pets = pets,
            Healers = healers,
            ShieldTanks = shields,
            Melee = melee,
            Bombers = bombers,
            Ranged = ranged,
            Archers = archers,
            Stealthers = stealthers + remembered,
            Remembered = remembered,
            Singers = singers,
            Support = support,
            PetClasses = petClasses,
            SeenBombing = bombing,
            SeenStrikes = seen.StealthStrikes.Count,
            SeenAssassinStrikes = seen.AssassinStrikes.Count,
            SeenBolts = bolts,
            OurHeads = Math.Max(0, seen.OurHeads),
        };
    }

    /// <summary>
    /// Reads a side's build from its combatants (a board's <see cref="RvrFightBoard.Enemies"/>, or its
    /// <see cref="RvrFightBoard.Members"/> for the group's own build) and what the reading group saw. Pure.
    /// </summary>
    public static RvrBuildRead Read(IEnumerable<RvrCombatant> side, RvrBuildSeen seen = null) => Read(Count(side, seen));

    /// <summary>The read of a counted side. Pure.</summary>
    public static RvrBuildRead Read(in RvrBuildCounts counts)
    {
        if (counts.SeenHeads <= 0)
            return new RvrBuildRead(RvrGroupBuild.Unknown, RvrBuildConfidence.Low, "nothing seen", counts,
                ImmutableArray<RvrGroupBuild>.Empty);
        ImmutableArray<RvrGroupBuild>.Builder matches = null;
        string reason = null;
        foreach (RvrGroupBuild build in Precedence)
        {
            string why = Why(build, counts);
            if (why == null)
                continue;
            (matches ??= ImmutableArray.CreateBuilder<RvrGroupBuild>()).Add(build);
            reason ??= why;
        }
        RvrGroupBuild read = matches == null ? RvrGroupBuild.Balanced : matches[0];
        return new RvrBuildRead(read, ConfidenceOf(read, counts), reason ?? "no rule matched", counts,
            matches == null ? ImmutableArray<RvrGroupBuild>.Empty : matches.ToImmutable());
    }

    /// <summary>Why a counted side matches <paramref name="build"/>'s rule, or null when it does not. Pure.</summary>
    public static string Why(RvrGroupBuild build, in RvrBuildCounts c)
    {
        switch (build)
        {
            case RvrGroupBuild.Zerg:
                if (c.Heads > ZergHeads)
                    return $"heads {c.Heads} over {ZergHeads}";
                if (c.OurHeads > 0 && c.Heads >= ZergRatioMinHeads && c.Heads * 100 >= ZergRatioPercent * c.OurHeads)
                    return $"heads {c.Heads} to our {c.OurHeads}";
                return null;
            case RvrGroupBuild.StealthGroup:
                if (c.Stealthers >= StealthGroupStealthers)
                    return $"stealthers {c.Stealthers}";
                if (c.Stealthers > 0 && c.Stealthers * 100 >= StealthGroupPercent * c.SeenHeads)
                    return $"stealthers {c.Stealthers} of {c.SeenHeads}";
                return null;
            case RvrGroupBuild.BombGroup:
                return c.Bombers >= BombGroupBombers ? $"bombers {c.Bombers}" : null;
            case RvrGroupBuild.TankTrain:
            {
                int others = c.Heads - c.Healers;
                return c.Heads >= TankTrainHeads && c.Healers >= TankTrainHealers && others > 0 &&
                       c.Melee * 100 >= TankTrainMeleePercent * others
                    ? $"melee {c.Melee} of {others} healers {c.Healers}" : null;
            }
            case RvrGroupBuild.RangedCasters:
                return c.Heads > 0 && c.Ranged * 100 >= RangedCastersPercent * c.Heads && c.Melee <= RangedCastersMaxMelee
                    ? $"ranged {c.Ranged} of {c.Heads} melee {c.Melee}" : null;
            default:
                return null;
        }
    }

    /// <summary>The build's signature was seen: a bomb for a bomb group, a strike for a stealth group, a long bolt for casters. Pure.</summary>
    public static bool SignatureSeen(RvrGroupBuild build, in RvrBuildCounts c) => build switch
    {
        RvrGroupBuild.BombGroup => c.SeenBombing > 0,
        RvrGroupBuild.StealthGroup => c.SeenStrikes > 0,
        RvrGroupBuild.RangedCasters => c.SeenBolts > 0,
        _ => false,
    };

    /// <summary>
    /// How sure a read is: Low with fewer than <see cref="MediumConfidenceHeads"/> heads seen, High with
    /// <see cref="HighConfidenceHeads"/> or more, Medium between; one step higher when the build's signature was seen. Pure.
    /// </summary>
    public static RvrBuildConfidence ConfidenceOf(RvrGroupBuild build, in RvrBuildCounts c)
    {
        if (build == RvrGroupBuild.Unknown)
            return RvrBuildConfidence.Low;
        int level = c.SeenHeads >= HighConfidenceHeads ? 2 : c.SeenHeads >= MediumConfidenceHeads ? 1 : 0;
        if (SignatureSeen(build, c))
            level++;
        return level >= 2 ? RvrBuildConfidence.High : level == 1 ? RvrBuildConfidence.Medium : RvrBuildConfidence.Low;
    }

    /// <summary>
    /// Whose build a board's group reads: the enemy realm with the most heads in view (a fight between the other two realms
    /// shows two; Albion, Midgard, Hibernia on a tie); <see cref="eRealm.None"/> with no head in view. Pure.
    /// </summary>
    public static eRealm RealmToRead(IEnumerable<RvrCombatant> enemies)
    {
        int albion = 0, midgard = 0, hibernia = 0;
        if (enemies != null)
            foreach (RvrCombatant enemy in enemies)
            {
                if (enemy == null || enemy.IsPet)
                    continue;
                switch (enemy.Realm)
                {
                    case eRealm.Albion: albion++; break;
                    case eRealm.Midgard: midgard++; break;
                    case eRealm.Hibernia: hibernia++; break;
                }
            }
        if (albion == 0 && midgard == 0 && hibernia == 0)
            return eRealm.None;
        return albion >= midgard && albion >= hibernia ? eRealm.Albion : midgard >= hibernia ? eRealm.Midgard : eRealm.Hibernia;
    }

    /// <summary>The combatants of <paramref name="realm"/> (all of them for <see cref="eRealm.None"/>). Pure.</summary>
    public static IEnumerable<RvrCombatant> OfRealm(IEnumerable<RvrCombatant> side, eRealm realm)
    {
        if (side == null)
            yield break;
        foreach (RvrCombatant combatant in side)
            if (combatant != null && (realm == eRealm.None || combatant.Realm == realm))
                yield return combatant;
    }

    /// <summary>
    /// The log's step: a read that differs from the one last logged (build or confidence) is logged, at most once per
    /// <see cref="LogGapMilliseconds"/> (a change inside the gap is counted and logged when the gap is over, if the read
    /// still differs). #1230: a change in the stealthers or remembered stealthers counted, under an unchanged build and
    /// confidence, is a change too (same gap, same <c>unlogged=</c>). An enemy going out of view (Unknown) is not logged; the
    /// next read is then logged as new. Pure.
    /// </summary>
    public static RvrBuildStep Track(RvrBuildLedger ledger, RvrGroupBuild build, RvrBuildConfidence confidence, long now,
        int stealthers = 0, int remembered = 0)
    {
        if (build == RvrGroupBuild.Unknown)
            return new RvrBuildStep(ledger.Build == RvrGroupBuild.Unknown ? ledger
                : ledger with { Build = RvrGroupBuild.Unknown, Confidence = RvrBuildConfidence.Low }, false, ledger.Build, 0);
        if (build == ledger.Build && confidence == ledger.Confidence && stealthers == ledger.Stealthers && remembered == ledger.Remembered)
            return new RvrBuildStep(ledger, false, ledger.Build, 0);
        if (now - ledger.LoggedAt < LogGapMilliseconds)
            return new RvrBuildStep(ledger with { Unlogged = ledger.Unlogged + 1 }, false, ledger.Build, 0);
        return new RvrBuildStep(new RvrBuildLedger(build, confidence, now, 0, stealthers, remembered), true, ledger.Build, ledger.Unlogged);
    }

    /// <summary>
    /// The RVR_ENEMY_BUILD row: the group (its leader's id, as RVR_STANCE), its realm and region, the enemy realm read, the
    /// build, the build logged before, the confidence, the enemy's heads by kit tag, the other rules that matched, the
    /// group's own build, what was seen and the reason. No names. Pure.
    /// </summary>
    public static string Describe(string group, eRealm realm, ushort region, eRealm enemyRealm, in RvrBuildRead read,
        RvrGroupBuild was, in RvrBuildRead ours, RvrSkillTier skill, int unlogged, long fight)
    {
        RvrBuildCounts c = read.Counts;
        return $"RVR_ENEMY_BUILD group={group} realm={GlobalConstants.RealmToName(realm)} region={region} " +
               $"enemyRealm={GlobalConstants.RealmToName(enemyRealm)} build={read.Build} was={was} confidence={read.Confidence} " +
               $"heads={c.Heads} healers={c.Healers} tanks={c.ShieldTanks} melee={c.Melee} bombers={c.Bombers} ranged={c.Ranged} " +
               $"archers={c.Archers} stealthers={c.Stealthers} remembered={c.Remembered} singers={c.Singers} support={c.Support} " +
               $"petClasses={c.PetClasses} pets={c.Pets} also={read.Also} ours={ours.Build} ourHeads={c.OurHeads} " +
               $"seenBombing={c.SeenBombing} seenStrikes={c.SeenStrikes} seenBolts={c.SeenBolts} reason=\"{read.Reason}\" " +
               $"skill={skill} unlogged={unlogged} fight={fight}";
    }
}
