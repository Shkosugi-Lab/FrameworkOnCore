using FrameworkOnCore.Converter;

namespace FrameworkOnCore.Tests;

/// <summary>
/// The converted build's findings of FrameworkOnCore.BehaviorAnalyzers (FOC1101 ...) in CONVERSION-REPORT.md: each place
/// once (the rounds build again), with what it does in plain words, and once per diagnostic what to do, in a section of
/// their own; the other warnings and the rewrites' diagnostics (FOC1001-1009) are not theirs.
/// </summary>
public class BehaviorReportTests
{
    [Fact]
    public void The_build_s_findings_are_reported_by_place_with_what_to_do()
    {
        var root = Path.Combine(Path.GetTempPath(), "foc-behavior-report");
        var report = new Report();
        var fixer = new BuildFixer(report, [], root, RewriteHarness.Rules);
        var file = Path.Combine(root, "Web", "Default.aspx.cs");
        var line = $"{file}(12,17): warning FOC1101: An exception's message compared with a text, which .NET writes otherwise than .NET Framework: ex.Message == \"a: b\" [{root}{Path.DirectorySeparatorChar}Web{Path.DirectorySeparatorChar}Web.csproj]";
        Assert.True(fixer.Difference(line));
        Assert.True(fixer.Difference(line));
        Assert.False(fixer.Difference($"{file}(3,1): warning FOC1008: A double or float made text, which .NET writes otherwise than .NET Framework: x [len=1,text]"));
        Assert.False(fixer.Difference($"{file}(3,1): warning CS0618: obsolete"));
        fixer.ReportDifferences();

        var entries = report.Entries.Where(e => e.Kind == Report.Kind.Behavior).ToList();
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Subject == Path.Combine("Web", "Default.aspx.cs") + ":12" && e.Text == "例外のメッセージを決まった文と比べる(FOC1101): ex.Message == \"a: b\"");
        Assert.Contains(entries, e => e.Subject == "FOC1101 例外のメッセージを決まった文と比べる" && e.Text.StartsWith("すること: 例外のメッセージの文で", StringComparison.Ordinal));
        Assert.Contains("## .NET では結果が変わる書き方(変換では変えない。ソースを確かめる)(2 件)", report.ToMarkdown("x"));
    }
}
