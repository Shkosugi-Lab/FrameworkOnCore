using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using FrameworkOnCore.Analysis;

namespace FrameworkOnCore.Studio;

/// <summary>A conversion of an analysed application with its saved choices: how far it is, and what it made.</summary>
public sealed record ConversionEntry
{
    /// <summary>queued, running, done (converted and built), failed, cancelled.</summary>
    public required string State { get; init; }
    public required DateTimeOffset Started { get; init; }
    public DateTimeOffset? Finished { get; init; }
    /// <summary>Built from the original's build (--build-original): every conversion since; false in one made before.</summary>
    public bool BuildOriginal { get; init; }
    /// <summary>The repository's setup steps after its build ("project;target", the converter's --original-step), ①'s.</summary>
    public IReadOnlyList<string>? OriginalSteps { get; init; }
    public string? Error { get; init; }
    /// <summary>The sections of CONVERSION-REPORT.md and their counts.</summary>
    public IReadOnlyList<ReportSection>? Sections { get; init; }
    /// <summary>The downloads, one per system it is run on (ZipKinds: windows, linux): the output without the build's
    /// intermediate files (obj), each with only its system's runtime-specific assets.</summary>
    public IReadOnlyDictionary<string, ZipEntry>? Zips { get; init; }
    /// <summary>The one download of a conversion made before there were two (every system's assets).</summary>
    public string? ZipName { get; init; }
    public long? ZipSize { get; init; }
    /// <summary>The site to run, relative to the output (the converter's --result); null in one made before it had them.</summary>
    public string? Site { get; init; }
    /// <summary>The site's assembly: it runs as "dotnet bin/&lt;name&gt;.dll" (the converter's --result).</summary>
    public string? SiteAssembly { get; init; }
}

public sealed record ReportSection(string Title, int Count);

public sealed record ZipEntry(string Name, long Size);

/// <summary>
/// Converts and builds an analysed application in Studio: the converter (FrameworkOnCore.Converter.dll beside Studio) in
/// a process of its own, with the analysis' project, repository, configuration and saved choices, its output in the
/// analysis' folder (conversion/out). One job at a time with the analyses (a conversion builds the whole application).
/// When it is built, the output is zipped for the download (without obj: the site in it runs as it is, see its
/// deploy/README.md).
/// </summary>
public sealed class Conversions(AnalysisStore store, string runtime)
{
    static readonly JsonSerializerOptions json = new(AnalysisResult.Json);
    readonly ConcurrentDictionary<string, ConversionEntry> entries = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, StudioLog> logs = new(StringComparer.Ordinal);
    readonly BackgroundJobs jobs = new();

    string Folder(string id) => Path.Combine(store.Folder(id), "conversion");
    string EntryFile(string id) => Path.Combine(Folder(id), "conversion.json");
    // What the converter made (its --result), beside the output: not in the downloads.
    string ResultPath(string id) => Path.Combine(Folder(id), "conversion-result.json");
    public string Output(string id) => Path.Combine(Folder(id), "out");
    /// <summary>The download for a system (windows, linux); a conversion made before there were two has one for both.</summary>
    public string? Zip(string id, string kind) =>
        Get(id) is not { } entry ? null
        : entry.Zips?.TryGetValue(kind, out var zip) == true ? Path.Combine(Folder(id), zip.Name)
        : entry.ZipName is { } name ? Path.Combine(Folder(id), name) : null;

    /// <summary>The systems a download is made for.</summary>
    public static readonly string[] ZipKinds = ["windows", "linux"];
    public string Report(string id) => Path.Combine(Output(id), "CONVERSION-REPORT.md");

    /// <summary>The site in the output, as the converter told it (its --result).</summary>
    public string? Site(string id) =>
        Get(id) is { Site: { } site } ? Path.GetFullPath(Path.Combine(Output(id), site)) : SiteOfDockerfile(id);

    /// <summary>The site's assembly (it runs as "dotnet bin/&lt;name&gt;.dll"), as the converter told it (its --result).</summary>
    public string? SiteAssembly(string id) =>
        Get(id) is { SiteAssembly: { } assembly } ? assembly : SiteAssemblyOfStartScript(id);

