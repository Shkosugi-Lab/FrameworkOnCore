using System.Text;
using System.Text.RegularExpressions;
using FrameworkOnCore.Converter;

// FrameworkOnCore: converts a .NET Framework web application (Web Forms, C#) to .NET 10 on
// WebFormsForCore, to run on Linux. See LINUX-CONVERTER-DESIGN.md. Its projects are C# and Visual Basic, and F# libraries.
//
//   FrameworkOnCore.Converter <web project .csproj|.vbproj> --out <dir> [--root <dir>] [--runtime <dir>]
//                             [--culture-profile <file>] [--iis-profile <file>] [--no-build]
//
// --root     the repository to copy (default: the topmost folder above the project with a .sln)
// --runtime  where FrameworkOnCore's feed (_feed) and the shims (shims) are
//            (default: experiments/wf4c above the current folder, or above the converter). FrameworkOnCore's packages are
//            fetched into _feed from the GitHub Release when they are not there (RuntimeSetup).
// --culture-profile  the original server's culture data (capture-culture.ps1), placed in App_Data
// --iis-profile  the original server's IIS settings for the site (capture-iis.ps1), placed as iis-profile.config; the
//            report tells the IIS features the site uses that the host does not do
// --site     the deployed site (the original build's web folder, or the site's folder on the IIS
//            server): what the application is made of. Its assemblies built from the repository are
//            rebuilt for .NET 10 and the site is assembled in <out>\site (run bin\<web>.dll there).
// --build-original [target]  get the deployed site by building the repository with its own build
//            (a Cake build: Cake Frosting or a .cake script; its default target, or the one given)
//            in a copy (<out>.original-<time>, a new one each time; the earlier ones deleted after the build, those
//            that cannot be left for the next time); the site it deploys is then --site. Without one, the solution
//            with the web project, as Visual Studio builds it (Windows, Visual Studio's MSBuild).
//            --build-original auto: only when the site is made by the build (OriginalBuildAdvice; build-original-advice
//            prints why). Without --build-original such a site is reported unresolved.
// --configuration <name>  the configuration the site is built in (Release when not given): the projects' conditions
//            are read for it, a solution is built in it, and the converted projects build in it (BuildConfiguration). openIMIS: DemoRelease,
//            the one whose web.config transform the repository has; its code under #If DEMO is that build's.
// --original-step <project;target>  a setup step of the repository after its build (repeatable).
// --msbuild visualstudio|buildtools|<folder>  the MSBuild the original build runs (MSBuildInstances): Visual Studio's or
//            its Build Tools' (their newest), or that installation's. Needed when both kinds are installed; with one kind,
//            its newest is taken. Not applied to a Cake build (its script finds its MSBuild).
// --deploy   how it is deployed on Linux: container (Dockerfile), linux (deploy/linux/install.sh, systemd),
//            both (the default) or none. See DeployWriter.
// --case-insensitive on|off  file names without regard to case in the deployment, as on Windows (on, the default: the
//            library casefs/libfoccase.so, fetched (the build GitHub Actions published of its sources) or built by
//            casefs/build.ps1, preloaded by start.sh; off: Linux's).
// --choices <file>  what the user chose per component (foc-choices.json; analyze writes one with the defaults): the
//            rules of options not chosen are left out. Without it, the catalog's defaults (as always). --case-insensitive
//            given is over the file's file-name-case.
// --code-page <n>  the ANSI code page of the machine the application was built on (932: Shift_JIS, 1252: Western European):
//            its sources without a byte order mark that are not UTF-8 were read in it (csc, vbc; ASP.NET its pages), unless
//            a project says (CodePage). Without it, this machine's (Windows); none on Linux (SourceEncoding).
// --result <file>  for programs that run the converter (Studio): what it made, as JSON (ResultFile.ConversionResult:
//            succeeded, built, webProject, report, sections with their counts, site and siteAssembly when built), written
//            when it ends with a result (exit code 0 or 1), removed when it starts. The printed lines are for people and
//            may change; programs read this.

