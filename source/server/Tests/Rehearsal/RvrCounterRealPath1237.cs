using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using DOL.AI.Brain;
using DOL.GS.RealmAbilities;

namespace DOL.GS.Tests.Rehearsal
{
    /// <summary>
    /// #1237 (part of #1073), the real path: the counter plan's back-line spread, peel radius and True Sight, through the
    /// brain's own hooks and the real <see cref="AutonomousBotRealmAbilities.UseActives"/> on real gamebots in the rehearsal
    /// world (<see cref="RvrFightWorld"/>), with the plan published in the group's state as the runtime publishes it. Tests only.
    /// </summary>
    public static class RvrCounterRealPath1237
    {
        private const ushort RegionId = RvrFightRehearsal.FrontierRegion, ZoneId = RvrFightRehearsal.FrontierZone;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        /// <summary>The board lists every enemy in the area (the groups here have not perceived anyone: their brains are stopped).</summary>
        private static readonly IReadOnlyDictionary<string, object> AreaBoard = new Dictionary<string, object> { ["rvr_board_from_contacts"] = false };

        private static void Hit(GameLiving attacker, GameLiving victim, int damage) => victim.OnAttackedByEnemy(new AttackData
        {
            Attacker = attacker, Target = victim, AttackType = AttackData.eAttackType.MeleeOneHand,
            AttackResult = eAttackResult.HitUnstyled, Damage = damage, Interval = 3_000,
        });

        private static void Publish(RvrFightWorld world, GameBot member, RvrCounterPlan plan)
        {
            if (plan == null)
                return;
            long at = world.Now;
            RvrFightBoards.UpdateState(member.Group, state => state with { Counter = new RvrCounterRead(plan, RvrBuildSeen.None, at) });
        }

        private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner);

        // ---- True Sight ---------------------------------------------------------------------------------------------------------

        /// <summary>What a group's archer did with True Sight: on after the first look, its timer, on again after the effect was taken off and a second look.</summary>
        public sealed record TrueSightResult(bool HasAbility, bool OnFirst, long TimerMs, bool OnSecond, int Errors);

