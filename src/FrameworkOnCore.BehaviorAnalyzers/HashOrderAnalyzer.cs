using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace FrameworkOnCore.BehaviorAnalyzers;

/// <summary>
/// A collection kept in the order of its keys' hash codes, with strings for keys, gone through where the order shows: a
/// Hashtable (HybridDictionary past 8 items, StringDictionary, a ConcurrentDictionary&lt;string, T&gt;), its Keys or
/// Values, in a foreach that writes, adds to a list, yields; joined (string.Join); taken by position (First, Take,
/// ElementAt); bound to a control (DataSource). .NET randomizes strings' hash codes in every process, so the order is
/// another one each time the application starts (.NET Framework's was the same every time): a drop-down's items, a
/// text written, the first one taken. FOC1103 at the place. Only where the keys are strings, by what the code shows:
/// a StringDictionary's, a ConcurrentDictionary&lt;string, T&gt;'s; a Hashtable's added with strings (Add, its indexer, its
/// initializer, anywhere in the compilation), made with a StringComparer (case-insensitive), gone through as strings
/// (foreach (string key in table.Keys), (string)entry.Key). Not a Dictionary&lt;string, T&gt; or a HashSet&lt;string&gt;:
/// they keep the order items were added in, on both. Not where the items are sorted after (a list the loop adds to
/// that is sorted, OrderBy), nor added to another dictionary or set.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class HashOrderAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "FOC1103";

    static readonly DiagnosticDescriptor Rule = Differences.Rule(Id, "A hash table with strings for keys gone through in its order",
        "A hash table with strings for keys gone through in its order, which .NET makes other in every process: {0}", compilationEnd: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    // What a table's type says of its keys: strings, or what the code shows (a Hashtable's: any object).
    enum Keys { Strings, Unknown }

    sealed record Candidate(SyntaxNode At, ISymbol? Table, ITypeSymbol Type, bool StringsShown);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            var candidates = new ConcurrentBag<Candidate>();
            // The tables (a field, a property, a local) shown to have strings for keys, and those shown to have others.
            var strings = new ConcurrentDictionary<ISymbol, byte>(SymbolEqualityComparer.Default);
            start.RegisterOperationAction(c => Keyed((IInvocationOperation)c.Operation, strings), OperationKind.Invocation);
            start.RegisterOperationAction(c => Indexed((IPropertyReferenceOperation)c.Operation, strings), OperationKind.PropertyReference);
            start.RegisterOperationAction(c => Created((IObjectCreationOperation)c.Operation, strings), OperationKind.ObjectCreation);
            start.RegisterOperationAction(c => { if (c.Operation is IForEachLoopOperation loop) Loop(loop, candidates); }, OperationKind.Loop);
            start.RegisterOperationAction(c => Used((IInvocationOperation)c.Operation, candidates), OperationKind.Invocation);
            start.RegisterOperationAction(c => Bound((ISimpleAssignmentOperation)c.Operation, candidates), OperationKind.SimpleAssignment);
            start.RegisterCompilationEndAction(end =>
            {
                foreach (var candidate in candidates.OrderBy(c => c.At.SyntaxTree.FilePath, StringComparer.Ordinal).ThenBy(c => c.At.SpanStart))
                {
                    var keys = KeysOf(candidate.Type);
                    if (keys == Keys.Unknown && !candidate.StringsShown && !(candidate.Table != null && strings.ContainsKey(candidate.Table))) continue;
                    end.ReportDiagnostic(Differences.Create(Rule, candidate.At, candidate.Type));
                }
            });
        });
    }

    // A type kept in its keys' hash order, and what it says of its keys; null for another.
    static Keys? KeysOf(ITypeSymbol? type)
    {
        if (type == null) return null;
        if (Differences.DerivesFrom(type, "System.Collections.Specialized.StringDictionary")) return Keys.Strings;
        if (Differences.DerivesFrom(type, "System.Collections.Hashtable") || Differences.DerivesFrom(type, "System.Collections.Specialized.HybridDictionary")) return Keys.Unknown;
        for (var t = type as INamedTypeSymbol; t != null; t = t.BaseType)
            if (t.IsGenericType && Differences.FullName(t.OriginalDefinition) == "System.Collections.Concurrent.ConcurrentDictionary`2")
                return t.TypeArguments[0].SpecialType == SpecialType.System_String ? Keys.Strings : null;
        return null;
    }

    // What is gone through: a table, or its Keys or Values (the table's own order); the table and its type, or null.
    static (IOperation Table, ITypeSymbol Type)? Ordered(IOperation? operation)
    {
        if (operation == null) return null;
        operation = Differences.Inner(operation);
        if (operation is IPropertyReferenceOperation { Property.Name: "Keys" or "Values", Instance: { } instance } && KeysOf(Differences.Inner(instance).Type) != null)
            return (Differences.Inner(instance), Differences.Inner(instance).Type!);
        return KeysOf(operation.Type) != null ? (operation, operation.Type!) : null;
    }

    // The field, property, local or parameter a value is.
    static ISymbol? SymbolOf(IOperation? operation) => operation == null ? null : Differences.Inner(operation) switch
    {
        ILocalReferenceOperation local => local.Local,
        IFieldReferenceOperation field => field.Field,
        IPropertyReferenceOperation { Arguments.Length: 0 } property => property.Property,
        IParameterReferenceOperation parameter => parameter.Parameter,
        _ => null,
    };

    // What a value is assigned to: a variable's initializer, a field's, an assignment's target.
    static ISymbol? Target(IOperation value)
    {
        var parent = Differences.Outer(value);
        return parent switch
        {
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } => declarator.Symbol,
            IVariableInitializerOperation { Parent: IVariableDeclarationOperation declaration } => declaration.Declarators.FirstOrDefault()?.Symbol,
            IFieldInitializerOperation field => field.InitializedFields.FirstOrDefault(),
            IPropertyInitializerOperation property => property.InitializedProperties.FirstOrDefault(),
            ISimpleAssignmentOperation assignment when Differences.Inner(assignment.Value) == value => SymbolOf(assignment.Target),
            _ => null,
        };
    }

    // The table an Add or an indexer is on: a variable's, or the one an initializer makes (new Hashtable { { "a", 1 } }).
    static ISymbol? TableOf(IOperation? instance)
    {
        if (instance == null) return null;
        if (Differences.Inner(instance) is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ImplicitReceiver })
        {
            for (var o = instance.Parent; o != null; o = o.Parent)
                if (o is IObjectCreationOperation creation) return Target(creation);
            return null;
        }
        return SymbolOf(instance);
    }

    static bool IsString(IOperation? key) => key != null && Differences.Inner(key) is { } inner && (inner.Type?.SpecialType == SpecialType.System_String || Differences.Constant(inner) != null);

    // table.Add("key", value).
    static void Keyed(IInvocationOperation invocation, ConcurrentDictionary<ISymbol, byte> strings)
    {
        if (invocation.TargetMethod.Name != "Add" || KeysOf(invocation.TargetMethod.ContainingType) != Keys.Unknown) return;
        if (!IsString(invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value)) return;
        if (TableOf(invocation.Instance) is { } table) strings.TryAdd(table, 0);
    }

    // table["key"] = value (and read: the same keys).
    static void Indexed(IPropertyReferenceOperation reference, ConcurrentDictionary<ISymbol, byte> strings)
    {
        if (!reference.Property.IsIndexer || KeysOf(reference.Property.ContainingType) != Keys.Unknown) return;
        if (!IsString(reference.Arguments.FirstOrDefault()?.Value)) return;
        if (TableOf(reference.Instance) is { } table) strings.TryAdd(table, 0);
    }

    // new Hashtable(StringComparer.OrdinalIgnoreCase), new Hashtable(CaseInsensitiveHashCodeProvider..., ...).
    static void Created(IObjectCreationOperation creation, ConcurrentDictionary<ISymbol, byte> strings)
    {
        if (KeysOf(creation.Type) != Keys.Unknown) return;
        if (!creation.Arguments.Any(a => Differences.Inner(a.Value).Type is { } t && (Differences.DerivesFrom(t, "System.StringComparer") ||
                Differences.DerivesFrom(t, "System.Collections.CaseInsensitiveHashCodeProvider") || Differences.DerivesFrom(t, "System.Collections.CaseInsensitiveComparer")))) return;
        if (Target(creation) is { } table) strings.TryAdd(table, 0);
    }

    // foreach (DictionaryEntry entry in table) { list.Add(...); }, foreach (string key in table.Keys) { sb.Append(key); }.
    static void Loop(IForEachLoopOperation loop, ConcurrentBag<Candidate> candidates)
    {
        if (Ordered(loop.Collection) is not { } ordered) return;
        var shown = loop.LoopControlVariable is IVariableDeclaratorOperation { Symbol.Type.SpecialType: SpecialType.System_String }
            || loop.Body.Descendants().OfType<IConversionOperation>().Any(c => c.Type?.SpecialType == SpecialType.System_String &&
                Differences.Inner(c.Operand) is IPropertyReferenceOperation { Property.Name: "Key", Property.ContainingType.Name: "DictionaryEntry" });
        if (!OrderShows(loop)) return;
        candidates.Add(new Candidate(loop.Collection.Syntax, SymbolOf(ordered.Table), ordered.Type, shown));
    }

    // The loop's body does what keeps the items' order: writes, adds to a list (not one sorted later, nor a dictionary or a
    // set), yields, joins text.
    static bool OrderShows(IForEachLoopOperation loop)
    {
        var body = loop.Body.Descendants().ToList();
        if (body.OfType<IReturnOperation>().Any(r => r.Kind == OperationKind.YieldReturn)) return true;
        if (body.OfType<ICompoundAssignmentOperation>().Any(a => a.OperatorKind is BinaryOperatorKind.Add or BinaryOperatorKind.Concatenate && a.Target.Type?.SpecialType == SpecialType.System_String)) return true;
        foreach (var call in body.OfType<IInvocationOperation>())
        {
            switch (call.TargetMethod.Name)
            {
                case "Append" or "AppendLine" or "AppendFormat" or "Write" or "WriteLine" or "Concat":
                    return true;
                case "Add" or "AddRange" or "Insert" or "Push" or "Enqueue":
                    var receiver = call.Instance != null ? Differences.Inner(call.Instance).Type : null;
                    if (receiver == null || IsUnordered(receiver)) continue;
                    if (SymbolOf(call.Instance) is { } list && SortedAfter(loop, list)) continue;
                    return true;
            }
        }
        return false;
    }

    // A dictionary or a set: adding to it does not keep an order.
    static bool IsUnordered(ITypeSymbol type) =>
        type.AllInterfaces.Concat(type is INamedTypeSymbol { TypeKind: TypeKind.Interface } i ? new[] { i } : Array.Empty<INamedTypeSymbol>())
            .Any(i => Differences.FullName(i.OriginalDefinition) is "System.Collections.IDictionary" or "System.Collections.Generic.IDictionary`2" or "System.Collections.Generic.ISet`1");

    // The list is sorted after the loop, in the same method (list.Sort(), Array.Sort(list), list.OrderBy(...)).
    static bool SortedAfter(IForEachLoopOperation loop, ISymbol list)
    {
        IOperation root = loop;
        while (root.Parent != null) root = root.Parent;
        return root.Descendants().OfType<IInvocationOperation>().Any(i => i.Syntax.SpanStart > loop.Syntax.Span.End &&
            i.TargetMethod.Name is "Sort" or "OrderBy" or "OrderByDescending" &&
            (SymbolEqualityComparer.Default.Equals(SymbolOf(i.Instance), list) || i.Arguments.Any(a => SymbolEqualityComparer.Default.Equals(SymbolOf(a.Value), list))));
    }

    // string.Join(", ", table.Keys.Cast<string>()), table.Keys.Cast<string>().First(), Take, ElementAt.
    static void Used(IInvocationOperation invocation, ConcurrentBag<Candidate> candidates)
    {
        var method = invocation.TargetMethod;
        var joined = method.Name == "Join" && method.ContainingType?.SpecialType == SpecialType.System_String;
        var positional = method.Name is "First" or "FirstOrDefault" or "Last" or "LastOrDefault" or "ElementAt" or "ElementAtOrDefault" or "Take" or "Skip"
                         && method.ContainingType is { Name: "Enumerable" };
        if (!joined && !positional) return;
        foreach (var argument in joined ? invocation.Arguments.Skip(1) : invocation.Arguments.Take(1))
        {
            if (Through(argument.Value) is not { } ordered) continue;
            candidates.Add(new Candidate(invocation.Syntax, SymbolOf(ordered.Table), ordered.Type, false));
            return;
        }
        // An extension method's receiver in Visual Basic (its Instance).
        if (positional && invocation.Instance != null && Through(invocation.Instance) is { } through)
            candidates.Add(new Candidate(invocation.Syntax, SymbolOf(through.Table), through.Type, false));
    }

    // A table, or LINQ over it that keeps its order (Cast, OfType, Select, Where, Distinct), not one that sorts it.
    static (IOperation Table, ITypeSymbol Type)? Through(IOperation value)
    {
        var inner = Differences.Inner(value);
        while (inner is IInvocationOperation { TargetMethod: { ContainingType.Name: "Enumerable", Name: "Cast" or "OfType" or "Select" or "Where" or "Distinct" or "AsEnumerable" } } linq)
        {
            var source = linq.Instance ?? linq.Arguments.FirstOrDefault()?.Value;
            if (source == null) return null;
            inner = Differences.Inner(source);
        }
        return Ordered(inner);
    }

    // list.DataSource = table (a drop-down's items in the table's order).
    static void Bound(ISimpleAssignmentOperation assignment, ConcurrentBag<Candidate> candidates)
    {
        if (Differences.Inner(assignment.Target) is not IPropertyReferenceOperation { Property.Name: "DataSource" }) return;
        if (Through(assignment.Value) is not { } ordered) return;
        candidates.Add(new Candidate(assignment.Syntax, SymbolOf(ordered.Table), ordered.Type, false));
    }
}
