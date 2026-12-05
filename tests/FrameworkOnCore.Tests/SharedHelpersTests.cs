using FrameworkOnCore.Analysis;

namespace FrameworkOnCore.Tests;

/// <summary>The helpers several places had a copy of each (SourceFolders, MSBuildText): what they answer.</summary>
public sealed class SharedHelpersTests
{
    [Fact] // a path from the project's folder, unless it is on another drive (Windows): the full path then, not after $(MSBuildThisFileDirectory)
    public void A_path_from_a_project_is_its_full_path_on_another_drive()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var project = Path.Combine(root, "out", "Web");
        Assert.Equal(@"$(MSBuildThisFileDirectory)..\feed", FrameworkOnCore.Converter.Paths.FromProject(project, Path.Combine(root, "out", "feed")));
        if (!OperatingSystem.IsWindows()) return;
        var other = root.StartsWith("D", StringComparison.OrdinalIgnoreCase) ? @"E:\repo\_feed" : @"D:\repo\_feed";
        Assert.Equal(other, FrameworkOnCore.Converter.Paths.FromProject(project, other));
    }

    [Theory]
    [InlineData(@"Web\App.csproj", false)]
    [InlineData(@"Web\bin\App.csproj", true)]
    [InlineData(@"Web\obj\Debug\X.cs", true)]
    [InlineData(@"packages\Pkg.1.0\Pkg.csproj", true)]
    [InlineData(@"src\.vs\x\y.csproj", true)]
    [InlineData(@".git\hooks\a.cs", true)]
    [InlineData(@"node_modules\a\b.csproj", true)]
    [InlineData(@"Web\BIN\a.cs", true)]                // (by any case, as Windows names them)
    [InlineData(@"Web\binaries\a.cs", false)]          // (a folder's whole name)
    [InlineData(@"bin.cs", false)]                     // (the file's own name is no folder)
    public void A_folder_of_no_source(string relative, bool notSource) =>
        Assert.Equal(notSource, SourceFolders.InNotSource(@"C:\repo", Path.Combine(@"C:\repo", relative.Replace('\\', Path.DirectorySeparatorChar))));

    [Theory]
    [InlineData("Copy%20%281%29.cs", "Copy (1).cs")]
    [InlineData("Semi%3Bcolon.cs", "Semi;colon.cs")]
    [InlineData("100%.cs", "100%.cs")]                 // (no two hexadecimal digits: as it is)
    [InlineData("%E3%81%82", "\u00E3\u0081\u0082")]    // (MSBuild's: one character a code, not UTF-8's)
    public void MSBuild_s_escapes_undone(string text, string unescaped) => Assert.Equal(unescaped, MSBuildText.Unescape(text));

    [Fact]
    public void MSBuild_s_escapes_made_for_each_context()
    {
        Assert.Equal("Copy %281%29.cs", MSBuildText.EscapeItem("Copy (1).cs"));
        Assert.Equal("a%2Cb%3Bc", MSBuildText.EscapeValue("a,b;c"));
        Assert.Equal(@"lib%2520two\a.dll", MSBuildText.EscapePath(@"lib%20two\a.dll"));
        Assert.Equal(@"100%\a.dll", MSBuildText.EscapePath(@"100%\a.dll"));
    }
}
