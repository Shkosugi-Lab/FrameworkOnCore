using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FrameworkOnCore.Runtime.Tests.Stress;

/// <summary>
/// Requests that overlap and the application's lifetime, compared with IIS: the session's lock, the cache from requests and
/// threads at once, the output cache's first requests, Application_Start and _End, a restart (web.config, bin, App_Code,
/// Global.asax, UnloadAppDomain) while a request runs, the stop protocol (a registered object, a background work item),
/// static state after a restart, the session's expiry, the idle timeout, the host's stop. Each scenario (LifetimeScenarios)
/// runs on the port's server (StressServer, supervised as the converter's Program runs it) over LifetimeSite's files, and
/// what it saw is compared with what it saw on IIS 10 (iis-golden/lifetime.json, recorded by iis-golden/record.ps1 on
/// this machine; orders and counts, not times). The differences the port keeps are the scenario's in PortDifferences.
/// </summary>
[Collection("CodeDom")]
[Trait(Stress.Category, Stress.Name)]
public sealed class LifetimeTests
{
    static string Folder([CallerFilePath] string file = null) => Path.GetDirectoryName(file);

    static string GoldenFile => Path.Combine(Folder(), "iis-golden", "lifetime.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public sealed class Golden
    {
        public string Comment { get; set; }
        public string Server { get; set; }
        public List<Recorded> Scenarios { get; set; }
    }

    public sealed class Recorded
    {
        public string Name { get; set; }
        public List<string> Observations { get; set; }
    }

    static Golden Read() => File.Exists(GoldenFile) ? JsonSerializer.Deserialize<Golden>(File.ReadAllText(GoldenFile), Json) : new Golden { Scenarios = new() };

    /// <summary>
    /// What the port sees otherwise than IIS, and keeps (each the reason): the scenario's lines replaced (IIS's line, the
    /// port's). Empty when there is none.
    /// </summary>
    static readonly Dictionary<string, (string Iis, string Port)[]> PortDifferences = new[] { "web.config", "bin", "App_Code", "Global.asax", "UnloadAppDomain" }
        .ToDictionary(what => "a restart while a request runs: " + what, _ => new[]
        {
            // IIS recycles the AppDomain overlapped: the next request is the new application's at once, while the old one's
            // requests complete. The port's application is a worker process: the next one starts when the old one has ended
            // (its requests, its Application_End); the request waits for it (in the listening socket's queue), and is
            // answered by it (PORT-CANDIDATES.md).
            ("N end before S end: True", "N end before S end: False"),
            ("app2 Application_Start before app1 Application_End: True", "app2 Application_Start before app1 Application_End: False"),
        })
        .Concat(new Dictionary<string, (string, string)[]>
        {
            // No Thread.Abort on .NET: a request beyond executionTimeout is answered "Request timed out." when its code has
            // ended (ASP.NET aborts the thread: the code does not go on).
            ["executionTimeout under load"] = new[]
            {
                ("ended: 0 of 4", "ended: 4 of 4"),
                ("app1 events: Application_Start, work item starts, Application_Start ends, T start, T start, T start, T start",
                    "app1 events: Application_Start, work item starts, Application_Start ends, T start, T start, T start, T start, T end, T end, T end, T end"),
            },
        }).ToDictionary(p => p.Key, p => p.Value);

    public static IEnumerable<object[]> Names => LifetimeScenarios.All.Select(s => new object[] { s.Name });

    [Theory]
    [MemberData(nameof(Names))]
    public async Task The_port_sees_what_IIS_saw(string name)
    {
        var scenario = LifetimeScenarios.All.Single(s => s.Name == name);
        var recorded = Read().Scenarios.SingleOrDefault(s => s.Name == name);
        Assert.True(recorded != null, "IIS's observations not recorded: iis-golden/record.ps1");
        using var server = new StressServer(LifetimeSite.Files(), supervised: true);
        var target = new LifetimeTarget { Root = server.Root, Port = server.Port, StopHost = server.Stop };
        IEnumerable<string> seen = await Stress.Within(scenario.Run(target), TimeSpan.FromMinutes(6), name);
        var expected = recorded.Observations.ToList();
        foreach (var (iis, port) in PortDifferences.GetValueOrDefault(name, Array.Empty<(string, string)>()))
        {
            var i = expected.IndexOf(iis);
            Assert.True(i >= 0, "a difference the port keeps is no longer IIS's line: " + iis);
            expected[i] = port;
        }
        // The callbacks one removal calls (an item's own and its dependents': dep-parent's replacement removes dep-child) in
        // the order of a Hashtable of them (CacheEntry.Close, as referencesource has it): of their hash codes, which .NET
        // makes otherwise than .NET Framework (a delegate's), and no order documented. Which item, when and why are compared;
        // their order within the list is not.
        if (name == "cache: dependencies")
        {
            static string Unordered(string line) => line.IndexOf(" removed: ", StringComparison.Ordinal) is var at and >= 0
                ? line[..(at + 10)] + string.Join(", ", line[(at + 10)..].Split(", ").Order(StringComparer.Ordinal)) : line;
            expected = expected.Select(Unordered).ToList();
            seen = seen.Select(Unordered).ToList();
        }
        string errors;
        lock (target.ErrorPages) errors = target.ErrorPages.Count == 0 ? "" : "the port's error pages:\n  " + string.Join("\n  ", target.ErrorPages.Distinct()) + "\n";
        Assert.True(expected.SequenceEqual(seen), "IIS:\n  " + string.Join("\n  ", expected) + "\nthe port:\n  " + string.Join("\n  ", seen) + "\n" + errors + server.Output);
    }

    // ---- the recording (iis-golden/record.ps1)

    /// <summary>Runs only under the recorder (FOC_IIS_LIFETIME=port;folder;pool: IIS's throwaway site over the folder).</summary>
    public sealed class RecordFactAttribute : FactAttribute
    {
        public RecordFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FOC_IIS_LIFETIME") == null) Skip = "the recording of IIS's observations: iis-golden/record.ps1";
        }
    }

