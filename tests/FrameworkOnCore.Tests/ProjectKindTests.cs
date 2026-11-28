using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FrameworkOnCore.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FrameworkOnCore.Tests;

/// <summary>
/// Projects that are neither C# nor Visual Basic, as applications of the .NET Framework era have them beside their web
/// project, and what the conversion and the analysis make of each (ProjectKinds):
/// <list type="bullet">
/// <item>F# (.fsproj): converted, an SDK-style F# project of net10.0 with the original's compile order and the one
/// FSharp.Core every project has; the converted C# library that calls it builds. The analysis does not compile F#: it
/// compiles the projects referencing it against the assembly its build made, and reads that one as a DLL.</item>
/// <item>C++ (.vcxproj): C++/CLI's /clr:safe assembly (IL only) referenced from the deployed site as it is; a mixed-mode one
/// (/clr) or /clr:pure not (.NET does not load it); native C++ no reference at all.</item>
/// <item>Build tooling (.sqlproj, .wixproj): left out, told what it is (not "the code using it is stubbed").</item>
/// <item>A shared project (.projitems): its items compiled by the project importing it, as MSBuild has them.</item>
/// <item>An F# web project, a web site without a project file: told, nothing converted.</item>
/// </list>
/// </summary>
public sealed class ProjectKindTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("foc-kinds").FullName;

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    const string Ns = "http://schemas.microsoft.com/developer/msbuild/2003";

    static void Put(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text, new UTF8Encoding(true));
    }

    // A .NET Framework assembly compiled from C# (mscorlib's types only), at a path.
    static void Assembly(string file, string name, string source)
    {
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(ReferencePacks.Framework()["mscorlib"])], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var stream = File.Create(file);
        Assert.True(compilation.Emit(stream).Success);
    }

    // The assembly made a mixed-mode one by its header (the CLI header's ILONLY flag cleared, as C++/CLI's /clr leaves it).
    static void MakeMixed(string file)
    {
        var bytes = File.ReadAllBytes(file);
        int offset;
        using (var pe = new PEReader(new MemoryStream(bytes))) offset = pe.PEHeaders.CorHeaderStartOffset;
        // (IMAGE_COR20_HEADER: cb, major, minor, the metadata's directory, then Flags)
        var flags = BitConverter.ToUInt32(bytes, offset + 16) & ~(uint)CorFlags.ILOnly;
        BitConverter.GetBytes(flags).CopyTo(bytes, offset + 16);
        File.WriteAllBytes(file, bytes);
    }

    static (int Exit, string Output) Run(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(600_000)) { process.Kill(true); throw new TimeoutException(string.Join(' ', arguments)); }
        return (process.ExitCode, output.Result + error);
    }

    string FakeRuntime()
    {
        var runtime = Path.Combine(root, "_runtime");
        Directory.CreateDirectory(Path.Combine(runtime, "_feed"));
        var version = Regex.Match(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules", "packages.json")), "\"frameworkOnCoreVersion\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
        File.WriteAllBytes(Path.Combine(runtime, "_feed", $"FrameworkOnCore.Web.{version}.nupkg"), new byte[] { 0x50, 0x4B, 0x05, 0x06 }.Concat(new byte[18]).ToArray());
        return runtime;
    }

    (int Exit, string Output, string Report) Convert(string project, string output, params string[] more)
    {
        var (exit, text) = Run(root, new[] { Path.Combine(AppContext.BaseDirectory, "FrameworkOnCore.Converter.dll"), project, "--out", output, "--runtime", FakeRuntime(), "--no-build", "--deploy", "none" }.Concat(more).ToArray());
        var report = Path.Combine(output, "CONVERSION-REPORT.md");
        return (exit, text, File.Exists(report) ? File.ReadAllText(report) : "");
    }

    static string OldProject(string name, string guid, string body, bool web = false, string language = "CSharp") => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="{Ns}">
          <PropertyGroup>
            <Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration>
            <Platform Condition=" '$(Platform)' == '' ">AnyCPU</Platform>
            <ProjectGuid>{"{"}{guid}{"}"}</ProjectGuid>
            {(web ? "<ProjectTypeGuids>{349c5851-65df-11da-9384-00065b846f21};{fae04ec0-301f-11d3-bf4b-00c04f79efbc}</ProjectTypeGuids>" : "")}
            <OutputType>Library</OutputType>
            <AssemblyName>{name}</AssemblyName>
            <RootNamespace>{name}</RootNamespace>
            <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
            <OutputPath>bin\</OutputPath>
          </PropertyGroup>
          {body}
          <Import Project="$(MSBuildToolsPath)\Microsoft.{language}.targets" />
        </Project>
        """;

    // The web project (Web\App.csproj: a page's code, more of it in body).
    string Web(string repo, string body)
    {
        Put(Path.Combine(repo, "Web", "Web.config"), "<configuration />");
        Put(Path.Combine(repo, "Web", "A.cs"), "namespace App { public class A { } }\n");
        var project = Path.Combine(repo, "Web", "App.csproj");
        Put(project, OldProject("App", "11111111-1111-1111-1111-111111111111",
            $"""<ItemGroup><Reference Include="System" /><Reference Include="System.Web" /><Content Include="Web.config" /><Compile Include="A.cs" /></ItemGroup>{body}""", web: true));
        return project;
    }

    // ---- F#

    // An old-style F# library as Visual Studio 2015 wrote one: FSharp.Core from the F# installation's Reference Assemblies
    // (outside the repository), its files in an order that is not the alphabet's (Zeta defines what Alpha uses).
    static void FSharpLibrary(string repo)
    {
        Put(Path.Combine(repo, "FsLib", "FsLib.fsproj"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="14.0" DefaultTargets="Build" xmlns="{Ns}">
              <PropertyGroup>
                <Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration>
                <Platform Condition=" '$(Platform)' == '' ">AnyCPU</Platform>
                <ProjectGuid>{"{"}66666666-6666-6666-6666-666666666666{"}"}</ProjectGuid>
                <OutputType>Library</OutputType>
                <RootNamespace>FsLib</RootNamespace>
                <AssemblyName>FsLib</AssemblyName>
                <TargetFrameworkVersion>v4.6.1</TargetFrameworkVersion>
                <TargetFSharpCoreVersion>4.4.0.0</TargetFSharpCoreVersion>
                <Name>FsLib</Name>
              </PropertyGroup>
              <PropertyGroup Condition=" '$(Configuration)|$(Platform)' == 'Release|AnyCPU' ">
                <Optimize>true</Optimize>
                <Tailcalls>true</Tailcalls>
                <OutputPath>bin\Release\</OutputPath>
                <DefineConstants>TRACE;FSLIB_RELEASE</DefineConstants>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="mscorlib" />
                <Reference Include="FSharp.Core, Version=$(TargetFSharpCoreVersion), Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a">
                  <Private>True</Private>
                  <HintPath>$(MSBuildProgramFiles32)\Reference Assemblies\Microsoft\FSharp\.NETFramework\v4.0\$(TargetFSharpCoreVersion)\FSharp.Core.dll</HintPath>
                </Reference>
                <Reference Include="System" />
                <Reference Include="System.Core" />
              </ItemGroup>
              <ItemGroup>
                <Compile Include="Zeta.fs" />
                <Compile Include="Alpha.fs" />
              </ItemGroup>
              <Import Project="$(MSBuildExtensionsPath32)\..\Microsoft SDKs\F#\4.0\Framework\v4.0\Microsoft.FSharp.Targets" Condition="Exists('$(MSBuildExtensionsPath32)\..\Microsoft SDKs\F#\4.0\Framework\v4.0\Microsoft.FSharp.Targets')" />
            </Project>
            """);
        Put(Path.Combine(repo, "FsLib", "Zeta.fs"), "namespace FsLib\r\n\r\ntype Person = { Name : string }\r\n");
        Put(Path.Combine(repo, "FsLib", "Alpha.fs"), "module FsLib.Alpha\r\n\r\nlet hello (name : string) =\r\n    let person : Person = { Name = name }\r\n#if FSLIB_RELEASE\r\n    \"hello \" + person.Name\r\n#else\r\n    failwith \"not the configuration built\"\r\n#endif\r\n");
    }

    // The web project, a C# library calling the F# one (FSharp.Core 4.7.2 of packages.config too, as a C# project using F#'s types has it).
    string WithFSharp(string repo)
    {
        FSharpLibrary(repo);
        Put(Path.Combine(repo, "Library", "Uses.cs"), "namespace Library { public class Uses { public string Say() { return FsLib.Alpha.hello(\"world\"); } } }\n");
        Put(Path.Combine(repo, "Library", "packages.config"), """<?xml version="1.0" encoding="utf-8"?><packages><package id="FSharp.Core" version="4.7.2" targetFramework="net48" /></packages>""");
        Put(Path.Combine(repo, "Library", "Library.csproj"), OldProject("Library", "22222222-2222-2222-2222-222222222222", """
            <ItemGroup><Reference Include="System" /><Reference Include="FSharp.Core"><HintPath>..\packages\FSharp.Core.4.7.2\lib\net45\FSharp.Core.dll</HintPath></Reference><Compile Include="Uses.cs" /></ItemGroup>
            <ItemGroup><ProjectReference Include="..\FsLib\FsLib.fsproj"><Project>{66666666-6666-6666-6666-666666666666}</Project><Name>FsLib</Name></ProjectReference></ItemGroup>
            """));
        return Web(repo, """<ItemGroup><ProjectReference Include="..\Library\Library.csproj" /></ItemGroup>""");
    }

    [Fact]
    public void An_FSharp_library_is_converted_in_its_compile_order_and_the_CSharp_library_calling_it_builds()
    {
        var repo = Path.Combine(root, "repo");
        var output = Path.Combine(root, "output");
        var (exit, text, report) = Convert(WithFSharp(repo), output);
        Assert.True(exit == 0, text);

        var fsproj = Path.Combine(output, "FsLib", "FsLib.fsproj");
        Assert.True(File.Exists(fsproj), text + report);
        var written = File.ReadAllText(fsproj);
        Assert.StartsWith("<Project Sdk=\"Microsoft.NET.Sdk\">", written);
        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", written);
        // (the original's order: Zeta defines what Alpha uses)
        Assert.True(written.IndexOf("Include=\"Zeta.fs\"", StringComparison.Ordinal) is var zeta and >= 0 && zeta < written.IndexOf("Include=\"Alpha.fs\"", StringComparison.Ordinal), written);
        Assert.Contains("<PackageReference Include=\"FSharp.Core\" Version=\"10.0.100\"", written);
        Assert.Contains("<DisableImplicitFSharpCoreReference>true</DisableImplicitFSharpCoreReference>", written);
        Assert.Contains("FSLIB_RELEASE", written);
        // The C# library: the F# project by ProjectReference, the same FSharp.Core.
        var library = File.ReadAllText(Path.Combine(output, "Library", "Library.csproj"));
        Assert.Contains(@"..\FsLib\FsLib.fsproj", library);
        Assert.Contains("<PackageReference Include=\"FSharp.Core\" Version=\"10.0.100\"", library);
        Assert.DoesNotContain("not converted", report);
        Assert.Contains("F# project: an SDK-style F# project of net10.0", report);

        // Built (the C# library and through it the F# one: the shims and the feed are the conversion's, not needed here).
        var (built, log) = Run(Path.Combine(output, "Library"), "build", "Library.csproj", "-c", "Release", "-nologo", "-p:RestoreAdditionalProjectSources=");
        Assert.True(built == 0, log);
        Assert.True(File.Exists(Directory.EnumerateFiles(Path.Combine(output, "Library", "bin"), "FsLib.dll", SearchOption.AllDirectories).FirstOrDefault()), log);
    }

    [Fact]
    public void The_analysis_compiles_against_the_FSharp_librarys_built_assembly_and_reads_it()
    {
        var repo = Path.Combine(root, "repo");
        var web = WithFSharp(repo);
        // Not built: told, its project skipped as F#.
        var loader = new ProjectLoader(repo, "Release");
        var fsharp = loader.Load(web).References.Single().References.Single();
        Assert.Equal("F#", fsharp.Language);
        Assert.Null(fsharp.Output);
        Assert.Contains("not built", fsharp.Skipped);
        Assert.Contains(loader.Warnings, w => w.Contains("FsLib") && w.Contains("not built"));

        // Built (its assembly where the original's Release build put it, bin\Release): compiled against, read as a DLL.
        Assembly(Path.Combine(repo, "FsLib", "bin", "Release", "FsLib.dll"), "FsLib", "namespace FsLib { public static class Alpha { public static string hello(string name) { return System.String.Concat(\"hello \", name); } } }");
        var built = new ProjectLoader(repo, "Release").Load(web).References.Single().References.Single();
        Assert.Equal(Path.Combine(repo, "FsLib", "bin", "Release", "FsLib.dll"), built.Output);
        var analysis = new ApiAnalyzer(new TargetApis([("in-box", ReferencePacks.NetCoreApp())]), Catalog.Default()).Analyze(web, repo, "Release");
        Assert.Equal(0, analysis.Projects.Single(p => p.Name == "Library").Unresolved);
        Assert.Equal("F#", analysis.Projects.Single(p => p.Name == "FsLib").Language);
        Assert.Contains(analysis.Binaries, b => b.File.EndsWith("FsLib.dll", StringComparison.OrdinalIgnoreCase) && b.Skipped == null);
        Assert.Contains(analysis.Apis, a => a.Id == "M:System.String.Concat(System.String,System.String)~System.String" && a.Binaries != null);
    }

    // ---- C++

    static void CppProject(string repo, string clr)
    {
        Put(Path.Combine(repo, "Interop", "Interop.vcxproj"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Project DefaultTargets="Build" ToolsVersion="15.0" xmlns="{Ns}">
              <ItemGroup Label="ProjectConfigurations">
                <ProjectConfiguration Include="Debug|Win32"><Configuration>Debug</Configuration><Platform>Win32</Platform></ProjectConfiguration>
                <ProjectConfiguration Include="Release|Win32"><Configuration>Release</Configuration><Platform>Win32</Platform></ProjectConfiguration>
              </ItemGroup>
              <PropertyGroup Label="Globals"><ProjectGuid>{"{"}77777777-7777-7777-7777-777777777777{"}"}</ProjectGuid><Keyword>ManagedCProj</Keyword><RootNamespace>Interop</RootNamespace></PropertyGroup>
              <PropertyGroup Condition="'$(Configuration)|$(Platform)'=='Debug|Win32'" Label="Configuration"><ConfigurationType>DynamicLibrary</ConfigurationType><CLRSupport>true</CLRSupport></PropertyGroup>
              <PropertyGroup Condition="'$(Configuration)|$(Platform)'=='Release|Win32'" Label="Configuration"><ConfigurationType>DynamicLibrary</ConfigurationType><CLRSupport>{clr}</CLRSupport></PropertyGroup>
              <ItemGroup><ClCompile Include="Interop.cpp" /></ItemGroup>
            </Project>
            """);
    }

    [Theory]
    [InlineData("Safe", false, true, "IL only, which .NET loads: referenced as it is")]
    [InlineData("true", true, false, "mixed-mode assembly")]
    [InlineData("false", false, false, "without CLR support: a native DLL")]
    public void A_CPlusPlus_project_is_referenced_from_the_deployed_site_where_NET_loads_it(string clr, bool mixed, bool referenced, string told)
    {
        var repo = Path.Combine(root, "repo");
        var output = Path.Combine(root, "output");
        CppProject(repo, clr);
        var web = Web(repo, """<ItemGroup><ProjectReference Include="..\Interop\Interop.vcxproj"><Project>{77777777-7777-7777-7777-777777777777}</Project></ProjectReference></ItemGroup>""");
        var site = Path.Combine(root, "site");
        Put(Path.Combine(site, "Web.config"), "<configuration />");
        Assembly(Path.Combine(site, "bin", "Interop.dll"), "Interop", "namespace Interop { public class Native { public static int Add(int a, int b) { return a + b; } } }");
        if (mixed) MakeMixed(Path.Combine(site, "bin", "Interop.dll"));
        Assembly(Path.Combine(site, "bin", "App.dll"), "App", "namespace App { }");

        var (exit, text, report) = Convert(web, output, "--site", site);
        Assert.True(exit == 0, text);
        Assert.Contains(told, report);
        var converted = File.ReadAllText(Path.Combine(output, "Web", "App.csproj"));
        Assert.Equal(referenced, converted.Contains(@"Include=""Interop"""));
        Assert.DoesNotContain("Interop.vcxproj", converted);
        Assert.DoesNotContain("only C# and Visual Basic", report);

        // The analysis: the C++/CLI project told as such (its CLRSupport), nothing compiled of it.
        var input = new ProjectLoader(repo, "Release").Load(web).References.Single();
        Assert.Equal("C++", input.Language);
        Assert.Contains(clr == "false" ? "native DLL" : $"C++/CLI project ({(clr == "Safe" ? "Safe" : "Mixed")})", input.Skipped);
    }

    [Fact]
    public void What_an_assembly_is_is_read_from_its_header()
    {
        var il = Path.Combine(root, "il", "Il.dll");
        Assembly(il, "Il", "namespace Il { public class C { } }");
        Assert.Equal(ImageKind.ILOnly, ProjectKinds.ImageOf(il));
        var mixed = Path.Combine(root, "mixed", "Il.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(mixed)!);
        File.Copy(il, mixed);
        MakeMixed(mixed);
        Assert.Equal(ImageKind.Mixed, ProjectKinds.ImageOf(mixed));
        // (/clr:pure: IL calling into Visual C++'s runtime)
        var pure = Path.Combine(root, "pure", "Pure.dll");
        Assembly(pure, "Pure", "namespace Pure { public static class C { [System.Runtime.InteropServices.DllImport(\"msvcr120.dll\")] public static extern int puts(string s); } }");
        Assert.Equal(ImageKind.PureCpp, ProjectKinds.ImageOf(pure));
        var native = Path.Combine(root, "native.dll");
        File.WriteAllBytes(native, File.ReadAllBytes(il).Take(64).ToArray());
        Assert.Null(ProjectKinds.ImageOf(native));
        if (OperatingSystem.IsWindows()) Assert.Equal(ImageKind.Native, ProjectKinds.ImageOf(Path.Combine(Environment.SystemDirectory, "kernel32.dll")));
    }

    [Theory]
    [InlineData("Release", "Safe", ClrSupport.Safe)]
    [InlineData("Debug", "Safe", ClrSupport.Mixed)]
    [InlineData("Release", "Pure", ClrSupport.Pure)]
    [InlineData("Release", "NetCore", ClrSupport.NetCore)]
    [InlineData("Release", "false", ClrSupport.Native)]
    public void A_CPlusPlus_projects_CLR_support_is_its_configurations(string configuration, string release, ClrSupport expected)
    {
        CppProject(root, release);
        Assert.Equal(expected, ProjectKinds.ClrSupportOf(Path.Combine(root, "Interop", "Interop.vcxproj"), configuration));
    }

    // ---- build tooling, shared projects

    [Fact]
    public void Build_tooling_a_project_references_is_left_out_and_told_what_it_is()
    {
        var repo = Path.Combine(root, "repo");
        var output = Path.Combine(root, "output");
        Put(Path.Combine(repo, "Db", "Db.sqlproj"), $"""<Project DefaultTargets="Build" ToolsVersion="4.0" xmlns="{Ns}"><PropertyGroup><Name>Db</Name><DSP>Microsoft.Data.Tools.Schema.Sql.Sql130DatabaseSchemaProvider</DSP></PropertyGroup><ItemGroup><Build Include="Tables\Items.sql" /></ItemGroup></Project>""");
        Put(Path.Combine(repo, "Setup", "Setup.wixproj"), $"""<Project ToolsVersion="4.0" DefaultTargets="Build" xmlns="{Ns}"><PropertyGroup><OutputType>Package</OutputType></PropertyGroup></Project>""");
        var web = Web(repo, """<ItemGroup><ProjectReference Include="..\Db\Db.sqlproj"><ReferenceOutputAssembly>false</ReferenceOutputAssembly></ProjectReference><ProjectReference Include="..\Setup\Setup.wixproj" /></ItemGroup>""");
        var (exit, text, report) = Convert(web, output);
        Assert.True(exit == 0, text);
        Assert.Contains("Db.sqlproj: a SQL Server database project", report);
        Assert.Contains("Setup.wixproj: a WiX installer project", report);
        Assert.DoesNotContain("stubbed", report);
        var converted = File.ReadAllText(Path.Combine(output, "Web", "App.csproj"));
        Assert.DoesNotContain("sqlproj", converted);
        Assert.DoesNotContain("wixproj", converted);
        var loader = new ProjectLoader(repo, "Release");
        Assert.Empty(loader.Load(web).References);
        Assert.Contains(loader.Warnings, w => w.Contains("a WiX installer project"));
    }

    const string SharedItems = $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Project xmlns="{Ns}">
          <PropertyGroup><MSBuildAllProjects>$(MSBuildAllProjects);$(MSBuildThisFileFullPath)</MSBuildAllProjects><HasSharedItems>true</HasSharedItems><SharedGUID>88888888-8888-8888-8888-888888888888</SharedGUID></PropertyGroup>
          <PropertyGroup Label="Configuration"><Import_RootNamespace>Shared</Import_RootNamespace></PropertyGroup>
          <ItemGroup><Compile Include="$(MSBuildThisFileDirectory)Helper.cs" /><Compile Include="$(MSBuildThisFileDirectory)Models\Thing.cs" /></ItemGroup>
        </Project>
        """;

    static string Compiled(string project, bool original)
    {
        var arguments = new List<string> { "msbuild", project, "-nologo", "-getItem:Compile" };
        if (original) arguments.AddRange(["-p:Configuration=Release", "-p:Platform=AnyCPU"]);
        var (exit, json) = Run(Path.GetDirectoryName(project)!, arguments.ToArray());
        Assert.True(exit == 0, json);
        using var document = JsonDocument.Parse(json);
        return string.Join(" ", document.RootElement.GetProperty("Items").GetProperty("Compile").EnumerateArray()
            .Select(i => Path.GetFileName(i.GetProperty("FullPath").GetString()!)).Where(f => f != "Program.cs").Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_shared_projects_items_are_compiled_by_the_project_importing_it_as_MSBuild_has_them()
    {
        var repo = Path.Combine(root, "repo");
        var output = Path.Combine(root, "output");
        Put(Path.Combine(repo, "Shared", "Shared.projitems"), SharedItems);
        Put(Path.Combine(repo, "Shared", "Shared.shproj"), $"""<Project ToolsVersion="14.0" DefaultTargets="Build" xmlns="{Ns}"><Import Project="Shared.projitems" Label="Shared" /></Project>""");
        Put(Path.Combine(repo, "Shared", "Helper.cs"), "namespace Shared { public static class Helper { } }\n");
        Put(Path.Combine(repo, "Shared", "Models", "Thing.cs"), "namespace Shared { public class Thing { } }\n");
        var web = Web(repo, """<Import Project="..\Shared\Shared.projitems" Label="Shared" />""");
        var expected = Compiled(web, original: true);
        Assert.Equal("A.cs Helper.cs Thing.cs", expected);

        var input = new ProjectLoader(repo, "Release").Load(web);
        Assert.Equal(expected, string.Join(" ", input.Sources.Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase)));
        var (exit, text, _) = Convert(web, output);
        Assert.True(exit == 0, text);
        Assert.Equal(expected, Compiled(Path.Combine(output, "Web", "App.csproj"), original: false));
    }

    [Fact]
    public void Read_by_hand_a_project_has_the_items_of_the_shared_projects_it_imports()
    {
        Put(Path.Combine(root, "Shared", "Shared.projitems"), SharedItems);
        var project = Path.Combine(root, "Web", "App.csproj");
        var element = System.Xml.Linq.XElement.Parse($"""<Project xmlns="{Ns}"><ItemGroup><Compile Include="A.cs" /></ItemGroup><Import Project="..\Shared\Shared.projitems" Label="Shared" /></Project>""");
        var with = ProjectKinds.WithSharedItems(element, project);
        Assert.Equal(new[] { "A.cs", @"..\Shared\Helper.cs", @"..\Shared\Models\Thing.cs" },
            with.Descendants(System.Xml.Linq.XName.Get("Compile", Ns)).Select(c => (string)c.Attribute("Include")!).ToArray());
        // (none imported: the project itself)
        var without = System.Xml.Linq.XElement.Parse($"""<Project xmlns="{Ns}"><ItemGroup><Compile Include="A.cs" /></ItemGroup></Project>""");
        Assert.Same(without, ProjectKinds.WithSharedItems(without, project));
    }

    // ---- what is given as the web project

    [Fact]
    public void An_FSharp_web_project_and_a_web_site_without_a_project_file_are_told()
    {
        var repo = Path.Combine(root, "repo");
        FSharpLibrary(repo);
        var (exit, text, _) = Convert(Path.Combine(repo, "FsLib", "FsLib.fsproj"), Path.Combine(root, "o1"));
        Assert.Equal(2, exit);
        Assert.Contains("an F# web project", text);
        var site = Path.Combine(repo, "WebSite");
        Put(Path.Combine(site, "web.config"), "<configuration />");
        Put(Path.Combine(site, "Default.aspx"), "<%@ Page Language=\"C#\" CodeFile=\"Default.aspx.cs\" Inherits=\"_Default\" %>");
        (exit, text, _) = Convert(site, Path.Combine(root, "o2"));
        Assert.Equal(2, exit);
        Assert.Contains("a web site", text);
        Put(Path.Combine(repo, "Db", "Db.sqlproj"), $"""<Project xmlns="{Ns}" />""");
        (exit, text, _) = Convert(Path.Combine(repo, "Db", "Db.sqlproj"), Path.Combine(root, "o3"));
        Assert.Equal(2, exit);
        Assert.Contains("a SQL Server database project", text);
        Assert.Contains("not a web project", text);
    }

    // ---- the original's build

    [Fact]
    public void The_originals_build_builds_FSharp_and_CPlusPlus_projects_and_leaves_the_tooling()
    {
        var solution = Path.Combine(root, "App.sln");
        File.WriteAllText(solution, "\r\nMicrosoft Visual Studio Solution File, Format Version 12.00\r\n" +
            "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"App\", \"Web\\App.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\r\nEndProject\r\n" +
            "Project(\"{F2A71F9B-5D33-465A-A702-920D77279786}\") = \"FsLib\", \"FsLib\\FsLib.fsproj\", \"{66666666-6666-6666-6666-666666666666}\"\r\nEndProject\r\n" +
            "Project(\"{8BC9CEB8-8B4A-11D0-8D11-00A0C91BC942}\") = \"Interop\", \"Interop\\Interop.vcxproj\", \"{77777777-7777-7777-7777-777777777777}\"\r\nEndProject\r\n" +
            "Project(\"{00D1A9C2-B5F0-4AF3-8072-F6C62B433612}\") = \"Db\", \"Db\\Db.sqlproj\", \"{99999999-9999-9999-9999-999999999999}\"\r\nEndProject\r\n" +
            "Global\r\n\tGlobalSection(ProjectConfigurationPlatforms) = postSolution\r\n" +
            "\t\t{77777777-7777-7777-7777-777777777777}.Release|Any CPU.ActiveCfg = Release|Win32\r\n\t\t{77777777-7777-7777-7777-777777777777}.Release|Any CPU.Build.0 = Release|Win32\r\n" +
            "\t\t{77777777-7777-7777-7777-777777777777}.Release|x64.ActiveCfg = Release|x64\r\n" +
            "\tEndGlobalSection\r\nEndGlobal\r\n");
        var text = File.ReadAllText(solution);
        Assert.Equal("Win32", FrameworkOnCore.Converter.OriginalBuild.CppPlatform(text, Path.Combine(root, "Interop", "Interop.vcxproj"), "{77777777-7777-7777-7777-777777777777}", "Release"));
        Assert.Null(FrameworkOnCore.Converter.OriginalBuild.CppPlatform(text, Path.Combine(root, "FsLib", "FsLib.fsproj"), "{66666666-6666-6666-6666-666666666666}", "Release"));
        var others = FrameworkOnCore.Converter.OriginalBuild.Others(solution);
        Assert.Equal(new[] { "Db.sqlproj" }, others.Select(o => Path.GetFileName(o.Path)).ToArray());
    }
}
