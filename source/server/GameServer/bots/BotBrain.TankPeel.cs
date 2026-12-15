using System;
using System.Collections.Generic;
using System.Linq;
using DOL.GS;
using DOL.GS.SkillHandler;
using DOL.GS.Styles;

namespace DOL.AI.Brain
{
    /// <summary>
    /// Tanks use Protect, Guard and Intercept as players do (owner 2026-10-29: bots only ever taunted). In a group fight,
    /// once a second: Protect sits on the group's healer (or the squishy member being hit), so the monsters' anger at it
    /// goes to the tank; Guard, only with a shield in use, covers the squishiest member a monster is hitting in melee
    /// (otherwise the healer); Intercept, on its one-minute reuse, takes the blows for a squishy member below half health
    /// being hit next to the tank. The existing priority taunt still pulls monsters off group members.
    /// Open-field RvR (1.2 work package 3, rvr_bot_peel): in a bot-only group's fight against players or bots the peel
    /// reads the fight boards instead, so an enemy player or bot hitting a healer or caster counts (see
    /// <see cref="TryRvrPeel"/>), and each shield tank works for the charge the group's plan named.
    /// </summary>
    public partial class BotBrain
    {
        private long _nextTankPeelTick;
        public const int InterceptHealthPercent = 50;

        private void MaintainTankPeel()
        {
            if (RvrTacticsPeel()) return;
            if (TryCompanionRvrPeel()) return;
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (bot?.Group == null || bot.Group.MemberCount < 2 || !bot.IsAlive || bot.IsIncapacitated || now < _nextTankPeelTick)
                return;
            _nextTankPeelTick = now + 1_000;
            bool guard = bot.HasAbility(Abilities.Guard), protect = bot.HasAbility(Abilities.Protect),
                intercept = bot.HasAbility(Abilities.Intercept);
            if (!guard && !protect && !intercept)
                return;
            PeelSquishies(bot, guard, protect, intercept, BeingHitInMelee);
        }

        /// <summary>Today's peel: Protect on the healer, Guard and Intercept for the squishiest member being hit.</summary>
        private void PeelSquishies(GameBot bot, bool guard, bool protect, bool intercept, Func<GameLiving, bool> beingHit)
        {
            // #828 step 3 (Q131 = B): in an autonomous raid fight, Protect goes on the raid healer the boss is on, else the
            // raid healer nearest him, in any party of the raid (the main tank takes the one he is on); none when the boss's
            // tactic bars this tank from holding him (RaidProtect). Otherwise today's choice below. Decided before the party check: a raid tank whose own party has
            // no healer still covers the raid's.
            RaidProtect.Kind raidProtect = RaidProtect.Kind.None;
            if (protect)
            {
                RaidProtect.Choice raid = RaidProtect.ChooseFor(bot, GameLoop.GameLoopTime);
                raidProtect = raid.Kind;
                if (raid.Kind == RaidProtect.Kind.Withhold)
                    RaidProtect.EndOwn(bot);
                else if (raid.Kind == RaidProtect.Kind.Protect && raid.Take)
                    RaidProtect.Take(bot, raid.Target);
                else if (raid.Kind == RaidProtect.Kind.Protect)
                    Apply(eEffect.Protect, raid.Target);
            }

            GameLiving[] squishies = bot.Group.GetMembersInTheGroup()
                .Where(member => member != null && member != bot && member.IsAlive &&
                    member.CurrentRegion == bot.CurrentRegion && bot.IsWithinRadius(member, ProtectAbilityHandler.PROTECT_DISTANCE) &&
                    PeelClass(member) is eCharacterClass characterClass && BotPartyRoles.For(characterClass) != BotPartyRole.Tank)
                .ToArray();
            if (squishies.Length == 0)
                return;
            GameLiving threatened = squishies.Where(beingHit).OrderBy(member => member.HealthPercent).FirstOrDefault();
            GameLiving healer = squishies.FirstOrDefault(member =>
                PeelClass(member) is eCharacterClass characterClass && BotPartyRoles.IsHealingClass(characterClass));

            if (protect && raidProtect == RaidProtect.Kind.None && (healer ?? threatened) is GameLiving protectTarget)
                Apply(eEffect.Protect, protectTarget);
            // #569 step 7: Guard blocks only within 256 of the guarded member, so it goes on a member in
            // reach: the one being hit first, then the healer, then another member being hit, then the most hurt. Only when
            // none is in reach does it fall back to the old choice (the tank never leaves its monster to stand by the healer).
            GameLiving guardTarget = BotWeaponSetPolicy.On
                ? squishies.Where(member => bot.IsWithinRadius(member, GuardAbilityHandler.GUARD_DISTANCE))
                      .OrderBy(member => member == threatened ? 0 : member == healer ? 1 : beingHit(member) ? 2 : 3)
                      .ThenBy(member => member.HealthPercent)
                      .FirstOrDefault() ?? threatened ?? healer
                : threatened ?? healer;
            if (guard && ShieldInUse(bot) && guardTarget != null)
                Apply(eEffect.Guard, guardTarget);
            if (intercept && threatened != null)
                TryIntercept(bot, threatened);
        }

