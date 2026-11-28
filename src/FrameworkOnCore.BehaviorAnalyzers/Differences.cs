using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace FrameworkOnCore.BehaviorAnalyzers;

/// <summary>
/// What the analyzers of this assembly share: their diagnostics (FOC1101 and on: a range of their own, the rewrites'
/// FrameworkOnCore.Analyzers have FOC1001-1009), each at the code that depends on the difference, its message ending with
/// that code (one line, shortened), its properties the assembly and namespace of the API it is about as the compilation
/// has them (the analysis, compiled against .NET Framework, files the finding under them: mscorlib, System).
/// </summary>
public static class Differences
{
    public const string Category = "FrameworkOnCore.Behavior";
    public const string AssemblyProperty = "assembly";
    public const string NamespaceProperty = "namespace";

    /// <summary>The analyzers, for a host that runs them itself (the analysis): every one of this assembly.</summary>
    public static ImmutableArray<DiagnosticAnalyzer> All() => ImmutableArray.Create<DiagnosticAnalyzer>(
        new ExceptionMessageAnalyzer(), new StringHashAnalyzer(), new HashOrderAnalyzer(), new IgnorableCharacterAnalyzer(),
        new SecurityProtocolAnalyzer(), new CertificateCallbackAnalyzer(), new DataExpressionAnalyzer());

    public static DiagnosticDescriptor Rule(string id, string title, string message, bool compilationEnd = false) =>
        compilationEnd
            ? new DiagnosticDescriptor(id, title, message, Category, DiagnosticSeverity.Warning, isEnabledByDefault: true, customTags: WellKnownDiagnosticTags.CompilationEnd)
            : new DiagnosticDescriptor(id, title, message, Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public static Diagnostic Create(DiagnosticDescriptor rule, SyntaxNode node, ISymbol? api) =>
        Diagnostic.Create(rule, node.GetLocation(), Properties(api), Snippet(node));

    static ImmutableDictionary<string, string?> Properties(ISymbol? api)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, string?>();
        var type = api as INamedTypeSymbol ?? api?.ContainingType;
        if (api?.ContainingAssembly is { } assembly) builder[AssemblyProperty] = assembly.Name;
        if (type?.ContainingNamespace is { IsGlobalNamespace: false } ns) builder[NamespaceProperty] = ns.ToDisplayString();
        return builder.ToImmutable();
    }

    /// <summary>The code as one line (the build's output has one a warning), not longer than a reader takes in.</summary>
    public static string Snippet(SyntaxNode node)
    {
        var text = string.Join(" ", node.ToString().Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        return text.Length <= 120 ? text : text.Substring(0, 117) + "...";
    }

    /// <summary>
    /// The application's assemblies (FrameworkOnCore.Analyzers' FrameworkOnCoreApplicationAssemblies, as the converter
    /// passes it: ';' between the names, each escaped as a URL's part), and the compilation's own.
    /// </summary>
    public static HashSet<string> ApplicationAssemblies(AnalyzerOptions options, Compilation compilation)
    {
        options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.FrameworkOnCoreApplicationAssemblies", out var names);
        var set = new HashSet<string>((names ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(n => Uri.UnescapeDataString(n.Trim())), StringComparer.OrdinalIgnoreCase);
        if (compilation.AssemblyName != null) set.Add(compilation.AssemblyName);
        return set;
    }

    /// <summary>
    /// An assembly of .NET (Framework)'s own: mscorlib, System.*, Microsoft.VisualBasic and the like, not the application's.
    /// By name: the analysis compiles against .NET Framework's assemblies, the converted build against .NET's.
    /// </summary>
    public static bool IsPlatform(IAssemblySymbol? assembly, HashSet<string> application)
    {
        if (assembly == null || application.Contains(assembly.Name)) return false;
        var name = assembly.Name;
        return name is "mscorlib" or "netstandard" or "System" or "System.Private.CoreLib" or "Microsoft.VisualBasic" or "Microsoft.VisualBasic.Core" or "Microsoft.CSharp"
            || name.StartsWith("System.", StringComparison.Ordinal);
    }

    public static bool DerivesFrom(ITypeSymbol? type, string fullName)
    {
        for (var t = type; t != null; t = t.BaseType)
            if (FullName(t) == fullName) return true;
        return false;
    }

    public static string FullName(ITypeSymbol type) =>
        type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." + type.MetadataName : type.MetadataName;

    /// <summary>A string the code writes (a literal, a constant, a constant expression), or null.</summary>
    public static string? Constant(IOperation? operation) =>
        operation == null ? null
        : operation.ConstantValue is { HasValue: true, Value: string text } ? text
        // (a conversion that is not one: Visual Basic's Chr(0) to String is the conversion's constant, not its operand's)
        : Inner(operation).ConstantValue is { HasValue: true, Value: string inner } ? inner : null;

    /// <summary>A char the code writes, or null.</summary>
    public static char? ConstantChar(IOperation? operation) =>
        operation != null && Inner(operation).ConstantValue is { HasValue: true, Value: char c } ? c : null;

    /// <summary>What uses the operation, past the implicit conversions and the parentheses around it (Visual Basic keeps them).</summary>
    public static IOperation? Outer(IOperation operation)
    {
        var parent = operation.Parent;
        while (parent is IConversionOperation { IsImplicit: true } or IParenthesizedOperation) parent = parent.Parent;
        return parent;
    }

    /// <summary>The operation without the implicit conversions and the parentheses around it.</summary>
    public static IOperation Inner(IOperation operation)
    {
        while (true)
        {
            if (operation is IConversionOperation { IsImplicit: true } conversion) operation = conversion.Operand;
            else if (operation is IParenthesizedOperation parenthesized) operation = parenthesized.Operand;
            else return operation;
        }
    }

    /// <summary>
    /// Whether the operation is in the code of a method of that name, or one implementing an interface's method of that name
    /// (Visual Basic's Implements: GetHashCode1 Implements IEqualityComparer(Of String).GetHashCode); its lambdas and local
    /// functions too.
    /// </summary>
    public static bool InMethodNamed(ISymbol? symbol, string name)
    {
        for (var s = symbol; s != null; s = s.ContainingSymbol)
        {
            if (s is IMethodSymbol { MethodKind: not (MethodKind.AnonymousFunction or MethodKind.LocalFunction) } method)
                return method.Name == name || method.ExplicitInterfaceImplementations.Any(m => m.Name == name);
            if (s is INamedTypeSymbol) return false;
        }
        return false;
    }
}
