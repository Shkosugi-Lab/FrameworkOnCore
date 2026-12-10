using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// The services of the WCF tests (WcfServerTests): what experiments/wf4c/wcf-oracle's site has on IIS (site/App_Code/Oracle.cs),
// as a converted application has them: compiled against .NET's WCF client (System.ServiceModel's contracts, its
// OperationContext), CoreWCF's WebGet (System.ServiceModel.Web moved to CoreWCF.Web), System.Web's HttpContext.
namespace FrameworkOnCore.Runtime.Tests.Wcf
{
    using System.ServiceModel;
    using System.ServiceModel.Activation;
    using System.ServiceModel.Channels;
    using System.Web;
    using CoreWCF.Web;

    /// <summary>The application's module: BeginRequest, AuthenticateRequest (a user from X-User), PostAcquireRequestState and EndRequest, as it saw them.</summary>
    public class ProbeModule : IHttpModule
    {
        public void Init(HttpApplication application)
        {
            application.BeginRequest += (s, e) =>
            {
                var context = ((HttpApplication)s).Context;
                context.Items["begin"] = "yes";
                context.Response.AppendHeader("X-Begin", "1");
            };
            application.AuthenticateRequest += (s, e) =>
            {
                var context = ((HttpApplication)s).Context;
                var user = context.Request.Headers["X-User"];
                if (!string.IsNullOrEmpty(user)) context.User = new System.Security.Principal.GenericPrincipal(new System.Security.Principal.GenericIdentity(user, "Probe"), new string[0]);
            };
            application.PostAcquireRequestState += (s, e) =>
            {
                var context = ((HttpApplication)s).Context;
                context.Response.AppendHeader("X-Handler", context.Handler == null ? "null" : context.Handler.GetType().FullName);
                context.Response.AppendHeader("X-Session", context.Session == null ? "null" : "yes");
            };
            application.EndRequest += (s, e) =>
            {
                var context = ((HttpApplication)s).Context;
                context.Response.AppendHeader("X-End", context.Response.StatusCode + " " + context.Response.ContentType);
            };
        }

        public void Dispose() { }
    }

    public static class Inspect
    {
        public static Dictionary<string, object> What()
        {
            var what = new Dictionary<string, object>();
            var http = HttpContext.Current;
            what["httpContext"] = http != null;
            if (http != null)
            {
                what["items.begin"] = http.Items["begin"];
                what["request.path"] = http.Request.Path;
                what["request.filePath"] = http.Request.FilePath;
                what["request.pathInfo"] = http.Request.PathInfo;
                what["request.httpMethod"] = http.Request.HttpMethod;
                what["request.inputStream"] = Try(() => http.Request.InputStream.Length);
                what["user"] = http.User?.Identity.Name;
                what["handler"] = http.Handler?.GetType().FullName;
                what["session"] = http.Session != null;
                if (http.Session != null)
                {
                    var n = (int)(http.Session["n"] ?? 0) + 1;
                    http.Session["n"] = n;
                    what["session.n"] = n;
                    what["session.readOnly"] = http.Session.IsReadOnly;
                }
                http.Response.AppendHeader("X-Op", "1");
                http.Response.Cookies.Add(new HttpCookie("op", "1"));
            }
            var operation = OperationContext.Current;
            what["operationContext"] = operation != null;
            if (operation != null)
            {
                what["op.to"] = Try(() => operation.IncomingMessageHeaders.To.ToString());
                what["op.action"] = Try(() => operation.IncomingMessageHeaders.Action);
                what["op.headerCount"] = Try(() => operation.IncomingMessageHeaders.Count);
                what["op.version"] = Try(() => operation.IncomingMessageVersion.ToString());
                what["op.properties"] = Try(() => string.Join(",", operation.IncomingMessageProperties.Keys.OrderBy(k => k, StringComparer.Ordinal)));
                what["op.via"] = Try(() => operation.IncomingMessageProperties.Via.ToString());
                what["op.remote"] = Try(() =>
                {
                    var remote = (RemoteEndpointMessageProperty)operation.IncomingMessageProperties[RemoteEndpointMessageProperty.Name];
                    return remote.Address + " port>0=" + (remote.Port > 0);
                });
                what["op.httpRequest"] = Try(() =>
                {
                    var request = (HttpRequestMessageProperty)operation.IncomingMessageProperties[HttpRequestMessageProperty.Name];
                    return request.Method + " " + request.QueryString + " X-Custom=" + request.Headers["X-Custom"];
                });
                what["op.httpRequest.type"] = Try(() => operation.IncomingMessageProperties[HttpRequestMessageProperty.Name]?.GetType().FullName);
                what["op.requestContext"] = operation.RequestContext != null;
                what["op.requestMessage.toString"] = Try(() => operation.RequestContext.RequestMessage.ToString());
                what["op.requestMessage.isEmpty"] = Try(() => operation.RequestContext.RequestMessage.IsEmpty);
                what["op.isUserContext"] = Try(() => operation.IsUserContext);
                object existing;
                var response = operation.OutgoingMessageProperties.TryGetValue(HttpResponseMessageProperty.Name, out existing) ? (HttpResponseMessageProperty)existing : new HttpResponseMessageProperty();
                response.Headers["X-OpProperty"] = "1";
                operation.OutgoingMessageProperties[HttpResponseMessageProperty.Name] = response;
            }
            what["factory.log"] = string.Join(" | ", Log.Entries);
            what["setting"] = System.Web.Configuration.WebConfigurationManager.AppSettings["where"];
            return what;
        }