        /// <summary>Intercept, on its one-minute reuse, for a member below half health next to the tank; true when used.</summary>
        private static bool TryIntercept(GameBot bot, GameLiving threatened)
        {
            if (threatened.HealthPercent >= InterceptHealthPercent ||
                !bot.IsWithinRadius(threatened, InterceptAbilityHandler.INTERCEPT_DISTANCE) ||
                bot.GetAbility(Abilities.Intercept) is not Ability interceptAbility || bot.GetSkillDisabledDuration(interceptAbility) > 0)
                return false;
            InterceptAbilityHandler.CheckExistingEffectsOnTarget(bot, threatened, false, out bool ours, out var other);
            if (ours || other != null)
                return false;
            InterceptAbilityHandler.CancelOurEffectThenAddOnTarget(bot, threatened);
            bot.DisableSkill(interceptAbility, InterceptAbilityHandler.REUSE_TIMER);
            return true;
        }

        /// <summary>Puts our Guard or Protect on <paramref name="target"/>; true when it was newly put on.</summary>
        private bool Apply(eEffect kind, GameLiving target)
        {
            if (kind == eEffect.Guard)
            {
                GuardAbilityHandler.CheckExistingEffectsOnTarget(Body, target, false, out bool ours, out var other);
                if (ours || other != null)
                    return false;
                GuardAbilityHandler.CancelOurEffectThenAddOnTarget(Body, target);
                return true;
            }
            else
            {
                ProtectAbilityHandler.CheckExistingEffectsOnTarget(Body, target, false, out bool ours, out var other);
                if (ours || other != null)
                    return false;
                ProtectAbilityHandler.CancelOurEffectThenAddOnTarget(Body, target);
                return true;
            }
        }

        private static eCharacterClass? PeelClass(GameLiving member) => member switch
        {
            GameBot { CharacterClass: not null } memberBot => (eCharacterClass)memberBot.CharacterClass.ID,
            GamePlayer { CharacterClass: not null } player => (eCharacterClass)player.CharacterClass.ID,
            _ => null,
        };

        // ---- #664 step 3a: the tank peel in the player's group (owner decision 125A) ------------------------------------

        private GameLiving _companionPeelAttacker, _companionPeelCharge;

        /// <summary>
        /// The player whose group's peel this bot runs (CompanionRvrPeel.Applies: bot_companion_rvr_engage, a #663 place, the
        /// bot joins the group's pick), or null: today's peel runs (switch off, PvE, an autonomous group, /bot hold or stay).
        /// The open-field tactics' bots never get one (they have no player), so the two peels never both run.
        /// </summary>
        private GamePlayer CompanionPeelLeader()
        {
            GameBot bot = BotBody;
            GamePlayer leader = bot == null ? null : CompanionRvrEngage.GroupLeader(bot);
            return leader != null && CompanionRvrPeel.Applies(CompanionRvrEngage.On, AutonomousWorldBotController.IsBattleground(leader),
                CompanionRvrEngage.Joins(bot, leader)) ? leader : null;
        }

        /// <summary>The enemies of the player's group as board records (CompanionRvrEngage.PeelEnemies: no area search).</summary>
        private static System.Collections.Immutable.ImmutableArray<RvrCombatant> CompanionPeelEnemies(GamePlayer leader)
        {
            List<GameLiving> enemies = CompanionRvrEngage.PeelEnemies(leader);
            var records = System.Collections.Immutable.ImmutableArray.CreateBuilder<RvrCombatant>(enemies.Count);
            foreach (GameLiving enemy in enemies)
                records.Add(RvrFightBoards.Snapshot(enemy, null, null));
            return records.ToImmutable();
        }

