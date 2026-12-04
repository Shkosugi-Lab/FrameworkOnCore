namespace FrameworkOnCore.Runtime.Tests.Stress;

/// <summary>
/// The lifetime tests' site (LifetimeTests): the same files on IIS (its recording, compiled by ASP.NET 4.8's CodeDom: C# 5,
/// no string interpolation, no "?.") and on the port. What the application does is written to App_Data/events.txt
/// (Trail.Note: "&lt;application&gt; &lt;what&gt;", the application a random name of each start, kept by a static field: an AppDomain
/// on IIS, a worker process on the port), appended by whichever application writes it (two at once while one restarts);
/// App_Data's changes restart neither.
/// </summary>
static class LifetimeSite
{
    public const string WebConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <appSettings>
            <add key="change" value="0" />
          </appSettings>
          <system.web>
            <compilation debug="false" targetFramework="4.8" />
            <httpRuntime targetFramework="4.8" />
            <customErrors mode="Off" />
            <sessionState mode="InProc" timeout="1" />
            <!--HOSTING-->
          </system.web>
          <location path="locktimeout.ashx">
            <system.web><httpRuntime executionTimeout="2" /></system.web>
          </location>
          <location path="timeout.aspx">
            <system.web><httpRuntime executionTimeout="2" /></system.web>
          </location>
        </configuration>
        """;

    /// <summary>web.config with hostingEnvironment's attributes (idleTimeout ...).</summary>
    public static string WebConfigWith(string hosting) => WebConfig.Replace("<!--HOSTING-->", "<hostingEnvironment " + hosting + " />");

    /// <summary>A change of web.config (a restart): its appSetting "change" another value.</summary>
    public static string WebConfigChanged(string config, int change) => config.Replace("<add key=\"change\" value=\"0\" />", "<add key=\"change\" value=\"" + change + "\" />");

    public const string GlobalAsax = """
        <%@ Application Language="C#" %>
        <%@ Import Namespace="System.Threading" %>
        <%@ Import Namespace="System.Web.Hosting" %>
        <script runat="server">
            // The application's events, and the stop protocol's: a registered object (Stop(false): it unregisters a second
            // later) and a background work item (it waits for its cancellation, then half a second).
            void Application_Start(object sender, EventArgs e)
            {
                Trail.Note("Application_Start");
                Application["started"] = Trail.App;
                HostingEnvironment.RegisterObject(new Registered());
                HostingEnvironment.QueueBackgroundWorkItem(new Func<CancellationToken, System.Threading.Tasks.Task>(Trail.Background));
                Thread.Sleep(1000);
                Trail.Note("Application_Start ends");
            }

            void Application_End(object sender, EventArgs e)
            {
                Trail.Note("Application_End " + HostingEnvironment.ShutdownReason);
            }

            void Session_Start(object sender, EventArgs e)
            {
                Trail.Note("Session_Start " + Session.SessionID);
            }

            void Session_End(object sender, EventArgs e)
            {
                Trail.Note("Session_End " + Session.SessionID + " " + Session.Count + " items");
            }
            // version 0
        </script>
        """;

    public const string EventsCode = """
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Text;
        using System.Threading;
        using System.Threading.Tasks;
        using System.Web;
        using System.Web.Hosting;

        public static class Trail
        {
            // This application's name (each start of it another).
            public static readonly string App = Guid.NewGuid().ToString("N").Substring(0, 8);
            static readonly string file = Path.Combine(HttpRuntime.AppDomainAppPath, "App_Data", "events.txt");
            public static int Requests;
            static readonly Dictionary<string, int> renders = new Dictionary<string, int>();

