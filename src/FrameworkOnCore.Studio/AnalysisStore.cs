using System.Collections.Concurrent;
using System.Text.Json;
using FrameworkOnCore.Analysis;
using FrameworkOnCore.Converter;

namespace FrameworkOnCore.Studio;

/// <summary>An analysis Studio keeps: what was analyzed, and how far it is.</summary>
public sealed record AnalysisEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>The project analyzed and its repository (local paths: Studio runs on the machine that has them).</summary>
    public required string Project { get; init; }
    public required string Root { get; init; }
    public required string Configuration { get; init; }
    public required DateTimeOffset Created { get; init; }
    /// <summary>queued, running, done, failed.</summary>
    public required string State { get; init; }
    public string? Error { get; init; }
    public AnalysisSummary? Summary { get; init; }
}

/// <summary>The numbers of an analysis for the list.</summary>
public sealed record AnalysisSummary(int Apis, int Uses, int ToDecide, int Unresolved, int FrameworkUses);

/// <summary>A new analysis, as the UI asks for it.</summary>
public sealed record AnalysisRequest(string Project, string? Root, string? Configuration, string? Name);

/// <summary>
/// The analyses, each in a folder of the data folder (entry.json, api-analysis.json, foc-choices.json, log.txt). They run
/// one at a time (an analysis compiles the whole application: memory), in the background; the UI polls.
/// </summary>
public sealed class AnalysisStore
{
    static readonly JsonSerializerOptions json = new(AnalysisResult.Json);
    readonly string data;
    readonly string runtime;
    readonly SemaphoreSlim one = new(1, 1);
    readonly ConcurrentDictionary<string, AnalysisEntry> entries = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, StudioLog> logs = new(StringComparer.Ordinal);
    // The analyses waiting or running; one deleted meanwhile is cancelled: its job ends without keeping anything.
    readonly BackgroundJobs jobs = new();

    public Catalog Catalog { get; } = Catalog.Default();
    /// <summary>The catalog with its texts in English, for a page in English.</summary>
    public Catalog EnglishCatalog => english ??= Catalog.InEnglish();
    Catalog? english;

    /// <summary>One heavy job at a time, analyses and conversions alike (each compiles the whole application: memory).</summary>
    public SemaphoreSlim Heavy => one;

    /// <summary>Called before an analysis is deleted (its conversion stops).</summary>
    public Action<string>? Deleting { get; set; }

    public AnalysisStore(string data, string runtime)
    {
        (this.data, this.runtime) = (data, runtime);
        Directory.CreateDirectory(data);
        // Each analysis' own entry.json, in its folder: not every file of the name below (an original build's copy of the
        // repository, a conversion's output: an application's entry.json was read as an analysis' and Studio did not
        // start). One that is not an analysis' entry (a broken file) is left out.
        foreach (var file in Directory.EnumerateDirectories(data).Select(d => Path.Combine(d, "entry.json")).Where(File.Exists))
        {
            AnalysisEntry? entry;
            try { entry = JsonSerializer.Deserialize<AnalysisEntry>(File.ReadAllText(file), json); }
            catch (JsonException) { continue; }
            if (entry == null) continue;
            // One that was running when Studio stopped did not finish.
            if (entry.State is "queued" or "running") entry = entry with { State = "failed", Error = "Studio stopped during the analysis" };
            entries[entry.Id] = entry;
        }
    }

    public IEnumerable<AnalysisEntry> List() => entries.Values.OrderByDescending(e => e.Created);

    public AnalysisEntry? Get(string id) => entries.GetValueOrDefault(id);

    /// <summary>The folder of the analyses (--data).</summary>
    public string Data => data;

    public string Folder(string id) => Path.Combine(data, id);
    public string ResultFile(string id) => Path.Combine(Folder(id), "api-analysis.json");
    public string ChoicesFile(string id) => Path.Combine(Folder(id), "foc-choices.json");
    string OriginalStepsFile(string id) => Path.Combine(Folder(id), "original-steps.txt");

