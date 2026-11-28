using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace FrameworkOnCore.Analysis;

/// <summary>
/// A member's documentation id as C#'s compiler writes it, where Roslyn's for a Visual Basic symbol is not one: Visual Basic's
/// tuple types ((Object, Object), ValueTuple(Of Object)) are written "System." with nothing after (ValueTuple.Create's
/// "M:System.ValueTuple.Create``1(``0)~System."), an id no member has: the sources' reading of a Visual Basic call of it had
/// the API missing, the DLL's reading (its ValueTuple`1) available. Tuples written as their ValueTuple, the rest as Roslyn
/// writes it (BinaryScanVersusVisualBasicTests holds it to the DLL's reading).
/// </summary>
static class DocumentationIds
{
    // "System." followed by what ends a type's name: a tuple's id.
    static readonly Regex broken = new(@"System\.(?=[,)}\]@*~]|$)", RegexOptions.Compiled);

    public static string? Of(ISymbol symbol)
    {
        var id = DocumentationCommentId.CreateDeclarationId(symbol);
        return id != null && broken.IsMatch(id) ? Written(symbol) ?? id : id;
    }

    static string? Written(ISymbol symbol)
    {
        var text = new StringBuilder();
        switch (symbol)
        {
            case IMethodSymbol method:
                text.Append("M:").Append(Definition(method.ContainingType)).Append('.')
                    .Append(method.MethodKind switch { MethodKind.Constructor => "#ctor", MethodKind.StaticConstructor => "#cctor", _ => method.MetadataName.Replace('.', '#') });
                if (method.Arity > 0) text.Append("``").Append(method.Arity);
                Parameters(text, method.Parameters);
                if (!method.ReturnsVoid) text.Append('~').Append(Type(method.ReturnType));
                return text.ToString();
            case IPropertySymbol property:
                text.Append("P:").Append(Definition(property.ContainingType)).Append('.').Append(property.MetadataName.Replace('.', '#'));
                Parameters(text, property.Parameters);
                return text.ToString();
            case IFieldSymbol field:
                return $"F:{Definition(field.ContainingType)}.{field.MetadataName}";
            case IEventSymbol @event:
                return $"E:{Definition(@event.ContainingType)}.{@event.MetadataName}";
            case INamedTypeSymbol type:
                return "T:" + Definition(type);
            default:
                return null;
        }
    }

    static void Parameters(StringBuilder text, IReadOnlyList<IParameterSymbol> parameters)
    {
        if (parameters.Count == 0) return;
        text.Append('(').Append(string.Join(",", parameters.Select(p => Type(p.Type) + (p.RefKind != RefKind.None ? "@" : "")))).Append(')');
    }

    // A type's definition, as a member's id names its type: List`1.Enumerator, its namespace's.
    static string Definition(INamedTypeSymbol type)
    {
        type = Tuple(type).OriginalDefinition;
        var name = type.MetadataName;
        if (type.ContainingType != null) return Definition(type.ContainingType) + "." + name;
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() + "." : "";
        return ns + name;
    }

    static INamedTypeSymbol Tuple(INamedTypeSymbol type) => type.IsTupleType && type.TupleUnderlyingType is { } underlying ? underlying : type;

    // A type in a signature: its arguments in braces (List{`0}), a type's parameter by its number across the types it is in
    // (`0), a method's (``0), arrays, pointers.
    static string Type(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => Type(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]",
        IPointerTypeSymbol pointer => Type(pointer.PointedAtType) + "*",
        ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } parameter => "``" + parameter.Ordinal,
        ITypeParameterSymbol parameter => "`" + (Outer(parameter.ContainingType?.ContainingType) + parameter.Ordinal),
        INamedTypeSymbol named => Named(Tuple(named)),
        _ => type.ToDisplayString(),
    };

    static int Outer(INamedTypeSymbol? type) => type == null ? 0 : type.Arity + Outer(type.ContainingType);

    static string Named(INamedTypeSymbol type)
    {
        var name = type.Name;
        var own = type.TypeArguments;
        var written = own.Length > 0 ? name + "{" + string.Join(",", own.Select(Type)) + "}" : name;
        if (type.ContainingType != null) return Named(Tuple(type.ContainingType)) + "." + written;
        var ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() + "." : "";
        return ns + written;
    }
}
