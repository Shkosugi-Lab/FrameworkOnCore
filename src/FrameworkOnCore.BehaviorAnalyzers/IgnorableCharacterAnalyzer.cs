using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace FrameworkOnCore.BehaviorAnalyzers;

/// <summary>
/// A culture-sensitive search or comparison (s.IndexOf("\0"), StartsWith, EndsWith, LastIndexOf, CompareTo,
/// string.Compare, string.Equals or Replace with a culture's StringComparison, CompareInfo's IndexOf, IsPrefix, IsSuffix,
/// Compare; Visual Basic's InStr and StrComp with CompareMethod.Text) of a text the code writes that has a character the
/// collation ignores on one and not on the other: ICU's (.NET on Linux) or Windows' NLS (.NET Framework's; the converted
/// application's on Windows, which it runs with NLS). "abc".IndexOf("\0") is 0 on Linux (ICU ignores the control
/// characters, U+200B), -1 on Windows; "₽ 100".IndexOf("₽") the other way (NLS ignores the characters its tables do not
/// have: Unicode's newer ones). FOC1104 at the call. Not: a char's search (IndexOf('\0'): ordinal), an ordinal one
/// (StringComparison.Ordinal, CompareOptions.Ordinal), Contains and Replace(string, string) (ordinal), a character both
/// ignore (U+00AD the soft hyphen, U+200D, U+FEFF) or neither does.
/// The characters (BMP, assigned in .NET 10's Unicode) were measured: a character c is ignored when Compare("x" + c + "y",
/// "xy") is 0 and IndexOf("xy", c) is 0, with the invariant culture, en-US, ja-JP and de-DE, by .NET 10 on Windows 11 with
/// ICU and with NLS (System.Globalization.UseNls; .NET Framework 4.8 on Windows 8 and later sorts with the system's NLS).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class IgnorableCharacterAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "FOC1104";

    static readonly DiagnosticDescriptor Rule = Differences.Rule(Id, "A culture-sensitive search of a character ICU ignores otherwise than NLS",
        "A culture-sensitive search or comparison of a character ICU (Linux) ignores otherwise than NLS (Windows): {0}");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    // The characters one of ICU and NLS ignores and the other does not (inclusive ranges, in order).
    static readonly (int From, int To)[] differ =
    {
        (0x0000, 0x0008), (0x000E, 0x001F), (0x007F, 0x0084), (0x0086, 0x009F), (0x037F, 0x037F), (0x0488, 0x0489), (0x0524, 0x0525), (0x0528, 0x052F),
        (0x0560, 0x0560), (0x0588, 0x0588), (0x058D, 0x058F), (0x0591, 0x05AF), (0x05BD, 0x05BD), (0x05C4, 0x05C5), (0x05EF, 0x05EF), (0x0600, 0x0603),
        (0x0610, 0x061A), (0x061D, 0x061D), (0x06D6, 0x06DD), (0x06DF, 0x06E4), (0x06E7, 0x06E8), (0x06EA, 0x06ED), (0x070F, 0x070F), (0x0740, 0x0740),
        (0x0743, 0x0744), (0x0747, 0x074A), (0x07FA, 0x07FA), (0x07FD, 0x07FF), (0x0860, 0x086A), (0x0870, 0x088E), (0x0897, 0x0897), (0x089E, 0x08C9),
        (0x08E3, 0x08E9), (0x08F0, 0x08F2), (0x08F4, 0x0900), (0x0951, 0x0952), (0x0978, 0x0978), (0x0980, 0x0980), (0x09FB, 0x09FE), (0x0A76, 0x0A76),
        (0x0AF0, 0x0AF0), (0x0AF9, 0x0AFF), (0x0B55, 0x0B55), (0x0C00, 0x0C00), (0x0C04, 0x0C04), (0x0C34, 0x0C34), (0x0C3C, 0x0C3C), (0x0C5A, 0x0C5A),
        (0x0C5D, 0x0C5D), (0x0C77, 0x0C77), (0x0C80, 0x0C81), (0x0C84, 0x0C84), (0x0CDD, 0x0CDD), (0x0CF3, 0x0CF3), (0x0D00, 0x0D01), (0x0D04, 0x0D04),
        (0x0D3B, 0x0D3C), (0x0D4F, 0x0D4F), (0x0D54, 0x0D56), (0x0D58, 0x0D5F), (0x0D76, 0x0D78), (0x0D81, 0x0D81), (0x0DE6, 0x0DEF), (0x0E86, 0x0E86),
        (0x0E89, 0x0E89), (0x0E8C, 0x0E8C), (0x0E8E, 0x0E93), (0x0E98, 0x0E98), (0x0EA0, 0x0EA0), (0x0EA8, 0x0EA9), (0x0EAC, 0x0EAC), (0x0EBA, 0x0EBA),
        (0x0ECC, 0x0ECC), (0x0ECE, 0x0ECE), (0x0EDE, 0x0EDF), (0x0F18, 0x0F19), (0x0F35, 0x0F35), (0x0F37, 0x0F37), (0x0F3E, 0x0F3F), (0x0F86, 0x0F87),
        (0x0FC6, 0x0FC6), (0x10C7, 0x10C7), (0x10CD, 0x10CD), (0x10FD, 0x10FF), (0x13F5, 0x13F5), (0x13F8, 0x13FD), (0x16F1, 0x16F8), (0x170D, 0x170D),
        (0x1715, 0x1715), (0x171F, 0x171F), (0x17B4, 0x17B5), (0x17D3, 0x17D3), (0x1806, 0x1806), (0x180A, 0x180A), (0x180E, 0x180E), (0x1878, 0x1878),
        (0x191D, 0x191E), (0x1A7F, 0x1A7F), (0x1AB0, 0x1ACE), (0x1B4C, 0x1B4C), (0x1B4E, 0x1B4F), (0x1B6B, 0x1B73), (0x1B7D, 0x1B7F), (0x1BAB, 0x1BAD),
        (0x1BBA, 0x1BBF), (0x1C80, 0x1C8A), (0x1C90, 0x1CBA), (0x1CBD, 0x1CC7), (0x1CD0, 0x1CE8), (0x1CF3, 0x1CF3), (0x1CF5, 0x1CF6), (0x1CFA, 0x1CFA),
        (0x1DE7, 0x1DFB), (0x200B, 0x200B), (0x20B6, 0x20B8), (0x20BB, 0x20C0), (0x218A, 0x218B), (0x23F4, 0x23FF), (0x2427, 0x2429), (0x26BD, 0x26BF),
        (0x2700, 0x2700), (0x2795, 0x2797), (0x27B0, 0x27B0), (0x27BF, 0x27BF), (0x27CB, 0x27CB), (0x27CD, 0x27CD), (0x2B4D, 0x2B4F), (0x2B5A, 0x2B73),
        (0x2B76, 0x2B95), (0x2B97, 0x2BFF), (0x2C2F, 0x2C2F), (0x2C5F, 0x2C5F), (0x2CF2, 0x2CF3), (0x2D27, 0x2D27), (0x2D2D, 0x2D2D), (0x2D66, 0x2D67),
        (0x2D7F, 0x2D7F), (0x2E32, 0x2E5D), (0x312E, 0x312F), (0x3190, 0x3191), (0x31BB, 0x31BF), (0x31E4, 0x31E5), (0x32FF, 0x32FF), (0xA660, 0xA661),
        (0xA670, 0xA672), (0xA674, 0xA67B), (0xA698, 0xA69F), (0xA78F, 0xA78F), (0xA792, 0xA79F), (0xA7AA, 0xA7CD), (0xA7D0, 0xA7D1), (0xA7D3, 0xA7D3),
        (0xA7D5, 0xA7DC), (0xA7F2, 0xA7F9), (0xA82C, 0xA82C), (0xA836, 0xA839), (0xA8C5, 0xA8C5), (0xA8F8, 0xA8FA), (0xA8FC, 0xA8FF), (0xA9E0, 0xA9FE),
        (0xAA7C, 0xAA7F), (0xAAE0, 0xAAF6), (0xAB30, 0xAB6B), (0xAB70, 0xABBF), (0xFBB2, 0xFBC2), (0xFD40, 0xFD4F), (0xFDCF, 0xFDCF), (0xFDFE, 0xFDFF),
        (0xFE21, 0xFE21), (0xFE23, 0xFE27), (0xFE29, 0xFE29), (0xFE2E, 0xFE2E), (0xFE73, 0xFE73), (0xFFFC, 0xFFFD),
    };

    /// <summary>Whether ICU and NLS ignore the character otherwise.</summary>
    public static bool Differs(char c)
    {
        int low = 0, high = differ.Length - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (c < differ[middle].From) high = middle - 1;
            else if (c > differ[middle].To) low = middle + 1;
            else return true;
        }
        return false;
    }

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterOperationAction(Analyze, OperationKind.Invocation);
    }

    static void Analyze(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!CultureSensitive(invocation)) return;
        var texts = invocation.Arguments.Select(a => a.Value).Where(v => v.Type?.SpecialType == SpecialType.System_String);
        if (invocation.Instance != null) texts = texts.Prepend(invocation.Instance);
        if (!texts.Select(Differences.Constant).Any(t => t != null && t.Any(Differs))) return;
        context.ReportDiagnostic(Differences.Create(Rule, invocation.Syntax, invocation.TargetMethod));
    }

    static bool CultureSensitive(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        var type = method.ContainingType;
        if (type == null) return false;
        var typeName = Differences.FullName(type);
        var comparison = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Type is { Name: "StringComparison" });
        var options = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Type is { Name: "CompareOptions" });
        // A StringComparison of a culture's (CurrentCulture, CurrentCultureIgnoreCase, InvariantCulture, InvariantCultureIgnoreCase:
        // 0-3), CompareOptions not ordinal (Ordinal 0x40000000, OrdinalIgnoreCase 0x10000000); not one the code does not tell.
        bool Culture() =>
            comparison != null ? comparison.Value.ConstantValue is { HasValue: true, Value: int c } && c <= 3
            : options == null || options.Value.ConstantValue is { HasValue: true, Value: int o } && (o & 0x50000000) == 0;
        bool HasString(int ordinal) => method.Parameters.Length > ordinal && method.Parameters[ordinal].Type.SpecialType == SpecialType.System_String;
        switch (typeName)
        {
            case "System.String":
                switch (method.Name)
                {
                    // s.IndexOf(string ...), not IndexOf(char ...): ordinal.
                    case "IndexOf" or "LastIndexOf" or "StartsWith" or "EndsWith" when !method.IsStatic && HasString(0):
                        return Culture();
                    case "CompareTo" when !method.IsStatic:
                        return true;
                    case "Compare" when method.IsStatic:
                        return Culture();
                    // Equals and Replace are ordinal unless told otherwise.
                    case "Equals" or "Replace" when comparison != null || method.Parameters.Any(p => p.Type.Name == "CultureInfo"):
                        return comparison == null || Culture();
                    default:
                        return false;
                }
            case "System.Globalization.CompareInfo":
                return method.Name is "IndexOf" or "LastIndexOf" or "IsPrefix" or "IsSuffix" or "Compare" && HasString(0) && HasString(1) && Culture();
            // Visual Basic's InStr, InStrRev, StrComp with CompareMethod.Text (1); Binary is ordinal.
            case "Microsoft.VisualBasic.Strings":
                return method.Name is "InStr" or "InStrRev" or "StrComp" &&
                       invocation.Arguments.FirstOrDefault(a => a.Parameter?.Type is { Name: "CompareMethod" }) is { } compare &&
                       compare.ArgumentKind != ArgumentKind.DefaultValue && compare.Value.ConstantValue is { HasValue: true, Value: int text } && text == 1;
            default:
                return false;
        }
    }
}
