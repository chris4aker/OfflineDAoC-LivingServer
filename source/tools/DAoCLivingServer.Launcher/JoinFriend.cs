using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace DAoCLivingServer.Launcher;

/// <summary>
/// The client Join Friend starts: this game's original client (connect.exe, login port 10300). The new client is not
/// supported yet, nor is a modern 1.130 client.
/// </summary>
public sealed record JoinClient(string ClientDirectory, string Connector, int LoginPort)
{
    public const int ClassicLoginPort = 10300;

    public static JoinClient For(string runtime)
    {
        string official = Path.Combine(runtime, "client-opendaoc", "app");
        string directory = File.Exists(Path.Combine(official, "game.dll")) ? official : Path.Combine(runtime, "client");
        return new JoinClient(directory, Path.Combine(directory, "connect.exe"), ClassicLoginPort);
    }

    public bool IsInstalled => File.Exists(Connector) && File.Exists(Path.Combine(ClientDirectory, "game.dll"));

    public ProcessStartInfo CreateStartInfo(IPAddress host, string account, string password) =>
        new(Connector)
        {
            WorkingDirectory = ClientDirectory,
            UseShellExecute = false,
            ArgumentList = { "game.dll", host.ToString(), account, password },
        };
}

/// <summary>
/// Input checks and the reachability probe behind the Join Friend window
/// (Living Server 1.2), without the Character passport.
/// </summary>
public static class JoinFriend
{
    /// <summary>The account every install makes for its own player (PortableCredentials). The host already has it.</summary>
    public const string HostAccountName = "offline";

    // A host on Tailscale, the home network or (internet mode) the internet; never this PC or a non-host address.
    public static bool IsAllowedHost(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
            return false;
        byte[] b = address.GetAddressBytes();
        return b[0] != 0 && b[0] < 224 && !(b[0] == 169 && b[1] == 254);
    }

    public static bool TryParseHost(string text, out IPAddress address, out string error)
    {
        text = text.Trim();
        if (!IPAddress.TryParse(text, out IPAddress? parsed) || parsed.AddressFamily != AddressFamily.InterNetwork ||
            !string.Equals(parsed.ToString(), text, StringComparison.Ordinal))
        {
            address = IPAddress.None;
            error = "Enter the host's address in dotted form, such as 100.90.12.34.";
            return false;
        }
        if (!IsAllowedHost(parsed))
        {
            address = IPAddress.None;
            error = "Use the host's Tailscale, home-network or internet address, not this PC's own.";
            return false;
        }
        address = parsed;
        error = string.Empty;
        return true;
    }

    /// <summary>What the guest typed: an invite code, or a host address. The hosts come in the order to try them.</summary>
    public static bool TryParseTarget(string text, int clientPort, out IReadOnlyList<IPAddress> hosts, out string error)
    {
        hosts = [];
        if (text.Contains('.'))
        {
            bool parsed = TryParseHost(text, out IPAddress address, out error);
            if (parsed)
                hosts = [address];
            return parsed;
        }
        if (!InviteCode.TryParse(text, out InviteCode.Invite invite))
        {
            error = $"That invite code isn't right. Copy the whole code from your friend, starting with {InviteCode.Prefix}.";
            return false;
        }
        if (invite.Port != clientPort)
        {
            error = $"This code is for a different game (login port {invite.Port}; this one uses {clientPort}). You both need the same game.";
            return false;
        }
        hosts = invite.Addresses.Where(IsAllowedHost).ToList();
        error = hosts.Count == 0 ? "That invite code has no address this PC can use." : string.Empty;
        return hosts.Count > 0;
    }

    // Join Friend accepts a DNS host name (#1257; owner, 2026-12-18: "build it in 1.3. A host name is resolved to an IPv4
    // address and then passes the same address rules as today"). The client (connect.exe) is handed an address
    // (JoinClient.CreateStartInfo), so the name is resolved at each join and the NAME is what the profile keeps, so a
    // host whose address changes keeps working.

    /// <summary>Looks a host name up. Replaced in tests; the launcher uses <see cref="SystemResolver"/>.</summary>
    public delegate Task<IPAddress[]> HostResolver(string name, CancellationToken cancel);