        /// <summary>Whom a member is for the peel order: the group's healer, a caster, the player, anyone else (125A).</summary>
        private static int CompanionVictimRank(GameLiving member, GamePlayer leader)
        {
            eCharacterClass? characterClass = PeelClass(member);
            bool healer = characterClass is eCharacterClass healing && BotPartyRoles.IsHealingClass(healing) &&
                BotPartyRoles.For(healing) != BotPartyRole.Tank;
            bool caster = characterClass is eCharacterClass casting && RvrRoles.For(casting) == RvrRole.Caster;
            return CompanionRvrPeel.VictimRank(healer, caster, member == leader);
        }

        /// <summary>
        /// #664 step 3a, the entry of MaintainTankPeel for a bot of the player's group in a #663 place: Protect on the
        /// group's healer, Guard and Intercept on the member actually being hit (healer before caster), and the slam on the
        /// attacker this tank pulled off (TryCompanionRvrProtectionTarget). Enemy-realm bots and their pets in melee reach
        /// count as hitting (RvrPeelPlan.HitInMelee on the group's enemy list), monsters as today (BeingHitInMelee). False
        /// for no opinion: today's peel runs.
        /// </summary>
        public bool TryCompanionRvrPeel()
        {
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (bot?.Group == null || bot.Group.MemberCount < 2 || !bot.IsAlive || bot.IsIncapacitated || bot.CurrentRegion == null ||
                now < _nextTankPeelTick)
                return false;
            bool guard = bot.HasAbility(Abilities.Guard), protect = bot.HasAbility(Abilities.Protect),
                intercept = bot.HasAbility(Abilities.Intercept);
            if (!guard && !protect && !intercept)
                return false;
            GamePlayer leader = CompanionPeelLeader();
            if (leader == null)
                return false;
            _nextTankPeelTick = now + 1_000;
            CompanionGuardChoice = null;
            System.Collections.Immutable.ImmutableArray<RvrCombatant> enemies = CompanionPeelEnemies(leader);
            bool BeingHit(GameLiving member) => RvrPeelPlan.HitInMelee(member, member.X, member.Y, enemies) || BeingHitInMelee(member);

            GameLiving[] squishies = bot.Group.GetMembersInTheGroup()
                .Where(member => member != null && member != bot && member.IsAlive &&
                    member.CurrentRegion == bot.CurrentRegion && bot.IsWithinRadius(member, ProtectAbilityHandler.PROTECT_DISTANCE) &&
                    PeelClass(member) is eCharacterClass characterClass && BotPartyRoles.For(characterClass) != BotPartyRole.Tank)
                .ToArray();
            if (squishies.Length == 0)
                return true;
            var candidates = new CompanionGuardCandidate[squishies.Length];
            for (int i = 0; i < squishies.Length; i++)
                candidates[i] = new CompanionGuardCandidate(CompanionVictimRank(squishies[i], leader), BeingHit(squishies[i]),
                    bot.IsWithinRadius(squishies[i], GuardAbilityHandler.GUARD_DISTANCE), squishies[i].HealthPercent);
            List<int> hit = CompanionRvrPeel.InterceptOrder(candidates);
            GameLiving healer = null;
            for (int i = 0; i < squishies.Length && healer == null; i++)
                if (candidates[i].VictimRank == CompanionRvrPeel.HealerRank)
                    healer = squishies[i];
            GameLiving attacker = _companionPeelAttacker?.IsAlive == true ? _companionPeelAttacker : null;
            // The row's attacker= for a charge: the enemy hitting that member in melee, not the tank's last peel (review of #935).
            GameLiving AttackerOn(GameLiving member) => RvrPeelPlan.MeleeAttackerOn(member, member.X, member.Y, enemies)?.Living;

            // Protect stays on the healer (or, with none, on the member most in need).
            if (protect && (healer ?? (hit.Count > 0 ? squishies[hit[0]] : null)) is GameLiving protectTarget &&
                Apply(eEffect.Protect, protectTarget))
                LogCompanionRvrPeel(protectTarget, AttackerOn(protectTarget), "protect", now);
            // Guard on the member being hit, healer before caster, in its 256 reach first (CompanionRvrPeel.GuardPick). This
            // replaces #569 step 7's BotWeaponSetPolicy choice in the player's group in the #663 places whatever that switch
            // says: the reach rule is part of GuardPick here (review of #935).
            int guardIndex = CompanionRvrPeel.GuardPick(candidates);
            CompanionGuardChoice = guardIndex >= 0 ? squishies[guardIndex] : null;
            if (guard && ShieldInUse(bot) && guardIndex >= 0 && Apply(eEffect.Guard, squishies[guardIndex]))
                LogCompanionRvrPeel(squishies[guardIndex], AttackerOn(squishies[guardIndex]), "guard", now);
            if (intercept)
                foreach (int i in hit)
                    if (TryIntercept(bot, squishies[i]))
                    {
                        LogCompanionRvrPeel(squishies[i], AttackerOn(squishies[i]), "intercept", now);
                        break;
                    }
            if (attacker != null && TryRvrSlam(attacker))
                LogCompanionRvrPeel(_companionPeelCharge, attacker, "slam", now);
            return true;
        }

