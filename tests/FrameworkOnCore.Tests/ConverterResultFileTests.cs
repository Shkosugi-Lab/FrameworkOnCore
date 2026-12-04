using System.Text.RegularExpressions;
using FrameworkOnCore.Converter;

namespace FrameworkOnCore.Tests;

/// <summary>
/// The converter's --result file, what programs (Studio) read instead of its printed lines and its report's text: the
/// report's sections and counts are the ones CONVERSION-REPORT.md has, and the file reads back as it was written.
/// </summary>
public sealed class ConverterResultFileTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("foc-result").FullName;

    public void Dispose()
    {
        try { Directory.Delete(folder, true); } catch (IOException) { }
    }

    [Fact]
    public void The_sections_are_the_reports()
    {
        var report = new Report();
        report.Add(Report.Kind.Error, "a", "unresolved");
        report.Add(Report.Kind.Stub, "b", "stub one");
        report.Add(Report.Kind.Stub, "c", "stub two");
        var written = Regex.Matches(report.ToMarkdown("t"), @"^## (.+?)\((\d+) 件\)$", RegexOptions.Multiline)
            .Select(m => new ReportCount(m.Groups[1].Value, int.Parse(m.Groups[2].Value)));
        Assert.Equal(written, report.Counts());
        Assert.Equal(2, report.Counts().Single(c => c.Title == Report.Headings.Single(h => h.Kind == Report.Kind.Stub).Heading).Count);
    }

    [Fact]
    public void It_reads_back_and_is_cleared()
    {
        var file = Path.Combine(folder, "sub", "result.json");
        Assert.Null(ResultFile.Read<ConversionResult>(file));
        ResultFile.Clear(file);  // none there, its folder neither: nothing to do
        var result = new ConversionResult(true, true, "/w/App.csproj", "/w/CONVERSION-REPORT.md", [new ReportCount("x", 1)], "/w/site", "App");
        ResultFile.Write(file, result);
        Assert.Contains("\"siteAssembly\": \"App\"", File.ReadAllText(file));
        var read = ResultFile.Read<ConversionResult>(file)!;
        Assert.Equal(result with { Sections = read.Sections }, read);
        Assert.Equal(result.Sections, read.Sections);
        ResultFile.Clear(file);
        Assert.False(File.Exists(file));
    }
}
