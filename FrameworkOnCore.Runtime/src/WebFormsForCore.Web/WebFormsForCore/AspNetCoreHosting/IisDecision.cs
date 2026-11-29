#if NETCOREAPP

using Core = Microsoft.AspNetCore.Http;

namespace System.Web.Hosting
{
	/// <summary>
	/// Which of IIS's modules the step that answered a request stands for (RequestFilteringModule, RewriteModule,
	/// HttpRedirectionModule, ProtocolSupportModule, StaticFile, ManagedPipeline: ASP.NET's modules and handlers): the last
	/// one set. The tests read it, holding the port's steps to the module IIS's own trace of the same request names
	/// (tests/RuntimeUnitTests/Security/iis-golden/IIS-PIPELINE.md): the same answer for another module's reason is a step
	/// out of IIS's order. URL Rewrite's outbound rules read it too: an answer of the output cache (HttpCache) was rewritten
	/// as it was kept.
	/// </summary>
	internal sealed class IisDecision
	{
		public const string RequestFiltering = "RequestFilteringModule", Rewrite = "RewriteModule", Redirect = "HttpRedirectionModule",
			ProtocolSupport = "ProtocolSupportModule", StaticFile = "StaticFile", Managed = "ManagedPipeline", HttpCache = "HttpCacheModule";

		public string Module;

		internal static void Set(Core.HttpContext context, string module)
		{
			if (context == null) return;
			var decision = context.Features.Get<IisDecision>();
			if (decision == null) context.Features.Set(decision = new IisDecision());
			decision.Module = module;
		}
	}
}

#endif
