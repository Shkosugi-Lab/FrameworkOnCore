using System.Diagnostics;
using System.Text.RegularExpressions;

namespace FrameworkOnCore.Runtime.Tests.Stress;

/// <summary>
/// The server a lifetime scenario runs against: IIS's site (the recording) or the port's (StressServer, supervised: its
/// restarts are the worker's), its folder (the site's files: changed by the scenarios), its stop (IIS: the application
/// pool recycled; the port: the host stopped, as a service manager stops it).
/// </summary>
public sealed class LifetimeTarget
{
    public string Root;
    public int Port;
    public Action StopHost;

    public HttpClient Client() => Http.Client(Port);

    /// <summary>The error pages the scenario's requests were answered with ("url: what the page says"), for a failure's message only.</summary>
    public readonly List<string> ErrorPages = new();

    public void Write(string path, string text)
    {
        var file = Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        for (var attempt = 0; ; attempt++)
        {
            try { File.WriteAllText(file, text); return; }
            catch (IOException) when (attempt < 50) { Thread.Sleep(100); }
        }
    }

    public string EventsFile => Path.Combine(Root, "App_Data", "events.txt");

    /// <summary>The applications' events so far (each "application what").</summary>
    public List<string> Events()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(EventsFile)) return new List<string>();
                using var stream = new FileStream(EventsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            }
            catch (IOException) when (attempt < 50) { Thread.Sleep(100); }
        }
    }

    public void ClearEvents()
    {
        for (var attempt = 0; ; attempt++)
        {
            try { File.Delete(EventsFile); return; }
            catch (IOException) when (attempt < 50) { Thread.Sleep(100); }
        }
    }
}

/// <summary>
/// What a scenario saw, in words that are the same from run to run: the applications named app1, app2 ... in the order their
/// events began, the sessions s1, s2 ... in the order the scenario met them (another session's events, an earlier scenario's
/// expiring, left out), no times.
/// </summary>
sealed class LifetimeRun
{
    readonly LifetimeTarget target;
    readonly HttpClient client;
    readonly List<(string Label, string Text)> said = new();
    readonly List<Func<List<string>, string>> facts = new();
    readonly List<string> sessions = new();

    public LifetimeRun(LifetimeTarget target)
    {
        this.target = target;
        client = target.Client();
    }

    static readonly Regex SessionId = new("^[a-z0-5]{24}$", RegexOptions.CultureInvariant);

    /// <summary>A GET (with the session's cookie): its status and text ("status text").</summary>
    public async Task<string> Get(string url, string cookies = null)
    {
        try
        {
            var (status, text, response) = await Stress.Within(Http.Get(client, url, cookies), TimeSpan.FromSeconds(90), url);
            using (response)
            {
                foreach (var field in text.Split(' ', '\r', '\n'))
                    if (field.StartsWith("id=") && SessionId.IsMatch(field[3..]) && !sessions.Contains(field[3..])) sessions.Add(field[3..]);
                if (Security.ErrorPage.Detail(text) is { } error) lock (target.ErrorPages) target.ErrorPages.Add(url + ": " + error);
                return status + " " + Clean(text);
            }
        }
        catch (HttpRequestException e) { return "failed " + e.Message; }
    }

    /// <summary>The page's text, its markup's white space made one, at most 300 characters (an error page's title).</summary>
    static string Clean(string text)
    {
        var title = Regex.Match(text, "<title>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        if (title.Success) text = title.Groups[1].Value;
        text = Regex.Replace(text, "<[^>]*>", " ");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > 300 ? text[..300] : text;
    }

    /// <summary>A new session: its cookie.</summary>
    public async Task<string> StartSession(string label, string query = "")
    {
        var (status, text, response) = await Http.Get(client, "sess.ashx?k=start" + query);
        using (response)
        {
            var id = Http.Fields(text)["id"];
            if (!sessions.Contains(id)) sessions.Add(id);
            Say(label, status + " " + text);
            return Http.Cookies(response);
        }
    }

    public void Say(string label, string text) { lock (said) said.Add((label, text)); }

    /// <summary>A fact of the events (their order), said with the rest.</summary>
    public void Fact(Func<List<string>, string> fact) => facts.Add(fact);

    /// <summary>The application now (hello.ashx, not counted).</summary>
    public async Task<string> Application()
    {
        string text = null;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            text = await Get("hello.ashx?count=0");
            var app = Regex.Match(text, "app=([0-9a-f]{8})");
            if (text.StartsWith("200 ") && app.Success) return app.Groups[1].Value;
            await Task.Delay(1000);
        }
        throw new InvalidOperationException("the application did not answer: " + text);
    }

