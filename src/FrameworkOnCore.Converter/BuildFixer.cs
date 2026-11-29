using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using FrameworkOnCore.Analysis;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace FrameworkOnCore.Converter;

/// <summary>
/// Builds the converted application and, while the compiler reports errors in its C# sources, makes
/// them compile with as little of the code touched as it can (Visual Basic's: BuildFixer.VisualBasic.cs): an ambiguous name gets a using alias;
/// a using or an attribute naming what .NET does not have is removed; an override of a member .NET
/// removed loses "override"; a member whose body uses what .NET does not have keeps its signature
/// and throws PlatformNotSupportedException; a member whose declaration does is removed; what is
/// left, the file. Every change is reported. The fallback until the compatibility assemblies cover
/// what .NET removed (LINUX-CONVERTER-DESIGN.md).
/// </summary>
public sealed partial class BuildFixer(Report report, IReadOnlyCollection<ConvertedProject> projects, string outRoot, Rules rules)
{
    internal sealed record BuildError(string? File, int Line, int Column, string Code, string Message, string? Project);

    static readonly Regex sourceError = new(@"^(?<file>.+?)\((?<line>\d+),(?<col>\d+)\): error (?<code>\w+): (?<msg>.*?)(?: \[(?<proj>[^\]]+)\])?$", RegexOptions.Compiled);
    static readonly Regex otherError = new(@"error (?<code>\w+): (?<msg>.*?)(?: \[(?<proj>[^\]]+)\])?$", RegexOptions.Compiled);
    static readonly Regex ambiguous = new(@"'(?<name>[^']+)' is an ambiguous reference between '(?<a>[^']+)' and '(?<b>[^']+)'", RegexOptions.Compiled);

    static readonly Regex missingMember = new(@"'(?<type>[^']+)' does not contain a definition for '(?<member>[^']+)'", RegexOptions.Compiled);
    static readonly Regex ambiguousCall = new(@"'(?<type>[\w.]+?)\.(?<method>\w+)(?:<[^>']*>)?\(", RegexOptions.Compiled);

    readonly Dictionary<string, int> attempts = new();

    /// <summary>The builds' log (MSBuild's, minimal: each project as it is built), read while they run (Studio); none if null.</summary>
    public string? Log { get; init; }

    /// <summary>
    /// The host the converter wrote (the web project's Program.cs, Program.vb): written for FrameworkOnCore's packages of
    /// this version, it is not made to compile (its calls stubbed, the application would stop as it starts). An error in it
    /// is the packages': older than the converter (a version published again with other contents, or an old build of it
    /// in the feed or NuGet's cache).
    /// </summary>
    public IReadOnlyCollection<string> HostFiles { get; init; } = [];

    // .NET's obsoletions (SYSLIB): members that are there but throw PlatformNotSupportedException, or will
    // go (Thread.Abort, AppDomain.CreateDomain). They compile; the calls fail at run time: reported.
    static readonly Regex obsoletion = new(@"^(?<file>.+?)\((?<line>\d+),(?<col>\d+)\): warning (?<code>SYSLIB\d+): (?<msg>.*?)(?: \[[^\]]+\])?$", RegexOptions.Compiled);
    readonly Dictionary<string, string> obsoletions = new();

    // The places the build points at for a rewrite (SourceEdits), by file: the analyzers' (FrameworkOnCore.Analyzers,
    // FOC1001-1006, C# and Visual Basic), and the compiler's that are rewrites: SYSLIB0007 (the parameterless Create
    // of the cryptography base classes, which returned the .NET Framework default algorithm and throws on .NET) and
    // CS9258 ("field" in a property's accessor, which C# 14 binds to the backing field; the source meant its type's
    // member named field: N2's Castle DynamicProxy).
    static readonly Regex pointedAt = new(@"^(?<file>.+?)\((?<line>\d+),(?<col>\d+)\): warning (?<code>FOC100\d|SYSLIB0007|CS9258): (?<msg>.*?)(?: \[[^\]\[]+\])?$", RegexOptions.Compiled);
    // (a place by its code, its line, its column and its length: an expression and a member of it start at the same column -
    // new CultureInfo("fr-FR") and new CultureInfo("fr-FR").DisplayName -, and one replaced the other: its .DisplayName left)
    readonly Dictionary<string, Dictionary<(string Code, int Line, int Column, int? Length), Pointed>> pointed = new(StringComparer.OrdinalIgnoreCase);

    // Where the code depends on what .NET's runtime does otherwise (FrameworkOnCore.BehaviorAnalyzers, FOC1101 and on: an
    // exception's message compared, a string's hash code kept): nothing rewritten, reported (Report.Kind.Behavior), by
    // place. Kept across the rounds, as the obsoletions: a round builds only the projects changed.
    static readonly Regex behavior = new(@"^(?<file>.+?)\((?<line>\d+),(?<col>\d+)\): warning (?<code>FOC11\d\d): (?<msg>.*?)(?: \[[^\]\[]+\])?$", RegexOptions.Compiled);
    readonly Dictionary<(string Place, string Code), string> differences = new();
    string? analyzersTargets;
    bool analyzersWritten;

    string? AnalyzersTargets()
    {
        if (!analyzersWritten) (analyzersTargets, analyzersWritten) = (WriteAnalyzersTargets(), true);
        return analyzersTargets;
    }

    public bool Run(string webProject, int maxRounds = 60)
    {
        var result = RunRounds(webProject, maxRounds);
        if (result && pointed.Values.Any(p => p.Count > 0) && Rewrite())
        {
            // The obsoletions stay: the rounds that follow build only the projects changed.
            result = RunRounds(webProject, maxRounds);
        }
        foreach (var ((project, id), (from, to)) in raised)
        {
            report.Add(Report.Kind.Project, project, $"{id} raised {from} -> {to} (NU1605)");
            if (rules.Raises.Note(id, from, to) is { } note) report.Add(Report.Kind.Raised, project, note + " (raised for another package that needs it: NU1605)");
        }
        foreach (var (key, message) in obsoletions) report.Add(Report.Kind.Unsupported, key, message);
        ReportDifferences();
        return result;
    }

