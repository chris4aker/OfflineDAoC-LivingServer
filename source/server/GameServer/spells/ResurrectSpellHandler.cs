using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Threading;
using DOL.Events;
using DOL.GS.Effects;
using DOL.GS.PacketHandler;
using DOL.GS.RealmAbilities;

namespace DOL.GS.Spells
{
	[SpellHandler(eSpellType.Resurrect)]
	public class ResurrectSpellHandler : SpellHandler
	{
		private const string RESURRECT_CASTER_PROPERTY = "RESURRECT_CASTER";
		/// <summary>The handler whose question the dead player is answering: only that one may accept or decline.</summary>
		private const string RESURRECT_OFFER_PROPERTY = "RESURRECT_OFFER";
		public const string RESURRECT_DECLINED_AT_PROPERTY = "RESURRECT_DECLINED_AT";
		protected readonly ListDictionary m_resTimersByLiving = new ListDictionary();
		private readonly Lock _lock = new();

		public override string ShortDescription => $"Brings the target back to life, restores {Spell.ResurrectHealth}% health and {Spell.ResurrectMana}% power and endurance and suffers no experience or constitution loss.";

		public ResurrectSpellHandler(GameLiving caster, Spell spell, SpellLine line) : base(caster, spell, line) { }

		public override void FinishSpellCast(GameLiving target)
		{
			m_caster.Mana -= PowerCost(target);
			base.FinishSpellCast(target);
		}

		public override void OnDirectEffect(GameLiving target)
		{
			base.OnDirectEffect(target);
			if(target == null || target.IsAlive) return;

			SendEffectAnimation(target, 0, false, 1);
			GamePlayer targetPlayer = target as GamePlayer;
			if (targetPlayer == null)
			{
				//not a player
				ResurrectLiving(target);
			}
			else
			{
				// One question at a time. Play test 2026-10-27: a druid gamebot's rez reached the dead player twice; the second
				// dialog replaced the first, the client declined the first ("You decline to be resurrected."), that cleared the
				// pending rez, and accepting the second said "No one is currently trying to resurrect you." Ten casts, no rez.
				if (targetPlayer.TempProperties.GetProperty<GameLiving>(RESURRECT_CASTER_PROPERTY) != null)
					return;
				targetPlayer.TempProperties.SetProperty(RESURRECT_CASTER_PROPERTY, m_caster);
				targetPlayer.TempProperties.SetProperty(RESURRECT_OFFER_PROPERTY, this);
				ECSGameTimer resurrectExpiredTimer = new ECSGameTimer(targetPlayer);
				resurrectExpiredTimer.Callback = new ECSGameTimer.ECSTimerCallback(ResurrectExpiredCallback);
				resurrectExpiredTimer.Properties.SetProperty("targetPlayer", targetPlayer);
				resurrectExpiredTimer.Start(15000);
				lock (_lock)
				{
					m_resTimersByLiving.Add(target, resurrectExpiredTimer);
				}

				//send resurrect dialog
				targetPlayer.Out.SendCustomDialog("Do you allow " + m_caster.GetName(0, true) + " to resurrected you\n with " + m_spell.ResurrectHealth + " percent hits/power?", new CustomDialogResponse(ResurrectResponceHandler));
			}
		}

		/// <summary>
		/// Calculates the power to cast the spell
		/// </summary>
		/// <param name="target"></param>
		/// <returns></returns>
		public override int PowerCost(GameLiving target)
		{
			if (IsPerfectRecovery())
				return 0;

			float factor = Math.Max (0.1f, 0.5f + (target.Level - m_caster.Level) / (float)m_caster.Level);
			return (int) (m_caster.MaxMana * factor);
		}

