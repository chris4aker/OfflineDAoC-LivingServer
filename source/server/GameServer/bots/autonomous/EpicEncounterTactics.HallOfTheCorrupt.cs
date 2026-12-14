using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DOL.AI.Brain;

namespace DOL.GS
{
    /// <summary>
    /// Hall of the Corrupt's raid rules (1.2 big-boss plans, owner 2026-11-14; tests only). Aidon the Archwizard's illusions
    /// and his fight at home are catalog tactics (hand-notes "aiTactics"). Code rule here: Lord Gildas.
    /// </summary>
    public static partial class EpicEncounterTactics
    {
        [DungeonRules]
        private static IEnumerable<DungeonRule> HallOfTheCorruptRules() =>
        [
            new(nameof(LordGildas), [nameof(LordGildas)], c => MeleeFromBehind(c, "gildas-behind"))
            {
                Summary = "He slams his target (a stun) and, while it is stunned, steps behind it for a two-handed back style at " +
                          "Strength 400: the nearest other tank taunts him off a stunned target; the melee fight him from behind " +
                          "(he blocks 75-80% and parries in front, 60% with his polearm under 50%).",
                Act = GildasTankTakesOver,
            },
            new("AidonIllusionDuty", IllusionDutyTargets, IllusionDutyAdvice)
            {
                Summary = "Each living Illusion of Aidon (a 300 area hit every turn; its spells can't be interrupted, only a stun " +
                          "or mesmerize stops them) has one raid party on duty: its stun bot keeps it stunned while the party " +
                          "kills it, and every other raider burns Aidon inside his home. Three are killed; the last is kept " +
                          "(he calls a new one only when none lives) while its party can mesmerize it: held by a mesmerize " +
                          "that nobody breaks (no bot, pet or area spell hits it), and killed when no mesmerize can hold it.",
                Control = IllusionHold,
                LeaveAlive = IsKeptIllusion,
            },
        ];

        // ---- Aidon's illusions: one party on duty for each (#852, owner 2026-12-11: "control the Illusions, then focus Aidon") ----

        private static readonly string[] IllusionDutyTargets =
            [nameof(AidonTheArchwizard), nameof(AidonCopyFire), nameof(AidonCopyIce), nameof(AidonCopyAir), nameof(AidonCopyEarth)];

        /// <summary>Raiders within this of Aidon belong to the parties on duty (the muster and the fight stand inside it).</summary>
        public const int IllusionDutyReach = 3_500;

        /// <summary>An illusion for <see cref="AssignIllusionDuty"/>: its object id and where it stands.</summary>
        public readonly record struct DutyIllusion(int Id, Vector3 At);

        /// <summary>A raid party for <see cref="AssignIllusionDuty"/>: its id (<see cref="PartyIndex"/>), where it stands, how many
        /// of it live, whether one of them has a single-target stun or mesmerize, and whether one has a mesmerize.</summary>
        public readonly record struct DutyParty(int Id, Vector3 At, int Alive, bool CanControl, bool CanMez = false);

        /// <summary>
        /// Which party is on duty at which illusion (pure; #852). Illusion id to party id. Every living illusion gets exactly
        /// one party while a party is available. The rules, in order:
        /// <list type="number">
        /// <item>A party with nobody alive is never on duty (a wiped party loses its illusion, which is picked again).</item>
        /// <item>An assignment that still holds (<paramref name="previous"/>: the illusion lives, its party has someone
        /// alive and no other illusion took it) stays, so a party does not walk from one illusion to the next every second.</item>
        /// <item>A new illusion takes a party with no duty before any that has one (so no party holds two while another is
        /// free), a party that can stun or mesmerize before one that cannot, then the nearest.</item>
        /// <item>At most <paramref name="maxDutyParties"/> parties are on duty (the rest burn Aidon); beyond that the
        /// illusions are shared, the party with the fewest first.</item>
        /// </list>
        /// </summary>
        public static Dictionary<int, int> AssignIllusionDuty(IReadOnlyList<DutyIllusion> illusions, IReadOnlyList<DutyParty> parties,
            IReadOnlyDictionary<int, int> previous = null, int maxDutyParties = int.MaxValue)
        {
            var result = new Dictionary<int, int>();
            if (illusions == null || parties == null || maxDutyParties <= 0) return result;
            DutyParty[] able = parties.Where(p => p.Alive > 0).GroupBy(p => p.Id).Select(g => g.First()).ToArray();
            if (able.Length == 0) return result;
            var load = new Dictionary<int, int>();
            DutyIllusion[] ordered = illusions.OrderBy(i => i.Id).ToArray();
            if (previous != null)
                foreach (DutyIllusion i in ordered)
                    if (previous.TryGetValue(i.Id, out int pid) && able.Any(p => p.Id == pid) && !load.ContainsKey(pid) && load.Count < maxDutyParties)
                    {
                        result[i.Id] = pid;
                        load[pid] = 1;
                    }
            foreach (DutyIllusion i in ordered)
            {
                if (result.ContainsKey(i.Id)) continue;
                IEnumerable<DutyParty> pool = load.Count < maxDutyParties ? able : able.Where(p => load.ContainsKey(p.Id));
                DutyParty pick = pool.OrderBy(p => load.GetValueOrDefault(p.Id)).ThenByDescending(p => p.CanControl)
                    .ThenBy(p => Vector3.DistanceSquared(p.At, i.At)).ThenBy(p => p.Id).First();
                result[i.Id] = pick.Id;
                load[pick.Id] = load.GetValueOrDefault(pick.Id) + 1;
            }
            return result;
        }

