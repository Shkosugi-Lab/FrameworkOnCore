using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using FrameworkOnCore.Runtime.Tests.Security;

namespace FrameworkOnCore.Runtime.Tests.Web.ControlSweep;

/// <summary>
/// The generated sweep of the Web Forms controls (tests/README.md's table): every case of SweepCatalog (a control, one
/// property declared in its markup at one value, or a known pair) is a page of SweepSite; its answers (SweepClient: the
/// page, the form posted back, its input changed, its postback) on the port (PortServer: the converted application's host
/// over the site's folder, the pages compiled by the port) are held to what .NET Framework 4.8 on IIS answered
/// (golden/&lt;Control&gt;.json.gz, recorded by record.ps1), apart from the differences known-differences.json gives a
/// reason for. A difference is written into the assertion's message and, whole, into the temporary folder
/// (foc-sweep/&lt;Control&gt;.diff.txt).
/// </summary>
[Collection("CodeDom")]
public sealed class ControlSweepTests : IClassFixture<ControlSweepTests.Server>
{
    /// <summary>The port's server of the sweep's site, one for the class.</summary>
    public sealed class Server : IDisposable
    {
        // (Windows' culture data, NLS, as a converted application's runtimeconfig has it: System.Globalization.UseNls; ICU's
        // en-US writes a negative currency "-$2.00", .NET Framework's and NLS's "($2.00)")
        readonly Lazy<PortServer> server = new(() => new PortServer(root => SweepSite.Write(root, SweepCatalog.Cases()), Delete,
            environment: new Dictionary<string, string> { ["DOTNET_SYSTEM_GLOBALIZATION_USENLS"] = OperatingSystem.IsWindows() ? "1" : null }));
        internal PortServer Value => server.Value;
        public void Dispose() { if (server.IsValueCreated) server.Value.Dispose(); }

