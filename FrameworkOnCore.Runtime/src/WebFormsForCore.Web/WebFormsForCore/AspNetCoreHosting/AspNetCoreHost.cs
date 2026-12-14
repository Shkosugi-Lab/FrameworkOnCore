#if NETCOREAPP

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Permissions;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.Loader;
using System.Reflection;
using System.Linq;
using System.IO;
using System.Web;
using System.Web.Hosting;
using System.Web.Util;
using Core = Microsoft.AspNetCore.Http;

namespace System.Web.Hosting
{
    public class AspNetCoreHost : MarshalByRefObject, IRegisteredObject
    {
        private bool disableDirectoryListing;

        private string installPath;

        private string lowerCasedClientScriptPathWithTrailingSlash;

        private string lowerCasedVirtualPath;

        private string lowerCasedVirtualPathWithTrailingSlash;

        private volatile int pendingCallsCount;

        private string physicalClientScriptPath;

        private string physicalPath;

        private int port;

        private bool requireAuthentication;

		private IntPtr processToken;

		private string processUser;

        private string virtualPath;
        public bool HandleAllRequestsWithWebForms { get; set; } = false;
		public string[] HandleExtensions { get; set; } = new string[] { ".aspx", ".ashx", ".asmx", ".axd" };
        // Not served (404): IIS's request filtering's denied extensions (applicationHost.config, 404.7: .config, the sources,
        // the projects, the databases' files .mdf/.ldf/.mdb, .resources, ...), and .NET's own (.NET Core's Razor components,
        // appsettings.json). It had a few of them only: an App_Data database (.mdf, .ldf) or a project file was served.
        public string[] ProhibitedExtensions { get; set; } = new string[]
        {
            ".asa", ".asax", ".ascx", ".master", ".skin", ".browser", ".sitemap", ".config", ".cs", ".csproj", ".vb", ".vbproj",
            ".webinfo", ".licx", ".resx", ".resources", ".resource", ".mdb", ".vjsproj", ".java", ".jsl", ".ldb", ".dsdgm", ".ssdgm",
            ".lsad", ".ssmap", ".cd", ".dsprototype", ".lsaprototype", ".sdm", ".sdmDocument", ".mdf", ".ldf", ".ad", ".dd",
            ".ldd", ".sd", ".adprototype", ".lddprototype", ".exclude", ".refresh", ".compiled", ".msgx", ".vsdisco", ".rules",
            ".razor", "appsettings.json",
        };
        // ASP.NET Web Pages' files: IIS gives them to ASP.NET whatever the application's handlers (applicationHost.config's
        // cshtml-Integrated-4.0 and the others), where Web Pages serves them (an application of .cshtml pages: BlogEngine.NET's
        // admin, its widgets' editors) or else the root web.config's HttpForbiddenHandler answers 403. They were denied before
        // System.Web (404.7): every .cshtml page asked by its name was not found. Never a static file (their source).
        internal static readonly string[] WebPagesExtensions = { ".cshtml", ".vbhtml", ".cshtm", ".vbhtm" };

        static bool IsWebPagesFile(string path) => WebPagesExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

        /// <summary>A name of a type IIS maps to ASP.NET's handlers (HandleExtensions, Web Pages'): where IisUrl.Split takes the file.</summary>
        internal bool IsHandled(string name) => HandleExtensions.Any(ext => name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) || IsWebPagesFile(name);

        // A file's name System.Web answers with path info after it: a handled type's, or a managed handler's of the
        // application's web.config (IIS 10: "/a.txt/x" with a "*.txt" handler is the handler's, a.txt and its path info).
        internal bool IsHandledOrMapped(string name) => IsHandled(name);

