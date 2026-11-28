using System.Collections.Immutable;
using FrameworkOnCore.BehaviorAnalyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.VisualBasic;
using static FrameworkOnCore.Tests.AnalyzerHarness;

namespace FrameworkOnCore.Tests;

/// <summary>
/// FOC1101-1107 (FrameworkOnCore.BehaviorAnalyzers): where the code depends on what .NET's runtime does otherwise than .NET
/// Framework. Each one's findings, and the near misses it must leave: the code that gives the same result on both.
/// </summary>
public class BehaviorAnalyzerTests
{
    static readonly MetadataReference[] framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();

    static List<string> Found(DiagnosticAnalyzer analyzer, string body, string usings = "") =>
        Run(analyzer, $"using System; using System.Collections; using System.Collections.Generic; using System.Linq; using System.Text; {usings}\npublic class C {{ {body} }}")
            .Select(d => d.At).ToList();

    // Visual Basic's: a source compiled as the converted build compiles it, against the running .NET.
    static List<string> FoundVb(DiagnosticAnalyzer analyzer, string source)
    {
        var tree = VisualBasicSyntaxTree.ParseText(source);
        var compilation = VisualBasicCompilation.Create("App", [tree], framework,
            new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary, globalImports: GlobalImport.Parse("System", "System.Collections", "System.Net", "Microsoft.VisualBasic")));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return compilation.WithAnalyzers(ImmutableArray.Create(analyzer)).GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult()
            .OrderBy(d => d.Location.SourceSpan.Start).Select(d => tree.GetText().ToString(d.Location.SourceSpan)).ToList();
    }

    // ---- FOC1101: an exception's message compared with a text

    [Fact]
    public void An_exception_s_message_compared_with_a_text_is_found()
    {
        var found = Found(new ExceptionMessageAnalyzer(), """
            bool F(string s) {
              try { int.Parse(s); return true; }
              catch (FormatException ex) when (ex.Message == "Input string was not in a correct format.") { return false; }
              catch (Exception ex) {
                if (ex.Message.Contains("書式")) return false;
                if (ex.InnerException?.Message.StartsWith("Value") == true) return false;
                if (string.Equals(ex.Message, "Overflow", StringComparison.Ordinal)) return false;
                if (ex.Message.ToLower().IndexOf("parameter name") >= 0) return false;
                if (System.Text.RegularExpressions.Regex.IsMatch(ex.Message, "^Index")) return false;
                switch (ex.Message) { case "Specified argument was out of the range of valid values.": return false; }
                return ex.Message is "x";
              }
            }
            """);
        Assert.Equal([
            "ex.Message == \"Input string was not in a correct format.\"",
            "ex.Message.Contains(\"書式\")",
            ".Message.StartsWith(\"Value\")",
            "string.Equals(ex.Message, \"Overflow\", StringComparison.Ordinal)",
            "ex.Message.ToLower().IndexOf(\"parameter name\")",
            "System.Text.RegularExpressions.Regex.IsMatch(ex.Message, \"^Index\")",
            "ex.Message",
            "ex.Message is \"x\"",
        ], found);
    }

    [Fact]
    public void A_message_shown_an_application_s_own_exception_and_its_own_text_are_left()
    {
        Assert.Empty(Found(new ExceptionMessageAnalyzer(), """
            class OrderException : Exception { public OrderException(string m) : base(m) { } }
            string Shown(Exception ex) => "Error: " + ex.Message;
            bool Empty(Exception ex) => ex.Message == "" || string.IsNullOrEmpty(ex.Message);
            bool Own(OrderException ex) => ex.Message == "No stock";
            void Throw() { throw new InvalidOperationException("Not found: order"); }
            bool Thrown(Exception ex) => ex.Message.StartsWith("Not found");
            bool Data(System.Data.Common.DbException ex) => ex.Message.Contains("deadlock");
            bool Other(string message) => message == "x";
            string Lines(Exception ex) => ex.Message.Replace("\r\n", "\n") + ex.Message.Split('\n')[0] + ex.Message.IndexOf(": ");
            """));
    }

    [Fact]
    public void Visual_basic_s_comparisons_of_a_message_are_found() =>
        Assert.Equal(["ex.Message = \"Input string was not in a correct format.\"", "ex.Message Like \"*format*\"", "InStr(ex.Message, \"format\")"],
            FoundVb(new ExceptionMessageAnalyzer(), """
                Public Class C
                  Function F(s As String) As Boolean
                    Try
                      Integer.Parse(s)
                    Catch ex As FormatException
                      If ex.Message = "Input string was not in a correct format." Then Return False
                      If ex.Message Like "*format*" Then Return False
                      If InStr(ex.Message, "format") > 0 Then Return False
                    End Try
                    Return True
                  End Function
                End Class
                """));

    // ---- FOC1102: a string's hash code

    [Fact]
    public void A_string_s_hash_code_used_for_its_value_is_found() =>
        Assert.Equal(["key.GetHashCode()", "StringComparer.OrdinalIgnoreCase.GetHashCode(key)", "EqualityComparer<string>.Default.GetHashCode(key)"],
            Found(new StringHashAnalyzer(), """
                string File(string key) => "cache_" + key.GetHashCode() + ".bin";
                int Server(string key) => Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(key)) % 4;
                Random Seeded(string key) => new Random(EqualityComparer<string>.Default.GetHashCode(key));
                """));

    [Fact]
    public void A_hash_code_in_a_hash_code_or_compared_with_another_is_left() =>
        Assert.Empty(Found(new StringHashAnalyzer(), """
            string name = "";
            public override int GetHashCode() => name.GetHashCode() ^ 17;
            public override bool Equals(object o) => o is C c && c.name.GetHashCode() == name.GetHashCode();
            sealed class Comparer : IEqualityComparer<string>
            {
                public bool Equals(string a, string b) => a == b;
                int IEqualityComparer<string>.GetHashCode(string s) => StringComparer.Ordinal.GetHashCode(s);
            }
            int Number(int i) => i.GetHashCode();
            """));

    [Fact]
    public void Visual_basic_s_comparer_implementing_get_hash_code_is_left() =>
        Assert.Equal(["s.GetHashCode()"], FoundVb(new StringHashAnalyzer(), """
            Public Class KeyComparer
              Implements System.Collections.Generic.IEqualityComparer(Of String)
              Public Function Equals1(a As String, b As String) As Boolean Implements System.Collections.Generic.IEqualityComparer(Of String).Equals
                Return a = b
              End Function
              Public Function Hash(s As String) As Integer Implements System.Collections.Generic.IEqualityComparer(Of String).GetHashCode
                Return s.GetHashCode()
              End Function
              Public Function Name(s As String) As String
                Return "f" & s.GetHashCode()
              End Function
            End Class
            """));

    // ---- FOC1103: a hash table with strings for keys gone through in its order

    [Fact]
    public void A_hashtable_with_string_keys_gone_through_where_its_order_shows_is_found() =>
        Assert.Equal(["table", "names.Keys", "list.DataSource = table", "concurrent", "string.Join(\",\", table.Keys.Cast<string>())"],
            Found(new HashOrderAnalyzer(), """
                Hashtable table = new Hashtable();
                System.Collections.Specialized.StringDictionary names = new System.Collections.Specialized.StringDictionary();
                System.Collections.Concurrent.ConcurrentDictionary<string, int> concurrent = new();
                class ListControl { public object DataSource { get; set; } }
                string F(ListControl list)
                {
                    table.Add("b", 2);
                    var text = new StringBuilder();
                    foreach (DictionaryEntry e in table) text.Append(e.Key);
                    var keys = new List<string>();
                    foreach (string k in names.Keys) keys.Add(k);
                    list.DataSource = table;
                    foreach (var p in concurrent) text.Append(p.Key);
                    return string.Join(",", table.Keys.Cast<string>()) + keys.Count;
                }
                """));

    [Fact]
    public void Dictionaries_sorted_lists_lookups_and_other_keys_are_left() =>
        Assert.Empty(Found(new HashOrderAnalyzer(), """
            Hashtable byId = new Hashtable();
            Hashtable unknown;
            Dictionary<string, int> dictionary = new();
            HashSet<string> set = new();
            int F()
            {
                byId.Add(1, "a");
                byId[2] = "b";
                var text = new StringBuilder();
                foreach (DictionaryEntry e in byId) text.Append(e.Value);
                foreach (var p in dictionary) text.Append(p.Key);
                foreach (var s in set) text.Append(s);
                var copy = new Hashtable(StringComparer.Ordinal);
                var sorted = new List<string>();
                foreach (DictionaryEntry e in copy) sorted.Add((string)e.Key);
                sorted.Sort();
                var other = new Dictionary<string, object>();
                foreach (DictionaryEntry e in copy) other.Add((string)e.Key, e.Value);
                var total = 0;
                foreach (DictionaryEntry e in copy) total += (int)e.Value;
                foreach (DictionaryEntry e in unknown) text.Append(e.Key);
                return total + text.Length;
            }
            """));

    // ---- FOC1104: a culture-sensitive search of a character ICU and NLS ignore otherwise

    [Fact]
    public void A_culture_sensitive_search_of_an_ignored_character_is_found() =>
        Assert.Equal(["s.IndexOf(\"\\0\")", "s.StartsWith(\"\\u200B\")", "\"ab\\u200Bc\".IndexOf(s)", "string.Compare(s, \"\\u0001\")",
                "s.EndsWith(\"\\0\", StringComparison.CurrentCulture)", "System.Globalization.CultureInfo.CurrentCulture.CompareInfo.IndexOf(s, \"\\u20BD\")"],
            Found(new IgnorableCharacterAnalyzer(), """
                void F(string s)
                {
                    s.IndexOf("\0");
                    s.StartsWith("\u200B");
                    "ab\u200Bc".IndexOf(s);
                    string.Compare(s, "\u0001");
                    s.EndsWith("\0", StringComparison.CurrentCulture);
                    System.Globalization.CultureInfo.CurrentCulture.CompareInfo.IndexOf(s, "\u20BD");
                }
                """));

    [Fact]
    public void Ordinal_char_and_same_ignored_searches_are_left() =>
        Assert.Empty(Found(new IgnorableCharacterAnalyzer(), """
            void F(string s)
            {
                s.IndexOf('\0');
                s.IndexOf("\0", StringComparison.Ordinal);
                s.Contains("\0");
                s.Replace("\0", "");
                s.IndexOf("\u00AD");
                s.StartsWith("\uFEFF");
                s.IndexOf("\r\n");
                s.IndexOf("abc");
                string.CompareOrdinal(s, "\0");
                System.Globalization.CultureInfo.CurrentCulture.CompareInfo.IndexOf(s, "\0", System.Globalization.CompareOptions.Ordinal);
            }
            """));

    [Fact]
    public void Visual_basic_s_text_comparison_of_an_ignored_character_is_found() =>
        Assert.Equal(["InStr(s, Chr(0), CompareMethod.Text)"], FoundVb(new IgnorableCharacterAnalyzer(), """
            Public Class C
              Sub F(s As String)
                Dim a = InStr(s, Chr(0), CompareMethod.Text)
                Dim b = InStr(s, Chr(0))
              End Sub
            End Class
            """));

    [Fact]
    public void The_measured_characters_are_those_ignored_otherwise()
    {
        Assert.True(IgnorableCharacterAnalyzer.Differs('\0'));
        Assert.True(IgnorableCharacterAnalyzer.Differs('\u200B'));
        Assert.True(IgnorableCharacterAnalyzer.Differs('\u20BD'));
        Assert.False(IgnorableCharacterAnalyzer.Differs('\u00AD'));
        Assert.False(IgnorableCharacterAnalyzer.Differs('\uFEFF'));
        Assert.False(IgnorableCharacterAnalyzer.Differs('\u200D'));
        Assert.False(IgnorableCharacterAnalyzer.Differs('\n'));
        Assert.False(IgnorableCharacterAnalyzer.Differs('a'));
    }

    // ---- FOC1105, FOC1106: ServicePointManager

    [Fact]
    public void Ssl3_given_to_the_security_protocol_is_found() =>
        Assert.Equal(["ServicePointManager.SecurityProtocol = SecurityProtocolType.Ssl3 | SecurityProtocolType.Tls", "ServicePointManager.SecurityProtocol |= SecurityProtocolType.Ssl3"],
            Found(new SecurityProtocolAnalyzer(), """
                void F()
                {
                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Ssl3 | SecurityProtocolType.Tls;
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Ssl3;
                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                }
                """, "using System.Net;"));

    [Fact]
    public void Visual_basic_s_ssl3_or_ed_in_is_found() =>
        Assert.Equal(["ServicePointManager.SecurityProtocol = ServicePointManager.SecurityProtocol Or SecurityProtocolType.Ssl3"],
            FoundVb(new SecurityProtocolAnalyzer(), """
                Public Class C
                  Sub F()
                    ServicePointManager.SecurityProtocol = ServicePointManager.SecurityProtocol Or SecurityProtocolType.Ssl3
                    ServicePointManager.SecurityProtocol = ServicePointManager.SecurityProtocol Or SecurityProtocolType.Tls12
                  End Sub
                End Class
                """));

    const string Callback = """
        void Trust() { ServicePointManager.ServerCertificateValidationCallback = (s, c, ch, e) => true; }
        """;

    [Fact]
    public void A_certificate_callback_with_http_client_is_found() =>
        Assert.Equal(["ServicePointManager.ServerCertificateValidationCallback = (s, c, ch, e) => true"],
            Found(new CertificateCallbackAnalyzer(), Callback + "\nobject Client() => new System.Net.Http.HttpClient();", "using System.Net;"));

    [Fact]
    public void A_certificate_callback_with_web_requests_only_is_left() =>
        Assert.Empty(Found(new CertificateCallbackAnalyzer(), Callback + "\nobject Request() => WebRequest.Create(\"https://example.com/\");", "using System.Net;"));

    // ---- FOC1107: a DataTable expression that makes text of a value

    [Fact]
    public void A_data_expression_converting_to_text_is_found() =>
        Assert.Equal(["\"Convert(Amount, 'System.String')\"", "\"Convert(Amount, 'System.String') LIKE '0.3*'\"", "\"convert(Price,'System.String') = '1'\""],
            Found(new DataExpressionAnalyzer(), """
                void F(DataTable t)
                {
                    t.Columns.Add("Text", typeof(string), "Convert(Amount, 'System.String')");
                    new DataView(t) { RowFilter = "Convert(Amount, 'System.String') LIKE '0.3*'" };
                    t.Select("convert(Price,'System.String') = '1'");
                    t.Select("Amount > 1.5");
                    t.Compute("Sum(Amount)", "");
                    t.Columns.Add("Whole", typeof(int), "Convert(Amount, 'System.Int32')");
                }
                """, "using System.Data;"));
}