//
//   FrameworkOnCore.Converter analyze <project> --out <dir> [--root <dir>] [--configuration <name>] [--runtime <dir>]
//            the .NET Framework APIs the application uses, their counts, and what .NET 10 has of each (AnalyzeCommand):
//            api-analysis.json and API-ANALYSIS.md, nothing converted.
//
//   FrameworkOnCore.Converter build-original <project> --out <dir> [--root <dir>] [--configuration <name>] [--target <name>] [--msbuild <which>]
//            the original application built as --build-original builds it, nothing converted; prints "site: <path>"
//            (BuildOriginalCommand). --result <file>: the same as JSON (succeeded, site, log, report), for programs.
//
//   FrameworkOnCore.Converter build-original-advice <project> [--root <dir>]
//            whether the site is made by building the application (--build-original), and why.
//
//   FrameworkOnCore.Converter snapshot <out> --source <root> --baseline <file> [--site <dir>] [--exit <code>] [--update] [--diff <file>]
//            what a conversion decided, read back from its output (SnapshotCommand), compared with a baseline or recorded.

// The code pages .NET Framework had (an XML declaration's shift_jis: web.config; the sources' code page).
FrameworkOnCore.Analysis.SourceEncoding.Register();
CommandLine.TellUnhandled();
if (args.Length > 0 && args[0] == "analyze") return CommandLine.Run(() => AnalyzeCommand.Run(args[1..], RuntimeSetup.Find));
if (args.Length > 0 && args[0] == "build-original") return CommandLine.Run(() => BuildOriginalCommand.Run(args[1..]));
if (args.Length > 0 && args[0] == "snapshot") return CommandLine.Run(() => SnapshotCommand.Run(args[1..]));
if (args.Length > 0 && args[0] == "build-original-advice") return CommandLine.Run(() => BuildOriginalCommand.Advise(args[1..]));

string? project = null, outDirectory = null, rootDirectory = null, runtimeDirectory = null, cultureProfile = null, iisProfile = null, site = null, originalTarget = null, configuration = null;
var build = true;
var buildOriginal = false;
var buildOriginalAuto = false;
var deployKinds = "both";
bool? caseInsensitive = null;
string? choicesFile = null;
int? codePage = null;
var originalSteps = new List<(string Project, string Target)>();
string? msbuildChoice = null;
string? resultFile = null;
try
{
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--out": outDirectory = CommandLine.Value(args, ref i); break;
        case "--root": rootDirectory = CommandLine.Value(args, ref i); break;
        case "--runtime": runtimeDirectory = CommandLine.Value(args, ref i); break;
        case "--culture-profile": cultureProfile = CommandLine.Value(args, ref i); break;
        case "--iis-profile": iisProfile = CommandLine.Value(args, ref i); break;
        case "--site": site = Path.GetFullPath(CommandLine.Value(args, ref i)); break;
        case "--no-build": build = false; break;
        case "--deploy": deployKinds = CommandLine.OneOf("--deploy", CommandLine.Value(args, ref i), "container", "linux", "both", "none"); break;
        case "--case-insensitive":
            var value = CommandLine.Value(args, ref i);
            if (value is not ("on" or "off")) { Console.Error.WriteLine($"--case-insensitive: on or off, not {value}"); return 2; }
            caseInsensitive = value == "on";
            break;
        case "--configuration": configuration = CommandLine.Value(args, ref i); break;
        case "--msbuild": msbuildChoice = CommandLine.Value(args, ref i); break;
        case "--choices": choicesFile = CommandLine.Value(args, ref i); break;
        case "--result": resultFile = Path.GetFullPath(CommandLine.Value(args, ref i)); break;
        case "--code-page":
            var page = CommandLine.Value(args, ref i);
            if (!int.TryParse(page, out var number) || FrameworkOnCore.Analysis.SourceEncoding.CodePage(number) == null) { Console.Error.WriteLine($"--code-page: a code page .NET has (932, 1252 ...), not {page}"); return 2; }
            codePage = number;
            break;
        case "--original-step":
            var step = CommandLine.Value(args, ref i).Split(';', 2);
            originalSteps.Add((step[0], step.Length > 1 ? step[1] : "Build"));
            break;
        case "--build-original":
            buildOriginal = true;
            if (i + 1 < args.Length && args[i + 1] == "auto") { buildOriginalAuto = true; i++; }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) && !args[i + 1].EndsWith("proj", StringComparison.OrdinalIgnoreCase)) originalTarget = CommandLine.Value(args, ref i);
            break;
        default: CommandLine.Positional(ref project, args[i], "project"); break;
    }
}
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
if (project == null || outDirectory == null)
{
    Console.Error.WriteLine("usage: FrameworkOnCore.Converter <web project .csproj|.vbproj> --out <dir> [--root <dir>] [--runtime <dir>] [--culture-profile <file>] [--iis-profile <file>] [--configuration <name>] [--site <dir> | --build-original [target] [--msbuild visualstudio|buildtools|<folder>]] [--deploy container|linux|both|none] [--case-insensitive on|off] [--choices <file>] [--code-page <n>] [--no-build] [--result <file>]");
    return 2;
}
// The result of an earlier run is not taken for this one's (--result).
ResultFile.Clear(resultFile);
// What is given is there, and what it is to be: told before anything is copied (a profile that is no profile ended the
// conversion half done, with an exception's trace).
try
{
    project = CommandLine.Project(project);
    if (rootDirectory != null) rootDirectory = CommandLine.Folder("--root", rootDirectory);
    if (runtimeDirectory != null) runtimeDirectory = CommandLine.Folder("--runtime", runtimeDirectory);
    if (site != null) site = CommandLine.Folder("--site", site);
    if (File.Exists(outDirectory)) throw new UsageException($"--out {outDirectory}: a file, not a folder");
    foreach (var (stepProject, _) in originalSteps) CommandLine.Step(rootDirectory ?? Paths.FindRoot(project), stepProject);
    if (choicesFile != null) choicesFile = CommandLine.File_("--choices", choicesFile, "the choices' JSON (foc-choices.json)", f => FrameworkOnCore.Analysis.Choices.Load(f));
    if (cultureProfile != null)
        cultureProfile = CommandLine.File_("--culture-profile", cultureProfile, "a culture profile (capture-culture.ps1 writes one)", f =>
        {
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object || !document.RootElement.TryGetProperty("Cultures", out var cultures) || cultures.ValueKind != System.Text.Json.JsonValueKind.Object)
                throw new InvalidDataException("no Cultures in it");
        });
    if (iisProfile != null)
        iisProfile = CommandLine.File_("--iis-profile", iisProfile, "an IIS profile (capture-iis.ps1 writes one)", f =>
        {
            if (System.Xml.Linq.XDocument.Load(f).Root?.Name.LocalName != "iisProfile") throw new InvalidDataException("its root is not iisProfile");
        });
}
catch (UsageException e)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}
// The code page the sources without a byte order mark that are not UTF-8 were written in.
if (codePage != null) FrameworkOnCore.Analysis.SourceEncoding.MachineCodePage = codePage;