    // A conversion made before the converter told its site (--result): the one the Dockerfile copies to /app
    // ("COPY --chown=app:app <site> /app"), and the assembly deploy/start.sh runs ("exec dotnet "bin/<name>.dll"").
    string? SiteOfDockerfile(string id)
    {
        var dockerfile = Path.Combine(Output(id), "Dockerfile");
        if (!File.Exists(dockerfile)) return null;
        // Either form: COPY --chown=app:app site /app, or COPY --chown=app:app ["DNN Platform/Website", "/app"] (a space).
        var match = Regex.Match(File.ReadAllText(dockerfile), @"^COPY --chown=\S+ (?:(?<site>\S+) /app|\[""(?<site>(?:[^""\\]|\\.)*)"", ""/app""\])\s*$", RegexOptions.Multiline);
        return match.Success
            ? Path.GetFullPath(Path.Combine(Output(id), Regex.Unescape(match.Groups["site"].Value).Replace('/', Path.DirectorySeparatorChar)))
            : null;
    }

    string? SiteAssemblyOfStartScript(string id)
    {
        var start = Path.Combine(Output(id), "deploy", "start.sh");
        var dll = File.Exists(start) ? Regex.Match(File.ReadAllText(start), @"exec dotnet ""bin/(.+?)\.dll""") : null;
        return dll is { Success: true } ? dll.Groups[1].Value : null;
    }

    public ConversionEntry? Get(string id)
    {
        if (entries.TryGetValue(id, out var entry)) return entry;
        if (!File.Exists(EntryFile(id))) return null;
        entry = JsonSerializer.Deserialize<ConversionEntry>(File.ReadAllText(EntryFile(id)), json);
        // One that was running when Studio stopped did not finish.
        if (entry is { State: "queued" or "running" }) entry = entry with { State = "failed", Error = "Studio stopped during the conversion" };
        return entry == null ? null : entries[id] = entry;
    }

    public IReadOnlyList<string> Log(string id) =>
        logs.TryGetValue(id, out var log) ? log.ToList() : File.Exists(Path.Combine(Folder(id), "log.txt")) ? File.ReadAllLines(Path.Combine(Folder(id), "log.txt")) : [];

    /// <summary>The choices were saved after the conversion started: its output is not of them.</summary>
    public bool Stale(string id) =>
        Get(id) is { } entry && File.Exists(store.ChoicesFile(id)) && File.GetLastWriteTimeUtc(store.ChoicesFile(id)) > entry.Started.UtcDateTime;

    /// <summary>
    /// Converts from the original application built afresh (--build-original, in a copy of the repository: not ①'s site,
    /// which its test run changes), as ① built it: its setup steps (--original-step), its MSBuild (the build that succeeded
    /// last, AnalysisStore.LastOriginalBuild).
    /// </summary>
    public ConversionEntry Start(string id)
    {
        if (store.Get(id) is not { State: "done" } analysis) throw new InvalidOperationException("the analysis is not done");
        const string busy = "a conversion is running";
        if (jobs.IsRunning(id)) throw new InvalidOperationException(busy);
        // The steps after ① need its build to have succeeded; their original build runs that build's MSBuild.
        if (store.LastOriginalBuild(id) == null)
            throw new InvalidOperationException(Lang.T("先にステップ 1 で元のアプリをビルドしてください(ビルドが通ると、ステップ 2 以降に進めます)", "Build the original application in step 1 first (the steps after it need its build to succeed)"));
        var steps = store.OriginalSteps(id).ToList();
        var entry = new ConversionEntry { State = "queued", Started = DateTimeOffset.UtcNow, BuildOriginal = true, OriginalSteps = steps.Count > 0 ? steps : null };
        Directory.CreateDirectory(Folder(id));
        Save(id, entry);
        var log = logs[id] = new StudioLog();
        jobs.Start(id, async cancel =>
        {
            var gate = false;
            try
            {
                await store.Heavy.WaitAsync(cancel);
                gate = true;
                Save(id, entry = entry with { State = "running" });
                foreach (var old in Directory.GetFiles(Folder(id), "*.zip")) File.Delete(old);
                var exit = await RunConverter(analysis, id, steps, log, cancel);
                // What it made, as it tells it (--result): none when it stopped before its report.
                var result = FrameworkOnCore.Converter.ResultFile.Read<FrameworkOnCore.Converter.ConversionResult>(ResultPath(id));
                var sections = result?.Sections.Select(s => new ReportSection(s.Title, s.Count)).ToList();
                if (exit != 0)
                {
                    Save(id, entry with { State = "failed", Finished = DateTimeOffset.UtcNow, Sections = sections, Error = result != null
                        ? Lang.T("変換はできましたが、ビルドでエラーになりました。変換レポートの「未解決」を確認してください", "Converted, but the build failed. Look at \"Unresolved\" in the conversion report")
                        : Lang.T($"変換が途中で止まりました(終了コード {exit}。詳しくは記録にあります)", $"The conversion stopped (exit code {exit}; the log has the details)") });
                    return;
                }
                var zips = new Dictionary<string, ZipEntry>();
                foreach (var kind in ZipKinds)
                {
                    log.Enqueue($"zipping the output for {kind} (without obj)");
                    var name = $"{ZipFolder(analysis.Name)}-dotnet10-{kind}.zip";
                    var size = ZipOutput(Output(id), Path.Combine(Folder(id), name), analysis.Name, kind, cancel);
                    log.Enqueue($"  -> {name} ({size / 1024 / 1024} MB)");
                    zips[kind] = new ZipEntry(name, size);
                }
                Save(id, entry with
                {
                    State = "done", Finished = DateTimeOffset.UtcNow, Sections = sections, Zips = zips,
                    Site = result?.Site is { } site ? Path.GetRelativePath(Output(id), site) : null, SiteAssembly = result?.SiteAssembly,
                });
            }
            catch (OperationCanceledException)
            {
                foreach (var partial in Directory.Exists(Folder(id)) ? Directory.GetFiles(Folder(id), "*.zip") : []) File.Delete(partial);
                log.Enqueue("cancelled");
                Save(id, entry with { State = "cancelled", Finished = DateTimeOffset.UtcNow });
            }
            catch (Exception e)
            {
                log.Enqueue(e.ToString());
                Save(id, entry with { State = "failed", Finished = DateTimeOffset.UtcNow, Error = e.Message });
            }
            finally
            {
                if (Directory.Exists(Folder(id))) File.WriteAllLines(Path.Combine(Folder(id), "log.txt"), log);
                if (gate) store.Heavy.Release();
            }
        }, busy);
        return entry;
    }