        /// <summary>The most parties kept on duty (pure): none for a lone party (it burns Aidon), else two thirds of them, at
        /// least one, so a third of the raid always stays on him.</summary>
        public static int MaxDutyParties(int parties) => parties <= 1 ? 0 : Math.Max(1, parties * 2 / 3);

        /// <summary>
        /// "Kill three, keep one" (pure): the last living illusion is kept, not hit, only while its party can mesmerize it and
        /// that mesmerize is not refused (<paramref name="mezRefused"/>: its immunity). Aidon calls a new illusion only when none
        /// lives, so the last one is harmless while it sleeps. A stun does not do it (an NPC's stun immunity wears a stun down
        /// to nothing within a few casts), so without a mesmerize the last illusion is killed like the others: the plan's
        /// "control all four and burn Aidon" holds only with a mesmerize that no blow breaks, and a free illusion's 300 area
        /// hit every turn costs the raid more than the one Aidon calls 30-45 s after the last dies.
        /// </summary>
        public static bool KeepLastIllusion(int livingIllusions, bool partyCanMez, bool mezRefused = false) =>
            livingIllusions == 1 && partyCanMez && !mezRefused;

        /// <summary>
        /// How a hold ranks for an illusion's holder (pure; 0 usable, -1 no use). The illusion's spells can't be interrupted, so
        /// only a hold stops its area hit. While its party hits it only a stun is used (a mesmerize breaks on the first
        /// blow and the immunity it leaves refuses the next); a kept illusion is not hit, so only a mesmerize is used (a stun
        /// wears off into immunity). <paramref name="holdRank"/> is <see cref="HoldRank"/>: 0 mesmerize, 1 stun, 2 root.
        /// </summary>
        public static int IllusionHoldRank(int holdRank, bool hit) => hit ? (holdRank == 1 ? 0 : -1) : (holdRank == 0 ? 0 : -1);

        /// <summary>The hold may be cast (pure): the server would not refuse it (<see cref="CrowdControlImmunity"/>) for the kind
        /// the party's mode uses.</summary>
        public static bool IllusionHoldUsable(bool hit, bool stunRefused, bool mezRefused) => hit ? !stunRefused : !mezRefused;

        /// <summary>What a raider does about the illusions (pure): <c>Illusion</c> (hit its party's), <c>Home</c> (Aidon is out of
        /// his home: lead him back), <c>Boss</c> (burn Aidon). Tanks stay on Aidon (taunt, #860); a party that keeps the last
        /// illusion held burns Aidon.</summary>
        public static string IllusionDutyChoice(bool isTank, bool hasIllusion, bool kept, bool aidonOutsideHome) =>
            !isTank && hasIllusion && !kept ? "Illusion" : aidonOutsideHome ? "Home" : "Boss";

        /// <summary>The party member that holds the illusion (pure): the best hold, then the lowest id; -1 for none.</summary>
        public static int ChooseIllusionHolder(IEnumerable<(int Id, int Rank)> members) =>
            members.Where(m => m.Rank >= 0).OrderBy(m => m.Rank).ThenBy(m => m.Id).Select(m => m.Id).DefaultIfEmpty(-1).First();

        private sealed class DutyState
        {
            public long Tick;
            public Dictionary<int, int> Map = new();                    // illusion object id -> party id
            public Dictionary<int, DutyParty> Parties = new();
            public Dictionary<int, GameBot> Leaders = new();
            public int Kept = -1;                                       // object id of the kept last illusion, or -1
        }

