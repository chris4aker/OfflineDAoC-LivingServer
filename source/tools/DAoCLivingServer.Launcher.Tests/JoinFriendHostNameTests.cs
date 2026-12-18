#nullable enable
using System.Net;
using System.Reflection;
using NUnit.Framework;

namespace DAoCLivingServer.Launcher.Tests;

// #1257 (owner, 2026-12-18: "build it in 1.3. A host name is resolved to an IPv4 address and then passes the same address
// rules as today"). Every test uses a stand-in resolver: none touches the network.
public sealed class JoinFriendHostNameTests
{
    private const int Port = 10300;
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(5);

    private sealed class Stub(Func<string, Task<IPAddress[]>> answer)
    {
        public int Calls { get; private set; }
        public string? LastName { get; private set; }

        public Task<IPAddress[]> Resolve(string name, CancellationToken cancel)
        {
            Calls++;
            LastName = name;
            return answer(name);
        }
    }

    private static Stub Answers(params string[] addresses) =>
        new(_ => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray()));

    private static Task<JoinFriend.TargetResult> Resolve(string text, Stub stub, TimeSpan? timeout = null) =>
        JoinFriend.ResolveTargetAsync(text, Port, stub.Resolve, timeout ?? Quick);

    [Test]
    public async Task NameThatResolvesToAnAllowedAddressIsAccepted()
    {
        Stub stub = Answers("100.90.12.34");

        JoinFriend.TargetResult result = await Resolve("  Friend.Example.com ", stub);

        Assert.That(result.Ok, Is.True, result.Error);
        Assert.That(result.Hosts, Is.EqualTo(new[] { IPAddress.Parse("100.90.12.34") }));
        Assert.That(stub.Calls, Is.EqualTo(1));
        Assert.That(stub.LastName, Is.EqualTo("Friend.Example.com"), "the trimmed name is looked up as typed");
    }

    [TestCase("127.0.0.1")]
    [TestCase("127.1.2.3")]
    [TestCase("0.1.2.3")]
    [TestCase("169.254.10.10")]
    [TestCase("224.0.0.1")]
    public async Task NameThatResolvesToALoopbackOrNonHostAddressIsRefused(string address)
    {
        JoinFriend.TargetResult result = await Resolve("friend.example.com", Answers(address));

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Hosts, Is.Empty);
        Assert.That(result.Error, Is.EqualTo(JoinFriend.HostNameMessages.NotAllowed("friend.example.com")));
    }

    [Test]
    public async Task NameWithOnlyIpv6ResultsIsRefusedWithItsOwnMessage()
    {
        JoinFriend.TargetResult result = await Resolve("friend.example.com", Answers("2001:db8::1", "::1"));

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Error, Is.EqualTo(JoinFriend.HostNameMessages.OnlyIpv6("friend.example.com")));
        Assert.That(result.Error, Is.Not.EqualTo(JoinFriend.HostNameMessages.NotFound("friend.example.com")));
    }

    [Test]
    public async Task IpV6ResultsAreIgnoredWhenAnIpv4ResultIsThere()
    {
        JoinFriend.TargetResult result = await Resolve("friend.example.com", Answers("2001:db8::1", "203.0.113.25"));

        Assert.That(result.Hosts, Is.EqualTo(new[] { IPAddress.Parse("203.0.113.25") }));
    }

    [Test]
    public async Task UnresolvableNameGivesItsMessage()
    {
        var failing = new Stub(_ => Task.FromException<IPAddress[]>(new System.Net.Sockets.SocketException(11001)));
        JoinFriend.TargetResult result = await Resolve("nope.example.com", failing);
        Assert.That(result.Ok, Is.False);
        Assert.That(result.Error, Is.EqualTo(JoinFriend.HostNameMessages.NotFound("nope.example.com")));

        JoinFriend.TargetResult empty = await Resolve("nope.example.com", Answers());
        Assert.That(empty.Error, Is.EqualTo(JoinFriend.HostNameMessages.NotFound("nope.example.com")));

        var throwing = new Stub(_ => throw new InvalidOperationException("resolver broke"));
        JoinFriend.TargetResult thrown = await Resolve("nope.example.com", throwing);
        Assert.That(thrown.Error, Is.EqualTo(JoinFriend.HostNameMessages.NotFound("nope.example.com")), "a resolver that throws is a failed lookup");
    }

    [Test]
    public async Task LookupThatNeverAnswersTimesOut()
    {
        var never = new Stub(_ => new TaskCompletionSource<IPAddress[]>().Task);

        JoinFriend.TargetResult result = await Resolve("slow.example.com", never, TimeSpan.FromMilliseconds(200));

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Error, Is.EqualTo(JoinFriend.HostNameMessages.TimedOut("slow.example.com")));
    }

    [Test]
    public async Task ABlockingResolverDoesNotBlockTheCaller()
    {
        // A resolver that blocks its thread (as a real DNS call can) must not hold the calling (UI) thread: the call returns
        // a task at once and gives up at the timeout.
        using var release = new ManualResetEventSlim();
        var blocking = new Stub(_ =>
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return Task.FromResult(Array.Empty<IPAddress>());
        });
        var started = System.Diagnostics.Stopwatch.StartNew();

        Task<JoinFriend.TargetResult> pending = Resolve("slow.example.com", blocking, TimeSpan.FromMilliseconds(1000));

        Assert.That(started.ElapsedMilliseconds, Is.LessThan(500), "the call returned before the lookup finished");
        JoinFriend.TargetResult result = await pending;
        release.Set();
        Assert.That(result.Error, Is.EqualTo(JoinFriend.HostNameMessages.TimedOut("slow.example.com")));
    }

    [Test]
    public async Task SeveralAddressesKeepTheirOrderAndTheFirstAllowedOneComesFirst()
    {
        Stub stub = Answers("127.0.0.1", "169.254.1.1", "203.0.113.25", "100.90.12.34", "203.0.113.25", "10.0.0.7", "192.168.1.20");

        JoinFriend.TargetResult result = await Resolve("friend.example.com", stub);

        Assert.That(result.Hosts[0], Is.EqualTo(IPAddress.Parse("203.0.113.25")), "the first address that passes IsAllowedHost");
        Assert.That(result.Hosts, Is.EqualTo(new[] { IPAddress.Parse("203.0.113.25"), IPAddress.Parse("100.90.12.34"), IPAddress.Parse("10.0.0.7") }),
            "not allowed addresses and repeats are dropped; at most MaxResolvedHosts are kept");
    }

    [TestCase("100.64.0.1")]
    [TestCase("203.0.113.25")]
    [TestCase(" 192.168.1.20 ")]
    [TestCase("127.0.0.1")]
    [TestCase("169.254.1.1")]
    [TestCase("100.64.1")]
    [TestCase("1.2.3.4.5")]
    [TestCase("999.1.1.1")]
    public async Task DottedAddressBehavesAsBeforeAndNeverCallsTheResolver(string text)
    {
        Stub stub = Answers("203.0.113.25");

        JoinFriend.TargetResult result = await Resolve(text, stub);

        bool oldOk = JoinFriend.TryParseTarget(text, Port, out IReadOnlyList<IPAddress> oldHosts, out string oldError);
        Assert.That(result.Ok, Is.EqualTo(oldOk));
        Assert.That(result.Hosts, Is.EqualTo(oldHosts));
        Assert.That(result.Error, Is.EqualTo(oldError));
        Assert.That(stub.Calls, Is.Zero);
    }

    [Test]
    public async Task DottedAddressErrorTextIsUnchanged()
    {
        Stub stub = Answers("203.0.113.25");

        Assert.That((await Resolve("100.64.1", stub)).Error, Is.EqualTo("Enter the host's address in dotted form, such as 100.90.12.34."));
        Assert.That((await Resolve("127.0.0.1", stub)).Error, Is.EqualTo("Use the host's Tailscale, home-network or internet address, not this PC's own."));
        Assert.That(stub.Calls, Is.Zero);
    }

    [Test]
    public async Task InviteCodeTakesTheOldPathAndNeverCallsTheResolver()
    {
        Stub stub = Answers("203.0.113.25");
        string code = InviteCode.Create([IPAddress.Parse("100.90.12.34")], Port);

        JoinFriend.TargetResult result = await Resolve(code, stub);

        Assert.That(result.Hosts, Is.EqualTo(new[] { IPAddress.Parse("100.90.12.34") }));
        Assert.That((await Resolve("not a code", stub)).Error, Does.Contain("invite code isn't right"));
        Assert.That(stub.Calls, Is.Zero);
    }

    [TestCase("http://friend.example.com")]
    [TestCase("https://friend.example.com/play")]
    [TestCase("friend.example.com/play")]
    [TestCase("friend.example.com:10300")]
    [TestCase("user@friend.example.com")]
    [TestCase("friend example.com")]
    [TestCase("friend..example.com")]
    [TestCase(".example.com")]
    [TestCase("friend.example.com.")]
    [TestCase("-friend.example.com")]
    [TestCase("friend-.example.com")]
    [TestCase("under_score.example.com")]
    [TestCase("fr\u00e4nd.example.com")]
    [TestCase("[2001:db8::1]")]
    [TestCase("2001:db8::1")]
    [TestCase("friend.example.123")]
    [TestCase("")]
    [TestCase("   ")]
    public async Task MalformedInputIsRefusedWithoutCallingTheResolver(string text)
    {
        Stub stub = Answers("203.0.113.25");

        JoinFriend.TargetResult result = await Resolve(text, stub);

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Error, Is.Not.Empty);
        Assert.That(JoinFriend.IsHostName(text.Trim()), Is.False);
        Assert.That(stub.Calls, Is.Zero);
    }

    [Test]
    public async Task OverLongNamesAreRefusedWithoutCallingTheResolver()
    {
        Stub stub = Answers("203.0.113.25");
        string longLabel = new string('a', 64) + ".example.com";
        string longName = string.Join(".", Enumerable.Repeat("abcdefghi", 26)) + ".com"; // 263 characters

        Assert.That((await Resolve(longLabel, stub)).Ok, Is.False);
        Assert.That((await Resolve(longName, stub)).Ok, Is.False);
        Assert.That(stub.Calls, Is.Zero);
        Assert.That(JoinFriend.IsHostName(new string('a', 63) + ".example.com"), Is.True, "a 63-character label is the limit");
    }

    [TestCase("friend.example.com")]
    [TestCase("play.my-server.example.org")]
    [TestCase("mypc.tailnet-1234.ts.net")]
    [TestCase("a.b")]
    [TestCase("1.2.3.4.nip.io")]
    public void NamesShapedLikeHostNamesAreRecognised(string text) => Assert.That(JoinFriend.IsHostName(text), Is.True);

    [TestCase("mypc")]
    [TestCase("LS-ABCD-EFGH")]
    [TestCase("100.64.0.1")]
    public void TextWithoutADotOrOnlyNumbersIsNotAHostName(string text) => Assert.That(JoinFriend.IsHostName(text), Is.False);

    [Test]
    public void TheSavedProfileKeepsTheNameNotTheAddress()
    {
        string directory = Path.Combine(Path.GetTempPath(), "odc-join-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "join-friend.json");
        try
        {
            JoinFriendProfile.Save(path, "friend.example.com", "Aaron", "S3cret!pw", rememberPassword: false);

            Assert.That(JoinFriendProfile.Load(path).HostAddress, Is.EqualTo("friend.example.com"));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }
}

// The window's call site: a host name typed into the box is resolved by the form's resolver (no network), and the result
// decides whether the join goes on. The client is not installed in the temporary runtime, so an accepted target ends at
// "The game client is missing" and never starts anything.
[TestFixture, NonParallelizable, Apartment(ApartmentState.STA)]
public sealed class JoinFriendFormHostNameTests
{
    private static readonly Type FormType = Assembly.Load("DAoCLivingServer").GetType("DAoCLivingServer.Launcher.JoinFriendForm")!;

    private static T Field<T>(object form, string name) =>
        (T)FormType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;

    private static async Task<string> Join(string hostText, JoinFriend.HostResolver resolver)
    {
        string runtime = Path.Combine(Path.GetTempPath(), "odc-joinname-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtime);
        try
        {
            using var form = (Form)Activator.CreateInstance(FormType, runtime)!;
            FormType.GetProperty("Resolver", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(form, resolver);
            Field<TextBox>(form, "_hostAddress").Text = hostText;
            Field<TextBox>(form, "_guestAccount").Text = "Aaron";
            Field<TextBox>(form, "_password").Text = "aaron-pw";
            await (Task)FormType.GetMethod("JoinAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null)!;
            return Field<Label>(form, "_status").Text;
        }
        finally
        {
            Directory.Delete(runtime, true);
        }
    }

    [Test]
    public async Task TheBoxAcceptsAHostNameAndTheCaptionSaysSo()
    {
        string status = await Join("friend.example.com", (_, _) => Task.FromResult(new[] { IPAddress.Parse("203.0.113.25") }));

        Assert.That(status, Is.EqualTo("The game client is missing. Restore connect.exe and game.dll in the client folder."),
            "the name was accepted and the join went on to the client check");
    }

    [Test]
    public async Task AHostNameThatResolvesToLoopbackStopsTheJoinWithItsMessage()
    {
        string status = await Join("friend.example.com", (_, _) => Task.FromResult(new[] { IPAddress.Loopback }));

        Assert.That(status, Is.EqualTo(JoinFriend.HostNameMessages.NotAllowed("friend.example.com")));
    }

    [Test]
    public async Task AnUnresolvableHostNameStopsTheJoinWithItsMessage()
    {
        string status = await Join("friend.example.com", (_, _) => Task.FromResult(Array.Empty<IPAddress>()));

        Assert.That(status, Is.EqualTo(JoinFriend.HostNameMessages.NotFound("friend.example.com")));
    }

    [Test]
    public async Task ADottedAddressNeverReachesTheFormsResolver()
    {
        int calls = 0;
        string status = await Join("203.0.113.25", (_, _) =>
        {
            calls++;
            return Task.FromResult(Array.Empty<IPAddress>());
        });

        Assert.That(calls, Is.Zero);
        Assert.That(status, Is.EqualTo("The game client is missing. Restore connect.exe and game.dll in the client folder."));
    }

    [Test]
    public void TheHostBoxHoldsAHostNameAndItsCaptionNamesHostNames()
    {
        string runtime = Path.Combine(Path.GetTempPath(), "odc-joinname-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtime);
        try
        {
            using var form = (Form)Activator.CreateInstance(FormType, runtime)!;
            Assert.That(Field<TextBox>(form, "_hostAddress").MaxLength, Is.EqualTo(253), "the longest DNS name");
            var captions = new List<string>();
            void Collect(Control root)
            {
                foreach (Control child in root.Controls)
                {
                    if (child is Label label)
                        captions.Add(label.Text);
                    Collect(child);
                }
            }
            Collect(form);
            Assert.That(captions, Does.Contain("Invite code from your friend (or their address or host name)"));
        }
        finally
        {
            Directory.Delete(runtime, true);
        }
    }
}
