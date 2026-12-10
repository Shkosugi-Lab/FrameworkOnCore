// A converted application's WCF services in its ASP.NET Core host, before Web Forms (a site whose every request goes to
// Web Forms has its .svc requests served here first): its .svc files and web.config's activations served by CoreWCF
// (ServicePlan), their faults made CoreWCF's (FaultBridge). A .svc request no service answers is not found (404), as the
// .svc file is no page to send.
//
//   builder.Services.AddWebFormsServiceModel();
//   ...
//   app.UseWebFormsServiceModel();
//   app.UseWebForms(...);

using System;
using System.IO;
using System.Linq;
using System.ServiceModel.Activation;
using System.Text.RegularExpressions;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Microsoft.AspNetCore.Builder
{
    public static class WebFormsServiceModelExtensions
    {
        private static readonly Regex s_svcPath = new Regex(@"\.svc(/|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // The instances the application's factories made their hosts of (ServiceHost(object, ...)), by service type:
        // UseWebFormsServiceModel runs the factories, after the services' provider is built; what AddWebFormsServiceModel
        // registered for those types gives them to CoreWCF (else the type made as CoreWCF makes it).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, object> s_singletons = new System.Collections.Concurrent.ConcurrentDictionary<Type, object>();

        private static void Log(string message) => Console.WriteLine($"WebFormsForCore: WCF: {message}");

        public static IServiceCollection AddWebFormsServiceModel(this IServiceCollection services)
        {
            services.AddServiceModelServices();
            services.AddServiceModelMetadata();
            services.AddServiceModelWebServices(options => { });
            // The site's services an application's factory makes, of InstanceContextMode.Single (WebApplicationBuilder's
            // environment, which it registers as it is): each registered by what gives CoreWCF the instance the factory's host
            // was made of (CoreWCF takes such a service from the provider, else makes it with a parameterless constructor). The
            // factories run later (UseWebFormsServiceModel), once ASP.NET's configuration system is set, as on .NET Framework
            // where they ran in the application: their code reads web.config's settings.
            s_singletons.Clear();
            if (services.FirstOrDefault(d => d.ServiceType == typeof(IWebHostEnvironment))?.ImplementationInstance is IWebHostEnvironment environment &&
                !string.IsNullOrEmpty(environment.ContentRootPath))
            {
                foreach (Type type in ServicePlan.FactorySingletons(environment.ContentRootPath))
                {
                    services.AddSingleton(type, provider => s_singletons.TryGetValue(type, out object made) ? made : Activator.CreateInstance(type));
                }
            }
            return services;
        }

        /// <summary>
        /// netTcpBinding's endpoints (web.config's): CoreWCF's NetTcp listening on the port of IIS's net.tcp binding, 808 (IIS's
        /// default "808:*"), or the configuration's NetTcp:Port. The converter's Program.cs calls it where web.config has them.
        /// </summary>
        public static IWebHostBuilder UseWebFormsNetTcp(this IWebHostBuilder webHost)
        {
            int port = int.TryParse(webHost.GetSetting("NetTcp:Port"), out int configured) && configured > 0 ? configured : 808;
            webHost.UseNetTcp(port);
            webHost.ConfigureServices(services => services.AddSingleton<NetTcpHosting>());
            return webHost;
        }

        /// <summary>That the host listens for net.tcp (UseWebFormsNetTcp): without it netTcpBinding's endpoints are left out.</summary>
        internal sealed class NetTcpHosting
        {
        }

        public static IApplicationBuilder UseWebFormsServiceModel(this IApplicationBuilder app, string siteRoot = null)
        {
            string physicalPath = siteRoot;
            siteRoot ??= app.ApplicationServices.GetService<IWebHostEnvironment>()?.ContentRootPath ?? Environment.CurrentDirectory;
            // The application's factories are its code, run as WCF's activation ran them on .NET Framework: at the services' first
            // request, in it (HttpContext.Current, the request's host), in compatibility mode (the requests are ASP.NET's
            // pipeline's: ServiceHttpHandler makes the services then, ServiceModelHosting.Activate). Otherwise as the application
            // starts (the services are served in front of Web Forms), ASP.NET's application made first (its configuration system,
            // which their reading of web.config's settings needs; Web Forms takes it on: UseWebForms), without a request.
            var configuration = app.ApplicationServices.GetService<Microsoft.Extensions.Configuration.IConfiguration>();
            bool factories = ServicePlan.HasApplicationFactories(siteRoot);
            bool atFirstRequest = factories && ServiceModelSection.Load(siteRoot).AspNetCompatibilityEnabled;
            if (factories && !atFirstRequest)
            {
                WebFormsPipeline.Of(app).PrepareHost(physicalPath);
            }
            ServicePlan plan = ServicePlan.Build(siteRoot, Log, SiteAddresses(app.ServerFeatures, configuration), runFactories: !atFirstRequest);
            ServiceModelHosting.Activate = null;
            foreach (ServicePlan.Service service in plan.Services)
            {
                if (service.Host?.SingletonInstance is { } instance)
                {
                    s_singletons[service.Type] = instance;
                }
            }
            ServiceModelHosting.ActivationErrors = plan.ActivationErrors;
            ServiceModelHosting.Services = null;
            if (plan.NetTcp && app.ApplicationServices.GetService<NetTcpHosting>() == null)
            {
                foreach (ServicePlan.Service service in plan.Services)
                {
                    if (service.Endpoints.RemoveAll(e => e.Binding is CoreWCF.NetTcpBinding) > 0)
                    {
                        Log($"{service.Type.FullName}: its netTcpBinding endpoints are not served (the host does not listen for net.tcp: builder.WebHost.UseWebFormsNetTcp())");
                    }
                }
            }
            // ASP.NET's handlers of .svc (AspNetCompatibilityHandler): the requests of compatibility mode, and the services
            // whose activation fails (their error page is ASP.NET's), are Web Forms' to run.
            if (plan.Addresses.Count > 0 || plan.ActivationErrors.Count > 0)
            {
                WebFormsPipeline.Of(app).AddHandleExtensions(".svc");
            }
            if (plan.Services.Any(s => s.Endpoints.Count > 0))
            {
                // enableWebScript's script proxies (Service.svc/js, /jsdebug), before CoreWCF's endpoint at that address takes them.
                var proxies = plan.Services.SelectMany(s => s.Endpoints).Where(e => e.WebScript).ToList();
                if (proxies.Count > 0)
                {
                    var started = DateTime.UtcNow;
                    started = new DateTime(started.Year, started.Month, started.Day, started.Hour, started.Minute, started.Second, DateTimeKind.Utc);
                    app.Use(async (context, next) =>
                    {
                        if (HttpMethods.IsGet(context.Request.Method) && WebScriptProxy(proxies, context.Request.Path.Value ?? "") is { } found)
                        {
                            string path = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}{found.Endpoint.Address}";
                            context.Response.ContentType = "application/x-javascript";
                            context.Response.Headers["Cache-Control"] = "public";
                            context.Response.Headers["Last-Modified"] = started.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                            context.Response.Headers["Expires"] = started.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                            await context.Response.WriteAsync(WCFServiceClientProxyGenerator.GetClientProxyScript(found.Endpoint.Contract, path, found.Debug));
                            return;
                        }
                        await next();
                    });
                }
                // CoreWCF's services of a plan: in compatibility mode in a branch of their own, which ASP.NET's handler of .svc
                // runs (AspNetCompatibilityHandler) after the application's modules; else in front of Web Forms.
                void ServeOn(IApplicationBuilder services, ServicePlan plan)
                {
                    services.UseServiceModel(builder =>
                    {
                        // (with NetTcp, CoreWCF builds the services' dispatchers as it opens, before the server says its HTTP addresses:
                        // 'Could not find a base address that matches scheme http'; the site's addresses are given: ServiceBuilder's, internal)
                        if (app.ApplicationServices.GetService<NetTcpHosting>() != null && builder.GetType().GetProperty("BaseAddresses")?.GetValue(builder) is System.Collections.Generic.ICollection<Uri> baseAddresses)
                        {
                            foreach (Uri site in plan.SiteAddresses.Where(a => a.Scheme == Uri.UriSchemeHttp || a.Scheme == Uri.UriSchemeHttps))
                            {
                                baseAddresses.Add(site);
                            }
                        }
                        foreach (ServicePlan.Service service in plan.Services.Where(s => s.Endpoints.Count > 0))
                        {
                            builder.AddService(service.Type, options =>
                            {
                                options.DebugBehavior.IncludeExceptionDetailInFaults = service.IncludeExceptionDetailInFaults;
                                options.DebugBehavior.HttpHelpPageEnabled = service.HttpHelpPageEnabled;
                            });
                            if (service.Host != null)
                            {
                                System.ServiceModel.ServiceHost host = service.Host;
                                builder.ConfigureServiceHostBase(service.Type, coreHost => FactoryHost.Apply(host, coreHost));
                            }
                            foreach (ServicePlan.Endpoint endpoint in service.Endpoints)
                            {
                                var address = new Uri(endpoint.Address, UriKind.Relative);
                                if (endpoint.Code != null)
                                {
                                    ServiceEndpoint code = endpoint.Code;
                                    builder.AddServiceEndpoint(service.Type, endpoint.Contract, endpoint.Binding, address, null, serviceEndpoint =>
                                    {
                                        // (the factory's in the place of CoreWCF's own of the same type: webHttpBinding's WebHttpBehavior)
                                        foreach (IEndpointBehavior behavior in code.EndpointBehaviors)
                                        {
                                            // (CoreWCF's WebHttpBehavior, which it made with the application's services: the factory's settings onto it)
                                            if (behavior is WebHttpBehavior web && serviceEndpoint.EndpointBehaviors.OfType<WebHttpBehavior>().FirstOrDefault() is { } made)
                                            {
                                                FactoryHost.CopySettings(web, made);
                                                continue;
                                            }
                                            serviceEndpoint.EndpointBehaviors.Remove(behavior.GetType());
                                            serviceEndpoint.EndpointBehaviors.Add(behavior);
                                        }
                                    });
                                }
                                else if (endpoint.WebScript)
                                {
                                    builder.AddServiceEndpoint(service.Type, endpoint.Contract, endpoint.Binding, address, null,
                                        serviceEndpoint => serviceEndpoint.EndpointBehaviors.Add(new WebScriptEnablingBehavior(app.ApplicationServices)));
                                }
                                else if (endpoint.Web)
                                {
                                    builder.AddServiceWebEndpoint(service.Type, endpoint.Contract, (CoreWCF.WebHttpBinding)endpoint.Binding, address, null, behavior =>
                                    {
                                        if (endpoint.WebHttp != null)
                                        {
                                            ApplyWebHttp(behavior, endpoint.WebHttp);
                                        }
                                    });
                                }
                                else
                                {
                                    builder.AddServiceEndpoint(service.Type, endpoint.Contract, endpoint.Binding, address, null);
                                }
                                Console.WriteLine($"WebFormsForCore: WCF: {endpoint.Address} {service.Type.FullName} ({endpoint.Contract.FullName}, {endpoint.Binding.GetType().Name})");
                            }
                        }
                        builder.ConfigureAllServiceHostBase(host =>
                        {
                            host.Description.Behaviors.Add(new FaultBridge());
                            host.Description.Behaviors.Add(new OperationContextBridge());
                        });
                    });
                    // WCF published each service's metadata as its serviceMetadata behavior allowed; CoreWCF's is the services'.
                    ServiceMetadataBehavior metadata = app.ApplicationServices.GetRequiredService<ServiceMetadataBehavior>();
                    metadata.HttpGetEnabled = plan.HttpGetEnabled;
                    metadata.HttpsGetEnabled = plan.HttpsGetEnabled;
                }
                RequestDelegate Branch(ServicePlan plan)
                {
                    IApplicationBuilder branch = app.New();
                    ServeOn(branch, plan);
                    // (what CoreWCF does not answer in the branch: not found, WCF's EndpointNotFoundException's 404)
                    branch.Run(context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return System.Threading.Tasks.Task.CompletedTask;
                    });
                    return branch.Build();
                }
                if (atFirstRequest)
                {
                    // The first request's (ServiceHttpHandler, in ASP.NET's pipeline): the factories run, the services made on
                    // what they made (CoreWCF opens them as they are added once the application has started).
                    object gate = new object();
                    ServiceModelHosting.Activate = () =>
                    {
                        lock (gate)
                        {
                            if (ServiceModelHosting.Services != null) return ServiceModelHosting.Services;
                            ServicePlan made = ServicePlan.Build(siteRoot, Log, SiteAddresses(app.ServerFeatures, configuration));
                            foreach (ServicePlan.Service service in made.Services)
                            {
                                if (service.Host?.SingletonInstance is { } instance)
                                {
                                    s_singletons[service.Type] = instance;
                                }
                            }
                            foreach (var failed in made.ActivationErrors)
                            {
                                ServiceModelHosting.ActivationErrors[failed.Key] = failed.Value;
                            }
                            return ServiceModelHosting.Services = Branch(made);
                        }
                    };
                }
                else if (plan.AspNetCompatibilityEnabled)
                {
                    ServiceModelHosting.Services = Branch(plan);
                }
                else
                {
                    ServeOn(app, plan);
                }
            }
            // A .svc no service answered (its type not found, its binding not served): not found, rather than the file. In
            // compatibility mode the .svc requests, and those of a service whose activation fails, are ASP.NET's (its
            // pipeline, then the handler of .svc).
            app.Use(async (context, next) =>
            {
                string path = context.Request.Path.Value ?? "";
                Match svc = s_svcFile.Match(path);
                if (svc.Success)
                {
                    if ((plan.AspNetCompatibilityEnabled && plan.Addresses.Count > 0) || plan.ActivationErrors.ContainsKey(svc.Groups["file"].Value))
                    {
                        await next();
                        return;
                    }
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                await next();
            });
            return app;
        }

        private static readonly Regex s_svcFile = new Regex(@"^(?<file>.*?\.svc)(/|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // The site's addresses as WCF's base addresses had them (IIS: each of the site's bindings, "*" the machine's name):
        // the server's, or the configured URLs (urls, ASPNETCORE_URLS) when the server has none yet, its path base after.
        private static System.Collections.Generic.IReadOnlyList<Uri> SiteAddresses(Microsoft.AspNetCore.Http.Features.IFeatureCollection server, Microsoft.Extensions.Configuration.IConfiguration configuration)
        {
            var addresses = new System.Collections.Generic.List<string>();
            if (server?.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>() is { } feature)
            {
                addresses.AddRange(feature.Addresses);
            }
            if (addresses.Count == 0)
            {
                string urls = configuration?["urls"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
                if (string.IsNullOrEmpty(urls) && (configuration?["http_ports"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")) is { Length: > 0 } ports)
                {
                    urls = string.Join(";", ports.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => "http://*:" + p));
                }
                addresses.AddRange((urls ?? "http://localhost:5000").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            var made = new System.Collections.Generic.List<Uri>();
            foreach (string address in addresses)
            {
                string text = Regex.Replace(address, @"^(?<scheme>\w+)://(\*|\+|0\.0\.0\.0|\[::\])(?=[:/]|$)", m => m.Groups["scheme"].Value + "://" + Environment.MachineName.ToLowerInvariant());
                if (Uri.TryCreate(text.TrimEnd('/') + "/", UriKind.Absolute, out Uri uri))
                {
                    made.Add(uri);
                }
            }
            return made;
        }

        // The enableWebScript endpoint whose script proxy a path asks for (its address and /js, or /jsdebug: the debug one).
        private static (ServicePlan.Endpoint Endpoint, bool Debug)? WebScriptProxy(System.Collections.Generic.List<ServicePlan.Endpoint> endpoints, string path)
        {
            foreach (ServicePlan.Endpoint endpoint in endpoints)
            {
                string address = endpoint.Address.TrimEnd('/');
                if (string.Equals(path, address + "/js", StringComparison.OrdinalIgnoreCase))
                {
                    return (endpoint, false);
                }
                if (string.Equals(path, address + "/jsdebug", StringComparison.OrdinalIgnoreCase))
                {
                    return (endpoint, true);
                }
            }
            return null;
        }

        private static void ApplyWebHttp(WebHttpBehavior behavior, System.Xml.Linq.XElement configuration)
        {
            foreach (System.Xml.Linq.XAttribute attribute in configuration.Attributes())
            {
                System.Reflection.PropertyInfo property = typeof(WebHttpBehavior).GetProperty(attribute.Name.LocalName,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
                if (property == null || !property.CanWrite)
                {
                    Console.WriteLine($"WebFormsForCore: WCF: webHttp {attribute.Name.LocalName} is not applied");
                    continue;
                }
                Type type = property.PropertyType;
                property.SetValue(behavior, type.IsEnum ? Enum.Parse(type, attribute.Value, ignoreCase: true) : Convert.ChangeType(attribute.Value, type, System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }
}