        /// <summary>The rule's <see cref="DungeonRule.LeaveAlive"/>: <paramref name="npc"/> is the last illusion, kept held.</summary>
        private static bool IsKeptIllusion(GameNPC npc)
        {
            if (npc == null || !Present(npc)) return false;
            long now = GameLoop.GameLoopTime;
            lock (DutyStates)
                foreach (DutyState state in DutyStates.Values)
                    if (state.Kept == npc.ObjectID && now - state.Tick < 5_000) return true;
            return false;
        }

        public static void ResetIllusionDutyForTests()
        {
            lock (DutyStates) DutyStates.Clear();
        }

        private static readonly Dictionary<GameNPC, DutyState> DutyStates = new();

        private static AidonTheArchwizard AidonOf(GameNPC target, IReadOnlyList<GameNPC> live) =>
            (target as AidonTheArchwizard ?? (live == null ? null : RequiredAddOwner(target, live) as AidonTheArchwizard));

        /// <summary>The raid's parties near Aidon, as <see cref="DutyParty"/>s, with a member of each (for its name).</summary>
        private static Dictionary<int, (DutyParty Party, GameBot Leader, GameBot Mezzer)> DutyPartiesNear(GameNPC aidon, IReadOnlyList<GameNPC> around)
        {
            var groups = new Dictionary<int, List<GameBot>>();
            foreach (GameBot b in (around ?? []).OfType<GameBot>())
            {
                if (!b.IsAlive || !b.IsAutonomousWorldBot || b.IsPlayerLedGroup || b.CurrentRegionID != aidon.CurrentRegionID ||
                    !aidon.IsWithinRadius(b, IllusionDutyReach))
                    continue;
                int id = PartyIndex(b);
                if (!groups.TryGetValue(id, out var list)) groups[id] = list = new List<GameBot>();
                list.Add(b);
            }
            var result = new Dictionary<int, (DutyParty, GameBot, GameBot)>();
            foreach (var (id, list) in groups)
            {
                Vector3 at = new(list.Average(b => (float)b.X), list.Average(b => (float)b.Y), list.Average(b => (float)b.Z));
                GameBot mezzer = list.FirstOrDefault(b => IllusionHoldSpell(b, false) != null);
                bool control = mezzer != null || list.Any(b => IllusionHoldSpell(b, true) != null);
                result[id] = (new DutyParty(id, at, list.Count, control, mezzer != null), list.FirstOrDefault(b => b.Group?.LivingLeader == b) ?? list[0], mezzer);
            }
            return result;
        }

        /// <summary>The server would refuse <paramref name="spell"/> on <paramref name="illusion"/> now (its immunity, or enraged).</summary>
        private static bool IllusionHoldRefused(GameBot bot, GameNPC illusion, Spell spell, bool hit) =>
            !IllusionHoldUsable(hit, hit && CrowdControlImmunity.StunRefused(bot, illusion, spell.Duration, stillStunnedCounts: false),
                !hit && !illusion.IsMezzed && CrowdControlImmunity.MezRefused(bot, illusion, spell.Duration, out _, stillMezzedCounts: false));

        private static Spell IllusionHoldSpell(GameBot bot, bool hit) =>
            (bot.Spells ?? []).Where(s => s != null && s.Level <= bot.Level && HoldRank(s) >= 0 && IllusionHoldRank(HoldRank(s), hit) >= 0)
                .OrderBy(s => 0).ThenByDescending(s => s.Duration).ThenByDescending(s => s.Level).FirstOrDefault();

