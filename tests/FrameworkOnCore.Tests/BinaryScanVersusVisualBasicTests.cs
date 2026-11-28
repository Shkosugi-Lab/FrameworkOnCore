using System.Text;
using FrameworkOnCore.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using VBSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace FrameworkOnCore.Tests;

/// <summary>
/// BinaryScanVersusSourceTests for code Visual Basic compiled: the DLL's reading (BinaryScanner) and the sources' reading
/// (UsageCollector) of the same code held to each other and to Roslyn. Visual Basic's compiler writes what the source does
/// not name: its runtime's helpers (Microsoft.VisualBasic.CompilerServices: Conversions, Operators.CompareString,
/// ProjectData, Utils.CopyArray, NewLateBinding), a WithEvents field's property and its handlers' AddHandler, the My
/// namespace's types (its My template), attributes. And the source names what the DLL does not: a late-bound call's member
/// (a string in the DLL). Held:
/// <list type="bullet">
/// <item>the sweep: one method a public member of .NET Framework's assemblies (as Visual Basic calls it: a default property,
/// a property with parameters, an event by AddHandler), the member's id in both readings; every id the DLL's reading gives is
/// a member of .NET Framework's;</item>
/// <item>the constructs: what the DLL references and the sources do not is the compiler's own (its helpers, which .NET's
/// Microsoft.VisualBasic.Core has; its attributes), and nothing the source uses is missing from the DLL's but a late-bound
/// call's member; the My template's references are its own types' (not the application's: not read from a DLL).</item>
/// </list>
/// </summary>
public sealed class BinaryScanVersusVisualBasicTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("foc-scanvb").FullName;

    public void Dispose()
    {
        try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static readonly SymbolDisplayFormat Written = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    static string Vb(ITypeSymbol type) => SymbolDisplay.ToDisplayString(type, Written);

    static readonly Dictionary<string, string> Binary = new()
    {
        ["op_Addition"] = "+", ["op_Subtraction"] = "-", ["op_Multiply"] = "*", ["op_Division"] = "/", ["op_Modulus"] = "Mod",
        ["op_Equality"] = "=", ["op_Inequality"] = "<>", ["op_LessThan"] = "<", ["op_GreaterThan"] = ">", ["op_LessThanOrEqual"] = "<=", ["op_GreaterThanOrEqual"] = ">=",
        ["op_BitwiseAnd"] = "And", ["op_BitwiseOr"] = "Or", ["op_ExclusiveOr"] = "Xor",
    };
    static readonly Dictionary<string, string> Unary = new() { ["op_UnaryNegation"] = "-", ["op_UnaryPlus"] = "+", ["op_OnesComplement"] = "Not" };

    static string Value(ITypeSymbol type) => $"CType(Nothing, {Vb(type)})";

    // The statements of a method that names the member once, as Visual Basic writes it (null: not one this writes).
    static List<string>? Use(ISymbol member, INamedTypeSymbol type, Compilation compilation)
    {
        var lines = new List<string>();
        var typeName = Vb(type);
        string Receiver()
        {
            if (member.IsStatic) return typeName;
            lines.Add($"Dim r As {typeName} = Nothing");
            return "r";
        }
        string Arguments(IEnumerable<IParameterSymbol> parameters)
        {
            var arguments = new List<string>();
            foreach (var p in parameters)
            {
                lines.Add($"Dim a{p.Ordinal} As {Vb(p.Type)} = Nothing");
                arguments.Add("a" + p.Ordinal);
            }
            return string.Join(", ", arguments);
        }
        switch (member)
        {
            case IMethodSymbol { MethodKind: MethodKind.Constructor } m when !type.IsAbstract && !type.IsStatic && !type.IsValueType:
                { var a = Arguments(m.Parameters); lines.Add($"Dim v = New {typeName}({a})"); }
                break;
            case IMethodSymbol { MethodKind: MethodKind.Ordinary, IsVararg: false } m:
                {
                    var constructed = m.Arity > 0 ? m.Construct(m.TypeParameters.Select(p => BinaryScanVersusSourceTests.Argument(p, compilation)).ToArray()) : m;
                    var receiver = Receiver();
                    var a = Arguments(constructed.Parameters);
                    var typeArguments = m.Arity > 0 ? "(Of " + string.Join(", ", constructed.TypeArguments.Select(Vb)) + ")" : "";
                    lines.Add($"Call {receiver}.[{m.Name}]{typeArguments}({a})");
                }
                break;
            case IMethodSymbol { MethodKind: MethodKind.Conversion } m:
                lines.Add($"Dim v = CType({Value(m.Parameters[0].Type)}, {Vb(m.ReturnType)})");
                break;
            case IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator, Parameters.Length: 2 } m when Binary.TryGetValue(m.Name, out var op):
                lines.Add($"Dim v = {Value(m.Parameters[0].Type)} {op} {Value(m.Parameters[1].Type)}");
                break;
            case IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator, Parameters.Length: 1 } m when Unary.TryGetValue(m.Name, out var op):
                lines.Add($"Dim v = {op} {Value(m.Parameters[0].Type)}");
                break;
            // A property with parameters, an indexer or not: by its name (r.Item(0), r.Chars(0)), as Visual Basic calls both.
            case IPropertySymbol p when p.GetMethod is { DeclaredAccessibility: Accessibility.Public }:
                { var receiver = Receiver(); var a = p.Parameters.Length > 0 ? "(" + Arguments(p.Parameters) + ")" : ""; lines.Add($"Dim v = {receiver}.[{p.Name}]{a}"); }
                break;
            case IPropertySymbol p when p.SetMethod is { DeclaredAccessibility: Accessibility.Public }:
                { var receiver = Receiver(); var a = p.Parameters.Length > 0 ? "(" + Arguments(p.Parameters) + ")" : ""; lines.Add($"{receiver}.[{p.Name}]{a} = {Value(p.Type)}"); }
                break;
            case IFieldSymbol { IsConst: false } f:
                lines.Add($"Dim v = {Receiver()}.[{f.Name}]");
                break;
            case IEventSymbol e when e.AddMethod is { DeclaredAccessibility: Accessibility.Public }:
                lines.Add($"AddHandler {Receiver()}.[{e.Name}], Nothing");
                break;
            default:
                return null;
        }
        return lines;
    }

    static VisualBasicCompilation Empty(IReadOnlyDictionary<string, string> framework, out List<MetadataReference> references, OptionStrict strict = OptionStrict.On, string? myType = null, string rootNamespace = "")
    {
        // (System.EnterpriseServices' Wrapper and Thunk are native: no assemblies)
        references = framework.Where(f => !f.Key.StartsWith("System.EnterpriseServices.", StringComparison.OrdinalIgnoreCase)).Select(f => (MetadataReference)MetadataReference.CreateFromFile(f.Value)).ToList();
        var options = new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optionStrict: strict, optionInfer: true, optionExplicit: true, concurrentBuild: true,
            rootNamespace: rootNamespace, globalImports: new[] { "System", "Microsoft.VisualBasic" }.Select(GlobalImport.Parse));
        return VisualBasicCompilation.Create("Uses", [], references, options);
    }

    static VisualBasicParseOptions Parse(string? myType = null) =>
        new(LanguageVersion.Latest, DocumentationMode.None, preprocessorSymbols: myType != null ? [new("_MyType", myType)] : []);

    [Theory]
    [InlineData("mscorlib")]
    [InlineData("System")]
    [InlineData("System.Core")]
    [InlineData("System.Web")]
    [InlineData("System.Data")]
    [InlineData("System.Xml")]
    [InlineData("System.Drawing")]
    [InlineData("System.Configuration")]
    [InlineData("Microsoft.VisualBasic")]
    public void A_member_Visual_Basic_calls_has_the_same_id_read_from_a_DLL_as_from_a_source(string assemblyName)
    {
        var framework = ReferencePacks.Framework();
        var empty = Empty(framework, out var references);
        var assembly = (IAssemblySymbol)empty.GetAssemblyOrModuleSymbol(references.First(r => Path.GetFileNameWithoutExtension(r.Display!).Equals(assemblyName, StringComparison.OrdinalIgnoreCase)))!;

        Microsoft.CodeAnalysis.CSharp.CSharpCompilation? csharp = null;
        var uses = new List<(string Id, List<string> Lines)>();
        foreach (var definition in BinaryScanVersusSourceTests.Types(assembly.GlobalNamespace))
        {
            if (definition.TypeKind is TypeKind.Delegate or TypeKind.Enum) continue;
            INamedTypeSymbol type;
            try { type = BinaryScanVersusSourceTests.Constructed(definition, empty); } catch (InvalidOperationException) { continue; }
            foreach (var member in type.GetMembers().Where(m => m.DeclaredAccessibility == Accessibility.Public))
            {
                if (member is IMethodSymbol { AssociatedSymbol: not null }) continue;
                if (member.IsOverride) continue;
                // An operator, a conversion of the language's own types (String, Decimal, Date): the compiler's own.
                if (member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion } && type.SpecialType != SpecialType.None) continue;
                if (member.GetAttributes().Any(a => a.AttributeClass?.Name == "ConditionalAttribute") || member is { Name: "ReferenceEquals", ContainingType.SpecialType: SpecialType.System_Object }) continue;
                // The compiler's own: AscW is a conversion (no call); Information's IsNumeric, TypeName, SystemTypeName,
                // VbTypeName and Interaction's CallByName it calls as CompilerServices.Versioned's (the DLL's reading has those:
                // both are .NET's, of one status; left as they are, a C# DLL's call of Versioned's is Versioned's).
                if (member is { Name: "AscW", ContainingType.Name: "Strings" } ||
                    member is { Name: "IsNumeric" or "TypeName" or "SystemTypeName" or "VbTypeName", ContainingType.Name: "Information" } ||
                    member is { Name: "CallByName", ContainingType.Name: "Interaction" }) continue;
                if (Use(member, type, empty) is not { } lines) continue;
                var id = CSharpId(member.OriginalDefinition);
                if (id != null) uses.Add((id, lines));
            }
        }
        Assert.True(uses.Count > 100, $"{assemblyName}: {uses.Count} members");

        // The member's id as C# has it (the original to compare with): Roslyn's of a Visual Basic symbol with a tuple in its
        // signature is "System." (no member's); the same member's of a C# compilation of the same assemblies.
        string? CSharpId(ISymbol member)
        {
            var id = DocumentationCommentId.CreateDeclarationId(member);
            if (id == null || !System.Text.RegularExpressions.Regex.IsMatch(id, @"System\.(?=[,)}\]@*~]|$)")) return id;
            csharp ??= Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Ids", [], references);
            var containing = csharp.GetTypeByMetadataName(member.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted).WithGenericsOptions(SymbolDisplayGenericsOptions.None)) + (member.ContainingType.Arity > 0 ? "`" + member.ContainingType.Arity : ""));
            var same = containing?.GetMembers(member.MetadataName).Where(m => m is IMethodSymbol cm && member is IMethodSymbol vm
                ? cm.Arity == vm.Arity && cm.Parameters.Length == vm.Parameters.Length : m.Kind == member.Kind).ToList();
            return same is { Count: 1 } ? DocumentationCommentId.CreateDeclarationId(same[0]) : null;
        }

        VisualBasicCompilation compilation;
        SyntaxTree tree;
        var file = Path.Combine(root, "Uses.vb");
        for (var round = 0; ; round++)
        {
            var source = new StringBuilder("Option Strict On\nModule Uses\n");
            var starts = new List<(int Line, int Index)>();
            var line = 2;
            for (var i = 0; i < uses.Count; i++)
            {
                starts.Add((line, i));
                source.Append("Sub M").Append(i).Append("()\n");
                foreach (var l in uses[i].Lines) source.Append(l).Append('\n');
                source.Append("End Sub\n");
                line += uses[i].Lines.Count + 2;
            }
            source.Append("End Module\n");
            tree = VisualBasicSyntaxTree.ParseText(source.ToString(), Parse(), file);
            compilation = empty.AddSyntaxTrees(tree);
            int MethodOf(int l) => starts.LastOrDefault(s => s.Line <= l, (Line: -1, Index: -1)).Index;
            var failed = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => MethodOf(d.Location.GetLineSpan().StartLinePosition.Line)).Where(i => i >= 0).ToHashSet();
            if (failed.Count == 0) break;
            Assert.True(round < 6, $"{assemblyName}: errors left after {round} rounds: " + string.Join("\n", compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Take(5)));
            uses = uses.Where((_, i) => !failed.Contains(i)).ToList();
        }
        var dll = Path.Combine(root, "Uses.dll");
        using (var stream = File.Create(dll))
        {
            var emitted = compilation.Emit(stream);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5)));
        }

        var fromSource = new UsageSink(root);
        new UsageCollector(compilation, tree, "Uses", _ => true, _ => "dll", fromSource).Run();
        var fromBinary = new UsageSink(root);
        BinaryScanner.Scan(dll, framework.ContainsKey, fromBinary, id => DocumentationCommentId.GetFirstSymbolForDeclarationId(id, empty) != null);

        var model = compilation.GetSemanticModel(tree);
        var methods = tree.GetRoot().DescendantNodes().OfType<VBSyntax.MethodBlockSyntax>().ToDictionary(m => ((VBSyntax.MethodStatementSyntax)m.BlockStatement).Identifier.Text);
        bool Names(int index, string id) => methods["M" + index].DescendantNodes().Any(n =>
            model.GetSymbolInfo(n).Symbol is { } symbol &&
            DocumentationCommentId.CreateDeclarationId(symbol is IMethodSymbol method ? (method.ReducedFrom ?? method).OriginalDefinition : symbol.OriginalDefinition) == id);

        var problems = new List<string>();
        var held = 0;
        for (var i = 0; i < uses.Count; i++)
        {
            var (id, lines) = uses[i];
            var source = fromSource.Apis.ContainsKey(id) || id.Contains(".op_", StringComparison.Ordinal);
            var binary = fromBinary.Apis.ContainsKey(id);
            if (source && binary) { held++; continue; }
            if (!Names(i, id)) continue;
            problems.Add($"{id}: {(source ? "" : "not in the sources' reading; ")}{(binary ? "" : "not in the DLL's reading")}   [{string.Join(" : ", lines)}]");
        }
        var unknown = fromBinary.Apis.Keys.Where(id => DocumentationCommentId.GetFirstSymbolForDeclarationId(id, empty) == null).ToList();
        problems.AddRange(unknown.Select(id => $"{id}: the DLL's reading gives it; no member of .NET Framework has the id"));

        if (Environment.GetEnvironmentVariable("FOC_SCAN_TELL") is { } tell) File.WriteAllLines(Path.Combine(tell, "vb-" + assemblyName + ".txt"), problems.Prepend($"{assemblyName}: {uses.Count} members, {held} held"));
        Assert.True(problems.Count == 0, $"{assemblyName}: {problems.Count} of {uses.Count}\n" + string.Join("\n", problems.Take(60)));
        Assert.True(held > uses.Count * 9 / 10, $"{assemblyName}: {held} of {uses.Count} held");
    }

    // ---- the constructs only Visual Basic's compiler writes

    const string Constructs = """
        Imports System.Data

        Public Class Page1
            Inherits System.Web.UI.Page

            Private WithEvents Save As System.Web.UI.WebControls.Button

            Sub Save_Click(sender As Object, e As EventArgs) Handles Save.Click
            End Sub

            Function LateBound(o As Object) As Object
                Return o.Append("x")
            End Function

            Function Helpers(o As Object, s As String, a() As Integer) As String
                Dim n As Integer = CInt(o)
                If s = "x" Then n += 1
                ReDim Preserve a(10)
                Try
                    n = n \ a.Length
                Catch ex As Exception
                End Try
                Return CStr(o) & Left(s, 1) & o & Now
            End Function

            Function Defaults(t As DataTable) As Object
                Return t.Rows(0)("Name")
            End Function

            Function RequestDefault() As String
                Return Request("q")
            End Function

            Function Optionals() As String()
                Return Split("a b")
            End Function

            Function SharedThroughAnInstance(s As String) As String
                Return s.Format("{0}", 1)
            End Function

            Function UsesMy() As String
                Return My.Computer.FileSystem.CurrentDirectory & My.User.Name
            End Function
        End Class
        """;

    // The compiler's own, which no source names: its runtime's helpers (CompilerServices), the attributes it puts on what it
    // generates and on the assembly, and the calls it makes of itself (C#'s compiler makes them too): a constructor's call of
    // its base's (Page's), the delegate Handles makes (EventHandler's), String.Concat of &.
    static bool CompilersOwn(string id) =>
        id.Contains(":Microsoft.VisualBasic.CompilerServices.", StringComparison.Ordinal) ||
        new[]
        {
            "M:System.Runtime.CompilerServices.CompilerGeneratedAttribute.#ctor", "M:System.Runtime.CompilerServices.AccessedThroughPropertyAttribute.#ctor",
            "M:System.Diagnostics.DebuggerNonUserCodeAttribute.#ctor", "M:System.Diagnostics.DebuggerBrowsableAttribute.#ctor", "M:System.Runtime.CompilerServices.MethodImplAttribute.#ctor",
            "M:System.Diagnostics.DebuggableAttribute.#ctor", "M:System.Runtime.CompilerServices.CompilationRelaxationsAttribute.#ctor",
            "M:System.Runtime.CompilerServices.RuntimeCompatibilityAttribute.#ctor", "P:System.Runtime.CompilerServices.RuntimeCompatibilityAttribute.WrapNonExceptionThrows",
            "M:System.Web.UI.Page.#ctor", "M:System.EventHandler.#ctor", "M:System.String.Concat(System.String,System.String)",
        }.Any(own => id.StartsWith(own, StringComparison.Ordinal));
    [Fact]
    public void What_Visual_Basics_compiler_writes_and_the_source_does_not_name_is_its_own()
    {
        var framework = ReferencePacks.Framework();
        var empty = Empty(framework, out _, OptionStrict.Off, rootNamespace: "App");
        var tree = VisualBasicSyntaxTree.ParseText(Constructs, Parse("Web"), Path.Combine(root, "Page1.vb"));
        // (the My template is parsed with the compilation's parse options, _MyType Web: as ApiAnalyzer compiles)
        var compilation = VisualBasicCompilation.Create("App", [tree], empty.References, empty.Options.WithParseOptions(Parse("Web")));
        Assert.Single(compilation.SyntaxTrees);
        var dll = Path.Combine(root, "App.dll");
        using (var stream = File.Create(dll))
        {
            var emitted = compilation.Emit(stream);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }
        var fromSource = new UsageSink(root);
        var collector = new UsageCollector(compilation, tree, "App", _ => true, _ => "dll", fromSource);
        collector.Run();
        var fromBinary = new UsageSink(root);
        BinaryScanner.Scan(dll, framework.ContainsKey, fromBinary, id => DocumentationCommentId.GetFirstSymbolForDeclarationId(id, empty) != null);

        var source = fromSource.Apis.Keys.ToHashSet();
        var binary = fromBinary.Apis.Keys.ToHashSet();
        // (members: a type the DLL names is the type of every member it references, the sources' reading has the types written)
        var onlyBinary = binary.Except(source).Where(i => !i.StartsWith("T:", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        // (an array's Length is IL's ldlen: no member in the DLL, in C#'s either)
        var onlySource = source.Except(binary).Where(i => i != "P:System.Array.Length").Order(StringComparer.Ordinal).ToList();
        if (Environment.GetEnvironmentVariable("FOC_SCAN_TELL") is { } tell)
            File.WriteAllLines(Path.Combine(tell, "vb-constructs.txt"), onlyBinary.Select(i => "dll    " + i).Concat(onlySource.Select(i => "source " + i)).Append($"unresolved {collector.Unresolved}: {string.Join(", ", collector.UnresolvedNames.Keys)}"));

        // What both have: the members the source names, however Visual Basic writes the call.
        foreach (var id in new[]
                 {
                     "E:System.Web.UI.WebControls.Button.Click",                                        // WithEvents, Handles
                     "P:System.Data.DataRowCollection.Item(System.Int32)", "P:System.Data.DataRow.Item(System.String)",   // default properties
                     "P:System.Web.HttpRequest.Item(System.String)", "P:System.Web.UI.Page.Request",
                     "M:Microsoft.VisualBasic.Strings.Split(System.String,System.String,System.Int32,Microsoft.VisualBasic.CompareMethod)~System.String[]",   // optional parameters
                     "M:System.String.Format(System.String,System.Object)~System.String",                // Shared through an instance
                     "M:Microsoft.VisualBasic.Strings.Left(System.String,System.Int32)~System.String", "P:Microsoft.VisualBasic.DateAndTime.Now",
                     "P:Microsoft.VisualBasic.Devices.ServerComputer.FileSystem", "P:Microsoft.VisualBasic.MyServices.FileSystemProxy.CurrentDirectory",   // through My
                 })
        {
            Assert.True(source.Contains(id), $"{id}: not in the sources' reading\n{string.Join("\n", source.Order())}");
            Assert.True(binary.Contains(id), $"{id}: not in the DLL's reading\n{string.Join("\n", binary.Order())}");
        }
        // What the DLL has and the source does not name: the compiler's own (its helpers, which .NET has: TargetApis).
        var target = new TargetApis([("in-box", ReferencePacks.NetCoreApp())]);
        Assert.True(onlyBinary.All(CompilersOwn), "the DLL's only, not the compiler's own:\n" + string.Join("\n", onlyBinary.Where(i => !CompilersOwn(i))));
        foreach (var helper in onlyBinary.Where(i => i.Contains("CompilerServices", StringComparison.Ordinal)))
            Assert.True(target.Find(helper) != null, $"{helper}: the compiler's helper is not in .NET");
        foreach (var helper in new[] { "M:Microsoft.VisualBasic.CompilerServices.Operators.CompareString(System.String,System.String,System.Boolean)~System.Int32",
                     "M:Microsoft.VisualBasic.CompilerServices.Conversions.ToInteger(System.Object)~System.Int32", "M:Microsoft.VisualBasic.CompilerServices.Utils.CopyArray(System.Array,System.Array)~System.Array",
                     "M:Microsoft.VisualBasic.CompilerServices.ProjectData.SetProjectError(System.Exception)", "M:Microsoft.VisualBasic.CompilerServices.NewLateBinding.LateGet(System.Object,System.Type,System.String,System.Object[],System.String[],System.Type[],System.Boolean[])~System.Object" })
            Assert.Contains(helper, onlyBinary);
        // What the source names and the DLL has not: nothing (a late-bound member on Object names none: the DLL has its name as a string).
        Assert.True(onlySource.Count == 0, "the sources' only:\n" + string.Join("\n", onlySource));
        // A late-bound call's member is no name the compiler did not find (it is found when the code runs).
        Assert.True(collector.Unresolved == 0, string.Join(", ", collector.UnresolvedNames.Keys));
        // The My template's own references (Web: WebUser, AspLog, HttpContext.Current) are not the application's.
        Assert.DoesNotContain("T:Microsoft.VisualBasic.ApplicationServices.WebUser", binary);
        Assert.DoesNotContain("T:Microsoft.VisualBasic.Logging.AspLog", binary);
        Assert.DoesNotContain("P:System.Web.HttpContext.Current", binary);
    }

    [Theory]
    [InlineData("Windows")]
    [InlineData("Web")]
    [InlineData("Console")]
    public void A_class_library_that_does_not_use_My_references_nothing_of_it(string myType)
    {
        var framework = ReferencePacks.Framework();
        var empty = Empty(framework, out _, rootNamespace: "Library");
        var tree = VisualBasicSyntaxTree.ParseText("Public Class Greeter\n    Public Function Greet(name As String) As String\n        Return String.Concat(\"hello \", name)\n    End Function\nEnd Class\n", Parse(myType), Path.Combine(root, "Greeter.vb"));
        var compilation = VisualBasicCompilation.Create("Library", [tree], empty.References, empty.Options.WithParseOptions(Parse(myType)));
        var dll = Path.Combine(root, "Library.dll");
        using (var stream = File.Create(dll)) Assert.True(compilation.Emit(stream).Success);
        // (the template is in the DLL: its types)
        using (var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(dll)))
        {
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            Assert.Contains(reader.TypeDefinitions, t => reader.GetString(reader.GetTypeDefinition(t).Namespace) == "Library.My");
        }
        var fromBinary = new UsageSink(root);
        BinaryScanner.Scan(dll, framework.ContainsKey, fromBinary);
        var my = fromBinary.Apis.Keys.Where(k => k.Contains("Microsoft.VisualBasic.ApplicationServices", StringComparison.Ordinal) || k.Contains("Microsoft.VisualBasic.Devices", StringComparison.Ordinal)
            || k.Contains("System.Web.", StringComparison.Ordinal) || k.Contains("System.Windows.Forms", StringComparison.Ordinal) || k.Contains("System.Activator", StringComparison.Ordinal)).ToList();
        Assert.True(my.Count == 0, string.Join("\n", my));
        Assert.Contains("M:System.String.Concat(System.String,System.String)~System.String", fromBinary.Apis.Keys);
    }

    /// <summary>
    /// The analysis of a Visual Basic project that uses My (My.Computer.FileSystem): its names resolved (the My template is
    /// parsed with the compilation's parse options: its _MyType was Empty and My had nothing), the framework's members
    /// counted.
    /// </summary>
    [Fact]
    public void The_analysis_reads_what_a_Visual_Basic_project_uses_through_My()
    {
        var project = Path.Combine(root, "Web", "App.vbproj");
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        File.WriteAllText(project, """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration>
                <OutputType>Library</OutputType><AssemblyName>App</AssemblyName><RootNamespace>App</RootNamespace>
                <TargetFrameworkVersion>v4.8</TargetFrameworkVersion><MyType>Web</MyType><OptionStrict>Off</OptionStrict>
              </PropertyGroup>
              <ItemGroup><Reference Include="System" /><Reference Include="System.Web" /></ItemGroup>
              <ItemGroup><Import Include="System" /><Import Include="Microsoft.VisualBasic" /></ItemGroup>
              <ItemGroup><Compile Include="Files.vb" /></ItemGroup>
              <Import Project="$(MSBuildToolsPath)\Microsoft.VisualBasic.targets" />
            </Project>
            """);
        File.WriteAllText(Path.Combine(root, "Web", "Files.vb"), "Public Class Files\n    Public Function Here(o As Object) As String\n        o.Touch()\n        Return My.Computer.FileSystem.CurrentDirectory & My.User.Name\n    End Function\nEnd Class\n");
        var analysis = new ApiAnalyzer(new TargetApis([("in-box", ReferencePacks.NetCoreApp())]), Catalog.Default()).Analyze(project, root, "Release");
        var summary = analysis.Projects.Single();
        Assert.True(summary.Unresolved == 0, string.Join(", ", summary.UnresolvedNames?.Select(n => n.File) ?? []));
        Assert.Contains(analysis.Apis, a => a.Id == "P:Microsoft.VisualBasic.MyServices.FileSystemProxy.CurrentDirectory");
        Assert.Contains(analysis.Apis, a => a.Id == "P:Microsoft.VisualBasic.ApplicationServices.User.Name");
    }
}