        static object Try(Func<object> get)
        {
            try { return get(); }
            catch (Exception e) { return "!" + e.GetType().Name + ": " + e.Message; }
        }

        public static Stream Json(Dictionary<string, object> what)
        {
            if (WebOperationContext.Current != null) WebOperationContext.Current.OutgoingResponse.ContentType = "application/json; charset=utf-8";
            return new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(what));
        }
    }

    public static class Log
    {
        public static readonly List<string> Entries = new List<string>();
        public static void Add(string entry) { lock (Entries) Entries.Add(entry); }
    }

    [ServiceContract]
    public interface IRest
    {
        [OperationContract, WebGet(UriTemplate = "probe?q={q}")]
        Stream Probe(string q);

        [OperationContract, WebInvoke(Method = "POST", UriTemplate = "post")]
        Stream Post(Stream body);
    }

    [ServiceContract]
    public interface ISoap
    {
        [OperationContract]
        string Probe(string text);
    }

    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.Allowed)]
    public class RestAllowed : IRest
    {
        public Stream Probe(string q) => Inspect.Json(Inspect.What());
        public Stream Post(Stream body)
        {
            var what = Inspect.What();
            what["body"] = new StreamReader(body).ReadToEnd();
            return Inspect.Json(what);
        }
    }

    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.Allowed)]
    public class SoapAllowed : ISoap
    {
        public string Probe(string text)
        {
            var what = Inspect.What();
            what["text"] = text;
            return JsonSerializer.Serialize(what);
        }
    }

    public class NoAttribute : IRest
    {
        public Stream Probe(string q) => Inspect.Json(Inspect.What());
        public Stream Post(Stream body) => Inspect.Json(Inspect.What());
    }

    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.NotAllowed)]
    public class NotAllowed : IRest
    {
        public Stream Probe(string q) => Inspect.Json(Inspect.What());
        public Stream Post(Stream body) => Inspect.Json(Inspect.What());
    }

    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.Required)]
    public class Required : IRest
    {
        public Stream Probe(string q) => Inspect.Json(Inspect.What());
        public Stream Post(Stream body) => Inspect.Json(Inspect.What());
    }

    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.Allowed)]
    public class Made : IRest, ISoap
    {
        public Made() { Log.Add("service constructed"); }
        public Stream Probe(string q) => Inspect.Json(Inspect.What());
        public Stream Post(Stream body) => Inspect.Json(Inspect.What());
        string ISoap.Probe(string text) => JsonSerializer.Serialize(Inspect.What());
    }

    // (CoreWCF hosts a type once: the other .svc files' services are types of their own, as IIS's hosts were each their own)
    public class CodeMade : Made { }
    public class TwiceMade : Made { }

    // netTcpBinding's and basicHttpBinding's (web.config's endpoints)
    public class TcpService : ISoap
    {
        public string Probe(string text)
        {
            var what = Inspect.What();
            what["text"] = text;
            return JsonSerializer.Serialize(what);
        }
    }

    // mojoPortal's kind of factory: what it is called with, and a host of its own that adds a behavior (an inspector: a response header).
    public class Factory : ServiceHostFactory
    {
        public override CoreWCF.ServiceHostBase CreateServiceHost(string constructorString, Uri[] baseAddresses)
        {
            Log.Add("CreateServiceHost(string) " + constructorString);
            return base.CreateServiceHost(constructorString, baseAddresses);
        }

        protected override ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses)
        {
            Log.Add("CreateServiceHost(Type) " + serviceType.Name + " base=" + string.Join(" ", baseAddresses.Select(a => a.ToString())));
            return new Host(serviceType, baseAddresses);
        }
    }

    // mojoPortal's reads its settings (SiteUtils.SslIsAvailable): System.Configuration before ASP.NET's configuration system
    // is set, as the factory runs while the services are added.
    public class SettingsFactory : ServiceHostFactory
    {
        protected override ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses)
        {
            Log.Add("SettingsFactory where=" + System.Web.Configuration.WebConfigurationManager.AppSettings["where"] + " request=" + (HttpContext.Current?.Request.FilePath ?? "none"));
            return new ServiceHost(serviceType, baseAddresses);
        }
    }

    public class Host : ServiceHost
    {
        public Host(Type serviceType, params Uri[] baseAddresses) : base(serviceType, baseAddresses)
        {
            Log.Add("Host() endpoints=" + Description.Endpoints.Count);
            Description.Behaviors.Add(new HeaderBehavior());
        }

        protected override void ApplyConfiguration()
        {
            base.ApplyConfiguration();
            Log.Add("ApplyConfiguration endpoints=" + Description.Endpoints.Count);
        }

        protected override void OnOpening()
        {
            Log.Add("OnOpening");
            base.OnOpening();
        }

        protected override void OnOpened()
        {
            Log.Add("OnOpened");
            base.OnOpened();
        }
    }

    // A host of one instance the factory made (ServiceHost(object, ...): ApplicationServicesHostFactory's kind), of a type
    // without a parameterless constructor.
    [CoreWCF.ServiceBehavior(InstanceContextMode = CoreWCF.InstanceContextMode.Single)]
    public class Single : IRest
    {
        readonly string name;
        public Single(string name) => this.name = name;
        public Stream Probe(string q)
        {
            var what = Inspect.What();
            what["instance"] = name + " " + RuntimeHelpers.GetHashCode(this);
            return Inspect.Json(what);
        }
        public Stream Post(Stream body) => Probe(null);
    }

    public class SingleFactory : WebServiceHostFactory
    {
        protected override ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses) => new WebServiceHost(new Single("made by the factory"), baseAddresses);
    }

    // A factory that adds its endpoint in code (no configuration): the default endpoints, then, are not added.
    public class CodeEndpointFactory : ServiceHostFactory
    {
        protected override ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses)
        {
            var host = new ServiceHost(serviceType, baseAddresses);
            var endpoint = host.AddServiceEndpoint(typeof(IRest), new CoreWCF.WebHttpBinding(), "rest");
            endpoint.EndpointBehaviors.Add(new CoreWCF.Description.WebHttpBehavior(null));
            Log.Add("CodeEndpointFactory endpoints=" + host.Description.Endpoints.Count);
            return host;
        }
    }

    // (an application's behavior, its interfaces moved to CoreWCF's by the converter)
    public class HeaderBehavior : CoreWCF.Description.IServiceBehavior, CoreWCF.Dispatcher.IDispatchMessageInspector
    {
        public void AddBindingParameters(CoreWCF.Description.ServiceDescription d, CoreWCF.ServiceHostBase h, System.Collections.ObjectModel.Collection<CoreWCF.Description.ServiceEndpoint> e, CoreWCF.Channels.BindingParameterCollection p) { }
        public void ApplyDispatchBehavior(CoreWCF.Description.ServiceDescription d, CoreWCF.ServiceHostBase h)
        {
            Log.Add("HeaderBehavior.ApplyDispatchBehavior");
            foreach (CoreWCF.Dispatcher.ChannelDispatcher channel in h.ChannelDispatchers)
                foreach (CoreWCF.Dispatcher.EndpointDispatcher endpoint in channel.Endpoints)
                    endpoint.DispatchRuntime.MessageInspectors.Add(this);
        }
        public void Validate(CoreWCF.Description.ServiceDescription d, CoreWCF.ServiceHostBase h) { Log.Add("HeaderBehavior.Validate"); }
        public object AfterReceiveRequest(ref CoreWCF.Channels.Message request, CoreWCF.IClientChannel channel, CoreWCF.InstanceContext instanceContext) => null;
        public void BeforeSendReply(ref CoreWCF.Channels.Message reply, object correlationState)
        {
            var response = reply.Properties.TryGetValue(CoreWCF.Channels.HttpResponseMessageProperty.Name, out object existing) ? (CoreWCF.Channels.HttpResponseMessageProperty)existing : new CoreWCF.Channels.HttpResponseMessageProperty();
            response.Headers["X-Factory"] = "1";
            reply.Properties[CoreWCF.Channels.HttpResponseMessageProperty.Name] = response;
        }
    }

    /// <summary>The site's folder: the oracle's .svc files and web.config (compatibility mode or not).</summary>
    public static class WcfSiteFiles
    {
        public static void Write(string root, bool compatibility, string targetFramework = "4.8", bool netTcp = false)
        {
            const string ns = "FrameworkOnCore.Runtime.Tests.Wcf.";
            var svc = new Dictionary<string, string>
            {
                ["Rest.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}RestAllowed\" Factory=\"System.ServiceModel.Activation.WebServiceHostFactory\" %>",
                ["Soap.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}SoapAllowed\" %>",
                ["NoAttribute.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}NoAttribute\" Factory=\"System.ServiceModel.Activation.WebServiceHostFactory\" %>",
                ["NotAllowed.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}NotAllowed\" Factory=\"System.ServiceModel.Activation.WebServiceHostFactory\" %>",
                ["Required.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}Required\" Factory=\"System.ServiceModel.Activation.WebServiceHostFactory\" %>",
                ["Made.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}Made\" Factory=\"{ns}Factory\" %>",
                ["CodeEndpoint.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}CodeMade\" Factory=\"{ns}CodeEndpointFactory\" %>",
                ["Twice.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}TwiceMade\" Factory=\"System.ServiceModel.Activation.WebServiceHostFactory\" %>",
                ["Single.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}Single\" Factory=\"{ns}SingleFactory\" %>",
                ["Settings.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}SoapAllowed\" Factory=\"{ns}SettingsFactory\" %>",
                ["Tcp.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}TcpService\" %>",
                ["Missing.svc"] = $"<%@ ServiceHost Language=\"C#\" Service=\"{ns}RestAllowed\" Factory=\"{ns}NoSuchFactory\" %>",
            };
            foreach (var (name, text) in svc) File.WriteAllText(Path.Combine(root, name), text);
            var module = "FrameworkOnCore.Runtime.Tests.Wcf.ProbeModule, FrameworkOnCore.Runtime.Tests";
            File.WriteAllText(Path.Combine(root, "web.config"), $"""
                <?xml version="1.0" encoding="utf-8"?>
                <configuration>
                  <appSettings><add key="where" value="web.config" /></appSettings>
                  <system.web>
                    <compilation debug="true" targetFramework="4.8" />
                    {(targetFramework == null ? "<httpRuntime />" : $"<httpRuntime targetFramework=\"{targetFramework}\" />")}
                    <customErrors mode="Off" />
                    <httpModules><add name="ProbeModule" type="{module}" /></httpModules>
                  </system.web>
                  <system.webServer>
                    <validation validateIntegratedModeConfiguration="false" />
                    <modules><add name="ProbeModule" type="{module}" /></modules>
                  </system.webServer>
                  <system.serviceModel>
                    {(netTcp ? $"<services><service name=\"{ns}TcpService\"><endpoint address=\"\" binding=\"netTcpBinding\" bindingConfiguration=\"open\" contract=\"{ns}ISoap\" /><endpoint address=\"\" binding=\"basicHttpBinding\" contract=\"{ns}ISoap\" /></service></services><bindings><netTcpBinding><binding name=\"open\"><security mode=\"None\" /></binding></netTcpBinding></bindings>" : "")}
                    <behaviors>
                      <serviceBehaviors>
                        <behavior>
                          <serviceMetadata httpGetEnabled="true" />
                          <serviceDebug includeExceptionDetailInFaults="true" />
                        </behavior>
                      </serviceBehaviors>
                    </behaviors>
                    <serviceHostingEnvironment aspNetCompatibilityEnabled="{(compatibility ? "true" : "false")}" />
                  </system.serviceModel>
                </configuration>
                """);
        }
    }
}

namespace FrameworkOnCore.Runtime.Tests.Hosting
{
    /// <summary>
    /// The child's side of the WCF tests' server: a converted application's host with WCF's services as the converter's
    /// Program template makes it (AddWebFormsServiceModel, UseWebFormsServiceModel before Web Forms; InProc session) over a
    /// site's folder, on Kestrel at 127.0.0.1:port, until its standard input is closed.
    /// </summary>
    static class WcfServer
    {
        static int Serve(string[] args)
        {
            var root = args[0];
            var port = int.Parse(args[1]);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root, Args = Array.Empty<string>() });
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, port));
            builder.Configuration["urls"] = $"http://127.0.0.1:{port}";
            // (netTcpBinding's endpoints: the converter's Program.cs has UseWebFormsNetTcp where web.config has them)
            if (args.Length > 2)
            {
                builder.Configuration["NetTcp:Port"] = args[2];
                builder.WebHost.UseWebFormsNetTcp();
            }
            builder.Services.AddWebFormsServiceModel();
            var app = builder.Build();
            app.UseWebFormsServiceModel(root);
            app.UseWebForms(options => options.PhysicalPath(root));
            app.StartAsync().GetAwaiter().GetResult();
            Child.Say("listening", port);
            Console.In.ReadToEnd();
            app.StopAsync().Wait(5000);
            return 0;
        }
    }
}

namespace FrameworkOnCore.Runtime.Tests.Wcf
{
    using FrameworkOnCore.Runtime.Tests.Hosting;

    /// <summary>The WCF tests' server (WcfServer, in a process of its own) over a site of its own, started once for a test class.</summary>
    public sealed class WcfSite : IDisposable
    {
        readonly Process process;
        readonly StringBuilder output = new();
        public readonly string Root;
        public readonly int Port;
        public readonly HttpClient Client;

        /// <summary>The net.tcp port (0: none), its endpoint Tcp.svc's.</summary>
        public readonly int NetTcpPort;

        public WcfSite(bool compatibility, string targetFramework = "4.8", bool netTcp = false)
        {
            Root = Directory.CreateTempSubdirectory("foc-wcf").FullName;
            WcfSiteFiles.Write(Root, compatibility, targetFramework, netTcp);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var start = new ProcessStartInfo(Child.Dotnet)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            start.ArgumentList.Add(Child.Program);
            start.ArgumentList.Add("WcfServer.Serve");
            start.ArgumentList.Add(Root);
            start.ArgumentList.Add(Port.ToString());
            if (netTcp)
            {
                var tcp = new TcpListener(IPAddress.Loopback, 0);
                tcp.Start();
                NetTcpPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
                tcp.Stop();
                start.ArgumentList.Add(NetTcpPort.ToString());
            }
            foreach (var name in new[] { "WEBFORMSFORCORE_WORKER", "WEBFORMSFORCORE_SHADOWCOPY", "WEBFORMSFORCORE_SUPERVISOR", "WEBFORMSFORCORE_APP_PATH", "ASPNETCORE_URLS" })
                start.Environment.Remove(name);
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
            process = new Process { StartInfo = start };
            var listening = new ManualResetEventSlim();
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (output) output.AppendLine(e.Data);
                if (e.Data.StartsWith("listening=")) listening.Set();
            };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!listening.Wait(60000) || process.HasExited)
            {
                var said = Output;
                Dispose();
                throw new InvalidOperationException("the WCF server did not start:\n" + said);
            }
            Client = new HttpClient(new HttpClientHandler { UseCookies = true, CookieContainer = new CookieContainer() }) { BaseAddress = new Uri($"http://127.0.0.1:{Port}/"), Timeout = TimeSpan.FromSeconds(60) };
        }

        public string Output { get { lock (output) return output.ToString(); } }

        public void Dispose()
        {
            Client?.Dispose();
            try
            {
                if (!process.HasExited)
                {
                    process.StandardInput.Close();
                    if (!process.WaitForExit(10000)) process.Kill(entireProcessTree: true);
                }
                process.WaitForExit();
            }
            catch (InvalidOperationException) { }
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