    /// <summary>
    /// The repository's setup steps after the original build ("project;target", the converter's --original-step) given
    /// last, for the conversion and the original application's test run alike.
    /// </summary>
    public IReadOnlyList<string> OriginalSteps(string id) =>
        File.Exists(OriginalStepsFile(id)) ? File.ReadAllLines(OriginalStepsFile(id)).Where(l => l.Length > 0).ToList() : [];

    public void SaveOriginalSteps(string id, IReadOnlyList<string> steps)
    {
        Directory.CreateDirectory(Folder(id));
        File.WriteAllLines(OriginalStepsFile(id), steps);
    }

    string MSBuildFile(string id) => Path.Combine(Folder(id), "msbuild.txt");
    string OriginalBuildFile(string id) => Path.Combine(Folder(id), "original-build.json");

    /// <summary>
    /// The original build that succeeded last (①): when, and the MSBuild it ran (an installation's folder; null: none
    /// chosen, one kind installed). The steps after ① need one; the conversion's original build runs that MSBuild.
    /// </summary>
    public sealed record OriginalBuildRecord(DateTimeOffset Built, string? MSBuild);

    public OriginalBuildRecord? LastOriginalBuild(string id) =>
        File.Exists(OriginalBuildFile(id)) ? JsonSerializer.Deserialize<OriginalBuildRecord>(File.ReadAllText(OriginalBuildFile(id)), JsonSerializerOptions.Web) : null;

    public void SaveOriginalBuild(string id, OriginalBuildRecord build)
    {
        Directory.CreateDirectory(Folder(id));
        File.WriteAllText(OriginalBuildFile(id), JsonSerializer.Serialize(build, JsonSerializerOptions.Web));
    }

    /// <summary>
    /// The MSBuild chosen in ① for its next build (the converter's --msbuild: an installation's folder; null: none chosen).
    /// The steps after ① take the one of the build that succeeded last (LastOriginalBuild), not this.
    /// </summary>
    public string? MSBuild(string id) =>
        File.Exists(MSBuildFile(id)) && File.ReadAllText(MSBuildFile(id)).Trim() is { Length: > 0 } chosen ? chosen : null;

    public void SaveMSBuild(string id, string? msbuild)
    {
        Directory.CreateDirectory(Folder(id));
        if (string.IsNullOrWhiteSpace(msbuild)) File.Delete(MSBuildFile(id));
        else File.WriteAllText(MSBuildFile(id), msbuild.Trim());
    }

    public IReadOnlyList<string> Log(string id) =>
        logs.TryGetValue(id, out var log) ? log.ToList() : File.Exists(Path.Combine(Folder(id), "log.txt")) ? File.ReadAllLines(Path.Combine(Folder(id), "log.txt")) : [];

