using System;
using System.IO;
using System.Security.Cryptography;
using DOL.Logging;

namespace DOL.GS;

/// <summary>
/// #1166 (owner, 2026-12-07): a player install logs lean and a test build logs everything, with nothing for the player
/// to set. Lean drops the high-volume per-tick RVR_ rows (about 87% of server.log, ~105 MB an hour on the owner's
/// 2026-12-07 log); warnings, errors, the hourly summaries and every other row stay. The shipped logconfig.xml reads the
/// mode as <c>${gdc:item=livingLogs}</c>; when it is unset (an older server) everything logs as before.
/// </summary>
public static class LivingLogMode
{
    public const string ContextKey = "livingLogs";
    public const string Detailed = "detailed";
    public const string Lean = "lean";

    /// <summary>In runtime\server: forces every row on (an owner or tester run of a final build).</summary>
    public const string DetailedOnFile = "detailed-logs.on";

    /// <summary>In runtime\server: forces lean logs (a test build run that doesn't need the rows).</summary>
    public const string DetailedOffFile = "detailed-logs.off";

    /// <summary>The launcher's test-build marker (frozen update contract item 9), read only here.</summary>
    public const string TestBuildMarker = "installed-test-build.txt";

    public readonly record struct Decision(string Mode, string Reason);

    /// <summary>Decides the mode for the server in <paramref name="serverRoot"/> and sets it for the log rules.</summary>
    public static Decision Apply(string serverRoot)
    {
        Decision decision = Decide(serverRoot);
        LoggerManager.SetGlobalContext(ContextKey, decision.Mode);
        return decision;
    }

    /// <summary>The startup line.</summary>
    public static string Describe(Decision decision) => $"LOG_MODE mode={decision.Mode} reason={decision.Reason}";

    public static Decision Decide(string serverRoot)
    {
        try
        {
            if (string.IsNullOrEmpty(serverRoot))
                return new(Lean, "player-install");
            if (File.Exists(Path.Combine(serverRoot, DetailedOffFile)))
                return new(Lean, DetailedOffFile);
            if (File.Exists(Path.Combine(serverRoot, DetailedOnFile)))
                return new(Detailed, DetailedOnFile);
            string tag = InstalledTestBuild(serverRoot);
            return tag != null ? new(Detailed, "test-build:" + tag) : new(Lean, "player-install");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(Lean, "player-install");
        }
    }

    /// <summary>
    /// The release candidate tag the launcher installed here, when its marker (runtime\updates\installed-test-build.txt)
    /// names an rc tag and the GameServer.dll hash in runtime\server matches; the same rule as the launcher's
    /// LauncherUpdater.InstalledBuild, so a rollback or a later final update makes it stale. Null otherwise.
    /// </summary>
    public static string InstalledTestBuild(string serverRoot)
    {
        foreach (string runtime in new[] { Path.Combine(serverRoot, ".."), Path.Combine(serverRoot, "..", "..") })
        {
            string marker = Path.GetFullPath(Path.Combine(runtime, "updates", TestBuildMarker));
            string dll = Path.GetFullPath(Path.Combine(runtime, "server", "GameServer.dll"));
            if (!File.Exists(marker) || !File.Exists(dll))
                continue;

            string tag = null, sha = null;
            foreach (string line in File.ReadAllLines(marker))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim();
                if (key.Equals("Tag", StringComparison.OrdinalIgnoreCase))
                    tag = value;
                else if (key.Equals("GameServer.dll", StringComparison.OrdinalIgnoreCase))
                    sha = value;
            }

            if (tag == null || sha == null || !tag.Contains("-rc", StringComparison.OrdinalIgnoreCase))
                return null;
            return string.Equals(Sha256(dll), sha, StringComparison.OrdinalIgnoreCase) ? tag : null;
        }

        return null;
    }

    private static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