    /// <summary>How long a name lookup may take before Join Friend gives up (proposed, #1257).</summary>
    public static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(5);

    /// <summary>At most this many resolved addresses are tried, the same cap as an invite code (InviteCode.MaxAddresses).</summary>
    public const int MaxResolvedHosts = InviteCode.MaxAddresses;

    public static Task<IPAddress[]> SystemResolver(string name, CancellationToken cancel) => Dns.GetHostAddressesAsync(name, cancel);

    /// <summary>
    /// The new player-visible text of #1257. PROPOSED wording, not approved by the owner: every string here is listed in
    /// the pull request under "Owner decisions this needs".
    /// </summary>
    public static class HostNameMessages
    {
        public static string NotFound(string name) =>
            $"Could not find \"{name}\". Check the spelling, or ask your friend for their invite code or address.";

        public static string OnlyIpv6(string name) =>
            $"\"{name}\" only has an IPv6 address, and Join Friend needs an IPv4 one. Ask your friend for their invite code or address.";

        public static string NotAllowed(string name) =>
            $"\"{name}\" points to this PC or to an address that is not a host. Use the host's Tailscale, home-network or internet name or address.";

        public static string TimedOut(string name) =>
            $"Looking up \"{name}\" took too long. Check your connection and try again.";
    }

