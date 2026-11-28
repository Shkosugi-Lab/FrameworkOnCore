using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FrameworkOnCore.Analysis;

/// <summary>What a project file is, by its extension: what it builds, and what of it a conversion to .NET can take.</summary>
public enum ProjectKind
{
    CSharp,
    VisualBasic,
    /// <summary>F# (.fsproj): a .NET assembly; an F# project can target net10.0 (an SDK-style project, its compile order the original's).</summary>
    FSharp,
    /// <summary>C++ (.vcxproj, Visual Studio 2008's .vcproj): native code, or C++/CLI (its CLRSupport) a mixed-mode assembly.</summary>
    Cpp,
    /// <summary>A shared project (.shproj and its .projitems): no assembly of its own; its items are compiled by the projects importing it.</summary>
    SharedItems,
    /// <summary>The build's tooling (a database's schema, an installer, a cloud package): nothing the application runs.</summary>
    BuildTooling,
    /// <summary>Code of another runtime (Node.js, Python): not .NET.</summary>
    OtherRuntime,
    Unknown,
}

/// <summary>How a C++ project's code is compiled (its CLRSupport for the configuration).</summary>
public enum ClrSupport
{
    /// <summary>No CLR support: a native DLL (called by P/Invoke, or not by .NET at all).</summary>
    Native,
    /// <summary>/clr: a mixed-mode assembly (native code and IL), started by .NET Framework's mscoree.</summary>
    Mixed,
    /// <summary>/clr:pure: IL only, with the C runtime's implementation in it (deprecated; .NET does not support it).</summary>
    Pure,
    /// <summary>/clr:safe: verifiable IL only, mscorlib's types only.</summary>
    Safe,
    /// <summary>/clr:netcore: a mixed-mode assembly for .NET (Windows only).</summary>
    NetCore,
}

/// <summary>What a built .NET Framework assembly is, as .NET loads it.</summary>
public enum ImageKind
{
    /// <summary>No CLI header: a native DLL.</summary>
    Native,
    /// <summary>IL only (C#, Visual Basic, F#, C++/CLI's /clr:safe): .NET loads it on any system.</summary>
    ILOnly,
    /// <summary>IL only, with Visual C++'s runtime in it (C++/CLI's /clr:pure: its &lt;CrtImplementationDetails&gt;, P/Invokes into the C runtime): not on .NET.</summary>
    PureCpp,
    /// <summary>Native code with IL (C++/CLI's /clr; the ILONLY flag clear): .NET does not load a .NET Framework one, and no system but Windows any.</summary>
    Mixed,
}

