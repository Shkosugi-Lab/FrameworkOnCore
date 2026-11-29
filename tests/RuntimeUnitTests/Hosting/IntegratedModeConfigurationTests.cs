using System.Reflection;
using System.Web;

namespace FrameworkOnCore.Runtime.Tests.Hosting;

/// <summary>
/// The integrated pipeline's configuration as the host reads it (IntegratedModeConfiguration), against Microsoft's "Modules
/// &lt;modules&gt;" (learn.microsoft.com/iis/configuration/system.webserver/modules/, "modules" below), "Handlers
/// &lt;handlers&gt;" (.../system.webserver/handlers/, "handlers") and "Request Limits &lt;requestLimits&gt;"
/// (.../security/requestfiltering/requestlimits/, "requestLimits").
/// </summary>
[Collection("Application")]
public class IntegratedModeConfigurationTests
{
    const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;

    /// <summary>The site as the running application, what the host read of the previous one's web.config forgotten.</summary>
    static Site Running(string webConfig = null, string profile = null)
    {
        var site = new Site(webConfig, profile).Run(watch: false);
        Forget();
        // what was read of another application's web.config (kept by its time only: two files written in the same tick of the clock look the same)
        var cache = typeof(HttpRuntime).Assembly.GetType("System.Web.IntegratedModeConfiguration").GetField("cache", Static);
        cache.SetValue(null, Activator.CreateInstance(cache.FieldType));
        return site;
    }

    /// <summary>
    /// What is kept between requests forgotten (web.config looked at again; the limits by URL folder, which are the one
    /// application's): a test's site is another application.
    /// </summary>
    static void Forget()
    {
        var type = typeof(HttpRuntime).Assembly.GetType("System.Web.IntegratedModeConfiguration");
        type.GetField("cacheCheckedUntil", Static).SetValue(null, 0L);
        ((System.Collections.IDictionary)type.GetField("limitsByFolder", Static).GetValue(null)).Clear();
    }

    static string Handlers(string entries) => Site.WebServer("<handlers>" + entries + "</handlers>");

    static string Handler(string verb, string path) => IntegratedModeConfiguration.FindHandlerType(verb, VirtualPath.Create(path));

    public sealed class First : IHttpModule { public void Init(HttpApplication context) { } public void Dispose() { } }
    public sealed class Second : IHttpModule { public void Init(HttpApplication context) { } public void Dispose() { } }

    static HttpModuleCollection Modules(params (string Name, IHttpModule Module)[] modules)
    {
        var collection = (HttpModuleCollection)Activator.CreateInstance(typeof(HttpModuleCollection), true);
        foreach (var (name, module) in modules) collection.AddModule(name, module);
        return collection;
    }

    // --- modules

    [Fact] // the host's choice: without system.webServer/modules, the classic pipeline's modules as they are
    public void Without_modules_the_classic_ones_are_kept()
    {
        using var site = Running();
        var modules = Modules(("First", new First()));
        Assert.Same(modules, IntegratedModeConfiguration.ApplyModules(modules));
        using var empty = Running(Site.WebServer("<modules />"));
        Assert.Same(modules, IntegratedModeConfiguration.ApplyModules(modules));
    }

    [Fact] // modules: add (a managed module: its type), remove, clear, in the order listed; the summary: entries without a type are IIS's native modules
    public void Modules_are_added_removed_and_cleared()
    {
        using var site = Running(Site.WebServer("<modules><remove name='first' /><add name='Native' /><add name='Mine' type='" + typeof(First).AssemblyQualifiedName + "' />" +
            "<add name='Second' type='" + typeof(Second).AssemblyQualifiedName + "' /></modules>"));
        var result = IntegratedModeConfiguration.ApplyModules(Modules(("First", new First()), ("Second", new Second())));
        Assert.Equal(new[] { "Mine", "Second" }, result.AllKeys);
        Assert.IsType<First>(result["Mine"]);
        Assert.IsType<Second>(result["Second"]);
        using var cleared = Running(Site.WebServer("<modules><clear /><add name='Mine' type='" + typeof(Second).AssemblyQualifiedName + "' /></modules>"));
        Assert.Equal(new[] { "Mine" }, IntegratedModeConfiguration.ApplyModules(Modules(("First", new First()))).AllKeys);
    }

    // --- handlers

