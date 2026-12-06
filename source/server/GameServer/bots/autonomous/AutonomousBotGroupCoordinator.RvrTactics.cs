using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DOL.AI.Brain;
using DOL.GS.ServerProperties;

namespace DOL.GS;

// Open-field RvR tactics (docs/RVR-FIELD-1.2.md): the group coordinator's hook points. Work package 6 (roamers): the
// population split (rvr_roam_population_split, owner decision 2: 55% warbands, 30% eights, 15% soloers, duos and
// stealthers, of the RvR gamebots not in a siege) and the role-built eights (rvr_roaming_parties). Siege parties form
// first (FormSiegeParties runs before TryFormGroups) and are not counted. Every hook here runs under the coordinator's
// lock, in the serial formation pass.
public static partial class AutonomousBotGroupCoordinator
{
    /// <summary>What a formed RvR party is for (registered at formation; a group not listed is a warband).</summary>
    private sealed record RvrParty(RvrPartyKind Kind, string Template, string SessionId, long FormedAt, RvrSkillTier Tier);

    private static readonly ConditionalWeakTable<Group, RvrParty> RvrParties = new();
    // The kind chosen for a leader in this pass, until its party forms (or not). Serial, under the lock.
    private static readonly Dictionary<GameBot, RvrPartyKind> RvrPendingKind = new();
    private static readonly Dictionary<GameBot, RvrRoster> RvrPendingRoster = new();
    // fix/rvr-quiet-frontier: since when each realm's eights have come up short in a row (RvrRoamSplit.ShortEight), and
    // the leaders whose short eight formed as a warband after the wait (logged as fallback=shortEight). Serial, under the lock.
    private static readonly Dictionary<eRealm, long> RvrShortEightSince = new();
    private static readonly HashSet<GameBot> RvrShortEightFallback = new();
    private static long _rvrCensusTick = long.MinValue;
    private static readonly Dictionary<eRealm, RvrRoamCensus> RvrCensus = new();
    // #603 (100A, 133A): the ice-bomb rolls each realm owes (RvrRosterTemplates.IceBombOwedAfter), one count for eights forming
    // for a keep event (keep defence, relic defence, siege) and one for the open field; and the pending leader's roll (hit,
    // scope, members drawn from the realm and from PvE), settled when its eight forms. Serial, under the lock.
    private static readonly Dictionary<(eRealm Realm, bool KeepEvent), int> RvrIceBombOwed = new();
    private sealed record PendingIceBomb(bool Hit, RvrEightScope Scope, int RealmDrawn, int PveDrawn)
    {
        public bool KeepEvent => RvrRosterTemplates.IsKeepEventScope(Scope);
    }
    private static readonly Dictionary<GameBot, PendingIceBomb> RvrPendingIceBomb = new();

    /// <summary>The split is on: the master switch and rvr_roaming_parties.</summary>
    public static bool RvrRoamSplitActive => Properties.RVR_BOT_FIELD_TACTICS && Properties.RVR_ROAMING_PARTIES;

    public static RvrRoamShares RvrRoamShares => RvrRoamShares.Parse(Properties.RVR_ROAM_POPULATION_SPLIT);

    /// <summary>
    /// The share of a realm's RvR gamebots kept free of groups (MinimumSoloRvrReserve): the split's small share when the
    /// split is on, else the 35% it always was.
    /// </summary>
    public static double RvrTacticsSoloReserveShare() => RvrRoamSplitActive ? RvrRoamShares.Share(RvrPartyKind.Small) : 0.35;

    /// <summary>
    /// What a gamebot's RvR party is for: <see cref="RvrPartyKind.Small"/> for a bot alone or in a duo formed as one,
    /// <see cref="RvrPartyKind.Eight"/> for a role-built eight, else a warband. Thread-safe (any brain may ask).
    /// </summary>
    public static RvrPartyKind RvrPartyKindOf(GameBot bot)
    {
        if (bot?.Group == null)
            return RvrPartyKind.Small;
        return RvrParties.TryGetValue(bot.Group, out RvrParty party) ? party.Kind : RvrPartyKind.Warband;
    }