// (the names as the disk has them: "APP.CSPROJ" given for App.csproj converts as App.csproj)
project = Paths.OnDisk(project);
var sourceRoot = Paths.OnDisk(rootDirectory ?? Paths.FindRoot(project));
var outRoot = Paths.OnDisk(outDirectory);
if (Paths.OutputOverlap(sourceRoot, outRoot) is { } overlap) { Console.Error.WriteLine(overlap); return 2; }
if (Paths.OutputNotBuildable(outRoot) is { } notBuildable) { Console.Error.WriteLine(notBuildable); return 2; }
if (Paths.OutputNotOurs(outRoot) is { } notOurs) { Console.Error.WriteLine(notOurs); return 2; }
runtimeDirectory = Path.GetFullPath(runtimeDirectory ?? RuntimeSetup.Find() ?? throw new InvalidOperationException("--runtime: experiments/wf4c not found"));
var runtime = new RuntimeLayout(Path.Combine(runtimeDirectory, "_feed"), RuntimeSetup.ShimProjects(runtimeDirectory));

var report = new Report();
var rules = Rules.Load(Path.Combine(AppContext.BaseDirectory, "rules", "packages.json"));
RuntimeSetup.EnsureFeed(runtimeDirectory, rules.FrameworkOnCoreVersion, Console.WriteLine);
// The user's choices: validated against the catalog, the rules narrowed to them; each one not the default reported.
var catalog = FrameworkOnCore.Analysis.Catalog.Default();
var choices = choicesFile != null ? FrameworkOnCore.Analysis.Choices.Load(choicesFile) : new FrameworkOnCore.Analysis.Choices();
if (choices.Validate(catalog) is { Count: > 0 } choiceErrors)
{
    foreach (var error in choiceErrors) Console.Error.WriteLine($"--choices {choicesFile}: {error}");
    return 2;
}
rules = rules.Choose(choices, catalog);
foreach (var (component, option) in choices.Components.Where(c => catalog.DefaultOf(c.Key).Id != c.Value))
    report.Add(Report.Kind.Project, "choices", $"{component}: {option} (default {catalog.DefaultOf(component).Id})");
