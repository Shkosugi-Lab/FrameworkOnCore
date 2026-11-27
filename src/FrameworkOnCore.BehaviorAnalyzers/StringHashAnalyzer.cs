using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace FrameworkOnCore.BehaviorAnalyzers;

/// <summary>
/// A string's hash code taken for its value: s.GetHashCode(), StringComparer's GetHashCode(s) (Ordinal, OrdinalIgnoreCase,
/// a culture's), EqualityComparer&lt;string&gt;.Default.GetHashCode(s). .NET gives another value in every process (it
/// randomizes strings' hashes; .NET Framework did not): a value kept (a file's or a cache's name, a database's column, a
/// Random's seed) or compared between servers or across a restart is not the same any more. FOC1102 at the call. Not: in
/// a method that is a hash code itself (GetHashCode, an IEqualityComparer's: a hash table's, in the process), nor compared
/// with another hash code (the same process's).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class StringHashAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "FOC1102";

    static readonly DiagnosticDescriptor Rule = Differences.Rule(Id, "A string's hash code taken for its value",
        "A string's hash code, which .NET makes other in every process: {0}");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterOperationAction(Analyze, OperationKind.Invocation);
    }

    static void Analyze(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!IsStringHash(invocation)) return;
        if (Differences.InMethodNamed(context.ContainingSymbol, "GetHashCode")) return;
        // a.GetHashCode() == b.GetHashCode(): the same process's values.
        if (Differences.Outer(invocation) is IBinaryOperation binary &&
            Differences.Inner(Differences.Inner(binary.LeftOperand) == invocation ? binary.RightOperand : binary.LeftOperand) is IInvocationOperation { TargetMethod.Name: "GetHashCode" }) return;
        context.ReportDiagnostic(Differences.Create(Rule, invocation.Syntax, invocation.TargetMethod));
    }

    internal static bool IsStringHash(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (method.Name != "GetHashCode") return false;
        // s.GetHashCode(): string's (or object's, called on a string).
        if (method.Parameters.Length == 0)
            return invocation.Instance is { } instance && Differences.Inner(instance).Type?.SpecialType == SpecialType.System_String;
        // comparer.GetHashCode(s): StringComparer's, an IEqualityComparer<string>'s (EqualityComparer<string>.Default).
        if (method.Parameters.Length != 1 || invocation.Instance?.Type is not { } comparer) return false;
        if (Differences.DerivesFrom(comparer, "System.StringComparer")) return true;
        return comparer is INamedTypeSymbol { IsGenericType: true } generic && generic.Name is "EqualityComparer" or "IEqualityComparer" &&
            generic.TypeArguments[0].SpecialType == SpecialType.System_String;
    }
}
