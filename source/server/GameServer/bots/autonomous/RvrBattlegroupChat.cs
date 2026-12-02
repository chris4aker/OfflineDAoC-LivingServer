using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DOL.GS.PacketHandler;
using DOL.Language;
using DOL.Logging;
using VC = DOL.GS.AutonomousBotVoiceCorpus;

namespace DOL.GS;

/// <summary>
/// #604 step 4, owner decision 108A (both parts, 2026-12-01). A: a bot battlegroup's (or zerg's) lead calls are logged
/// (RVR_VOICE_EVENT channel=bg, in RvrFightBoards.Get). B: a player of the realm near a bot battlegroup's lead is invited
/// to its chat group, the 1.65 way a multi-group force talked (/cg; /bg came only with 1.66, FH thread of 24 Oct 2003),
/// with the stock invite dialog. Accepting is the opt-in: he joins a real chat group (so /cg leave works as always) and
/// hears the lead's inc, target, regroup and retreat calls as "[Chat] Lead: ...". One invite per battlegroup per ten
/// minutes (the owner's limit); none to a player already in a chat group; the chat group closes when the battlegroup ends.
/// Every line goes through the say gate. Tests only until a PC log shows it.
/// </summary>
public static class RvrBattlegroupChat
{
    private static readonly Logger Log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

    /// <summary>Owner, 108A: invites are limited to one per battlegroup per 10 minutes.</summary>
    public const long InviteGapMilliseconds = 10 * 60_000;
    /// <summary>A player this close to the lead (same region) is near the battlegroup.</summary>
    public const int InviteRadius = 4_000;

    private sealed class Entry
    {
        public long LastInvite = long.MinValue / 2;
        public ChatGroup Chat;
        public readonly RvrFightCalls.Budget Budget = new();
    }

    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static readonly object Sync = new();

    /// <summary>Whether a battlegroup that last invited at <paramref name="lastInvite"/> may invite again. Pure.</summary>
    public static bool InviteDue(long now, long lastInvite) => now - lastInvite >= InviteGapMilliseconds;

    /// <summary>
    /// Whether a player may be invited: of the lead's realm, in its region within <see cref="InviteRadius"/>, alive, and in
    /// no chat group (his own, or this one already). Pure.
    /// </summary>
    public static bool Invitable(bool sameRealm, bool sameRegion, int distance, bool alive, bool inChatGroup) =>
        sameRealm && sameRegion && alive && !inChatGroup && distance >= 0 && distance <= InviteRadius;

    /// <summary>The line a chat-group call shows, as /cg shows a member's line. Pure.</summary>
    public static string ChatLine(string speaker, string text) => $"[Chat] {speaker}: \"{text}\"";

    /// <summary>The battlegroups with a live entry (tests).</summary>
    public static int Count
    {
        get
        {
            lock (Sync)
                return Entries.Count;
        }
    }

    /// <summary>
    /// From RvrFightBoards.Get when a battlegroup lead's board was built (once a second at most): the invite (B) and the
    /// lead's calls in the chat group from the board's events. Reads the game.
    /// </summary>
    internal static void OnLeadBoard(GameLiving asker, string battlegroupId, RvrFightBoard board)
    {
        if (!AutonomousBotVoices.Enabled || board == null || string.IsNullOrEmpty(battlegroupId) ||
            asker?.Group?.LivingLeader is not GameBot { IsAlive: true, IsAutonomousWorldBot: true, DatabaseID: > 0 } lead)
            return;
        try
        {
            long now = board.BuiltAt;
            GamePlayer invite = null;
            GamePlayer[] listeners;
            lock (Sync)
            {
                if (!Entries.TryGetValue(battlegroupId, out Entry entry))
                    Entries[battlegroupId] = entry = new Entry();
                listeners = entry.Chat == null ? Array.Empty<GamePlayer>() : entry.Chat.Members.Keys.OfType<GamePlayer>().ToArray();
                if (InviteDue(now, entry.LastInvite))
                {
                    invite = Nearby(lead);
                    if (invite != null)
                        entry.LastInvite = now;
                }
                if (listeners.Length > 0)
                    Calls(lead, board, entry, listeners, now);
            }
            if (invite != null)
                Invite(invite, lead, battlegroupId);
        }
        catch (Exception exception)
        {
            Log.Warn($"Battlegroup chat for {battlegroupId} failed", exception);
        }
    }

