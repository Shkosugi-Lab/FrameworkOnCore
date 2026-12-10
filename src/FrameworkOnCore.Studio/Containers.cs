using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using FrameworkOnCore.Analysis;

namespace FrameworkOnCore.Studio;

/// <summary>The converted application running on Linux, in a container of Docker: how far it is, and where it listens.</summary>
public sealed record ContainerEntry
{
    /// <summary>building (the image), starting (until the site answers), running, stopped, failed.</summary>
    public required string State { get; init; }
    public required DateTimeOffset Started { get; init; }
    public required string Image { get; init; }
    public required string Name { get; init; }
    public int? Port { get; init; }
    public string? Url { get; init; }
    /// <summary>The first answer of the site (its status code): a 500 is a site that runs and fails.</summary>
    public int? FirstStatus { get; init; }
    public string? Error { get; init; }
}

/// <summary>The environment the container gets (NAME=value lines: SQLCONNSTR_&lt;name&gt;, APPSETTING_&lt;key&gt;).</summary>
public sealed record ContainerRequest(string? Environment);

/// <summary>
/// Runs a converted application on Linux, in Docker, from its conversion's output: the Dockerfile the converter wrote
/// (docker build), then a container of it (docker run) on a port of localhost, until the site answers. One container of
/// Studio at a time (memory: a new one stops the one before). Settings come as environment variables, as the deployment
/// takes them (deploy/README.md): an env file for docker run, removed once it has started.
/// The containers end with Studio: StopAll when it stops, and when it was killed (its stopping not run), the ones it left
/// are removed at its next start (RemoveLeftovers). They are known by their labels: foc.studio (the analysis' id) and
/// foc.studio.data (this Studio's data folder's, Instance): another Studio's (another data folder) is not touched then.
/// </summary>
public sealed class Containers(AnalysisStore store, Conversions conversions)
{
    const string Label = "foc.studio";
    const string DataLabel = "foc.studio.data";
    static readonly JsonSerializerOptions json = new(AnalysisResult.Json);
    readonly ConcurrentDictionary<string, ContainerEntry> entries = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, StudioLog> logs = new(StringComparer.Ordinal);
    readonly BackgroundJobs jobs = new();
    readonly string instance = Instance(store.Data);
    Task leftovers = Task.CompletedTask;

