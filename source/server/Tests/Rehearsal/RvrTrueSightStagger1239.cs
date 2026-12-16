using System.Collections.Generic;
using System.Linq;
using DOL.GS.RealmAbilities;

namespace DOL.GS.Tests.Rehearsal
{
    /// <summary>
    /// #1239 (part of #1073), the real path: the archers' True Sight stagger through the real
    /// <see cref="AutonomousBotRealmAbilities.UseActives"/> on real gamebots of one group in the rehearsal world
    /// (<see cref="RvrFightWorld"/>), with the plan published in the group's state as the runtime publishes it. The group is a
    /// Warrior, <c>archers</c> Hunters (member order: the Warrior, then the Hunters as numbered) and one enemy that has struck the
    /// Warrior: an Infiltrator (an assassin seen) or a Warrior (no assassin). Tests only.
    /// </summary>
    public sealed class TrueSightStagger1239 : System.IDisposable
    {
        private const ushort RegionId = RvrFightRehearsal.FrontierRegion, ZoneId = RvrFightRehearsal.FrontierZone;
        private static readonly IReadOnlyDictionary<string, object> AreaBoard = new Dictionary<string, object> { ["rvr_board_from_contacts"] = false };

        public RvrFightWorld World { get; }
        public Region Region { get; }
        public GameBot[] Archers { get; }
        public GameBot Mate { get; }
        public GameBot Foe { get; }
        public Group Group { get; }
        private readonly RvrCounterPlan _plan;

        public TrueSightStagger1239(int seed, int archers, RvrCounterPlan plan, bool assassin)
        {
            World = new RvrFightWorld(seed, AreaBoard);
            _plan = plan;
            Region = World.AddRegion(RegionId, ZoneId, "Hadrian's Wall flat stand-in (rehearsal)");
            Mate = World.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 50, "TsMate");
            Foe = World.NewBot(eRealm.Albion, assassin ? eCharacterClass.Infiltrator : eCharacterClass.Warrior, 50, "TsFoe");
            Archers = Enumerable.Range(0, archers).Select(i => World.NewBot(eRealm.Midgard, eCharacterClass.Hunter, 50, "TsArcher" + i)).ToArray();
            World.Place(Mate, Region, 60_300, 60_000, 0, 1024);
            for (int i = 0; i < Archers.Length; i++)
                World.Place(Archers[i], Region, 60_000, 60_000 + i * 60, 0, 1024);
            World.Place(Foe, Region, 61_200, 60_000, 0, 3072);
            var members = new List<GameLiving> { Mate };
            members.AddRange(Archers);
            Group = World.Form(members);
            foreach (GameBot bot in members.OfType<GameBot>().Append(Foe))
                bot.Brain?.Stop();
            new RvrFightActives().Grant(Archers);
            World.Run(1.1);
        }

        /// <summary>One member's realm-active turn: the enemy's blow on the Warrior is fresh, the plan is published, the board is built, then <see cref="AutonomousBotRealmAbilities.UseActives"/> runs.</summary>
        public void Look(GameBot archer)
        {
            Prime(archer);
            AutonomousBotRealmAbilities.UseActives(archer);
        }

        /// <summary>The first half of <see cref="Look"/>: the blow, the published plan and the group's board as <paramref name="archer"/> sees it; no realm-active turn.</summary>
        public RvrFightBoard Prime(GameBot archer)
        {
            Mate.OnAttackedByEnemy(new AttackData
            {
                Attacker = Foe, Target = Mate, AttackType = AttackData.eAttackType.MeleeOneHand,
                AttackResult = eAttackResult.HitUnstyled, Damage = 1, Interval = 3_000,
            });
            if (_plan != null)
            {
                long at = World.Now;
                RvrFightBoards.UpdateState(Group, state => state with { Counter = new RvrCounterRead(_plan, RvrBuildSeen.None, at) });
            }
            return RvrFightBoards.Get(archer);
        }

        /// <summary>The realm-active turns of the archers in the order given, all in the same second.</summary>
        public void LookTogether(params int[] who)
        {
            foreach (int i in who)
                Look(Archers[i]);
            World.Run(0.3);
        }

        public bool Running(int archer) => Archers[archer].effectListComponent.ContainsEffectForEffectType(eEffect.TrueSight);

        public int RunningCount() => Archers.Count(a => a.effectListComponent.ContainsEffectForEffectType(eEffect.TrueSight));

        public long TimerMs(int archer) =>
            Archers[archer].GetAbility(RvrRealmActives.TrueSight) is TimedRealmAbility ts ? Archers[archer].GetSkillDisabledDuration(ts) : -1;

        /// <summary>Takes the running effect off, as its 60 s ending does (its 30-minute timer stays).</summary>
        public void EndEffect(int archer)
        {
            EffectListService.TryCancelFirstEffectOfTypeOnTarget(Archers[archer], eEffect.TrueSight);
            World.Run(0.3);
        }

        /// <summary>Lets a second and a bit pass, so each member's once-a-second throttle is open again.</summary>
        public void NextSecond() => World.Run(1.1);

        public int Errors => World.ServiceErrors;

        public void Dispose() => World.Dispose();
    }
}