foreach (var (api, option) in choices.Apis)
    report.Add(Report.Kind.Project, "choices", $"{api}: {option}");
foreach (var setting in catalog.Settings)
    if (choices.Settings.TryGetValue(setting.Id, out var option) && option != setting.DefaultOption.Id && !(setting.Id == "file-name-case" && caseInsensitive != null))
        report.Add(Report.Kind.Project, "choices", $"{setting.Id}: {option}");
caseInsensitive ??= choices.SettingOf(catalog, "file-name-case") == "insensitive";
// Whether the site is made by building the application (OriginalBuildAdvice): --build-original auto builds it when so;
// without --build-original (or --site) a site that is made by the build is reported unresolved, the web project's
// folder lacking what the build puts in it.
if (site == null && (buildOriginalAuto || !buildOriginal))
{
    var advice = OriginalBuildAdvice.Of(project, sourceRoot);
    if (buildOriginalAuto)
    {
        buildOriginal = advice.Needed;
        report.Add(Report.Kind.Project, "original build", advice.Needed
            ? $"--build-original auto: built ({string.Join("; ", advice.Reasons.Take(3))}{(advice.Reasons.Count > 3 ? "; ..." : "")})"
            : "--build-original auto: not built (the web project's folder is the site)");
    }
    else if (advice.Needed)
        report.Add(Report.Kind.Error, "original build", $"the site is made by building the application, and it was not built (convert with --build-original): {string.Join("; ", advice.Reasons.Take(3))}{(advice.Reasons.Count > 3 ? $"; and {advice.Reasons.Count - 3} more" : "")}");
}
if (buildOriginal)
{
    var originalWork = outRoot.TrimEnd('\\', '/') + ".original";
    var originalLog = originalWork + ".build.log";
    Directory.CreateDirectory(Path.GetDirectoryName(originalWork)!);  // beside <out>, whose folder may not be there yet
    File.Delete(originalLog);
    site = new OriginalBuild(report, originalLog, configuration, msbuildChoice).Run(sourceRoot, originalWork, project, originalTarget, originalSteps);
    if (site == null)
    {
        var failedReport = Path.Combine(Directory.CreateDirectory(outRoot).FullName, "CONVERSION-REPORT.md");
        File.WriteAllText(failedReport, report.ToMarkdown($"FrameworkOnCore: {Path.GetFileName(project)}"), new UTF8Encoding(false));
        ResultFile.Write(resultFile, new ConversionResult(false, false, null, failedReport, report.Counts(), null, null));
        Console.WriteLine($"original build FAILED; log: {originalLog}");
        return 1;
    }
}
Console.WriteLine($"copying {sourceRoot} -> {outRoot}");
Paths.CopyTree(sourceRoot, outRoot);
BuildConfiguration.Write(outRoot, configuration ?? BuildConfiguration.Default, report);

// Deployed on Linux without the original server's culture profile: this machine's (CultureCapture).
if (cultureProfile == null && deployKinds is "container" or "linux" or "both")
    cultureProfile = CultureCapture.FromThisMachine(project, runtimeDirectory, outRoot, report);

var converter = new ProjectConverter(rules, report, new Conditions(configuration ?? BuildConfiguration.Default, "AnyCPU", report), sourceRoot, outRoot, runtime,
    deployedBin: site != null ? Path.Combine(site, "bin") : null);
var web = converter.Convert(project, isWeb: true);

