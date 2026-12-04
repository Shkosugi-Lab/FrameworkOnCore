using System.Text;
using System.Text.Json;

namespace FrameworkOnCore.Converter;

/// <summary>A section of the conversion's report (CONVERSION-REPORT.md's "## ..."): its heading and how many entries it has.</summary>
public sealed record ReportCount(string Title, int Count);

/// <summary>
/// What a conversion made, for a program that runs the converter (Studio) rather than a person: --result &lt;file&gt;. The
/// printed lines stay for people; this is the same in JSON, so that no program reads them.
/// </summary>
/// <param name="Succeeded">The converter's exit code is 0: converted, and built if it was to be.</param>
/// <param name="Built">It was built (not --no-build).</param>
/// <param name="WebProject">The converted web project's file.</param>
/// <param name="Report">CONVERSION-REPORT.md.</param>
/// <param name="Sections">The report's sections, in its order, with their counts.</param>
/// <param name="Site">The site to run (the assembled one, or the web project's folder); only when built.</param>
/// <param name="SiteAssembly">The web application's assembly name: the site runs as "dotnet bin/&lt;name&gt;.dll"; only when built.</param>
public sealed record ConversionResult(bool Succeeded, bool Built, string? WebProject, string Report, IReadOnlyList<ReportCount> Sections, string? Site, string? SiteAssembly);

/// <summary>What build-original made (--result &lt;file&gt;): the site it deployed (null when it failed), its build's log and report.</summary>
public sealed record OriginalBuildResult(bool Succeeded, string? Site, string Log, string Report);

/// <summary>Writes and reads --result's file (camelCase JSON, UTF-8).</summary>
public static class ResultFile
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web) { WriteIndented = true };

    /// <summary>
    /// Removed when the command starts (the file of an earlier run is not taken for this one's): a command that ends
    /// without a result (wrong arguments, an unexpected error) leaves none.
    /// </summary>
    public static void Clear(string? path)
    {
        if (path != null && File.Exists(path)) File.Delete(path);
    }

    public static void Write<T>(string? path, T result)
    {
        if (path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(result, Json), new UTF8Encoding(false));
    }

    /// <summary>The result in the file; null when there is none (the command ended without one).</summary>
    public static T? Read<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null;
}