    /// <summary>
    /// Text with a dot that is shaped like a DNS host name: 1-253 characters, dot-separated labels of 1-63 letters, digits
    /// and hyphens (no hyphen at either end), and a last label that is not all digits (so "100.64.1" and "1.2.3.4.5" stay
    /// on the dotted-address path and keep its message). A scheme, a path, a port, a space or an IPv6 literal is not a
    /// host name. A name needs a dot: a text without one is still read as an invite code.
    /// </summary>
    public static bool IsHostName(string text)
    {
        if (text.Length is 0 or > 253 || !text.Contains('.'))
            return false;
        string[] labels = text.Split('.');
        foreach (string label in labels)
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-' || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                return false;
        }
        return !labels[^1].All(char.IsAsciiDigit);
    }

    public sealed record TargetResult(IReadOnlyList<IPAddress> Hosts, string Error)
    {
        public bool Ok => Error.Length == 0;
    }

    /// <summary>
    /// <see cref="TryParseTarget"/> for the Join Friend window, plus host names. A dotted address or an invite code takes
    /// the old path and never calls the resolver. A host name is resolved off the calling (UI) thread with a timeout, only
    /// its IPv4 results count, and those that pass <see cref="IsAllowedHost"/> are the hosts to try, in the order the
    /// resolver gave them (at most <see cref="MaxResolvedHosts"/>), so the first allowed address comes first.
    /// </summary>
    public static async Task<TargetResult> ResolveTargetAsync(string text, int clientPort, HostResolver resolver, TimeSpan timeout)
    {
        string name = text.Trim();
        if (!IsHostName(name))
        {
            bool parsed = TryParseTarget(text, clientPort, out IReadOnlyList<IPAddress> hosts, out string error);
            return new TargetResult(hosts, parsed ? string.Empty : error);
        }

        IPAddress[] addresses;
        using var cancel = new CancellationTokenSource();
        try
        {
            addresses = await Task.Run(() => resolver(name, cancel.Token)).WaitAsync(timeout);
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            cancel.Cancel();
            return new TargetResult([], HostNameMessages.TimedOut(name));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new TargetResult([], HostNameMessages.NotFound(name));
        }

        addresses ??= [];
        List<IPAddress> ipv4 = addresses.Where(address => address.AddressFamily == AddressFamily.InterNetwork).Distinct().ToList();
        if (ipv4.Count == 0)
            return new TargetResult([], addresses.Length == 0 ? HostNameMessages.NotFound(name) : HostNameMessages.OnlyIpv6(name));
        List<IPAddress> allowed = ipv4.Where(IsAllowedHost).Take(MaxResolvedHosts).ToList();
        return allowed.Count == 0
            ? new TargetResult([], HostNameMessages.NotAllowed(name))
            : new TargetResult(allowed, string.Empty);
    }

    /// <summary>The first host that answers on the login port.</summary>
    public static async Task<IPAddress?> FindReachableAsync(IReadOnlyList<IPAddress> hosts, int port, TimeSpan timeoutEach)
    {
        foreach (IPAddress host in hosts)
        {
            if (await CanReachAsync(host, port, timeoutEach))
                return host;
        }
        return null;
    }

    public static bool IsValidAccount(string account) =>
        account.Length is >= 1 and <= 20 && account.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// "offline" is the host's own account (every install has one), so a friend who types it, or copies their own
    /// account.txt, would be refused with "wrong password". Join Friend asks for another name instead.
    /// </summary>
    public static bool IsHostAccountName(string account) =>
        string.Equals(account.Trim(), HostAccountName, StringComparison.OrdinalIgnoreCase);

    /// <summary>A name to offer instead: the Windows user name's letters and digits, or "friend" and four digits.</summary>
    public static string SuggestAccountName(string? userName, Random random)
    {
        string letters = new string((userName ?? string.Empty).Where(char.IsAsciiLetterOrDigit).ToArray());
        if (letters.Length > 20)
            letters = letters[..20];
        if (letters.Length >= 3 && !IsHostAccountName(letters))
            return letters;
        return "friend" + random.Next(1000, 10000).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The account name check with its message: empty when the name can be used.</summary>
    public static string AccountProblem(string account, string? userName, Random random)
    {
        if (!IsValidAccount(account))
            return "Your account name must be 1-20 letters or numbers.";
        if (IsHostAccountName(account))
            return $"\"{HostAccountName}\" is your friend's own account. Pick your own name, for example {SuggestAccountName(userName, random)}.";
        return string.Empty;
    }

    // The legacy client sends 1-20 printable ASCII characters.
    public static bool IsValidPassword(string password) =>
        password.Length is >= 1 and <= 20 && password.All(character => character is >= ' ' and <= '~');

    /// <summary>
    /// The password the client sends (owner's decision, 2026-11-08: every friend has an own password). With the host
    /// password (first login): "~" + a 6-character join token made from it + the own password, at most 13 characters, so
    /// it fits the client's 20 (HostPassword.Combine; the host password itself is never sent). Without it (later logins):
    /// the own password as it is. The host's server keeps only the own password.
    /// </summary>
    public static bool TryLoginPassword(string hostPassword, string ownPassword, out string sent, out string error)
    {
        sent = string.Empty;
        if (hostPassword.Length > 0 && !IsValidPassword(hostPassword))
        {
            error = "The host password is 6-20 printable ASCII characters, as your friend typed it.";
            return false;
        }
        int ownMax = hostPassword.Length > 0 ? DOL.GS.PacketHandler.Client.v168.HostPassword.MaxOwnPasswordLength : 20;
        if (!IsValidPassword(ownPassword) || ownPassword.Length > ownMax)
        {
            error = hostPassword.Length > 0
                ? $"Choose your own password: 1-{ownMax} printable ASCII characters (the host password takes the rest of the client's 20)."
                : "Your password is 1-20 printable ASCII characters.";
            return false;
        }
        int ownMin = DOL.GS.PacketHandler.Client.v168.HostPassword.MinOwnPasswordLength;
        if (hostPassword.Length > 0 && ownPassword.Length < ownMin)
        {
            error = $"Choose your own password: at least {ownMin} characters, so nobody else can guess their way into your account.";
            return false;
        }
        if (hostPassword.Length > 0 && string.Equals(hostPassword, ownPassword, StringComparison.Ordinal))
        {
            error = "Choose your own password, not the host's: anyone with the host password could use your account.";
            return false;
        }
        sent = hostPassword.Length > 0 ? DOL.GS.PacketHandler.Client.v168.HostPassword.Combine(hostPassword, ownPassword) : ownPassword;
        error = string.Empty;
        return true;
    }

    public static async Task<bool> CanReachAsync(IPAddress host, int port, TimeSpan timeout)
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            await client.ConnectAsync(host, port, cancel.Token);
            return client.Connected;
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }
}