        /// <summary>The duty of every living illusion of <paramref name="aidon"/> now, worked out at most once a second.</summary>
        private static DutyState DutyFor(GameNPC aidon, GameNPC[] illusions, long now)
        {
            DutyState state;
            lock (DutyStates)
            {
                if (DutyStates.TryGetValue(aidon, out state) && now - state.Tick < 1_000) return state;
            }
            IReadOnlyList<GameNPC> around = Nearby(aidon);
            var parties = DutyPartiesNear(aidon, around);
            Dictionary<int, int> map = AssignIllusionDuty(
                illusions.Select(i => new DutyIllusion(i.ObjectID, new Vector3(i.X, i.Y, i.Z))).ToList(),
                parties.Values.Select(p => p.Party).ToList(), state?.Map, MaxDutyParties(parties.Count));
            var fresh = new DutyState
            {
                Tick = now, Map = map, Parties = parties.ToDictionary(p => p.Key, p => p.Value.Party),
                Leaders = parties.ToDictionary(p => p.Key, p => p.Value.Leader),
            };
            // The last illusion is kept only while its party can mesmerize it and the server would not refuse that.
            if (illusions.Length == 1 && map.TryGetValue(illusions[0].ObjectID, out int keeper) && parties.TryGetValue(keeper, out var kp) &&
                kp.Mezzer != null && IllusionHoldSpell(kp.Mezzer, false) is { } mez)
                fresh.Kept = KeepLastIllusion(1, kp.Party.CanMez, IllusionHoldRefused(kp.Mezzer, illusions[0], mez, false)) ? illusions[0].ObjectID : -1;
            if (Probing) return fresh;
            DutyState was;
            lock (DutyStates)
            {
                // Another brain turn may have worked it out meanwhile: its answer stands and it wrote the rows.
                if (DutyStates.TryGetValue(aidon, out was) && was.Tick >= now) return was;
                if (DutyStates.Count > 16) DutyStates.Clear();
                DutyStates[aidon] = fresh;
            }
            foreach (GameNPC illusion in illusions)
            {
                if (!map.TryGetValue(illusion.ObjectID, out int party) || was != null && was.Map.TryGetValue(illusion.ObjectID, out int prior) && prior == party)
                    continue;
                DutyParty p = fresh.Parties[party];
                if (Log.IsInfoEnabled)
                    Log.Info($"RAID_ILLUSION_DUTY illusion={illusion.GetType().Name} leader=\"{fresh.Leaders[party]?.Name}\" party={p.Id} size={p.Alive} " +
                             $"controlled={(p.CanControl ? "yes" : "no")} kept={(fresh.Kept == illusion.ObjectID ? "yes" : "no")} living={illusions.Length}");
            }
            return fresh;
        }

        /// <summary>The illusion this raider's party has on duty (the nearest when it has several), or null.</summary>
        private static GameNPC MyIllusion(GameLiving raider, GameNPC[] illusions, DutyState duty) =>
            illusions.Where(i => duty.Map.TryGetValue(i.ObjectID, out int p) && p == PartyIndex(raider))
                .OrderBy(i => raider.GetDistanceTo(i)).FirstOrDefault();

        private static Advice? IllusionDutyAdvice(RuleContext c)
        {
            GameLiving raider = c.Raider;
            AidonTheArchwizard aidon = AidonOf(c.Target, c.Live);
            if (aidon == null || !Present(aidon) || raider is not GameBot) return null;
            GameNPC[] illusions = LiveRequiredAdds(aidon, Nearby(aidon));
            if (illusions.Length == 0) return null;
            DutyState duty = DutyFor(aidon, illusions, c.Now);
            GameNPC mine = IsTankLiving(raider) ? null : MyIllusion(raider, illusions, duty); // tanks stay on Aidon (taunt, #860)
            bool kept = mine != null && duty.Kept == mine.ObjectID;
            switch (IllusionDutyChoice(mine == null, mine != null, kept, OutsideHome(aidon)))
            {
                case "Illusion":
                    return new(BotAction.Retarget, mine, null, $"illusion-duty: \"{mine.Name}\" ({illusions.Length} live) is this party's");
                case "Home":
                    return HomeAdviceFor(raider, aidon, "illusion duty");
                default:
                    return new(BotAction.Retarget, aidon, null,
                        kept ? "illusion-duty: the last illusion is kept mesmerized; burn Aidon" : "illusion-duty: burn Aidon");
            }
        }

