using System;
using System.IO;
using System.Threading;

namespace DOL.GS
{
    /// <summary>
    /// #1122: a clean stop for a server the launcher did not start. The launcher that starts the server stops it with "exit"
    /// on its console; a reopened launcher (which adopted a running server and has no console to it) writes this file into the
    /// server's folder, naming the server's process id, and the server stops the same way "exit" stops it (the world is saved
    /// and the server shuts down). Only a request naming this process is honoured, so a stale file can't stop the next server;
    /// the server removes any request file when it starts. Shared with the launcher (linked into DAoCLivingServer.Launcher).
    /// </summary>
    public static class ServerShutdownRequest
    {
        public const string FileName = "shutdown.request";

        public static string PathIn(string serverDirectory) => Path.Combine(serverDirectory, FileName);

        /// <summary>The launcher's side: ask the server with this process id to stop cleanly.</summary>
        public static void Write(string serverDirectory, int processId) =>
            File.WriteAllText(PathIn(serverDirectory), processId.ToString(System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>Removes the request file, if any (never throws).</summary>
        public static void Clear(string serverDirectory)
        {
            try { File.Delete(PathIn(serverDirectory)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }

        /// <summary>Whether the file asks the process <paramref name="processId"/> to stop. Pure apart from the read.</summary>
        public static bool IsFor(string serverDirectory, int processId)
        {
            string path = PathIn(serverDirectory);
            // Checked every second for the server's whole run: no exception when there is no request (#1122 review).
            if (!File.Exists(path)) return false;
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
            return Matches(text, processId);
        }

        /// <summary>The file's text names <paramref name="processId"/>. Pure.</summary>
        public static bool Matches(string text, int processId) =>
            int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int named) &&
            named == processId;

        /// <summary>
        /// The server's side: a background thread that checks for a request naming this process every second and then calls
        /// <paramref name="onRequest"/> once. Any request file left from an earlier run is removed first.
        /// </summary>
        public static Thread Watch(string serverDirectory, int processId, Action onRequest)
        {
            Clear(serverDirectory);
            var thread = new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(1000);
                    if (!IsFor(serverDirectory, processId)) continue;
                    Clear(serverDirectory);
                    onRequest();
                    return;
                }
            })
            { IsBackground = true, Name = "ShutdownRequestWatch" };
            thread.Start();
            return thread;
        }
    }
}
