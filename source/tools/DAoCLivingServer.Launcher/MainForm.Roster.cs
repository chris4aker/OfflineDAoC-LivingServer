using System.Data.SQLite;

namespace DAoCLivingServer.Launcher;

/// <summary>The Active Population roster's detail panel (#1084): the selected bot's activity, personality, skill and standing.</summary>
internal sealed partial class MainForm
{
    private BotDetailsPanel? _botDetailsPanel;

    private BotDetailsPanel _botDetails => _botDetailsPanel ??= new BotDetailsPanel(SetTip) { Dock = DockStyle.Fill };

    /// <summary>Shows the selected bot's details. Friends and nemesis are read for that one bot (read only).</summary>
    private void ShowBotDetails()
    {
        BotRow? bot = SelectedBot();
        if (bot == null)
        {
            _botDetails.Show(null);
            return;
        }
        BotStanding.Result? standing = null;
        if (bot.BotId is long botId && File.Exists(_database))
        {
            try
            {
                using var connection = new SQLiteConnection($"Data Source={_database};Version=3;Read Only=True;Pooling=False;Default Timeout=2");
                connection.Open();
                standing = BotStanding.Read(connection, botId);
            }
            catch (SQLiteException) { /* a busy database: friends and nemesis show "—" until the next click */ }
        }
        _botDetails.Show(BotDetails.For(bot, bot.TaskRemaining, bot.GroupId, bot.GroupRole, bot.GroupLeaderName,
            bot.PersonalityTraits, bot.MoneyCopper, bot.RealmPoints, bot.Deaths, standing));
    }
}