    /// <summary>Stops the conversion running or waiting (its process and the builds it started).</summary>
    public bool Cancel(string id) => jobs.Cancel(id);

    /// <summary>Stops the conversion and waits for it to end (the analysis is deleted: its folder goes).</summary>
    public void Forget(string id)
    {
        jobs.CancelAndWait(id);
        entries.TryRemove(id, out _);
        logs.TryRemove(id, out _);
    }

    /// <summary>The setup steps as the converter takes them (--original-step, each).</summary>
    public static IEnumerable<string> StepArguments(IEnumerable<string> steps) => steps.SelectMany(step => new[] { "--original-step", step });

    /// <summary>
    /// The setup steps as given (blank lines dropped): "project;target" (the target Build when none), the project a file
    /// in the repository. Not so: ArgumentException, its message for the page.
    /// </summary>
    public static List<string> Steps(string root, IReadOnlyList<string>? given)
    {
        var steps = new List<string>();
        foreach (var line in given ?? [])
        {
            var step = line.Trim();
            if (step.Length == 0) continue;
            var parts = step.Split(';', 2);
            var project = parts[0].Trim();
            var target = parts.Length > 1 ? parts[1].Trim() : "";
            if (project.Length == 0 || parts.Length > 1 && target.Length == 0)
                throw new ArgumentException(Lang.T($"追加の手順「{step}」: 「プロジェクト;ターゲット」の形で書いてください", $"Setup step \"{step}\": write it as project;target"));
            // Either separator, as the repository's own build files write it (build\n2.proj), on any system.
            var full = Path.GetFullPath(Path.Combine(root, project.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                throw new ArgumentException(Lang.T($"追加の手順「{step}」: {project} がリポジトリ({root})にありません", $"Setup step \"{step}\": {project} is not in the repository ({root})"));
            steps.Add(target.Length > 0 ? $"{project};{target}" : project);
        }
        return steps;
    }

    /// <summary>The converter's --msbuild for the MSBuild chosen (none chosen: none given; the converter takes the only kind installed).</summary>
    public static IEnumerable<string> MSBuildArguments(string? msbuild) => msbuild != null ? ["--msbuild", msbuild] : [];

    async Task<int> RunConverter(AnalysisEntry analysis, string id, IReadOnlyList<string> steps, StudioLog log, CancellationToken cancel)
    {
        var converter = Path.Combine(AppContext.BaseDirectory, "FrameworkOnCore.Converter.dll");
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = Folder(id) };
        foreach (var argument in new[]
                 {
                     converter, analysis.Project, "--root", analysis.Root, "--configuration", analysis.Configuration,
                     "--choices", store.ChoicesFile(id), "--runtime", runtime, "--out", Output(id), "--build-original",
                     "--result", ResultPath(id),
                 })
            start.ArgumentList.Add(argument);
        foreach (var argument in MSBuildArguments(store.LastOriginalBuild(id)?.MSBuild)) start.ArgumentList.Add(argument);
        foreach (var argument in StepArguments(steps)) start.ArgumentList.Add(argument);
        log.Enqueue(ChildProcess.Describe(start));

        // The builds write to their logs, not to the converter's output (the original's: its tools'; the conversion's:
        // MSBuild's, each project as it is built): their lines while they run.
        var buildLogs = new[] { ".original.build.log", ".build.log" }.Select(e => Output(id) + e).ToList();
        foreach (var file in buildLogs) File.Delete(file);
        using var following = new CancellationTokenSource();
        var tails = buildLogs.Select(file => LogTail.Follow(file, line => log.Enqueue("  " + line), following.Token)).ToList();
        // The converter and the builds it starts end with Studio, and with the conversion when it is cancelled.
        try { return await ChildProcess.RunAsync(start, log.Enqueue, cancel); }
        finally
        {
            following.Cancel();
            await Task.WhenAll(tails);
        }
    }


    /// <summary>
    /// The ZIP's folder for an analysis' name (free text): its letters, digits, '.', '-' and '_', without dots at its ends
    /// ("..": the entries were "../Dockerfile", out of the folder a tool extracts to), "app" when nothing is left.
    /// </summary>
    internal static string ZipFolder(string name)
    {
        var folder = Regex.Replace(name, @"[^\w.-]+", "-").Trim('.', '-');
        return folder.Length == 0 ? "app" : folder;
    }

    // The output under a folder of the application's name, without the build's intermediate files (obj) and Visual
    // Studio's (.vs): what is built (bin) stays, the site runs from it. For one system (kind): the packages' runtime-specific
    // assets (bin/runtimes/<rid>: SkiaSharp's native library for 20 of them, with Windows' symbols, most of the output) only
    // its own, without native symbols; Windows' without the Linux deployment (Dockerfile, deploy).
    static long ZipOutput(string output, string zip, string name, string kind, CancellationToken cancel)
    {
        var top = ZipFolder(name);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
            {
                cancel.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(output, file);
                var parts = relative.Split(Path.DirectorySeparatorChar);
                if (parts[..^1].Any(p => p.Equals("obj", StringComparison.OrdinalIgnoreCase) || p.Equals(".vs", StringComparison.OrdinalIgnoreCase))) continue;
                if (!ForSystem(parts, kind)) continue;
                archive.CreateEntryFromFile(file, top + "/" + string.Join('/', parts), CompressionLevel.Fastest);
            }
        }
        return new FileInfo(zip).Length;
    }

    /// <summary>Whether a file of the output (its path's parts) goes in the download for a system (windows, linux).</summary>
    public static bool ForSystem(string[] parts, string kind)
    {
        if (kind == "windows" && (parts[0] is "Dockerfile" or ".dockerignore" or "deploy")) return false;
        // bin/runtimes/<rid>/...: the system's own (Linux's as the container takes them: glibc, x64 and arm64), no symbols.
        for (var i = 0; i + 2 < parts.Length; i++)
        {
            if (!parts[i].Equals("bin", StringComparison.OrdinalIgnoreCase) || !parts[i + 1].Equals("runtimes", StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 3 == parts.Length) return true;  // a file in runtimes itself
            var rid = parts[i + 2].ToLowerInvariant();
            if (parts[^1].EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) return false;
            return kind == "windows" ? rid == "win" || rid.StartsWith("win-", StringComparison.Ordinal)
                : rid is "linux" or "unix" or "linux-x64" or "linux-arm64";
        }
        return true;
    }

    void Save(string id, ConversionEntry entry)
    {
        if (store.Get(id) == null) return;  // the analysis was deleted
        entries[id] = entry;
        File.WriteAllText(EntryFile(id), JsonSerializer.Serialize(entry, json));
    }
}