        // The URL's file and path info, a handler of the application's taking a segment as the file (with the application's base).
        // A file followed by path info whose handler is a managed one of the application's (any path: "*" too) is System.Web's.
        internal (string FilePath, string PathInfo) SplitMapped(Core.HttpContext context, string path)
        {
            var handled = IisUrl.Split(path, IsHandled);
            if (handled.PathInfo.Length > 0) return handled;
            var pathBase = context.Request.PathBase.Value ?? "";
            var split = IisUrl.Split(path, IsHandled, candidate =>
            {
                if (IntegratedModeConfiguration.HasManagedHandler(pathBase + candidate)) return true;
                try { return FileCache.FileExists(MapPath(pathBase + candidate)); }
                catch (Exception e) when (e is HttpException || e is ArgumentException) { return false; }
            });
            return split.PathInfo.Length > 0 && IntegratedModeConfiguration.Resolve(context.Request.Method, pathBase + split.FilePath, null)?.Kind is "Managed" or "NativeTyped"
                ? split : (path, "");
        }
        /// <summary>
        /// The default documents of the site's root, as IIS has them (DefaultDocumentsFor("/")). Set (WebFormsOptions'
        /// DefaultDocuments, AddDefaultDocuments): the server's list in code, in place of IIS's own (the list of
        /// applicationHost.config on .NET Framework), which the original server's settings (IisProfile) and the
        /// application's web.config files change as on IIS. It was set and read by nobody since the list became each
        /// folder's (DefaultDocumentsFor): the options did nothing.
        /// </summary>
        public string[] DefaultDocuments
        {
            get => DefaultDocumentsFor("/");
            set { serverDefaultDocuments = value; defaultDocumentsByFolder.Clear(); }
        }

        /// <summary>Documents after the server's list (WebFormsOptions.AddDefaultDocuments), each once.</summary>
        public void AddDefaultDocuments(IEnumerable<string> documents) =>
            DefaultDocuments = (serverDefaultDocuments ?? IisDefaultDocuments).Concat(documents).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        // The server's list given in code (null: IIS's own).
        string[] serverDefaultDocuments;
        /// <summary>
        /// The pipeline mode the application is told (HttpRuntime.UsingIntegratedPipeline, the integrated mode's APIs and its
        /// configuration): IIS's integrated pipeline (false: an application pool's default), or the classic one (true: the
        /// original server's pool was classic). The requests are run by the classic engine whichever it is: integrated mode's
        /// is IIS's native pipeline (UseIntegratedMode made the first request fail: BuildIntegratedModuleCollection).
        /// </summary>
        public bool UseClassicMode = false;
        public Compilation.ClientBuildManager ClientBuildManager { get; set; } 
		public AppDomain AppDomain
        {
            get { return AppDomain.CurrentDomain; }
        }
		public AssemblyLoadContext LoadContext
		{
			get { return ApplicationManager.GetLoadContext(Assembly.GetCallingAssembly()); }
		}

		public AspNetCoreHost()
        {
            HostingEnvironment.RegisterObject(this);

        }

        public bool DisableDirectoryListing
        {
            get { return disableDirectoryListing; }
        }

        public string InstallPath
        {
            get { return installPath; }
        }

        public string NormalizedClientScriptPath
        {
            get { return lowerCasedClientScriptPathWithTrailingSlash; }
        }

        public string NormalizedVirtualPath
        {
            get { return lowerCasedVirtualPathWithTrailingSlash; }
        }

        public string PhysicalClientScriptPath
        {
            get { return physicalClientScriptPath; }
        }

        public string PhysicalPath
        {
            get { return physicalPath; }
        }

        public int Port
        {
            get { return port; }
        }

        public bool RequireAuthentication
        {
            get { return requireAuthentication; }
        }

        public string VirtualPath
        {
            get { return virtualPath; }
        }

        public HostingEnvironment HostingEnvironment { get; set; }

        #region IRegisteredObject Members