            public static void Note(string what)
            {
                var bytes = Encoding.UTF8.GetBytes(App + " " + what + "\n");
                // (another application, or the test reading it, may have it open: again). Alone: on Linux .NET's FileShare.Read
                // is a shared lock, two writers both open the file, and an append (the end sought, then written) overwrote the
                // other's line (executionTimeout's four requests: "T start" lost); on Windows the second was refused.
                lock (typeof(Trail))
                {
                    for (var attempt = 0; attempt < 200; attempt++)
                    {
                        try
                        {
                            using (var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.None))
                                stream.Write(bytes, 0, bytes.Length);
                            return;
                        }
                        catch (IOException) { Thread.Sleep(10); }
                    }
                }
            }

            public static async Task Background(CancellationToken token)
            {
                Note("work item starts");
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { Note("work item cancelled"); }
                await Task.Delay(500);
                Note("work item ends");
            }

            public static int Render(string run)
            {
                lock (renders)
                {
                    int n;
                    renders.TryGetValue(run ?? "", out n);
                    renders[run ?? ""] = ++n;
                    return n;
                }
            }

            public static int Renders(string run)
            {
                lock (renders)
                {
                    int n;
                    renders.TryGetValue(run ?? "", out n);
                    return n;
                }
            }
        }

        public sealed class Registered : IRegisteredObject
        {
            public void Stop(bool immediate)
            {
                Trail.Note("registered Stop(" + immediate + ")");
                if (immediate) { HostingEnvironment.UnregisterObject(this); return; }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    Thread.Sleep(1000);
                    Trail.Note("registered unregisters");
                    HostingEnvironment.UnregisterObject(this);
                });
            }
        }
        """;

    /// <summary>App_Code's other file (its change restarts the application).</summary>
    public static string VersionCode(int version) => "public static class Version { public const int Value = " + version + "; }\n";

    static string Handler(string name, string body, string interfaces = "", string members = "") =>
        "<%@ WebHandler Language=\"C#\" Class=\"" + name + "\" %>\r\nusing System;\r\nusing System.Collections.Generic;\r\nusing System.IO;\r\nusing System.Linq;\r\nusing System.Threading;\r\nusing System.Web;\r\nusing System.Web.Caching;\r\nusing System.Web.SessionState;\r\n" +
        "public class " + name + " : IHttpHandler" + interfaces + "\r\n{\r\n    public bool IsReusable { get { return false; } }\r\n" +
        "    public void ProcessRequest(HttpContext c)\r\n    {\r\n        c.Response.ContentType = \"text/plain\";\r\n        string k = c.Request.QueryString[\"k\"] ?? \"-\";\r\n        int ms = int.Parse(c.Request.QueryString[\"ms\"] ?? \"0\");\r\n" +
        body + "\r\n    }\r\n" + members + "}\r\n";

    // A handler's log of its cache items' removals (their callbacks).
    const string RemovedLog = "    static readonly List<string> Log = new List<string>();\r\n" +
        "    static void Removed(string key, object value, CacheItemRemovedReason reason) { lock (Log) Log.Add(key + \"(\" + value + \") \" + reason); }\r\n";

    public static IEnumerable<(string Path, string Text)> Files(string webConfig = null)
    {
        yield return ("web.config", webConfig ?? WebConfig);
        yield return ("Global.asax", GlobalAsax);
        yield return ("App_Code/Trail.cs", EventsCode);
        yield return ("App_Code/Version.cs", VersionCode(0));
        yield return ("bin/readme.txt", "the application's bin");
        yield return ("App_Data/readme.txt", "the events' folder");
        // The application, its static state, its application state and cache (?set=1 sets them); ?count=0 not counted.
        yield return ("hello.ashx", Handler("Hello", """
                    if (c.Request.QueryString["set"] == "1") { c.Application["x"] = "a"; c.Cache["x"] = "c"; }
                    int n = c.Request.QueryString["count"] == "0" ? Trail.Requests : Interlocked.Increment(ref Trail.Requests);
                    c.Response.Write("app=" + Trail.App + " requests=" + n + " started=" + (c.Application["started"] != null) +
                        " application=" + (c.Application["x"] ?? "-") + " cache=" + (c.Cache["x"] ?? "-") + " version=" + Version.Value);
            """));
        // System.Web's codegen folder (the port's: StressServer deletes it).
        yield return ("diag.ashx", Handler("Diag", """
                    if (c.Request.QueryString["codegen"] != null) { Console.WriteLine("codegen=" + HttpRuntime.CodegenDir); Console.Out.Flush(); }
            """));
        // A request that takes ?ms= (no session).
        yield return ("slow.ashx", Handler("Slow", """
                    Trail.Note(k + " start");
                    Thread.Sleep(ms);
                    Trail.Note(k + " end");
                    c.Response.Write("app=" + Trail.App + " " + k + " done");
            """));
        yield return ("unload.ashx", Handler("Unload", """
                    Trail.Note("UnloadAppDomain");
                    HttpRuntime.UnloadAppDomain();
                    c.Response.Write("app=" + Trail.App + " unloading");
            """));
        // The session: exclusive (a counter n, ?set=1 two items more), read-only, the lock's timeout (executionTimeout 2 s:
        // n + 10), Abandon.
        yield return ("sess.ashx", Handler("Sess", """
                    Trail.Note(k + " start");
                    object o = c.Session["n"];
                    int n = o == null ? 0 : (int)o;
                    Thread.Sleep(ms);
                    c.Session["n"] = n + 1;
                    if (c.Request.QueryString["set"] == "1") { c.Session["v"] = "x"; c.Session["w"] = "y"; }
                    Trail.Note(k + " end");
                    c.Response.Write("app=" + Trail.App + " n=" + n + " id=" + c.Session.SessionID + " new=" + c.Session.IsNewSession + " v=" + (c.Session["v"] ?? "-"));
            """, ", IRequiresSessionState"));
        yield return ("sessro.ashx", Handler("SessReadOnly", """
                    Trail.Note(k + " start");
                    Thread.Sleep(ms);
                    object o = c.Session["n"];
                    Trail.Note(k + " end v=" + (c.Session["v"] ?? "-"));
                    c.Response.Write("app=" + Trail.App + " n=" + (o == null ? 0 : (int)o) + " id=" + c.Session.SessionID + " new=" + c.Session.IsNewSession + " v=" + (c.Session["v"] ?? "-"));
            """, ", IReadOnlySessionState"));
        yield return ("locktimeout.ashx", Handler("LockTimeout", """
                    Trail.Note(k + " start");
                    object o = c.Session["n"];
                    int n = o == null ? 0 : (int)o;
                    c.Session["n"] = n + 10;
                    Trail.Note(k + " end");
                    c.Response.Write("app=" + Trail.App + " n=" + n + " id=" + c.Session.SessionID);
            """, ", IRequiresSessionState"));
        yield return ("abandon.ashx", Handler("Abandon", """
                    Trail.Note("Abandon " + c.Session.SessionID);
                    c.Session.Abandon();
                    c.Response.Write("app=" + Trail.App + " abandoned " + c.Session.SessionID);
            """, ", IRequiresSessionState"));
        // The session's pages: exclusive and read-only, as sess.ashx and sessro.ashx.
        yield return ("sesspage.aspx", """
            <%@ Page Language="C#" EnableSessionState="True" %>
            <script runat="server">
                protected void Page_Load(object sender, EventArgs e)
                {
                    string k = Request.QueryString["k"];
                    Trail.Note(k + " start");
                    System.Threading.Thread.Sleep(int.Parse(Request.QueryString["ms"] ?? "0"));
                    object o = Session["n"];
                    Session["n"] = (o == null ? 0 : (int)o) + 1;
                    Trail.Note(k + " end");
                }
            </script>
            page n=<%= Session["n"] %>
            """);
        yield return ("sessropage.aspx", """
            <%@ Page Language="C#" EnableSessionState="ReadOnly" %>
            <script runat="server">
                protected void Page_Load(object sender, EventArgs e)
                {
                    string k = Request.QueryString["k"];
                    Trail.Note(k + " start");
                    System.Threading.Thread.Sleep(int.Parse(Request.QueryString["ms"] ?? "0"));
                    Trail.Note(k + " end");
                }
            </script>
            page n=<%= Session["n"] %>
            """);
        // The cache: Add of one key from requests at once (?run= the key's).
        yield return ("cacheadd.ashx", Handler("CacheAdd", """
                    object prior = c.Cache.Add("add-" + c.Request.QueryString["run"], k, null, Cache.NoAbsoluteExpiration, Cache.NoSlidingExpiration, CacheItemPriority.Normal, null);
                    c.Response.Write(prior == null ? "won" : "lost to " + prior);
            """));
        // The cache from threads at once: Insert of one key (each replaced item's callback), then Remove; Add of one key.
        yield return ("cacherace.ashx", Handler("CacheRace", """
                    var key = "race-" + Guid.NewGuid().ToString("N");
                    var reasons = new System.Collections.Concurrent.ConcurrentQueue<string>();
                    CacheItemRemovedCallback removed = delegate(string key2, object value, CacheItemRemovedReason reason) { reasons.Enqueue(reason.ToString()); };
                    const int threadCount = 16, inserts = 50;
                    var barrier = new Barrier(threadCount);
                    var winners = 0;
                    var others = new System.Collections.Concurrent.ConcurrentBag<object>();
                    var threads = Enumerable.Range(0, threadCount).Select(t => new Thread(() =>
                    {
                        barrier.SignalAndWait();
                        for (int i = 0; i < inserts; i++)
                            c.Cache.Insert(key, t * 1000 + i, null, Cache.NoAbsoluteExpiration, Cache.NoSlidingExpiration, CacheItemPriority.Normal, removed);
                        barrier.SignalAndWait();
                        object prior = c.Cache.Add(key + "-add", t, null, Cache.NoAbsoluteExpiration, Cache.NoSlidingExpiration, CacheItemPriority.Normal, null);
                        if (prior == null) Interlocked.Increment(ref winners); else others.Add(prior);
                    })).ToList();
                    threads.ForEach(x => x.Start());
                    threads.ForEach(x => x.Join());
                    var last = c.Cache.Remove(key);
                    Thread.Sleep(500);
                    var winner = c.Cache.Get(key + "-add");
                    c.Cache.Remove(key + "-add");
                    c.Response.Write("inserts=" + threadCount * inserts + " callbacks=" + reasons.Count + " reasons=" +
                        string.Join(",", reasons.GroupBy(r => r).OrderBy(g => g.Key).Select(g => g.Key + ":" + g.Count())) +
                        " last removed=" + (last != null) + " add winners=" + winners + " the others saw the winner's=" + others.All(o => o.Equals(winner)));
            """));
        // Dependencies: a file that is not there yet, a folder, a key whose item is replaced; their removals' reasons.
        yield return ("cachedep.ashx", Handler("CacheDep", """
                    string data = c.Server.MapPath("~/App_Data");
                    string later = Path.Combine(data, "later.txt"), folder = Path.Combine(data, "depdir");
                    string op = c.Request.QueryString["op"];
                    if (op == "insert")
                    {
                        lock (Log) Log.Clear();
                        if (File.Exists(later)) File.Delete(later);
                        if (Directory.Exists(folder)) Directory.Delete(folder, true);
                        Directory.CreateDirectory(folder);
                        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
                        c.Cache.Insert("dep-later", "L", new CacheDependency(later), Cache.NoAbsoluteExpiration, Cache.NoSlidingExpiration, CacheItemPriority.Normal, Removed);
                        c.Cache.Insert("dep-folder", "D", new CacheDependency(folder), Cache.NoAbsoluteExpiration, Cache.NoSlidingExpiration, CacheItemPriority.Normal, Removed);
                        c.Cache.Insert("dep-parent", "P", null, Cache.NoAbsoluteExpiration, Cache.NoSlidingExpiration, CacheItemPriority.Normal, Removed);
                        c.Cache.Insert("dep-child", "C", new CacheDependency(null, new[] { "dep-parent" }), Cache.NoAbsoluteExpiration, Cache.NoSlidingExpiration, CacheItemPriority.Normal, Removed);
                        c.Cache.Insert("dep-parent", "P2", null, Cache.NoAbsoluteExpiration, Cache.NoSlidingExpiration, CacheItemPriority.Normal, Removed);
                    }
                    else if (op == "later") File.WriteAllText(later, "now");
                    else if (op == "folder") File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
                    else if (op == "folderchange") File.WriteAllText(Path.Combine(folder, "a.txt"), "changed");
                    string[] keys = { "dep-later", "dep-folder", "dep-parent", "dep-child" };
                    lock (Log) c.Response.Write(string.Join(" ", keys.Select(key => key + "=" + (c.Cache.Get(key) ?? "-"))) + " removed: " + string.Join(", ", Log));
            """, members: RemovedLog));
        // Expirations: an update callback (its first call keeps the item, as v2, 2 s more; its second removes it), a sliding
        // expiration (?op=get keeps it).
        yield return ("cacheexp.ashx", Handler("CacheExp", """
                    string op = c.Request.QueryString["op"];
                    if (op == "insert")
                    {
                        lock (Log) Log.Clear();
                        c.Cache.Insert("exp-update", "v1", null, DateTime.UtcNow.AddSeconds(2), Cache.NoSlidingExpiration, Update);
                        c.Cache.Insert("exp-sliding", "s", null, Cache.NoAbsoluteExpiration, TimeSpan.FromSeconds(3), CacheItemPriority.Normal, Removed);
                    }
                    if (op == "get") c.Cache.Get("exp-sliding");
                    lock (Log) c.Response.Write("update=" + (c.Cache.Get("exp-update") ?? "-") + " sliding=" + (op == "get" || op == "insert" ? c.Cache.Get("exp-sliding") ?? "-" : "?") + " calls: " + string.Join(", ", Log));
            """, members: RemovedLog + "    static int updates;\r\n" +
            "    static void Update(string key, CacheItemUpdateReason reason, out object value, out CacheDependency dependency, out DateTime absolute, out TimeSpan sliding)\r\n    {\r\n" +
            "        dependency = null; sliding = Cache.NoSlidingExpiration;\r\n" +
            "        if (Interlocked.Increment(ref updates) % 2 == 1) { value = \"v2\"; absolute = DateTime.UtcNow.AddSeconds(2); }\r\n" +
            "        else { value = null; absolute = Cache.NoAbsoluteExpiration; }\r\n" +
            "        lock (Log) Log.Add(key + \" update \" + reason + \" -> \" + (value ?? \"null\"));\r\n    }\r\n"));
        // The output cache (VaryByParam run): its renders counted by run, each a second long.
        yield return ("outputcache.aspx", """
            <%@ Page Language="C#" %>
            <%@ OutputCache Duration="60" VaryByParam="run" %>
            <script runat="server">
                int render;
                protected void Page_Load(object sender, EventArgs e)
                {
                    render = Trail.Render(Request.QueryString["run"]);
                    System.Threading.Thread.Sleep(1000);
                }
            </script>
            render <%= render %>
            """);
        yield return ("renders.ashx", Handler("RenderCount", """
                    c.Response.Write("renders=" + Trail.Renders(c.Request.QueryString["run"]));
            """));
        // executionTimeout (2 s here): a page of 20 one-second steps.
        yield return ("timeout.aspx", """
            <%@ Page Language="C#" %>
            <script runat="server">
                protected void Page_Load(object sender, EventArgs e)
                {
                    string k = Request.QueryString["k"];
                    Trail.Note(k + " start");
                    for (int i = 0; i < 20; i++) System.Threading.Thread.Sleep(1000);
                    Trail.Note(k + " end");
                }
            </script>
            done
            """);
    }
}