    /// <summary>The label value of a data folder's Studio: its full path's hash (a path has characters docker's filters do not take).</summary>
    public static string Instance(string data)
    {
        var path = Path.GetFullPath(data).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)))[..16];
    }

    /// <summary>
    /// The containers of `docker ps -a --format "{{.ID}}\t{{.Label "foc.studio"}}\t{{.Label "foc.studio.data"}}"` (those
    /// with the label foc.studio) that are this Studio's: their id and analysis' id. Of the instance only: one without
    /// foc.studio.data (a Studio before the label) may be another Studio's that runs (the one-at-a-time rule of Start
    /// still removes it).
    /// </summary>
    public static IReadOnlyList<(string Container, string Analysis)> Ours(string psOutput, string instance) =>
        psOutput.Split('\n').Select(l => l.TrimEnd('\r').Split('\t'))
            .Where(f => f.Length >= 3 && f[0].Length > 0 && f[2] == instance)
            .Select(f => (f[0], f[1])).ToList();

    /// <summary>
    /// Studio starts: the containers a Studio of the same data folder left (killed: its stopping was not run) are removed,
    /// in the background (Docker may answer slowly, or not at all); a container started meanwhile waits for it.
    /// </summary>
    public void RemoveLeftovers() => leftovers = Task.Run(RemoveOurs);

    /// <summary>Studio stops: what builds or starts is cancelled, and its containers are removed.</summary>
    public void StopAll()
    {
        foreach (var id in entries.Keys.ToList()) jobs.Cancel(id);
        jobs.WaitAll();
        RemoveOurs();
    }

    // This Studio's containers removed, and the analyses' entries that said they run: stopped.
    void RemoveOurs()
    {
        var listed = Docker("ps", "-a", "--filter", $"label={Label}", "--format", $"{{{{.ID}}}}\t{{{{.Label \"{Label}\"}}}}\t{{{{.Label \"{DataLabel}\"}}}}");
        if (listed.Exit != 0) return;
        var ours = Ours(listed.Output, instance);
        if (ours.Count == 0) return;
        Docker(["rm", "-f", .. ours.Select(o => o.Container)]);
        foreach (var id in ours.Select(o => o.Analysis).Distinct())
        {
            if (store.Get(id) == null) continue;
            var entry = entries.TryGetValue(id, out var known) ? known
                : File.Exists(EntryFile(id)) ? JsonSerializer.Deserialize<ContainerEntry>(File.ReadAllText(EntryFile(id)), json) : null;
            if (entry is { State: "running" or "starting" or "building" })
                Save(id, entry with { State = "stopped", Error = null });
        }
    }

    string Folder(string id) => Path.Combine(store.Folder(id), "container");
    string EntryFile(string id) => Path.Combine(Folder(id), "container.json");
    string EnvironmentFile(string id) => Path.Combine(Folder(id), "environment.txt");

    public ContainerEntry? Get(string id)
    {
        if (!entries.TryGetValue(id, out var entry))
        {
            if (!File.Exists(EntryFile(id))) return null;
            entry = JsonSerializer.Deserialize<ContainerEntry>(File.ReadAllText(EntryFile(id)), json);
            if (entry == null) return null;
            entries[id] = entry;
            // One that was being built or started when Studio stopped did not finish (it stayed "building" for good):
            // failed, as an analysis or a conversion then is; its container, if there is one, removed.
            if (entry.State is "building" or "starting" && !jobs.IsRunning(id))
            {
                Docker($"rm -f {entry.Name}");
                Save(id, entry = entry with { State = "failed", Error = Lang.T("Studio が止まったため、起動は終わりませんでした", "Studio stopped while it started") });
            }
        }
        // Running as far as Studio knows: the container may have stopped (or Docker, or the machine) since.
        if (entry.State == "running" && !jobs.IsRunning(id) && Docker($"inspect -f {{{{.State.Running}}}} {entry.Name}").Output.Trim() != "true")
            Save(id, entry = entry with { State = "stopped", Error = Lang.T("Linux の環境(コンテナ)が止まっています", "The container has stopped") });
        return entry;
    }

    public IReadOnlyList<string> Log(string id) => logs.TryGetValue(id, out var log) ? log.ToList() : [];

    /// <summary>The environment given last, or else the connection strings of the site's web.config, to fill in.</summary>
    public string Environment(string id) =>
        File.Exists(EnvironmentFile(id)) ? File.ReadAllText(EnvironmentFile(id)) : RunEnvironment.Template(conversions.Site(id));

    /// <summary>
    /// Docker's state: its engine answers; else why not (docker's message, or that the command is not there) and whether
    /// Docker Desktop is there to start.
    /// </summary>
    public static object Status()
    {
        var version = Docker("version --format {{.Server.Version}}");
        var reason = version.Exit == 0 ? null : version.Output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return new { available = version.Exit == 0, version = version.Exit == 0 ? version.Output.Trim() : null, reason, desktop = DockerDesktop() != null };
    }

    // Docker Desktop, installed for all users (Program Files) or for this one (its per-user installation).
    static string? DockerDesktop()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return new[]
            {
                Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "Docker Desktop.exe"),
                Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "Programs", "Docker", "Docker", "Docker Desktop.exe"),
            }
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// The docker command: from this process's PATH, or else from the PATH Windows has now (Docker installed after Studio,
    /// or the terminal that started it, was started: the process's PATH is the one it was given), or beside Docker Desktop.
    /// </summary>
    static string DockerCommand() =>
        FindCommand("docker", DockerDesktop() is { } desktop ? [Path.Combine(Path.GetDirectoryName(desktop)!, "resources", "bin")] : []);

    /// <summary>
    /// A command (docker, aws) as Windows finds it now: the PATH of this process, the user's, the machine's (one installed
    /// after Studio started), then the folders given; else its name, to the system's search (and its not-found error).
    /// </summary>
    internal static string FindCommand(string name, IEnumerable<string> beside)
    {
        if (!OperatingSystem.IsWindows()) return name;
        var directories = new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
            .SelectMany(target => (System.Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(Path.PathSeparator))
            .Select(directory => System.Environment.ExpandEnvironmentVariables(directory.Trim()))
            .Where(directory => directory.Length > 0)
            .Concat(beside);
        foreach (var directory in directories)
        {
            var candidate = Path.Combine(directory, name + ".exe");
            if (File.Exists(candidate)) return candidate;
        }
        return name;
    }

    /// <summary>The image Studio builds of an analysis' conversion (its container's, and the one published to ECR).</summary>
    public static string ImageOf(string name, string id)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        return $"foc-studio/{(slug.Length > 0 ? slug : "app")}:{id[^8..]}";
    }

    // docker, with its folder first on the PATH it is given: the helpers beside it (docker-credential-desktop) are found too.
    internal static ProcessStartInfo DockerStart()
    {
        var command = DockerCommand();
        var start = new ProcessStartInfo(command);
        if (Path.IsPathRooted(command))
            start.Environment["PATH"] = Path.GetDirectoryName(command) + Path.PathSeparator + System.Environment.GetEnvironmentVariable("PATH");
        return start;
    }

    public static bool StartDockerDesktop()
    {
        if (DockerDesktop() is not { } path) return false;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return true;
    }

    public ContainerEntry Start(string id, string? environment)
    {
        if (store.Get(id) is not { } analysis) throw new InvalidOperationException("no such analysis");
        if (conversions.Get(id) is not { State: "done" }) throw new InvalidOperationException("the conversion is not built");
        const string busy = "the container is being started";
        if (jobs.IsRunning(id)) throw new InvalidOperationException(busy);
        var entry = new ContainerEntry
        {
            State = "building", Started = DateTimeOffset.UtcNow,
            Image = ImageOf(analysis.Name, id), Name = $"foc-studio-{id[^8..]}",
        };
        // Checked before the image is built (minutes): docker run would refuse the variables only after it.
        RunEnvironment.Check(environment ?? (File.Exists(EnvironmentFile(id)) ? File.ReadAllText(EnvironmentFile(id)) : null));
        Directory.CreateDirectory(Folder(id));
        if (environment != null) File.WriteAllText(EnvironmentFile(id), environment);
        Save(id, entry);
        var log = logs[id] = new StudioLog();
        jobs.Start(id, async cancel =>
        {
            var envFile = Path.Combine(Folder(id), "run.env");
            try
            {
                // One container of Studio at a time: the ones before are removed (those a Studio before left, first).
                await leftovers;
                foreach (var other in Docker($"ps -aq --filter label={Label}").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    Docker($"rm -f {other}");
                foreach (var (other, before) in entries.Where(e => e.Key != id && e.Value.State is "running" or "starting"))
                    Save(other, before with { State = "stopped", Error = Lang.T("ほかのアプリを起動したので止めました", "Stopped: another application was started") });

                await store.Heavy.WaitAsync(cancel);
                try
                {
                    log.Enqueue($"> docker build -t {entry.Image} .");
                    var build = await Run(["build", "-t", entry.Image, conversions.Output(id)], log, cancel);
                    if (build != 0) throw new InvalidOperationException(Lang.T($"Linux の環境の準備に失敗しました(docker build、終了コード {build}。詳しくは記録にあります)", $"Preparing the Linux environment failed (docker build, exit code {build}; the log has the details)"));
                }
                finally { store.Heavy.Release(); }

                var port = Runs.FreePort(8080);
                File.WriteAllLines(envFile, Variables(environment ?? (File.Exists(EnvironmentFile(id)) ? File.ReadAllText(EnvironmentFile(id)) : "")));
                Save(id, entry = entry with { State = "starting", Port = port, Url = $"http://localhost:{port}/" });
                log.Enqueue($"> docker run -d --name {entry.Name} -p 127.0.0.1:{port}:8080 --env-file run.env {entry.Image}");
                var run = await Run(["run", "-d", "--name", entry.Name, "--label", $"{Label}={id}", "--label", $"{DataLabel}={instance}", "-p", $"127.0.0.1:{port}:8080", "--env-file", envFile, entry.Image], log, cancel);
                File.Delete(envFile);
                if (run != 0) throw new InvalidOperationException(Lang.T($"Linux の環境を起動できませんでした(docker run、終了コード {run}。詳しくは記録にあります)", $"The Linux environment could not start (docker run, exit code {run}; the log has the details)"));

                // Up when the site answers (any status: a 500 is a site that runs); the first request compiles pages
                // (and may create a database). Waited for by the clock: a request that does not answer counts its time.
                // The container's output (start.sh's, the application's) while it starts: its lines as they come.
                using var following = Follow(entry.Name, log);
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
                var until = DateTime.UtcNow.AddMinutes(10);
                DateTime? restarting = null;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (Docker($"inspect -f {{{{.State.Running}}}} {entry.Name}").Output.Trim() != "true")
                    {
                        following.WaitForExit(5000);  // its last lines: it ends with the container
                        throw new InvalidOperationException(Lang.T("Linux の環境(コンテナ)が起動の途中で止まりました(詳しくは記録にあります)", "The container stopped while it started (the log has the details)"));
                    }
                    try
                    {
                        using var response = await http.GetAsync(entry.Url, cancel);
                        log.Enqueue($"{entry.Url} -> {(int)response.StatusCode}");
                        // The application restarting (start.sh starts it again): asked again, as the native run does.
                        if (Runs.RestartingAnswer(response, ref restarting) is { } again)
                        {
                            await Task.Delay(again, cancel);
                            continue;
                        }
                        Save(id, entry with { State = "running", FirstStatus = (int)response.StatusCode });
                        break;
                    }
                    catch (HttpRequestException) { }
                    catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { }
                    if (DateTime.UtcNow > until) throw new InvalidOperationException(Lang.T("10 分待っても画面が表示されません。データベースの接続先が正しいか確かめてください(詳しくは記録にあります)", "No page after 10 minutes. Check the database's connection settings (the log has the details)"));
                    await Task.Delay(2000, cancel);
                }
            }
            catch (OperationCanceledException)
            {
                Docker($"rm -f {entry.Name}");
                Save(id, entry with { State = "stopped" });
            }
            catch (Exception e)
            {
                log.Enqueue(e.Message);
                // The container is not left running (a site that never answered: 10 minutes; the panel has no Stop for
                // a failed one): removed, as a cancelled one is.
                Docker($"rm -f {entry.Name}");
                Save(id, entry with { State = "failed", Error = e.Message });
            }
            finally
            {
                if (File.Exists(envFile)) File.Delete(envFile);
            }
        }, busy);
        return entry;
    }

    /// <summary>Stops and removes the container (the image stays, for the next start).</summary>
    public bool Stop(string id)
    {
        if (jobs.Cancel(id)) return true;
        if (Get(id) is not { } entry) return false;
        Docker($"rm -f {entry.Name}");
        Save(id, entry with { State = "stopped", Error = null });
        return true;
    }

    /// <summary>The container's output (the site's standard output and error).</summary>
    public string ContainerLog(string id) => Get(id) is { } entry ? Docker($"logs --tail 300 {entry.Name}").Output : "";

    /// <summary>The analysis is deleted: its container and its image go.</summary>
    public void Forget(string id)
    {
        jobs.Cancel(id);
        if (Get(id) is { } entry)
        {
            Docker($"rm -f {entry.Name}");
            Docker($"rmi {entry.Image}");
        }
        entries.TryRemove(id, out _);
        logs.TryRemove(id, out _);
    }

    static IEnumerable<string> Variables(string text) => RunEnvironment.Variables(text).Select(v => $"{v.Name}={v.Value}");

    async Task<int> Run(IEnumerable<string> arguments, StudioLog log, CancellationToken cancel)
    {
        var start = DockerStart();
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return await ChildProcess.RunAsync(start, log.Enqueue, cancel);
    }

    // "docker logs -f": the container's output to the log, until it is disposed of (killed) or the container ends.
    static FollowingLog Follow(string name, StudioLog log)
    {
        var start = DockerStart();
        foreach (var argument in new[] { "logs", "-f", name }) start.ArgumentList.Add(argument);
        var process = ChildProcess.Start(start, line => log.Enqueue("  " + line), out var reading);
        return new FollowingLog(process, reading);
    }

    sealed class FollowingLog(Process process, Task reading) : IDisposable
    {
        public void WaitForExit(int milliseconds) => reading.Wait(milliseconds);

        public void Dispose()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            process.Dispose();
        }
    }


    static (int Exit, string Output) Docker(string arguments) => Docker(start => start.Arguments = arguments);

    // Arguments one by one (quoted as each needs).
    static (int Exit, string Output) Docker(params string[] arguments) => Docker(start =>
    {
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
    });

    static (int Exit, string Output) Docker(Action<ProcessStartInfo> arguments)
    {
        try
        {
            var start = DockerStart();
            arguments(start);
            var (exit, output, error) = ChildProcess.Capture(start);
            return (exit, output + error);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, Lang.T("Docker が見つかりません(Docker Desktop のインストールが必要です)", "Docker was not found (install Docker Desktop)")); }
    }

    void Save(string id, ContainerEntry entry)
    {
        if (store.Get(id) == null) return;
        entries[id] = entry;
        Directory.CreateDirectory(Folder(id));
        File.WriteAllText(EntryFile(id), JsonSerializer.Serialize(entry, json));
    }
}