    // Each place, with what it does in plain words (the catalog's name of the diagnostic), and once per diagnostic what to do
    // (its component's todo). The message's code is what the analyzer saw (C# or Visual Basic, one line).
    /// <summary>A line of the build's output that is a finding of FrameworkOnCore.BehaviorAnalyzers: kept, by its place.</summary>
    internal bool Difference(string line)
    {
        var b = behavior.Match(line);
        if (!b.Success) return false;
        differences[($"{Relative(b.Groups["file"].Value.Trim())}:{b.Groups["line"].Value}", b.Groups["code"].Value)] = b.Groups["msg"].Value;
        return true;
    }

    internal void ReportDifferences()
    {
        if (differences.Count == 0) return;
        var catalog = Catalog.Default();
        foreach (var ((place, code), message) in differences)
        {
            var name = catalog.Diagnostics.TryGetValue(code, out var named) ? named : code;
            var at = message.IndexOf(": ", StringComparison.Ordinal);
            report.Add(Report.Kind.Behavior, place, $"{name}({code}): {(at >= 0 ? message[(at + 2)..] : message)}");
        }
        foreach (var code in differences.Keys.Select(k => k.Code).Distinct().Order(StringComparer.Ordinal))
        {
            var component = catalog.Components.FirstOrDefault(c => c.Diagnostics.Contains(code));
            if (component?.Todo != null) report.Add(Report.Kind.Behavior, $"{code} {catalog.Diagnostics.GetValueOrDefault(code, code)}", "すること: " + component.Todo);
        }
        Console.WriteLine($"  {differences.Count} place(s) where .NET gives other results (CONVERSION-REPORT.md)");
    }

    // Why each stub was made: what .NET has not, or the conversion (StubCauses): the latter unresolved too, as the
    // original compiled (an over-eager rewrite, a reference or package lost, a name made visible).
    FrameworkIndex? frameworkIndex;
    bool frameworkIndexLoaded;
    StubCauses? stubCauses;
    internal StubCauses Causes => stubCauses ??= new StubCauses(() =>
    {
        if (!frameworkIndexLoaded) (frameworkIndex, frameworkIndexLoaded) = (FrameworkIndex.Load(), true);
        return frameworkIndex;
    });

    void Stubbed(string subject, string text, string reason)
    {
        report.Add(Report.Kind.Stub, subject, text);
        if (Causes.FromConversion(reason) is { } cause)
            report.Add(Report.Kind.Error, subject, $"stubbed because of the conversion, not of .NET: {cause} ({reason})");
    }

    // What the build pointed at, file by file (SourceEdits: one pass, in the file's language).
    internal bool Rewrite()
    {
        var changed = false;
        var constants = new Dictionary<(string Name, SourceLanguage Language), bool>();
        foreach (var (file, places) in pointed.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (places.Count == 0 || !File.Exists(file) || !IsUnder(file, outRoot) || SourceLanguage.For(file) is not { } language) continue;
            // As the compiler read it (its byte order mark, UTF-8, else its project's code page), written back so.
            var source = SourceFile.Read(file, CodePageFor(file));
            var text = SourceText.From(source.Text);
            // A constant's names: not used where only a constant can be (a local's in its file; a field's anywhere).
            bool Usable(IReadOnlyList<string> names, bool isField) => names.All(name =>
            {
                if (!isField) return !language.UsedAsConstant(language.Parse(text, file, SymbolsFor(file)).GetRoot(), name);
                if (!constants.TryGetValue((name, language), out var used)) constants[(name, language)] = used = UsedAsConstant(name, language);
                return !used;
            });
            var (rewritten, done, left) = new SourceEdits(language, rules).Apply(text, file, SymbolsFor(file), places.Values.ToList(), Usable);
            foreach (var d in done)
            {
                var at = d.Line > 0 ? $"{Relative(file)}:{d.Line}" : Relative(file);
                report.Add(d.ReportKind, at, d.Text);
                if (d.Kind == "SYSLIB0007" && obsoletions.TryGetValue(at, out var obsoletion) && obsoletion.StartsWith("SYSLIB0007", StringComparison.Ordinal)) obsoletions.Remove(at);
                // A member replaced where .NET marks it obsolete (Thread.ResetAbort, SYSLIB0006): what threw is not called.
                // The message names it as the language writes it ('Thread.ResetAbort()', 'Public Shared Sub ResetAbort()').
                if (d.Kind == "FOC1006" && obsoletions.TryGetValue(at, out var replaced) &&
                    Regex.IsMatch(replaced, $@"[ .]{Regex.Escape(d.Text.Split(" -> ")[0].Split('.')[^1])}\b")) obsoletions.Remove(at);
            }
            foreach (var p in left.Where(p => p.Code == "FOC1002"))
                report.Add(Report.Kind.Unsupported, $"{Relative(file)}:{p.Line}", $"FOC1002: {p.Message} (on Linux it needs the platform's separator)");
            if (rewritten == text.ToString()) continue;
            Write(source, file, rewritten);
            changed = true;
        }
        pointed.Clear();
        return changed;
    }

    /// <summary>A place the build pointed at for a rewrite (Rewrite).</summary>
    internal void Point(string file, Pointed place)
    {
        if (!pointed.TryGetValue(file, out var places)) pointed[file] = places = new();
        places[(place.Code, place.Line, place.Column, place.Length)] = place;
    }

