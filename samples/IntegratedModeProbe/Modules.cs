using System;
using System.Collections.Generic;
using System.Web;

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
