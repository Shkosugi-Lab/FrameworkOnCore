using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FrameworkOnCore.Converter;

/// <summary>
/// A repository without a build script of its own (no Cake): its solution, built as Visual Studio builds
/// it, which is how its authors build it. The web project's folder is then the deployed site (post-build
/// events copy other projects' output into it: mojoPortal's features).
/// - Visual Studio (Build Tools) 2022's MSBuild: old-style projects with PackageReference need its NuGet
///   targets, which the .NET SDK does not have. Reported when it is not installed.
/// - The .NET Framework reference assemblies of every version the projects target, from NuGet
///   (Microsoft.NETFramework.ReferenceAssemblies.*), in one root in the cache: a solution mixes them.
/// - nuget.exe for packages.config, in the cache.
/// - The newest C# compiler (the .NET SDK's): sources are written for the one their authors had, and a
///   recent codebase uses C# 14 (mojoPortal 3.1.6: the field keyword), which Visual Studio 2022's has not.
/// - The projects the solution's configuration builds, one by one in the order their project references
///   and the solution's own dependencies give, with BuildingInsideVisualStudio: a project reference then
///   only names the other's output (from the command line, MSBuild builds it again: MSB4006, a cycle in
///   mojoPortal). Those that fail are built once more (DNN's ModulePipeline copies another target's output).
/// - Web projects that import the Web Application targets of the Visual Studio they were made with, by its version
///   (VisualStudio\v10.0: nopCommerce 1.90) and unconditionally: the path made the installed version's, as Visual Studio's
///   project upgrade does (in the copy; reported).
/// - A project reference whose path is not there (a project moved in the repository: nopCommerce's promotion providers name
///   ..\Nop.BusinessLogic, which is in Libraries): the solution's project of its GUID, as Visual Studio finds it (in the
///   copy; reported).
/// - .NET Framework 2.0-3.5 projects: MSBuild's check that .NET Framework 3.5 is installed skipped (BypassFrameworkInstallChecks;
///   their reference assemblies are the ones from NuGet).
/// - A source file listed twice in a project compiled once, as Visual Studio does (its project system holds a file
///   once; the Visual Basic compiler on the command line defines its types twice: openIMIS's Resource1.designer.vb,
///   BC30179).
/// - References only Visual Studio resolves (MSTest v1's framework, which test projects name without a path: BlogEngine.Tests):
///   the Build Tools' test platform folder, which has it, searched last (original-build.targets).
/// - The repository's own setup steps after it (--original-step project;target: N2 links its management
///   pages into the templates site).
/// - A repository without a solution with the web project (ASP.NET's MvcMovie sample, YAF's projects): one written in the
///   copy, of the web project and the projects it references, where its packages folder is (its HintPaths' ..\packages),
///   as Visual Studio makes one when it opens the project.
/// - A project's AssemblyInfo file listed and not in the repository (MvcMovie: CS2001): an empty one in the copy (it has
///   only the assembly's attributes; reported).
/// </summary>
public sealed partial class OriginalBuild
{
    static readonly string[] frameworkVersions = ["net20", "net35", "net40", "net45", "net451", "net452", "net46", "net461", "net462", "net47", "net471", "net472", "net48", "net481"];