    /// <summary>Waits until the events have a line (a regular expression), at most the time given; whether they had.</summary>
    public async Task<bool> WaitFor(string pattern, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        var regex = new Regex(pattern, RegexOptions.CultureInvariant);
        while (clock.Elapsed < timeout)
        {
            if (target.Events().Any(regex.IsMatch)) return true;
            await Task.Delay(250);
        }
        return false;
    }

    /// <summary>
    /// A new start of the application: the one running unloaded (HttpRuntime.UnloadAppDomain; web.config written first when
    /// the scenario has its own), its end waited for, the events cleared: the scenario's first request starts the next.
    /// </summary>
    public async Task Fresh(string webConfig = null)
    {
        var app = await Application();
        var current = File.ReadAllText(Path.Combine(target.Root, "web.config"));
        if (webConfig != null && webConfig != current) target.Write("web.config", webConfig);
        else await Get("unload.ashx");
        await WaitFor("^" + app + " Application_End", TimeSpan.FromSeconds(60));
        await Task.Delay(1500);
        // (the next application, started by nothing yet on IIS; on the port its worker, waiting for a request)
        target.ClearEvents();
    }

    /// <summary>What the scenario saw: its answers in order, each application's events, the facts.</summary>
    public List<string> Finish() => Finish(target.Events());

    /// <summary>The events now (before a scenario puts its site back: that restart's events are not the scenario's).</summary>
    public List<string> Snapshot() => target.Events();

    public List<string> Finish(List<string> events)
    {
        // The stop's two first calls come at once (HostingEnvironment cancels the background work items, the registered
        // objects' Stop(false), in the order of a Hashtable's keys): in one order.
        events = events.ToList();
        for (var i = 1; i < events.Count; i++)
            if (events[i - 1].EndsWith(" work item cancelled") && events[i].EndsWith(" registered Stop(False)") && events[i - 1].Split(' ')[0] == events[i].Split(' ')[0])
                (events[i - 1], events[i]) = (events[i], events[i - 1]);
        var apps = new List<string>();
        foreach (var line in events)
        {
            var app = line.Split(' ')[0];
            if (!apps.Contains(app)) apps.Add(app);
        }
        string Normalize(string text)
        {
            for (var i = 0; i < apps.Count; i++) text = text.Replace(apps[i], "app" + (i + 1));
            for (var i = 0; i < sessions.Count; i++) text = text.Replace(sessions[i], "s" + (i + 1));
            text = Regex.Replace(text, "app=[0-9a-f]{8}", "app=app?");
            return text;
        }
        // Another session's events (an earlier scenario's, ending) left out.
        var named = events.Where(l => !Regex.IsMatch(l, @"Session_(Start|End) ") || sessions.Any(l.Contains)).Select(Normalize).ToList();
        var lines = new List<string>();
        lock (said) lines.AddRange(said.Select(s => s.Label + ": " + Normalize(s.Text)));
        for (var i = 0; i < apps.Count; i++)
        {
            var name = "app" + (i + 1) + " ";
            lines.Add("app" + (i + 1) + " events: " + string.Join(", ", named.Where(l => l.StartsWith(name)).Select(l => l[name.Length..])));
        }
        lines.AddRange(facts.Select(f => f(named)));
        return lines;
    }

    /// <summary>Whether the first line (its text after the application) comes before the second in the events.</summary>
    public static string Before(List<string> events, string first, string second)
    {
        // (a line "app what", or "app what more": the application's, a line's beginning; "what": any application's, its end)
        static bool Is(string line, string what) => line == what || line.StartsWith(what + " ") || line.EndsWith(" " + what);
        int a = events.FindIndex(l => Is(l, first)), b = events.FindIndex(l => Is(l, second));
        return first + " before " + second + ": " + (a < 0 || b < 0 ? "missing" : (a < b).ToString());
    }
}

/// <summary>
/// The scenarios (LifetimeTests): each run on IIS (the recording) and on the port, against a site of LifetimeSite's files,
/// each from a new start of its application. Their waits are wide (seconds where IIS's work takes milliseconds) so that
/// what they see is the same every run.
/// </summary>
static class LifetimeScenarios
{
    public sealed record Scenario(string Name, Func<LifetimeTarget, Task<List<string>>> Run, bool Stops = false);