    /// <summary>
    /// An analysis' id, its folder's name: the time it was started (UTC) and a random part. The time in the Gregorian
    /// calendar, whatever the culture (ar-SA's is Um Al-Qura's: its ids would not sort with the others).
    /// </summary>
    internal static string NewId(DateTime utc) =>
        (utc.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"))[..24];

    /// <summary>A new analysis, queued: it runs when the one before it is done.</summary>
    public AnalysisEntry Start(AnalysisRequest request)
    {
        var project = Path.GetFullPath(request.Project);
        if (!File.Exists(project)) throw new ArgumentException($"project not found: {project}");
        var root = Path.GetFullPath(string.IsNullOrWhiteSpace(request.Root) ? Paths.FindRoot(project) : request.Root);
        var id = NewId(DateTime.UtcNow);
        var entry = new AnalysisEntry
        {
            Id = id, Name = string.IsNullOrWhiteSpace(request.Name) ? Path.GetFileNameWithoutExtension(project) : request.Name.Trim(),
            Project = project, Root = root, Configuration = string.IsNullOrWhiteSpace(request.Configuration) ? "Release" : request.Configuration.Trim(),
            Created = DateTimeOffset.UtcNow, State = "queued",
        };
        Save(entry);
        var log = logs[id] = new StudioLog();
        jobs.Start(id, async cancel =>
        {
            // Not cancelled while it waits: the finally below releases the gate it holds.
            await one.WaitAsync(CancellationToken.None);
            try
            {
                if (cancel.IsCancellationRequested) return;  // deleted while it waited
                Save(entry = entry with { State = "running" });
                // Deleted while it runs: the analysis stops at its next line of progress (it has no other way to stop).
                var result = AnalyzeCommand.Analyze(entry.Project, entry.Root, entry.Configuration, runtime, line =>
                {
                    cancel.ThrowIfCancellationRequested();
                    log.Enqueue(line);
                });
                if (cancel.IsCancellationRequested) return;
                File.WriteAllText(ResultFile(id), JsonSerializer.Serialize(result, AnalysisResult.Json));
                FrameworkOnCore.Analysis.Choices.Defaults(result, Catalog).Save(ChoicesFile(id));
                Save(entry with { State = "done", Summary = Summarize(result) });
            }
            catch (Exception e) when (!cancel.IsCancellationRequested)
            {
                log.Enqueue(e.ToString());
                Save(entry with { State = "failed", Error = e.Message });
            }
            catch (Exception) { }  // deleted: nothing to keep
            finally
            {
                if (cancel.IsCancellationRequested) RemoveFolder(id);
                else File.WriteAllLines(Path.Combine(Folder(id), "log.txt"), log);
                one.Release();
            }
        }, "the analysis is running");
        return entry;
    }

    /// <summary>
    /// Deletes an analysis and its files. One waiting or running is cancelled: it is gone from the list at once, and its
    /// folder is removed when its task ends.
    /// </summary>
    public bool Delete(string id)
    {
        if (!entries.ContainsKey(id)) return false;
        Deleting?.Invoke(id);
        if (!entries.TryRemove(id, out var entry)) return false;
        logs.TryRemove(id, out _);
        // One waiting or running ends its job and removes the folder then; one done (its job may still be ending) now.
        if (!(entry.State is "queued" or "running" && jobs.Cancel(id))) RemoveFolder(id);
        return true;
    }

    /// <summary>Deletes every analysis in a state (the failed ones): how many.</summary>
    public int DeleteAll(string state) =>
        entries.Values.Where(e => e.State == state).Select(e => e.Id).ToList().Count(Delete);

    void RemoveFolder(string id)
    {
        try { FrameworkOnCore.Analysis.FileTrees.Delete(Folder(id)); }
        catch (IOException) { }  // a file still open: left, not listed (entry.json is read only at start)
    }

    /// <summary>The choices of an analysis: saved, else the defaults of its result.</summary>
    public Choices? LoadChoices(string id)
    {
        if (File.Exists(ChoicesFile(id))) return FrameworkOnCore.Analysis.Choices.Load(ChoicesFile(id));
        return File.Exists(ResultFile(id)) ? FrameworkOnCore.Analysis.Choices.Defaults(Result(id)!, Catalog) : null;
    }

    public AnalysisResult? Result(string id) =>
        File.Exists(ResultFile(id)) ? JsonSerializer.Deserialize<AnalysisResult>(File.ReadAllText(ResultFile(id)), json) : null;

    static AnalysisSummary Summarize(AnalysisResult result) => new(
        result.Apis.Count, result.Apis.Sum(a => a.Count),
        // The components with options to choose (as the page's analysis step), and the DLLs' references when some are retargeted.
        result.Components.Count(c => c.Status < ApiStatus.Available && c.Options.Count(o => !o.Planned) > 1)
            + (result.Apis.Any(a => a.RetargetedTo != null) ? 1 : 0),
        result.Projects.Sum(p => p.Unresolved), result.Projects.Sum(p => p.FrameworkCalls));

    void Save(AnalysisEntry entry)
    {
        if (jobs.IsCancelled(entry.Id)) return;
        entries[entry.Id] = entry;
        Directory.CreateDirectory(Folder(entry.Id));
        File.WriteAllText(Path.Combine(Folder(entry.Id), "entry.json"), JsonSerializer.Serialize(entry, json));
    }
}