		/// <summary>
		/// Resurrects target if it accepts
		/// </summary>
		/// <param name="player"></param>
		/// <param name="response"></param>
		protected virtual void ResurrectResponceHandler(GamePlayer player, byte response)
		{
			ECSGameTimer resurrectExpiredTimer = null;
			lock (_lock)
			{
				resurrectExpiredTimer = (ECSGameTimer)m_resTimersByLiving[player];
				m_resTimersByLiving.Remove(player);
			}
			if (resurrectExpiredTimer != null)
			{
				resurrectExpiredTimer.Stop();
			}

			// Only the offer the player is looking at may answer. Play test 2026-10-28: an offer expired unanswered, and when the
			// bot cast again, sending the new dialog called the old offer's callback as a decline (PacketLib168.SendCustomDialog).
			// It read the new caster, said "You decline to be resurrected", cleared the new offer and made the bot wait a minute.
			ResurrectSpellHandler offer = player.TempProperties.GetProperty<ResurrectSpellHandler>(RESURRECT_OFFER_PROPERTY);
			if (offer != null && offer != this)
				return;
			GameLiving rezzer = offer == this ? player.TempProperties.GetProperty<GameLiving>(RESURRECT_CASTER_PROPERTY) : null;
			if (!player.IsAlive)
			{
				if (rezzer == null)
				{
					player.Out.SendMessage("No one is currently trying to resurrect you.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
				}
				else
				{
					if (response == 1)
					{
						ResurrectLiving(player); //accepted
					}
					else
					{
						player.Out.SendMessage("You decline to be resurrected.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
						// Gamebot resurrectors wait a minute before asking again (BotGroupSupport.ReserveResurrection).
						player.TempProperties.SetProperty(RESURRECT_DECLINED_AT_PROPERTY, GameLoop.GameLoopTime);
						//refund mana
						m_caster.Mana += PowerCost(player);

						// Reset PR cooldown if it wasnt accepted.
						if (IsPerfectRecovery() && Ability != null)
                        {
							AtlasOF_PerfectRecovery PRAbility = Ability as AtlasOF_PerfectRecovery;
							PRAbility?.OnRezDeclined(Caster);
						}
					}
				}
			}
			player.TempProperties.RemoveProperty(RESURRECT_CASTER_PROPERTY);
			player.TempProperties.RemoveProperty(RESURRECT_OFFER_PROPERTY);
		}

		/// <summary>
		/// Resurrects living
		/// </summary>
		/// <param name="living"></param>
		protected virtual void ResurrectLiving(GameLiving living)
		{
			if (m_caster.ObjectState != GameObject.eObjectState.Active) return;
			if (m_caster.CurrentRegionID != living.CurrentRegionID) return;

            GamePlayer player = living as GamePlayer;
			if (player != null)
            {
				// TempProperty is used to either halve (for high level spec rez) or remove (PR) rez sick.
				// That's done either in GamePlayer.OnRevive() or in the rez sick spell handler if Effectiveness > 0;
				double rezSickEffectiveness = 1;

				// Must check PR first since PR also has ResurrectHealth == 100 but should not apply rez sick.
				if (IsPerfectRecovery())
                {
                    rezSickEffectiveness = 0;
                }
                else if (Spell.ResurrectHealth == 100)
                {
					//Patch 1.56: Resurrection sickness now goes from 100 % to 50 % when doing a "full rez" on another player.
					rezSickEffectiveness = 0.5;
				}

                player.TempProperties.SetProperty(GamePlayer.RESURRECT_REZ_SICK_EFFECTIVENESS, rezSickEffectiveness);

                player.Notify(GamePlayerEvent.Revive, player, new RevivedEventArgs(Caster, Spell));
            }

			else if (living is GameBot)
			{
				// #521: the same halving (full raise) or removal (Perfect Recovery) of the RvR illness for a gamebot.
				living.TempProperties.SetProperty(GamePlayer.RESURRECT_REZ_SICK_EFFECTIVENESS,
					IsPerfectRecovery() ? 0.0 : Spell.ResurrectHealth == 100 ? 0.5 : 1.0);
			}

			living.Health = living.MaxHealth * m_spell.ResurrectHealth / 100;
			double tempManaEnd = m_spell.ResurrectMana / 100.0;
			living.Mana = (int)(living.MaxMana * tempManaEnd);

            //The spec rez spells are the only ones that have endurance
            if (!SpellLine.IsBaseLine)
				living.Endurance = (int)(living.MaxEndurance * tempManaEnd);
			else
				living.Endurance = 0;

			living.MoveTo(m_caster.CurrentRegionID, m_caster.X, m_caster.Y, m_caster.Z, m_caster.Heading);
			if (living is GameBot bot)
				bot.OnResurrectedBy(m_caster);
			// #644: a raider rezzed during or between raid attempts (RAID_ATTEMPT_END rezzed=, RAID_RECOVERY). Logging only.
			RaidAttemptRows.NoteRez(living);

			ECSGameTimer resurrectExpiredTimer = null;
			lock (_lock)
			{
				resurrectExpiredTimer = (ECSGameTimer)m_resTimersByLiving[living];
				m_resTimersByLiving.Remove(living);
			}
			if (resurrectExpiredTimer != null)
			{
				resurrectExpiredTimer.Stop();
			}
		
			if (player != null)
			{
				player.StopReleaseTimer();
				player.Out.SendPlayerRevive(player);
				player.UpdatePlayerStatus();
				player.Out.SendMessage("You have been resurrected by " + m_caster.GetName(0, false) + "!", eChatType.CT_System, eChatLoc.CL_SystemWindow);
				//player.Notify(GamePlayerEvent.Revive, player, new RevivedEventArgs(Caster, Spell));

				//Lifeflight add this should make it so players who have been ressurected don't take damage for 5 seconds
				RezDmgImmunityEffect rezImmune = new RezDmgImmunityEffect();
				rezImmune.Start(player);

				foreach (GameObject attacker in player.attackComponent.AttackerTracker.Attackers)
				{
					if (attacker is GameLiving && attacker != living.TargetObject)
						attacker.Notify(GameLivingEvent.EnemyHealed, attacker, new EnemyHealedEventArgs(living, m_caster, eHealthChangeType.Spell, living.Health));
				}

				if (Caster is GamePlayer playerCaster)
				{
					long rezRps = player.LastDeathRealmPoints * (Spell.ResurrectHealth + 50) / 1000;

					if (rezRps > 0)
						playerCaster.GainRealmPoints(rezRps);
					else
					{
						playerCaster.Out.SendMessage("The player you resurrected was not worth realm points on death.", eChatType.CT_Important, eChatLoc.CL_SystemWindow);
						playerCaster.Out.SendMessage("You thus get no realm points for the resurrect.", eChatType.CT_Important, eChatLoc.CL_SystemWindow);
					}

					playerCaster.Statistics.AddToResurrectionsPerformed();
				}
			}
		}

		/// <summary>
		/// Cancels resurrection after some time
		/// </summary>
		/// <param name="callingTimer"></param>
		/// <returns></returns>
		protected virtual int ResurrectExpiredCallback(ECSGameTimer callingTimer)
		{
			GamePlayer player = callingTimer.Properties.GetProperty<GamePlayer>("targetPlayer");
			if (player == null) return 0;
			if (player.TempProperties.GetProperty<ResurrectSpellHandler>(RESURRECT_OFFER_PROPERTY) != this) return 0;
			player.TempProperties.RemoveProperty(RESURRECT_CASTER_PROPERTY);
			player.TempProperties.RemoveProperty(RESURRECT_OFFER_PROPERTY);
			// The expired question is no longer answerable: drop its callback, so the next dialog doesn't call it as a decline.
			lock (player)
			{
				if (player.CustomDialogCallback?.Target == this)
					player.CustomDialogCallback = null;
			}
			player.Out.SendMessage("Your resurrection spell has expired.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
			return 0;
		}

		/// <summary>
		/// All checks before any casting begins
		/// </summary>
		/// <param name="target"></param>
		/// <returns></returns>
		public override bool CheckBeginCast(GameLiving target)
		{
			if (!base.CheckBeginCast(target))
				return false;

            //Lifeflight, the base call to Checkbegincast uses its own power check, which is bad for rez spells
            //so I added another check here.
            if (m_caster.Mana < PowerCost(Target))
            {
                MessageToCaster("You don't have enough power to cast that!", eChatType.CT_SpellResisted);
				return false;
            }

			GameLiving resurrectionCaster = Target.TempProperties.GetProperty<GameLiving>(RESURRECT_CASTER_PROPERTY);
			if (resurrectionCaster != null)
			{
				//already considering resurrection - do nothing
				MessageToCaster("Your target is already considering a resurrection!", eChatType.CT_SpellResisted);
				return false;
			}

			return true;
		}

		/// <summary>
		/// Checks after casting before spell is executed
		/// </summary>
		/// <param name="target"></param>
		/// <returns></returns>
		public override bool CheckEndCast(GameLiving target)
		{
			GameLiving resurrectionCaster = target.TempProperties.GetProperty<GameLiving>(RESURRECT_CASTER_PROPERTY);
			if (resurrectionCaster != null)
			{
				//already considering resurrection - do nothing
				MessageToCaster("Your target is already considering a resurrection!", eChatType.CT_SpellResisted);
				return false;
			}
			return base.CheckEndCast(target);
		}

		/// <summary>
		/// Delve Info
		/// </summary>
		public override IList<string> DelveInfo 
		{
			get 
			{
				/*
				<Begin Info: Revive>
				Function: raise dead
 
				Brings target back to life, restores a portion of their health 
				and power and eliminates the experience penalty and con loss they 
				would have suffered were they to have /release.
 
				Health restored: 10
				Target: Dead
				Range: 1500
				Casting time: 4.0 sec
 
				<End Info>
				*/

				var list = new List<string>();

				list.Add("Function: " + (Spell.SpellType.ToString() == string.Empty ? "(not implemented)" : Spell.SpellType.ToString()));
				list.Add(" "); //empty line
				list.Add(ShortDescription);
				list.Add(" "); //empty line
				list.Add("Health restored: " + Spell.ResurrectHealth);
				if(Spell.ResurrectMana != 0) list.Add("Power restored: " + Spell.ResurrectMana);
				list.Add("Target: " + Spell.Target);
				if (Spell.Range != 0) list.Add("Range: " + Spell.Range);
				list.Add("Casting time: " + (Spell.CastTime*0.001).ToString("0.0## sec;-0.0## sec;'instant'"));
			
				return list;
			}
		}

		private bool IsPerfectRecovery()
		{
			return SpellLine.Name is GlobalSpellsLines.Realm_Spells;
		}
	}
}