    private static GamePlayer Nearby(GameBot lead)
    {
        foreach (GamePlayer player in lead.GetPlayersInRadius(InviteRadius))
        {
            if (player?.Client == null)
                continue;
            bool inChat = player.TempProperties.GetProperty<ChatGroup>(ChatGroup.CHATGROUP_PROPERTY) != null;
            if (Invitable(player.Realm == lead.Realm, player.CurrentRegionID == lead.CurrentRegionID, lead.GetDistanceTo(player),
                    player.IsAlive, inChat))
                return player;
        }
        return null;
    }

    private static void Invite(GamePlayer player, GameBot lead, string battlegroupId)
    {
        string text;
        try
        {
            text = LanguageMgr.GetTranslation(player.Client.Account.Language, "Scripts.Players.Chatgroup.JoinChatGroup", lead.Name);
        }
        catch
        {
            text = null;
        }
        if (string.IsNullOrEmpty(text) || text.StartsWith("Scripts.", StringComparison.Ordinal))
            text = $"{lead.Name} invites you to join a chat group. Do you accept?";
        player.Out.SendCustomDialog(text, (who, response) =>
        {
            if (response == 0x01)
                Join(who, battlegroupId);
        });
        if (Log.IsInfoEnabled)
            Log.Info($"RVR_BG_CHAT_INVITE bg={battlegroupId} lead={lead.DatabaseID} realm={GlobalConstants.RealmToName(lead.Realm)} region={lead.CurrentRegionID}");
    }

    private static void Join(GamePlayer player, string battlegroupId)
    {
        if (player == null || player.TempProperties.GetProperty<ChatGroup>(ChatGroup.CHATGROUP_PROPERTY) != null)
            return;
        lock (Sync)
        {
            // The battlegroup ended while the dialog was open: nothing to join.
            if (!Entries.TryGetValue(battlegroupId, out Entry entry))
                return;
            entry.Chat ??= new ChatGroup();
            entry.Chat.AddPlayer(player, false);
        }
    }

    private static void Calls(GameBot lead, RvrFightBoard board, Entry entry, GamePlayer[] listeners, long now)
    {
        foreach (RvrVoiceEvent voice in board.Voice)
        {
            string topic = RvrFightCalls.Topic(voice, battlegroup: true);
            if (topic == null || !RvrFightCalls.Allows(entry.Budget, voice, now))
                continue;
            (Dictionary<string, string> slots, int count) = RvrFightCalls.Slots(voice, Random.Shared.NextDouble());
            if (!AutonomousBotVoices.TryLine(lead, "combat", out VC.Picked picked, topic: topic, slots: slots,
                    flags: ["bg_chat_lead"], relax: true))
                continue;
            string text = AutonomousBotVoiceCorpus.ForNow(picked.Text);
            BotSayGate.Say(new BotSayGate.Utterance("chatgroup", lead.Name, lead.Realm, text)
            {
                Body = lead, Listeners = listeners, Room = "bg:" + lead.DatabaseID, Act = "rvr_call", LineId = "rvr:" + voice.Kind,
            }, said =>
            {
                string line = ChatLine(lead.Name, said);
                foreach (GamePlayer player in listeners)
                    player.Out.SendMessage(line, eChatType.CT_Chat, eChatLoc.CL_ChatWindow);
                return said;
            });
            RvrFightCalls.Book(entry.Budget, voice, now);
            RvrFightCalls.LogChatGroupCall(lead, board, voice, count);
        }
    }

    /// <summary>
    /// From RealmWarbandSupport.Pulse (every ten seconds): a battlegroup that is no longer led closes its chat group (each
    /// player gets the stock "You leave the chat group.").
    /// </summary>
    public static void Sweep(IEnumerable<string> liveBattlegroups)
    {
        var live = new HashSet<string>(liveBattlegroups ?? Array.Empty<string>(), StringComparer.Ordinal);
        List<ChatGroup> closing = null;
        lock (Sync)
        {
            foreach (string id in Entries.Keys.Where(id => !live.Contains(id)).ToList())
            {
                if (Entries[id].Chat is { } chat)
                    (closing ??= new List<ChatGroup>()).Add(chat);
                Entries.Remove(id);
            }
        }
        if (closing == null)
            return;
        foreach (ChatGroup chat in closing)
            foreach (GamePlayer player in chat.Members.Keys.OfType<GamePlayer>().ToList())
                try
                {
                    chat.RemovePlayer(player);
                }
                catch (Exception exception)
                {
                    Log.Warn("Battlegroup chat: closing a chat group failed", exception);
                }
    }

    /// <summary>Forgets every battlegroup chat (tests).</summary>
    public static void ResetForTests()
    {
        lock (Sync)
            Entries.Clear();
    }
}