    private static bool CampingStealther(GameBot bot) => bot?.CharacterClass != null &&
        RvrStealthOpener.IsCampingStealther((eCharacterClass)bot.CharacterClass.ID) &&
        (bot.GetSpecializationByName(Specs.Stealth)?.Level ?? 0) > 0;

    /// <summary>The realm's census of RvR gamebots not in a siege (once per pass, kept up to date as parties form).</summary>
    private static RvrRoamCensus RvrCensusOf(GameBot[] roster, eRealm realm)
    {
        long now = GameLoop.GameLoopTime;
        if (_rvrCensusTick != now)
        {
            _rvrCensusTick = now;
            RvrCensus.Clear();
            var counts = new Dictionary<eRealm, (int Warband, int Eight, int Small)>();
            foreach (GameBot bot in roster ?? [])
            {
                if (bot == null || !bot.IsAlive)
                    continue;
                RvrPartyKind kind;
                if (bot.Group != null)
                {
                    if (AutonomousRealmRaid.GetView(bot.Group) != null ||
                        Sessions.TryGetValue(bot.Group, out Session session) && AutonomousRvrEventLayer.IsForceCommitted(session.Id, now))
                        continue; // a siege party or a raid
                    kind = RvrParties.TryGetValue(bot.Group, out RvrParty party) ? party.Kind : RvrPartyKind.Warband;
                }
                else
                {
                    if (AutonomousRvrEventLayer.IsForceCommitted($"rvr-{bot.DatabaseID}", now))
                        continue;
                    kind = RvrPartyKind.Small;
                }
                (int w, int e, int s) = counts.GetValueOrDefault(bot.Realm);
                counts[bot.Realm] = kind switch
                {
                    RvrPartyKind.Warband => (w + 1, e, s),
                    RvrPartyKind.Eight => (w, e + 1, s),
                    _ => (w, e, s + 1),
                };
            }
            foreach ((eRealm key, (int w, int e, int s)) in counts)
                RvrCensus[key] = new RvrRoamCensus(w, e, s);
        }
        return RvrCensus.GetValueOrDefault(realm);
    }

    /// <summary>
    /// Hook: TryFormGroups, RvR branch, right after today's warband size roll. With the split on, chooses what this
    /// leader's party is for (the kind furthest below its share) and returns its size: a warband keeps today's roll (at
    /// least a pair), an eight takes as many as the realm's reserve allows (up to 8), a small party is a duo or the
    /// leader alone (1: no party). Returns <paramref name="rolledSize"/> unchanged with the split off.
    /// </summary>
    public static int RvrTacticsPartySize(GameBot leader, int rolledSize, int largestAllowed, GameBot[] roster)
    {
        if (leader == null)
            return rolledSize;
        RvrPendingKind.Remove(leader);
        RvrPendingRoster.Remove(leader);
        RvrShortEightFallback.Remove(leader);
        RvrPendingIceBomb.Remove(leader);
        if (RvrPendingKind.Count > 64)
        {
            RvrPendingKind.Clear();
            RvrPendingRoster.Clear();
            RvrShortEightFallback.Clear();
            RvrPendingIceBomb.Clear();
        }
        if (!RvrRoamSplitActive || !RvrTacticsScope.AllowsField(leader))
            return rolledSize;
        using var profile = AiProfile.Scope(AiSystem.RvrTactics);
        RvrCheckSpots.EnsureValidation();
        RvrPartyKind kind = RvrRoamSplit.Choose(RvrCensusOf(roster, leader.Realm), RvrRoamShares, CampingStealther(leader),
            Random.Shared.NextDouble());
        int size = RvrRoamSplit.Size(kind, rolledSize, largestAllowed, leader.Level, Random.Shared.NextDouble());
        if (size >= 2)
            RvrPendingKind[leader] = kind;
        return size;
    }

    private static RvrRosterCandidate RosterCandidate(GameBot bot, int index) =>
        new(index, bot?.CharacterClass != null ? (eCharacterClass)bot.CharacterClass.ID : eCharacterClass.Unknown,
            bot?.Level ?? 0, bot?.CureMezz != null, bot?.BotSpec?.EraRole, bot?.BotSpec?.EraBuildId);