// With the deployed site: the assemblies in its bin built from the repository's projects are part of
// the application, referenced by the web project or not (mojoPortal's features reference the web
// project; its build scripts put them in the site).
var others = new List<ConvertedProject>();
if (site != null)
{
    foreach (var (assembly, member) in SiteAssembler.BuiltFromSource(site, converter))
    {
        if (!ProjectConverter.IsConvertible(member))
        {
            // (what it is decides whether .NET runs it: an IL-only one does, a mixed-mode C++/CLI one does not)
            var image = FrameworkOnCore.Analysis.ProjectKinds.ImageOf(Path.Combine(site, "bin", assembly + ".dll"));
            var notLoaded = image is { } kind ? FrameworkOnCore.Analysis.ProjectKinds.NotLoaded(kind) : null;
            report.Add(Report.Kind.Unsupported, assembly, $"in the deployed site, built by {Path.GetFileName(member)} ({FrameworkOnCore.Analysis.ProjectKinds.Describe(member)}): not converted (C#, Visual Basic and F# projects are); the .NET Framework assembly is left" +
                (notLoaded != null ? $": {notLoaded}" : image == FrameworkOnCore.Analysis.ImageKind.ILOnly ? " (IL only, which .NET loads)" : ""));
            continue;
        }
        if (converter.Converted.Any(c => c.SourcePath.Equals(member, StringComparison.OrdinalIgnoreCase))) continue;
        others.Add(converter.Convert(member, isWeb: false, copyLocal: true));
        report.Add(Report.Kind.Project, assembly, $"in the deployed site, built by {Path.GetFileName(member)} which the web project does not reference: converted and built on its own");
    }
}

// Once every project is converted: the properties the packages any of them uses need, on the web project; its host
// (Program.cs), which looks for routes in all of them.
converter.WriteApplicationProperties(web);
WriteHost(web);

// A package taken as its .NET Framework asset is so for the projects that see it through another one too.
FrameworkAssetsFlow.Apply(converter.Converted, rules, report);
// Converted projects in one folder: each in its own obj and bin, or their restores and builds overwrite each other's.
BuildConfiguration.SeparateSharedFolders(outRoot, converter.Converted.Select(c => c.TargetPath), report);

// Built as one solution: the web project and every converted project, in the configuration the site was built in (a
// solution's own default is Debug, which it gives its projects whatever their Directory.Build.props says).
var buildTarget = Path.Combine(outRoot, "FrameworkOnCore.slnx");
File.WriteAllText(buildTarget,
    "<Solution>\n" + $"  <Configurations>\n    <BuildType Name=\"{System.Security.SecurityElement.Escape(configuration ?? BuildConfiguration.Default)}\" />\n  </Configurations>\n" + string.Concat(converter.Converted.Select(c => $"  <Project Path=\"{System.Security.SecurityElement.Escape(Path.GetRelativePath(outRoot, c.TargetPath).Replace('\\', '/'))}\" />\n")) + "</Solution>\n",
    new UTF8Encoding(false));

