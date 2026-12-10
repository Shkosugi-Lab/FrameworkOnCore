using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FrameworkOnCore.Runtime.Tests.Security;

/// <summary>
/// URL Rewrite's outbound rules (system.webServer/rewrite/outboundRules) as the port runs them (IisUrlRewrite's outbound
/// part, OutboundRewrite) against what IIS 10 with URL Rewrite 2.1 answered (iis-golden/iis-outbound.json, recorded by
/// iis-golden/outbound.ps1): the same site (Outbound/OutboundSite: a folder for each set of rules, OutboundFolders), the
/// same requests, each answer's status line, the headers rules change and its body compared (what differs:
/// OutboundAllowed, why each).
/// </summary>
[Collection("CodeDom")]
public sealed class OutboundTests : IClassFixture<OutboundTests.Server>
{
    public sealed class Server : IDisposable
    {
        // The site with the IIS server's settings it was recorded with (as the converter's --iis-profile gives them).
        readonly Lazy<PortServer> server = new(() => new PortServer(root =>
        {
            OutboundSite.Write(root);
            File.WriteAllText(Path.Combine(root, "iis-profile.config"), File.ReadAllText(ProfileFile).Replace("{root}", root));
        }, OutboundSite.Delete));
        internal Target Target => new() { Port = server.Value.Port, Root = server.Value.Root };
        internal string Output => server.IsValueCreated ? server.Value.Output : "";
        public void Dispose() { if (server.IsValueCreated) server.Value.Dispose(); }
    }

    readonly Server server;

    public OutboundTests(Server server) => this.server = server;

    static string Folder([CallerFilePath] string file = null) => Path.GetDirectoryName(file);
    static string GoldenFile => Path.Combine(Folder(), "iis-golden", "iis-outbound.json");
    static string ProfileFile => Path.Combine(Folder(), "iis-golden", "iis-outbound-profile.config");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    sealed class Golden
    {
        [JsonPropertyName("comment")] public string Comment { get; set; }
        [JsonPropertyName("server")] public string Server { get; set; }
        [JsonPropertyName("answers")] public Dictionary<string, string> Answers { get; set; }
    }

    static readonly Lazy<Golden> golden = new(() => JsonSerializer.Deserialize<Golden>(File.ReadAllText(GoldenFile), Json));

    static string Key(OutboundFolder folder, string request) => folder.Id + ": " + request;

    static string Send(Target target, OutboundFolder folder, Func<Target, string, RawHttp.Answer[]> send) => Send(target, folder, send, out _);

    // (the answers too: their error pages' details for a failure's message)
    static string Send(Target target, OutboundFolder folder, Func<Target, string, RawHttp.Answer[]> send, out RawHttp.Answer[] answers)
    {
        answers = send(target, "/o/" + folder.Id);
        return string.Join(" || ", answers.Select(a => OutboundSite.Summary(a, target)));
    }

    public static IEnumerable<object[]> Cases =>
        OutboundFolders.All.SelectMany(f => f.Requests.Select(r => new object[] { f.Id, r.Name }));

    // ---- the recording (iis-golden/outbound.ps1)