    public static readonly Scenario[] All =
    {
        new("first requests together", FirstRequestsTogether),
        new("state after a restart", StateAfterRestart),
        new("a restart while a request runs: web.config", t => RestartWhileARequestRuns(t, "web.config")),
        new("a restart while a request runs: bin", t => RestartWhileARequestRuns(t, "bin")),
        new("a restart while a request runs: App_Code", t => RestartWhileARequestRuns(t, "App_Code")),
        new("a restart while a request runs: Global.asax", t => RestartWhileARequestRuns(t, "Global.asax")),
        new("a restart while a request runs: UnloadAppDomain", t => RestartWhileARequestRuns(t, "UnloadAppDomain")),
        new("session: a reader, then a writer", ReaderThenWriter),
        new("session: pages and handlers", SessionPagesAndHandlers),
        new("session: a lock older than the executionTimeout", LockTimeout),
        new("session: Abandon while a reader runs", AbandonWhileAReaderRuns),
        new("session: expiry", SessionExpiry),
        new("cache: Add from requests at once", CacheAddFromRequests),
        new("cache: Insert and Add from threads at once", CacheRace),
        new("cache: dependencies", CacheDependencies),
        new("cache: expirations", CacheExpirations),
        new("output cache: first requests at once", OutputCacheFirstRequests),
        new("executionTimeout under load", ExecutionTimeout),
        new("idle timeout", IdleTimeout),
        new("the host stops while a request runs", HostStops, Stops: true),
    };

    static Task<string>[] Together(LifetimeRun run, IEnumerable<string> urls, string cookies = null) => urls.Select(u => run.Get(u, cookies)).ToArray();

    /// <summary>Eight requests at once start the application: Application_Start once, before any of them.</summary>
    static async Task<List<string>> FirstRequestsTogether(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        var answers = await Task.WhenAll(Together(run, Enumerable.Range(0, 8).Select(i => "hello.ashx?k=" + i)));
        // (each its own count: which got which differs)
        run.Say("answers", string.Join(" | ", answers.Select(a => Regex.Replace(a, "requests=\\d+", "requests=n")).Distinct()));
        run.Say("counts", string.Join(",", answers.Select(a => int.Parse(Regex.Match(a, "requests=(\\d+)").Groups[1].Value)).OrderBy(n => n)));
        await Task.Delay(1000);
        return run.Finish();
    }

    /// <summary>
    /// A restart (web.config) loses the static fields, the application state, the cache and the InProc sessions: the next
    /// application counts from 1, its session new (the same id, the cookie's).
    /// </summary>
    static async Task<List<string>> StateAfterRestart(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        run.Say("first", await run.Get("hello.ashx?set=1"));
        run.Say("second", await run.Get("hello.ashx"));
        var cookies = await run.StartSession("session", "&set=1");
        run.Say("session again", await run.Get("sess.ashx?k=again", cookies));
        var app = await run.Application();
        target.Write("web.config", LifetimeSite.WebConfigChanged(File.ReadAllText(Path.Combine(target.Root, "web.config")), 1));
        await run.WaitFor("^" + app + " Application_End", TimeSpan.FromSeconds(60));
        await Task.Delay(1000);
        run.Say("after the restart", await run.Get("hello.ashx"));
        run.Say("the session after the restart", await run.Get("sess.ashx?k=after", cookies));
        var events = run.Snapshot();
        target.Write("web.config", File.ReadAllText(Path.Combine(target.Root, "web.config")).Replace("<add key=\"change\" value=\"1\" />", "<add key=\"change\" value=\"0\" />"));
        var next = await run.Application();
        await run.WaitFor("^" + next + " Application_End", TimeSpan.FromSeconds(60));
        await Task.Delay(1000);
        return run.Finish(events);
    }