    /// <summary>
    /// Hook: the RvR branch of group formation (TryFormGroups), after the pet cap picked <paramref name="picked"/> from
    /// <paramref name="pool"/> for a group of <paramref name="size"/> with <paramref name="leader"/>. Returns the
    /// members the tactics want instead, or null for no opinion. Work package 6: an eight is built to the realm's 2003
    /// skeleton (RvrRosterTemplates; the pet cap holds); a duo takes a fitting second; a warband keeps today's pick. An
    /// eight that finds fewer than RvrRosterTemplates.MinimumEight forms as a warband. It runs under the coordinator's
    /// lock: read a fight board only with RvrFightBoards.Peek, never Get. A group formed here is bot-only; groups a
    /// player leads or joins never come through this branch.
    /// </summary>
    /// <para>#603 (100A): when the Albion ice-bomb roll hits, or the realm owes one, the ice-bomb eight may also draw from
    /// <paramref name="realmFree"/> (the pass's free RvR gamebots of every region; <paramref name="claimed"/>: those already
    /// in a party this pass), see <see cref="IceBombRealmCandidates"/>. Far members walk or ride to the border-keep meetup.</para>
    /// <para>#603 (133A): the roll is 10% for an eight forming while the realm defends a keep or a relic keep or besieges one
    /// (AutonomousRvrEventLayer.CallToArms), 2% in the open field, and each of the two keeps its own owed count. (132B,
    /// 134A): when that defence calls the realm's PvE gamebots and its RvR gamebots can't fill the eight, PvE gamebots fill the
    /// rest (<see cref="IceBombWithPve"/>).</para>
    public static GameBot[] RvrTacticsRoster(GameBot leader, GameBot[] pool, GameBot[] picked, int size,
        IReadOnlyList<GameBot> realmFree = null, ISet<GameBot> claimed = null)
    {
        if (!Properties.RVR_ROAMING_PARTIES || !Properties.RVR_BOT_FIELD_TACTICS || !RvrTacticsScope.AllowsField(leader))
            return null;
        if (pool == null || !RvrPendingKind.TryGetValue(leader, out RvrPartyKind kind) || kind == RvrPartyKind.Warband)
            return null;
        using var profile = AiProfile.Scope(AiSystem.RvrTactics);
        RvrRosterCandidate[] candidates = pool.Select((bot, index) => RosterCandidate(bot, index)).ToArray();
        int cap = AutonomousRvrPetCap.CapFor(size, Properties.RVR_GROUP_PET_CAP);
        if (kind == RvrPartyKind.Small)
        {
            int partner = RvrRosterTemplates.DuoPartner(RosterCandidate(leader, -1), candidates, cap);
            return partner < 0 ? [] : [pool[partner]];
        }
        // #603 (95A, 100A, 133A): about 1 Albion eight in 10 forming for a keep defence, a relic defence or a siege is the
        // ice-bomb make-up, and 1 in 50 in the open field. When its own roll hits, or its scope owes one, it draws from the
        // leader's pool and then the realm's free gamebots; when even the realm can't fill it, the standard eight comes from
        // the leader's pool alone.
        long now = GameLoop.GameLoopTime;
        AutonomousRvrEventLayer.RealmCall call = leader.Realm == eRealm.Albion ? AutonomousRvrEventLayer.CallToArms(leader.Realm, now) : default;
        bool keepEvent = RvrRosterTemplates.IsKeepEventScope(call.Scope);
        bool iceBombHit = RvrRosterTemplates.RollsIceBomb(leader.Realm, call.Scope, Random.Shared.NextDouble());
        RvrRoster roster = null;
        GameBot[] joined = pool;
        int realmDrawn = 0, pveDrawn = 0;
        RvrRosterCandidate leaderCandidate = RosterCandidate(leader, -1);
        int owedBefore = RvrIceBombOwed.GetValueOrDefault((leader.Realm, keepEvent));
        bool triesIceBomb = RvrRosterTemplates.TriesIceBomb(leader.Realm, owedBefore, iceBombHit ? 0d : 1d);
        bool leaderFits = triesIceBomb && RvrRosterTemplates.LeaderFitsIceBomb(leaderCandidate);
        GameBot[] iceRealmWide = [];
        // The #926 review: the realm-wide scan runs only for a leader who can take one of the eight's slots.
        if (triesIceBomb && leaderFits)
        {
            GameBot[] realmWide = IceBombRealmCandidates(leader, pool, realmFree, claimed);
            iceRealmWide = realmWide;
            roster = RvrRosterTemplates.BuildIceBombFromRealm(leaderCandidate, candidates,
                realmWide.Select((bot, index) => RosterCandidate(bot, index)).ToArray(), size - 1);
            // 132B, 134A: a defence that calls the realm's PvE gamebots may fill the eight from them when its RvR bots fall short.
            if (roster == null && call.CallsPve)
                (roster, realmWide, pveDrawn) = IceBombWithPve(leader, leaderCandidate, pool, candidates, realmWide, claimed, size, call, now);
            if (roster != null)
            {
                joined = pool.Concat(realmWide).ToArray();
                realmDrawn = roster.Picked.Count(index => index >= pool.Length);
                iceRealmWide = realmWide;
            }
        }
        if (triesIceBomb)
            LogIceBombTry(leader, call, iceBombHit, owedBefore, leaderCandidate, leaderFits, candidates, iceRealmWide, size,
                roster, pveDrawn, now);
        RvrPendingIceBomb[leader] = new PendingIceBomb(iceBombHit, call.Scope, realmDrawn, pveDrawn);
        roster ??= RvrRosterTemplates.Build(leader.Realm, leaderCandidate, candidates, size - 1, cap,
            Properties.RVR_ROSTER_BUILD_ROLES);
        long shortSince = RvrShortEightSince.TryGetValue(leader.Realm, out long since) ? since : now;
        RvrPartyKind? outcome = RvrRoamSplit.ShortEight(roster.Picked.Length + 1, RvrCensus.GetValueOrDefault(leader.Realm),
            RvrRoamShares, now - shortSince);
        if (outcome == null)
        {
            // Short: no party this pass. The leader stays free and the realm's pool fills as warbands end.
            RvrShortEightSince.TryAdd(leader.Realm, now);
            RvrPendingKind.Remove(leader);
            if (Log.IsInfoEnabled && RvrLogBudget.Take("RVR_PARTY_WAIT", now, 6))
                Log.Info($"RVR_PARTY_WAIT realm={GlobalConstants.RealmToName(leader.Realm)} leader=\"{leader.Name}\" found={roster.Picked.Length + 1} " +
                         $"minimum={RvrRosterTemplates.MinimumEight} waitedSeconds={(now - shortSince) / 1000} " +
                         $"limitSeconds={RvrRoamSplit.ShortEightWaitMilliseconds / 1000} region={leader.CurrentRegionID}");
            return [];
        }
        RvrShortEightSince.Remove(leader.Realm);
        if (outcome == RvrPartyKind.Warband)
        {
            RvrPendingKind[leader] = RvrPartyKind.Warband;
            RvrShortEightFallback.Add(leader);
            return null;
        }
        RvrPendingRoster[leader] = roster;
        return roster.Picked.Select(index => joined[index]).ToArray();
    }