    /// <summary>Runs only under the recorder (FOC_IIS_OUTBOUND=port;folder: IIS's throwaway site over the folder).</summary>
    public sealed class RecordFactAttribute : FactAttribute
    {
        public RecordFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FOC_IIS_OUTBOUND") == null) Skip = "the recording of IIS's answers to outbound rules: iis-golden/outbound.ps1";
        }
    }

    [RecordFact]
    public void Record()
    {
        var parts = Environment.GetEnvironmentVariable("FOC_IIS_OUTBOUND").Split(';');
        var target = new Target { Port = int.Parse(parts[0]), Root = parts[1], Iis = true };
        OutboundSite.Write(target.Root);
        for (var i = 0; i < 60 && target.Get("/o/a/x.probe").Status != 200; i++) Thread.Sleep(1000);
        var answers = new Dictionary<string, string>();
        foreach (var folder in OutboundFolders.All)
            foreach (var (name, send) in folder.Requests)
                answers[Key(folder, name)] = Send(target, folder, send);
        var version = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\InetStp", "VersionString", null) as string;
        var rewrite = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(Environment.SystemDirectory, "inetsrv", "rewrite.dll")).FileVersion;
        var file = new Golden
        {
            Comment = "IIS's answers to URL Rewrite's outbound rules (OutboundTests): recorded by outbound.ps1, do not edit.",
            Server = "IIS " + version + ", URL Rewrite " + rewrite + " on " + Environment.OSVersion.VersionString + ", " + System.Globalization.CultureInfo.InstalledUICulture.Name,
            Answers = answers,
        };
        File.WriteAllText(GoldenFile, JsonSerializer.Serialize(file, Json).Replace("\r\n", "\n") + "\n");
    }

    // IIS's output cache (a profile of .probe) and a page System.Web flushed (its own chunks: their sizes written in the
    // body, "Transfer-Encoding: chunked" its header): the page kept (on the second request: frequentHitThreshold 2) is
    // answered from the cache as it was answered, its bytes the page's, without the chunks' sizes (which it kept, and
    // sent with a Content-Length: the page was "6\r\n<html>...").
    [Fact]
    public void A_flushed_page_kept_by_the_output_cache_is_answered_as_it_was()
    {
        var target = server.Target;
        var answers = Enumerable.Range(0, 3).Select(_ => target.Get("/o/output-cache/x.probe?do=chunks&flushed=1")).ToList();
        Assert.All(answers, a => Assert.Equal(200, a.Status));
        Assert.StartsWith("<html><body>", answers[0].Text);
        Assert.Equal(answers[0].Text, answers[1].Text);
        Assert.Equal(answers[0].Text, answers[2].Text);
    }

    // ---- the port against IIS

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_port_answers_as_IIS(string folderId, string request)
    {
        Assert.True(File.Exists(GoldenFile), "no IIS answers: record them (iis-golden/outbound.ps1)");
        var folder = OutboundFolders.All.Single(f => f.Id == folderId);
        var (_, send) = folder.Requests.Single(r => r.Name == request);
        Assert.True(golden.Value.Answers.TryGetValue(Key(folder, request), out var iis), "no IIS answer for " + Key(folder, request) + ": record again (iis-golden/outbound.ps1)");
        var target = server.Target;
        var port = Send(target, folder, send, out var answers);
        if (port == iis) return;
        var why = OutboundAllowed.Why(folder, request, iis, port);
        Assert.True(why != null, Key(folder, request) + "\n  IIS : " + iis + "\n  port: " + port +
            string.Concat(answers.Select((a, i) => ErrorPage.Line(a.Text, "  port's error" + (answers.Length > 1 ? " (answer " + (i + 1) + ")" : "") + ": "))));
    }
}

/// <summary>Where the port's answer to an outbound case may be another than IIS's (OutboundTests), each with why (null: it may not).</summary>
static class OutboundAllowed
{
    public static string Why(OutboundFolder folder, string request, string iis, string port)
    {
        static (string Head, string Body) Split(string answer)
        {
            var at = answer.IndexOf(" | body: ", StringComparison.Ordinal);
            return at < 0 ? (answer, "") : (answer[..at], answer[(at + 9)..]);
        }
        var (iisHead, _) = Split(iis);
        var (portHead, portBody) = Split(port);
        // A tag cut by a flush: IIS 10 with URL Rewrite 2.1 leaves it as it was (the cut in its name, an attribute's name, a
        // value's quotes) or sends its attribute's rest twice, rewritten (the cut in the value): its defect (iis-outbound.json,
        // "split at"); the port rewrites the tag whole, as it does an answer that is not flushed.
        var whole = folder.Id == "split" ? "<p><a id=\"i\" href=\"/new/s\">x /old/t</a></p>" :
            folder.Id == "a" && request.StartsWith("chunks page", StringComparison.Ordinal) ? "<html><body><a href=\"/new/c1\">one</a><a href=\"/new/c2\">two</a><a href=\"/new/c3\">three</a></body></html>" : null;
        if (whole != null && iisHead == portHead && portBody == whole)
            return "a tag cut by a flush: IIS leaves it or sends its rest twice; the port rewrites it whole";
        return null;
    }
}