var succeeded = true;
// The builds' log (next to the output, as the original's is): what is being built, while it is (Studio shows it).
var buildLog = outRoot.TrimEnd('\\', '/') + ".build.log";
File.Delete(buildLog);
// One conversion's build at a time for a runtime folder: the converted projects reference its shim projects, built
// where they are (two builds at once: "Cannot open ...FrameworkOnCore.Compat.ForDlls.dll for writing"). Held until this
// process ends; without it where the folder cannot be written.
FileStream? buildLock = build ? RuntimeSetup.BuildLock(runtimeDirectory, Console.WriteLine) : null;
if (build) succeeded = new BuildFixer(report, converter.Converted, outRoot, rules)
{
    Log = buildLog,
    HostFiles = [Path.Combine(Path.GetDirectoryName(web.TargetPath)!, ProjectConverter.ProgramFile(web.TargetPath))],
}.Run(buildTarget);
// DLLs without source that refer to types where .NET 10 does not have them: retargeted into foc-retargeted, which
// the projects' build copies in their place (FocUseRetargetedAssemblies); built again to take them.
HashSet<string> preferred;
try { preferred = AssemblyRetargeter.PreferredAssemblies(runtime.Feed, runtime.ShimProjects); }
catch (InvalidDataException e)
{
    // A package of the feed that is no ZIP (a download or a copy cut short): told, not an exception's trace.
    Console.Error.WriteLine($"{runtime.Feed}: {e.Message}");
    return 1;
}
// The choice for them (component dll-references): retargeted (the default), or left as they are.
var retargetDlls = choices.OptionOf(catalog, "dll-references") != "none";
if (!retargetDlls) report.Add(Report.Kind.Unsupported, "dll-references", "DLLs' references not retargeted (the choice): a type .NET 10 has in another assembly than the DLL names fails where it is used (TypeLoadException, MissingMethodException)");
var ownAssemblies = converter.Converted.Select(c => c.AssemblyName ?? c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
if (build && succeeded)
{
    var retargetedFolder = Path.Combine(outRoot, ProjectConverter.RetargetedFolder);
    var webBin = Path.Combine(Path.GetDirectoryName(web.TargetPath)!, "bin");
    // Framework references only DLLs make (System.Web.Mvc.dll references System.Data.Linq for its Binary model
    // binder; MVC applications rarely do): their packages are added to the web project and it is built again,
    // so the references bind (a rule the application's own references would get, ConvertSdk / ConvertOld).
    if (Directory.Exists(webBin) && AssemblyRetargeter.ReferencedMissing(webBin, rules.FrameworkReferences.Keys) is { Count: > 0 } missing)
    {
        var packages = new List<Package>();
        foreach (var (assembly, by) in missing)
        {
            var decision = rules.Reference(assembly);
            packages.AddRange(decision.Companions.Prepend(decision.Package!));
            report.Add(Report.Kind.Project, "bin", $"{assembly} referenced by {string.Join(", ", by.Distinct())} (no project references it): its package {decision.Package!.Id} added");
        }
        var webProject = ProjectFile.Load(web.TargetPath);
        webProject.AddPackageReferences(packages.DistinctBy(p => p.Id));
        webProject.Save();
        Console.WriteLine("packages for the DLLs' framework references added: building again");
        var (missingExit, missingOutput) = BuildFixer.Dotnet($"build \"{buildTarget}\" -nologo -v q", buildLog);
        if (missingExit != 0)
        {
            report.Add(Report.Kind.Error, "build", "the build with the DLLs' framework references failed: " + string.Join(" / ", missingOutput.Split('\n').Where(l => l.Contains(" error ")).Take(5)));
            succeeded = false;
        }
    }
    if (build && succeeded && retargetDlls && Directory.Exists(webBin) && AssemblyRetargeter.RetargetFolder(webBin, retargetedFolder, preferred, ownAssemblies, report, rules.DllCallReplacements).Any(r => r.Retargeted.Count > 0 || r.Replaced.Count > 0))
    {
        Console.WriteLine($"retargeted DLLs in {retargetedFolder}: building again");
        var (exit, output) = BuildFixer.Dotnet($"build \"{buildTarget}\" -nologo -v q", buildLog);
        if (exit != 0)
        {
            report.Add(Report.Kind.Error, "build", "the build with the retargeted DLLs failed: " + string.Join(" / ", output.Split('\n').Where(l => l.Contains(" error ")).Take(5)));
            succeeded = false;
        }
    }
}
if (build && succeeded && site != null)
{
    // The ones built on their own, as they are after the build (the web project's are in its bin).
    var built = others.Select(o => converter.Converted.First(c => c.SourcePath == o.SourcePath)).ToList();
    SiteAssembler.Assemble(site, Path.Combine(outRoot, "site"), web, built, converter, report, cultureProfile);
    // The deployed site's .NET Framework DLLs are in it as they are: retargeted there, in place.
    if (retargetDlls) AssemblyRetargeter.RetargetFolder(Path.Combine(outRoot, "site", "bin"), null, preferred, ownAssemblies, report, rules.DllCallReplacements);
}
// How it is deployed on Linux: the assembled site, or the web project's folder (built in place).
string? deployedSite = null;
if (build && succeeded)
{
    deployedSite = site != null ? Path.Combine(outRoot, "site") : Path.GetDirectoryName(web.TargetPath)!;
    // The platform rules as chosen, for what the server compiles (App_Code, CodeFile pages, the pages' code: FrameworkOnCore.Compilers
    // rewrites it as the build's was): PlatformAnalyzer's line, then how it is replaced.
    var siteBin = Path.Combine(deployedSite, "bin");
    if (Directory.Exists(siteBin))
        File.WriteAllLines(Path.Combine(siteBin, "frameworkoncore.platform.txt"), rules.PlatformReplacements.Select(r => $"{r.Line}|{r.Replace}|{r.Replacement}"), new UTF8Encoding(false));
    // System.Web's texts in the language packs' languages, as on the original server (component language-packs).
    if (Directory.Exists(siteBin))
        LanguagePacks.Write(siteBin, cultureProfile, choices.OptionOf(catalog, "language-packs") ?? "translations", choices.SettingOf(catalog, "languages"), deployKinds, report, rules.PackageTranslated, converter.LanguagePackageCultures);
    // What of the deployed site calls into Windows' own libraries (P/Invoke): not on Linux.
    if (Directory.Exists(siteBin) && !string.Equals(deployKinds, "none", StringComparison.OrdinalIgnoreCase))
        AssemblyRetargeter.ReportWindowsCalls(siteBin, preferred, ownAssemblies, report);
    new DeployWriter(report, outRoot, runtimeDirectory, rules).Write(deployKinds, deployedSite, web, cultureProfile, caseInsensitive.Value);
}

var reportPath = Path.Combine(outRoot, "CONVERSION-REPORT.md");
File.WriteAllText(reportPath, report.ToMarkdown($"FrameworkOnCore: {Path.GetFileName(project)}"), new UTF8Encoding(false));
ResultFile.Write(resultFile, new ConversionResult(succeeded, build, web.TargetPath, reportPath, report.Counts(), deployedSite, deployedSite != null ? DeployWriter.SiteAssembly(web) : null));
Console.WriteLine($"{(build ? (succeeded ? "build succeeded" : "build FAILED") : "not built")}; web project: {web.TargetPath}; report: {reportPath}");
GC.KeepAlive(buildLock);   // (held to the end: the builds after the first, the site's assembly)
return succeeded ? 0 : 1;

// Program.cs (Program.vb) of the web project, and the culture profile. An application that routes
// (System.Web.Routing, FriendlyUrls) serves extensionless URLs, which reach Web Forms only when
// every request is handed to it; it also answers "/" itself, so IIS's default document is not
// emulated.
// Why IIS's integrated pipeline gives every request to the application's managed modules (web.config's
// system.webServer/modules), or null: runAllManagedModulesForAllRequests="true", or a module added without the
// managedHandler precondition (IIS runs those for static files and URLs that are no file too).
static string? ModulesForAllRequests(string webDirectory)
{
    var config = Paths.WebConfig(webDirectory);
    if (config == null) return null;
    System.Xml.Linq.XElement? modules;
    // By local name: old web.configs have the .NET 2.0 configuration namespace.
    try { modules = System.Xml.Linq.XDocument.Load(config).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "system.webServer")?.Elements().FirstOrDefault(e => e.Name.LocalName == "modules"); }
    catch (System.Xml.XmlException) { return null; }
    if (modules == null) return null;
    if (string.Equals((string?)modules.Attribute("runAllManagedModulesForAllRequests"), "true", StringComparison.OrdinalIgnoreCase))
        return "web.config: runAllManagedModulesForAllRequests";
    var forAll = modules.Elements().Where(e => e.Name.LocalName == "add")
        .Where(a => a.Attribute("type") != null && !((string?)a.Attribute("preCondition") ?? "").Contains("managedHandler", StringComparison.OrdinalIgnoreCase))
        .Select(a => (string?)a.Attribute("name")).ToList();
    return forAll.Count > 0 ? $"web.config: modules without the managedHandler precondition ({string.Join(", ", forAll)})" : null;
}

