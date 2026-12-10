#if NETCOREAPP

using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Microsoft.AspNetCore.Builder
{
	/// <summary>
	/// The order a request takes, IIS's (each step on the URL as the step before left it), and where each is here:
	///   1. http.sys: the URL canonical (decoded, separators folded, dot segments resolved), its refusals (400, 411):
	///      HttpSysUrl.Canonicalize.
	///   2. aspnet_filter: a cookieless session's segment "/(S(...))/" out of the URL: Canonicalize too
	///      (AspNetCoreWorkerRequest.FilterCookielessValues).
	///   3. The modules that answer every response: URL Rewrite's outbound rules of the headers (after the custom headers),
	///      customHeaders and redirectHeaders (IisHttpProtocol), compression (IisCompression), httpErrors' pages
	///      (IisHttpErrors), the outbound rules of the body (inside the error pages: IIS's are not rewritten; outside the
	///      handlers and the output cache): around everything after them (IisUrlRewrite.Outbound).
	///   4. Request filtering on the URL as sent (double escaping, denied sequences, limits, hidden segments, denied types of
	///      the last segment and of the handler's file before its path info: IisUrl.Split): WebFormsMiddleware.RequestFiltering.
	///   5. URL Rewrite (IisUrlRewrite), then httpRedirect (IisHttpRedirect) on the rewritten URL.
	///   6. Request filtering again, on the rewritten URL (IIS 10: "/to-data" rewritten to "/App_Data/users.xml" is 404.8):
	///      WebFormsMiddleware.Invoke.
	///   7. The handler: System.Web (its FilePath and PathInfo by IisUrl.Split), or the static files (IisStaticFile: a
	///      static file's path info is 404).
	/// The steps 4 and 6 ran as 6 only (a protected URL a rule rewrote was served), and each step found a URL's file its
	/// own way (the last segment's type was checked, a handler's file before path info ran): the attack tests' cases
	/// "rewrite and filtering", "denied handlers" and "combination" hold the order to IIS's answers.
	///
	/// IIS's features in front of System.Web, in IIS's order, from web.config's system.webServer and the original server's
	/// settings (iis-profile.config): the response headers (customHeaders, redirectHeaders: every response's, the ones
	/// answered by what follows too), compression (the answers as they finally are), the error pages (httpErrors: every
	/// answer of 400 or more, the ones of what follows),
	/// URL Rewrite (UrlRewrite:Mode), HTTP redirection (httpRedirect: the rewritten URL's).
	/// After the W3C log (whose line has the URL asked for, as IIS's), before UseWebForms.
	/// HttpErrors:Mode in the configuration: Iis (the default, System.Web.Hosting.IisHttpErrors: IIS's pages, the
	/// application's error answers replaced as IIS replaces them), AspNetCore (ASP.NET Core's status code pages: a text
	/// for an error without a body; the application's answers left), Off (an error without a body stays empty).
	/// HttpErrors:LocalAddresses: the clients taken as this machine for errorMode DetailedLocalOnly ("*", addresses,
	/// networks), for a test whose client is in front of a container; none by default (the loopback and the server's own
	/// address only, as IIS).
	/// Compression:Mode: Iis (the default, System.Web.Hosting.IisCompression: IIS's static and dynamic compression as the
	/// original server has them; without its settings, Windows' default, static only), AspNetCore (ASP.NET Core's response
	/// compression: every answer of its types, brotli first; not over HTTPS unless its options say), Off (none: a proxy in
	/// front compresses).
	/// </summary>
	public static class WebFormsIisExtensions
	{
		// Kestrel's Server header ("Kestrel"), unless the answer has one or the URL's request filtering says removeServerHeader
		// (the URL as the answer starts: a rewritten one's). A configuration IIS cannot read (500.19) still has it, as on IIS.
		static System.Threading.Tasks.Task WriteServerHeader(object state)
		{
			var context = (Microsoft.AspNetCore.Http.HttpContext)state;
			if (context.Response.Headers.ContainsKey("Server")) return System.Threading.Tasks.Task.CompletedTask;
			bool remove;
			try { remove = System.Web.IntegratedModeConfiguration.RequestFiltering(System.Web.Hosting.IisRequest.PathOf(context.Request)).RemoveServerHeader; }
			catch (Exception) { remove = false; }
			if (!remove) context.Response.Headers["Server"] = "Kestrel";
			return System.Threading.Tasks.Task.CompletedTask;
		}

		public static IApplicationBuilder UseWebFormsIis(this IApplicationBuilder app)
		{
			var environment = app.ApplicationServices.GetService<IHostEnvironment>();
			if (environment == null) return app;
			var contentRoot = environment.ContentRootPath;
			// The Server header, which request filtering's removeServerHeader takes off every answer of its URLs (IIS 10: no
			// Server header on the pages, the static files, its own errors). Kestrel writes its own (AddServerHeader) after the
			// response's OnStarting callbacks, when the answer has none, so that no callback can take it off (a value set to ""
			// is sent empty): the port writes Kestrel's for it, but not where removeServerHeader is set.
			var kestrel = app.ApplicationServices.GetService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>>()?.Value;
			var serverHeader = kestrel?.AddServerHeader == true;
			if (serverHeader) kestrel.AddServerHeader = false;
			// The URL as http.sys gives it to IIS (HttpSysUrl: decoded, its separators folded, its dot segments resolved), for
			// every feature after it; what http.sys refuses is answered here.
			app.Use(async (context, next) =>
			{
				if (serverHeader) context.Response.OnStarting(WriteServerHeader, context);
				if (await System.Web.Hosting.HttpSysUrl.Canonicalize(context)) await next(context);
			});
			var configuration = app.ApplicationServices.GetService<IConfiguration>();
			// URL Rewrite's outbound rules (UrlRewrite:Mode Iis, the default): their header rules in front of the custom headers
			// (run after them, as IIS runs them), their body rules inside the error pages (IIS's own are not rewritten).
			var rewriteMode = configuration?["UrlRewrite:Mode"];
			var outbound = string.IsNullOrEmpty(rewriteMode) || string.Equals(rewriteMode, "Iis", StringComparison.OrdinalIgnoreCase)
				? System.Web.Hosting.IisUrlRewrite.Outbound.Load(contentRoot) : null;
			if (outbound != null) app.UseMiddleware<System.Web.Hosting.IisUrlRewrite.Outbound.HeadersMiddleware>(outbound);
			var protocol = new System.Web.Hosting.IisHttpProtocol(contentRoot);
			app.UseMiddleware<System.Web.Hosting.IisHttpProtocol.Middleware>(protocol);
			if (outbound != null) outbound.CustomHeader = protocol.CustomHeader;
			var compression = configuration?["Compression:Mode"];
			if (string.IsNullOrEmpty(compression) || string.Equals(compression, "Iis", StringComparison.OrdinalIgnoreCase))
			{
				var iis = new System.Web.Hosting.IisCompression(contentRoot);
				if (iis.Any)
				{
					app.UseMiddleware<System.Web.Hosting.IisCompression.Middleware>(iis);
					if (outbound != null) outbound.Compression = iis;
				}
			}
			else if (string.Equals(compression, "AspNetCore", StringComparison.OrdinalIgnoreCase))
				app.UseMiddleware<Microsoft.AspNetCore.ResponseCompression.ResponseCompressionMiddleware>(
					new Microsoft.AspNetCore.ResponseCompression.ResponseCompressionProvider(app.ApplicationServices,
						Microsoft.Extensions.Options.Options.Create(new Microsoft.AspNetCore.ResponseCompression.ResponseCompressionOptions())));
			else if (!string.Equals(compression, "Off", StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("Compression:Mode " + compression + ": Iis, AspNetCore or Off");
			var mode = configuration?["HttpErrors:Mode"];
			if (string.IsNullOrEmpty(mode) || string.Equals(mode, "Iis", StringComparison.OrdinalIgnoreCase))
				app.UseMiddleware<System.Web.Hosting.IisHttpErrors.Middleware>(new System.Web.Hosting.IisHttpErrors(contentRoot,
					app.ApplicationServices.GetService<IConfiguration>()?["HttpErrors:LocalAddresses"]));
			else if (string.Equals(mode, "AspNetCore", StringComparison.OrdinalIgnoreCase))
				app.UseStatusCodePages();
			else if (!string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("HttpErrors:Mode " + mode + ": Iis, AspNetCore or Off");
			if (outbound != null) app.UseMiddleware<System.Web.Hosting.IisUrlRewrite.Outbound.BodyMiddleware>(outbound);
			// IIS's request filtering on the URL as sent, before URL Rewrite (RequestFilteringModule's BeginRequest, before the
			// rewrite module's): a protected URL ("/App_Data/x", a denied type, a denied sequence) is refused whatever a rule
			// would rewrite it to; it runs again on the rewritten URL (WebFormsMiddleware).
			var pipeline = WebFormsPipeline.Of(app);
			app.Use(async (context, next) =>
			{
				// TLS as the URL's folder's security/access sslFlags asks for it (IIS 10: 403.4, 403.5, 403.7, 403.16 before its
				// request filtering, and before a static file's cached answer: IisAccess)
				if (pipeline.Middleware is { } middleware && System.Web.Hosting.IisAccess.RefusesTls(context, middleware.PhysicalPath)) return;
				if (pipeline.Middleware?.RequestFiltering(context) == true) { await WebFormsMiddleware.AfterFiltering(context); return; }
				await next(context);
			});
			app.UseWebFormsUrlRewrite();
			var redirect = System.Web.Hosting.IisHttpRedirect.Load(contentRoot);
			if (redirect != null)
			{
				// (a folder's URL is redirected as its default document's, the child request IIS's module sees)
				redirect.DefaultDocument = path => pipeline.Middleware?.DefaultDocument(path);
				app.UseMiddleware<System.Web.Hosting.IisHttpRedirect.Middleware>(redirect);
			}
			return app;
		}
	}
}

#endif