    /// <summary>
    /// #603 (rc.5 diagnostic: 0 ice-bomb eights in 70 Albion eights): one <c>RVR_ICE_BOMB_TRY</c> row each time an Albion
    /// eight tries the ice-bomb make-up (its roll hit, or its scope owes one). It names the roll (<c>hit=</c>), the rolls the
    /// scope owed before it (<c>owed=</c>), whether the leader fits a slot, the leader's pool and the realm-wide draw
    /// (<c>realmCandidates=</c>, with PvE bots when a defence called them; 0 when the leader fits none, as the scan is
    /// skipped), what the two together hold for the eight (<see cref="RvrRosterTemplates.IceBombSupplyOf"/>), whether it was
    /// built and, when not, the first slot that stayed empty (<see cref="RvrRosterTemplates.IceBombMissing"/>). No names.
    /// Budgeted. Under the coordinator's lock.
    /// </summary>
    private static void LogIceBombTry(GameBot leader, AutonomousRvrEventLayer.RealmCall call, bool hit, int owed,
        RvrRosterCandidate leaderCandidate, bool leaderFits, RvrRosterCandidate[] candidates, GameBot[] realmWide, int size,
        RvrRoster roster, int pveDrawn, long now)
    {
        if (!Log.IsInfoEnabled || !RvrLogBudget.Take("RVR_ICE_BOMB_TRY", now, 30))
            return;
        RvrRosterCandidate[] wide = (realmWide ?? []).Select((bot, index) => RosterCandidate(bot, index)).ToArray();
        RvrRosterTemplates.IceBombSupply supply = RvrRosterTemplates.IceBombSupplyOf(candidates.Concat(wide));
        bool built = roster?.Template == RvrRosterTemplates.IceBombTemplate;
        string missing = built ? "none" : RvrRosterTemplates.IceBombMissing(leaderCandidate, candidates, wide, size - 1);
        Log.Info($"RVR_ICE_BOMB_TRY realm={GlobalConstants.RealmToName(leader.Realm)} scope={call.Scope} hit={(hit ? "yes" : "no")} " +
                 $"owed={owed} leaderClass={leaderCandidate.Class} leaderFits={(leaderFits ? "yes" : "no")} size={size} " +
                 $"pool={candidates.Length} realmCandidates={wide.Length} ice={supply.Ice} fire={supply.Fire} " +
                 $"wizardsNoBuild={supply.WizardsNoBuild} cleric={supply.Clerics} sorcerer={supply.Sorcerers} " +
                 $"minstrel={supply.Minstrels} paladin={supply.Paladins} callsPve={(call.CallsPve ? "yes" : "no")} " +
                 $"pveDrawn={pveDrawn} built={(built ? "yes" : "no")} missing={missing}");
    }

