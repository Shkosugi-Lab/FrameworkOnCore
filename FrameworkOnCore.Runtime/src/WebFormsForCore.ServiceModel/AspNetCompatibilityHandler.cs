// WCF's handler of .svc requests in ASP.NET's pipeline, System.ServiceModel.Activation's ServiceHttpHandlerFactory (IIS's
// svc-Integrated-4.0) and HttpHandler (the root web.config's *.svc): in ASP.NET compatibility mode
// (aspNetCompatibilityEnabled) a service's request goes through the application's pipeline - its modules before and after
// the operation, its authentication and URL authorization, its session - and the handler hands it to CoreWCF, the
// operation run with the request's HttpContext.Current (OperationContextBridge); CoreWCF's answer is the handler's,
// written to ASP.NET's response (the modules' EndRequest see it, the cookies and headers the operation set on
// HttpContext.Current.Response are sent with it). Documented (learn.microsoft.com, "WCF services and ASP.NET"): "WCF services
// running in ASP.NET Compatibility Mode participate fully in the ASP.NET HTTP request lifecycle"; observed on IIS 10
// (experiments/wf4c/wcf-oracle): the handler is ServiceHttpHandlerFactory+ServiceHttpHandler, the session there and
// writable, Request.InputStream refused after WCF read the request (GetBufferlessInputStream).
//
// A service whose activation fails on .NET Framework (its AspNetCompatibilityRequirements against the application's
// mode) is answered so here, by either mode: the request's InvalidOperationException, ASP.NET's error page (500).

using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Web;
using System.Web.Hosting;
using System.Web.SessionState;
using Microsoft.AspNetCore.Http;
using HttpContext = System.Web.HttpContext;
using HttpResponse = System.Web.HttpResponse;
using Microsoft.AspNetCore.Http.Features;

namespace System.ServiceModel.Activation
{
    /// <summary>The application's services as ASP.NET's handlers of .svc find them (UseWebFormsServiceModel sets them).</summary>
    internal static class ServiceModelHosting
    {
        /// <summary>CoreWCF's services, for the requests ASP.NET's pipeline gives them (compatibility mode); null: none.</summary>
        public static RequestDelegate Services;

        /// <summary>
        /// Makes the services at their first request (null: made as the application started): the application's factories
        /// run then, in the request (HttpContext.Current), as WCF's activation ran them on .NET Framework.
        /// </summary>
        public static Func<RequestDelegate> Activate;

        /// <summary>The addresses whose service's activation fails, and why (.NET Framework's message).</summary>
        public static Dictionary<string, string> ActivationErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public class ServiceHttpHandlerFactory : IHttpHandlerFactory
    {
        public IHttpHandler GetHandler(HttpContext context, string requestType, string url, string pathTranslated) => new ServiceHttpHandler();

        public void ReleaseHandler(IHttpHandler handler)
        {
        }

        internal sealed class ServiceHttpHandler : HttpTaskAsyncHandler, IRequiresSessionState
        {
            public override bool IsReusable => true;

            public override Task ProcessRequestAsync(HttpContext context) => HttpHandler.Serve(context);
        }
    }

    public class HttpHandler : HttpTaskAsyncHandler, IRequiresSessionState
    {
        public override bool IsReusable => true;

        public override Task ProcessRequestAsync(HttpContext context) => Serve(context);

        internal static async Task Serve(HttpContext context)
        {
            // (made at the first request: their activation errors known then)
            RequestDelegate services = ServiceModelHosting.Services ?? ServiceModelHosting.Activate?.Invoke();
            if (ServiceModelHosting.ActivationErrors.TryGetValue(context.Request.FilePath, out string error))
            {
                throw new InvalidOperationException(error);
            }
            var worker = ((IServiceProvider)context).GetService(typeof(HttpWorkerRequest)) as IAspNetCoreWorkerRequest;
            if (worker?.Context == null || services == null)
            {
                // (a .svc no service of CoreWCF's answers: WCF's EndpointNotFoundException, 404)
                context.Response.StatusCode = 404;
                return;
            }
            await Run(context, worker.Context, services);
        }