        /// <summary>
        /// #664 step 3a, the entry of FindProtectionTarget for a tank of the player's group in a #663 place: the enemy-realm
        /// bot or pet to pull off a groupmate, in the order of owner decision 125A (the one on the group's healer, then on a
        /// caster, then on the player, then the nearest; the one swinging in melee before one only targeting), never a mezzed
        /// one and never one past the drop leash from the player (CompanionRvrEngage.Leash). <paramref name="target"/> is null
        /// when no enemy-realm foe is on a groupmate (a monster on one is still today's search). False for no opinion.
        /// </summary>
        public bool TryCompanionRvrProtectionTarget(out GameLiving target, out GamePlayer leader)
        {
            target = null;
            leader = null;
            if (!IsTankClass || BotBody?.Group == null || BotBody.Group.MemberCount < 2 || Body.CurrentRegion == null)
                return false;
            leader = CompanionPeelLeader();
            if (leader == null)
                return false;
            var members = new HashSet<GameLiving>();
            foreach (GameLiving member in Body.Group.GetMembersInTheGroup())
                if (member != null && member != Body && member.IsAlive && member.CurrentRegionID == Body.CurrentRegionID &&
                    Body.IsWithinRadius(member, GROUP_DEFENSE_ASSIST_RADIUS))
                    members.Add(member);
            _companionPeelAttacker = _companionPeelCharge = null;
            if (members.Count == 0)
                return true;
            System.Collections.Immutable.ImmutableArray<RvrCombatant> enemies = CompanionPeelEnemies(leader);
            int leash = CompanionRvrEngage.Leash(CompanionEngagementMode.PlayerDefensive(leader));
            var on = new List<RvrCombatant>(enemies.Length);
            var candidates = new List<CompanionPeelCandidate>(enemies.Length);
            // #664 step 3b: while choosing, this tank may weigh another class's pet on a groupmate (CompanionRvrPets.Peels).
            using CompanionRvrPets.PeelScope choosing = CompanionRvrPets.ChoosingPeel(BotBody);
            foreach (RvrCombatant enemy in enemies)
            {
                if (enemy.Target is not GameLiving victim || !members.Contains(victim) || !CanAggroTarget(enemy.Living))
                    continue;
                long dx = enemy.X - victim.X, dy = enemy.Y - victim.Y;
                bool inMelee = enemy.Fighting && (enemy.Control & (RvrControlState.Mezzed | RvrControlState.Stunned)) == 0 &&
                    dx * dx + dy * dy <= (long)RvrPeelPlan.MeleeReach * RvrPeelPlan.MeleeReach;
                on.Add(enemy);
                candidates.Add(new CompanionPeelCandidate(CompanionVictimRank(victim, leader), inMelee,
                    (enemy.Control & RvrControlState.Mezzed) != 0, (int)Body.GetDistanceTo(enemy.Living),
                    enemy.Living.CurrentRegionID == leader.CurrentRegionID ? (int)leader.GetDistanceTo(enemy.Living) : int.MaxValue));
            }
            int chosen = CompanionRvrPeel.Pick(candidates, leash);
            if (chosen < 0)
                return true;
            target = on[chosen].Living;
            _companionPeelAttacker = target;
            _companionPeelCharge = on[chosen].Target;
            LogCompanionRvrPeel(_companionPeelCharge, target, "peel", GameLoop.GameLoopTime);
            return true;
        }

        /// <summary>Whom this bot's Guard goes on in the player's group's peel (#664 step 3a; it is put on only with a shield
        /// in use), or null.</summary>
        public GameLiving CompanionGuardChoice { get; private set; }