    /// <summary>
    /// #603 (100A): the realm's free gamebots the ice-bomb eight may draw besides the leader's pool, nearest first by
    /// estimated travel to the leader's border keep (where the party meets). Only bots RvrRosterTemplates.MayDrawFromRealm
    /// allows: free, of the eight's classes, within its travel budget; a bot on a raid, at a siege or keep, carrying a
    /// relic, on a player's duty, in a group or in combat stays where it is. Under the coordinator's lock.
    /// </summary>
    private static GameBot[] IceBombRealmCandidates(GameBot leader, GameBot[] pool, IReadOnlyList<GameBot> realmFree,
        ISet<GameBot> claimed)
    {
        if (realmFree == null || realmFree.Count == 0 ||
            !AutonomousRvrStaging.TryGetNearestBorderKeep(leader, out AutonomousRvrStaging.BorderKeep keep))
            return [];
        var inPool = new HashSet<GameBot>(pool ?? []);
        var crossings = new Dictionary<(eRealm Realm, ushort Region), DOL.Database.DbZonePoint>();
        long now = GameLoop.GameLoopTime;
        var drawn = new List<(GameBot Bot, double Minutes)>();
        foreach (GameBot bot in realmFree)
        {
            if (bot == null || bot == leader || inPool.Contains(bot) || !bot.IsAlive || bot.Realm != leader.Realm ||
                bot.CharacterClass == null || !RvrRosterTemplates.IsIceBombClass((eCharacterClass)bot.CharacterClass.ID))
                continue;
            bool grouped = bot.Group != null, isClaimed = claimed?.Contains(bot) == true;
            bool siegeRecruit = AutonomousRvrEventLayer.IsForceCommitted($"rvr-{bot.DatabaseID}", now);
            bool inCombat = bot.InCombat || bot.IsAttacking || (bot.Brain as BotBrain)?.HasAggro == true;
            bool levels = LevelsCompatible(leader.Level, bot.Level);
            if (grouped || isClaimed || siegeRecruit || inCombat || !levels)
                continue; // the cheap refusals first; the travel estimate and the scope read only for the rest
            double minutes = AutonomousWorldBotController.EstimateTravelMinutes(bot, keep.RegionId, (int)keep.Position.X,
                (int)keep.Position.Y, crossings);
            var facts = new RvrRealmDrawFacts((eCharacterClass)bot.CharacterClass.ID, true, grouped, isClaimed, siegeRecruit,
                inCombat, levels, minutes, RvrTacticsScope.FactsOf(bot));
            if (RvrRosterTemplates.MayDrawFromRealm(facts))
                drawn.Add((bot, minutes));
        }
        return drawn.OrderBy(d => d.Minutes).ThenBy(d => Math.Abs(d.Bot.Level - leader.Level)).Select(d => d.Bot).ToArray();
    }