    /// <summary>
    /// Every scenario (FOC_IIS_LIFETIME_ONLY: those whose names have one of its words, separated by "|") against IIS's site,
    /// written into lifetime.json; with FOC_IIS_LIFETIME_CHECK=1 compared with it instead (IIS seeing the same again).
    /// </summary>
    [RecordFact]
    public async Task Record()
    {
        var parts = Environment.GetEnvironmentVariable("FOC_IIS_LIFETIME").Split(';');
        var pool = parts[2];
        var target = new LifetimeTarget
        {
            Port = int.Parse(parts[0]),
            Root = parts[1],
            StopHost = () => System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "system32", "inetsrv", "appcmd.exe"),
                "recycle apppool /apppool.name:" + pool).WaitForExit(),
        };
        foreach (var (path, text) in LifetimeSite.Files()) target.Write(path, text);
        // The site compiled and started before the scenarios.
        using (var client = target.Client())
            for (var i = 0; i < 60 && (await Http.Get(client, "hello.ashx")).Status != 200; i++) await Task.Delay(1000);
        var only = Environment.GetEnvironmentVariable("FOC_IIS_LIFETIME_ONLY")?.Split('|', StringSplitOptions.RemoveEmptyEntries);
        var check = Environment.GetEnvironmentVariable("FOC_IIS_LIFETIME_CHECK") == "1";
        var golden = Read();
        var differences = new List<string>();
        foreach (var scenario in LifetimeScenarios.All.Where(s => only == null || only.Any(s.Name.Contains)))
        {
            var seen = await scenario.Run(target);
            Console.WriteLine(scenario.Name + ":\n  " + string.Join("\n  ", seen));
            var recorded = golden.Scenarios.SingleOrDefault(s => s.Name == scenario.Name);
            if (check)
            {
                if (recorded == null || !recorded.Observations.SequenceEqual(seen))
                    differences.Add(scenario.Name + ":\n  " + string.Join("\n  ", seen) + "\nrecorded:\n  " + string.Join("\n  ", recorded?.Observations ?? new List<string>()));
                continue;
            }
            if (recorded == null) golden.Scenarios.Add(recorded = new Recorded { Name = scenario.Name });
            recorded.Observations = seen;
        }
        Assert.True(differences.Count == 0, string.Join("\n\n", differences));
        if (check) return;
        var version = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\InetStp", "VersionString", null) as string;
        golden.Comment = "What the lifetime tests' scenarios (LifetimeTests, LifetimeScenarios) saw on IIS: recorded by record.ps1, do not edit.";
        golden.Server = "IIS " + version + " on " + Environment.OSVersion.VersionString + ", .NET Framework 4.8, an application pool of its own (integrated)";
        golden.Scenarios = LifetimeScenarios.All.Select(s => golden.Scenarios.SingleOrDefault(r => r.Name == s.Name)).Where(r => r != null).ToList();
        File.WriteAllText(GoldenFile, JsonSerializer.Serialize(golden, Json).Replace("\r\n", "\n") + "\n");
    }
}