        /// <summary>
        /// The duty party's holder keeps its illusion held (the existing add-control cast, BotBrain.HoldForEncounter, which logs
        /// BOT_ADD_CONTROL): one holder per party, a stun while its party hits the illusion and a mesmerize while it is kept
        /// (<see cref="IllusionHoldRank"/>), cast again before the hold ends, walking into range first; never into an immunity
        /// the server would refuse (<see cref="IllusionHoldRefused"/>).
        /// </summary>
        private static bool IllusionHold(GameBot bot, GameNPC target, IReadOnlyList<GameNPC> live)
        {
            if (bot == null || !bot.IsAlive || bot.IsPlayerLedGroup) return false;
            AidonTheArchwizard aidon = AidonOf(target, live);
            if (aidon == null || !Present(aidon)) return false;
            GameNPC[] illusions = LiveRequiredAdds(aidon, Nearby(aidon));
            if (illusions.Length == 0) return false;
            DutyState duty = DutyFor(aidon, illusions, GameLoop.GameLoopTime);
            int me = PartyIndex(bot);
            GameNPC illusion = illusions.Where(i => duty.Map.TryGetValue(i.ObjectID, out int p) && p == me).OrderBy(i => bot.GetDistanceTo(i)).FirstOrDefault();
            if (illusion == null || !duty.Parties.TryGetValue(me, out DutyParty party) || !party.CanControl) return false;
            bool hit = duty.Kept != illusion.ObjectID;
            var members = (bot.Group?.GetMembersInTheGroup().OfType<GameBot>() ?? [bot])
                .Where(m => m.IsAlive && !m.IsCrowdControlled && m.CurrentRegionID == bot.CurrentRegionID && !m.IsIncapacitated)
                .Select(m => ((int)m.ObjectID, IllusionHoldSpell(m, hit) is { } hs ? IllusionHoldRank(HoldRank(hs), hit) : -1));
            if (ChooseIllusionHolder(members) != bot.ObjectID) return false;
            Spell spell = IllusionHoldSpell(bot, hit);
            if (spell == null) return false;
            // An illusion that refuses this hold now (its stun or mesmerize immunity, or enraged) is not cast at: the bot fights on
            // instead of spending its turns on casts the server negates.
            if (!bot.IsCasting && IllusionHoldRefused(bot, illusion, spell, hit)) return false;
            if (bot.IsCasting)
                return bot.castingComponent?.SpellHandler is { } cast && HoldRank(cast.Spell) >= 0 && cast.Target == illusion;
            if (!HoldDue(HeldMilliseconds(illusion, 1), spell.CastTime)) return false;
            if (!bot.IsWithinRadius(illusion, Math.Max(1, spell.CalculateEffectiveRange(bot))))
            {
                bot.PathTo(new Point3D(illusion.X, illusion.Y, illusion.Z), bot.MaxSpeed);
                return true;
            }
            return (bot.Brain as BotBrain)?.HoldForEncounter(illusion, spell) == true;
        }

        /// <summary>Tanks within this of Gildas that fight him are asked; the nearest taunts.</summary>
        public const int GildasTauntReach = 1_500;

        private static readonly Dictionary<GameNPC, (long Tick, GameLiving Tank)> GildasTauntPicks = new();

        /// <summary>
        /// Which raider takes Gildas over (pure): when his target is stunned, the nearest of <paramref name="tanks"/> (tanks
        /// fighting him) that is not that target and not stunned itself; null when his target is not stunned or none is left.
        /// </summary>
        public static GameLiving TakeOverFromStunned(GameLiving bossTarget, bool targetStunned,
            IEnumerable<(GameLiving Tank, float Distance, bool Stunned)> tanks) =>
            bossTarget == null || !targetStunned ? null
                : tanks.Where(t => t.Tank != null && t.Tank != bossTarget && !t.Stunned).OrderBy(t => t.Distance).Select(t => t.Tank)
                    .FirstOrDefault();

        /// <summary>
        /// Lord Gildas (Catacombs, Hall of the Corrupt; no period guide found for him: the plan is the script's). In his first
        /// stage he slams his target (a stun) whenever it has no stun and no stun immunity, and while it is stunned he moves
        /// behind it and back-styles with his two-hander at Strength 400 (LordGildasBrain.WalkBack). So the moment his target
        /// is stunned, the nearest other raid tank fighting him taunts him (taunt spell where its class has one, else its taunt
        /// style): his next swings go to a tank on its feet. Chosen once a second for the whole raid.
        /// </summary>
        private static void GildasTankTakesOver(GameBot bot, GameNPC gildas, IReadOnlyList<GameNPC> live)
        {
            if (bot == null || gildas is not LordGildas || !IsTankLiving(bot) || gildas.TargetObject is not GameLiving target) return;
            long now = GameLoop.GameLoopTime;
            GameLiving pick;
            lock (GildasTauntPicks)
            {
                if (GildasTauntPicks.TryGetValue(gildas, out var hit) && now - hit.Tick < 1_000) pick = hit.Tank;
                else
                {
                    pick = TakeOverFromStunned(target, target.IsStunned,
                        (live ?? []).OfType<GameBot>().Where(b => b.IsAlive && b.IsAutonomousWorldBot && b.Realm == bot.Realm &&
                                                                  b.TargetObject == gildas && IsTankLiving(b) && gildas.IsWithinRadius(b, GildasTauntReach))
                            .Select(b => ((GameLiving)b, (float)gildas.GetDistanceTo(b), b.IsStunned)));
                    if (GildasTauntPicks.Count > 32) GildasTauntPicks.Clear();
                    GildasTauntPicks[gildas] = (now, pick);
                }
            }
            if (pick == bot && bot.Brain is BotBrain brain) LogTaunt(bot, gildas, brain.TauntForEncounter(gildas));
        }
    }
}