    // Whether the name is used where only a constant can be, in any of the converted sources of the language (by
    // name: a same-named member elsewhere counts too).
    bool UsedAsConstant(string name, SourceLanguage language)
    {
        foreach (var file in Directory.EnumerateFiles(outRoot, "*.*", SearchOption.AllDirectories))
        {
            if (SourceLanguage.For(file) != language || Paths.InBuildOutput(outRoot, file)) continue;
            var source = SourceEncoding.ReadText(file, CodePageFor(file));
            if (!source.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (language.UsedAsConstant(language.Parse(SourceText.From(source), file, SymbolsFor(file)).GetRoot(), name)) return true;
        }
        return false;
    }

    // The analyzers, into every project of the build (a global property: the converted projects do not keep them),
    // with the platform rules they read (PlatformAnalyzer).
    string? WriteAnalyzersTargets()
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "FrameworkOnCore.Analyzers.dll");
        if (!File.Exists(dll)) return null;
        // Those that find where the code depends on what .NET does otherwise (the report's).
        var behaviorDll = Path.Combine(AppContext.BaseDirectory, "FrameworkOnCore.BehaviorAnalyzers.dll");
        var behaviorItem = File.Exists(behaviorDll) ? $"<Analyzer Include=\"{System.Security.SecurityElement.Escape(behaviorDll)}\" />" : "";
        // A folder of this conversion's own: two conversions at the same time wrote the same files (the second could not:
        // "being used by another process"; or built with the first one's rules). Gone with the process; one a process that
        // was stopped left, a day later.
        var shared = Path.Combine(Path.GetTempPath(), "FrameworkOnCore");
        var folder = Path.Combine(shared, $"build-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } };
        try
        {
            foreach (var stale in Directory.EnumerateDirectories(shared, "build-*").Where(d => Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddDays(-1)))
                try { Directory.Delete(stale, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
        var platform = Path.Combine(folder, "frameworkoncore.platform.txt");
        File.WriteAllLines(platform, rules.PlatformReplacements.Select(r => r.Line));
        var targets = Path.Combine(folder, "analyzers.targets");
        File.WriteAllText(targets, $"""
            <Project>
              <ItemGroup Condition="('$(Language)' == 'C#' or '$(Language)' == 'VB') and !$([System.String]::Copy('|$(FrameworkOnCoreKeptProjects)|').Contains('|$(MSBuildProjectName)|'))">
                <Analyzer Include="{System.Security.SecurityElement.Escape(dll)}" />
                {behaviorItem}
                <AdditionalFiles Include="{System.Security.SecurityElement.Escape(platform)}" />
                <CompilerVisibleProperty Include="FrameworkOnCoreApplicationAssemblies" />
                <CompilerVisibleProperty Include="FrameworkOnCoreCrossPlatformAssemblies" />
              </ItemGroup>
            </Project>
            """);
        return targets;
    }

    // As the compiler has them: the project's, and the SDK's own of net10.0 where it keeps them.
    static IEnumerable<string> Symbols(ConvertedProject? project) =>
        (project is null || project.ImplicitFrameworkDefines ? ProjectConverter.SdkSymbols : Array.Empty<string>())
            .Concat(project?.Defines ?? Array.Empty<string>()).Distinct();

    IEnumerable<string> SymbolsFor(string file)
    {
        var project = projects.Where(p => IsUnder(file, Path.GetDirectoryName(p.TargetPath)!))
            .OrderByDescending(p => p.TargetPath.Length).FirstOrDefault();
        return Symbols(project);
    }

    // The code page the file's project reads its sources without a byte order mark that are not UTF-8 in (its CodePage, else
    // the machine's): a file is read and written back in its encoding (SourceFile), not made UTF-8.
    int? CodePageFor(string file) =>
        projects.Where(p => IsUnder(file, Path.GetDirectoryName(p.TargetPath)!)).OrderByDescending(p => p.TargetPath.Length).FirstOrDefault()?.CodePage
        ?? SourceEncoding.MachineCodePage;

    bool RunRounds(string webProject, int maxRounds)
    {
        RaiseDowngrades(webProject);
        for (var round = 1; round <= maxRounds; round++)
        {
            var (exitCode, errors) = Build(webProject);
            Console.WriteLine($"build {round}: {(exitCode == 0 ? "succeeded" : $"{errors.Count} error(s)")}");
            if (exitCode == 0) return true;

            // The compiler's errors in the sources: C#'s (CS) in .cs files, Visual Basic's (BC) in .vb files.
            var fixable = errors.Where(e => e.File != null && SourceLanguage.For(e.File) is { } language &&
                                            e.Code.StartsWith(language == SourceLanguage.CSharp ? "CS" : "BC", StringComparison.Ordinal) && IsUnder(e.File, outRoot) &&
                                            !Paths.InBuildOutput(outRoot, e.File)).ToList();
            var host = fixable.Where(e => HostFiles.Any(h => Path.GetFullPath(h).Equals(Path.GetFullPath(e.File!), StringComparison.OrdinalIgnoreCase))).ToList();
            if (host.Count > 0)
            {
                foreach (var e in host.DistinctBy(e => (e.Code, e.Message)))
                    report.Add(Report.Kind.Error, Relative(e.File!), $"{e.Code} at {e.Line}: {e.Message}");
                report.Add(Report.Kind.Error, "FrameworkOnCore packages", HostError(rules.FrameworkOnCoreVersion));
                return false;
            }
            if (fixable.Count == 0 || errors.Count == 0)
            {
                foreach (var e in errors.DistinctBy(e => (e.Code, e.Message))) report.Add(Report.Kind.Error, e.File ?? e.Project ?? "build", $"{e.Code}: {e.Message}");
                if (errors.Count == 0) report.Add(Report.Kind.Error, "build", "the build failed without a compiler error (see the build output)");
                return false;
            }
            // Namespaces and types a package moved (BuildFixer.Moves.cs): only those this round; what follows from them is the
            // next build's.
            var moves = fixable.Where(e => SourceLanguage.For(e.File!) == SourceLanguage.CSharp && IsMove(e)).ToList();
            if (moves.Count > 0)
            {
                var moved = false;
                foreach (var file in moves.GroupBy(e => e.File!, StringComparer.OrdinalIgnoreCase)) moved |= FixMoves(file.Key, file.ToList());
                Console.WriteLine($"  moved namespaces and types in {moves.Select(e => e.File).Distinct(StringComparer.OrdinalIgnoreCase).Count()} file(s)");
                if (moved) continue;
            }
            var changed = false;
            var before = report.Entries.Count(e => e.Kind == Report.Kind.Stub);
            foreach (var file in fixable.GroupBy(e => e.File!, StringComparer.OrdinalIgnoreCase))
                changed |= FixFile(file.Key, file.ToList());
            Console.WriteLine($"  {report.Entries.Count(e => e.Kind == Report.Kind.Stub) - before} change(s) in {fixable.Select(e => e.File).Distinct(StringComparer.OrdinalIgnoreCase).Count()} file(s)");
            if (!changed)
            {
                foreach (var e in fixable) report.Add(Report.Kind.Error, Relative(e.File!), $"{e.Code} at {e.Line}: {e.Message}");
                return false;
            }
        }
        report.Add(Report.Kind.Error, "build", $"still failing after {maxRounds} rounds");
        return false;
    }

    static bool IsUnder(string path, string directory) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    string Relative(string path) => Path.GetRelativePath(outRoot, path);

    // ------------------------------------------------------------------------------------------

    /// <summary>A value on MSBuild's command line (-p:Name=value) as itself: the characters MSBuild takes there for its own, escaped.</summary>
    internal static string MSBuildEscape(string value) =>
        Regex.Replace(value, @"[%$@;,'()*?""]", m => "%" + ((int)m.Value[0]).ToString("X2"));

    internal static (int ExitCode, string Output) Dotnet(string arguments, string? log = null)
    {
        if (log != null)
        {
            File.AppendAllText(log, $"> dotnet {arguments}{Environment.NewLine}", new UTF8Encoding(false));
            arguments += $" \"-flp:LogFile={log};Verbosity=minimal;NoSummary;Append;Encoding=UTF-8\"";
        }
        var start = new ProcessStartInfo("dotnet", arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        var reading = ProcessOutput.ReadLines(process, line => { lock (output) output.AppendLine(line); });
        process.WaitForExit();
        reading.Wait();
        return (process.ExitCode, output.ToString());
    }

    (int, List<BuildError>) Build(string webProject)
    {
        // The application's assemblies: the analyzers tell its own methods from the file APIs (FOC1004).
        // (a name as a URL's part, its '%' escaped for MSBuild's command line: "App,x @y" and "App;x" are one name each there,
        // and in the compiler's configuration file the analyzers read them from: Located.Names)
        static string Names(IEnumerable<string> names) => string.Join("%3B", names.Distinct(StringComparer.OrdinalIgnoreCase).Select(n => Uri.EscapeDataString(n).Replace("%", "%25")));
        var application = Names(projects.Select(p => p.AssemblyName ?? p.Name));
        // And those built for .NET too: the analyzers leave their Windows paths (FOC1001-1004).
        var crossPlatform = Names(projects.Where(p => p.CrossPlatform).Select(p => p.AssemblyName ?? p.Name));
        // And those kept as they are (analyzers, source generators: they run in the compiler, not the application; some
        // treat warnings as errors): none of the analyzers.
        // (the projects' names as MSBuild has them, '|' between: its command line's own characters escaped)
        var kept = string.Join("|", projects.Where(p => p.Kept).Select(p => Path.GetFileNameWithoutExtension(p.TargetPath)).Distinct(StringComparer.OrdinalIgnoreCase).Select(MSBuildEscape));
        var withAnalyzers = AnalyzersTargets() is { } targets
            ? $" \"-p:CustomAfterMicrosoftCommonTargets={targets}\" \"-p:FrameworkOnCoreApplicationAssemblies={application}\" \"-p:FrameworkOnCoreCrossPlatformAssemblies={crossPlatform}\" \"-p:FrameworkOnCoreKeptProjects={kept}\""
            : "";
        var (exitCode, output) = Dotnet($"build \"{webProject}\" -nologo -v q -clp:NoSummary{withAnalyzers}", Log);
        var errors = new List<BuildError>();
        foreach (var line in output.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            var w = pointedAt.Match(line);
            if (w.Success)
            {
                var place = Pointed.From(w.Groups["code"].Value, int.Parse(w.Groups["line"].Value), int.Parse(w.Groups["col"].Value), w.Groups["msg"].Value);
                Point(w.Groups["file"].Value.Trim(), place);
                if (place.Code.StartsWith("FOC", StringComparison.Ordinal)) continue;
            }
            if (Difference(line)) continue;
            var o = obsoletion.Match(line);
            if (o.Success) obsoletions[$"{Relative(o.Groups["file"].Value.Trim())}:{o.Groups["line"].Value}"] = $"{o.Groups["code"].Value} (throws or goes at run time): {o.Groups["msg"].Value}";
            var m = sourceError.Match(line);
            if (m.Success)
            {
                errors.Add(new BuildError(m.Groups["file"].Value.Trim(), int.Parse(m.Groups["line"].Value), int.Parse(m.Groups["col"].Value),
                    m.Groups["code"].Value, m.Groups["msg"].Value, m.Groups["proj"].Success ? m.Groups["proj"].Value : null));
                continue;
            }
            m = otherError.Match(line);
            if (m.Success) errors.Add(new BuildError(null, 0, 0, m.Groups["code"].Value, m.Groups["msg"].Value, m.Groups["proj"].Success ? m.Groups["proj"].Value : null));
        }
        return (exitCode, errors.Distinct().ToList());
    }

    // Package versions below what another package needs (NU1605, an error): raised to that, as restore
    // reports it, until restore is clean.
    readonly SortedDictionary<(string Project, string Id), (string From, string To)> raised = new();

    static Version ParseVersion(string version) => Version.TryParse(Regex.Match(version, @"^\d+(\.\d+){0,3}").Value, out var v) ? v : new Version(0, 0);

    void RaiseDowngrades(string webProject)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            RaiseDowngradesOnce(webProject);
            if (!AlignFamilies()) return;
        }
    }

    // A family's packages in a project at the highest version among them (restore raises the rest after).
    internal bool AlignFamilies()
    {
        var changed = false;
        foreach (var project in projects)
        {
            var file = ProjectFile.Load(project.TargetPath);
            var found = file.PackageReferences().Where(p => p.Version != null).ToList();
            var edited = false;
            // Packages released together, whose assemblies call each other's members of their own version (packageFamilies).
            foreach (var family in rules.PackageFamilies)
            {
                var members = found.Where(p => family.Any(f => Rules.IdMatches(f, p.Id))).ToList();
                if (members.Select(m => m.Version).Distinct().Count() < 2) continue;
                var highest = members.Select(m => m.Version!).OrderByDescending(ParseVersion).First();
                foreach (var (element, id, version) in members.Where(m => m.Version != highest))
                {
                    ProjectFile.SetVersion(element, highest);
                    Raised(project.Name, id, version!, highest);
                    edited = true;
                }
            }
            if (!edited) continue;
            file.Save();
            changed = true;
        }
        return changed;
    }

    void RaiseDowngradesOnce(string webProject)
    {
        var downgrade = new Regex(@"Detected package downgrade: (\S+) from (\S+?)\.? to (\S+?)\.?\s");
        for (var round = 0; round < 10; round++)
        {
            var (_, output) = Dotnet($"restore \"{webProject}\" -nologo", Log);
            // The highest version asked for, at once: restore reports the conflicts in the order it meets them, which
            // varies from build to build (2.1.1 -> 8.0.2 -> 10.0.5, or 2.1.1 -> 10.0.5).
            var found = downgrade.Matches(output).Select(m => (Id: m.Groups[1].Value, From: m.Groups[2].Value, To: m.Groups[3].Value))
                .GroupBy(d => (d.Id, d.To)).Select(g => (g.Key.Id, From: g.Select(d => d.From).OrderByDescending(ParseVersion).First(), g.Key.To)).ToList();
            if (found.Count == 0) return;
            var changed = false;
            foreach (var (id, from, to) in found)
                foreach (var project in projects)
                    changed |= RaiseVersion(project, id, to, from);
            if (!changed) return;
        }
    }

    /// <summary>A package's PackageReferences in a project at a version raised to another (NuGet's ids without regard to
    /// case; the version where the reference has it, attribute or element). True when the project had it.</summary>
    internal bool RaiseVersion(ConvertedProject project, string id, string version, string to)
    {
        var file = ProjectFile.Load(project.TargetPath);
        var references = file.PackageReferences().Where(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && p.Version == version).ToList();
        if (references.Count == 0) return false;
        foreach (var reference in references) ProjectFile.SetVersion(reference.Element, to);
        file.Save();
        Raised(project.Name, id, version, to);
        return true;
    }

    // Reported once, from the project's version to the last one (Run).
    void Raised(string project, string id, string from, string to)
    {
        var key = (project, id);
        raised[key] = (raised.TryGetValue(key, out var before) ? before.From : from, to);
    }

    // ------------------------------------------------------------------------------------------

    /// <summary>The error for the host that does not compile: the packages are not those of the converter.</summary>
    public static string HostError(string version) =>
        $"the host the converter wrote (Program.cs) does not compile with FrameworkOnCore {version}: the packages are older than the converter. " +
        $"Delete experiments/wf4c/_feed/*.{version}.* and the NuGet cache's frameworkoncore.* {version} (dotnet nuget locals global-packages --list), " +
        "then convert again (the release's packages are fetched); if it stays, the release of this version is not what the converter was written for: a new version is needed";

    enum Action { Alias, RemoveNode, RemoveOverride, StubBody, RemoveInitializer, ExcludeFile, ExplicitExtension, ReplaceMember, LateBound }

    sealed record Fix_(Action Action, SyntaxNode Node, string Reason, string? Alias = null);

    // A language's part of a file's fixes: how an error is decided on, a node described, an edit but a removal made in its
    // syntax, the type whose base a node names (C#: here; Visual Basic: BuildFixer.VisualBasic.cs). The rest is FixFile's.
    sealed record FixSyntax(string Comment, Func<SyntaxNode, SyntaxNode, BuildError, string, Fix_> Decide, Func<SyntaxNode, string> Describe,
        Func<SyntaxNode, string?> TypeOfBase, Func<SyntaxNode, SyntaxNode, Fix_, string, SyntaxNode> Edit,
        Func<SyntaxNode, (SyntaxNode List, int Count)?> ListOf);

    FixSyntax SyntaxOf(SourceLanguage language) => language == SourceLanguage.VisualBasic
        ? new("'", DecideVisualBasic, DescribeVisualBasic, TypeOfBaseVisualBasic, EditVisualBasic, ListOfVisualBasic)
        : new("//", Decide, Describe, TypeOfBase, Edit, ListOf);

    // The build's errors in a source file (C# or Visual Basic), fixed: each decided on where it is (the language's Decide),
    // the outermost of nested fixes made, the file excluded when an error cannot be fixed or stays after two attempts.
    // True when the file changed.
    internal bool FixFile(string file, List<BuildError> errors)
    {
        var language = SourceLanguage.For(file)!;
        var syntax = SyntaxOf(language);
        var source = SourceFile.Read(file, CodePageFor(file));
        var original = source.Text;
        var text = SourceText.From(original);
        var root = language.Parse(text, file, SymbolsFor(file)).GetRoot();

        var fixes = new List<Fix_>();
        // The rounds a line's error has been fixed in (not its errors: four on one line, "Dictionary<A, B> d = new
        // Dictionary<A, B>()", were the third attempt in the first round, and the file was excluded).
        var attempted = new HashSet<string>();
        foreach (var error in errors.DistinctBy(e => (e.Line, e.Column, e.Code)))
        {
            var reason = $"{error.Code}: {error.Message}";
            var key = $"{file}|{error.Line}|{error.Code}";
            if (attempted.Add(key)) attempts[key] = attempts.GetValueOrDefault(key) + 1;
            if (error.Line < 1 || error.Line > text.Lines.Count || attempts[key] > 2)
            {
                fixes.Add(new Fix_(Action.ExcludeFile, root, reason));
                continue;
            }
            var position = Math.Min(text.Lines[error.Line - 1].Start + error.Column - 1, Math.Max(0, text.Length - 1));
            fixes.Add(syntax.Decide(root, root.FindToken(position).Parent ?? root, error, reason));
        }

        // Every item of a list removed, each for an error of its own (both attributes of "[A, B]", both bases of
        // "class D : P, Q"): the list, as for its only item. One by one they left "[]" and "class D : { }", whose errors
        // the next round answered by removing the member or excluding the file.
        foreach (var items in fixes.Where(f => f.Action == Action.RemoveNode && syntax.ListOf(f.Node) != null)
                     .GroupBy(f => syntax.ListOf(f.Node)!.Value.List).ToList())
        {
            if (items.Select(f => f.Node).Distinct().Count() < syntax.ListOf(items.First().Node)!.Value.Count) continue;
            fixes.RemoveAll(items.Contains);
            fixes.Add(items.First() with { Node = items.Key });
        }

        if (fixes.Any(f => f.Action == Action.ExcludeFile))
        {
            var reasons = string.Join("; ", fixes.Where(f => f.Action == Action.ExcludeFile).Select(f => f.Reason).Distinct());
            Write(source, file, $"{syntax.Comment} Excluded by FrameworkOnCore (the original is in the source tree): {reasons.Replace("\n", " ")}\n");
            pointed.Remove(file);
            Stubbed(Relative(file), $"file excluded: {reasons}", reasons);
            return true;
        }

        // Nested fixes: the outermost one does.
        var targets = fixes.Where(f => f.Action != Action.Alias).GroupBy(f => f.Node).Select(g => g.First()).ToList();
        targets = targets.Where(f => !targets.Any(o => o != f && o.Node != f.Node && o.Node.Span.Contains(f.Node.Span) &&
                                                         (o.Action == Action.RemoveNode || o.Action == Action.StubBody))).ToList();
        var annotations = targets.ToDictionary(f => f.Node, f => new SyntaxAnnotation("fix"));
        var newRoot = root.ReplaceNodes(annotations.Keys, (o, r) => r.WithAdditionalAnnotations(annotations[o]));

        foreach (var fix in targets)
        {
            var node = newRoot.GetAnnotatedNodes(annotations[fix.Node]).First();
            var subject = $"{Relative(file)}:{text.Lines.GetLineFromPosition(fix.Node.SpanStart).LineNumber + 1} {syntax.Describe(fix.Node)}";
            if (fix.Action != Action.RemoveNode)
            {
                newRoot = syntax.Edit(newRoot, node, fix, subject);
                continue;
            }
            // A base .NET has not: the type's missing members follow from it (StubCauses).
            if (syntax.TypeOfBase(fix.Node) is { } declared && Causes.FromConversion(fix.Reason) == null) Causes.TypesWithoutBase.Add(declared);
            newRoot = newRoot.RemoveNode(node, SyntaxRemoveOptions.KeepDirectives | SyntaxRemoveOptions.KeepEndOfLine)!;
            Stubbed(subject, $"removed ({fix.Reason})", fix.Reason);
        }

        // Using aliases (C#'s, CS0104), once the nodes are edited.
        foreach (var alias in fixes.Where(f => f.Action == Action.Alias).DistinctBy(f => f.Alias))
        {
            newRoot = AddAlias((CompilationUnitSyntax)newRoot, alias.Node, alias.Alias!);
            report.Add(Report.Kind.Stub, Relative(file), $"using {alias.Alias} added ({alias.Reason})");
        }

        var result = newRoot.ToFullString();
        if (result == original) return false;
        Write(source, file, result);
        // The places the build pointed at in it have moved: its project builds again, and points at them again.
        pointed.Remove(file);
        return true;
    }

    // The list an item removed by itself is of, and how many it has (FixFile: all of them removed is the list removed).
    static (SyntaxNode List, int Count)? ListOf(SyntaxNode node) => node switch
    {
        AttributeSyntax { Parent: AttributeListSyntax list } => (list, list.Attributes.Count),
        BaseTypeSyntax { Parent: BaseListSyntax list } => (list, list.Types.Count),
        TypeParameterConstraintSyntax { Parent: TypeParameterConstraintClauseSyntax clause } => (clause, clause.Constraints.Count),
        _ => null,
    };

    // The type whose base list a node is (or is in): its name.
    static string? TypeOfBase(SyntaxNode node) =>
        node is BaseTypeSyntax or BaseListSyntax && node.FirstAncestorOrSelf<BaseTypeDeclarationSyntax>() is { } declared ? declared.Identifier.ValueText : null;

    // A C# fix but a removal (FixFile's), made and reported.
    SyntaxNode Edit(SyntaxNode newRoot, SyntaxNode node, Fix_ fix, string subject)
    {
        switch (fix.Action)
        {
            case Action.RemoveOverride:
                var member = (MemberDeclarationSyntax)node;
                var modifiers = TokenList(member.Modifiers.Where(m => !m.IsKind(SyntaxKind.OverrideKeyword) && !m.IsKind(SyntaxKind.SealedKeyword)));
                report.Add(Report.Kind.Stub, subject, $"'override' removed: the member it overrode is not in .NET ({fix.Reason})");
                return newRoot.ReplaceNode(node, member.WithModifiers(modifiers.Count == 0 ? modifiers : modifiers.Replace(modifiers[0], modifiers[0].WithLeadingTrivia(member.Modifiers[0].LeadingTrivia))));
            case Action.StubBody:
                Stubbed(subject, $"body throws PlatformNotSupportedException ({fix.Reason})", fix.Reason);
                return newRoot.ReplaceNode(node, StubBody(node, fix.Reason));
            case Action.RemoveInitializer:
                Stubbed(subject, $"initializer removed ({fix.Reason})", fix.Reason);
                return newRoot.ReplaceNode(node, node switch
                {
                    VariableDeclaratorSyntax v => v.WithInitializer(null),
                    PropertyDeclarationSyntax p => p.WithInitializer(null).WithSemicolonToken(default),
                    _ => node,
                });
            case Action.ReplaceMember:
                report.Add(Report.Kind.Stub, subject, $"{node} -> {fix.Alias} ({fix.Reason})");
                return newRoot.ReplaceNode(node, ParseExpression("global::" + fix.Alias).WithTriviaFrom(node));
            case Action.ExplicitExtension:
                var call = (InvocationExpressionSyntax)node;
                var access = (MemberAccessExpressionSyntax)call.Expression;
                report.Add(Report.Kind.Stub, subject, $"the application's {fix.Alias}.{access.Name} called explicitly ({fix.Reason})");
                return newRoot.ReplaceNode(node, InvocationExpression(
                        MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, ParseExpression("global::" + fix.Alias), access.Name.WithoutTrivia()),
                        ArgumentList(call.ArgumentList.Arguments.Insert(0, Argument(access.Expression.WithoutTrivia()))))
                    .WithTriviaFrom(call));
            default:
                return newRoot;
        }
    }

    Fix_ Decide(SyntaxNode root, SyntaxNode node, BuildError error, string reason)
    {
        // An ambiguous name between the application's type and one .NET added (System.Range): the
        // application's, as on .NET Framework.
        if (error.Code == "CS0104" && ambiguous.Match(error.Message) is { Success: true } m && !m.Groups["name"].Value.Contains('<'))
        {
            var candidates = new[] { m.Groups["a"].Value, m.Groups["b"].Value };
            var chosen = candidates.FirstOrDefault(c => !c.StartsWith("System.", StringComparison.Ordinal) && !c.StartsWith("Microsoft.", StringComparison.Ordinal));
            if (chosen != null) return new Fix_(Action.Alias, node, reason, $"{m.Groups["name"].Value} = global::{chosen}");
        }
        // A call ambiguous between the application's extension method and one .NET added
        // (CollectionExtensions.GetValueOrDefault): the application's, called as a static method, as
        // .NET Framework bound it.
        // A member .NET removed that an extension member cannot give back (an enum's): rewritten
        // (rules/packages.json memberReplacements).
        if (error.Code is "CS0117" or "CS1929" && missingMember.Match(error.Message) is { Success: true } missing &&
            rules.MemberReplacements.FirstOrDefault(r => r.Type == missing.Groups["type"].Value.Split('.').Last() && r.Member == missing.Groups["member"].Value) is { } replacement &&
            node.AncestorsAndSelf().OfType<MemberAccessExpressionSyntax>().FirstOrDefault(a => a.Name.Identifier.Text == replacement.Member) is { } access)
        {
            return new Fix_(Action.ReplaceMember, access, $"{error.Code}: {replacement.Note}", replacement.Replacement);
        }
        if (error.Code == "CS0121")
        {
            var candidates = ambiguousCall.Matches(error.Message).Select(c => (Type: c.Groups["type"].Value, Method: c.Groups["method"].Value)).ToList();
            var framework = candidates.Where(c => c.Type.StartsWith("System.", StringComparison.Ordinal) || c.Type.StartsWith("Microsoft.", StringComparison.Ordinal)).ToList();
            var own = candidates.Except(framework).ToList();
            if (candidates.Count == 2 && framework.Count == 1 && own.Count == 1 &&
                node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault(i =>
                    i.Expression is MemberAccessExpressionSyntax a && a.Name.Identifier.Text == own[0].Method) is { } invocation)
            {
                return new Fix_(Action.ExplicitExtension, invocation, reason, own[0].Type);
            }
        }
        if (node.AncestorsAndSelf().OfType<UsingDirectiveSyntax>().FirstOrDefault() is { } usingDirective) return new Fix_(Action.RemoveNode, usingDirective, reason);
        if (node.AncestorsAndSelf().OfType<AttributeSyntax>().FirstOrDefault() is { } attribute)
        {
            var list = (AttributeListSyntax)attribute.Parent!;
            return new Fix_(Action.RemoveNode, list.Attributes.Count == 1 ? list : attribute, reason);
        }
        if (error.Code == "CS0115" && node.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault() is { } overriding &&
            overriding.Modifiers.Any(SyntaxKind.OverrideKeyword))
        {
            return new Fix_(Action.RemoveOverride, overriding, reason);
        }
        if (node.AncestorsAndSelf().OfType<ConstructorInitializerSyntax>().FirstOrDefault()?.Parent is ConstructorDeclarationSyntax initialized)
        {
            return new Fix_(Action.StubBody, initialized, reason);
        }
        // Inside a body: the innermost member (or accessor) whose body it is.
        foreach (var ancestor in node.AncestorsAndSelf())
        {
            if (ancestor is BlockSyntax or ArrowExpressionClauseSyntax &&
                ancestor.Parent is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or BasePropertyDeclarationSyntax)
            {
                return new Fix_(Action.StubBody, ancestor.Parent, reason);
            }
            if (ancestor is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax } declarator })
            {
                return new Fix_(Action.RemoveInitializer, declarator, reason);
            }
            if (ancestor is EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property }) return new Fix_(Action.RemoveInitializer, property, reason);
            // A type parameter's constraint ("where T : Missing.Entity", a type's or a method's): the constraint (its clause, for
            // its only one); the type or the method stays (the members it gave T are the bodies' errors, the next round's).
            if (ancestor is TypeParameterConstraintSyntax { Parent: TypeParameterConstraintClauseSyntax clause } constraint)
            {
                return new Fix_(Action.RemoveNode, clause.Constraints.Count == 1 ? clause : constraint, reason);
            }
            // A delegate type's own declaration (its return or a parameter's type): the delegate (its uses are the next round's).
            if (ancestor is DelegateDeclarationSyntax @delegate) return new Fix_(Action.RemoveNode, @delegate, reason);
            if (ancestor is BaseTypeSyntax { Parent: BaseListSyntax baseList } baseType)
            {
                return new Fix_(Action.RemoveNode, baseList.Types.Count == 1 ? baseList : baseType, reason);
            }
            if (ancestor is MemberDeclarationSyntax member and not BaseTypeDeclarationSyntax and not BaseNamespaceDeclarationSyntax and not DelegateDeclarationSyntax)
            {
                return new Fix_(Action.RemoveNode, member, reason);
            }
            if (ancestor is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax) break;
        }
        return new Fix_(Action.ExcludeFile, root, reason);
    }

    static SyntaxNode StubBody(SyntaxNode member, string reason)
    {
        var message = SymbolDisplay.FormatLiteral($"FrameworkOnCore: this member used an API .NET does not have ({reason})", quote: true);
        var throwExpression = ParseExpression($"throw new global::System.PlatformNotSupportedException({message})");
        var block = Block(ThrowStatement(ObjectCreationExpression(ParseTypeName("global::System.PlatformNotSupportedException"))
            .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(ParseExpression(message)))))).NormalizeWhitespace());
        switch (member)
        {
            case ConstructorDeclarationSyntax c:
                return c.WithInitializer(null).WithExpressionBody(null).WithSemicolonToken(default).WithBody(block.WithTriviaFrom((SyntaxNode?)c.Body ?? c.ExpressionBody!));
            case BaseMethodDeclarationSyntax m when m.Body != null:
                return m.WithBody(block.WithTriviaFrom(m.Body));
            case BaseMethodDeclarationSyntax m when m.ExpressionBody != null:
                return m.WithExpressionBody(ArrowExpressionClause(throwExpression).WithTriviaFrom(m.ExpressionBody));
            case AccessorDeclarationSyntax a when a.Body != null:
                return a.WithBody(block.WithTriviaFrom(a.Body));
            case AccessorDeclarationSyntax a when a.ExpressionBody != null:
                return a.WithExpressionBody(ArrowExpressionClause(throwExpression).WithTriviaFrom(a.ExpressionBody));
            case PropertyDeclarationSyntax p when p.ExpressionBody != null:
                return p.WithExpressionBody(ArrowExpressionClause(throwExpression).WithTriviaFrom(p.ExpressionBody));
            case IndexerDeclarationSyntax i when i.ExpressionBody != null:
                return i.WithExpressionBody(ArrowExpressionClause(throwExpression).WithTriviaFrom(i.ExpressionBody));
            default:
                return member;
        }
    }

    // In the innermost namespace declaration with usings around the name (imports at the same level
    // are what is ambiguous; an alias further out would not be looked at), else the file's.
    static SyntaxNode AddAlias(CompilationUnitSyntax root, SyntaxNode at, string alias)
    {
        var directive = ParseCompilationUnit($"using {alias};\n").Usings[0];
        var located = root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>()
            .Where(n => n.Span.Contains(at.SpanStart) && n.Usings.Count > 0).OrderByDescending(n => n.SpanStart).FirstOrDefault();
        if (located != null) return root.ReplaceNode(located, located.AddUsings(directive));
        return root.AddUsings(directive);
    }

    static string Describe(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax m => $"{m.Identifier.Text}()",
        ConstructorDeclarationSyntax c => $"{c.Identifier.Text} constructor",
        PropertyDeclarationSyntax p => p.Identifier.Text,
        AccessorDeclarationSyntax a when a.Parent?.Parent is BasePropertyDeclarationSyntax p => $"{(p as PropertyDeclarationSyntax)?.Identifier.Text ?? "this[]"}.{a.Keyword.Text}",
        VariableDeclaratorSyntax v => v.Identifier.Text,
        UsingDirectiveSyntax u => $"using {u.NamespaceOrType}",
        AttributeListSyntax l => l.ToString(),
        AttributeSyntax a => $"[{a}]",
        BaseListSyntax b => b.ToString(),
        BaseTypeSyntax t => $": {t}",
        MemberDeclarationSyntax member => member.ToString().Split('\n')[0].Trim(),
        _ => node.Kind().ToString(),
    };
}