    /// <summary>
    /// #603 (132B, 134A): the ice-bomb eight with PvE gamebots filling what the realm's RvR gamebots can't, for an eight forming
    /// while the realm defends a keep that calls its PvE bots (<see cref="AutonomousRvrEventLayer.RealmCall.CallsPve"/>). The
    /// PvE bots come nearest first to the leader's border keep (the meetup), within the PvE travel budget, never busy
    /// (<see cref="RvrPvePull.Refusal"/>), and no more than the realm's quarter has room for. Those taken are called to the
    /// defence (<see cref="AutonomousRvrPvePull.TryPull"/>) and go back to PvE when it ends. Returns the roster (null: none),
    /// the realm-wide list its indices count into after the pool, and how many came from PvE. Under the coordinator's lock.
    /// </summary>
    private static (RvrRoster Roster, GameBot[] RealmWide, int PveDrawn) IceBombWithPve(GameBot leader, RvrRosterCandidate leaderCandidate,
        GameBot[] pool, RvrRosterCandidate[] candidates, GameBot[] realmWide, ISet<GameBot> claimed, int size,
        AutonomousRvrEventLayer.RealmCall call, long now)
    {
        if (!AutonomousRvrStaging.TryGetNearestBorderKeep(leader, out AutonomousRvrStaging.BorderKeep keep))
            return (null, realmWide, 0);
        GameBot[] everyone = AutonomousBotRegistry.Snapshot();
        int room = RvrPvePull.Room(AutonomousRvrPvePull.OnPve(everyone, leader.Realm), AutonomousRvrPvePull.CalledCount(leader.Realm));
        if (room <= 0)
            return (null, realmWide, 0);
        var taken = new HashSet<GameBot>(pool ?? []);
        taken.UnionWith(realmWide);
        GameBot[] pve = AutonomousRvrPvePull.Candidates(everyone, leader.Realm, keep.RegionId, (int)keep.Position.X, (int)keep.Position.Y,
                bot => bot != leader && !taken.Contains(bot) && claimed?.Contains(bot) != true && bot.CharacterClass != null &&
                       RvrRosterTemplates.IsIceBombClass((eCharacterClass)bot.CharacterClass.ID) && LevelsCompatible(leader.Level, bot.Level))
            .Select(entry => entry.Bot).ToArray();
        if (pve.Length == 0)
            return (null, realmWide, 0);
        GameBot[] withPve = realmWide.Concat(pve).ToArray();
        RvrRoster roster = RvrRosterTemplates.BuildIceBombFromRealm(leaderCandidate, candidates,
            withPve.Select((bot, index) => RosterCandidate(bot, index)).ToArray(), size - 1);
        if (roster == null)
            return (null, realmWide, 0);
        int firstPve = pool.Length + realmWide.Length;
        GameBot[] called = roster.Picked.Where(index => index >= firstPve).Select(index => withPve[index - pool.Length]).ToArray();
        if (called.Length > room)
            return (null, realmWide, 0);
        var pulled = new List<GameBot>();
        foreach (GameBot bot in called)
        {
            if (AutonomousRvrPvePull.TryPull(bot, call.EventId, call.Place, now))
            {
                pulled.Add(bot);
                continue;
            }
            foreach (GameBot back in pulled)
                AutonomousRvrPvePull.TryReturn(back, "The ice-bomb eight did not form");
            return (null, realmWide, 0);
        }
        return (roster, withPve, called.Length);
    }

    /// <summary>
    /// #603 (132B, 134A): lets go of the PvE gamebots in an RvR party whose defence is over (<see cref="AutonomousRvrPvePull.ReturnDue"/>):
    /// each leaves the party and goes back to its PvE task; the rest of the party carries on. Returns the members left.
    /// Under the coordinator's lock.
    /// </summary>
    private static GameBot[] RvrReturnCalledMembers(Session session, GameBot[] members)
    {
        if (!AutonomousRvrPvePull.Any || session?.Group == null || session.ObjectiveKind != eAutonomousObjectiveKind.RvR)
            return members;
        long now = GameLoop.GameLoopTime;
        GameBot[] due = members.Where(member => AutonomousRvrPvePull.ReturnDue(member, now)).ToArray();
        if (due.Length == 0)
            return members;
        foreach (GameBot member in due)
        {
            session.ProcessingAttendanceRemovals = true;
            session.LeavingCause = "pve_return";
            try
            {
                session.Group.RemoveMember(member, retainSingleRemainingMember: true);
            }
            finally
            {
                session.ProcessingAttendanceRemovals = false;
                session.LeavingCause = null;
            }
            AutonomousObjectiveAssignments.BeginSoloAfterGroupTask(member, "The defence it was called to has ended");
        }
        return members.Except(due).ToArray();
    }