        /// <summary>The enemy this tank last pulled off a groupmate in the player's group (#664 step 3a), or null.</summary>
        public GameLiving CompanionPeelAttacker => _companionPeelAttacker;

        /// <summary>RVR_PEEL with group=player: the player's group's peel (#664 step 3a), with the same rate limits.</summary>
        private void LogCompanionRvrPeel(GameLiving charge, GameLiving attacker, string action, long now)
        {
            if (!log.IsInfoEnabled)
                return;
            string key = $"{action}|{charge?.ObjectID}|{attacker?.ObjectID}";
            if (!RvrPositioning.ShouldLog(now, _rvrPeelLogAt, RvrPeelLogGapMilliseconds) ||
                key == _rvrPeelLogKey && !RvrPositioning.ShouldLog(now, _rvrPeelLogKeyAt, RvrPeelLogRepeatMilliseconds))
                return;
            _rvrPeelLogAt = now;
            _rvrPeelLogKey = key;
            _rvrPeelLogKeyAt = now;
            log.Info($"RVR_PEEL group=player region={Body.CurrentRegionID} protector=\"{Body.Name}\" " +
                     $"protected=\"{charge?.Name}\" protectedClass={PeelClass(charge)?.ToString() ?? "none"} " +
                     $"attacker=\"{attacker?.Name}\" attackerKind={RvrPlaceKind(attacker)} action={action} skill=player fight=-");
        }

        /// <summary>A monster in melee range is attacking this member.</summary>
        private static bool BeingHitInMelee(GameLiving member)
        {
            foreach (GameNPC npc in member.GetNPCsInRadius(400))
                if (npc.IsAlive && npc.TargetObject == member && (npc.IsAttacking || npc.InCombat) &&
                    npc.IsWithinRadius(member, npc.MeleeAttackRange + 50) && npc is not GameBot)
                    return true;
            return false;
        }

        private static bool ShieldInUse(GameBot bot) =>
            bot.ActiveWeaponSlot == eActiveWeaponSlot.Standard &&
            bot.Inventory?.GetItem(eInventorySlot.LeftHandWeapon) is { Object_Type: (int)eObjectType.Shield };

        // ---- open-field RvR: protect, peel and slam (1.2 work package 3, rvr_bot_peel) ------------------------------------

        /// <summary>RVR_PEEL: the same action on the same charge and attacker at most this often per tank ...</summary>
        public const long RvrPeelLogRepeatMilliseconds = 15_000;
        /// <summary>... and any RVR_PEEL line of one tank at most this often.</summary>
        public const long RvrPeelLogGapMilliseconds = 3_000;

        private string _rvrPeelLogKey;
        private long _rvrPeelLogKeyAt = long.MinValue / 2;
        private long _rvrPeelLogAt = long.MinValue / 2;
        /// <summary>The board key of the enemy the last open-field peel turn picked to pull off its charge (0: nobody); a key, never the game object. Read by the real-path tests.</summary>
        private long _rvrPeelAttackerKey;
        private GameLiving _rvrSlamTarget;
        private Style _rvrSlamStyle;

        /// <summary>A guard in a sticking mood: a shield tank with Guard, assigned a charge by the plan, not over-extended.</summary>
        private bool RvrPeelSticks(RvrFightPlan plan, long now, out GameLiving charge)
        {
            charge = RvrPeelPlan.ChargeOf(plan, Body);
            if (charge == null || !charge.IsAlive || charge.CurrentRegion != Body.CurrentRegion || BotBody == null ||
                !BotBody.HasAbility(Abilities.Guard) || !ShieldInUse(BotBody))
                return false;
            return !RvrPeelOverExtended(plan, now);
        }

        /// <summary>Whether this tank over-extends now (RvrPeelPlan.OverExtends, by the group's tier and his boldness).</summary>
        private bool RvrPeelOverExtended(RvrFightPlan plan, long now) =>
            RvrPeelPlan.OverExtends(plan?.SkillTier ?? RvrSkillTier.Average, RvrPeelBoldness(), BotBody?.DatabaseID ?? 0, now);

        private double RvrPeelBoldness() => AutonomousRvrPerception.Boldness(
            BotBody != null && AutonomousBotPersonality.Applies(BotBody) ? AutonomousBotPersonality.For(BotBody) : null);