    [Fact] // a web.config of .NET 2.0's time (<configuration xmlns=".../NetConfiguration/v2.0">), which IIS and ASP.NET read as any: its modules and handlers
    public void A_web_config_with_the_configuration_namespace_is_read()
    {
        const string ns = "<configuration xmlns='http://schemas.microsoft.com/.NetConfiguration/v2.0'><system.webServer>";
        using var site = Running(ns + "<modules><clear /><add name='Mine' type='" + typeof(Second).AssemblyQualifiedName + "' /></modules>" +
            "<handlers><remove name='OPTIONSVerbHandler' /><add name='Api' verb='*' path='api/*' type='A' /></handlers></system.webServer></configuration>");
        Assert.Equal(new[] { "Mine" }, IntegratedModeConfiguration.ApplyModules(Modules(("First", new First()))).AllKeys);
        site.Host();
        Assert.Equal("A", IntegratedModeConfiguration.FindHandlerType("GET", System.Web.VirtualPath.Create("/api/x")));
    }

    [Fact] // AnswersOptions: IIS's OPTIONSVerbHandler answers OPTIONS unless a managed handler of the application's takes the verb or web.config removes it (IIS 10: 200, Allow and Public)
    public void Options_is_iis_s_unless_the_application_takes_it()
    {
        using (var plain = Running(Handlers("<add name='Pages' verb='GET,HEAD,POST' path='*.page' type='P' />")))
        {
            plain.Host();
            Assert.True(IntegratedModeConfiguration.AnswersOptions("/a.page"));
            Assert.True(IntegratedModeConfiguration.AnswersOptions("/a.txt"));
        }
        // A Web API's web.config: the extensionless handler for every verb, IIS's OPTIONS handler removed.
        using (var api = Running(Handlers("<remove name='OPTIONSVerbHandler' /><add name='Api' verb='*' path='api/*' type='A' />")))
        {
            api.Host();
            Assert.False(IntegratedModeConfiguration.AnswersOptions("/a.txt"));
        }
        using (var own = Running(Handlers("<add name='Cors' verb='OPTIONS' path='*.svc' type='C' />")))
        {
            own.Host();
            Assert.False(IntegratedModeConfiguration.AnswersOptions("/x.svc"));
            Assert.True(IntegratedModeConfiguration.AnswersOptions("/x.txt"));
        }
    }

    [Fact] // handlers (resourceType: Unspecified, the default, maps the request whatever is there; File, Directory, Either need one): a managed
           // handler's URL with no file goes to System.Web. Observed on IIS 10: nopCommerce's /pricelist.csv (PricelistHandler, no such file) is
           // the handler's 200; it was ASP.NET Core's 404 (the host gave System.Web only the handled types, the files and the extensionless URLs).
    public void A_managed_handler_s_url_without_a_file_goes_to_System_Web()
    {
        using var site = Running(Handlers("<add name='Pricelist' verb='*' path='pricelist.csv' preCondition='integratedMode' type='P' />" +
            "<add name='Files' verb='GET' path='*.file' resourceType='File' type='F' /><add name='Either' path='*.either' resourceType='Either' type='E' />" +
            "<add name='Native' path='*.native' modules='StaticFileModule' />"));
        var host = site.Host();
        Assert.True(IntegratedModeConfiguration.HandlesWithoutResource("GET", "/pricelist.csv"));
        Assert.True(IntegratedModeConfiguration.HandlesWithoutResource("POST", "/shop/PRICELIST.CSV"));
        Assert.False(IntegratedModeConfiguration.HandlesWithoutResource("GET", "/a.file"));
        Assert.False(IntegratedModeConfiguration.HandlesWithoutResource("GET", "/a.either"));
        Assert.False(IntegratedModeConfiguration.HandlesWithoutResource("GET", "/a.native"));
        Assert.False(IntegratedModeConfiguration.HandlesWithoutResource("GET", "/other.csv"));
        bool Legacy(string path)
        {
            var context = Site.Request("/");
            context.Request.Path = new Microsoft.AspNetCore.Http.PathString(path);
            return host.IsLegacyRequest(context);
        }
        Assert.True(Legacy("/pricelist.csv"));
        Assert.False(Legacy("/a.file"));
        Assert.False(Legacy("/none.csv"));
        // The handler's type is still the one System.Web runs (HttpApplication's mapping).
        Assert.Equal("P", Handler("GET", "/pricelist.csv"));
    }

