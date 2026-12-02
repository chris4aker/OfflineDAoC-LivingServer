using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DOL.GS.Tests.Rehearsal
{
    /// <summary>
    /// #599 step 5b: the multi-group fight rehearsal (#520 scenario 8). The realm's zerg of three eights meets the other
    /// realm's battlegroup of two eights (24v16) on <see cref="RvrFightWorld"/>, with real gamebots, their own brains and the
    /// server's own handlers. The row is a report, not a gate (docs/rvr-audit-1.2.3/evidence.md 5.3). Same seed, same row
    /// (#605 step 1). Its own file, beside <see cref="RvrFightRehearsal"/>, whose scenarios and helpers it reuses.
    /// </summary>
    public static class RvrForceRehearsal
    {
        /// <summary>The free frontier stand-ins: a third of 72 is 24 (Albion's zerg); 16 is under the floor (Midgard's battlegroup).</summary>
        public const int AlbionFree = 72, MidgardFree = 16;

        /// <summary>One side's force: its id, its groups (force ids), each group's bots, and which group leads.</summary>
        public sealed record ForceSide(string Id, IReadOnlyList<string> Members, int Heads, int[] RosterSizes, int OtherRealmInRosters,
            int SharedCallSeconds, int BothCalledSeconds, int BattlegroupCallSeconds, int CrowdControlDupes, int MezBreaks, int Standing,
            int Kills);

        public sealed record ZergVsBattlegroupResult(string Row, IReadOnlyList<string> Detail, int Errors, ForceSide Albion,
            ForceSide Midgard, IReadOnlyList<string> Trace);

        /// <summary>
        /// Three Albion eights on the Hadrian's Wall stand-in: two 1,800 apart and a third 3,600 behind the first, beyond the
        /// battlegroup's 3,000 link (only the zerg takes it in) but near enough to reach the fight. Two Midgard eights, 1,800
        /// apart, stand 2,600 east of the first Albion eight. The realms' free frontier gamebots are stood in at 72 (a third is
        /// 24: Albion's zerg) and 16 (under the floor, the schedule off: Midgard's two eights link into a battlegroup). The eights
        /// get the realm abilities their builds buy and the period bombers their stand-in bomb, as scenario 1. The coordinator's
        /// battlegroup pulse and the support rosters run once; then the fight runs. The outcome is reported, not judged.
        /// </summary>
        public static ZergVsBattlegroupResult ZergVsBattlegroup(int seed, double seconds = 60, IReadOnlyDictionary<string, object> settings = null)
        {
            using var world = new RvrFightWorld(seed, settings);
            AutonomousBotGroupCoordinator.ResetBattlegroups();
            try
            {
                Region region = world.AddRegion(RvrFightRehearsal.FrontierRegion, RvrFightRehearsal.FrontierZone,
                    "Hadrian's Wall flat stand-in (rehearsal)");
                var albionGroups = new List<List<GameBot>>
                {
                    RvrFightRehearsal.Eight(world, region, eRealm.Albion, 30_000, 30_000, 3072, 50, "A", out _),
                    RvrFightRehearsal.Eight(world, region, eRealm.Albion, 28_200, 30_000, 3072, 50, "B", out _),
                    RvrFightRehearsal.Eight(world, region, eRealm.Albion, 26_400, 30_000, 3072, 50, "C", out _),
                };
                var midgardGroups = new List<List<GameBot>>
                {
                    RvrFightRehearsal.Eight(world, region, eRealm.Midgard, 32_600, 30_000, 1024, 50, "M", out _),
                    RvrFightRehearsal.Eight(world, region, eRealm.Midgard, 34_400, 30_000, 1024, 50, "N", out _),
                };
                List<GameBot> albion = albionGroups.SelectMany(g => g).ToList(), midgard = midgardGroups.SelectMany(g => g).ToList();
                string ForceOf(GameBot bot) => AutonomousBotGroupCoordinator.RvrForceId(bot);

                List<AutonomousRvrEventLayer.BattlegroupChange> changes =
                    AutonomousBotGroupCoordinator.PulseBattlegroups(world.Now, force: true,
                        new Dictionary<eRealm, int> { [eRealm.Albion] = AlbionFree, [eRealm.Midgard] = MidgardFree }) ??
                    new List<AutonomousRvrEventLayer.BattlegroupChange>();
                RealmWarbandSupport.Pulse(world.Now, immediately: true);
                AutonomousRvrEventLayer.BattlegroupView zerg = AutonomousRvrEventLayer.BattlegroupOf(ForceOf(albionGroups[0][0]));
                AutonomousRvrEventLayer.BattlegroupView battlegroup = AutonomousRvrEventLayer.BattlegroupOf(ForceOf(midgardGroups[0][0]));

                // the lead group first, then the followers in the force's order (groups not in the force after them)
                List<List<GameBot>> Ordered(List<List<GameBot>> groups, AutonomousRvrEventLayer.BattlegroupView force)
                {
                    if (force == null)
                        return groups;
                    int Rank(List<GameBot> g)
                    {
                        string id = ForceOf(g[0]);
                        if (id == force.LeadForceId)
                            return -1;
                        int at = force.Members.ToList().IndexOf(id);
                        return at < 0 ? int.MaxValue : at;
                    }
                    return groups.OrderBy(Rank).ToList();
                }
                albionGroups = Ordered(albionGroups, zerg);
                midgardGroups = Ordered(midgardGroups, battlegroup);

                // which side and group each bot is in (the group's index in its side's order: 0 is the lead)
                var groupOf = new Dictionary<GameLiving, int>();
                foreach (List<List<GameBot>> side in new[] { albionGroups, midgardGroups })
                    for (int i = 0; i < side.Count; i++)
                        foreach (GameBot bot in side[i])
                            groupOf[bot] = i;
                int GroupOf(GameLiving living) => living != null && groupOf.TryGetValue(living, out int i) ? i : -1;

                (int[] Sizes, int Others) Rosters(List<GameBot> side, eRealm realm)
                {
                    int[] sizes = side.Select(bot => RealmWarbandSupport.Get(bot)?.Members.Length ?? 0).Distinct().OrderBy(n => n).ToArray();
                    int others = side.SelectMany(bot => RealmWarbandSupport.Get(bot)?.Members ?? Array.Empty<GameLiving>())
                        .Distinct().Count(member => member.Realm != realm);
                    return (sizes, others);
                }
                // the bots whose warband is in the force, counted (not groups times eight)
                int HeadsIn(AutonomousRvrEventLayer.BattlegroupView force, List<GameBot> side) =>
                    force == null ? 0 : side.Count(bot => force.Members.Contains(ForceOf(bot)));
                int albionHeads = HeadsIn(zerg, albion), midgardHeads = HeadsIn(battlegroup, midgard);
                var albionRosters = Rosters(albion, eRealm.Albion);
                var midgardRosters = Rosters(midgard, eRealm.Midgard);

                var scan = new RvrFightScan(seed);
                scan.Add(albion);
                scan.Add(midgard);
                var actives = new RvrFightActives();
                actives.Grant(albion.Concat(midgard));
                foreach (GameBot bot in albion.Concat(midgard).Where(b => RvrFightKits.Bombs(RvrFightRehearsal.ClassOf(b))).ToList())
                    RvrFightKits.AddBomb(bot);

                var calls = new SideCalls[] { new(), new() };
                var callLines = new List<string>();
                var mezzedBy = new Dictionary<GameLiving, (eRealm Realm, int Group)>();
                // when each held enemy's mez runs out, as last seen: a mez that ends at or after its expiry wore off, not broken
                var mezExpires = new Dictionary<GameLiving, long>();
                var breakLines = new List<string>();
                int[] mezBreaks = new int[2];
                long nextSample = 0;
                int hitsSeen = 0;
                RvrFightRecorder r = world.Recorder;
                world.Run(seconds, w =>
                {
                    scan.Tick(w.Now);
                    actives.Tick(w.Now);
                    // step 6's evidence: a mez one group landed, broken in this tick by a hit from another group of the same side
                    var newHits = new List<RvrHit>();
                    for (; hitsSeen < r.Hits.Count; hitsSeen++)
                        newHits.Add(r.Hits[hitsSeen]);
                    foreach (GameLiving living in w.Livings)
                    {
                        if (!groupOf.ContainsKey(living))
                            continue;
                        bool mezzed = living.IsAlive && living.IsMezzed;
                        if (mezzed)
                            mezExpires[living] = living.effectListComponent.GetEffects(eEffect.Mez).Select(e => e.ExpireTick).DefaultIfEmpty(long.MaxValue).Max();
                        if (mezzed && !mezzedBy.ContainsKey(living))
                        {
                            RvrMezAttempt by = r.Mezzes.LastOrDefault(m => m.At <= w.Now && m.Landed != false && m.Caster.Realm != living.Realm &&
                                (m.Target == living || m.Radius > 0 && living.IsWithinRadius(m.Target, m.Radius)));
                            mezzedBy[living] = (by?.Caster.Realm ?? eRealm.None, GroupOf(by?.Caster));
                        }
                        else if (!mezzed && mezzedBy.Remove(living, out var mezzer) && mezExpires.Remove(living, out long expires) &&
                                 living.IsAlive && mezzer.Group >= 0 && expires > w.Now)
                        {
                            RvrHit breaker = newHits.FirstOrDefault(h => h.Target == living && h.Attacker?.Realm == mezzer.Realm &&
                                                                         GroupOf(h.Attacker) >= 0 && GroupOf(h.Attacker) != mezzer.Group);
                            if (breaker != null)
                            {
                                mezBreaks[mezzer.Realm == eRealm.Albion ? 0 : 1]++;
                                if (breakLines.Count < 12)
                                    breakLines.Add($"xgroup mez break {RvrFightRehearsal.S(w.Now)} {living.Name} mezzed by group {mezzer.Group}, " +
                                                   $"hit by {breaker.Attacker.Name} (group {GroupOf(breaker.Attacker)}) {breaker.Kind}");
                            }
                        }
                    }
                    if (w.Now < nextSample)
                        return;
                    nextSample = w.Now + 1_000;
                    calls[0].Sample(w.Now, albionGroups, callLines);
                    calls[1].Sample(w.Now, midgardGroups, callLines);
                });

                int albionAlive = albion.Count(b => b.IsAlive), midgardAlive = midgard.Count(b => b.IsAlive);
                ForceSide Side(AutonomousRvrEventLayer.BattlegroupView force, int heads, (int[] Sizes, int Others) rosters,
                    SideCalls sideCalls, int breaks, int standing, int kills) =>
                    new(force?.Id, force?.Members ?? Array.Empty<string>(), heads, rosters.Sizes, rosters.Others,
                        sideCalls.Shared, sideCalls.Both, sideCalls.FromBattlegroup, sideCalls.CrowdControlDupes, breaks, standing, kills);
                int albionKills = r.Deaths.Count(d => d.Victim.Realm == eRealm.Midgard);
                int midgardKills = r.Deaths.Count(d => d.Victim.Realm == eRealm.Albion);
                ForceSide albionSide = Side(zerg, albionHeads, albionRosters, calls[0], mezBreaks[0], albionAlive, albionKills);
                ForceSide midgardSide = Side(battlegroup, midgardHeads, midgardRosters, calls[1], mezBreaks[1], midgardAlive, midgardKills);

                string row = Row(world, seconds, albion, midgard, albionSide, midgardSide, actives);
                var detail = new List<string>();
                detail.AddRange(changes.Select(change => $"{change.What} {change.Id} force={change.ForceId} why={change.Why}"));
                detail.AddRange(callLines);
                detail.AddRange(breakLines);
                detail.AddRange(r.Deaths.Select(d => $"death {RvrRefs.S(d.At)} {d.Victim.Name} ({RvrRoles.For(RvrFightRehearsal.ClassOf(d.Victim))}) by {d.Killer?.Name}"));
                detail.AddRange(world.Errors.Take(10).Select(e => "error: " + e));
                detail.Add(actives.Row(world.Seed, r));
                return new ZergVsBattlegroupResult(row, detail, world.ServiceErrors, albionSide, midgardSide, r.Trace.ToList());
            }
            finally
            {
                AutonomousBotGroupCoordinator.ResetBattlegroups();
                RealmWarbandSupport.Pulse(world.Now, immediately: true);
            }
        }

        /// <summary>
        /// One side's calls, sampled once a simulated second from each group's published plan: the follower-seconds a follower
        /// group held the lead group's call (out of those where both held one), those it held it because it took the lead's
        /// call, and the enemy-seconds one enemy sat in the crowd-control jobs of two or more of the side's groups.
        /// </summary>
        private sealed class SideCalls
        {
            public int Shared, Both, FromBattlegroup, CrowdControlDupes;

            public void Sample(long now, List<List<GameBot>> groups, List<string> lines)
            {
                RvrFightPlan[] plans = groups.Select(PlanOf).ToArray();
                RvrFightPlan lead = plans[0];
                for (int i = 1; i < plans.Length; i++)
                {
                    RvrFightPlan follower = plans[i];
                    if (lead?.CalledTarget == null || follower?.CalledTarget == null)
                        continue;
                    Both++;
                    bool same = lead.CalledTarget == follower.CalledTarget;
                    if (same)
                        Shared++;
                    if (same && follower.CallFromBattlegroup)
                        FromBattlegroup++;
                    if (lines.Count < 16)
                        lines.Add($"call {RvrRefs.S(now)} group {i}: lead={RvrRefs.Short(lead.CalledTarget)} follower={RvrRefs.Short(follower.CalledTarget)} " +
                                  $"from_battlegroup={follower.CallFromBattlegroup} same={same}");
                }
                var heldBy = new Dictionary<GameLiving, int>();
                foreach (RvrFightPlan plan in plans)
                {
                    if (plan == null)
                        continue;
                    foreach (GameLiving subject in plan.CrowdControl.Select(job => job.Subject).Where(s => s != null).Distinct())
                        heldBy[subject] = heldBy.GetValueOrDefault(subject) + 1;
                }
                CrowdControlDupes += heldBy.Values.Count(n => n >= 2);
            }

            private static RvrFightPlan PlanOf(List<GameBot> group)
            {
                GameBot asker = group.FirstOrDefault(b => b.IsAlive);
                return asker == null ? null : RvrFightBoards.PeekPlan(asker);
            }
        }

        private static string Row(RvrFightWorld world, double seconds, List<GameBot> albion, List<GameBot> midgard, ForceSide alb,
            ForceSide mid, RvrFightActives actives)
        {
            RvrFightRecorder r = world.Recorder;
            string FirstCc(eRealm by)
            {
                var first = r.ControlStarts.FirstOrDefault(c => c.Target != null && c.Target.Realm != by);
                return first.Target == null ? "none" : $"{RvrRefs.S(first.At)}:{RvrRefs.Short(first.Target)}";
            }
            string Share(List<GameBot> side)
            {
                var hits = r.Hits.Where(h => side.Contains(h.Attacker as GameBot)).ToList();
                int total = hits.Sum(h => h.Amount);
                return total == 0 ? "-" : $"{100.0 * hits.Where(h => h.OnCalledTarget).Sum(h => h.Amount) / total:0}%";
            }
            string Abilities(eRealm realm) =>
                string.Join(",", new[] { "sos", "moc", "bof", "qc", "pr" }.Select(label => $"{label}{actives.Uses(realm, label)}"));
            string Force(ForceSide side) =>
                $"{side.Id ?? "none"} groups={side.Members.Count} heads={side.Heads} roster={string.Join("/", side.RosterSizes)} other_realm={side.OtherRealmInRosters}";
            string deaths = r.Deaths.Count == 0 ? "none" : string.Join(" ", r.Deaths.Take(4).Select(d =>
                $"{RvrRoles.For(RvrFightRehearsal.ClassOf(d.Victim))}({RvrRefs.Side(d.Victim)})@{RvrRefs.S(d.At)}"));
            long firstHit = r.Hits.Count > 0 ? r.Hits[0].At : 0;
            int albAlive = alb.Standing, midAlive = mid.Standing;
            long end = r.Deaths.Count > 0 && (albAlive == 0 || midAlive == 0) ? r.Deaths[^1].At : world.Now;
            string duration = r.Hits.Count == 0 ? "no fight" : $"{(end - firstHit) / 1000.0:0}s";
            return $"RVR_REHEARSAL zerg_vs_battlegroup seed={world.Seed} sides=Alb8+Alb8+Alb8 vs Mid8+Mid8 free=Alb:{AlbionFree},Mid:{MidgardFree} " +
                   $"Alb=[{Force(alb)}] Mid=[{Force(mid)}] " +
                   $"shared_call=Alb:{alb.SharedCallSeconds}/{alb.BothCalledSeconds}s Mid:{mid.SharedCallSeconds}/{mid.BothCalledSeconds}s " +
                   $"battlegroup_call=Alb:{alb.BattlegroupCallSeconds}s Mid:{mid.BattlegroupCallSeconds}s " +
                   $"first_cc=Alb:{FirstCc(eRealm.Albion)} Mid:{FirstCc(eRealm.Midgard)} first_deaths={deaths} " +
                   $"called_share=Alb:{Share(albion)} Mid:{Share(midgard)} ra=Alb:{Abilities(eRealm.Albion)} Mid:{Abilities(eRealm.Midgard)} " +
                   $"xgroup_cc_dupes=Alb:{alb.CrowdControlDupes} Mid:{mid.CrowdControlDupes} xgroup_mez_breaks=Alb:{alb.MezBreaks} Mid:{mid.MezBreaks} " +
                   $"kills=Alb:{alb.Kills} Mid:{mid.Kills} standing=Alb:{albAlive}/{albion.Count} Mid:{midAlive}/{midgard.Count} " +
                   $"duration={duration} after={seconds.ToString("0", CultureInfo.InvariantCulture)}s";
        }
    }

    /// <summary>The rehearsal's short names for the rows (as <see cref="RvrFightRehearsal"/> writes them).</summary>
    internal static class RvrRefs
    {
        public static string Side(GameLiving living) => living.Realm switch
        {
            eRealm.Albion => "Alb", eRealm.Midgard => "Mid", eRealm.Hibernia => "Hib", _ => "-",
        };

        public static string Short(GameLiving living) => living == null ? "-" : $"{Side(living)}.{RvrFightRehearsal.ClassOf(living)}";

        public static string S(long at) => RvrFightRehearsal.S(at);
    }
}
