namespace DOL.GS.Commands
{
    /// <summary>
    /// #846 (owner decision 77A): <c>/camp</c> makes the player's party bots hold the spot he stands on (PartyCamp);
    /// <c>/camp off</c> ends it. <c>/order camp</c> and <c>camp</c> alone in /group do the same.
    /// </summary>
    [CmdAttribute("&camp", ePrivLevel.Player, "Your party bots hold this spot, defend themselves, heal, and fight what you bring back to them",
        "/camp (again to move it here)", "/camp off")]
    public class CampCommand : AbstractCommandHandler, ICommandHandler
    {
        public void OnCommand(GameClient client, string[] args)
        {
            GamePlayer player = client?.Player;
            if (player == null || IsSpammingCommand(player, "camp", 250)) return;
            string reply = args.Length >= 2 && args[1].ToLowerInvariant() is "off" or "end" or "stop" or "break"
                ? PartyCamp.Follow(player, "command")
                : PartyCamp.Make(player, "command", out _);
            if (!string.IsNullOrEmpty(reply)) DisplayMessage(client, reply);
        }
    }

    /// <summary>
    /// #846 (owner decision 77A): <c>/follow</c> ends the camp and the party bots follow the player again. The original client
    /// has a /follow of its own (follow your target), so it may keep the command; <c>/camp off</c> and <c>/order follow</c>
    /// always reach the server.
    /// </summary>
    [CmdAttribute("&follow", ePrivLevel.Player, "Your party bots break camp and follow you again (also /camp off)", "/follow")]
    public class PartyFollowCommand : AbstractCommandHandler, ICommandHandler
    {
        public void OnCommand(GameClient client, string[] args)
        {
            GamePlayer player = client?.Player;
            if (player == null || IsSpammingCommand(player, "follow", 250)) return;
            string reply = PartyCamp.Follow(player, "command");
            if (!string.IsNullOrEmpty(reply)) DisplayMessage(client, reply);
        }
    }
}
