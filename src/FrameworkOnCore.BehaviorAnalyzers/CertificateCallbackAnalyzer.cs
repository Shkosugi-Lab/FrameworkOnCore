using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace FrameworkOnCore.BehaviorAnalyzers;

/// <summary>
/// ServicePointManager.ServerCertificateValidationCallback set (=, +=) in an application that calls servers with
/// HttpClient or a WCF client (ClientBase&lt;T&gt;, ChannelFactory&lt;T&gt;). On .NET Framework they went through
/// HttpWebRequest, which asks the callback (a test server's own certificate accepted); on .NET they do not ("Settings on
/// ServicePointManager no longer affect SslStream or HttpClient", .NET's SYSLIB0014): the call fails ("The SSL connection
/// could not be established") where it worked. WebRequest and WebClient still ask it. FOC1106 at the assignment, when the
/// compilation creates one of those clients (at its end); not otherwise.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp, LanguageNames.VisualBasic)]
public sealed class CertificateCallbackAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "FOC1106";

    static readonly DiagnosticDescriptor Rule = Differences.Rule(Id, "ServicePointManager's certificate callback, which HttpClient and WCF do not ask on .NET",
        "ServicePointManager.ServerCertificateValidationCallback, which .NET's HttpClient and WCF clients do not ask: {0}", compilationEnd: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            var assignments = new ConcurrentBag<(SyntaxNode At, IPropertySymbol Property)>();
            var clients = 0;
            start.RegisterOperationAction(c =>
            {
                var assignment = (IAssignmentOperation)c.Operation;
                if (Differences.Inner(assignment.Target) is IPropertyReferenceOperation { Property: { Name: "ServerCertificateValidationCallback", ContainingType.Name: "ServicePointManager" } property })
                    assignments.Add((assignment.Syntax, property));
            }, OperationKind.SimpleAssignment, OperationKind.CompoundAssignment);
            start.RegisterOperationAction(c =>
            {
                if (IsClient(((IObjectCreationOperation)c.Operation).Type)) System.Threading.Interlocked.Exchange(ref clients, 1);
            }, OperationKind.ObjectCreation);
            start.RegisterCompilationEndAction(end =>
            {
                if (clients == 0) return;
                foreach (var (at, property) in assignments.OrderBy(a => a.At.SyntaxTree.FilePath, StringComparer.Ordinal).ThenBy(a => a.At.SpanStart))
                    end.ReportDiagnostic(Differences.Create(Rule, at, property));
            });
        });
    }

    // HttpClient (and a handler of its), a WCF client (a proxy: ClientBase<T>'s), a channel factory.
    static bool IsClient(ITypeSymbol? type)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            var name = Differences.FullName(t.OriginalDefinition);
            if (name is "System.Net.Http.HttpClient" or "System.Net.Http.HttpClientHandler" or "System.Net.Http.WebRequestHandler"
                or "System.ServiceModel.ClientBase`1" or "System.ServiceModel.ChannelFactory`1" or "System.ServiceModel.DuplexClientBase`1") return true;
        }
        return false;
    }
}
