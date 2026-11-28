using FrameworkOnCore.Analysis;

namespace FrameworkOnCore.Tests;

/// <summary>
/// The analysis' findings of where the code depends on what .NET's runtime does otherwise (FrameworkOnCore.BehaviorAnalyzers,
/// run on the original's sources compiled against .NET Framework 4.8): each diagnostic one API of its component (kind
/// Pattern, status Behavior, its places), named in plain words, in API-ANALYSIS.md with its places and what to do; the
/// corpus' probes whose known differences they are (BclProbe, DataFileProbe) found where they depend on them.
/// </summary>
public sealed class BehaviorAnalysisTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "foc-behavior-" + Guid.NewGuid().ToString("N"));

    static readonly Lazy<TargetApis> target = new(() => new TargetApis([("in-box", ReferencePacks.NetCoreApp())]));

    // From this source's folder (the tests run from their build output, which may be elsewhere).
    static string Repository => Find();

    static string Find([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        for (var directory = new DirectoryInfo(Path.GetDirectoryName(source)!); directory != null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, "samples")) && Directory.Exists(Path.Combine(directory.FullName, "src", "FrameworkOnCore.BehaviorAnalyzers")))
                return directory.FullName;
        throw new InvalidOperationException("the repository was not found");
    }

    static AnalysisResult Analyze(string project, string root) =>
        new ApiAnalyzer(target.Value, Catalog.Default()).Analyze(project, root);

    [Fact]
    public void A_finding_is_an_api_of_its_component_with_its_places_and_what_to_do()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Page.cs"), """
            using System;
            using System.Collections;
            using System.Text;

            public class Page
            {
                Hashtable names = new Hashtable();
                public string Load(string s)
                {
                    names["a"] = 1;
                    var text = new StringBuilder();
                    foreach (DictionaryEntry e in names) text.Append(e.Key);
                    try { int.Parse(s); }
                    catch (FormatException ex) { if (ex.Message == "Input string was not in a correct format.") return "bad"; }
                    return text + "_" + s.GetHashCode();
                }
            }
            """);
        File.WriteAllText(Path.Combine(root, "App.csproj"), """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="4.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup><OutputType>Library</OutputType><AssemblyName>App</AssemblyName><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup>
              <ItemGroup><Reference Include="System" /></ItemGroup>
              <ItemGroup><Compile Include="Page.cs" /></ItemGroup>
            </Project>
            """);

        var result = Analyze(Path.Combine(root, "App.csproj"), root);

        var message = Assert.Single(result.Apis, a => a.Id == "!:FOC1101");
        Assert.Equal(("Pattern", ApiStatus.Behavior, "exception-messages", "mscorlib", 1), (message.Kind, message.Status, message.Component, message.Assembly, message.Count));
        Assert.Equal("FOC1101: 例外のメッセージを決まった文と比べる", message.Name);
        Assert.Equal(new SourcePlace("Page.cs", 14), Assert.Single(message.Places));
        // Exception.Message itself is the component's too: the text shown is another.
        Assert.Contains(result.Apis, a => a.Id == "P:System.Exception.Message" && a.Component == "exception-messages" && a.Status == ApiStatus.Behavior);
        Assert.Equal(new SourcePlace("Page.cs", 15), Assert.Single(Assert.Single(result.Apis, a => a.Id == "!:FOC1102").Places));
        Assert.Equal(new SourcePlace("Page.cs", 12), Assert.Single(Assert.Single(result.Apis, a => a.Id == "!:FOC1103").Places));
        var hash = Assert.Single(result.Components, c => c.Id == "string-hash");
        Assert.Equal((ApiStatus.Behavior, 2, 2), (hash.Status, hash.AttentionApis, hash.AttentionCount));
        Assert.NotNull(hash.Todo);

        var markdown = AnalysisMarkdown.Write(result);
        Assert.Contains("| FOC1103: 文字列がキーの Hashtable を順に回して出す | 動きが違う | 1 | Page.cs:12 |", markdown);
        Assert.Contains("すること: GetHashCode の値を", markdown);
        // What the user chooses at its default: nothing to choose, none.
        Assert.Equal("none", Choices.Defaults(result, Catalog.Default()).Components["string-hash"]);
        Assert.Empty(Choices.Defaults(result, Catalog.Default()).Validate(Catalog.Default()));
    }

    [Fact]
    public void Bcl_probe_is_found_where_it_depends_on_the_differences()
    {
        var probe = Path.Combine(Repository, "samples", "BclProbe");
        var result = Analyze(Path.Combine(probe, "BclProbe.csproj"), probe);

        // Strings.aspx.cs: IndexOf("\0"), StartsWith("\0"), "ab<U+200B>c".IndexOf("bc"); not the soft hyphen's (both ignore it).
        var ignored = Assert.Single(result.Apis, a => a.Id == "!:FOC1104");
        Assert.Equal([32, 34, 38], ignored.Places.Where(p => p.File == "Strings.aspx.cs").Select(p => p.Line).Order());
        Assert.Equal(ApiStatus.Behavior, Assert.Single(result.Components, c => c.Id == "linux-collation").Status);
        // The messages shown (Errors.aspx.cs, Probe.cs), StringInfo's elements.
        Assert.Contains(result.Apis, a => a.Id == "P:System.Exception.Message" && a.Files.Any(f => f.File == "Probe.cs"));
        Assert.Contains(result.Apis, a => a.Component == "text-elements" && a.Files.Any(f => f.File == "Strings.aspx.cs"));
        // "abc".GetHashCode() == "abc".GetHashCode(): the same process's.
        Assert.DoesNotContain(result.Apis, a => a.Id == "!:FOC1102");
    }

    [Fact]
    public void Data_file_probe_is_found_where_system_data_writes_a_double()
    {
        var probe = Path.Combine(Repository, "samples", "DataFileProbe");
        var result = Analyze(Path.Combine(probe, "DataFileProbe.csproj"), probe);
        Assert.Contains(new SourcePlace("Data.aspx.cs", 68), Assert.Single(result.Apis, a => a.Id == "!:FOC1107").Places);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (DirectoryNotFoundException) { }
    }
}
