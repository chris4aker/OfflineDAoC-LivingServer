using System.Linq;
using DOL.GS;

namespace DOL.AI.Brain
{
    /// <summary>
    /// #860 item 6 (owner decision 90A): the raid keeps its healers in power (<see cref="RaidHealerPower"/>): healer triage
    /// under 30% power, the performers' power-regeneration songs and the Necromancer's Gift to the healer lowest on power. Only
    /// in a raid or epic fight; autonomous gamebots and a player's raid companions alike (the code is shared).
    /// </summary>
    public partial class BotBrain
    {
        private bool _powerTriage;
        private long _nextRaidPowerTransferTick;

        /// <summary>In a fight: the bot, its party leader or the player it assists.</summary>
        private bool RaidPowerCombat() =>
            Body.InCombat || HasAggro || Body.IsAttacking || Body.Group?.LivingLeader?.InCombat == true ||
            AssistedPlayer?.InCombat == true;

        /// <summary>A boss with an epic tactic is the bot's, the assisted player's or the party leader's target.</summary>
        private bool RaidPowerBossFight() =>
            BotHealTriage165.IsBossTarget(Body.TargetObject) || BotHealTriage165.IsBossTarget(AssistedPlayer?.TargetObject) ||
            BotHealTriage165.IsBossTarget(Body.Group?.LivingLeader?.TargetObject);

        /// <summary>The raid or epic fight of <see cref="RaidHealerPower.RaidFight"/>.</summary>
        private bool InRaidPowerFight(bool raidSupport, bool bossFight) =>
            RaidHealerPower.RaidFight(RaidPowerCombat(), raidSupport, Body.Group?.IsCompanionRaid == true, bossFight);

        /// <summary>Moves the healer in or out of triage; true while in it.</summary>
        private bool UpdatePowerTriage(bool raidFight)
        {
            bool now = RaidHealerPower.InTriage(raidFight, _powerTriage, Body.ManaPercent);
            if (now && !_powerTriage)
                RaidHealerPowerLog.TriageStart(Body, GameLoop.GameLoopTime);
            _powerTriage = now;
            return now;
        }

        private static eCharacterClass ClassOf(GameLiving living) => (eCharacterClass)(living switch
        {
            GameBot bot => bot.CharacterClass?.ID ?? 0,
            GamePlayer player => player.CharacterClass?.ID ?? 0,
            _ => 0
        });

        /// <summary>A healing class that uses power (the Gift's and the songs' healer).</summary>
        private static bool IsPowerHealer(GameLiving living) =>
            living != null && BotPartyRoles.IsHealingClass(ClassOf(living)) && SafeMaxMana(living) > 0;

        // A raider whose stats can't be read (not fully in the world yet) counts as having no power to give or take.
        private static int SafeMaxMana(GameLiving living)
        {
            try { return living.MaxMana; }
            catch (System.Exception) { return 0; }
        }

        private static int SafePowerPercent(GameLiving living)
        {
            try { return living.ManaPercent; }
            catch (System.Exception) { return 100; }
        }

        /// <summary>
        /// In a raid fight a Minstrel or Bard switches to its power-regeneration song while a healer of its party (the song's
        /// audience) is under 90% power. False when it already plays it, knows none, or the fight is no raid fight.
        /// </summary>
        /// <summary>The type of the class song the performer plays now (the song code's own pulse test), or null.</summary>
        private eSpellType? ActivePerformerSongType() =>
            Body.effectListComponent.GetPulseEffects()
                .FirstOrDefault(effect => !effect.IsEnding && !effect.IsEnded &&
                    effect.SpellHandler?.Spell is Spell activeSpell && activeSpell.IsPulsing &&
                    !activeSpell.IsHarmful && IsMaintainableClassBuff(activeSpell))?.SpellHandler.Spell.SpellType;

