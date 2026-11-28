using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;

namespace FrameworkOnCore.Runtime.Tests.Extensions;

/// <summary>
/// The debug scripts the port serves with &lt;compilation debug="true"&gt; (WebFormsForCore.Web.Extensions/Script/*.debug.js:
/// they were copies of the release scripts) are the scripts' sources built as Microsoft's build built them
/// (AjaxDebugScript), and the same bytes as .NET Framework 4.8's (System.Web.Extensions.dll's resources in the GAC, where
/// it is: Windows with .NET Framework 4.8). Regenerate them: FOC_AJAX_DEBUG_WRITE=1 dotnet test --filter AjaxDebugScriptTests.
/// </summary>
public sealed class AjaxDebugScriptTests
{
    static string Script([CallerFilePath] string file = null) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file), "..", "..", "..", "FrameworkOnCore.Runtime", "src", "WebFormsForCore.Web.Extensions", "Script"));

    public static IEnumerable<object[]> Scripts =>
        Directory.GetFiles(Script(), "*.jsa").Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    static string Lines(string text) => text.Replace("\r\n", "\n");

    [Theory]
    [MemberData(nameof(Scripts))]
    public void The_debug_script_is_its_sources_built(string name)
    {
        var generated = AjaxDebugScript.Generate(Script(), name + ".jsa");
        var file = Path.Combine(Script(), name + ".debug.js");
        if (Environment.GetEnvironmentVariable("FOC_AJAX_DEBUG_WRITE") == "1") File.WriteAllText(file, generated);
        Assert.Equal(Lines(generated), Lines(File.ReadAllText(file)));
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void The_debug_script_is_NET_Framework_s(string name)
    {
        var framework = NetFrameworkResource(name + ".debug.js");
        if (framework == null) return;   // (no .NET Framework 4.8 here)
        Assert.Equal(Lines(framework), Lines(File.ReadAllText(Path.Combine(Script(), name + ".debug.js"))));
    }

    [Fact]
    public void The_debug_scripts_are_debug()
    {
        var core = File.ReadAllText(Path.Combine(Script(), "MicrosoftAjax.debug.js"));
        Assert.Contains("Sys.Debug.isDebug = true;", core);
        Assert.Contains("var e = Function._validateParams(arguments, [", core);
        Assert.DoesNotContain("#if", core);
    }

    // A resource of .NET Framework 4.8's System.Web.Extensions.dll (null: not here).
    static string NetFrameworkResource(string name)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var dll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "assembly", "GAC_MSIL", "System.Web.Extensions",
            "v4.0_4.0.0.0__31bf3856ad364e35", "System.Web.Extensions.dll");
        if (!File.Exists(dll)) return null;
        using var pe = new PEReader(File.OpenRead(dll));
        var metadata = pe.GetMetadataReader();
        var resources = pe.PEHeaders.CorHeader.ResourcesDirectory;
        foreach (var handle in metadata.ManifestResources)
        {
            var resource = metadata.GetManifestResource(handle);
            if (!resource.Implementation.IsNil || metadata.GetString(resource.Name) != name) continue;
            var block = pe.GetSectionData(resources.RelativeVirtualAddress).GetReader((int)resource.Offset, resources.Size - (int)resource.Offset);
            var length = block.ReadInt32();
            return System.Text.Encoding.UTF8.GetString(block.ReadBytes(length)).TrimStart('﻿');
        }
        return null;
    }
}