        /// <summary>
        /// The peel in an open-field fight (called by <see cref="RvrTacticsPeel"/>, once a second like today's peel). The
        /// fight boards say who is hit in melee: the RvR board's enemies (players, bots, their pets) and the group's fight
        /// board (HitInMelee, from the attacker lists), so a player or bot hitting a healer or caster counts. A tank with a
        /// charge in the plan puts Protect and, with a shield, Guard on it, Intercepts for it below half health, and slams
        /// (a stun style queued, when its class has one usable now) the attacker it pulled off it; an over-extended tank
        /// (a tier error) leaves its charge. A tank with no charge runs today's peel with the same "hit in melee". False
        /// when the bot is not in such a fight (today's peel runs).
        /// </summary>
        private bool TryRvrPeel()
        {
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (bot?.Group == null || bot.Group.MemberCount < 2 || !bot.IsAlive || bot.IsIncapacitated || bot.CurrentRegion == null ||
                now < _nextTankPeelTick)
                return false;
            bool guard = bot.HasAbility(Abilities.Guard), protect = bot.HasAbility(Abilities.Protect),
                intercept = bot.HasAbility(Abilities.Intercept);
            if (!guard && !protect && !intercept)
                return false;
            RvrFightBoard board = RvrPlaceBoard(Body.TargetObject as GameLiving);
            if (board == null)
                return false;

            // AI_PROFILE: the peel decision on the boards (the boards' own builds are timed by their systems).
            using var aiProfile = AiProfile.Scope(AiSystem.RvrTactics);
            _nextTankPeelTick = now + 1_000;
            RvrFightPlan plan = board.Plan;
            IReadOnlySet<GameLiving> hitInMelee = GetFightBoard(Body)?.HitInMelee;
            bool BeingHit(GameLiving member) => RvrPeelPlan.Threatened(member, member.X, member.Y, board.Enemies, hitInMelee);

            GameLiving charge = RvrPeelPlan.ChargeOf(plan, bot);
            if (charge == null || !charge.IsAlive || charge.CurrentRegion != bot.CurrentRegion)
            {
                PeelSquishies(bot, guard, protect, intercept, BeingHit);
                return true;
            }
            if (RvrPeelOverExtended(plan, now))
            {
                LogRvrPeel(charge, Body.TargetObject as GameLiving, "overextend", plan, now);
                return true;
            }
            RvrCombatant picked = RvrPeelPlan.AttackerFor(board, charge);
            GameLiving attacker = picked?.Living;
            _rvrPeelAttackerKey = picked?.Key ?? 0;
            if (protect && bot.IsWithinRadius(charge, ProtectAbilityHandler.PROTECT_DISTANCE) && Apply(eEffect.Protect, charge))
                LogRvrPeel(charge, attacker, "protect", plan, now);
            if (guard && ShieldInUse(bot) && bot.IsWithinRadius(charge, GuardAbilityHandler.GUARD_DISTANCE) && Apply(eEffect.Guard, charge))
                LogRvrPeel(charge, attacker, "guard", plan, now);
            if (intercept && BeingHit(charge) && TryIntercept(bot, charge))
                LogRvrPeel(charge, attacker, "intercept", plan, now);
            if (attacker != null && TryRvrSlam(attacker))
                LogRvrPeel(charge, attacker, "slam", plan, now);
            return true;
        }

        /// <summary>
        /// In an open-field fight a tank's protection target is its own assignment's attacker only
        /// (RvrPeelPlan.ProtectionTargetFor; called by <see cref="RvrTacticsProtectionTarget"/>), so the tanks do not all
        /// chase the same enemy: the enemy on its charge from the RvR board, or else a monster hitting the charge (the
        /// group's fight board). A tank with no charge, or an over-extended one, gets nobody. False for no opinion (not a
        /// tank, no group, not in such a fight): today's search runs.
        /// </summary>
        private bool TryRvrProtectionTarget(out GameLiving target)
        {
            target = null;
            if (BotBody?.Group == null || BotBody.Group.MemberCount < 2 || !IsTankClass || Body.CurrentRegion == null)
                return false;
            RvrFightBoard board = RvrPlaceBoard(Body.TargetObject as GameLiving);
            if (board == null)
                return false;
            // AI_PROFILE: the protection decision on the board.
            using var aiProfile = AiProfile.Scope(AiSystem.RvrTactics);
            long now = GameLoop.GameLoopTime;
            RvrFightPlan plan = board.Plan;
            GameLiving charge = RvrPeelPlan.ChargeOf(plan, Body);
            if (charge == null || !charge.IsAlive || RvrPeelOverExtended(plan, now))
                return true;
            GameLiving attacker = RvrPeelPlan.ProtectionTargetFor(plan, board, Body);
            if (attacker == null && GetFightBoard(Body) is GroupFightBoard fightBoard)
                foreach (GameLiving threat in fightBoard.Threats)
                    if (threat?.TargetObject == charge && threat.IsAlive &&
                        (attacker == null || charge.GetDistanceTo(threat) < charge.GetDistanceTo(attacker)))
                        attacker = threat;
            if (attacker == null || !attacker.IsAlive || !CanAggroTarget(attacker))
                return true;
            target = attacker;
            LogRvrPeel(charge, attacker, "peel", plan, now);
            return true;
        }

