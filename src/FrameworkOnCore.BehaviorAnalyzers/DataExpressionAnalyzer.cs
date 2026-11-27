using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace FrameworkOnCore.BehaviorAnalyzers;

/// <summary>
/// A DataTable's expression that makes text of a value: Convert(Amount, 'System.String'), in a computed column
/// (new DataColumn(name, type, expression), Columns.Add(name, type, expression), Expression = ...), a filter
/// (DataView.RowFilter, new DataView(table, filter, ...), DataTable.Select) or Compute. System.Data writes a double there
/// itself, as .NET does (0.30000000000000004; .NET Framework: 0.3): the converter's replacement of the application's
/// double-to-text (FrameworkNumbers) does not reach it (DataFileProbe). FOC1107 at the expression the code writes;
/// not one without such a conversion (a column of another type gives the same text on both: the message says a double's).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class DataExpressionAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "FOC1107";

    static readonly DiagnosticDescriptor Rule = Differences.Rule(Id, "A DataTable expression that makes text of a value",
        "A DataTable expression that makes text of a value, which System.Data writes for a double as .NET does: {0}");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    static readonly Regex toText = new(@"\bConvert\s*\(.*,\s*'System\.String'\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterOperationAction(Analyze, OperationKind.Invocation, OperationKind.ObjectCreation, OperationKind.SimpleAssignment);
    }

    static void Analyze(OperationAnalysisContext context)
    {
        switch (context.Operation)
        {
            // dataColumn.Expression = "...", dataView.RowFilter = "...".
            case ISimpleAssignmentOperation assignment when Differences.Inner(assignment.Target) is IPropertyReferenceOperation { Property: { } property } &&
                (property.Name == "Expression" && Is(property.ContainingType, "System.Data.DataColumn") || property.Name == "RowFilter" && Is(property.ContainingType, "System.Data.DataView")):
                Check(context, assignment.Value, property);
                break;
            // Columns.Add(name, type, expression), table.Select(filter[, sort]), table.Compute(expression, filter).
            case IInvocationOperation invocation when invocation.TargetMethod is { } method &&
                (method.Name == "Add" && Is(method.ContainingType, "System.Data.DataColumnCollection") || method.Name is "Select" or "Compute" && Is(method.ContainingType, "System.Data.DataTable")):
                foreach (var argument in invocation.Arguments.Where(a => a.Parameter?.Name is "expression" or "filterExpression" or "filter"))
                    Check(context, argument.Value, method);
                break;
            // new DataColumn(name, type, expr), new DataView(table, rowFilter, sort, states).
            case IObjectCreationOperation { Constructor: { } constructor } creation when Is(constructor.ContainingType, "System.Data.DataColumn") || Is(constructor.ContainingType, "System.Data.DataView"):
                foreach (var argument in creation.Arguments.Where(a => a.Parameter?.Name is "expr" or "expression" or "RowFilter" or "rowFilter"))
                    Check(context, argument.Value, constructor);
                break;
        }
    }

    static bool Is(INamedTypeSymbol? type, string name) => type != null && Differences.DerivesFrom(type, name);

    static void Check(OperationAnalysisContext context, IOperation value, ISymbol api)
    {
        if (Differences.Constant(value) is { } text && toText.IsMatch(text))
            context.ReportDiagnostic(Differences.Create(Rule, value.Syntax, api));
    }
}
