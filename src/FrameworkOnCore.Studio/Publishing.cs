using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FrameworkOnCore.Analysis;

namespace FrameworkOnCore.Studio;

/// <summary>Where the image goes: an AWS region, an ECR repository (created when missing), the image's tag.</summary>
public sealed record PublishRequest(string? Region, string? Repository, string? Tag);

/// <summary>The image published to Amazon ECR: how far it is, and where it went.</summary>
public sealed record PublishEntry
{
    /// <summary>publishing, done, failed, stopped.</summary>
    public required string State { get; init; }
    public required DateTimeOffset Started { get; init; }
    public DateTimeOffset? Ended { get; init; }
    public required string Region { get; init; }
    public required string Repository { get; init; }
    public required string Tag { get; init; }
    /// <summary>What it does now, in plain words (while publishing).</summary>
    public string? Step { get; init; }
    /// <summary>The image in ECR (account.dkr.ecr.region.amazonaws.com/repository:tag), once known.</summary>
    public string? Image { get; init; }
    public string? Error { get; init; }
}

/// <summary>What a command answered: its exit code, its output and errors together; NotFound: the command is not installed.</summary>
public sealed record CommandResult(int Exit, string Output, bool NotFound = false);

/// <summary>
/// Runs the commands publishing takes (docker, aws): an abstraction over the processes, so that the steps and the commands
/// they make are tested without Docker or AWS.
/// </summary>
public interface ICommandRunner
{
    /// <summary>
    /// Runs <paramref name="tool"/> ("docker" or "aws") with the arguments to its end. <paramref name="input"/>: written to
    /// its standard input (then closed). <paramref name="line"/>: each line of its output and errors as they come (null: not
    /// shown anywhere, a password's).
    /// </summary>
    Task<CommandResult> RunAsync(string tool, IReadOnlyList<string> arguments, string? input, Action<string>? line, CancellationToken cancel);
}

/// <summary>The commands as processes of this machine (ChildProcess: they end with Studio).</summary>
public sealed class ProcessCommandRunner : ICommandRunner
{
    public async Task<CommandResult> RunAsync(string tool, IReadOnlyList<string> arguments, string? input, Action<string>? line, CancellationToken cancel)
    {
        var start = tool == "docker" ? Containers.DockerStart() : new ProcessStartInfo(AwsCommand());
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.RedirectStandardInput = input != null;
        var output = new StringBuilder();
        Process process;
        Task reading;
        try
        {
            process = ChildProcess.Start(start, l =>
            {
                lock (output) output.Append(l).Append('\n');
                line?.Invoke(l);
            }, out reading);
        }
        catch (System.ComponentModel.Win32Exception) { return new CommandResult(-1, "", NotFound: true); }
        using (process)
        {
            if (input != null)
            {
                await process.StandardInput.WriteAsync(input);
                process.StandardInput.Close();
            }
            try { await process.WaitForExitAsync(cancel); }
            catch (OperationCanceledException)
            {
                ChildProcess.Kill(process);
                await process.WaitForExitAsync();
                throw;
            }
            finally { await reading; }
            lock (output) return new CommandResult(process.ExitCode, output.ToString());
        }
    }

    // The AWS CLI: on the PATH, or where its Windows installer puts it (version 2).
    static string AwsCommand() => Containers.FindCommand("aws",
        OperatingSystem.IsWindows() ? [Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "Amazon", "AWSCLIV2")] : []);
}

/// <summary>
/// Publishing an image to Amazon ECR, as the AWS CLI and Docker do it: the account of the user's credentials (aws sts
/// get-caller-identity; Studio keeps none: they are the AWS CLI's configuration's), the image built, docker login with
/// ECR's password (aws ecr get-login-password, given on standard input, never shown), the repository created when it is
/// missing, docker tag and docker push. A failure is said in plain words: what to do.
/// </summary>
public static class EcrPublish
{
    /// <summary>The request's values, checked as AWS takes them: ArgumentException with each one that is not.</summary>
    public static (string Region, string Repository, string Tag) Check(PublishRequest request)
    {
        var region = request.Region?.Trim() ?? "";
        var repository = request.Repository?.Trim() ?? "";
        var tag = request.Tag?.Trim() ?? "";
        var errors = new List<string>();
        if (!Regex.IsMatch(region, @"^[a-z]{2}(-[a-z]+)+-\d{1,2}$"))
            errors.Add(Lang.T("リージョンは ap-northeast-1 のような形で書いてください", "Write the region as ap-northeast-1, for example"));
        if (repository.Length is < 2 or > 256 || !Regex.IsMatch(repository, @"^(?:[a-z0-9]+(?:[._-][a-z0-9]+)*/)*[a-z0-9]+(?:[._-][a-z0-9]+)*$"))
            errors.Add(Lang.T("リポジトリ名に使えるのは英小文字・数字と . _ - / です(2 文字以上。記号で始めたり終えたりはできません)", "A repository name is lowercase letters, digits and . _ - / (2 characters or more, not starting or ending with a symbol)"));
        if (!Regex.IsMatch(tag, @"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$"))
            errors.Add(Lang.T("タグに使えるのは英数字と . _ - です(128 文字まで。. や - で始めることはできません)", "A tag is letters, digits and . _ - (up to 128 characters, not starting with . or -)"));
        if (errors.Count > 0) throw new ArgumentException(string.Join(" / ", errors));
        return (region, repository, tag);
    }