        /// <summary>
        /// Slam: queues a stun style on the attacker the tank is hitting (as the priority taunt queues its style), when the
        /// class has one usable now (BotMeleeStylePolicy.Usable: weapon, endurance, opening and CheckStyleStun) and the
        /// attacker is not stunned or stun-immune. The server's own style-stun and immunity rules then apply (owner
        /// decision 9: keep the server's 1.65 values). Classes without a stun style do not slam; no stun spell is used.
        /// </summary>
        private bool TryRvrSlam(GameLiving attacker)
        {
            GameBot bot = BotBody;
            if (bot?.Styles == null || Body.TargetObject != attacker || Body.ActiveWeapon == null ||
                Body.styleComponent == null || !Body.IsWithinRadius(attacker, Body.MeleeAttackRange + 50) ||
                attacker.IsStunned || attacker.IsMezzed || attacker.effectListComponent == null ||
                attacker.effectListComponent.ContainsEffectForEffectType(eEffect.StunImmunity) ||
                attacker.effectListComponent.ContainsEffectForEffectType(eEffect.NPCStunImmunity))
                return false;
            if (_rvrSlamTarget == attacker && Body.styleComponent.NextCombatStyle == _rvrSlamStyle && _rvrSlamStyle != null)
                return false;
            AttackData last = Body.attackComponent?.attackAction?.LastAttackData;
            Style stun = null;
            foreach (Style style in bot.Styles)
                if (RvrPeelPlan.IsStunStyle(style) && (stun == null || style.Level > stun.Level) &&
                    BotMeleeStylePolicy.Usable(bot, style, last))
                    stun = style;
            if (stun == null)
                return false;
            Body.styleComponent.NextCombatStyle = stun;
            _rvrSlamTarget = attacker;
            _rvrSlamStyle = stun;
            return true;
        }

        /// <summary>A slam is queued on <paramref name="target"/>: the priority taunt does not replace it (BotBrain.TryPriorityTaunt).</summary>
        private bool RvrSlamQueued(GameLiving target) =>
            target != null && _rvrSlamTarget == target && _rvrSlamStyle != null && Body.styleComponent?.NextCombatStyle == _rvrSlamStyle;

        /// <summary>
        /// RVR_PEEL group= protector= protected= protectedClass= attacker= attackerKind= action= skill=. Rate-limited per
        /// tank: the same line at most every 15 s, any line at most every 3 s.
        /// </summary>
        private void LogRvrPeel(GameLiving charge, GameLiving attacker, string action, RvrFightPlan plan, long now)
        {
            if (!log.IsInfoEnabled)
                return;
            string key = $"{action}|{charge?.ObjectID}|{attacker?.ObjectID}";
            if (!RvrPositioning.ShouldLog(now, _rvrPeelLogAt, RvrPeelLogGapMilliseconds) ||
                key == _rvrPeelLogKey && !RvrPositioning.ShouldLog(now, _rvrPeelLogKeyAt, RvrPeelLogRepeatMilliseconds))
                return;
            _rvrPeelLogAt = now;
            _rvrPeelLogKey = key;
            _rvrPeelLogKeyAt = now;
            log.Info($"RVR_PEEL group={RvrPlaceGroupId()} region={Body.CurrentRegionID} protector=\"{Body.Name}\" " +
                     $"protected=\"{charge?.Name}\" protectedClass={PeelClass(charge)?.ToString() ?? "none"} " +
                     $"attacker=\"{attacker?.Name}\" attackerKind={RvrPlaceKind(attacker)} action={action} " +
                     $"skill={plan?.SkillTier ?? RvrSkillTier.Average} fight={RvrFights.IdOf(Body)}");
        }
    }
}