    /// <summary>
    /// Hook: TryFormGroups, after a new RvR party's session exists. Registers what the party is for and writes
    /// RVR_PARTY_FORMED (the template, the roles filled, covered by a next best fit and missing, the skill tier).
    /// </summary>
    private static void RvrTacticsPartyFormed(Session session, GameBot leader, GameBot[] members)
    {
        if (session?.Group == null || leader == null || !RvrPendingKind.Remove(leader, out RvrPartyKind kind))
            return;
        RvrPendingRoster.Remove(leader, out RvrRoster roster);
        bool fellBack = RvrShortEightFallback.Remove(leader);
        // #603 (100A, 133A): settle the owed ice-bomb rolls of the eight's scope once it forms (a waiting or fallen-back eight
        // rolls none).
        RvrPendingIceBomb.Remove(leader, out PendingIceBomb pending);
        if (pending != null && kind == RvrPartyKind.Eight)
            RvrIceBombOwed[(leader.Realm, pending.KeepEvent)] = RvrRosterTemplates.IceBombOwedAfter(leader.Realm,
                RvrIceBombOwed.GetValueOrDefault((leader.Realm, pending.KeepEvent)), pending.Hit,
                roster?.Template == RvrRosterTemplates.IceBombTemplate);
        long now = GameLoop.GameLoopTime;
        RvrSkillTier tier = RvrFightBoards.DefaultSkillTier(leader);
        string template = kind switch
        {
            RvrPartyKind.Eight => roster?.Template ?? RvrRosterTemplates.TemplateName(leader.Realm),
            RvrPartyKind.Small => "duo",
            _ => "warband",
        };
        RvrParties.AddOrUpdate(session.Group, new RvrParty(kind, template, session.Id, now, tier));
        if (RvrCensus.TryGetValue(leader.Realm, out RvrRoamCensus census))
            RvrCensus[leader.Realm] = kind == RvrPartyKind.Small
                ? census // a duo stays in the small share
                : census.Formed(kind, members.Length);
        if (!RvrLogBudget.Take("RVR_PARTY_FORMED", now, 60))
            return;
        RvrRoamCensus after = RvrCensus.GetValueOrDefault(leader.Realm);
        string classes = string.Join(",", members.Select(member => member.CharacterClass != null ? ((eCharacterClass)member.CharacterClass.ID).ToString() : "?"));
        Log.Info($"RVR_PARTY_FORMED group={session.Id} realm={GlobalConstants.RealmToName(leader.Realm)} kind={kind} template={template} " +
                 $"size={members.Length} tier={tier} " +
                 (roster != null
                     ? $"filled=\"{string.Join(",", roster.Filled.Select(slot => $"{slot.Role}:{slot.Class}"))}\" " +
                       $"nextBest=\"{string.Join(",", roster.NextBest)}\" missing=\"{string.Join(",", roster.Missing)}\" " +
                       $"cc={roster.CrowdControlLabel} "
                     : "") +
                 $"classes=\"{classes}\" split={RvrRoamShares} census={after.Warband}/{after.Eight}/{after.Small}" +
                 // #603 (100A, 133A, 134A): what the realm was calling its bots to, how many members came from outside the
                 // leader's region (realmDrawn=) and from PvE (pveDrawn=), and the ice-bomb rolls that scope still owes.
                 (pending != null && kind == RvrPartyKind.Eight
                     ? $" scope={pending.Scope} realmDrawn={pending.RealmDrawn} pveDrawn={pending.PveDrawn} " +
                       $"owed={RvrIceBombOwed.GetValueOrDefault((leader.Realm, pending.KeepEvent))}"
                     : "") +
                 (fellBack ? " fallback=shortEight" : ""));
    }
}