    bool? RunSolution(string root, string webProject, IReadOnlyList<(string Project, string Target)> steps, string configuration = "Release")
    {
        if (!OperatingSystem.IsWindows())
        {
            report.Add(Report.Kind.Error, "original build", "a .NET Framework solution is built on Windows (Visual Studio's MSBuild): build it there, or give the deployed site (--site)");
            return null;
        }
        var solution = FindSolution(root, webProject) ?? WriteSolution(root, webProject, configuration);
        if (solution == null)
        {
            report.Add(Report.Kind.Error, "original build", $"no build found: no Cake build, and no solution with {Path.GetFileName(webProject)}; give the deployed site (--site)");
            return null;
        }
        var instance = MSBuildInstances.Select(msbuildChoice, out var problem);
        if (instance == null)
        {
            var message = problem + (MSBuildInstances.All().Count == 0 ? ": " + BuildToolsInstall : "");
            report.Add(Report.Kind.Error, "original build", message);
            Console.Error.WriteLine("  " + message);
            return false;
        }
        var msbuild = instance.MSBuild;
        report.Add(Report.Kind.Project, "original build", $"solution: {Path.GetRelativePath(root, solution)} ({configuration}), MSBuild of {instance.DisplayName} {instance.Version} ({msbuild})");
        var referenceRoot = EnsureReferenceAssemblies();
        var nuget = EnsureNuGet();
        var solutionDirectory = Path.GetDirectoryName(solution)!;

        foreach (var config in Directory.EnumerateFiles(root, "packages.config", SearchOption.AllDirectories).Where(f => !FrameworkOnCore.Analysis.SourceFolders.InNotSource(root, f)))
            RunProcess(nuget, $"restore \"{config}\" -PackagesDirectory \"{Path.Combine(solutionDirectory, "packages")}\" -NonInteractive", root, quiet: true);

        var sdk = CaptureProcess("dotnet", "--list-sdks", root).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Last();
        var sdkMatch = Regex.Match(sdk, @"^(\S+) \[(.*)\]$");
        var compiler = Path.Combine(sdkMatch.Groups[2].Value, sdkMatch.Groups[1].Value, "Roslyn", "bincore");

        var afterCommon = WriteAfterCommonTargets();
        RepairProjectReferences(root, solution);
        var order = SolutionOrder(solution, configuration);
        UpgradeWebApplicationTargets(root, order, msbuild);
        WriteMissingAssemblyInfo(root, order);
        report.Add(Report.Kind.Project, "original build", $"{order.Count} project(s) in the solution configuration, built one by one");
        foreach (var (other, what) in Others(solution))
            report.Add(Report.Kind.Project, "original build", $"{Path.GetRelativePath(root, other)}: {what}: not built (nothing of the application the conversion runs)");
        var solutionText = File.ReadAllText(solution);
        var guids = SolutionProjects(solution).GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Guid, StringComparer.OrdinalIgnoreCase);
        // (a C++ project for the platform the solution builds it for: it has no AnyCPU)
        string PlatformOf(string project) => guids.TryGetValue(project, out var guid) && CppPlatform(solutionText, project, guid, configuration) is { } cpp ? cpp : "AnyCPU";
        // RestorePackages=false: NuGet's old package restore in the build (.nuget\NuGet.targets, a project's RestorePackages
        // true) is not run: the packages are restored above, and its NuGet.exe is not in the repositories that have it
        // ("Unable to locate ...\.nuget\NuGet.exe": Bootstrap2-VB-MVC), as Visual Studio's own restore made it unneeded.
        string Arguments(string project) =>
            $"\"{project}\" /restore /p:Configuration={configuration} /p:Platform={PlatformOf(project)} /p:RestorePackages=false \"/p:SolutionDir={solutionDirectory}\\\\\" " +
            $"\"/p:TargetFrameworkRootPath={referenceRoot}\\\\\" \"/p:CscToolPath={compiler}\" /p:CscToolExe=csc.exe " +
            $"\"/p:CustomAfterMicrosoftCommonTargets={afterCommon}\" /p:BypassFrameworkInstallChecks=true /p:BuildingInsideVisualStudio=true /p:ShouldUnsetParentConfigurationAndPlatform=false /m:1 /v:m /nologo";
        var failed = order.Where(p => RunProcess(msbuild, Arguments(p), root, quiet: true) != 0).ToList();
        if (failed.Count > 0) failed = failed.Where(p => RunProcess(msbuild, Arguments(p), root, quiet: true) != 0).ToList();
        foreach (var project in failed) report.Add(Report.Kind.Error, "original build", $"{Path.GetRelativePath(root, project)} did not build (see {log})");