    /// <summary>The registry of an account in a region (China's regions have their own domain).</summary>
    public static string Registry(string account, string region) =>
        $"{account}.dkr.ecr.{region}.amazonaws.com{(region.StartsWith("cn-", StringComparison.Ordinal) ? ".cn" : "")}";

    /// <summary>
    /// Publishes <paramref name="image"/> (built first from <paramref name="buildContext"/>'s Dockerfile, when given, one
    /// heavy job at a time with <paramref name="heavy"/>): the image in ECR. Commands and their output go to
    /// <paramref name="log"/>, what it does to <paramref name="step"/>; a failure is InvalidOperationException with what to do.
    /// </summary>
    public static async Task<string> RunAsync(string region, string repository, string tag, string image, string? buildContext, SemaphoreSlim? heavy,
        ICommandRunner runner, Action<string> log, Action<string> step, CancellationToken cancel)
    {
        // The account first (seconds): credentials missing are told before the image is built (minutes).
        step(Lang.T("AWS の認証情報とアカウントを確かめています", "Checking your AWS credentials and account"));
        var identity = await Aws(runner, log, cancel, "sts", "get-caller-identity", "--query", "Account", "--output", "text");
        if (identity.NotFound) throw Fail(Lang.T("AWS CLI が見つかりません。AWS CLI をインストールし、aws configure で認証情報を設定してから、もう一度試してください", "The AWS CLI was not found. Install it, set up your credentials with aws configure, then try again"));
        if (identity.Exit != 0) throw Fail(AwsError(identity, "sts:GetCallerIdentity"));
        var account = identity.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => Regex.IsMatch(l, @"^\d{12}$"));
        if (account == null) throw Fail(Lang.T($"AWS のアカウント ID を読み取れませんでした({Detail(identity)})", $"Could not read the AWS account ID ({Detail(identity)})"));
        var registry = Registry(account, region);
        var remote = $"{registry}/{repository}:{tag}";
        log(Lang.T($"発行先: {remote}", $"Publishing to {remote}"));

        if (buildContext != null)
        {
            step(Lang.T("Dockerfile からイメージを作っています(初回はベースイメージの取得で数分かかります)", "Building the image from the Dockerfile (the first time, pulling the base image takes minutes)"));
            if (heavy != null) await heavy.WaitAsync(cancel);
            try
            {
                var build = await Docker(runner, log, cancel, "build", "-t", image, buildContext);
                if (build.Exit != 0) throw Fail(DockerError(build, Lang.T($"イメージを作れませんでした(docker build、終了コード {build.Exit}。詳しくはログにあります)", $"The image could not be built (docker build, exit code {build.Exit}; the log has the details)")));
            }
            finally { heavy?.Release(); }
        }

        step(Lang.T("Amazon ECR にログインしています", "Logging in to Amazon ECR"));
        log($"> aws ecr get-login-password --region {region} | docker login --username AWS --password-stdin {registry}");
        var password = await runner.RunAsync("aws", ["ecr", "get-login-password", "--region", region], null, null, cancel);
        if (password.Exit != 0) throw Fail(AwsError(password, "ecr:GetAuthorizationToken"));
        var login = await runner.RunAsync("docker", ["login", "--username", "AWS", "--password-stdin", registry], password.Output.Trim(), log, cancel);
        if (login.NotFound) throw Fail(DockerNotFound);
        if (login.Exit != 0) throw Fail(DockerError(login, Lang.T($"Amazon ECR にログインできませんでした(docker login: {Detail(login)})", $"Could not log in to Amazon ECR (docker login: {Detail(login)})")));

        step(Lang.T($"リポジトリ {repository} を確かめています", $"Checking the repository {repository}"));
        var describe = await Aws(runner, log, cancel, "ecr", "describe-repositories", "--region", region, "--repository-names", repository);
        if (describe.Exit != 0)
        {
            if (!describe.Output.Contains("RepositoryNotFoundException", StringComparison.Ordinal)) throw Fail(AwsError(describe, "ecr:DescribeRepositories"));
            step(Lang.T($"リポジトリ {repository} が無いので作っています", $"Creating the repository {repository} (it does not exist yet)"));
            var create = await Aws(runner, log, cancel, "ecr", "create-repository", "--region", region, "--repository-name", repository);
            if (create.Exit != 0) throw Fail(AwsError(create, "ecr:CreateRepository"));
        }