        static void Delete(string root)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try { if (Directory.Exists(root)) Directory.Delete(root, true); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
            }
        }
    }

    readonly Server server;

    public ControlSweepTests(Server server) => this.server = server;

    static string Folder([CallerFilePath] string file = null) => Path.GetDirectoryName(file);

    static string GoldenFile(string control) => Path.Combine(Folder(), "golden", control + ".json.gz");

    /// <summary>The requests at the same time (IIS and the port answer them in parallel; the cases do not share state).</summary>
    const int Parallel = 4;

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// A control's golden: its pages' lines once each (Lines), every case's states as the indexes of their lines (a page's
    /// head, its scripts and its form's fields are the same in most cases: the file is a tenth of the pages' text, then
    /// gzip's).
    /// </summary>
    public sealed class Golden
    {
        public string Comment { get; set; }
        public string Server { get; set; }
        public List<string> Lines { get; set; } = new();
        public SortedDictionary<string, GoldenCase> Cases { get; set; } = new(StringComparer.Ordinal);

        public sealed class GoldenCase
        {
            public string Page { get; set; }
            public SortedDictionary<string, string> States { get; set; } = new(StringComparer.Ordinal);
        }

        public static Golden Read(string file)
        {
            using var stream = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
            return JsonSerializer.Deserialize<Golden>(stream, Json);
        }

        public void Write(string file)
        {
            using var stream = new GZipStream(File.Create(file), CompressionLevel.SmallestSize);
            JsonSerializer.Serialize(stream, this, Json);
        }

        public IReadOnlyList<string> State(string name, string state) =>
            Cases[name].States[state].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(i => Lines[int.Parse(i)]).ToList();

        public static Golden Of(IEnumerable<(SweepCase Case, SortedDictionary<string, IReadOnlyList<string>> States)> results)
        {
            var golden = new Golden();
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (sweepCase, states) in results)
            {
                var goldenCase = new GoldenCase { Page = sweepCase.Page };
                foreach (var (state, lines) in states)
                    goldenCase.States[state] = string.Join(" ", lines.Select(line =>
                    {
                        if (!index.TryGetValue(line, out var i)) { i = golden.Lines.Count; index[line] = i; golden.Lines.Add(line); }
                        return i.ToString();
                    }));
                golden.Cases[sweepCase.Name] = goldenCase;
            }
            return golden;
        }
    }

    /// <summary>Every case's answers from a server (its site's folder: masked in messages).</summary>
    static async Task<List<(SweepCase Case, SortedDictionary<string, IReadOnlyList<string>> States)>> Run(string url, string folder, IReadOnlyList<SweepCase> cases)
    {
        using var client = new SweepClient(url, folder);
        var results = new (SweepCase, SortedDictionary<string, IReadOnlyList<string>>)[cases.Count];
        await System.Threading.Tasks.Parallel.ForEachAsync(Enumerable.Range(0, cases.Count), new ParallelOptions { MaxDegreeOfParallelism = Parallel },
            async (i, _) => results[i] = (cases[i], await client.Run(cases[i])));
        return results.ToList();
    }

    public static IEnumerable<object[]> Controls => SweepCatalog.Controls.Select(c => new object[] { c.Name });

    // ---- the port

    [Theory]
    [MemberData(nameof(Controls))]
    public async Task Port(string control)
    {
        Assert.True(File.Exists(GoldenFile(control)), "no golden for " + control + ": record.ps1 -Control " + control);
        var golden = Golden.Read(GoldenFile(control));
        var cases = SweepCatalog.Cases(control);
        // The first request compiles the site's App_Code (the port's server is the class's: once).
        await WarmUp("http://127.0.0.1:" + server.Value.Port);
        var results = await Run("http://127.0.0.1:" + server.Value.Port, server.Value.Root, cases);
        var known = KnownDifference.For(control);
        var report = new StringBuilder();
        var differing = 0;
        var compared = 0;
        foreach (var name in golden.Cases.Keys.Except(cases.Select(c => c.Name)))
        {
            differing++;
            report.Append("## ").Append(name).Append(": recorded, not generated any more (record.ps1 again)\n\n");
        }
        foreach (var (sweepCase, states) in results)
        {
            if (!golden.Cases.TryGetValue(sweepCase.Name, out var goldenCase))
            {
                differing++;
                report.Append("## ").Append(sweepCase.Name).Append(": not recorded (record.ps1 again)\n\n");
                continue;
            }
            foreach (var state in goldenCase.States.Keys.Union(states.Keys).OrderBy(s => s, StringComparer.Ordinal))
            {
                compared++;
                var expected = goldenCase.States.ContainsKey(state) ? golden.State(sweepCase.Name, state) : new[] { "(no such request)" };
                var actual = states.TryGetValue(state, out var lines) ? lines : new[] { "(no such request)" };
                var rules = known.Where(k => k.Applies(sweepCase.Name, state)).ToList();
                var expectedKept = expected.Where(l => !rules.Any(r => r.Masks(l))).Select(l => rules.Aggregate(l, (line, r) => r.Rewrite(line))).ToList();
                var actualKept = actual.Where(l => !rules.Any(r => r.Masks(l))).Select(l => rules.Aggregate(l, (line, r) => r.Rewrite(line))).ToList();
                if (expectedKept.SequenceEqual(actualKept)) { foreach (var rule in rules) rule.Used = true; continue; }
                differing++;
                report.Append("## ").Append(sweepCase.Name).Append(" [").Append(state).Append("] (").Append(sweepCase.Page).Append(")\n");
                report.Append(Diff(expectedKept, actualKept)).Append('\n');
            }
        }
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "foc-sweep")).FullName;
        var file = Path.Combine(folder, control + ".diff.txt");
        File.WriteAllText(file, report.ToString());
        Assert.True(differing == 0, $"{control}: {differing} of {compared} answers differ from IIS's ({file}):\n" + Truncate(report.ToString(), 6000));
    }

    static string Truncate(string text, int length) => text.Length <= length ? text : text[..length] + "\n...";

    /// <summary>The lines that differ, with two of context: "-" IIS's, "+" the port's.</summary>
    internal static string Diff(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        var start = 0;
        while (start < expected.Count && start < actual.Count && expected[start] == actual[start]) start++;
        int endExpected = expected.Count, endActual = actual.Count;
        while (endExpected > start && endActual > start && expected[endExpected - 1] == actual[endActual - 1]) { endExpected--; endActual--; }
        var text = new StringBuilder();
        for (var i = Math.Max(0, start - 2); i < start; i++) text.Append("  ").Append(expected[i]).Append('\n');
        for (var i = start; i < endExpected && i < start + 40; i++) text.Append("- ").Append(expected[i]).Append('\n');
        for (var i = start; i < endActual && i < start + 40; i++) text.Append("+ ").Append(actual[i]).Append('\n');
        for (var i = endExpected; i < Math.Min(expected.Count, endExpected + 2); i++) text.Append("  ").Append(expected[i]).Append('\n');
        return text.ToString();
    }

    static async Task WarmUp(string url)
    {
        using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        for (var attempt = 0; attempt < 60; attempt++)
        {
            try { if ((await client.GetAsync(url + "/default.aspx")).IsSuccessStatusCode) return; }
            catch (System.Net.Http.HttpRequestException) { }
            await Task.Delay(1000);
        }
    }

    // ---- the recording (record.ps1)

    /// <summary>Runs only under the recorder (FOC_SWEEP_RECORD=port;folder[;controls]: IIS's throwaway site over the folder).</summary>
    public sealed class RecordFactAttribute : FactAttribute
    {
        public RecordFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FOC_SWEEP_RECORD") == null) Skip = "the recording of IIS's answers: Web/ControlSweep/record.ps1";
        }
    }

    [RecordFact]
    public async Task Record()
    {
        var parts = Environment.GetEnvironmentVariable("FOC_SWEEP_RECORD").Split(';');
        var url = "http://127.0.0.1:" + parts[0];
        var root = parts[1];
        var only = parts.Length > 2 && parts[2].Length > 0 ? parts[2].Split(',').ToHashSet(StringComparer.Ordinal) : null;
        var all = SweepCatalog.Cases();
        SweepSite.Write(root, all);
        await WarmUp(url);
        var server = "IIS " + Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\InetStp", "VersionString", null) + ", .NET Framework 4.8 (System.Web " +
            System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\System.Web.dll")).FileVersion + ")";
        Directory.CreateDirectory(Path.Combine(Folder(), "golden"));
        foreach (var control in SweepCatalog.Controls.Select(c => c.Name).Where(c => only == null || only.Contains(c)))
        {
            var golden = Golden.Of(await Run(url, root, all.Where(c => c.Control == control).ToList()));
            golden.Comment = "IIS's answers to the control sweep's cases of " + control + " (ControlSweepTests): recorded by record.ps1, do not edit.";
            golden.Server = server;
            golden.Write(GoldenFile(control));
        }
    }

    // ---- known differences

    /// <summary>
    /// A difference the port is allowed (known-differences.json): in the cases (control, case: a regular expression of the
    /// case's name, state: of the request's), the lines a regular expression matches are left out of both sides; why, in
    /// reason.
    /// </summary>
    sealed class KnownDifference
    {
        public string Control { get; set; }
        public string Case { get; set; }
        public string State { get; set; }
        public string Line { get; set; }
        /// <summary>The matched part written so on both sides (the rest of the line still compared), instead of the line left out.</summary>
        public string Replace { get; set; }
        /// <summary>"linux", "windows": only there (the platform's own data); else everywhere.</summary>
        public string Platform { get; set; }
        public string Reason { get; set; }
        internal bool Used;

        public bool Applies(string name, string state) =>
            (Platform == null || (Platform == "linux" ? OperatingSystem.IsLinux() : Platform == "windows" && OperatingSystem.IsWindows())) &&
            (Case == null || Regex.IsMatch(name, Case)) && (State == null || Regex.IsMatch(state, State));

        public bool Masks(string line) => Replace == null && Regex.IsMatch(line, Line);

        public string Rewrite(string line) => Replace == null ? line : Regex.Replace(line, Line, Replace);

        public static List<KnownDifference> For(string control)
        {
            var file = Path.Combine(Folder(), "known-differences.json");
            if (!File.Exists(file)) return new();
            return JsonSerializer.Deserialize<List<KnownDifference>>(File.ReadAllText(file), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })
                .Where(k => k.Control == null || Regex.IsMatch(control, "^(" + k.Control + ")$")).ToList();
        }
    }

    // ---- the generator's own

    /// <summary>The generator makes every control's cases, with a page of its own each (no two the same name).</summary>
    [Fact]
    public void Catalog()
    {
        var cases = SweepCatalog.Cases();
        Assert.Empty(cases.GroupBy(c => c.Name).Where(g => g.Count() > 1).Select(g => g.Key));
        foreach (var control in SweepCatalog.Controls)
            Assert.True(cases.Count(c => c.Control == control.Name) > 1, control.Name);
        // The coverage: each control's cases and properties (foc-sweep/catalog.txt).
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "foc-sweep")).FullName;
        File.WriteAllLines(Path.Combine(folder, "catalog.txt"), SweepCatalog.Controls.Select(control =>
            control.Name + "\t" + cases.Count(c => c.Control == control.Name) + " cases\t" +
            cases.Where(c => c.Control == control.Name && c.Property is not (null or "(pair)")).Select(c => c.Property).Distinct().Count() + " properties\t" +
            cases.Count(c => c.Control == control.Name && c.Property == "(pair)") + " pairs")
            .Append("all\t" + cases.Count + " cases"));
    }
}