/// <summary>
/// The project files of a .NET Framework application's repository by kind (ProjectKind), the same for the analysis
/// (ProjectLoader) and the converter (ProjectConverter): which are converted (C#, Visual Basic, F#), which build an assembly
/// whose output may be taken as it is (C++/CLI), which are build tooling (a database project, an installer), and what a built
/// assembly is (ImageOf: IL only, mixed-mode).
/// </summary>
public static class ProjectKinds
{
    static readonly Dictionary<string, (ProjectKind Kind, string What)> extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".csproj"] = (ProjectKind.CSharp, "a C# project"),
        [".vbproj"] = (ProjectKind.VisualBasic, "a Visual Basic project"),
        [".fsproj"] = (ProjectKind.FSharp, "an F# project"),
        [".vcxproj"] = (ProjectKind.Cpp, "a C++ project"),
        [".vcproj"] = (ProjectKind.Cpp, "a Visual Studio 2008 C++ project"),
        [".shproj"] = (ProjectKind.SharedItems, "a shared project (its items are compiled by the projects that import its .projitems)"),
        [".projitems"] = (ProjectKind.SharedItems, "a shared project's items (compiled by the projects that import it)"),
        [".sqlproj"] = (ProjectKind.BuildTooling, "a SQL Server database project (SSDT: the database's schema, built into a .dacpac and deployed to the server)"),
        [".dbproj"] = (ProjectKind.BuildTooling, "a Visual Studio 2010 database project (the database's schema, deployed to the server)"),
        [".wixproj"] = (ProjectKind.BuildTooling, "a WiX installer project (builds an .msi of the application for Windows)"),
        [".vdproj"] = (ProjectKind.BuildTooling, "a Visual Studio setup project (builds an .msi of the application for Windows)"),
        [".isproj"] = (ProjectKind.BuildTooling, "an InstallShield project (builds a Windows installer)"),
        [".ccproj"] = (ProjectKind.BuildTooling, "an Azure cloud service project (packages the web role for Azure Cloud Services)"),
        [".deployproj"] = (ProjectKind.BuildTooling, "an Azure resource group deployment project (templates of the Azure resources)"),
        [".sfproj"] = (ProjectKind.BuildTooling, "a Service Fabric application project (packages services for a Service Fabric cluster)"),
        [".dcproj"] = (ProjectKind.BuildTooling, "a Docker Compose project (the containers' composition for Visual Studio)"),
        [".nuproj"] = (ProjectKind.BuildTooling, "a NuGet packaging project (builds a .nupkg)"),
        [".wapproj"] = (ProjectKind.BuildTooling, "a Windows application packaging project (builds an MSIX)"),
        [".modelproj"] = (ProjectKind.BuildTooling, "a modeling project (UML and layer diagrams; validates the architecture at build time)"),
        [".dtproj"] = (ProjectKind.BuildTooling, "a SQL Server Integration Services project (packages run by SQL Server)"),
        [".rptproj"] = (ProjectKind.BuildTooling, "a SQL Server Reporting Services project (reports deployed to a report server)"),
        [".dwproj"] = (ProjectKind.BuildTooling, "a SQL Server Analysis Services project (a cube deployed to Analysis Services)"),
        [".njsproj"] = (ProjectKind.OtherRuntime, "a Node.js project (JavaScript run by Node.js, not .NET)"),
        [".pyproj"] = (ProjectKind.OtherRuntime, "a Python project (run by Python, not .NET)"),
        [".jsproj"] = (ProjectKind.OtherRuntime, "a Windows Store JavaScript application project"),
        [".esproj"] = (ProjectKind.OtherRuntime, "a JavaScript project (npm's build, not .NET)"),
    };

    public static ProjectKind Of(string path) => extensions.TryGetValue(Path.GetExtension(path), out var known) ? known.Kind : ProjectKind.Unknown;

    /// <summary>What the project is, in words for a report ("a WiX installer project (...)").</summary>
    public static string Describe(string path) => extensions.TryGetValue(Path.GetExtension(path), out var known) ? known.What : $"a {Path.GetExtension(path)} project";

    /// <summary>The kinds a project of builds a .NET assembly of its own, which another project may reference.</summary>
    public static bool BuildsAssembly(ProjectKind kind) => kind is ProjectKind.CSharp or ProjectKind.VisualBasic or ProjectKind.FSharp or ProjectKind.Cpp;

    /// <summary>A file of a kind that is a project (one of the extensions above, or another *proj).</summary>
    public static bool IsProjectFile(string path) => Of(path) != ProjectKind.Unknown || Path.GetExtension(path).EndsWith("proj", StringComparison.OrdinalIgnoreCase);

    /// <summary>The label a project's language has in a summary (C#, VB, F#, C++).</summary>
    public static string Label(ProjectKind kind) => kind switch
    {
        ProjectKind.CSharp => "C#",
        ProjectKind.VisualBasic => "VB",
        ProjectKind.FSharp => "F#",
        ProjectKind.Cpp => "C++",
        _ => "-",
    };

    /// <summary>
    /// The name of the assembly a project builds: its AssemblyName (C#, Visual Basic, F#), a C++ project's TargetName,
    /// else the file's name (both default to it). As written in the file (a property in it is not put in).
    /// </summary>
    public static string AssemblyNameOf(string project)
    {
        try
        {
            var text = File.ReadAllText(project);
            var element = Of(project) == ProjectKind.Cpp ? "TargetName" : "AssemblyName";
            var written = Regex.Match(text, $@"<{element}(\s[^>]*)?>\s*([^<$]+?)\s*</{element}>");
            if (written.Success) return written.Groups[2].Value;
            // (Visual Studio 2008's .vcproj: Name="..." of its VisualStudioProject element)
            if (Path.GetExtension(project).Equals(".vcproj", StringComparison.OrdinalIgnoreCase) &&
                Regex.Match(text, @"<VisualStudioProject[^>]*\sName=""([^""]+)""") is { Success: true } name) return name.Groups[1].Value;
        }
        catch (IOException) { }
        return Path.GetFileNameWithoutExtension(project);
    }

    /// <summary>
    /// A C++ project's CLR support for the configuration: its CLRSupport (a configuration's PropertyGroup, any platform, as
    /// Visual Studio writes it: Condition="'$(Configuration)|$(Platform)'=='Release|Win32'"); else the project's own
    /// (no condition); else native. Visual Studio 2008's .vcproj: its configuration's ManagedExtensions (1 /clr, 2 pure, 3 safe).
    /// </summary>
    public static ClrSupport ClrSupportOf(string project, string configuration)
    {
        XDocument document;
        try { document = XDocument.Load(project); }
        catch (Exception e) when (e is System.Xml.XmlException or IOException) { return ClrSupport.Native; }
        if (Path.GetExtension(project).Equals(".vcproj", StringComparison.OrdinalIgnoreCase))
        {
            var configurations = document.Descendants().Where(e => e.Name.LocalName == "Configuration").ToList();
            var chosen = configurations.FirstOrDefault(c => ((string?)c.Attribute("Name") ?? "").StartsWith(configuration + "|", StringComparison.OrdinalIgnoreCase)) ?? configurations.FirstOrDefault();
            return ((string?)chosen?.Attribute("ManagedExtensions"))?.Trim() switch
            {
                "1" or "true" => ClrSupport.Mixed,
                "2" => ClrSupport.Pure,
                "3" => ClrSupport.Safe,
                _ => ClrSupport.Native,
            };
        }
        var values = document.Descendants().Where(e => e.Name.LocalName == "CLRSupport").ToList();
        string Condition(XElement e) => (string?)e.Attribute("Condition") ?? (string?)e.Parent?.Attribute("Condition") ?? "";
        var value = values.LastOrDefault(e => Regex.IsMatch(Condition(e), $@"'{Regex.Escape(configuration)}\|", RegexOptions.IgnoreCase))
            ?? values.LastOrDefault(e => Condition(e).Length == 0);
        return value?.Value.Trim().ToLowerInvariant() switch
        {
            "true" => ClrSupport.Mixed,
            "pure" => ClrSupport.Pure,
            "safe" => ClrSupport.Safe,
            "netcore" => ClrSupport.NetCore,
            _ => ClrSupport.Native,
        };
    }

    /// <summary>
    /// What a built assembly is as .NET loads it: native (no CLI header), mixed-mode (its CLI header's ILONLY clear: C++/CLI's
    /// /clr), IL only with Visual C++'s runtime in it (/clr:pure: the compiler's &lt;CrtImplementationDetails&gt; types, its
    /// P/Invokes into the C runtime), or IL only. Null: not a file it reads.
    /// </summary>
    public static ImageKind? ImageOf(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var pe = new PEReader(stream);
            if (pe.PEHeaders.CorHeader is not { } cor || !pe.HasMetadata) return ImageKind.Native;
            if ((cor.Flags & CorFlags.ILOnly) == 0) return ImageKind.Mixed;
            var reader = pe.GetMetadataReader();
            if (reader.TypeDefinitions.Any(t => reader.GetString(reader.GetTypeDefinition(t).Namespace) == "<CrtImplementationDetails>")) return ImageKind.PureCpp;
            var modules = Enumerable.Range(1, reader.GetTableRowCount(System.Reflection.Metadata.Ecma335.TableIndex.ModuleRef))
                .Select(System.Reflection.Metadata.Ecma335.MetadataTokens.ModuleReferenceHandle);
            if (modules.Any(m => Regex.IsMatch(reader.GetString(reader.GetModuleReference(m).Name), @"^(msvc[rpm]\d*[d]?|vcruntime\d+d?|ucrtbased?)(\.dll)?$", RegexOptions.IgnoreCase)))
                return ImageKind.PureCpp;
            return ImageKind.ILOnly;
        }
        catch (Exception e) when (e is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// A project read by hand (MSBuild could not evaluate it) with the items of the shared projects it imports
    /// (&lt;Import Project="..\Shared\Shared.projitems" Label="Shared" /&gt;): their item groups after its own, as MSBuild
    /// imports them, each Include's $(MSBuildThisFileDirectory) the .projitems' folder from the project's (MSBuild's
    /// evaluation has them as its own items; by hand they were not read: the shared code was neither analyzed nor compiled).
    /// The project itself where it imports none.
    /// </summary>
    public static XElement WithSharedItems(XElement project, string projectPath)
    {
        var directory = Path.GetDirectoryName(projectPath)!;
        var imports = project.Elements().Where(e => e.Name.LocalName == "Import" && ((string?)e.Attribute("Project") ?? "").EndsWith(".projitems", StringComparison.OrdinalIgnoreCase)).ToList();
        if (imports.Count == 0) return project;
        var copy = new XElement(project);
        foreach (var import in imports)
        {
            var written = ((string)import.Attribute("Project")!).Replace("$(MSBuildThisFileDirectory)", "").Replace("$(MSBuildProjectDirectory)\\", "").Replace("$(MSBuildProjectDirectory)", "");
            if (written.Contains("$(")) continue;
            var file = Path.GetFullPath(Path.Combine(directory, written.Replace('\\', Path.DirectorySeparatorChar)));
            if (!File.Exists(file)) continue;
            XElement items;
            try { items = XDocument.Load(file).Root!; }
            catch (System.Xml.XmlException) { continue; }
            var folder = Path.GetRelativePath(directory, Path.GetDirectoryName(file)!).Replace('/', '\\');
            var prefix = folder == "." ? "" : folder + "\\";
            foreach (var group in items.Elements().Where(e => e.Name.LocalName == "ItemGroup"))
            {
                var moved = new XElement(project.Name.Namespace + "ItemGroup", group.Attributes());
                foreach (var item in group.Elements())
                {
                    var element = new XElement(project.Name.Namespace + item.Name.LocalName, item.Attributes(), item.Nodes());
                    foreach (var attribute in new[] { "Include", "Exclude", "Remove" }.Select(a => element.Attribute(a)).OfType<XAttribute>())
                        attribute.Value = attribute.Value.Replace("$(MSBuildThisFileDirectory)", prefix);
                    moved.Add(element);
                }
                copy.Add(moved);
            }
        }
        return copy;
    }

    /// <summary>Why .NET does not run an assembly of a kind (null: it does).</summary>
    public static string? NotLoaded(ImageKind kind) => kind switch
    {
        ImageKind.Native => "a native DLL, not a .NET assembly",
        ImageKind.Mixed => "a mixed-mode assembly (C++/CLI's /clr: native code with .NET Framework's IL): .NET does not load one built for .NET Framework, and no system but Windows loads any (it is to be rebuilt with /clr:netcore, for Windows only)",
        ImageKind.PureCpp => "a C++/CLI /clr:pure assembly (IL with Visual C++'s runtime in it): .NET does not support /clr:pure",
        _ => null,
    };
}
