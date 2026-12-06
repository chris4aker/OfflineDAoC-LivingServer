using System.Data.SQLite;

namespace DAoCLivingServer.Launcher;

/// <summary>
/// Make Me GM: GM (PrivLevel 2) for this PC's own account, the one in account.txt, and for no other. Moved out of MainForm
/// in Living Server 1.2 so a test can show that a friend's account on the same server is never touched (co-op audit
/// 2026-11-03 §3: never grant guests GM). Friends' new accounts are made with PrivLevel 1 by the server.
/// </summary>
public static class GmAccess
{
    public const string NoAccountFile = "No local account in account.txt.";
    public const string NoAccountRow = "Your local account must exist before changing GM access. Enter the game once, then stop the server and retry.";

    public static void Persist(SQLiteConnection connection, string account, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(account))
            throw new ArgumentException(NoAccountFile, nameof(account));

        using var transaction = connection.BeginTransaction();
        Write(connection, transaction, account, enabled);
        transaction.Commit();
    }

    /// <summary>
    /// Why GM access can't be changed for <paramref name="account"/> (no account in account.txt, or no such account in the
    /// world yet), or null. The Settings save checks this before it writes anything (#1123).
    /// </summary>
    public static string? Problem(SQLiteConnection connection, string? account)
    {
        if (string.IsNullOrWhiteSpace(account)) return NoAccountFile;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='Account'";
        if (Convert.ToInt64(command.ExecuteScalar()) == 0) return NoAccountRow;
        command.CommandText = "SELECT count(*) FROM Account WHERE Name=@account";
        command.Parameters.AddWithValue("@account", account);
        return Convert.ToInt64(command.ExecuteScalar()) == 1 ? null : NoAccountRow;
    }

    /// <summary>The GM write inside the caller's transaction (the caller commits; a missing account throws, so it rolls back).</summary>
    internal static void Write(SQLiteConnection connection, SQLiteTransaction transaction, string account, bool enabled)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "CREATE TABLE IF NOT EXISTS offline_local_options (Key TEXT PRIMARY KEY,Value TEXT NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "INSERT INTO offline_local_options VALUES ('MakeMeGM',@value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value";
        command.Parameters.AddWithValue("@value", enabled ? "true" : "false");
        command.ExecuteNonQuery();
        command.CommandText = "UPDATE Account SET PrivLevel=@privilege WHERE Name=@account";
        command.Parameters.AddWithValue("@privilege", enabled ? 2 : 1);
        command.Parameters.AddWithValue("@account", account);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException(NoAccountRow);
    }
}
