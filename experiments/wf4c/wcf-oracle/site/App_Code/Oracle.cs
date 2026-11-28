// The oracle's services (record-wcf-oracle.ps1): what a WCF service sees on IIS and .NET Framework 4.8, in ASP.NET
// compatibility mode (the "compat" application) and side by side with ASP.NET (the "sbs" one): HttpContext.Current, the
// session, the user, the application's modules before and after the operation, OperationContext.Current; a custom
// ServiceHostFactory's calls and what its host adds. Compiled by IIS from App_Code.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.ServiceModel.Activation;
using System.ServiceModel.Channels;
using System.ServiceModel.Description;
using System.ServiceModel.Dispatcher;
using System.ServiceModel.Web;
using System.Text;
using System.Threading;
using System.Web;
using System.Web.Script.Serialization;

namespace Oracle
{
    /// <summary>The application's module: BeginRequest, AuthenticateRequest (a user from X-User) and EndRequest, as it saw them.</summary>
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
            what["thread.principal"] = Thread.CurrentPrincipal == null ? null : Thread.CurrentPrincipal.Identity.Name;
            if (http != null)
            {
                what["items.begin"] = http.Items["begin"];
                what["request.path"] = http.Request.Path;
                what["request.filePath"] = http.Request.FilePath;
                what["request.pathInfo"] = http.Request.PathInfo;
                what["request.httpMethod"] = http.Request.HttpMethod;
                what["request.contentLength"] = http.Request.ContentLength;
                what["request.inputStream.length"] = Try(() => http.Request.InputStream.Length);
                what["request.inputStream.position"] = Try(() => http.Request.InputStream.Position);
                what["request.query.q"] = http.Request.QueryString["q"];
                what["user"] = http.User == null ? null : http.User.Identity.Name;
                what["user.authenticated"] = http.User != null && http.User.Identity.IsAuthenticated;
                what["handler"] = http.Handler == null ? null : http.Handler.GetType().FullName;
                what["session"] = http.Session != null;
                if (http.Session != null)
                {
                    var n = (int)(http.Session["n"] ?? 0) + 1;
                    http.Session["n"] = n;
                    what["session.n"] = n;
                    what["session.readOnly"] = http.Session.IsReadOnly;
                }
                what["mapPath"] = Try(() => http.Server.MapPath("~/x.txt").EndsWith("\\x.txt"));
                http.Response.AppendHeader("X-Op", "1");
                http.Response.Cookies.Add(new HttpCookie("op", "1"));
                what["response.contentType"] = http.Response.ContentType;
            }
            var operation = OperationContext.Current;
            what["operationContext"] = operation != null;
            if (operation != null)
            {
                what["op.to"] = Try(() => operation.IncomingMessageHeaders.To.ToString());
                what["op.action"] = Try(() => operation.IncomingMessageHeaders.Action);
                what["op.messageId"] = Try(() => operation.IncomingMessageHeaders.MessageId == null ? null : "set");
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
                what["op.requestContext"] = operation.RequestContext != null;
                what["op.requestMessage.state"] = Try(() => operation.RequestContext.RequestMessage.State.ToString());
                what["op.requestMessage.toString"] = Try(() => operation.RequestContext.RequestMessage.ToString());
                what["op.requestMessage.isEmpty"] = Try(() => operation.RequestContext.RequestMessage.IsEmpty);
                what["op.channel"] = Try(() => operation.Channel == null ? null : operation.Channel.LocalAddress.Uri.ToString());
                what["op.sessionId"] = Try(() => operation.SessionId);
                what["op.host"] = Try(() => operation.Host == null ? null : operation.Host.GetType().FullName);
                what["op.host.baseAddresses"] = Try(() => string.Join(" ", operation.Host.BaseAddresses));
                what["op.endpointDispatcher"] = Try(() => operation.EndpointDispatcher.EndpointAddress.ToString());
                what["op.instanceContext"] = Try(() => operation.InstanceContext.GetServiceInstance().GetType().FullName);
                what["op.serviceSecurityContext"] = Try(() => operation.ServiceSecurityContext == null ? null : operation.ServiceSecurityContext.PrimaryIdentity.Name);
                what["op.isUserContext"] = Try(() => operation.IsUserContext);
                operation.OutgoingMessageProperties[HttpResponseMessageProperty.Name] = Http(operation);
            }
            var web = WebOperationContext.Current;
            what["webOperationContext"] = web != null;
            if (web != null) what["web.uriTemplateMatch"] = Try(() => web.IncomingRequest.UriTemplateMatch == null ? null : web.IncomingRequest.UriTemplateMatch.RequestUri.ToString());
            what["factory.log"] = string.Join(" | ", Log.Entries);
            return what;
        }

        // An outgoing header of the operation's (its HTTP response's), which both modes send.
        static HttpResponseMessageProperty Http(OperationContext operation)
        {
            object existing;
            var response = operation.OutgoingMessageProperties.TryGetValue(HttpResponseMessageProperty.Name, out existing) ? (HttpResponseMessageProperty)existing : new HttpResponseMessageProperty();
            response.Headers["X-OpProperty"] = "1";
            return response;
        }

        static object Try(Func<object> get)
        {
            try { return get(); }
            catch (Exception e) { return "!" + e.GetType().Name + ": " + e.Message; }
        }

        public static Stream Json(Dictionary<string, object> what)
        {
            var text = new JavaScriptSerializer().Serialize(what);
            if (WebOperationContext.Current != null) WebOperationContext.Current.OutgoingResponse.ContentType = "application/json; charset=utf-8";
            return new MemoryStream(Encoding.UTF8.GetBytes(text));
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
    public class Allowed : IRest, ISoap
    {
        public Stream Probe(string q) { return Inspect.Json(Inspect.What()); }
        public Stream Post(Stream body)
        {
            var what = Inspect.What();
            what["body"] = new StreamReader(body).ReadToEnd();
            return Inspect.Json(what);
        }
        string ISoap.Probe(string text) { var what = Inspect.What(); what["text"] = text; return new JavaScriptSerializer().Serialize(what); }
    }

    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.Allowed)]
    public class RestAllowed : IRest
    {
        public Stream Probe(string q) { return Inspect.Json(Inspect.What()); }
        public Stream Post(Stream body)
        {
            var what = Inspect.What();
            what["body"] = new StreamReader(body).ReadToEnd();
            return Inspect.Json(what);
        }
    }

    // No attribute: its default (Allowed for an application targeting 4.5 and later: referencesource's
    // AspNetCompatibilityRequirementsAttribute).
    public class NoAttribute : IRest
    {
        public Stream Probe(string q) { return Inspect.Json(Inspect.What()); }
        public Stream Post(Stream body) { return Inspect.Json(Inspect.What()); }
    }

    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.NotAllowed)]
    public class NotAllowed : IRest
    {
        public Stream Probe(string q) { return Inspect.Json(Inspect.What()); }
        public Stream Post(Stream body) { return Inspect.Json(Inspect.What()); }
    }

    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.Required)]
    public class Required : IRest
    {
        public Stream Probe(string q) { return Inspect.Json(Inspect.What()); }
        public Stream Post(Stream body) { return Inspect.Json(Inspect.What()); }
    }

    // A factory of the application's (mojoPortal's mojoServiceHostFactory's kind): what it is called with, when, and a host
    // of its own that adds a behavior (an inspector: a response header) and records its steps.
    [AspNetCompatibilityRequirements(RequirementsMode = AspNetCompatibilityRequirementsMode.Allowed)]
    public class Made : IRest, ISoap
    {
        public Made() { Log.Add("service constructed"); }
        public Stream Probe(string q) { return Inspect.Json(Inspect.What()); }
        public Stream Post(Stream body) { return Inspect.Json(Inspect.What()); }
        string ISoap.Probe(string text) { return new JavaScriptSerializer().Serialize(Inspect.What()); }
    }

    public class Factory : ServiceHostFactory
    {
        public override ServiceHostBase CreateServiceHost(string constructorString, Uri[] baseAddresses)
        {
            Log.Add("CreateServiceHost(string) " + constructorString + " http=" + (HttpContext.Current != null) +
                (HttpContext.Current != null ? " path=" + HttpContext.Current.Request.Path : ""));
            return base.CreateServiceHost(constructorString, baseAddresses);
        }

        protected override ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses)
        {
            Log.Add("CreateServiceHost(Type) " + serviceType.Name + " base=" + string.Join(" ", baseAddresses.Select(a => a.ToString())));
            return new Host(serviceType, baseAddresses);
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

        protected override void InitializeRuntime()
        {
            Log.Add("InitializeRuntime endpoints=" + string.Join(",", Description.Endpoints.Select(e => e.Binding.Name + "@" + e.Address.Uri.AbsolutePath)));
            base.InitializeRuntime();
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

    // A factory that adds its endpoint in code (no configuration): the default endpoints, then, are not added.
    public class CodeEndpointFactory : ServiceHostFactory
    {
        protected override ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses)
        {
            var host = new ServiceHost(serviceType, baseAddresses);
            var endpoint = host.AddServiceEndpoint(typeof(IRest), new WebHttpBinding(), "rest");
            endpoint.Behaviors.Add(new WebHttpBehavior());
            Log.Add("CodeEndpointFactory endpoints=" + host.Description.Endpoints.Count);
            return host;
        }
    }

    public class HeaderBehavior : IServiceBehavior, IDispatchMessageInspector
    {
        public void AddBindingParameters(ServiceDescription d, ServiceHostBase h, System.Collections.ObjectModel.Collection<ServiceEndpoint> e, BindingParameterCollection p) { }
        public void ApplyDispatchBehavior(ServiceDescription d, ServiceHostBase h)
        {
            Log.Add("HeaderBehavior.ApplyDispatchBehavior");
            foreach (ChannelDispatcher channel in h.ChannelDispatchers)
                foreach (EndpointDispatcher endpoint in channel.Endpoints)
                    endpoint.DispatchRuntime.MessageInspectors.Add(this);
        }
        public void Validate(ServiceDescription d, ServiceHostBase h) { Log.Add("HeaderBehavior.Validate"); }
        public object AfterReceiveRequest(ref Message request, IClientChannel channel, InstanceContext instanceContext) { return null; }
        public void BeforeSendReply(ref Message reply, object correlationState)
        {
            object existing;
            var response = reply.Properties.TryGetValue(HttpResponseMessageProperty.Name, out existing) ? (HttpResponseMessageProperty)existing : new HttpResponseMessageProperty();
            response.Headers["X-Factory"] = "1";
            reply.Properties[HttpResponseMessageProperty.Name] = response;
        }
    }
}
