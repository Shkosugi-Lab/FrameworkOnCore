using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace FrameworkOnCore.BehaviorAnalyzers;

/// <summary>
/// ServicePointManager.SecurityProtocol given SSL 3.0 (= SecurityProtocolType.Ssl3 | SecurityProtocolType.Tls, |=
/// Ssl3, Visual Basic's Or): .NET throws NotSupportedException ("The requested security protocol is not supported.")
/// where .NET Framework took it; .NET takes TLS 1.0 to 1.3 and SystemDefault (0) only. FOC1105 at the assignment, when
/// the value is a constant with another protocol's bit in it (Ssl3 = 48); not TLS 1.2 ((SecurityProtocolType)3072, an
/// application of .NET Framework 4.0's), nor a value the code does not write.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class SecurityProtocolAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "FOC1105";

    // Tls (192), Tls11 (768), Tls12 (3072), Tls13 (12288).
    const int Allowed = 192 | 768 | 3072 | 12288;

    static readonly DiagnosticDescriptor Rule = Differences.Rule(Id, "SSL 3.0 given to ServicePointManager.SecurityProtocol",
        "SSL 3.0 given to ServicePointManager.SecurityProtocol, which .NET throws NotSupportedException for: {0}");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterOperationAction(Analyze, OperationKind.SimpleAssignment, OperationKind.CompoundAssignment);
    }

    static void Analyze(OperationAnalysisContext context)
    {
        var assignment = (IAssignmentOperation)context.Operation;
        if (Differences.Inner(assignment.Target) is not IPropertyReferenceOperation { Property: { Name: "SecurityProtocol", ContainingType: { Name: "ServicePointManager" } } property }) return;
        if (assignment is ICompoundAssignmentOperation { OperatorKind: not BinaryOperatorKind.Or }) return;
        if ((Bits(assignment.Value) & ~Allowed) == 0) return;
        context.ReportDiagnostic(Differences.Create(Rule, assignment.Syntax, property));
    }

    // The protocols a value sets that the code writes: a constant's, or the constants or-ed with others
    // (SecurityProtocol = SecurityProtocol Or SecurityProtocolType.Ssl3).
    static int Bits(IOperation value)
    {
        value = Differences.Inner(value);
        if (value is IConversionOperation conversion) value = Differences.Inner(conversion.Operand);
        if (value.ConstantValue is { HasValue: true, Value: int bits }) return bits;
        return value is IBinaryOperation { OperatorKind: BinaryOperatorKind.Or } or ? Bits(or.LeftOperand) | Bits(or.RightOperand) : 0;
    }
}
