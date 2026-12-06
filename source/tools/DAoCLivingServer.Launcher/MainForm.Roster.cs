using System.Data.SQLite;

namespace DAoCLivingServer.Launcher;

/// <summary>The Active Population roster's detail panel (#1084): the selected bot's activity, personality, skill and standing.</summary>
internal sealed partial class MainForm
{
    private BotDetailsPanel? _botDetailsPanel;

    private BotDetailsPanel _botDetails => _botDetailsPanel ??= new BotDetailsPanel(SetTip) { Dock = DockStyle.Fill };

    private readonly LatestRead _standingRead = new();

    /// <summary>
    /// Shows the selected bot's details at once; friends and nemesis (read only) are read for that one bot on a worker thread
    /// (#1125: the SQLite open ran on the UI thread, on every row change) and shown when they arrive, unless another row
    /// was selected meanwhile.
    /// </summary>
    private void ShowBotDetails()
    {
        BotRow? bot = SelectedBot();
        if (bot == null)
        {
            _standingRead.Cancel();
            _botDetails.Show(null);
            return;
        }
        ShowBotDetails(bot, null);
        if (bot.BotId is long botId && File.Exists(_database))
            _ = ShowStandingAsync(bot, botId, _database, _standingRead.Begin());
        else
            _standingRead.Cancel();
    }

    private void ShowBotDetails(BotRow bot, BotStanding.Result? standing) =>
        _botDetails.Show(BotDetails.For(bot, bot.TaskRemaining, bot.GroupId, bot.GroupRole, bot.GroupLeaderName,
            bot.PersonalityTraits, bot.MoneyCopper, bot.RealmPoints, bot.Deaths, standing));

    private async Task ShowStandingAsync(BotRow bot, long botId, string database, CancellationToken cancel)
    {
        try
        {
            BotStanding.Result? standing = await BotStandingReader.ReadAsync(database, botId, cancel);
            if (standing != null && !cancel.IsCancellationRequested && !IsDisposed)
                ShowBotDetails(bot, standing);
        }
        catch (OperationCanceledException) { /* a newer selection took over */ }
    }
}