        step(Lang.T("イメージを送っています(大きいイメージは数分かかります)", "Pushing the image (a large one takes minutes)"));
        var tagged = await Docker(runner, log, cancel, "tag", image, remote);
        if (tagged.Exit != 0) throw Fail(DockerError(tagged, Lang.T($"イメージ {image} がありません。もう一度発行してください(docker tag: {Detail(tagged)})", $"The image {image} is not there. Publish again (docker tag: {Detail(tagged)})")));
        var push = await Docker(runner, log, cancel, "push", remote);
        if (push.Exit != 0) throw Fail(DockerError(push, Lang.T($"イメージを送れませんでした(docker push、終了コード {push.Exit}。詳しくはログにあります)", $"The image could not be pushed (docker push, exit code {push.Exit}; the log has the details)")));
        return remote;
    }

    static string DockerNotFound => Lang.T("Docker が見つかりません(Docker Desktop のインストールが必要です)", "Docker was not found (install Docker Desktop)");

    static InvalidOperationException Fail(string message) => new(message);

    static async Task<CommandResult> Aws(ICommandRunner runner, Action<string> log, CancellationToken cancel, params string[] arguments)
    {
        log("> aws " + string.Join(' ', arguments));
        return await runner.RunAsync("aws", arguments, null, log, cancel);
    }

    static async Task<CommandResult> Docker(ICommandRunner runner, Action<string> log, CancellationToken cancel, params string[] arguments)
    {
        log("> docker " + string.Join(' ', arguments));
        var result = await runner.RunAsync("docker", arguments, null, log, cancel);
        if (result.NotFound) throw Fail(DockerNotFound);
        return result;
    }

    // The line that says why (AWS CLI's "An error occurred (...)", docker's "error ..."), else the last one; not too long.
    static string Detail(CommandResult result)
    {
        var lines = result.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var line = lines.LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)) ?? lines.LastOrDefault() ?? Lang.T($"終了コード {result.Exit}", $"exit code {result.Exit}");
        return line.Length > 300 ? line[..300] + "…" : line;
    }

    /// <summary>An AWS CLI failure in plain words: what to do about it.</summary>
    internal static string AwsError(CommandResult result, string action)
    {
        if (result.NotFound) return Lang.T("AWS CLI が見つかりません。AWS CLI をインストールし、aws configure で認証情報を設定してから、もう一度試してください", "The AWS CLI was not found. Install it, set up your credentials with aws configure, then try again");
        var output = result.Output;
        bool Has(string text) => output.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (Has("Unable to locate credentials") || Has("NoCredentialProviders") || (Has("could not be found") && Has("profile")))
            return Lang.T("AWS の認証情報が設定されていません。aws configure(または aws sso login)で設定してから、もう一度試してください", "No AWS credentials are set up. Set them with aws configure (or aws sso login), then try again");
        if (Has("ExpiredToken") || Has("Token has expired") || Has("token is expired") || Has("session has expired"))
            return Lang.T("AWS の認証情報の期限が切れています。aws sso login などでログインし直してから、もう一度試してください", "Your AWS credentials have expired. Log in again (aws sso login, for example), then try again");
        if (Has("InvalidClientTokenId") || Has("SignatureDoesNotMatch") || Has("UnrecognizedClientException"))
            return Lang.T("AWS の認証情報が正しくありません。aws configure のアクセスキーを確かめてください", "The AWS credentials are not valid. Check the access key of aws configure");
        if (Has("AccessDenied") || Has("not authorized"))
            return Lang.T($"この AWS のユーザーには {action} の権限がありません。管理者に権限を付けてもらってください({Detail(result)})", $"Your AWS user is not allowed {action}. Ask your administrator for the permission ({Detail(result)})");
        if (Has("Could not connect to the endpoint URL") || Has("Invalid endpoint"))
            return Lang.T($"AWS に接続できません。リージョンとネットワーク(プロキシ)を確かめてください({Detail(result)})", $"Cannot reach AWS. Check the region and the network (proxy) ({Detail(result)})");
        return Lang.T($"AWS の操作に失敗しました({action}: {Detail(result)})", $"The AWS operation failed ({action}: {Detail(result)})");
    }

    // docker's failure: its engine not running is said as such, else the message given.
    static string DockerError(CommandResult result, string otherwise) =>
        result.Output.Contains("Cannot connect to the Docker daemon", StringComparison.OrdinalIgnoreCase) || result.Output.Contains("error during connect", StringComparison.OrdinalIgnoreCase)
            ? Lang.T("Docker のエンジンに接続できません。Docker Desktop を起動してから、もう一度試してください", "Cannot reach Docker's engine. Start Docker Desktop, then try again")
            : otherwise;
}

