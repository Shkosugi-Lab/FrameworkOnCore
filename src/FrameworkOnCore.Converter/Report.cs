using System.Text;

namespace FrameworkOnCore.Converter;

/// <summary>What the conversion did and what it could not do: CONVERSION-REPORT.md.</summary>
public sealed class Report
{
    public enum Kind
    {
        /// <summary>A project file converted, a package replaced or raised.</summary>
        Project,
        /// <summary>A .NET Framework API with no .NET answer, or one only Windows has.</summary>
        Unsupported,
        /// <summary>Source changed to compile: a member stubbed or removed, a using or attribute removed.</summary>
        Stub,
        /// <summary>Source changed to run on Linux: Windows paths made the platform's.</summary>
        Platform,
        /// <summary>Something the conversion could not settle.</summary>
        Error,
        /// <summary>An IIS feature the site uses (the server's settings, web.config's) and what the host does of it.</summary>
        Iis,
        /// <summary>A package moved to a higher major version than the code was written for (PackageRaises).</summary>
        Raised,
        /// <summary>
        /// Code that depends on what .NET's own runtime does otherwise than .NET Framework (FrameworkOnCore.BehaviorAnalyzers:
        /// an exception's message compared, a string's hash code kept): not changed, for the developers to look at.
        /// </summary>
        Behavior,
    }

    public sealed record Entry(Kind Kind, string Subject, string Text);

    readonly List<Entry> entries = new();
    public IReadOnlyList<Entry> Entries => entries;

    public void Add(Kind kind, string subject, string text)
    {
        entries.Add(new Entry(kind, subject, text));
        // The stubs are many: in the report only (the build rounds print their count); the IIS features the host has too.
        if (kind is not (Kind.Stub or Kind.Platform or Kind.Behavior) && !(kind == Kind.Iis && !text.StartsWith("未対応", StringComparison.Ordinal))) Console.WriteLine($"  [{kind}] {subject}: {text}");
    }

    /// <summary>The report's sections, in their order: each kind's heading (SnapshotCommand reads them back).</summary>
    public static readonly IReadOnlyList<(Kind Kind, string Heading)> Headings =
    [
        (Kind.Error, "未解決(変換で解決できなかったもの)"),
        (Kind.Raised, "パッケージの大きな版上げ(コードは前の版に合わせて書かれている)"),
        (Kind.Iis, "IIS の機能(元のサーバーと web.config の設定。未対応のものは変換後に効かない)"),
        (Kind.Unsupported, ".NET に無い、または Windows 専用の API"),
        (Kind.Behavior, ".NET では結果が変わる書き方(変換では変えない。ソースを確かめる)"),
        (Kind.Stub, "コンパイルのために変えたソース(スタブ・削除)"),
        (Kind.Platform, "Linux で動かすために変えたソース(Windows のパス)"),
        (Kind.Project, "プロジェクトとパッケージ"),
    ];

    /// <summary>The report's sections as ToMarkdown writes them (every heading, in its order) with their counts: --result's.</summary>
    public IReadOnlyList<ReportCount> Counts() =>
        Headings.Select(h => new ReportCount(h.Heading, entries.Count(e => e.Kind == h.Kind))).ToList();

    public string ToMarkdown(string title)
    {
        var text = new StringBuilder($"# {title}\n\n");
        foreach (var (kind, heading) in Headings)
        {
            // In a fixed order: the builds report in the order their parallel work gives (the same conversion, the same report).
            var group = entries.Where(e => e.Kind == kind).OrderBy(e => e.Subject, StringComparer.Ordinal).ThenBy(e => e.Text, StringComparer.Ordinal).ToList();
            text.Append($"## {heading}({group.Count} 件)\n\n");
            foreach (var entry in group) text.Append($"- **{entry.Subject}**: {entry.Text.Replace("\n", " ")}\n");
            text.Append('\n');
        }
        return text.ToString();
    }
}
