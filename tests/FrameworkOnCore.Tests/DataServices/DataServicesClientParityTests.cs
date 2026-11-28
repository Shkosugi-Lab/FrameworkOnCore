using System.Reflection;
using System.Text.Json;
using FrameworkOnCore.DataServicesClientParity;
using FrameworkOnCore.Parity;

namespace FrameworkOnCore.Tests.DataServices;

/// <summary>
/// The WCF Data Services client's port (FrameworkOnCore.Data.Services.Client: Microsoft.Data.Services.Client 5.8.5.0 and the
/// System.Data.Services.Client 4.0.0.0 facade) against .NET Framework's clients, case by case: the cases of
/// tests/DataServicesClientParity, run here on the port against the responses the service gave .NET Framework's client
/// (golden/wire.FLAVOR.json, recorded by record.ps1 on .NET Framework 4.8 with WCF Data Services 5.8.5's service). v5:
/// Microsoft.Data.Services.Client 5.8.5's own assembly; v4: .NET Framework 4.8's System.Data.Services.Client.
///
/// The port must observe what it observed when recorded (golden/port.FLAVOR.json), and that must be what .NET Framework's
/// client observed (golden/cases.FLAVOR.json) but in the cases golden/known-differences.json explains. Against v5 its
/// requests must be the ones 5.8.5 sent, byte for byte but the HTTP stack's own headers (Harness.Comparable). No service
/// is needed: on Windows and Linux alike.
/// </summary>
public class DataServicesClientParityTests
{
    static readonly string Golden = Path.Combine(AppContext.BaseDirectory, "DataServicesClientParityData");