        private bool RaidPowerSongDue(GameBot bot, eSpellType? activeType)
        {
            if (activeType == eSpellType.PowerRegenBuff || bot.Group == null)
                return false;
            eSpellType[] known = (bot.MiscSpells ?? []).Concat(bot.InstantMiscSpells ?? [])
                .Where(spell => spell != null && spell.IsPulsing && !spell.IsHarmful && spell.Level <= bot.Level &&
                                IsMaintainableClassBuff(spell))
                .Select(spell => spell.SpellType).Distinct().ToArray();
            if (!known.Contains(eSpellType.PowerRegenBuff))
                return false;
            bool healerShort = RaidHealerPower.HealerShortForSong(bot.Group.GetMembersInTheGroup()
                .Where(member => member != null && member.IsAlive && member.CurrentRegionID == bot.CurrentRegionID &&
                                 bot.IsWithinRadius(member, 2000))
                .Select(member => (IsPowerHealer(member), SafePowerPercent(member))));
            // the raid check last: it reads the raid's roster under its lock
            return healerShort && RaidHealerPower.FightSong(
                InRaidPowerFight(AutonomousRealmRaid.HasSharedSupport(bot), RaidPowerBossFight()), healerShort, known) is not null;
        }

        /// <summary>
        /// In a raid fight a bot with power transfer (the Necromancer's Deathsight Gift, cast by its servant; or a plain
        /// PowerTransfer spell) gives power to the raid healer lowest on power, under 60%, while it keeps 30% of its own.
        /// </summary>
        private bool TryRaidPowerTransfer()
        {
            GameBot bot = BotBody;
            long now = GameLoop.GameLoopTime;
            if (bot?.CharacterClass == null || Body.Spells == null || Body.IsCasting || now < _nextRaidPowerTransferTick)
                return false;
            _nextRaidPowerTransferTick = now + 1_000;

            NecromancerPetBrain servantBrain = Body.ControlledBrain as NecromancerPetBrain;
            GameNPC servant = servantBrain?.Body;
            bool servantReady = servant?.IsAlive == true && servant.ObjectState == GameObject.eObjectState.Active &&
                                !servantBrain.HasPendingBotCommand;
            Spell gift = null;
            int giftValue = 0;
            bool viaServant = false;
            foreach (Spell spell in Body.Spells)
            {
                if (spell == null || spell.Level > Body.Level)
                    continue;
                Spell payload = spell.SpellType == eSpellType.PetSpell && spell.SubSpellID > 0 ? SkillBase.GetSpellByID(spell.SubSpellID) : null;
                bool servantGift = payload?.SpellType == eSpellType.PowerTransferPet;
                if (servantGift ? !servantReady : spell.SpellType != eSpellType.PowerTransfer)
                    continue;
                int value = (int)(servantGift ? payload.Value : spell.Value);
                if (value <= giftValue || Body.GetSkillDisabledDuration(spell) > 0 ||
                    !RaidHealerPower.GiverCanAfford(Body.Mana, Body.MaxMana, bot.PowerCost(spell), value))
                    continue;
                gift = spell;
                giftValue = value;
                viaServant = servantGift;
            }
            if (gift == null)
                return false;

            bool raidSupport = AutonomousRealmRaid.HasSharedSupport(bot);
            if (!InRaidPowerFight(raidSupport, RaidPowerBossFight()))
                return false;

            GameLiving caster = viaServant ? servant : Body;
            GameLiving[] raiders = raidSupport ? AutonomousRealmRaid.SupportMembers(bot) : Body.Group?.GetMembersInTheGroup().ToArray() ?? [];
            long pick = RaidHealerPower.PickReceiver(Body.ObjectID, raiders.Where(member => member != null).Select(member =>
                new RaidHealerPower.Receiver(member.ObjectID, IsPowerHealer(member), ClassOf(member) == eCharacterClass.Necromancer,
                    member.IsAlive && member.ObjectState == GameObject.eObjectState.Active,
                    SafePowerPercent(member),
                    member.CurrentRegionID == Body.CurrentRegionID && Body.IsWithinRadius(member, RaidHealerPower.TransferRange) &&
                    caster.IsWithinRadius(member, RaidHealerPower.TransferRange))));
            GameLiving receiver = pick < 0 ? null : raiders.FirstOrDefault(member => member != null && member.ObjectID == pick);
            if (receiver == null)
                return false;

            GameObject oldTarget = Body.TargetObject;
            Body.TargetObject = receiver;
            bool cast = Body.CastSpell(gift, ResolveKnownSpellLine(gift), false);
            Body.TargetObject = oldTarget;
            if (!cast)
                return false;
            _nextRaidPowerTransferTick = now + RaidHealerPower.TransferEveryMilliseconds;
            if (viaServant)
                _nextNecromancerCommandTick = now + 750;
            RaidHealerPowerLog.Transfer(Body, receiver, giftValue, now);
            return true;
        }
    }
}