        void IRegisteredObject.Stop(bool immediate)
        {
            // The application is shutting down: the next connections are the next worker's (Linux, the listening sockets
            // kept by the supervisor), not this one's while its requests complete.
            ListenerHandoff.StopAccepting();

            // Make sure all the pending calls complete before this Object is unregistered: at most hostingEnvironment's
            // shutdownTimeout (30 seconds by default), as .NET Framework waits for its registered objects before it unloads
            // the AppDomain (the requests still running then end with it; IIS's shutdownTimeLimit ends the worker). A
            // request that never ended (a call without a timeout, a deadlock in the application) held the shutdown for
            // ever: the application never restarted, every request answered 503 from then on.
            //
            // Not on the thread that calls it: HostingEnvironment calls its registered objects' Stop(false) one after another,
            // and the application's own (an IRegisteredObject, QueueBackgroundWorkItem's scheduler) were told only once the
            // requests had ended (IIS 10 tells them at once, while the requests run: LifetimeTests). HostingEnvironment waits for
            // this object to unregister (at most its shutdownTimeout, then Stop(true)); HttpRuntime then releases the
            // application (its Dispose: the cache, Application_End) and the process restarts (ProcessRestart). HttpRuntime.Close
            // was called here: it marked the runtime's shutdown begun, and the release that calls Application_End never came.
            if (immediate)
            {
                HostingEnvironment.UnregisterObject(this);
                return;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                WaitForPendingCallsToFinish(ShutdownTimeout());
                HostingEnvironment.UnregisterObject(this);
            });
        }

        #endregion

        public void Configure(string virtualPath, string physicalPath,
                              bool requireAuthentication)
        {
            Configure(virtualPath, physicalPath, requireAuthentication, false);
        }

        public void Configure(string virtualPath, string physicalPath)
        {
            Configure(virtualPath, physicalPath, false, false);
        }

        readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> defaultDocumentsByFolder =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The default documents of the URL's folder, as IIS has them for it: IIS's own list, the original server's, the
        /// application's web.config's, its locations' and its folders' web.config files' down to the folder (IisConfiguration).
        /// </summary>
        internal string[] DefaultDocumentsFor(string path)
        {
            var root = physicalPath;
            if (root == null) return serverDefaultDocuments ?? IisDefaultDocuments;
            return defaultDocumentsByFolder.GetOrAdd(IisConfiguration.Deepest(root, path), _ =>
            {
                var sections = IisConfiguration.For(root, path)
                    .Select(s => (s.Server, Section: IisConfiguration.Child(s.WebServer, "defaultDocument"))).Where(s => s.Section != null).ToList();
                // The original server's list is the one IIS starts from (applicationHost.config's), not IIS's own; the list given in
                // code takes IIS's own's place.
                var documents = sections.Any(s => s.Server && IisConfiguration.Child(s.Section, "files") != null) ? Array.Empty<string>() : serverDefaultDocuments ?? IisDefaultDocuments;
                // enabled false turns the default documents off for the folder, not its list: a folder below that turns them
                // on again has the list (IIS 10: enabled false in a folder, true in one below, whose Default.htm is served;
                // the list was emptied and the folder below answered 403.14).
                var enabled = true;
                foreach (var (_, section) in sections)
                {
                    documents = ApplyDefaultDocuments(documents, section);
                    if ((string)section.Attribute("enabled") is { } value) enabled = !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
                }
                return enabled ? documents : Array.Empty<string>();
            });
        }

        /// <summary>Whether defaultDocument is enabled for the folder (the nearest enabled attribute's; IIS's default true).</summary>
        internal bool DefaultDocumentsEnabled(string path)
        {
            var root = physicalPath;
            if (root == null) return true;
            var enabled = true;
            foreach (var section in IisConfiguration.For(root, path).Select(s => IisConfiguration.Child(s.WebServer, "defaultDocument")).Where(s => s != null))
                if ((string)section.Attribute("enabled") is { } value) enabled = !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
            return enabled;
        }

        // IIS's defaultDocument, in its order and with its names (Default.asp, classic ASP, left out): a folder's file is found by
        // them without regard to case. It was another order, "iisstart.htm" was "iistart.htm".
        static readonly string[] IisDefaultDocuments = { "Default.htm", "index.htm", "index.html", "iisstart.htm", "default.aspx" };