    [Fact] // handlers: the first mapping that matches the request (its path: a file name's wildcard; its verbs, comma separated, or *)
    public void A_handler_is_found_by_path_and_verb()
    {
        using var site = Running(Handlers("<add name='a' path='*.ashx' verb='GET, POST' type='A' /><add name='b' path='*.ashx' verb='*' type='B' />" +
            "<add name='c' path='report?.axd' type='C' />"));
        Assert.Equal("A", Handler("post", "/x/y.ashx"));
        Assert.Equal("B", Handler("PUT", "/x/y.ashx"));
        Assert.Equal("C", Handler("GET", "/report1.axd"));
        Assert.Null(Handler("GET", "/report12.axd"));
        Assert.Null(Handler("GET", "/y.aspx"));
    }

    [Fact] // the host's choice (summary of the code): a path from "~/" matched against the whole virtual path (IIS takes '~' as a character)
    public void A_handler_path_with_a_slash_is_the_whole_path()
    {
        using var site = Running(Handlers("<add name='api' path='~/api/*' verb='*' type='Api' />"));
        Assert.Equal("Api", Handler("GET", "/api/items"));
        Assert.Null(Handler("GET", "/other/api/items"));
    }

    [Fact] // seen on IIS 10 (NavigationProbe's Y/Redirect.ashx; a folder's web.config tried on IIS): a path with a '/' and without a
           // leading one matches the end of the URL's path, whole segments; from a '/' the whole path; '*' within a segment
    public void A_handler_path_with_a_folder_matches_the_end_of_the_path()
    {
        using var site = Running(Handlers(
            "<add name='r' path='Y/Redirect.ashx' verb='*' type='Redirect' />" +
            "<add name='z' path='Z/R.ashx' verb='*' type='Z' />" +
            "<add name='root' path='/T/H/Root.ashx' verb='*' type='Root' />" +
            "<add name='abs' path='/H/Abs.ashx' verb='*' type='Abs' />" +
            "<add name='foo' path='H/*.foo' verb='*' type='Foo' />"));
        Assert.Equal("Redirect", Handler("GET", "/Y/Redirect.ashx"));
        Assert.Equal("Z", Handler("GET", "/T/H/Z/R.ashx"));
        Assert.Equal("Z", Handler("GET", "/T/H/X/Z/R.ashx"));
        Assert.Null(Handler("GET", "/T/H/XZ/R.ashx"));
        Assert.Equal("Root", Handler("GET", "/T/H/Root.ashx"));
        Assert.Null(Handler("GET", "/T/H/Abs.ashx"));
        Assert.Equal("Abs", Handler("GET", "/H/Abs.ashx"));
        Assert.Equal("Foo", Handler("GET", "/T/H/a.foo"));
        Assert.Null(Handler("GET", "/T/H/Sub/a.foo"));
    }

    [Fact] // handlers: remove and clear; the host's choice: entries without a type or a path (IIS's native handlers), TransferRequestHandler (every request reaches the managed pipeline here) left out
    public void Handlers_are_removed_cleared_and_skipped()
    {
        using var site = Running(Handlers("<add name='gone' path='*.a' type='Gone' /><clear /><add name='x' path='*.x' type='X1' /><remove name='X' />" +
            "<add name='native' path='*.n' modules='StaticFileModule' /><add name='nopath' type='NoPath' />" +
            "<add name='ExtensionlessUrlHandler-Integrated-4.0' path='*.' verb='*' type='System.Web.Handlers.TransferRequestHandler' />" +
            "<add name='y' path='*.y' type='Y1' /><add name='y' path='*.y' type='Y2' />"));
        Assert.Null(Handler("GET", "/a.a"));
        Assert.Null(Handler("GET", "/a.x"));
        Assert.Null(Handler("GET", "/a.n"));
        Assert.Null(Handler("GET", "/a."));
        // the host's choice: a second add of a name replaces the first (IIS: a duplicate entry is a configuration error)
        Assert.Equal("Y2", Handler("GET", "/a.y"));
    }

