namespace FrameworkOnCore.Analysis;

/// <summary>
/// The folders of a repository that hold none of its own sources (build output, restored packages, tools' folders): left
/// out where the repository's projects, sources, packages.config and Directory.Build.props files are looked for. Seven
/// places had their own list of them, each without some (.git, .vs, packages). Not for copying the repository (a bin
/// checked in, a folder named packages that is no NuGet's are copied: Paths.NotCopied) nor for the web.config files IIS
/// reads (IisFeatures), which have their own reasons.
/// </summary>
public static class SourceFolders
{
    public static readonly IReadOnlySet<string> NotSource = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "packages", "node_modules", ".git", ".vs" };

    /// <summary>Whether a file under the root is in such a folder (any folder of its path from the root, not its own name).</summary>
    public static bool InNotSource(string root, string path)
    {
        var parts = Path.GetRelativePath(root, path).Split('\\', '/');
        return parts.Take(parts.Length - 1).Any(NotSource.Contains);
    }
}