void WriteHost(ConvertedProject web)
{
    var directory = Path.GetDirectoryName(web.TargetPath)!;
    var visualBasic = ProjectConverter.IsVisualBasic(web.TargetPath);
    // Routes registered by the application, by a package that routes (routingPackages: FriendlyUrls) or in any of its
    // projects (DNN: DotNetNuke.Web's ServicesRoutingManager; its friendly URLs, /Login, /Terms, are rewritten by a module,
    // for requests that reach it).
    var routes = (web.Packages ?? []).Any(p => rules.RoutingPackages.Any(r => Rules.IdMatches(r, p))) ||
                 converter.Converted.Select(c => Path.GetDirectoryName(c.TargetPath)!).Append(directory).Distinct(StringComparer.OrdinalIgnoreCase)
                     .SelectMany(d => Paths.SourceFiles(d, "*.*")).Where(f => SourceLanguage.For(f) != null)
                     .Any(f => Regex.IsMatch(File.ReadAllText(f), @"RouteTable\.Routes|RouteCollection"));
    var allRequests = false;
    if (routes)
    {
        allRequests = true;
        report.Add(Report.Kind.Project, web.Name, "routes: every request goes to Web Forms");
    }
    // Managed modules IIS runs for every request (runAllManagedModulesForAllRequests, or a module without the
    // managedHandler precondition): a URL rewriter among them answers URLs that are no file (BlogEngine's /post/...,
    // /archive). Every request goes to Web Forms, as IIS gives it to them; "/" is still the default document.
    else if (ModulesForAllRequests(directory) is { } why)
    {
        allRequests = true;
        report.Add(Report.Kind.Project, web.Name, $"every request goes to Web Forms: {why}");
    }
    // The session state as the application's web.config has it (HostProgram.SerializesSession).
    var sessionMode = HostProgram.SessionStateMode(directory);
    report.Add(Report.Kind.Project, web.Name, HostProgram.SerializesSession(sessionMode)
        ? $"session state: {sessionMode} in web.config, ASP.NET Core's session (its items serialized, as {sessionMode} serializes them)"
        : sessionMode.Equals("Custom", StringComparison.OrdinalIgnoreCase) ? "session state: Custom in web.config, the application's provider, as on IIS"
        : sessionMode.Equals("Off", StringComparison.OrdinalIgnoreCase) ? "session state: Off in web.config, no session, as on IIS"
        : $"session state: {sessionMode}, System.Web's own, in the process as on IIS");
    // WCF's services (FrameworkOnCore.ServiceModel: the site has .svc files): CoreWCF before Web Forms, which would take
    // their requests (a site whose every request goes to Web Forms).
    // IIS's pipeline mode the application ran in, which it is told: integrated (IIS's default), or classic (HostProgram.ClassicPipeline).
    var classicPipeline = HostProgram.ClassicPipeline(directory, iisProfile);
    if (classicPipeline != null)
        report.Add(Report.Kind.Project, web.Name, $"IIS's classic pipeline, as on the original server: {classicPipeline} (the application is told so: HttpRuntime.UsingIntegratedPipeline false)");
    var program = HostProgram.Write(visualBasic, allRequests, sessionMode, web.ServesWcf, HostProgram.SessionTimeout(directory),
        web.ServesWcf && ProjectConverter.WcfNetTcp(directory), classicPipeline != null);
    File.WriteAllText(Path.Combine(directory, ProjectConverter.ProgramFile(web.TargetPath)), program, new UTF8Encoding(false));
    // The host's modes for IIS's features (the choices' settings): appsettings.json, where the host reads them and where
    // they can be changed after the conversion (or with environment variables: W3CLogging__Mode ...).
    HostProgram.WriteSettings(directory, choices.SettingOf(catalog, "w3c-log"), choices.SettingOf(catalog, "url-rewrite"),
        choices.SettingOf(catalog, "http-errors"), choices.SettingOf(catalog, "compression"));

    if (cultureProfile != null)
    {
        Directory.CreateDirectory(Path.Combine(directory, "App_Data"));
        File.Copy(cultureProfile, Path.Combine(directory, "App_Data", "culture-profile.json"), overwrite: true);
        report.Add(Report.Kind.Project, web.Name, "culture profile placed in App_Data (Windows: UseNls; Linux: ICU data built from it)");
    }

    // The original server's IIS settings (capture-iis.ps1): in the application's folder, read by the host under web.config's.
    if (iisProfile != null)
    {
        File.Copy(iisProfile, Path.Combine(directory, "iis-profile.config"), overwrite: true);
        report.Add(Report.Kind.Project, web.Name, "IIS profile placed as iis-profile.config (the server's settings under web.config's: MIME map, default documents, request limits, the site's log)");
    }
    // The IIS features the site uses, and the ones the host does not do.
    foreach (var finding in IisFeatures.Analyze(directory, iisProfile))
    {
        var status = finding.Status switch { IisFeatures.Status.Supported => "対応", IisFeatures.Status.Partial => "一部対応", _ => "未対応" };
        report.Add(Report.Kind.Iis, finding.Feature, $"{status}({finding.Where}){(finding.Text.Length > 0 ? ": " + finding.Text : "")}");
    }
}