        // CoreWCF's answer into a response of its own (status, headers, body), then into ASP.NET's; the request's body as
        // ASP.NET has it (its bufferless stream, as WCF read it; the buffered one when a module read it already).
        internal static async Task Run(HttpContext context, Microsoft.AspNetCore.Http.HttpContext core, RequestDelegate services)
        {
            IFeatureCollection features = core.Features;
            IHttpResponseFeature response = features.Get<IHttpResponseFeature>();
            IHttpResponseBodyFeature body = features.Get<IHttpResponseBodyFeature>();
            Stream requestBody = core.Request.Body;
            var captured = new CapturedResponse();
            var buffer = new KeptStream();
            var capturedBody = new StreamResponseBodyFeature(buffer);
            features.Set<IHttpResponseFeature>(captured);
            features.Set<IHttpResponseBodyFeature>(capturedBody);
            Stream input;
            try
            {
                // (ASP.NET's bufferless stream reads the worker request's entity, which is the request's body: that one when it
                // asks for it)
                input = new Reentrant(context.Request.GetBufferlessInputStream(), requestBody);
            }
            catch (HttpException)
            {
                input = context.Request.InputStream;
                input.Position = 0;
            }
            core.Request.Body = input;
            System.Web.HttpContext previous = OperationContextBridge.CompatibilityContext.Value;
            OperationContextBridge.CompatibilityContext.Value = context;
            try
            {
                // (outside ASP.NET's synchronization context: what CoreWCF leaves running when it has answered is not the request's
                // pending work, which ASP.NET refuses: 'An asynchronous module or handler completed while an asynchronous operation
                // was still pending')
                await Task.Run(() => services(core));
                await captured.Start();
                await capturedBody.CompleteAsync();
            }
            finally
            {
                OperationContextBridge.CompatibilityContext.Value = previous;
                features.Set(response);
                features.Set(body);
                core.Request.Body = requestBody;
            }

            HttpResponse web = context.Response;
            web.StatusCode = captured.StatusCode;
            if (!string.IsNullOrEmpty(captured.ReasonPhrase)) web.StatusDescription = captured.ReasonPhrase;
            foreach (var header in captured.Headers)
            {
                switch (header.Key.ToLowerInvariant())
                {
                    case "content-type":
                        web.ContentType = header.Value.ToString();
                        break;
                    case "content-length":
                    case "transfer-encoding":
                    case "server":
                    case "date":
                        break;
                    default:
                        foreach (string value in header.Value)
                        {
                            web.AppendHeader(header.Key, value);
                        }
                        break;
                }
            }
            if (buffer.Length > 0)
            {
                web.OutputStream.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
            }
            await captured.Complete();
        }

        // CoreWCF's answer's body, kept when the response's writer is completed (which closes its stream).
        private sealed class KeptStream : MemoryStream
        {
            protected override void Dispose(bool disposing)
            {
            }
        }

        // The request's body as ASP.NET's bufferless stream gives it (what it preloaded, then the rest); that stream's own read
        // of the request's body, through the worker request, is the body itself.
        private sealed class Reentrant : Stream
        {
            private readonly Stream _outer;
            private readonly Stream _inner;
            private int _depth;

            public Reentrant(Stream outer, Stream inner)
            {
                _outer = outer;
                _inner = inner;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_depth > 0) return _inner.Read(buffer, offset, count);
                _depth++;
                try { return _outer.Read(buffer, offset, count); }
                finally { _depth--; }
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // The response CoreWCF writes into: its status and headers kept, its OnStarting and OnCompleted callbacks run when
        // ASP.NET's response is (DefaultHttpContext's HttpResponseFeature never runs them).
        private sealed class CapturedResponse : HttpResponseFeature
        {
            private readonly List<(Func<object, Task> Callback, object State)> _starting = new List<(Func<object, Task>, object)>();
            private readonly List<(Func<object, Task> Callback, object State)> _completed = new List<(Func<object, Task>, object)>();
            private bool _started;

            public override bool HasStarted => _started;

            public override void OnStarting(Func<object, Task> callback, object state) => _starting.Insert(0, (callback, state));

            public override void OnCompleted(Func<object, Task> callback, object state) => _completed.Insert(0, (callback, state));

            public async Task Start()
            {
                if (_started) return;
                _started = true;
                foreach (var (callback, state) in _starting) await callback(state);
            }

            public async Task Complete()
            {
                foreach (var (callback, state) in _completed) await callback(state);
            }
        }
    }
}
