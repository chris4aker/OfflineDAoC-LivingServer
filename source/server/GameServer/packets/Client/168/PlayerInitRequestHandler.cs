using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.Events;
using DOL.GS.Housing;
using DOL.GS.Keeps;
using DOL.GS.Utils;
using DOL.Language;
using DOL.Logging;

namespace DOL.GS.PacketHandler.Client.v168
{
    [PacketHandlerAttribute(PacketHandlerType.TCP, eClientPackets.PlayerInitRequest, "Region Entering Init Request", eClientStatus.PlayerInGame)]
    public class PlayerInitRequestHandler : PacketHandler
    {
        private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Whether login moves this account away from an unsafe keep or a battleground it outlevels: players only.</summary>
        public static bool RelocatesAtLogin(ePrivLevel privLevel) => privLevel < ePrivLevel.GM;

        /// <summary>
        /// Whether entering a region next to an enemy keep, or a keep in combat, sends the player to their bind point
        /// ("This area isn't currently secure"). A GM or admin (PrivLevel above Player) is never moved: on the owner's PC
        /// (build aa537ce) a GM's /jump to a bot inside an enemy keep sent the GM to Cotswold. Players are unchanged.
        /// </summary>
        public static bool MovesOffUnsafeKeep(ePrivLevel privLevel, bool enemyKeep, bool keepInCombat) =>
            privLevel <= ePrivLevel.Player && (enemyKeep || keepInCombat);

