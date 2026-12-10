using FrameworkOnCore.Studio;

namespace FrameworkOnCore.Tests;

/// <summary>
/// Publishing to Amazon ECR (EcrPublish): the commands it runs, in their order, with a runner that answers as the AWS CLI
/// and Docker would (no AWS account or Docker needed), and its failures said as what to do.
/// </summary>
public sealed class StudioPublishTests
{
    const string Account = "123456789012";

    sealed class FakeRunner(Func<string, IReadOnlyList<string>, CommandResult?>? answer = null) : ICommandRunner
    {
        public List<(string Tool, string Command, string? Input)> Calls { get; } = [];

        public Task<CommandResult> RunAsync(string tool, IReadOnlyList<string> arguments, string? input, Action<string>? line, CancellationToken cancel)
        {
            Calls.Add((tool, string.Join(' ', arguments), input));
            var result = answer?.Invoke(tool, arguments) ?? (tool, arguments[0], arguments.Count > 1 ? arguments[1] : "") switch
            {
                ("aws", "sts", _) => new CommandResult(0, Account + "\n"),
                ("aws", "ecr", "get-login-password") => new CommandResult(0, "SECRET-PASSWORD\n"),
                ("docker", "login", _) => new CommandResult(0, "Login Succeeded\n"),
                _ => new CommandResult(0, ""),
            };
            foreach (var l in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) line?.Invoke(l);
            return Task.FromResult(result);
        }
    }

    static async Task<(string Image, List<string> Log)> Publish(FakeRunner runner, string region = "ap-northeast-1", string? build = "/out")
    {
        var log = new List<string>();
        var image = await EcrPublish.RunAsync(region, "shop/web", "v1", "foc-studio/shop:abcd1234", build, null, runner, log.Add, _ => { }, CancellationToken.None);
        return (image, log);
    }

    [Fact]
    public async Task The_commands_in_their_order()
    {
        var runner = new FakeRunner();
        var (image, _) = await Publish(runner);
        const string registry = "123456789012.dkr.ecr.ap-northeast-1.amazonaws.com";
        Assert.Equal($"{registry}/shop/web:v1", image);
        Assert.Equal(
        [
            ("aws", "sts get-caller-identity --query Account --output text", null),
            ("docker", "build -t foc-studio/shop:abcd1234 /out", null),
            ("aws", "ecr get-login-password --region ap-northeast-1", null),
            ("docker", $"login --username AWS --password-stdin {registry}", "SECRET-PASSWORD"),
            ("aws", "ecr describe-repositories --region ap-northeast-1 --repository-names shop/web", null),
            ("docker", $"tag foc-studio/shop:abcd1234 {registry}/shop/web:v1", null),
            ("docker", $"push {registry}/shop/web:v1", null),
        ], runner.Calls);
    }

    [Fact]
    public async Task The_password_is_given_on_standard_input_and_never_logged()
    {
        var (_, log) = await Publish(new FakeRunner());
        Assert.DoesNotContain(log, l => l.Contains("SECRET-PASSWORD"));
        Assert.Contains(log, l => l.Contains("get-login-password") && l.Contains("--password-stdin"));
    }

    [Fact]
    public async Task A_missing_repository_is_created()
    {
        var runner = new FakeRunner((tool, a) => tool == "aws" && a[1] == "describe-repositories"
            ? new CommandResult(254, "An error occurred (RepositoryNotFoundException) when calling the DescribeRepositories operation: The repository with name 'shop/web' does not exist")
            : null);
        await Publish(runner);
        Assert.Contains(runner.Calls, c => c.Command == "ecr create-repository --region ap-northeast-1 --repository-name shop/web");
        Assert.Equal("push", runner.Calls[^1].Command.Split(' ')[0]);
    }

    [Fact]
    public async Task No_build_without_a_context_and_Chinas_domain()
    {
        var runner = new FakeRunner();
        var (image, _) = await Publish(runner, "cn-north-1", build: null);
        Assert.StartsWith("123456789012.dkr.ecr.cn-north-1.amazonaws.com.cn/", image);
        Assert.DoesNotContain(runner.Calls, c => c.Command.StartsWith("build"));
    }

    [Theory]
    [InlineData("Unable to locate credentials. You can configure credentials by running \"aws configure\".", "No AWS credentials are set up")]
    [InlineData("An error occurred (ExpiredToken) when calling the GetCallerIdentity operation: The security token included in the request is expired", "have expired")]
    [InlineData("An error occurred (InvalidClientTokenId) when calling the GetCallerIdentity operation: The security token included in the request is invalid.", "not valid")]
    [InlineData("Could not connect to the endpoint URL: \"https://sts.amazonaws.com/\"", "Cannot reach AWS")]
    public async Task Credentials_failures_are_said_before_anything_is_built(string output, string said)
    {
        var runner = new FakeRunner((tool, a) => tool == "aws" && a[0] == "sts" ? new CommandResult(255, output) : null);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publish(runner));
        Assert.Contains(said, error.Message);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task No_AWS_CLI()
    {
        var runner = new FakeRunner((tool, _) => tool == "aws" ? new CommandResult(-1, "", NotFound: true) : null);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publish(runner));
        Assert.Contains("AWS CLI was not found", error.Message);
    }

    [Fact]
    public async Task A_permission_missing_is_named()
    {
        var runner = new FakeRunner((tool, a) => tool == "aws" && a[1] == "describe-repositories"
            ? new CommandResult(254, "An error occurred (AccessDeniedException) when calling the DescribeRepositories operation: User: arn:aws:iam::123456789012:user/x is not authorized to perform: ecr:DescribeRepositories")
            : null);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publish(runner));
        Assert.Contains("not allowed ecr:DescribeRepositories", error.Message);
        Assert.DoesNotContain(runner.Calls, c => c.Command.StartsWith("ecr create-repository") || c.Command.StartsWith("push"));
    }

    [Fact]
    public async Task Dockers_engine_not_running_is_said_so()
    {
        var runner = new FakeRunner((tool, a) => tool == "docker" && a[0] == "build"
            ? new CommandResult(1, "error during connect: Head \"http://%2F%2F.%2Fpipe%2FdockerDesktopLinuxEngine/_ping\": open //./pipe/dockerDesktopLinuxEngine: The system cannot find the file specified.")
            : null);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publish(runner));
        Assert.Contains("Start Docker Desktop", error.Message);
    }

    [Fact]
    public async Task A_failed_push_stops_there()
    {
        var runner = new FakeRunner((tool, a) => tool == "docker" && a[0] == "push" ? new CommandResult(1, "denied: something") : null);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Publish(runner));
        Assert.Contains("docker push, exit code 1", error.Message);
    }

    [Theory]
    [InlineData("ap-northeast-1", "shop/web", "v1.0_2", true)]
    [InlineData("us-gov-west-1", "ab", "latest", true)]
    [InlineData("Tokyo", "shop", "latest", false)]
    [InlineData("ap-northeast-1", "Shop", "latest", false)]
    [InlineData("ap-northeast-1", "shop-", "latest", false)]
    [InlineData("ap-northeast-1", "s", "latest", false)]
    [InlineData("ap-northeast-1", "shop", "-v1", false)]
    [InlineData("ap-northeast-1", "shop", "", false)]
    public void The_values_are_checked_as_AWS_takes_them(string region, string repository, string tag, bool valid)
    {
        var request = new PublishRequest(" " + region + " ", repository, tag);
        if (valid) Assert.Equal((region, repository, tag), EcrPublish.Check(request));
        else Assert.Throws<ArgumentException>(() => EcrPublish.Check(request));
    }
}