        static string[] ApplyDefaultDocuments(string[] current, System.Xml.Linq.XElement section)
        {
            var inherited = current.ToList();
            var added = new List<string>();
            foreach (var element in IisConfiguration.Child(section, "files")?.Elements() ?? Enumerable.Empty<System.Xml.Linq.XElement>())
            {
                var value = ((string)element.Attribute("value"))?.Trim();
                switch (element.Name.LocalName)
                {
                    case "clear":
                        inherited.Clear();
                        added.Clear();
                        break;
                    case "remove" when !string.IsNullOrEmpty(value):
                        inherited.RemoveAll(name => name.Equals(value, StringComparison.OrdinalIgnoreCase));
                        added.RemoveAll(name => name.Equals(value, StringComparison.OrdinalIgnoreCase));
                        break;
                    case "add" when !string.IsNullOrEmpty(value) && !value.EndsWith(".asp", StringComparison.OrdinalIgnoreCase):
                        if (!added.Concat(inherited).Contains(value, StringComparer.OrdinalIgnoreCase)) added.Add(value);
                        break;
                }
            }
            return added.Concat(inherited).ToArray();
        }

        public void Configure(string virtualPath, string physicalPath,
                              bool requireAuthentication, bool disableDirectoryListing)
        {
            installPath = null;
            if (!virtualPath.StartsWith('/')) virtualPath = "/" + virtualPath;
            this.virtualPath = virtualPath;
            this.requireAuthentication = requireAuthentication;
            this.disableDirectoryListing = disableDirectoryListing;
            lowerCasedVirtualPath = CultureInfo.InvariantCulture.TextInfo.ToLower(virtualPath);
            lowerCasedVirtualPathWithTrailingSlash = virtualPath.EndsWith("/", StringComparison.Ordinal)
                                                          ? virtualPath
                                                          : virtualPath + "/";
            lowerCasedVirtualPathWithTrailingSlash =
                CultureInfo.InvariantCulture.TextInfo.ToLower(lowerCasedVirtualPathWithTrailingSlash);
            // FrameworkOnCore: with a separator at the end, as .NET Framework has the application's path
            // (Request.PhysicalApplicationPath, HttpRuntime.AppDomainAppPath: "C:\inetpub\app\"); applications add to it
            // (nopCommerce: PhysicalApplicationPath + "images\\thumbs", which went to "...appimages" otherwise).
            physicalPath = FileUtil.FixUpPhysicalDirectory(physicalPath);
            this.physicalPath = physicalPath;
            defaultDocumentsByFolder.Clear();
            // The application's files' state kept until they change (as IIS's file cache): the static files' requests.
            FileCache.Watch(physicalPath);

			var assembly = GetType().Assembly;
            ApplicationManager.SetLoadContextData(".appPath", physicalPath, assembly);
			ApplicationManager.SetLoadContextData(".appVPath", virtualPath, assembly);

			// AppDomain.BaseDirectory is the application's root on .NET Framework (bin is its private bin
			// path), and applications find their files from it (DNN: Install\DotNetNuke.install.config);
			// on .NET it is the entry assembly's folder, bin. AppContext.BaseDirectory reads
			// APP_CONTEXT_BASE_DIRECTORY first: the root, once bin's path is kept (AppBinDirectory).
			_ = AppBinDirectory.PhysicalPath;
			AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", physicalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar);

			physicalClientScriptPath = HttpRuntime.AspClientScriptPhysicalPath + Path.DirectorySeparatorChar;
            lowerCasedClientScriptPathWithTrailingSlash =
                CultureInfo.InvariantCulture.TextInfo.ToLower(HttpRuntime.AspClientScriptVirtualPath + "/");

        }

		private void ObtainProcessToken()
		{
			/*
			if (Interop.ImpersonateSelf(2))
			{
				Interop.OpenThreadToken(Interop.GetCurrentThread(), 0xf01ff, true, ref processToken);
				Interop.RevertToSelf();
				// ReSharper disable PossibleNullReferenceException
				// ReSharper restore PossibleNullReferenceException
			} */
		    processUser = WindowsIdentity.GetCurrent().Name;
		}