        /// <summary>
        /// A Midgard group (a Hunter, or a Healer when <paramref name="archer"/> is false, and a Warrior) with one enemy Warrior
        /// that has struck the Warrior (no assassin anywhere). <paramref name="plan"/> is published in the group's state (null:
        /// nothing). The first member's realm-active turn runs twice, a second apart, the True Sight effect taken off between.
        /// </summary>
        public static TrueSightResult TrueSight(int seed, RvrCounterPlan plan, bool archer)
        {
            using var world = new RvrFightWorld(seed);
            Region region = world.AddRegion(RegionId, ZoneId, "Hadrian's Wall flat stand-in (rehearsal)");
            GameBot first = world.NewBot(eRealm.Midgard, archer ? eCharacterClass.Hunter : eCharacterClass.Healer, 50, "SFirst");
            GameBot mate = world.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 50, "SMate");
            GameBot foe = world.NewBot(eRealm.Albion, eCharacterClass.Warrior, 50, "SFoe");
            world.Place(first, region, 60_000, 60_000, 0, 1024);
            world.Place(mate, region, 60_300, 60_000, 0, 1024);
            world.Place(foe, region, 61_200, 60_000, 0, 3072);
            world.Form(new List<GameLiving> { first, mate });
            foreach (GameBot bot in new[] { first, mate, foe })
                bot.Brain?.Stop();
            new RvrFightActives().Grant(new[] { first });
            var ts = first.GetAbility(RvrRealmActives.TrueSight) as TimedRealmAbility;
            Hit(foe, mate, 1);
            world.Run(1.1);
            Publish(world, first, plan);
            RvrFightBoards.Get(first);
            AutonomousBotRealmAbilities.UseActives(first);
            world.Run(0.3);
            bool onFirst = first.effectListComponent.ContainsEffectForEffectType(eEffect.TrueSight);
            long timer = ts != null ? first.GetSkillDisabledDuration(ts) : 0;
            if (onFirst)
            {
                EffectListService.TryCancelFirstEffectOfTypeOnTarget(first, eEffect.TrueSight);
                world.Run(0.3);
            }
            world.Run(1.1);
            RvrFightBoards.Get(first);
            AutonomousBotRealmAbilities.UseActives(first);
            world.Run(0.3);
            bool onSecond = first.effectListComponent.ContainsEffectForEffectType(eEffect.TrueSight);
            return new TrueSightResult(ts != null, onFirst, timer, onSecond, world.ServiceErrors);
        }

        // ---- the peel -------------------------------------------------------------------------------------------------------------

        /// <summary>The tank's protection target and the board key of the attacker its peel turn picked (0: nobody), on a turn where he did not over-extend.</summary>
        public sealed record PeelResult(bool Found, GameLiving Foe, GameLiving ProtectionTarget, long PeelAttackerKey, bool ProtectionAnswered,
            bool PeelAnswered, int Errors, long FoeKey = 0);

        /// <summary>
        /// A Midgard Warrior (Guard, Protect, Intercept) with a Healer to guard and a Spiritmaster, and an enemy Mercenary
        /// <paramref name="distance"/> from the Healer, not attacking anyone. The tank targets him. <paramref name="plan"/> is
        /// published (null: nothing). The brain's two hooks, <see cref="BotBrain.RvrTacticsProtectionTarget"/> and
        /// <see cref="BotBrain.RvrTacticsPeel"/>, run on the first turn (a few windows on) where the tank is not over-extended.
        /// </summary>
        public static PeelResult Peel(int seed, RvrCounterPlan plan, int distance)
        {
            using var world = new RvrFightWorld(seed, AreaBoard);
            Region region = world.AddRegion(RegionId, ZoneId, "Hadrian's Wall flat stand-in (rehearsal)");
            GameBot tank = world.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 50, "PTank");
            GameBot healer = world.NewBot(eRealm.Midgard, eCharacterClass.Healer, 50, "PHealer");
            GameBot caster = world.NewBot(eRealm.Midgard, eCharacterClass.Spiritmaster, 50, "PCaster");
            GameBot foe = world.NewBot(eRealm.Albion, eCharacterClass.Mercenary, 50, "PFoe");
            foreach (string key in new[] { Abilities.Guard, Abilities.Protect, Abilities.Intercept })
                if (!tank.HasAbility(key))
                    tank.AddAbility(SkillBase.GetAbility(key, 1), false);
            world.Place(tank, region, 60_150, 60_000, 0, 1024);
            world.Place(healer, region, 60_000, 60_000, 0, 1024);
            world.Place(caster, region, 59_800, 60_000, 0, 1024);
            world.Place(foe, region, 60_000, 60_000 + distance, 0, 3072);
            world.Form(new List<GameLiving> { tank, healer, caster });
            foreach (GameBot bot in new[] { tank, healer, caster, foe })
                bot.Brain?.Stop();
            var brain = (BotBrain)tank.Brain;
            MethodInfo overExtended = typeof(BotBrain).GetMethod("RvrPeelOverExtended", Private)!;
            for (int window = 0; window < 10; window++)
            {
                world.Run(21);
                tank.TargetObject = foe;
                Publish(world, tank, plan);
                RvrFightBoard board = RvrFightBoards.Get(tank);
                if (board?.Plan == null || (bool)overExtended.Invoke(brain, [board.Plan, world.Now]))
                    continue;
                typeof(BotBrain).GetField("_rvrPeelAttackerKey", Private)!.SetValue(brain, 0L);
                bool protection = brain.RvrTacticsProtectionTarget(out GameLiving target);
                bool peel = brain.RvrTacticsPeel();
                return new PeelResult(true, foe, target, Field<long>(brain, "_rvrPeelAttackerKey"), protection, peel, world.ServiceErrors, RvrPartyKey.TargetKey(foe));
            }
            return new PeelResult(false, foe, null, 0L, false, false, world.ServiceErrors);
        }

        // ---- the spread -------------------------------------------------------------------------------------------------------------

        /// <summary>Whether a back-liner 340 from another, in contact, decided to move for its place (a walk is due).</summary>
        public sealed record SpreadResult(bool Placed, float Distance, bool FirstTurn, bool SecondTurn, bool WantsToMove, int Errors, string Diag = "");

        /// <summary>
        /// A Midgard group of a Warrior, a Savage and two casters (a Runemaster and a Spiritmaster) in contact with an enemy Wizard
        /// that targets the Warrior. The casters are put 340 apart, off their places (so a walk is for the spread, not for the
        /// place). <paramref name="plan"/> is published (null: nothing). The Spiritmaster's real <see cref="BotBrain.TryRvrTacticsMove"/>
        /// runs once.
        /// </summary>
        public static SpreadResult Spread(int seed, RvrCounterPlan plan)
        {
            using var world = new RvrFightWorld(seed, AreaBoard);
            Region region = world.AddRegion(RegionId, ZoneId, "Hadrian's Wall flat stand-in (rehearsal)");
            GameBot tank = world.NewBot(eRealm.Midgard, eCharacterClass.Warrior, 50, "WTank");
            GameBot savage = world.NewBot(eRealm.Midgard, eCharacterClass.Savage, 50, "WSavage");
            GameBot a = world.NewBot(eRealm.Midgard, eCharacterClass.Runemaster, 50, "WCasterA");
            GameBot b = world.NewBot(eRealm.Midgard, eCharacterClass.Spiritmaster, 50, "WCasterB");
            GameBot foe = world.NewBot(eRealm.Albion, eCharacterClass.Wizard, 50, "WFoe");
            world.Place(tank, region, 60_150, 60_060, 0, 1024);
            world.Place(savage, region, 60_150, 59_940, 0, 1024);
            world.Place(a, region, 59_700, 60_000, 0, 1024);
            world.Place(b, region, 59_700, 60_400, 0, 1024);
            world.Place(foe, region, 61_500, 60_000, 0, 3072);
            world.Form(new List<GameLiving> { tank, savage, a, b });
            foreach (GameBot bot in new[] { tank, savage, a, b, foe })
                bot.Brain?.Stop();
            foe.TargetObject = tank;
            world.Run(1.1);
            Publish(world, b, plan);

            // where the layout (the plan's spread) puts the two casters, from the group's own board
            RvrFightBoard board = RvrFightBoards.Get(b);
            if (board?.EnemyCentroid == null)
                return new SpreadResult(false, 0, false, false, false, world.ServiceErrors);
            var placed = new List<RvrPositioning.Placed>();
            foreach (RvrCombatant member in board.Members.Where(m => !m.IsPet && m.Living != null))
            {
                RvrStand stand = RvrPositioning.StandFor(member.Role, member.Class);
                placed.Add(new RvrPositioning.Placed(member, stand, null, BotBrain.RvrPlacedReach(member, stand)));
            }
            Vector2 enemy = new(board.EnemyCentroid.Value.X, board.EnemyCentroid.Value.Y);
            var slots = RvrPositioning.Layout(placed, enemy, board.Plan.SkillTier, false, world.Now, errors: false, heldSpread: 450);
            RvrSlot slotA = slots.First(s => ReferenceEquals(s.Member, a)), slotB = slots.First(s => ReferenceEquals(s.Member, b));
            Vector2 middle = (slotA.Spot + slotB.Spot) / 2;
            Vector2 across = Vector2.Normalize(slotA.Spot - slotB.Spot);
            Vector2 away = Vector2.Normalize(middle - enemy);
            Vector2 at = middle + across * 170 + away * 200, bt = middle - across * 170 + away * 200;
            a.MoveTo(region.ID, (int)at.X, (int)at.Y, 0, 1024);
            b.MoveTo(region.ID, (int)bt.X, (int)bt.Y, 0, 1024);
            world.Run(1.1);
            Publish(world, b, plan);
            float distance = a.GetDistanceTo(b);

            var brain = (BotBrain)b.Brain;
            bool first = brain.TryRvrTacticsMove(foe);
            // the rehearsal's flat stand-in navmesh cannot prove a walk (the proof needs the real mesh's grounded move), so a walk
            // never starts here; the brain's decision to move is what the turn stored: a due time for the walk, set only when
            // the member stands wrong (NeedsMove) and cleared when it stands right
            bool wantsToMove = Field<long>(brain, "_rvrPlaceDueAt") != 0;
            bool second = false;
            bool walking = wantsToMove;
            RvrFightBoard now = RvrFightBoards.Get(b);
            var all = new List<RvrPositioning.Placed>();
            foreach (RvrCombatant member in now.Members.Where(m => !m.IsPet && m.Living != null))
            {
                RvrStand stand = RvrPositioning.StandFor(member.Role, member.Class);
                all.Add(new RvrPositioning.Placed(member, stand, null, BotBrain.RvrPlacedReach(member, stand)));
            }
            Vector2 enemyNow = new(now.EnemyCentroid.Value.X, now.EnemyCentroid.Value.Y);
            var positions = all.Select(p => (RvrPeelPlan.At(p.Member), p.Stand)).ToList();
            Vector2? line = RvrPositioning.Line(positions);
            double front = RvrPositioning.Bearing(line ?? Vector2.Zero, enemyNow);
            var held = RvrPositioning.Layout(all, enemyNow, now.Plan.SkillTier, false, world.Now, heldSpread: 450);
            RvrSlot mineHeld = held.First(s => ReferenceEquals(s.Member, b));
            var other = new List<(Vector2, bool)> { (new Vector2(a.X, a.Y), false) };
            Vector2 self = new(b.X, b.Y);
            string diag = $"stance={now.Plan.Stance} tier={now.Plan.SkillTier} contact={now.InContact} enemies={now.Enemies.Length} counter={now.State.Counter.Plan.Source} " +
                          $"stand={mineHeld.Stand} error={mineHeld.Error} toSlot={Vector2.Distance(self, mineHeld.Spot):0} line={(line.HasValue ? "y" : "n")} " +
                          $"ahead={(line.HasValue ? RvrPositioning.Ahead(self, line.Value, front) : 0):0} " +
                          $"needs0={RvrPositioning.NeedsMove(self, mineHeld, line, front, false, other, 0)} needs450={RvrPositioning.NeedsMove(self, mineHeld, line, front, false, other, 450)} " +
                          $"dueAt={Field<long>(brain, "_rvrPlaceDueAt")} next={Field<long>(brain, "_rvrPlaceNextCheck")} now={world.Now} applies={brain.RvrTacticsActive()} " +
                          $"casting={b.IsCasting} speed={b.MaxSpeed} A=({a.X},{a.Y}) B=({b.X},{b.Y}) line={line} enemy={enemyNow} spotB={mineHeld.Spot} planned=({at},{bt}) slotA0={slotA.Spot} slotB0={slotB.Spot} front={front:0.00}";
            return new SpreadResult(true, distance, first, second, walking, world.ServiceErrors, diag);
        }
    }
}
