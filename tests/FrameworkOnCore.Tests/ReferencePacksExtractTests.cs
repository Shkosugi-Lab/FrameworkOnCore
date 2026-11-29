using System.IO.Compression;
using FrameworkOnCore.Analysis;

namespace FrameworkOnCore.Tests;

/// <summary>
/// A package extracted into the tools cache whole or not at all (ReferencePacks.Extract): a folder an extraction stopped in
/// (some of its DLLs, no mark) was "there" and never fetched again; it is replaced. One extracted whole is kept.
/// </summary>
public sealed class ReferencePacksExtractTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("foc-extract").FullName;

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    static MemoryStream Package()
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "lib/net48/A.dll", "lib/net48/B.dll", "ref/net10.0/A.dll", "content/readme.txt" })
                using (var entry = new StreamWriter(zip.CreateEntry(name).Open())) entry.Write(name);
        }
        bytes.Position = 0;
        return bytes;
    }

    [Fact]
    public void A_folder_an_extraction_stopped_in_is_replaced_by_the_whole_package()
    {
        var folder = Path.Combine(root, "pkg", "1.0.0");
        Directory.CreateDirectory(Path.Combine(folder, "lib", "net48"));
        File.WriteAllText(Path.Combine(folder, "lib", "net48", "A.dll"), "half");   // (stopped before B.dll)
        Assert.False(ReferencePacks.Extracted(folder));
        ReferencePacks.Extract(Package(), folder);
        Assert.True(ReferencePacks.Extracted(folder));
        Assert.Equal("lib/net48/A.dll", File.ReadAllText(Path.Combine(folder, "lib", "net48", "A.dll")));
        Assert.True(File.Exists(Path.Combine(folder, "lib", "net48", "B.dll")));
        Assert.True(File.Exists(Path.Combine(folder, "ref", "net10.0", "A.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "content", "readme.txt")));   // (DLLs of ref and lib only)
        Assert.Single(Directory.GetDirectories(Path.Combine(root, "pkg")));          // (no ".part-" folder left)
    }

    [Fact]
    public void A_folder_extracted_whole_is_kept()
    {
        var folder = Path.Combine(root, "pkg", "2.0.0");
        ReferencePacks.Extract(Package(), folder);
        File.WriteAllText(Path.Combine(folder, "lib", "net48", "A.dll"), "the first one's");
        ReferencePacks.Extract(Package(), folder);   // (another process' extraction that came second)
        Assert.Equal("the first one's", File.ReadAllText(Path.Combine(folder, "lib", "net48", "A.dll")));
        Assert.Single(Directory.GetDirectories(Path.Combine(root, "pkg")));
    }
}