		public SecurityIdentifier GetProcessSid() => WindowsIdentity.GetCurrent().User;
        public IntPtr GetProcessToken() => WindowsIdentity.GetCurrent().Token;
        public string GetProcessUser() => WindowsIdentity.GetCurrent().Name;

        public override object InitializeLifetimeService()
        {
            // never expire the license
            return null;
        }

        public bool IsVirtualPathAppPath(string path)
        {
            if (path == null)
            {
                return false;
            }
            path = CultureInfo.InvariantCulture.TextInfo.ToLower(path);
            return (path == lowerCasedVirtualPath || path == lowerCasedVirtualPathWithTrailingSlash);
        }

        public bool IsVirtualPathInApp(string path, out bool isClientScriptPath)
        {
            isClientScriptPath = false;

            if (path == null)
            {
                return false;
            }

            if (virtualPath == "/" && path.StartsWith("/", StringComparison.Ordinal))
            {
                if (path.StartsWith(lowerCasedClientScriptPathWithTrailingSlash, StringComparison.Ordinal))
                {
                    isClientScriptPath = true;
                }
                return true;
            }

            path = CultureInfo.InvariantCulture.TextInfo.ToLower(path);

            if (path.StartsWith(lowerCasedVirtualPathWithTrailingSlash, StringComparison.Ordinal))
            {
                return true;
            }

            if (path == lowerCasedVirtualPath)
            {
                return true;
            }

            if (path.StartsWith(lowerCasedClientScriptPathWithTrailingSlash, StringComparison.Ordinal))
            {
                isClientScriptPath = true;
                return true;
            }

            return false;
        }

        public string MapPath(string path) => HostingEnvironment.MapPath(path);
        /// <summary>
        /// IIS's courtesy redirect: a folder asked for without its '/' is answered 301 to it with the '/' (the page's
        /// relative URLs are the folder's then). The default document was served without it.
        /// </summary>
        public bool RedirectToFolder(Core.HttpContext context)
        {
            var location = FolderLocation(context);
            if (location == null) return false;
            context.Response.StatusCode = 301;
            context.Response.Headers.Location = location;
            return true;
        }