        foreach (var (project, target) in steps)
        {
            report.Add(Report.Kind.Project, "original build", $"setup step: {project} /t:{target}");
            if (RunProcess(msbuild, $"\"{Path.Combine(root, project)}\" /t:{target} /p:Configuration={configuration} \"/p:TargetFrameworkRootPath={referenceRoot}\\\\\" \"/p:CscToolPath={compiler}\" /p:CscToolExe=csc.exe /m:1 /v:m /nologo", root) != 0)
                failed.Add(project);
        }
        return failed.Count == 0;
    }

    // The solution that builds the web project; of several, the one with the most projects (the whole build).
    static string? FindSolution(string root, string webProject) =>
        Directory.EnumerateFiles(root, "*.sln", SearchOption.AllDirectories)
            .Where(f => !FrameworkOnCore.Analysis.SourceFolders.InNotSource(root, f))
            .Select(f => (File: f, Projects: SolutionProjects(f)))
            .Where(s => s.Projects.Any(p => p.Path.Equals(webProject, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.Projects.Count).Select(s => s.File).FirstOrDefault();

    // No solution with the web project: one of it and the projects it references (their closure), in the folder its
    // packages are restored to (the folder before "packages" in its HintPaths; else the project's parent), as Visual
    // Studio writes one when it opens a project alone. Null when the web project cannot be read.
    string? WriteSolution(string root, string webProject, string configuration)
    {
        var projects = new List<string>();
        void Add(string project)
        {
            if (projects.Contains(project, StringComparer.OrdinalIgnoreCase) || !File.Exists(project)) return;
            projects.Add(project);
            try
            {
                foreach (var reference in XDocument.Load(project).Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
                    Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, (string?)reference.Attribute("Include") ?? "")));
            }
            catch (System.Xml.XmlException) { }
        }
        Add(Path.GetFullPath(webProject));
        if (projects.Count == 0) return null;

        string directory;
        try
        {
            var hint = XDocument.Load(webProject).Descendants().Where(e => e.Name.LocalName == "HintPath").Select(e => e.Value.Trim())
                .Select(h => Regex.Match(h, @"^(?<before>.*?)[\\/]?packages[\\/]", RegexOptions.IgnoreCase)).FirstOrDefault(m => m.Success);
            directory = hint != null
                ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(webProject)!, hint.Groups["before"].Value.Length > 0 ? hint.Groups["before"].Value : "."))
                : Path.GetDirectoryName(Path.GetDirectoryName(webProject)!)!;
        }
        catch (System.Xml.XmlException) { return null; }
        if (!directory.StartsWith(root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) directory = Path.GetDirectoryName(webProject)!;

        var solution = Path.Combine(directory, "FrameworkOnCore.Original.sln");
        var text = new System.Text.StringBuilder("Microsoft Visual Studio Solution File, Format Version 12.00\r\n");
        var guids = new List<string>();
        foreach (var project in projects)
        {
            var guid = XDocument.Load(project).Descendants().FirstOrDefault(e => e.Name.LocalName == "ProjectGuid")?.Value.Trim().ToUpperInvariant() is { Length: > 0 } own
                ? own : "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}";
            guids.Add(guid);
            var type = FrameworkOnCore.Analysis.ProjectKinds.Of(project) switch
            {
                FrameworkOnCore.Analysis.ProjectKind.VisualBasic => "{F184B08F-C81C-45F6-A57F-5ABD9991F28F}",
                FrameworkOnCore.Analysis.ProjectKind.FSharp => "{F2A71F9B-5D33-465A-A702-920D77279786}",
                FrameworkOnCore.Analysis.ProjectKind.Cpp => "{8BC9CEB8-8B4A-11D0-8D11-00A0C91BC942}",
                _ => "{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}",
            };
            text.Append($"Project(\"{type}\") = \"{Path.GetFileNameWithoutExtension(project)}\", \"{Path.GetRelativePath(directory, project)}\", \"{guid}\"\r\nEndProject\r\n");
        }
        text.Append($"Global\r\n\tGlobalSection(SolutionConfigurationPlatforms) = preSolution\r\n\t\t{configuration}|Any CPU = {configuration}|Any CPU\r\n\tEndGlobalSection\r\n");
        text.Append("\tGlobalSection(ProjectConfigurationPlatforms) = postSolution\r\n");
        foreach (var guid in guids)
            text.Append($"\t\t{guid}.{configuration}|Any CPU.ActiveCfg = {configuration}|Any CPU\r\n\t\t{guid}.{configuration}|Any CPU.Build.0 = {configuration}|Any CPU\r\n");
        text.Append("\tEndGlobalSection\r\nEndGlobal\r\n");
        File.WriteAllText(solution, text.ToString());
        report.Add(Report.Kind.Project, "original build", $"no solution with {Path.GetFileName(webProject)}: {Path.GetRelativePath(root, solution)} written in the copy, of it and the {projects.Count - 1} project(s) it references");
        return solution;
    }

    // A project's AssemblyInfo file (Properties\AssemblyInfo.cs, My Project\AssemblyInfo.vb) it lists and the repository has
    // not: an empty one, which has none of the assembly's attributes (a sample published without it: MvcMovie, CS2001).
    void WriteMissingAssemblyInfo(string root, IEnumerable<string> projects)
    {
        foreach (var project in projects)
        {
            try
            {
                foreach (var include in XDocument.Load(project).Descendants().Where(e => e.Name.LocalName == "Compile").Select(e => (string?)e.Attribute("Include")))
                {
                    if (include == null || !Regex.IsMatch(Path.GetFileName(include), @"^AssemblyInfo\.(cs|vb)$", RegexOptions.IgnoreCase)) continue;
                    var file = Path.Combine(Path.GetDirectoryName(project)!, include);
                    if (File.Exists(file)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, "");
                    report.Add(Report.Kind.Project, "original build", $"{Path.GetRelativePath(root, file)}: listed by the project and not in the repository; an empty one in the copy (the assembly's attributes only)");
                }
            }
            catch (System.Xml.XmlException) { }
        }
    }

    // The solution's projects the original's build builds: the ones that make the application's assemblies, C# and Visual
    // Basic, F# and C++ (an F# library, a C++/CLI one the web project references: only C# and Visual Basic were built, and
    // the web project's build failed on the reference). Not the build tooling (a database project, an installer: Others).
    static List<(string Name, string Path, string Guid)> SolutionProjects(string solution) =>
        AllSolutionProjects(solution).Where(p => Built(p.Path)).ToList();

    // (Visual Studio 2008's C++ .vcproj: MSBuild does not build one, Visual Studio upgrades it to a .vcxproj)
    static bool Built(string project) =>
        FrameworkOnCore.Analysis.ProjectKinds.BuildsAssembly(FrameworkOnCore.Analysis.ProjectKinds.Of(project)) && !project.EndsWith(".vcproj", StringComparison.OrdinalIgnoreCase);

    static List<(string Name, string Path, string Guid)> AllSolutionProjects(string solution)
    {
        var directory = Path.GetDirectoryName(solution)!;
        return Regex.Matches(File.ReadAllText(solution), @"Project\(""\{[^}]+\}""\)\s*=\s*""([^""]*)"",\s*""([^""]+\.\w*proj)"",\s*""(\{[^}]+\})""")
            .Select(m => (m.Groups[1].Value, Path.GetFullPath(Path.Combine(directory, m.Groups[2].Value.Replace('\\', Path.DirectorySeparatorChar))), m.Groups[3].Value.ToUpperInvariant())).ToList();
    }

    /// <summary>The solution's projects the original's build leaves (ProjectKinds: build tooling, shared projects, other
    /// runtimes'), each with what it is: they make nothing the application runs.</summary>
    internal static List<(string Path, string What)> Others(string solution) =>
        AllSolutionProjects(solution).Where(p => !Built(p.Path))
            .Select(p => (p.Path, FrameworkOnCore.Analysis.ProjectKinds.Describe(p.Path) +
                (p.Path.EndsWith(".vcproj", StringComparison.OrdinalIgnoreCase) ? ", which MSBuild does not build (Visual Studio upgrades it to a .vcxproj)" : ""))).ToList();

    /// <summary>
    /// The platform a project is built for in the solution's platform (its ProjectConfigurationPlatforms' ActiveCfg:
    /// "{guid}.Release|Any CPU.ActiveCfg = Release|Win32"), for a C++ project, which has no AnyCPU (MSB8013); null: AnyCPU,
    /// as the others are built.
    /// </summary>
    internal static string? CppPlatform(string solutionText, string project, string guid, string configuration)
    {
        if (FrameworkOnCore.Analysis.ProjectKinds.Of(project) != FrameworkOnCore.Analysis.ProjectKind.Cpp) return null;
        var active = Regex.Matches(solutionText, $@"(?m)^\s*{Regex.Escape(guid)}\.{Regex.Escape(configuration)}\|(?<solution>[^.=]+?)\.ActiveCfg\s*=\s*[^|\r\n]+\|(?<platform>[^\r\n]+?)\s*$", RegexOptions.IgnoreCase)
            .Select(m => (Solution: m.Groups["solution"].Value.Trim(), Platform: m.Groups["platform"].Value.Trim())).ToList();
        return active.OrderBy(a => a.Solution is "Any CPU" or "Mixed Platforms" ? 0 : 1).Select(a => a.Platform).FirstOrDefault() ?? "Win32";
    }

    // The projects the configuration builds, in dependency order (project references, the solution's
    // ProjectDependencies: a project may use another's output by a reference to its DLL - DNN's log4net).
    static List<string> SolutionOrder(string solution, string configuration)
    {
        var text = File.ReadAllText(solution);
        var projects = SolutionProjects(solution);
        var platforms = Regex.Matches(text, $@"(?m)^\s*{Regex.Escape(configuration)}\|([^=]+?)\s*=").Select(m => m.Groups[1].Value).Distinct().ToList();
        var platform = new[] { "Any CPU", "Mixed Platforms" }.Concat(platforms).FirstOrDefault(p => platforms.Contains(p)) ?? "Any CPU";
        var built = projects.Where(p => text.Contains($"{p.Guid}.{configuration}|{platform}.Build.0", StringComparison.OrdinalIgnoreCase)).ToList();

        var dependencies = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (Match block in Regex.Matches(text, @"(?s)Project\(""\{[^}]+\}""\)\s*=\s*""[^""]*"",\s*""[^""]+"",\s*""(\{[^}]+\})""(.*?)EndProject\b"))
        {
            var section = Regex.Match(block.Groups[2].Value, @"(?s)ProjectSection\(ProjectDependencies\)(.*?)EndProjectSection");
            if (section.Success) dependencies[block.Groups[1].Value] = Regex.Matches(section.Groups[1].Value, @"(\{[^}]+\})\s*=").Select(m => m.Groups[1].Value).ToList();
        }

        var order = new List<string>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit((string Name, string Path, string Guid) project)
        {
            if (order.Contains(project.Path, StringComparer.OrdinalIgnoreCase) || !visiting.Add(project.Path)) return;
            try
            {
                foreach (var reference in XDocument.Load(project.Path).Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
                {
                    var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project.Path)!, (string?)reference.Attribute("Include") ?? ""));
                    var dependency = built.FirstOrDefault(b => b.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                    if (dependency.Path != null) Visit(dependency);
                }
            }
            catch (System.Xml.XmlException) { }
            foreach (var guid in dependencies.GetValueOrDefault(project.Guid) ?? new List<string>())
            {
                var dependency = built.FirstOrDefault(b => b.Guid.Equals(guid, StringComparison.OrdinalIgnoreCase));
                if (dependency.Path != null) Visit(dependency);
            }
            order.Add(project.Path);
        }
        foreach (var project in built) Visit(project);
        return order;
    }

    // Project references to a path that is not there, whose project (its GUID) is in the solution: that project.
    void RepairProjectReferences(string root, string solution)
    {
        var byGuid = SolutionProjects(solution).GroupBy(p => p.Guid).ToDictionary(g => g.Key, g => g.First().Path, StringComparer.OrdinalIgnoreCase);
        foreach (var (_, project, _) in SolutionProjects(solution))
        {
            if (!File.Exists(project)) continue;
            var document = XDocument.Load(project, LoadOptions.PreserveWhitespace);
            var changed = false;
            foreach (var reference in document.Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
            {
                var include = (string?)reference.Attribute("Include");
                var guid = reference.Elements().FirstOrDefault(e => e.Name.LocalName == "Project")?.Value.Trim().ToUpperInvariant();
                if (include == null || guid == null || File.Exists(Path.Combine(Path.GetDirectoryName(project)!, include))) continue;
                if (!byGuid.TryGetValue(guid, out var target) || !File.Exists(target)) continue;
                var repaired = Path.GetRelativePath(Path.GetDirectoryName(project)!, target);
                reference.SetAttributeValue("Include", repaired);
                changed = true;
                report.Add(Report.Kind.Project, "original build", $"{Path.GetRelativePath(root, project)}: project reference {include} is not there; the solution's project of its GUID ({repaired}), as Visual Studio finds it");
            }
            if (changed) document.Save(project, SaveOptions.DisableFormatting);
        }
    }

    static readonly Regex webApplicationTargets = new(@"(?<prefix>\$\(MSBuildExtensionsPath(32)?\)\\Microsoft\\VisualStudio\\)v(?<version>\d+\.\d+)(?<suffix>\\WebApplications\\Microsoft\.WebApplication\.targets)", RegexOptions.Compiled);

    // An unconditional import of an older Visual Studio's Web Application targets (not installed): the installed one's.
    void UpgradeWebApplicationTargets(string root, IEnumerable<string> projects, string msbuild)
    {
        // <VS>\MSBuild\Current\Bin\MSBuild.exe (or Bin\amd64): the extensions are under <VS>\MSBuild.
        var extensions = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(msbuild)!, msbuild.Contains(@"\amd64\", StringComparison.OrdinalIgnoreCase) ? @"..\..\.." : @"..\.."));
        foreach (var project in projects)
        {
            var text = File.ReadAllText(project);
            var changed = false;
            var upgraded = Regex.Replace(text, @"<Import\s+Project=""(?<path>[^""]*)""\s*/>", import =>
            {
                var match = webApplicationTargets.Match(import.Groups["path"].Value);
                if (!match.Success) return import.Value;
                var installed = Path.Combine(extensions, "Microsoft", "VisualStudio", "v" + match.Groups["version"].Value, "WebApplications", "Microsoft.WebApplication.targets");
                if (File.Exists(installed)) return import.Value;
                changed = true;
                return import.Value.Replace(match.Value, match.Groups["prefix"].Value + "v$(VisualStudioVersion)" + match.Groups["suffix"].Value);
            });
            if (!changed) continue;
            File.WriteAllText(project, upgraded);
            report.Add(Report.Kind.Project, "original build", $"{Path.GetRelativePath(root, project)}: the Web Application targets of an older Visual Studio (not installed) made the installed one's, as Visual Studio's project upgrade does");
        }
    }

    // Imported after Microsoft.Common.targets in every project: the Compile items made unique before the compiler runs.
    static string WriteAfterCommonTargets()
    {
        var file = Path.Combine(toolsCache, "original-build.targets");
        Directory.CreateDirectory(toolsCache);
        File.WriteAllText(file, """
            <Project>
              <!-- References Visual Studio finds and its Build Tools do not: MSTest v1's framework
                   (Microsoft.VisualStudio.QualityTools.UnitTestFramework, a test project's reference without a path:
                   BlogEngine.Tests). The Build Tools have it in their test platform's folder, which no search path names
                   (Visual Studio's own reference folders are not in them). That folder searched last, after every other. -->
              <PropertyGroup>
                <FrameworkOnCoreTestPlatform>$(VsInstallRoot)\Common7\IDE\Extensions\TestPlatform</FrameworkOnCoreTestPlatform>
                <AssemblySearchPaths Condition="'$(VsInstallRoot)' != '' and Exists('$(FrameworkOnCoreTestPlatform)')">$(AssemblySearchPaths);$(FrameworkOnCoreTestPlatform)</AssemblySearchPaths>
              </PropertyGroup>
              <Target Name="FrameworkOnCoreUniqueCompile" BeforeTargets="CoreCompile">
                <RemoveDuplicates Inputs="@(Compile)">
                  <Output TaskParameter="Filtered" ItemName="_FrameworkOnCoreCompile" />
                </RemoveDuplicates>
                <ItemGroup>
                  <Compile Remove="@(Compile)" />
                  <Compile Include="@(_FrameworkOnCoreCompile)" />
                </ItemGroup>
              </Target>
            </Project>
            """);
        return file;
    }

    // What to install when there is neither Visual Studio nor its Build Tools: the Build Tools with the web projects'
    // targets and .NET Framework 4.8's targeting pack (Visual Studio with ASP.NET and web development does as well; a Cake
    // build takes the machine's reference assemblies).
    const string BuildToolsInstall = "install Visual Studio (ASP.NET and web development), or its Build Tools: winget install Microsoft.VisualStudio.2022.BuildTools --override \"--quiet --wait --add Microsoft.VisualStudio.Workload.WebBuildTools --add Microsoft.VisualStudio.Workload.MSBuildTools --add Microsoft.Net.Component.4.8.TargetingPack --includeRecommended\" (as an administrator)";

    // Every .NET Framework version's reference assemblies (NuGet's Microsoft.NETFramework.ReferenceAssemblies)
    // in one root: <cache>\reference-assemblies (with .NETFramework\v4.x under it).
    string EnsureReferenceAssemblies()
    {
        var root = Path.Combine(toolsCache, "reference-assemblies");
        using var http = new HttpClient();
        foreach (var version in frameworkVersions)
        {
            var marker = Path.Combine(root, $".{version}");
            if (File.Exists(marker)) continue;
            var id = $"microsoft.netframework.referenceassemblies.{version}";
            var package = http.GetByteArrayAsync($"https://api.nuget.org/v3-flatcontainer/{id}/1.0.3/{id}.1.0.3.nupkg").GetAwaiter().GetResult();
            using var archive = new ZipArchive(new MemoryStream(package));
            foreach (var entry in archive.Entries.Where(e => e.FullName.StartsWith("build/.NETFramework/", StringComparison.OrdinalIgnoreCase) && e.Name.Length > 0))
            {
                var target = Path.Combine(root, entry.FullName.Substring("build/".Length).Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target);
            }
            File.WriteAllText(marker, "");
        }
        return root;
    }

    string EnsureNuGet()
    {
        var nuget = Path.Combine(toolsCache, "nuget.exe");
        if (!File.Exists(nuget))
        {
            Directory.CreateDirectory(toolsCache);
            using var http = new HttpClient();
            File.WriteAllBytes(nuget, http.GetByteArrayAsync("https://dist.nuget.org/win-x86-commandline/latest/nuget.exe").GetAwaiter().GetResult());
        }
        return nuget;
    }
}