        protected override void HandlePacketInternal(GameClient client, GSPacketIn packet)
        {
            GamePlayer player = client.Player;
            player.Out.SendUpdatePoints();
            player.TargetObject = null;
            player.Out.SendRegionColorScheme(); // Update the region color scheme which may be wrong due to ALLOW_ALL_REALMS support.

            if (player.CurrentRegion != null)
            {
                player.CurrentRegion.Notify(RegionEvent.PlayerEnter, player.CurrentRegion, new RegionPlayerEventArgs(player));
                player.Out.SendPlayerRevive(player);
            }

            player.Out.SendTime();
            bool checkInstanceLogin = false;
            bool updateTempProperties = false;
            bool firstEntry = false;

            // If player is entering the game on this PlayerInit.
            if (!player.EnteredGame)
            {
                updateTempProperties = true;
                firstEntry = true;
                player.EnteredGame = true;
                player.Notify(GamePlayerEvent.GameEntered, player);
                // 1.2.3: the gravestone saved before a server restart stands again.
                GameGravestone.RestoreFor(player);
                ShowPatchNotes(player);
                EffectHelper.RestoreAllEffects(player);
                checkInstanceLogin = true;
            }
            else
            {
                player.Notify(GamePlayerEvent.RegionChanged, player);
                // Companions arrive with the player here; NPCs the loading client misses are resent (GamePlayer),
                // timed from when the client is back in the world (#1227).
                player.ScheduleWorldRefreshAfterTeleport(regionChange: true);
            }

            if (player.TempProperties.GetProperty<bool>(GamePlayer.RELEASING_PROPERTY))
            {
                player.TempProperties.RemoveProperty(GamePlayer.RELEASING_PROPERTY);
                player.Notify(GamePlayerEvent.Revive, player);
                player.Notify(GamePlayerEvent.Released, player);
            }

            if (player.Group != null)
            {
                player.Group.UpdateGroupWindow();
                player.Group.UpdateAllToMember(player, true, true);
                player.Group.UpdateMember(player, true, true);
            }

            player.Out.SendPlayerInitFinished(0);
            player.TargetObject = null;
            player.StartHealthRegeneration();
            player.StartPowerRegeneration();
            player.StartEnduranceRegeneration();

            if (player.Guild != null)
                SendGuildMessagesToPlayer(player);

            SendHouseRentRemindersToPlayer(player);

            if (player.Level > 1 && ServerProperties.Properties.MOTD != string.Empty)
                player.Out.SendMessage(ServerProperties.Properties.MOTD, eChatType.CT_System, eChatLoc.CL_SystemWindow);
            else if (player.Level == 1)
                player.Out.SendStarterHelp();

            if (ServerProperties.Properties.ENABLE_DEBUG)
                player.Out.SendMessage("Server is running in DEBUG mode!", eChatType.CT_System, eChatLoc.CL_SystemWindow);

            // Owner 2026-10-30: an older save with more than 25 active quests keeps every one of them; the journal shows
            // 25 and the rest are listed as slots free. Said once per login instead of hiding them without a word.
            if (firstEntry && Quests.QuestJournal.WaitingText(player.ActiveQuestCount) is string waitingQuests)
                player.Out.SendMessage(waitingQuests, eChatType.CT_System, eChatLoc.CL_SystemWindow);

            // Port of OpenDAoC-Core c0f4c72bb: GM and admin accounts are not moved away from a keep or out of a
            // battleground at login, so a GM can log out where they are working.
            if (RelocatesAtLogin((ePrivLevel) player.Client.Account.PrivLevel))
            {
                if (player.PreviousLoginDate.AddMinutes(ServerProperties.Properties.NEAR_KEEP_RELOG_GRACE_PERIOD) < DateTime.Now)
                    CheckNearbyKeepAndMoveIfUnsafe(player);

                if (ServerProperties.Properties.TELEPORT_LOGIN_BG_LEVEL_EXCEEDED)
                    CheckBGLevelCapForPlayerAndMoveIfNecessary(player);
            }

            // Check realm timer and move player to bind if realm timer is not for this realm.
            RealmTimer.CheckRealmTimer(player);

            if (checkInstanceLogin)
            {
                if (WorldMgr.Regions[player.CurrentRegionID] == null || player.CurrentRegion == null || player.CurrentRegion.IsInstance)
                {
                    Log.WarnFormat($"{player.Name}:{player.Client.Account.Name} logging into instance or CurrentRegion is null, moving to bind!");
                    player.MoveToBind();
                }
            }

            if (player.IsUnderwater)
                player.IsDiving = true;

            if (updateTempProperties)
            {
                if (ServerProperties.Properties.ACTIVATE_TEMP_PROPERTIES_MANAGER_CHECKUP)
                {
                    try
                    {
                        IList<TempPropertiesManager.TempPropContainer> TempPropContainerList = TempPropertiesManager.TempPropContainerList.Where(item => item.OwnerID == player.DBCharacter.ObjectId).ToList();

                        foreach (TempPropertiesManager.TempPropContainer container in TempPropContainerList)
                        {
                            if (long.TryParse(container.Value, out long result))
                            {
                                player.TempProperties.SetProperty(container.TempPropString, result);

                                if (ServerProperties.Properties.ACTIVATE_TEMP_PROPERTIES_MANAGER_CHECKUP_DEBUG)
                                    Log.Debug($"Container {container.TempPropString} with value {container.Value} for player {player.Name} was removed from container list, TempProperties added");
                            }

                            TempPropertiesManager.TempPropContainerList.TryRemove(container);
                        }
                    }
                    catch (Exception e)
                    {
                        Log.Debug($"Error in TempPropertiesManager when searching TempProperties to apply: {e}");
                    }
                }
            }

            static void ShowPatchNotes(GamePlayer player)
            {
                if (player.Client.HasSeenPatchNotes)
                    return;

                player.Out.SendCustomTextWindow($"Server News {DateTime.Today:d}", GameServer.Instance.PatchNotes);
                player.Client.HasSeenPatchNotes = true;
            }

            static void CheckNearbyKeepAndMoveIfUnsafe(GamePlayer player)
            {
                AbstractGameKeep keep = GameServer.KeepManager.GetClosestKeepToSpot(player.CurrentRegionID, player, WorldMgr.VISIBILITY_DISTANCE);

                if (keep == null)
                    return;

                if (MovesOffUnsafeKeep((ePrivLevel)player.Client.Account.PrivLevel, GameServer.KeepManager.IsEnemy(keep, player), keep.InCombat))
                {
                    player.Out.SendMessage("This area isn't currently secure and you are being transported to a safer location.", eChatType.CT_System, eChatLoc.CL_SystemWindow);
                    player.MoveToBind();
                }
            }

            static void CheckBGLevelCapForPlayerAndMoveIfNecessary(GamePlayer player)
            {
                if (player.Client.Account.PrivLevel == 1 && player.CurrentRegion.IsRvR && player.CurrentRegionID != 163)
                {
                    ICollection<AbstractGameKeep> list = GameServer.KeepManager.GetKeepsOfRegion(player.CurrentRegionID);

                    foreach (AbstractGameKeep k in list)
                    {
                        if (k.BaseLevel >= 50)
                            continue;

                        if (player.Level > k.BaseLevel)
                        {
                            player.Out.SendMessage(LanguageMgr.GetTranslation(player.Client.Account.Language, "PlayerInitRequestHandler.LevelCap"), eChatType.CT_YouWereHit, eChatLoc.CL_SystemWindow);
                            player.MoveTo((ushort) player.BindRegion, player.BindXpos, player.BindYpos, player.BindZpos, (ushort) player.BindHeading);
                            break;
                        }
                    }
                }
            }

            static void SendHouseRentRemindersToPlayer(GamePlayer player)
            {
                House house = HouseMgr.GetHouseByPlayer(player);

                if (house != null)
                {
                    TimeSpan due = house.LastPaid.AddDays(ServerProperties.Properties.RENT_DUE_DAYS).AddHours(1) - DateTime.Now;

                    if ((due.Days <= 0 || due.Days < ServerProperties.Properties.RENT_DUE_DAYS) && house.KeptMoney < HouseMgr.GetRentByModel(house.Model))
                    {
                        // Sending reminder as text window as the help window wasn't properly popping up on the client.
                        List<string> message = [$"Rent for personal house {house.HouseNumber} due in {due.Days} days!"];
                        player.Out.SendCustomTextWindow("Personal House Rent Reminder", message);
                    }
                }

                if (player.Guild != null)
                {
                    House guildHouse = HouseMgr.GetGuildHouseByPlayer(player);

                    if (guildHouse != null)
                    {
                        TimeSpan due = guildHouse.LastPaid.AddDays(ServerProperties.Properties.RENT_DUE_DAYS).AddHours(1) - DateTime.Now;

                        if ((due.Days <= 0 || due.Days < ServerProperties.Properties.RENT_DUE_DAYS) && guildHouse.KeptMoney < HouseMgr.GetRentByModel(guildHouse.Model))
                        {
                            // Sending reminder as text window as the help window wasn't properly popping up on the client.
                            List<string> message = [$"Rent for guild house {guildHouse.HouseNumber} due in {due.Days} days!"];
                            player.Out.SendCustomTextWindow("Guild House Rent Reminder", message);
                        }
                    }
                }
            }

            static void SendGuildMessagesToPlayer(GamePlayer player)
            {
                try
                {
                    if (player.GuildRank.GcHear && player.Guild.Motd != string.Empty)
                    {
                        player.Out.SendMessage(LanguageMgr.GetTranslation(player.Client.Account.Language, "PlayerInitRequestHandler.GuildMessage"), eChatType.CT_System, eChatLoc.CL_SystemWindow);
                        player.Out.SendMessage(player.Guild.Motd, eChatType.CT_System, eChatLoc.CL_SystemWindow);
                    }

                    if (player.GuildRank.OcHear && player.Guild.Omotd != string.Empty)
                        player.Out.SendMessage(LanguageMgr.GetTranslation(player.Client.Account.Language, "PlayerInitRequestHandler.OfficerMessage", player.Guild.Omotd), eChatType.CT_System, eChatLoc.CL_SystemWindow);

                    if (player.Guild.alliance != null && player.GuildRank.AcHear && player.Guild.alliance.DbAlliance.Motd != string.Empty)
                        player.Out.SendMessage(LanguageMgr.GetTranslation(player.Client.Account.Language, "PlayerInitRequestHandler.AllianceMessage", player.Guild.alliance.DbAlliance.Motd), eChatType.CT_System, eChatLoc.CL_SystemWindow);
                }
                catch (Exception ex)
                {
                    Log.Error($"{nameof(SendGuildMessagesToPlayer)} exception, missing guild ranks for guild: {player.Guild.Name}?", ex);
                    player.Out.SendMessage("There was an error sending motd for your guild. Guild ranks may be missing or corrupted.", eChatType.CT_Important, eChatLoc.CL_SystemWindow);
                }
            }
        }
    }
}