        /// <summary>A folder's URL without its '/': where IIS redirects it to (the URL with it); null for another URL.</summary>
        internal string FolderLocation(Core.HttpContext context)
        {
            var path = context.Request.Path.Value;
            // (a name ending in whitespace: System.Web's VirtualPath trims it, the folder's name without it is not the URL's)
            if (string.IsNullOrEmpty(path) || path.EndsWith('/') || char.IsWhiteSpace(path[^1]) || AspNetCoreWorkerRequest.IsHidden(path)) return null;
            if (HandleExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))) return null;
            string mapped;
            try { mapped = MapPath(context.Request.PathBase.Value + path); }
            catch (HttpException) { return null; }
            catch (ArgumentException) { return null; }
            if (mapped == null || !FileCache.DirectoryExists(mapped)) return null;
            return (context.Request.PathBase + context.Request.Path).ToUriComponent() + "/" + context.Request.QueryString.Value;
        }

        /// <summary>
        /// A file of a type IIS's request filtering denies: its fileExtensions as applicationHost.config and web.config have them
        /// for the URL (IntegratedModeConfiguration.RequestFiltering: an application's own denied types, allowUnlisted false),
        /// and the port's own (ProhibitedExtensions beyond IIS's: .NET's appsettings.json, Razor's) unless the handled types'.
        /// web.config's fileExtensions were not read: a type an application denied there (.log, .bak) was served.
        /// </summary>
        public bool IsProhibited(Core.HttpContext context)
        {
            var path = context.Request.Path.Value ?? "";
            var filtering = IntegratedModeConfiguration.RequestFiltering((context.Request.PathBase.Value ?? "") + path);
            // A page's or a handler's URL with path info after it ("/locked/page.aspx/x"): IIS takes the segment of a type it
            // maps to ASP.NET as the file (IisUrl.Split: the path info after it), and its type is checked as the last segment's
            // is (IIS 10: 404.7 for a denied .aspx or .ashx with any path info). The last segment only was: the page ran. A
            // static file's name is no such segment (IIS 10: "/y.secret/x" is 404.0, no file; IisStaticFile answers path info so).
            // (Not for OPTIONS IIS's own handler answers: no handler's file, the last segment only: IIS 10's OPTIONS
            // "/locked/page.aspx/" is 200.)
            var (file, pathInfo) = IisUrl.Split(path, IsHandled);
            var ownOptions = Core.HttpMethods.IsOptions(context.Request.Method) && IntegratedModeConfiguration.AnswersOptions((context.Request.PathBase.Value ?? "") + path);
            if (!ownOptions && pathInfo.Length > 0 && filtering.Extensions.TryGetValue(IisUrl.Extension(file), out var handlerAllowed) && !handlerAllowed) return true;
            var name = path[(path.LastIndexOf('/') + 1)..];
            var dot = name.LastIndexOf('.');
            // (a name without a type, a folder's URL: the entry "." - IIS 10 with allowUnlisted false and "." allowed answers
            // "/folder/", "/folder/sub" and a name of no file as without the filter, 404.7 without the entry; it was 404.7
            // with it too)
            if (filtering.Extensions.TryGetValue(dot >= 0 ? name.Substring(dot) : ".", out var allowed)) return !allowed;
            if (!filtering.AllowUnlisted) return true;
            if (HandleExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) || IsWebPagesFile(path)) return false;
            return ProhibitedExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase) &&
                !IntegratedModeConfiguration.IisDeniedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// A static file's name with path info after it ("/x.cs/x"): no segment of a handler's type before (IisUrl.Split), a
        /// file before the rest. IIS's static file handler answers it 404.0 (it looks for the whole path).
        /// </summary>
        internal bool IsStaticFileWithPathInfo(Core.HttpContext context)
        {
            var path = context.Request.Path.Value ?? "";
            if (SplitMapped(context, path).PathInfo.Length > 0) return false;
            var (_, pathInfo) = IisUrl.Split(path, IsHandled, candidate =>
            {
                try { return FileCache.FileExists(MapPath((context.Request.PathBase.Value ?? "") + candidate)); }
                catch (HttpException) { return false; }
                catch (ArgumentException) { return false; }
            });
            return pathInfo.Length > 0;
        }

        public bool IsLegacyRequest(Core.HttpContext context)
        {
            var path = context.Request.Path.Value;
            var pathWithoutSlash = path;
            if (path.EndsWith('/')) pathWithoutSlash = path[..^1];
            if (path == "") path = "/";
            if (path != "/") path = pathWithoutSlash;

			var fullpath = $"{context.Request.PathBase.Value.TrimEnd('/')}/{path}";

			if (HandleExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ) || IsWebPagesFile(path))
                return true;
            // A handled file with path info of any depth (/a.aspx/x/y: the worker request's /a.aspx and /x/y, IisUrl.Split).
            if (SplitMapped(context, path).PathInfo.Length > 0) return true;
            // (IIS's own denied types are its request filtering's, which ran: one a web.config allows is a file of the
            // application's, its static file handler's; the port's own are never)
            if (ProhibitedExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase) &&
                (!IntegratedModeConfiguration.IisDeniedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) || DeniedByFiltering((context.Request.PathBase.Value ?? "") + context.Request.Path.Value, ext)))) return false;

            // A path ASP.NET does not map (a name with a trailing dot or space, an 8.3 short name, a ".." above the root: its
            // UserMapPath's HttpException): none of the application's files, 404 as IIS (it was Kestrel's 500).
            string mappedPath;
            try { mappedPath = MapPath(fullpath); }
            catch (HttpException) { return false; }
            catch (ArgumentException) { return false; }
            if (FileCache.DirectoryExists(mappedPath))
            {
                // A folder's URL ("/", "/sub/", "/sub"): the managed pipeline runs for it as it is, then IIS's static file
                // handler serves it (IisStaticFile: the courtesy redirect, the default document as a child request, the listing
                // or 403.14), as IIS does (observed on IIS 10: the application's modules see "/" before "/default.aspx").
                // Not the host's own bin.
                return Path.GetFullPath(mappedPath).TrimEnd(Path.DirectorySeparatorChar) != AppBinDirectory.PhysicalPath.TrimEnd(Path.DirectorySeparatorChar);
            }

			if (HandleAllRequestsWithWebForms) return true;
			if (FileCache.FileExists(mappedPath))
				return Path.GetDirectoryName(mappedPath) != AppBinDirectory.PhysicalPath; // Do not serve bin_dotnet directory
			// A URL a managed handler of web.config's system.webServer/handlers answers, with no file there (nopCommerce's
			// pricelist.csv: PricelistHandler, a CSV made for the request): IIS runs it, the managed pipeline and the handler
			// (resourceType Unspecified, the default), where ASP.NET Core answered 404. (Observed on IIS 10: the original's
			// /pricelist.csv?pricelist=x is the handler's 200 "No pricelist specified".)
			if (IntegratedModeConfiguration.HandlesWithoutResource(context.Request.Method, (context.Request.PathBase.Value ?? "") + context.Request.Path.Value)) return true;
			// An extensionless URL (its last segment without a '.'): IIS gives it to the managed pipeline whatever is there
			// (applicationHost.config's ExtensionlessUrlHandler-Integrated-4.0, path "*.", verbs GET, HEAD, POST, DEBUG:
			// TransferRequestHandler), so the application's modules see it - of those with preCondition managedHandler too:
			// UrlRewritingNet's redirect of nopCommerce's "/foo" to "/foo/default.aspx" - before IIS's 404.
			return IsExtensionless(path) && ExtensionlessVerbs.Contains(context.Request.Method, StringComparer.OrdinalIgnoreCase);
		}

		static readonly string[] ExtensionlessVerbs = { "GET", "HEAD", "POST", "DEBUG" };

		/// <summary>A URL whose last segment has no '.' (IIS's handler path "*.": "/", "/sub/", "/foo").</summary>
        // (the type's request filtering for the URL: denied, unless a web.config allows it)
        static bool DeniedByFiltering(string path, string extension)
        {
            var filtering = IntegratedModeConfiguration.RequestFiltering(path);
            if (filtering.AlwaysAllowedUrls.Contains(path)) return false;
            return filtering.Extensions.TryGetValue(extension, out var allowed) ? !allowed : !filtering.AllowUnlisted;
        }

		internal static bool IsExtensionless(string path)
		{
			var name = path.Substring(path.LastIndexOf('/') + 1);
			return name.IndexOf('.') < 0;
		}

		/// <summary>
		/// The default document a folder's URL (with its '/': a virtual path of the application) is served by: the first of the
		/// names of defaultDocument (IIS's list, web.config's) a file of the folder has, without regard to case (as on Windows),
		/// by the name as the list has it, as IIS does (/Sub/ is Request.Path /Sub/default.aspx, whatever the file's case); null
		/// when the folder has none.
		/// </summary>
		internal string DefaultDocumentFor(string virtualPath, string physicalPath)
		{
			var files = FileCache.FileNames(physicalPath);
			var folder = virtualPath.TrimEnd('/');
			// (a name with a folder in it: the file there, IIS 10's "list/a.txt" of a folder served as its default document)
			var document = DefaultDocumentsFor(folder.Length == 0 ? "/" : folder).FirstOrDefault(doc => doc.IndexOf('/') >= 0
				? FileCache.FileExists(Path.Combine(physicalPath, doc.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)))
				: files.Contains(doc, StringComparer.OrdinalIgnoreCase));
			return document == null ? null : folder + "/" + document.TrimStart('/');
		}

		public bool IsVirtualPathInApp(String path)
        {
            bool isClientScriptPath;
            return IsVirtualPathInApp(path, out isClientScriptPath);
        }

        public async Task ProcessRequest(Core.HttpContext context)
        {
            AddPendingCall();
            // Counted out whatever ends the request: a request that failed (its client gone while its response was
            // written: Process's exception) stayed counted, and the application's shutdown (Stop: WaitForPendingCallsToFinish)
            // waited for it for ever: no restart, every request answered 503 from then on.
            try
            {
                HttpRuntime.SetClassicPipeline();
                HttpRuntime.PresentsIntegratedPipeline = !UseClassicMode;

                var worker = new AspNetCoreWorkerRequest(this, context);
                await worker.Process();
                // Server.TransferRequest: the request again, its URL, query, method, form and headers the transfer's, its
                // RawUrl the one the client asked for (seen on IIS 10, NavigationProbe's transfer.transfer-request), the
                // whole pipeline again (BeginRequest...). As IIS's child requests, nested ten deep at most.
                for (var depth = 0; worker.ScheduledTransfer is { } transfer && depth < 10; depth++)
                {
                    ApplyTransfer(context, transfer);
                    worker = new AspNetCoreWorkerRequest(this, context) { IsChildRequest = true, IsNativeChild = transfer.Native };
                    await worker.Process();
                }
                // HttpContext.AcceptWebSocketRequest, the request ended with its 101: the WebSocket ASP.NET Core accepts, the
                // application's function run on it (as IIS's integrated pipeline runs it after the request's).
                if (worker.WebSocketUpgrade && worker.ScheduledWebSocket is { } webSocket)
                {
                    await webSocket.ProcessRequestAsync(async () =>
                        new System.Web.WebSockets.CoreWebSocketPipe(await context.WebSockets.AcceptWebSocketAsync(webSocket.SubProtocol)));
                }
            }
            finally
            {
                RemovePendingCall();
            }
        }

        // The ASP.NET Core request made the transfer's (its RawTarget kept: Request.RawUrl stays the client's).
        static void ApplyTransfer(Core.HttpContext context, AspNetCoreWorkerRequest.TransferRequest transfer)
        {
            var request = context.Request;
            request.PathBase = default;
            request.Path = new Core.PathString(transfer.Path);
            request.QueryString = string.IsNullOrEmpty(transfer.Query) ? Core.QueryString.Empty : new Core.QueryString("?" + transfer.Query);
            if (!string.IsNullOrEmpty(transfer.Method)) request.Method = transfer.Method;
            var body = transfer.PreserveForm && transfer.Body != null ? transfer.Body : Array.Empty<byte>();
            request.Body = new MemoryStream(body, writable: false);
            request.ContentLength = body.Length;
            if (!transfer.PreserveForm) request.Headers.Remove("Content-Type");
            if (transfer.Headers != null)
                foreach (string name in transfer.Headers)
                    if (name != null) request.Headers[name] = transfer.Headers[name];
        }

        [SecurityPermission(SecurityAction.Assert, Unrestricted = true)]
        public void Shutdown()
        {
            HostingEnvironment.InitiateShutdown();
        }

        private void AddPendingCall()
        {
            //TODO: investigate this issue - ref var not volitile
#pragma warning disable 0420
            Interlocked.Increment(ref pendingCallsCount);
#pragma warning restore 0420
        }

        private void RemovePendingCall()
        {
            //TODO: investigate this issue - ref var not volitile
#pragma warning disable 0420
            Interlocked.Decrement(ref pendingCallsCount);
#pragma warning restore 0420
        }

        private void WaitForPendingCallsToFinish(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            for (; ; )
            {
                if (pendingCallsCount <= 0 || DateTime.UtcNow >= deadline)
                {
                    break;
                }

                Thread.Sleep(250);
            }
        }

        // hostingEnvironment's shutdownTimeout (its default when the configuration cannot be read).
        static TimeSpan ShutdownTimeout()
        {
            try
            {
                var section = System.Web.Configuration.RuntimeConfig.GetAppLKGConfig().HostingEnvironment;
                if (section != null) return section.ShutdownTimeout;
            }
            catch (Exception)
            {
            }
            return TimeSpan.FromSeconds(System.Web.Configuration.HostingEnvironmentSection.DefaultShutdownTimeout);
        }
    }
}

#endif