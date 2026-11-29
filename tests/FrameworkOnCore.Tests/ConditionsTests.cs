using FrameworkOnCore.Converter;

namespace FrameworkOnCore.Tests;

/// <summary>
/// The converter reads an old-style project as MSBuild evaluates it (Conditions.Of): each project's evaluation once. One
/// MSBuild cannot read (a property function that fails) is refused with MSBuild's reason, as an error of the report: it was
/// read by hand, approximately (no conversion of the corpora or of the real applications ever needed that).
/// </summary>
public sealed class ConditionsTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("foc-conditions").FullName;

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    string Project(string name, string properties)
    {
        var path = Path.Combine(root, name + ".csproj");
        File.WriteAllText(path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup><AssemblyName>{name}</AssemblyName><TargetFrameworkVersion>v4.8</TargetFrameworkVersion>{properties}</PropertyGroup>
            </Project>
            """);
        return path;
    }

    [Fact]
    public void A_project_MSBuild_cannot_read_is_refused_with_its_reason()
    {
        var report = new Report();
        var conditions = new Conditions("Release", "AnyCPU", report);
        var project = Project("Broken", "<X>$([System.IO.File]::ReadAllText('no-such-file.txt'))</X>");
        var refused = Assert.Throws<InvalidDataException>(() => conditions.Of(project, root, "Broken"));
        Assert.Contains("MSBuild does not read the project", refused.Message);
        Assert.Contains(report.Entries, e => e.Kind == Report.Kind.Error && e.Subject == "Broken" && e.Text.StartsWith("MSBuild does not read the project", StringComparison.Ordinal));
    }

    [Fact]
    public void A_project_is_evaluated_once_for_the_configuration()
    {
        var conditions = new Conditions("Release", "AnyCPU", new Report());
        var project = Project("App", "<DefineConstants Condition=\"'$(Configuration)' == 'Release'\">REL</DefineConstants>");
        var first = conditions.Of(project, root, "App");
        Assert.Equal("REL", first.Property("DefineConstants"));
        Assert.Same(first, conditions.Of(project, root, "App"));
    }
}
