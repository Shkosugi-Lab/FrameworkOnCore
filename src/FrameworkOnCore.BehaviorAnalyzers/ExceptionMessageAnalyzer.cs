using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace FrameworkOnCore.BehaviorAnalyzers;

/// <summary>
/// An exception's Message compared with a text the code writes: ex.Message == "...", ex.Message.Contains("..."),
/// StartsWith, EndsWith, IndexOf, Equals, string.Equals / Compare, Regex.IsMatch (Match, Replace, Split), a switch's cases,
/// "is" a constant, Visual Basic's = and Like and Select Case. .NET's messages are other texts than .NET Framework's (they
/// carry the value: "The input string 'abc' was not in a correct format.", "(Parameter 'x')" for "Parameter name: x") and
/// English only (.NET Framework's language packs gave them in the server's language): BclProbe's errors.
/// FOC1101 at the comparison. Not: an exception of the application's own types (its messages are its own), nor of a
/// library's (the same library gives the same text), a database's (DbException: the server's text), System.Web's (its
/// texts are FrameworkOnCore's, as .NET Framework's), a COM or Win32 error's (ExternalException: the system's), WCF's
/// (FaultException: the service's); nor a text the application gives an exception itself (throw new Exception("Not
/// found") caught and compared: the same text on .NET), looked for in the whole compilation (at its end).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class ExceptionMessageAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "FOC1101";

    static readonly DiagnosticDescriptor Rule = Differences.Rule(Id, "An exception's message compared with a text",
        "An exception's message compared with a text, which .NET writes otherwise than .NET Framework: {0}", compilationEnd: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    // What the comparison does with the texts it is given: equal to one, has it in it, matches it (a regular expression).
    enum Match { Equal, Contains, Pattern }

    sealed record Candidate(SyntaxNode At, IPropertySymbol Message, IReadOnlyList<string> Texts, Match How);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (start.Compilation.GetTypeByMetadataName("System.Exception") is not { } exception) return;
            var application = Differences.ApplicationAssemblies(start.Options, start.Compilation);
            var own = new ConcurrentBag<string>();
            var candidates = new ConcurrentBag<Candidate>();
            // The texts the application gives exceptions (new XException("..."), its own types or .NET's).
            start.RegisterOperationAction(c =>
            {
                var creation = (IObjectCreationOperation)c.Operation;
                if (!Differences.DerivesFrom(creation.Type, "System.Exception")) return;
                foreach (var argument in creation.Arguments)
                    if (Differences.Constant(argument.Value) is { Length: > 0 } text) own.Add(text);
            }, OperationKind.ObjectCreation);
            start.RegisterOperationAction(c =>
            {
                if (Find((IPropertyReferenceOperation)c.Operation, application) is { } candidate) candidates.Add(candidate);
            }, OperationKind.PropertyReference);
            start.RegisterCompilationEndAction(end =>
            {
                var texts = own.Distinct().ToList();
                foreach (var candidate in candidates.OrderBy(c => c.At.SyntaxTree.FilePath, StringComparer.Ordinal).ThenBy(c => c.At.SpanStart))
                {
                    if (candidate.Texts.Any(t => texts.Any(o => Owns(o, t, candidate.How)))) continue;
                    end.ReportDiagnostic(Differences.Create(Rule, candidate.At, candidate.Message));
                }
            });
        });
    }

    // The application's own text is what the comparison looks for.
    static bool Owns(string own, string text, Match how)
    {
        switch (how)
        {
            case Match.Equal: return string.Equals(own, text, StringComparison.OrdinalIgnoreCase);
            case Match.Contains: return own.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            default:
                try { return Regex.IsMatch(own, text, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)); }
                catch (ArgumentException) { return false; }
                catch (RegexMatchTimeoutException) { return false; }
        }
    }

    static Candidate? Find(IPropertyReferenceOperation reference, HashSet<string> application)
    {
        var property = reference.Property;
        if (property.Name != "Message" || property.IsStatic || !Differences.DerivesFrom(property.ContainingType, "System.Exception")) return null;
        // The exception as the code has it (catch (FormatException ex), catch (Exception ex), ex.InnerException).
        var type = reference.Instance?.Type;
        if (type is IErrorTypeSymbol || !FromPlatform(type, application)) return null;
        var used = (IOperation)reference;
        var parent = Differences.Outer(used);
        // ex?.Message: the conditional access is what is used.
        if (parent is IConditionalAccessOperation conditional && Differences.Inner(conditional.WhenNotNull) == used) { used = conditional; parent = Differences.Outer(conditional); }
        // ex.Message.ToLower() == "...", .Trim(): the text as it is, in other case or without its spaces.
        while (parent is IInvocationOperation { TargetMethod.Name: "ToLower" or "ToUpper" or "ToLowerInvariant" or "ToUpperInvariant" or "Trim" or "TrimEnd" or "TrimStart" } changed &&
               changed.Instance != null && Differences.Inner(changed.Instance) == used)
        {
            used = changed;
            parent = Differences.Outer(changed);
        }
        switch (parent)
        {
            // ex.Message == "...", Visual Basic's = and Like.
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals or BinaryOperatorKind.ObjectValueEquals or BinaryOperatorKind.ObjectValueNotEquals or BinaryOperatorKind.Like } binary:
            {
                var other = Differences.Inner(binary.LeftOperand) == used ? binary.RightOperand : binary.LeftOperand;
                if (Differences.Constant(other) is not { Length: > 0 } text) return null;
                return new Candidate(binary.Syntax, property, new[] { binary.OperatorKind == BinaryOperatorKind.Like ? text.Replace("*", "").Replace("?", "") : text },
                    binary.OperatorKind == BinaryOperatorKind.Like ? Match.Contains : Match.Equal);
            }
            // ex.Message.Contains("..."), StartsWith, EndsWith, IndexOf, Split(':').
            case IInvocationOperation invocation when invocation.Instance != null && Differences.Inner(invocation.Instance) == used:
            {
                var how = invocation.TargetMethod.Name switch
                {
                    "Equals" or "CompareTo" => Match.Equal,
                    "Contains" or "StartsWith" or "EndsWith" or "IndexOf" or "LastIndexOf" or "IndexOfAny" or "Split" => Match.Contains,
                    _ => (Match?)null,
                };
                if (how == null) return null;
                var texts = invocation.Arguments.Select(a => Differences.Constant(a.Value) ?? (Differences.ConstantChar(a.Value) is { } c ? c.ToString() : null))
                    .Where(t => Wording(t)).Select(t => t!).ToList();
                return texts.Count > 0 ? new Candidate(invocation.Syntax, property, texts, how.Value) : null;
            }
            // string.Equals(ex.Message, "..."), string.Compare, "...".Equals(ex.Message), Regex.IsMatch(ex.Message, "..."),
            // Visual Basic's InStr(ex.Message, "...") and StrComp.
            case IArgumentOperation { Parent: IInvocationOperation invocation }:
            {
                var method = invocation.TargetMethod;
                var typeName = Differences.FullName(method.ContainingType);
                Match how;
                if (typeName == "System.String" && method.Name is "Equals" or "Compare" or "CompareOrdinal" or "CompareTo") how = Match.Equal;
                else if (typeName == "System.String" && method.Name is "Contains" or "StartsWith" or "EndsWith" or "IndexOf" or "LastIndexOf") how = Match.Contains;
                else if (typeName == "System.Text.RegularExpressions.Regex" && method.Name is "IsMatch" or "Match" or "Matches" or "Replace" or "Split") how = Match.Pattern;
                else if (typeName == "Microsoft.VisualBasic.Strings" && method.Name is "InStr" or "InStrRev") how = Match.Contains;
                else if (typeName == "Microsoft.VisualBasic.Strings" && method.Name == "StrComp") how = Match.Equal;
                else return null;
                var others = invocation.Arguments.Select(a => a.Value).Where(v => Differences.Inner(v) != used);
                if (invocation.Instance != null && Differences.Inner(invocation.Instance) != used) others = others.Prepend(invocation.Instance);
                // Regex.Replace(ex.Message, pattern, replacement): the pattern only (the second).
                if (how == Match.Pattern)
                    others = invocation.Arguments.Where(a => a.Parameter?.Name == "pattern").Select(a => a.Value);
                var texts = others.Select(Differences.Constant).Where(t => Wording(t)).Select(t => t!).ToList();
                return texts.Count > 0 ? new Candidate(invocation.Syntax, property, texts, how) : null;
            }
            // switch (ex.Message) { case "...": }, Select Case.
            case ISwitchOperation switchOperation when Differences.Inner(switchOperation.Value) == used:
            {
                var texts = switchOperation.Cases.SelectMany(c => c.Clauses).SelectMany(Labels).ToList();
                return texts.Count > 0 ? new Candidate(switchOperation.Value.Syntax, property, texts, Match.Equal) : null;
            }
            case ISwitchExpressionOperation expression when Differences.Inner(expression.Value) == used:
            {
                var texts = expression.Arms.SelectMany(a => Patterns(a.Pattern)).ToList();
                return texts.Count > 0 ? new Candidate(expression.Value.Syntax, property, texts, Match.Equal) : null;
            }
            case IIsPatternOperation isPattern when Differences.Inner(isPattern.Value) == used:
            {
                var texts = Patterns(isPattern.Pattern).ToList();
                return texts.Count > 0 ? new Candidate(isPattern.Syntax, property, texts, Match.Equal) : null;
            }
        }
        return null;
    }

    // A text that is wording, a letter or a digit in it: not a separator the message is split by or its lines are looked
    // for with (ex.Message.Split('\n'), IndexOf(": ")), the same on both.
    static bool Wording(string? text) => text != null && text.Any(char.IsLetterOrDigit);

    static IEnumerable<string> Labels(ICaseClauseOperation clause) => clause switch
    {
        ISingleValueCaseClauseOperation single when Differences.Constant(single.Value) is { Length: > 0 } text => new[] { text },
        IPatternCaseClauseOperation pattern => Patterns(pattern.Pattern),
        IRelationalCaseClauseOperation relational when Differences.Constant(relational.Value) is { Length: > 0 } text => new[] { text },
        _ => Array.Empty<string>(),
    };

    static IEnumerable<string> Patterns(IPatternOperation pattern) => pattern switch
    {
        IConstantPatternOperation constant when Differences.Constant(constant.Value) is { Length: > 0 } text => new[] { text },
        IBinaryPatternOperation binary => Patterns(binary.LeftPattern).Concat(Patterns(binary.RightPattern)),
        INegatedPatternOperation negated => Patterns(negated.Pattern),
        _ => Array.Empty<string>(),
    };

    // An exception whose message is .NET's own: of .NET's types, not a database's, System.Web's (FrameworkOnCore's texts),
    // the system's (COM, Win32: ExternalException), a WCF service's.
    static bool FromPlatform(ITypeSymbol? type, HashSet<string> application)
    {
        if (type == null || type.Locations.Any(l => l.IsInSource)) return false;
        if (!Differences.IsPlatform(type.ContainingAssembly, application)) return false;
        if (Differences.DerivesFrom(type, "System.Data.Common.DbException") || Differences.DerivesFrom(type, "System.Runtime.InteropServices.ExternalException")) return false;
        var ns = type.ContainingNamespace?.ToDisplayString() ?? "";
        return !(ns == "System.Web" || ns.StartsWith("System.Web.", StringComparison.Ordinal) || ns.StartsWith("System.ServiceModel", StringComparison.Ordinal));
    }
}