    [Fact] // the summary of the code: system.webServer directly under configuration, or in a location for the application itself
    public void Handlers_of_the_application_location_count()
    {
        using var site = Running("<configuration><location path='.'><system.webServer><handlers><add name='a' path='*.a' type='A' /></handlers></system.webServer></location>" +
            "<location path='sub'><system.webServer><handlers><add name='b' path='*.b' type='B' /></handlers></system.webServer></location>" +
            "<location><system.webServer><handlers><add name='c' path='*.c' type='C' /></handlers></system.webServer></location></configuration>");
        Assert.Equal("A", Handler("GET", "/x.a"));
        Assert.Equal("C", Handler("GET", "/x.c"));
    }

    [Fact]
    // IIS 10's applicationHost.config: the handlers section has no allowDefinition (modules': MachineToApplication) and is unlocked
    // (<location path="" overrideMode="Allow">): a <location path> or a folder's web.config maps that folder's handlers (an uploads folder's)
    public void Handlers_of_a_folder_location_count_in_the_folder()
    {
        using var site = Running("<configuration><location path='sub'><system.webServer><handlers><add name='b' path='*.b' type='B' /></handlers></system.webServer></location></configuration>");
        Assert.Equal("B", Handler("GET", "/sub/x.b"));
        Assert.Null(Handler("GET", "/x.b"));
    }

    [Fact] // IIS's configuration inheritance: a folder's web.config's handlers over the application's, in that folder only (its clear too)
    public void Handlers_of_a_folder_web_config_count_in_the_folder()
    {
        using var site = Running(Handlers("<add name='a' path='*.a' type='A' />"));
        site.Write("up/web.config", Handlers("<clear /><add name='b' path='*.b' type='B' />"));
        Assert.Equal("B", Handler("GET", "/up/x.b"));
        Assert.Null(Handler("GET", "/up/x.a"));
        Assert.Equal("A", Handler("GET", "/x.a"));
        Assert.Null(Handler("GET", "/x.b"));
    }

    [Fact] // the host's choice: a web.config that is not XML (or none) has no modules nor handlers here (System.Web's configuration reports it)
    public void A_broken_or_missing_web_config_has_nothing()
    {
        using var site = Running("<configuration>");
        Assert.Null(Handler("GET", "/x.ashx"));
        using var none = Running();
        Assert.Null(Handler("GET", "/x.ashx"));
    }

    [Fact] // the summary of the code: web.config read again when it changes (looked at once a second at most)
    public void A_changed_web_config_is_read_again()
    {
        using var site = Running(Handlers("<add name='a' path='*.a' type='A1' />"));
        Assert.Equal("A1", Handler("GET", "/x.a"));
        Forget();
        Assert.Equal("A1", Handler("GET", "/x.a"));   // the same file: what was read
        site.Write("web.config", Handlers("<add name='a' path='*.a' type='A2' />"));
        File.SetLastWriteTimeUtc(Path.Combine(site.Root, "web.config"), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("A1", Handler("GET", "/x.a"));   // within the second: not looked at
        Forget();
        Assert.Equal("A2", Handler("GET", "/x.a"));
    }

    // --- requestLimits

    [Fact] // requestLimits: maxAllowedContentLength 30,000,000, maxUrl 4,096, maxQueryString 2,048 by default
    public void The_request_limits_default_to_IIS()
    {
        using var site = Running();
        Assert.Equal((30000000L, 4096, 2048), IntegratedModeConfiguration.RequestLimits("/a.aspx"));
    }

    [Fact] // requestLimits: the server's, then web.config's, then a folder's (an upload folder's larger limit); the host's choice: a value that is not a number ignored
    public void The_request_limits_of_a_folder()
    {
        static string Limits(string attributes) => "<security><requestFiltering><requestLimits " + attributes + " /></requestFiltering></security>";
        using var site = Running("<configuration><system.webServer>" + Limits("maxUrl='1000' maxQueryString='x'") + "</system.webServer>" +
            "<location path='upload'><system.webServer>" + Limits("maxAllowedContentLength='100000000'") + "</system.webServer></location></configuration>",
            Site.Profile(Limits("maxQueryString='500' maxAllowedContentLength='1000'")));
        Assert.Equal((1000L, 1000, 500), IntegratedModeConfiguration.RequestLimits("/a.aspx"));
        Assert.Equal((100000000L, 1000, 500), IntegratedModeConfiguration.RequestLimits("/upload/file.aspx"));
        Assert.Equal((1000L, 1000, 500), IntegratedModeConfiguration.RequestLimits("/b.aspx"));
    }
}
