#if NETCOREAPP

using Core = Microsoft.AspNetCore.Http;

namespace System.Web.Hosting
{
	/// <summary>
	/// A request's URL path as IIS's modules match it: the path base and the path ("/" when both are empty). Written out in
	/// about 25 places, with "" in some and "/" in others when the path was empty.
	/// </summary>
	internal static class IisRequest
	{
		internal static string PathOf(Core.HttpRequest request) =>
			string.Concat(request.PathBase.Value, request.Path.Value) is { Length: > 0 } path ? path : "/";
	}
}

#endif
