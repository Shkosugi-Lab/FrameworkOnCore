using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.WebSockets;

namespace IntegratedModeProbe
{
    /// <summary>The events of the last requests of Events.aspx, by the module that saw them (a request's whole way: LogRequest comes after the page).</summary>
    public static class Seen
    {
        static readonly object gate = new object();
        static List<string> current = new List<string>(), last = new List<string>();

        static bool Probed(HttpContext context) => context.Request.Path.EndsWith("/Events.aspx", StringComparison.OrdinalIgnoreCase);

        // The event, and the stage IIS tells for it (CurrentNotification, IsPostNotification: "+" a post event's).
        public static void Log(HttpContext context, string what)
        {
            if (!Probed(context)) return;
            string stage;
            try { stage = context.CurrentNotification + (context.IsPostNotification ? "+" : ""); }
            catch (Exception e) { stage = "! " + e.GetType().Name; }
            lock (gate) current.Add(what + "(" + stage + ")");
        }

        // At the request's start: the previous request's events become "last".
        public static void Start(HttpContext context)
        {
            if (!Probed(context)) return;
            lock (gate)
            {
                if (current.Count > 0) last = current;
                current = new List<string>();
            }
        }

        public static string Last()
        {
            lock (gate) return string.Join(", ", last);
        }
    }

    /// <summary>A module of system.webServer/modules: every event of the application it can handle, integrated mode's too.</summary>
    public class EventsModule : IHttpModule
    {
        public void Init(HttpApplication application)
        {
            application.BeginRequest += (s, e) => { Seen.Start(application.Context); Seen.Log(application.Context, "BeginRequest"); };
            application.AuthenticateRequest += (s, e) => Seen.Log(application.Context, "AuthenticateRequest");
            application.PostAuthenticateRequest += (s, e) => Seen.Log(application.Context, "PostAuthenticateRequest");
            application.AuthorizeRequest += (s, e) => Seen.Log(application.Context, "AuthorizeRequest");
            application.ResolveRequestCache += (s, e) => Seen.Log(application.Context, "ResolveRequestCache");
            application.MapRequestHandler += (s, e) => Seen.Log(application.Context, "MapRequestHandler");
            application.PostMapRequestHandler += (s, e) => Seen.Log(application.Context, "PostMapRequestHandler");
            application.AcquireRequestState += (s, e) => Seen.Log(application.Context, "AcquireRequestState");
            application.PreRequestHandlerExecute += (s, e) => Seen.Log(application.Context, "PreRequestHandlerExecute");
            application.PostRequestHandlerExecute += (s, e) => Seen.Log(application.Context, "PostRequestHandlerExecute");
            application.ReleaseRequestState += (s, e) => Seen.Log(application.Context, "ReleaseRequestState");
            application.UpdateRequestCache += (s, e) => Seen.Log(application.Context, "UpdateRequestCache");
            application.LogRequest += (s, e) => Seen.Log(application.Context, "LogRequest");
            application.PostLogRequest += (s, e) => Seen.Log(application.Context, "PostLogRequest");
            application.EndRequest += (s, e) => Seen.Log(application.Context, "EndRequest");
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// HttpApplication.OnExecuteRequestStep (integrated mode only): the stages its callback is called in for a request of
    /// Events.aspx (each run of stages of the same name once), the whole request (published after EndRequest's step).
    /// </summary>
    public static class Steps
    {
        static readonly object gate = new object();
        static string last = "";

        public static string Registered = "no";

        public static void Register(HttpApplication application)
        {
            try
            {
                application.OnExecuteRequestStep((context, next) =>
                {
                    bool probed = context.Request.Path.EndsWith("/Events.aspx", StringComparison.OrdinalIgnoreCase);
                    string stage = context.CurrentNotification + (context.IsPostNotification ? "+" : "");
                    if (probed)
                    {
                        var seen = context.Items["steps"] as List<string>;
                        if (seen == null) context.Items["steps"] = seen = new List<string>();
                        if (seen.Count == 0 || seen[seen.Count - 1] != stage) seen.Add(stage);
                    }
                    next();
                    if (probed && stage == "EndRequest")
                    {
                        lock (gate) last = string.Join(", ", (List<string>)context.Items["steps"]);
                    }
                });
                Registered = "yes";
            }
            catch (Exception e)
            {
                Registered = "! " + e.GetType().FullName;
            }
        }

        public static string Last()
        {
            lock (gate) return last;
        }
    }

    /// <summary>A module of system.webServer/modules that registers an OnExecuteRequestStep callback.</summary>
    public class StepsModule : IHttpModule
    {
        public void Init(HttpApplication application)
        {
            Steps.Register(application);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// A WebSocket (HttpContext.AcceptWebSocketRequest, integrated mode only): it answers the first message with what it got
    /// and what its context says, then closes ("bye").
    /// </summary>
    public class EchoHandler : IHttpHandler
    {
        public bool IsReusable => false;

        public void ProcessRequest(HttpContext context)
        {
            if (!context.IsWebSocketRequest)
            {
                context.Response.Write("not a WebSocket request");
                return;
            }
            var options = new AspNetWebSocketOptions { SubProtocol = "probe" };
            context.AcceptWebSocketRequest(Echo, options);
        }

        static async Task Echo(AspNetWebSocketContext context)
        {
            WebSocket socket = context.WebSocket;
            var buffer = new ArraySegment<byte>(new byte[1024]);
            WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, CancellationToken.None);
            string message = Encoding.UTF8.GetString(buffer.Array, 0, received.Count);
            string answer = "echo: " + message +
                "; type=" + received.MessageType +
                "; subprotocol=" + socket.SubProtocol +
                "; requested=" + string.Join(",", context.SecWebSocketProtocols) +
                "; version=" + context.SecWebSocketVersion +
                "; path=" + context.Path +
                "; query=" + context.QueryString["q"] +
                "; HttpContext.Current=" + (HttpContext.Current != null) +
                "; state=" + socket.State;
            await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(answer)), WebSocketMessageType.Text, true, CancellationToken.None);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
    }

    /// <summary>A module of system.web/httpModules only (classic mode's registration).</summary>
    public class ClassicOnlyModule : IHttpModule
    {
        public void Init(HttpApplication application)
        {
            application.BeginRequest += (s, e) => Seen.Log(application.Context, "ClassicOnly.BeginRequest");
            application.PreRequestHandlerExecute += (s, e) => application.Context.Items["classic-only"] = "ran";
        }

        public void Dispose()
        {
        }
    }
}