    static Dictionary<string, List<string>> Read(string file) =>
        JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(Path.Combine(Golden, file)))!;

    static Dictionary<string, Dictionary<string, string>> Known() =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(Path.Combine(Golden, "known-differences.json")))!
            .Where(e => !e.Key.StartsWith('$'))
            .ToDictionary(e => e.Key, e => e.Value.Deserialize<Dictionary<string, string>>()!);

    public static IEnumerable<object[]> Cases() =>
        new[] { "v4", "v5" }.SelectMany(flavor => Read("cases." + flavor + ".json").Keys.Select(name => new object[] { flavor, name }));

    /// <summary>One case is run at a time: the harness's wire is the running case's.</summary>
    static readonly object OneAtATime = new();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Behaves_as_on_NET_Framework(string flavor, string name)
    {
        var recorded = Read("wire." + flavor + ".json")[name];
        IReadOnlyList<string> lines, requests;
        lock (OneAtATime) (lines, requests) = Harness.Replay(Harness.Runner.Case(name), recorded);

        var expected = Read("port." + flavor + ".json")[name];
        Assert.True(expected.SequenceEqual(lines), $"{flavor} {name}: the port observes otherwise than when recorded\n" + Differences(expected, lines.ToList()));

        var original = Read("cases." + flavor + ".json")[name];
        var known = Known()[flavor];
        if (known.ContainsKey(name))
            Assert.False(original.SequenceEqual(lines), $"{flavor} {name}: listed in known-differences.json, but the port observes what .NET Framework's client did");
        else
            Assert.True(original.SequenceEqual(lines), $"{flavor} {name}: the port observes otherwise than .NET Framework's client\n" + Differences(original, lines.ToList()));

        if (flavor != "v5") return;
        var sent = recorded.Where((_, i) => i % 2 == 0).Select(Harness.Comparable).ToList();
        var port = requests.Select(Harness.Comparable).ToList();
        Assert.Equal(sent.Count, port.Count);
        for (var i = 0; i < sent.Count; i++) Assert.Equal(sent[i], port[i]);
    }

    static string Differences(List<string> expected, List<string> actual)
    {
        var report = new List<string>();
        for (var i = 0; i < Math.Max(expected.Count, actual.Count) && report.Count < 30; i++)
        {
            var e = i < expected.Count ? expected[i] : "<none>";
            var a = i < actual.Count ? actual[i] : "<none>";
            if (e != a) report.Add($"line {i + 1}\n  expected: {e}\n  port:     {a}");
        }
        return string.Join("\n", report);
    }

    [Fact]
    public void Every_case_has_its_goldens()
    {
        var cases = Harness.Runner.Cases().Select(c => c.Name).ToHashSet();
        foreach (var flavor in new[] { "v4", "v5" })
        {
            var recorded = Read("cases." + flavor + ".json").Keys.ToHashSet();
            Assert.Equal(cases.Where(c => Harness.InFlavor(c, flavor)).OrderBy(c => c), recorded.OrderBy(c => c));
            Assert.Equal(recorded.OrderBy(c => c), Read("wire." + flavor + ".json").Keys.OrderBy(c => c));
            Assert.Equal(recorded.OrderBy(c => c), Read("port." + flavor + ".json").Keys.OrderBy(c => c));
            Assert.Empty(Known()[flavor].Keys.Except(recorded));
        }
    }

    static Assembly Port => typeof(System.Data.Services.Client.DataServiceContext).Assembly;

    [Fact]
    public void Has_the_5x_identity()
    {
        var name = Port.GetName();
        Assert.Equal("Microsoft.Data.Services.Client", name.Name);
        Assert.Equal(new Version(5, 8, 5, 0), name.Version);
        Assert.Equal("31bf3856ad364e35", Convert.ToHexString(name.GetPublicKeyToken()!).ToLowerInvariant());
    }

    /// <summary>The API of Microsoft.Data.Services.Client 5.8.5's .NET Framework assembly (api.v5.txt): every member there,
    /// the synchronous ones Microsoft.WindowsAzure.Storage calls among them (SaveChanges(SaveChangesOptions), Timeout,
    /// DataServiceQuery&lt;T&gt;.Execute), which the package's netstandard1.1 assembly does not have.</summary>
    [Fact]
    public void Has_the_API_of_5_8_5()
    {
        var expected = File.ReadAllLines(Path.Combine(Golden, "api.v5.txt"));
        var actual = DocId.Api(Port);
        var missing = expected.Except(actual).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} members of 5.8.5's not in the port:\n" + string.Join("\n", missing.Take(40)));
        Assert.Contains("M:System.Data.Services.Client.DataServiceContext.SaveChanges(System.Data.Services.Client.SaveChangesOptions)", actual);
        Assert.Contains("P:System.Data.Services.Client.DataServiceContext.Timeout", actual);
        Assert.Contains("M:System.Data.Services.Client.DataServiceQuery`1.Execute", actual);
    }

    /// <summary>System.Data.Services.Client 4.0.0.0 (b77a5c561934e089), the facade: every public type of .NET Framework 4.8's
    /// assembly forwarded to the port (or ODataLib), and every member of it there (api.v4.txt): what an application or a
    /// DLL compiled against .NET Framework's assembly calls.</summary>
    [Fact]
    public void The_facade_forwards_NET_Frameworks_API()
    {
        var facade = Assembly.Load("System.Data.Services.Client");
        var name = facade.GetName();
        Assert.Equal(new Version(4, 0, 0, 0), name.Version);
        Assert.Equal("b77a5c561934e089", Convert.ToHexString(name.GetPublicKeyToken()!).ToLowerInvariant());
        Assert.Empty(facade.GetTypes());
        var forwarded = facade.GetForwardedTypes().Where(t => !t.IsNested).ToList();
        var expected = File.ReadAllLines(Path.Combine(Golden, "api.v4.txt"));
        // (4.0's public types are all top-level: no nested ones to leave out.)
        var types = expected.Where(id => id.StartsWith("T:", StringComparison.Ordinal)).Select(id => id.Substring(2)).ToHashSet();
        Assert.Equal(types.OrderBy(t => t), forwarded.Select(DocId.TypeName).OrderBy(t => t));

        var actual = forwarded.Select(t => t.Assembly).Distinct().SelectMany(a => DocId.Api(a)).ToHashSet();
        var missing = expected.Where(id => !actual.Contains(id) && !Inherited.Contains(id)).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} members of .NET Framework's System.Data.Services.Client not in the port:\n" + string.Join("\n", missing.Take(40)));
        Assert.All(Inherited, id => Assert.DoesNotContain(id, actual));
    }

    /// <summary>4.0's overrides the 5.x client does not declare: a call to them binds to the base type's virtual member
    /// (Exception.GetObjectData; Object.ToString, which DataServiceRequest&lt;T&gt; and DataServiceQuery&lt;T&gt; override with
    /// the request URI as 4.0 did), not a MissingMethodException.</summary>
    static readonly string[] Inherited =
    {
        "M:System.Data.Services.Client.DataServiceClientException.GetObjectData(System.Runtime.Serialization.SerializationInfo,System.Runtime.Serialization.StreamingContext)",
        "M:System.Data.Services.Client.DataServiceRequest.ToString",
    };

    [Fact]
    public void Inherited_members_resolve()
    {
        Assert.NotNull(typeof(System.Data.Services.Client.DataServiceClientException).GetMethod("GetObjectData"));
        var request = new System.Data.Services.Client.DataServiceRequest<int>(new Uri("http://localhost/svc/Products"));
        Assert.Equal("http://localhost/svc/Products", ((System.Data.Services.Client.DataServiceRequest)request).ToString());
    }

    [Fact] // built as the package's assembly was, without DEBUG: on .NET a failed Debug.Assert ends the process
    public void The_port_has_no_debug_asserts()
    {
        using var module = Mono.Cecil.ModuleDefinition.ReadModule(Port.Location);
        var sites = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody)
            .Where(m => m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference r && r.DeclaringType.FullName == "System.Diagnostics.Debug" && r.Name is "Assert" or "Fail"))
            .Select(m => m.FullName).ToList();
        Assert.True(sites.Count == 0, "Debug.Assert / Debug.Fail in:\n" + string.Join("\n", sites.Take(10)));
    }
}