/// <summary>
/// The publishing of an analysis' converted application to Amazon ECR, in the background: its state and its log, the
/// values last given (to fill in again).
/// </summary>
public sealed class Publisher(AnalysisStore store, Conversions conversions, ICommandRunner runner)
{
    static readonly JsonSerializerOptions json = new(AnalysisResult.Json);
    readonly ConcurrentDictionary<string, PublishEntry> entries = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, StudioLog> logs = new(StringComparer.Ordinal);
    readonly BackgroundJobs jobs = new();

    string EntryFile(string id) => Path.Combine(store.Folder(id), "publish.json");

    public PublishEntry? Get(string id)
    {
        if (!entries.TryGetValue(id, out var entry))
        {
            if (!File.Exists(EntryFile(id))) return null;
            entry = JsonSerializer.Deserialize<PublishEntry>(File.ReadAllText(EntryFile(id)), json);
            if (entry == null) return null;
            entries[id] = entry;
            if (entry.State == "publishing" && !jobs.IsRunning(id))
                Save(id, entry = entry with { State = "failed", Step = null, Error = Lang.T("Studio が止まったため、発行は終わりませんでした", "Studio stopped while it published") });
        }
        return entry;
    }

    public IReadOnlyList<string> Log(string id) => logs.TryGetValue(id, out var log) ? log.ToList() : [];

    /// <summary>The values to fill in when none was given: the AWS CLI's region (its environment's), the application's name, latest.</summary>
    public PublishRequest Defaults(string id)
    {
        var name = store.Get(id)?.Name ?? "";
        var repository = Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        var region = System.Environment.GetEnvironmentVariable("AWS_REGION") ?? System.Environment.GetEnvironmentVariable("AWS_DEFAULT_REGION");
        return new PublishRequest(region ?? "", repository.Length >= 2 ? repository : $"app-{id[^8..]}", "latest");
    }

    public PublishEntry Start(string id, PublishRequest request)
    {
        if (store.Get(id) is not { } analysis) throw new InvalidOperationException("no such analysis");
        if (conversions.Get(id) is not { State: "done" }) throw new InvalidOperationException(Lang.T("変換・ビルドが終わっていません", "The conversion is not built"));
        var busy = Lang.T("発行の途中です。終わるまで待ってください", "It is publishing; wait for it to end");
        if (jobs.IsRunning(id)) throw new InvalidOperationException(busy);
        var (region, repository, tag) = EcrPublish.Check(request);
        var entry = new PublishEntry { State = "publishing", Started = DateTimeOffset.UtcNow, Region = region, Repository = repository, Tag = tag };
        Save(id, entry);
        var log = logs[id] = new StudioLog();
        jobs.Start(id, async cancel =>
        {
            try
            {
                var image = await EcrPublish.RunAsync(region, repository, tag, Containers.ImageOf(analysis.Name, id), conversions.Output(id), store.Heavy, runner,
                    log.Enqueue, step => Save(id, entry = entry with { Step = step }), cancel);
                log.Enqueue(Lang.T($"発行しました: {image}", $"Published: {image}"));
                Save(id, entry with { State = "done", Step = null, Image = image, Ended = DateTimeOffset.UtcNow });
            }
            catch (OperationCanceledException)
            {
                Save(id, entry with { State = "stopped", Step = null, Ended = DateTimeOffset.UtcNow });
            }
            catch (Exception e)
            {
                log.Enqueue(e.Message);
                Save(id, entry with { State = "failed", Step = null, Error = e.Message, Ended = DateTimeOffset.UtcNow });
            }
        }, busy);
        return entry;
    }

    public bool Cancel(string id) => jobs.Cancel(id);

    /// <summary>Studio stops: a publishing is cancelled (its processes end with Studio).</summary>
    public void StopAll()
    {
        foreach (var id in entries.Keys.ToList()) jobs.Cancel(id);
        jobs.WaitAll();
    }

    /// <summary>The analysis is deleted: its publishing stops, the image's ECR tag on this machine goes (the image in ECR stays: it is the user's).</summary>
    public void Forget(string id)
    {
        jobs.CancelAndWait(id);
        if (Get(id) is { Image: { } image })
            runner.RunAsync("docker", ["rmi", image], null, null, CancellationToken.None).GetAwaiter().GetResult();
        entries.TryRemove(id, out _);
        logs.TryRemove(id, out _);
    }

    void Save(string id, PublishEntry entry)
    {
        if (store.Get(id) == null) return;
        entries[id] = entry;
        Directory.CreateDirectory(store.Folder(id));
        File.WriteAllText(EntryFile(id), JsonSerializer.Serialize(entry, json));
    }
}