    /// <summary>
    /// A change while a request (S, 10 seconds: longer than the next application's compilation and start) runs, and a request (N) after it: IIS's documented behaviour, an overlapped
    /// recycle of the AppDomain (the requests in progress complete in the old one, the next ones go to the new one).
    /// </summary>
    static async Task<List<string>> RestartWhileARequestRuns(LifetimeTarget target, string what)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        var app = await run.Application();
        var slow = run.Get("slow.ashx?k=S&ms=10000");
        await Task.Delay(1000);
        var config = Path.Combine(target.Root, "web.config");
        switch (what)
        {
            case "web.config": target.Write("web.config", LifetimeSite.WebConfigChanged(File.ReadAllText(config), 2)); break;
            case "bin": target.Write("bin/readme.txt", "changed"); break;
            case "App_Code": target.Write("App_Code/Version.cs", LifetimeSite.VersionCode(1)); break;
            case "Global.asax": target.Write("Global.asax", LifetimeSite.GlobalAsax.Replace("// version 0", "// version 1")); break;
            default: run.Say("unload", await run.Get("unload.ashx")); break;
        }
        await Task.Delay(1500);
        var next = run.Get("slow.ashx?k=N&ms=0");
        run.Say("N", await next);
        run.Say("S", await slow);
        run.Say("after", await run.Get("hello.ashx?count=0"));
        await run.WaitFor("^" + app + " Application_End", TimeSpan.FromSeconds(60));
        await Task.Delay(1000);
        run.Fact(events => LifetimeRun.Before(events, "N end", "S end"));
        run.Fact(events => LifetimeRun.Before(events, "app2 Application_Start", "app1 Application_End"));
        run.Fact(events => LifetimeRun.Before(events, "app1 registered Stop(False)", "S end"));
        var events = run.Snapshot();
        // (put back: the next scenario's site as it was)
        switch (what)
        {
            case "web.config": target.Write("web.config", File.ReadAllText(config).Replace("value=\"2\"", "value=\"0\"")); break;
            case "bin": target.Write("bin/readme.txt", "the application's bin"); break;
            case "App_Code": target.Write("App_Code/Version.cs", LifetimeSite.VersionCode(0)); break;
            case "Global.asax": target.Write("Global.asax", LifetimeSite.GlobalAsax); break;
        }
        if (what != "UnloadAppDomain")
        {
            var current = await run.Application();
            await run.WaitFor("^" + current + " Application_End", TimeSpan.FromSeconds(60));
            await Task.Delay(1000);
        }
        return run.Finish(events);
    }

    /// <summary>A read-only request runs (no lock); an exclusive one that comes meanwhile.</summary>
    static async Task<List<string>> ReaderThenWriter(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        var cookies = await run.StartSession("session");
        var reader = run.Get("sessro.ashx?k=R&ms=2000", cookies);
        await Task.Delay(500);
        var writer = run.Get("sess.ashx?k=W&ms=200", cookies);
        run.Say("R", await reader);
        run.Say("W", await writer);
        // A writer, then a reader: the reader waits.
        var writer2 = run.Get("sess.ashx?k=W2&ms=1500", cookies);
        await Task.Delay(500);
        var reader2 = run.Get("sessro.ashx?k=R2&ms=0", cookies);
        run.Say("W2", await writer2);
        run.Say("R2", await reader2);
        run.Fact(events => LifetimeRun.Before(events, "W end", "R end v=-"));
        run.Fact(events => LifetimeRun.Before(events, "W2 end", "R2 start"));
        return run.Finish();
    }

    /// <summary>EnableSessionState's pages with the handlers: two exclusive (a page and a handler) one after the other, a
    /// read-only page with a read-only handler together, a page without session beside an exclusive one.</summary>
    static async Task<List<string>> SessionPagesAndHandlers(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        var cookies = await run.StartSession("session");
        var a = run.Get("sesspage.aspx?k=P&ms=1500", cookies);
        await Task.Delay(300);
        var b = run.Get("sess.ashx?k=H&ms=0", cookies);
        run.Say("page", await a);
        run.Say("handler", await b);
        var c = run.Get("sessropage.aspx?k=RP&ms=1500", cookies);
        await Task.Delay(300);
        var d = run.Get("sessro.ashx?k=RH&ms=0", cookies);
        run.Say("read-only page", await c);
        run.Say("read-only handler", await d);
        var e = run.Get("sess.ashx?k=X&ms=1500", cookies);
        await Task.Delay(300);
        var f = run.Get("slow.ashx?k=NS&ms=0", cookies);
        run.Say("exclusive", await e);
        run.Say("no session", await f);
        run.Fact(events => LifetimeRun.Before(events, "P end", "H start"));
        run.Fact(events => LifetimeRun.Before(events, "RH end v=-", "RP end"));
        run.Fact(events => LifetimeRun.Before(events, "NS end", "X end"));
        return run.Finish();
    }

    /// <summary>
    /// A request holds the session's lock 6 seconds; another (executionTimeout 2 seconds) comes: SessionStateModule releases a
    /// lock older than the waiting request's executionTimeout, and the waiting request runs while the holder still does.
    /// </summary>
    static async Task<List<string>> LockTimeout(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        var cookies = await run.StartSession("session");
        var holder = run.Get("sess.ashx?k=H&ms=6000", cookies);
        await Task.Delay(500);
        run.Say("waiter", await run.Get("locktimeout.ashx?k=L", cookies));
        run.Say("holder", await holder);
        run.Say("after", await run.Get("sessro.ashx?k=A", cookies));
        run.Fact(events => LifetimeRun.Before(events, "L end", "H end"));
        return run.Finish();
    }

    /// <summary>A read-only request runs; another of the session abandons it: Session_End when, what the reader saw, the next
    /// request's session.</summary>
    static async Task<List<string>> AbandonWhileAReaderRuns(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        var cookies = await run.StartSession("session", "&set=1");
        var reader = run.Get("sessro.ashx?k=R&ms=2000", cookies);
        await Task.Delay(500);
        run.Say("abandon", await run.Get("abandon.ashx", cookies));
        run.Say("reader", await reader);
        await Task.Delay(500);
        run.Say("next", await run.Get("sess.ashx?k=next", cookies));
        await Task.Delay(500);
        run.Fact(events => LifetimeRun.Before(events, "Session_End s1 3 items", "R end v=x"));
        return run.Finish();
    }

    /// <summary>A session (timeout 1 minute) left: Session_End (its items still there) within two minutes and a half; the next
    /// request with its cookie.</summary>
    static async Task<List<string>> SessionExpiry(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        var cookies = await run.StartSession("session", "&set=1");
        run.Say("ended within 150 s", (await run.WaitFor("Session_End ", TimeSpan.FromSeconds(150))).ToString());
        run.Say("next", await run.Get("sess.ashx?k=next", cookies));
        await Task.Delay(500);
        return run.Finish();
    }

    /// <summary>Ten requests at once Add one key: one wins, the others get its value.</summary>
    static async Task<List<string>> CacheAddFromRequests(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        await run.Get("hello.ashx");
        var key = Guid.NewGuid().ToString("N");
        var answers = await Task.WhenAll(Together(run, Enumerable.Range(0, 10).Select(i => "cacheadd.ashx?run=" + key + "&k=K" + i)));
        var winners = answers.Where(a => a == "200 won").ToList();
        var lost = answers.Where(a => a.StartsWith("200 lost to ")).Select(a => a["200 lost to ".Length..]).Distinct().ToList();
        run.Say("winners", winners.Count.ToString());
        run.Say("the others got one value", (lost.Count == 1).ToString());
        run.Say("answered", answers.Count(a => a.StartsWith("200 ")).ToString());
        return run.Finish();
    }

    static async Task<List<string>> CacheRace(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        run.Say("race", await run.Get("cacherace.ashx"));
        return run.Finish();
    }

    /// <summary>A file not there yet, then made; a folder, a file added to it and one changed; a key whose item is replaced.</summary>
    static async Task<List<string>> CacheDependencies(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        run.Say("inserted", await run.Get("cachedep.ashx?op=insert"));
        await Task.Delay(1500);
        run.Say("a while after", await run.Get("cachedep.ashx?op=state"));
        await run.Get("cachedep.ashx?op=later");
        await Task.Delay(3000);
        run.Say("the file made", await run.Get("cachedep.ashx?op=state"));
        await run.Get("cachedep.ashx?op=folder");
        await Task.Delay(3000);
        run.Say("a file added to the folder", await run.Get("cachedep.ashx?op=state"));
        return run.Finish();
    }

    /// <summary>
    /// An absolute expiration with an update callback (it keeps the item once, as v2), a sliding one kept by gets: what is
    /// there at times well before and after them, the callbacks (the cache's timer finds expired items: the callbacks came
    /// within the minute).
    /// </summary>
    static async Task<List<string>> CacheExpirations(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        run.Say("inserted", await run.Get("cacheexp.ashx?op=insert"));
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(1000);
            var got = await run.Get("cacheexp.ashx?op=get");
            if (i == 4) run.Say("the sliding one kept by gets (5 s)", Regex.Match(got, "sliding=\\S+").Value);
        }
        await Task.Delay(6000);
        run.Say("the sliding one left 6 s", Regex.Match(await run.Get("cacheexp.ashx?op=state2"), "sliding=\\S+").Value);
        // The update callback's two calls, and the sliding one's removal: within 90 seconds.
        string state = null;
        for (var i = 0; i < 90; i++)
        {
            state = await run.Get("cacheexp.ashx?op=state");
            if (state.Contains("update=-") && Regex.Matches(state, " update Expired").Count >= 2 && state.Contains("exp-sliding(s)")) break;
            await Task.Delay(1000);
        }
        // (the two items' callbacks in the order the cache's timer found them: each item's own in order)
        var calls = Regex.Replace(state, " sliding=\\S+", "").Split(" calls: ");
        var each = calls.Length > 1 ? calls[1].Split(", ") : Array.Empty<string>();
        run.Say("at last", calls[0] + " update: " + string.Join(", ", each.Where(c => c.StartsWith("exp-update"))) + "; sliding: " + string.Join(", ", each.Where(c => c.StartsWith("exp-sliding"))));
        return run.Finish();
    }

    /// <summary>Six first requests at once of a page of the output cache (each render a second): how many rendered; the next.</summary>
    static async Task<List<string>> OutputCacheFirstRequests(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        await run.Get("hello.ashx");
        var key = Guid.NewGuid().ToString("N");
        var answers = await Task.WhenAll(Together(run, Enumerable.Range(0, 6).Select(_ => "outputcache.aspx?run=" + key)));
        run.Say("renders", await run.Get("renders.ashx?run=" + key));
        run.Say("answers", string.Join(",", answers.OrderBy(a => a, StringComparer.Ordinal)));
        run.Say("next", await run.Get("outputcache.aspx?run=" + key));
        run.Say("renders after", await run.Get("renders.ashx?run=" + key));
        return run.Finish();
    }

    /// <summary>Four requests at once beyond executionTimeout (2 seconds; a page of 20 seconds): their answers, whether their code went on.</summary>
    static async Task<List<string>> ExecutionTimeout(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        await run.Get("hello.ashx");
        var answers = await Task.WhenAll(Together(run, Enumerable.Range(0, 4).Select(i => "timeout.aspx?k=T" + i)));
        // (the status: the error page's text is in the language of the server's)
        run.Say("answers", string.Join(" | ", answers.Select(a => a.Split(' ')[0]).Distinct()));
        await Task.Delay(1000);
        run.Say("a request after", await run.Get("hello.ashx?count=0"));
        var events = target.Events();
        run.Say("ended", events.Count(l => Regex.IsMatch(l, " T\\d end$")) + " of " + events.Count(l => Regex.IsMatch(l, " T\\d start$")));
        // (the requests' starts in the order they came)
        return run.Finish(events.Select(l => Regex.Replace(l, " T\\d ", " T ")).ToList());
    }

    /// <summary>hostingEnvironment's idleTimeout (1 minute): the application ends after that without requests (within three
    /// minutes), the next request starts it again.</summary>
    static async Task<List<string>> IdleTimeout(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        var config = Path.Combine(target.Root, "web.config");
        var original = File.ReadAllText(config);
        await run.Fresh(LifetimeSite.WebConfigWith("idleTimeout=\"1\""));
        run.Say("first", await run.Get("hello.ashx"));
        run.Say("ended within 180 s", (await run.WaitFor(" Application_End ", TimeSpan.FromSeconds(180))).ToString());
        await Task.Delay(1000);
        run.Say("next", await run.Get("hello.ashx"));
        var events = run.Snapshot();
        target.Write("web.config", original);
        await Task.Delay(500);
        var app = await run.Application();
        await run.WaitFor("^" + app + " Application_End", TimeSpan.FromSeconds(60));
        await Task.Delay(1000);
        return run.Finish(events);
    }

    /// <summary>The host stops (IIS: its application pool recycled; the port: its process stopped) while a request runs.</summary>
    static async Task<List<string>> HostStops(LifetimeTarget target)
    {
        var run = new LifetimeRun(target);
        await run.Fresh();
        var app = await run.Application();
        var slow = run.Get("slow.ashx?k=S&ms=4000");
        await Task.Delay(1000);
        target.StopHost();
        run.Say("S", await slow);
        await run.WaitFor("^" + app + " Application_End", TimeSpan.FromSeconds(60));
        await Task.Delay(1000);
        run.Fact(events => LifetimeRun.Before(events, "app1 registered Stop(False)", "S end"));
        return run.Finish();
    }
}
