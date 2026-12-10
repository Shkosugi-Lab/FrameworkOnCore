// The services of a site, as IIS's WCF activation found them on .NET Framework: a .svc file (<%@ ServiceHost Service="..."
// %>, its address the file's) or an activation in web.config (serviceActivations), each service's endpoints from web.config
// (its service element's), or else WCF 4's default endpoints (one per contract the service implements, of the protocol
// mapping's binding, at the service's address). What CoreWCF cannot serve is said (Log) and left out.

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;

namespace System.ServiceModel.Activation
{
    internal sealed class ServicePlan
    {
        internal sealed class Endpoint
        {
            public Type Contract;
            public Binding Binding;
            public string Address;
            /// <summary>webHttpBinding's: its webHttp behavior's settings (null: the default ones).</summary>
            public XElement WebHttp;
            public bool Web;
            /// <summary>enableWebScript (ASP.NET AJAX's script services): WebScriptEnablingBehavior, its script proxy at /js.</summary>
            public bool WebScript;
            /// <summary>An endpoint a factory's host added in code: its endpoint behaviors (WebHttpBehavior...), given to CoreWCF's.</summary>
            public ServiceEndpoint Code;
        }

        internal sealed class Service
        {
            public Type Type;
            public bool IncludeExceptionDetailInFaults;
            public bool HttpHelpPageEnabled = true;
            public readonly List<Endpoint> Endpoints = new List<Endpoint>();
            public readonly List<string> Addresses = new List<string>();
            /// <summary>The host the application's factory made (null: none, or one of WCF's own): its description is CoreWCF's host's.</summary>
            public ServiceHost Host;
            /// <summary>The bindings made for its endpoints, by address, kind and configuration (shared by the endpoints of each).</summary>
            public readonly Dictionary<(string, string, string), Binding> Bindings = new Dictionary<(string, string, string), Binding>();
        }

        public readonly List<Service> Services = new List<Service>();
        public bool HttpGetEnabled;
        public bool HttpsGetEnabled;
        /// <summary>The services' addresses ("/Calculator.svc"): what CoreWCF serves; another .svc is not found (404).</summary>
        public readonly List<string> Addresses = new List<string>();
        /// <summary>The addresses whose service's activation fails on .NET Framework, and its message (ASP.NET's error page, 500).</summary>
        public readonly Dictionary<string, string> ActivationErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Whether a service has a netTcpBinding endpoint (CoreWCF's NetTcp: the host's UseWebFormsNetTcp).</summary>
        public bool NetTcp;
        /// <summary>The site's addresses (http://host:port/): CoreWCF's HTTP base addresses when it listens for net.tcp too.</summary>
        public IReadOnlyList<Uri> SiteAddresses => _siteAddresses;
        /// <summary>aspNetCompatibilityEnabled: the services' requests go through ASP.NET's pipeline (AspNetCompatibilityHandler).</summary>
        public bool AspNetCompatibilityEnabled => _config.AspNetCompatibilityEnabled;

        private readonly ServiceModelSection _config;
        private bool _runFactories = true;
        private readonly Action<string> _log;
        private readonly IReadOnlyList<Uri> _siteAddresses;

        private ServicePlan(ServiceModelSection config, Action<string> log, IReadOnlyList<Uri> siteAddresses)
        {
            _config = config;
            _log = log;
            _siteAddresses = siteAddresses ?? Array.Empty<Uri>();
        }

        private static readonly Regex s_directive = new Regex(@"<%@\s*ServiceHost\b(?<attributes>[^%]*)%>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex s_attribute = new Regex(@"(?<name>\w+)\s*=\s*(""(?<value>[^""]*)""|'(?<value>[^']*)')", RegexOptions.Compiled);

        /// <param name="siteAddresses">The site's addresses (http://machine:port/): a factory's base addresses are the service's at each.</param>
        /// <param name="runFactories">
        /// False: the application's factories are not run (their services as web.config configures them): the plan of the
        /// addresses before the services' first request, when the factories run (compatibility mode, UseWebFormsServiceModel).
        /// </param>
        public static ServicePlan Build(string siteRoot, Action<string> log, IReadOnlyList<Uri> siteAddresses = null, bool runFactories = true)
        {
            var config = ServiceModelSection.Load(siteRoot);
            var plan = new ServicePlan(config, log, siteAddresses) { _runFactories = runFactories };
            foreach (var activation in Activations(siteRoot, config, log))
            {
                plan.Add(activation.Address, activation.Service, activation.Factory, activation.Source);
            }
            if (config.AspNetCompatibilityEnabled && plan.Services.Count > 0)
            {
                log("aspNetCompatibilityEnabled: the services' requests go through ASP.NET's pipeline (its modules, its session, HttpContext.Current in the operations)");
            }
            return plan;
        }

        /// <summary>A factory of the application's (not one of WCF's own): its code runs as the services are found (Build).</summary>
        internal static bool IsApplicationFactory(string factory)
        {
            string name = string.IsNullOrEmpty(factory) ? null : factory.Split(',')[0].Trim();
            return name != null && name is not ("System.ServiceModel.Activation.WebServiceHostFactory" or "System.ServiceModel.Activation.WebScriptServiceHostFactory" or "System.ServiceModel.Activation.ServiceHostFactory");
        }

        /// <summary>Whether a service of the site is made by a factory of the application's (Build runs them).</summary>
        internal static bool HasApplicationFactories(string siteRoot) =>
            Activations(siteRoot, ServiceModelSection.Load(siteRoot), _ => { }).Any(a => IsApplicationFactory(a.Factory));

        /// <summary>
        /// The services an application's factory makes, of InstanceContextMode.Single (ServiceBehavior): the factory's host may be
        /// of one instance of them (ServiceHost(object, ...)), which CoreWCF takes from the services' provider. Found without
        /// running the factories, which run later (Build), once ASP.NET's configuration system is set.
        /// </summary>
        internal static List<Type> FactorySingletons(string siteRoot)
        {
            var found = new List<Type>();
            foreach (var activation in Activations(siteRoot, ServiceModelSection.Load(siteRoot), _ => { }))
            {
                if (!IsApplicationFactory(activation.Factory) || string.IsNullOrEmpty(activation.Service)) continue;
                Type type = FindType(activation.Service);
                if (type != null && !found.Contains(type) && IsSingle(type)) found.Add(type);
            }
            return found;
        }

        // ServiceBehavior(InstanceContextMode = Single), CoreWCF's or WCF's attribute (Single is 2 in both).
        private static bool IsSingle(Type type) =>
            type.GetCustomAttributesData().Any(a => a.AttributeType.Name == "ServiceBehaviorAttribute" &&
                a.NamedArguments.Any(n => n.MemberName == "InstanceContextMode" && Convert.ToInt32(n.TypedValue.Value, CultureInfo.InvariantCulture) == 2));

        // The site's activations: its .svc files (their ServiceHost directive) and web.config's serviceActivations.
        private static List<(string Address, string Service, string Factory, string Source)> Activations(string siteRoot, ServiceModelSection config, Action<string> log)
        {
            var activations = new List<(string Address, string Service, string Factory, string Source)>();
            if (Directory.Exists(siteRoot))
            {
                foreach (string file in Directory.EnumerateFiles(siteRoot, "*.svc", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true }))
                {
                    string relative = Path.GetRelativePath(siteRoot, file).Replace('\\', '/');
                    if (Regex.IsMatch(relative, @"^(bin|obj|App_Data)/", RegexOptions.IgnoreCase))
                    {
                        continue;
                    }
                    Match directive = s_directive.Match(File.ReadAllText(file));
                    if (!directive.Success)
                    {
                        log($"{relative}: no ServiceHost directive, not served");
                        continue;
                    }
                    var attributes = s_attribute.Matches(directive.Groups["attributes"].Value)
                        .ToDictionary(m => m.Groups["name"].Value, m => m.Groups["value"].Value, StringComparer.OrdinalIgnoreCase);
                    attributes.TryGetValue("Service", out string service);
                    attributes.TryGetValue("Factory", out string factory);
                    activations.Add(("/" + relative, service, factory, relative));
                }
            }
            foreach (var (relativeAddress, service, factory) in config.Activations())
            {
                string address = "/" + (relativeAddress ?? "").TrimStart('~').TrimStart('/');
                activations.Add((address, service, factory, $"web.config serviceActivations {relativeAddress}"));
            }
            return activations;
        }

        private void Add(string address, string serviceName, string factory, string source)
        {
            if (string.IsNullOrEmpty(serviceName))
            {
                _log($"{source}: no Service, not served");
                return;
            }
            bool webFactory = false, webScriptFactory = false;
            ServiceHost host = null;
            string factoryName = string.IsNullOrEmpty(factory) ? null : factory.Split(',')[0].Trim();
            if (factoryName == "System.ServiceModel.Activation.WebServiceHostFactory")
            {
                webFactory = true;
            }
            else if (factoryName == "System.ServiceModel.Activation.WebScriptServiceHostFactory")
            {
                webScriptFactory = true;
            }
            else if (factoryName == "System.ServiceModel.Activation.ServiceHostFactory")
            {
            }
            else if (factoryName != null && _runFactories)
            {
                host = RunFactory(factory, factoryName, serviceName, address, source, out bool failed);
                if (failed)
                {
                    return;
                }
                webFactory = host is CoreWCF.Web.WebServiceHost;
                webScriptFactory = host is WebScriptServiceHost;
            }
            Type type = host?.Description.ServiceType ?? FindType(serviceName);
            if (type == null)
            {
                _log($"{source}: the service type {serviceName} is not found, not served");
                return;
            }
            if (CompatibilityError(type, host) is { } compatibility)
            {
                Fail(address, source, compatibility);
                return;
            }

            XElement serviceElement = _config.Service(serviceName) ?? _config.Service(type.FullName);
            var endpoints = serviceElement?.Elements("endpoint").ToList() ?? new List<XElement>();
            var codeEndpoints = host?.CodeEndpoints ?? new List<ServiceHost.CodeEndpoint>();
            // A WebServiceHost's default endpoint is of the service's one contract (observed on IIS 10: a service of two
            // contracts without endpoints in web.config is not activated, 500).
            if (webFactory && endpoints.Count == 0 && codeEndpoints.Count == 0 && Contracts(type).Count() > 1)
            {
                Fail(address, source, $"Service '{type.Name}' implements multiple ServiceContract types, and no endpoints are defined in the configuration file. WebServiceHost can set up default endpoints, but only if the service implements only a single ServiceContract. Either change the service to only implement a single ServiceContract, or else define endpoints for the service explicitly in the configuration file.");
                return;
            }

            // In compatibility mode an endpoint other than HTTP's is WCF's activation error (learn.microsoft.com, "WCF services
            // and ASP.NET": "not permitted to expose non-HTTP endpoints. Such a configuration generates an activation exception
            // when the service receives its first message").
            if (_config.AspNetCompatibilityEnabled && endpoints.FirstOrDefault(e => (string)e.Attribute("binding") is "netTcpBinding" or "netNamedPipeBinding" or "netMsmqBinding" or "msmqIntegrationBinding" or "netPeerTcpBinding") is { } other)
            {
                Fail(address, source, $"Protocols other than HTTP/HTTPS are not supported under ASP.NET compatibility mode. Remove the endpoint '{(string)other.Attribute("address") ?? ""}' ({(string)other.Attribute("binding")}) or disable ASP.NET compatibility mode.");
                return;
            }

            Service service = Services.FirstOrDefault(s => s.Type == type);
            if (service == null)
            {
                service = new Service { Type = type, Host = host };
                ApplyServiceBehavior(service, _config.ServiceBehavior((string)serviceElement?.Attribute("behaviorConfiguration")), source);
                if (host != null)
                {
                    ApplyHostBehaviors(service, host);
                }
                Services.Add(service);
            }
            service.Addresses.Add(address);
            Addresses.Add(address);

            // The endpoints a factory's host added in code (with web.config's: WCF's description has both).
            foreach (ServiceHost.CodeEndpoint code in codeEndpoints)
            {
                var endpoint = new Endpoint { Contract = code.Contract, Binding = code.Binding, Address = EndpointAddress(address, code.Address), Code = code.Endpoint };
                try
                {
                    code.Binding.CreateBindingElements();
                    service.Endpoints.Add(endpoint);
                }
                catch (Exception e) when (e is PlatformNotSupportedException || e is NotSupportedException)
                {
                    _log($"{source}: the binding {code.Binding.GetType().Name} its factory's host added is not served by CoreWCF ({e.Message}), its endpoint not served");
                }
            }
            if (endpoints.Count == 0 && codeEndpoints.Count == 0)
            {
                // WCF 4's default endpoints: each contract the service implements, of the protocol mapping's binding (a
                // WebServiceHost's: webHttpBinding with webHttp).
                var (bindingKind, bindingConfiguration) = webFactory || webScriptFactory ? ("webHttpBinding", null) : _config.ProtocolMapping("http");
                foreach (Type contract in Contracts(type))
                {
                    AddEndpoint(service, contract, bindingKind, bindingConfiguration, address, null, source, webScriptFactory);
                }
                if (!Contracts(type).Any())
                {
                    _log($"{source}: {type.FullName} implements no service contract, not served");
                }
                return;
            }
            foreach (XElement endpoint in endpoints)
            {
                string contractName = (string)endpoint.Attribute("contract");
                string bindingKind = (string)endpoint.Attribute("binding");
                if (contractName == "IMetadataExchange" || bindingKind is "mexHttpBinding" or "mexHttpsBinding")
                {
                    _log($"{source}: its metadata exchange endpoint (mex) is not served; its WSDL is (?wsdl, when serviceMetadata allows it)");
                    continue;
                }
                Type contract = FindContract(type, contractName);
                if (contract == null)
                {
                    _log($"{source}: the contract {contractName} is not one {type.FullName} implements, its endpoint not served");
                    continue;
                }
                AddEndpoint(service, contract, bindingKind, (string)endpoint.Attribute("bindingConfiguration"),
                    EndpointAddress(address, (string)endpoint.Attribute("address")), _config.EndpointBehavior((string)endpoint.Attribute("behaviorConfiguration")), source);
            }
        }

        // A service that is not activated on .NET Framework: its requests answered with the activation's error (ASP.NET's
        // error page, 500), as IIS answered them.
        private void Fail(string address, string source, string message)
        {
            ActivationErrors[address] = message;
            _log($"{source}: not activated, as on .NET Framework: {message}");
        }

        // The application's own factory (a .svc file's Factory, a serviceActivations' factory), run as WCF's activation ran
        // it: CreateServiceHost(the directive's Service, the service's base addresses), its host opened. Its type not found
        // or not a factory: the activation's error, as on .NET Framework. The factory failing here, as the application
        // starts (on .NET Framework it ran at the service's first request, in compatibility mode with that request's
        // HttpContext.Current): said, and the service served as web.config configures it.
        private ServiceHost RunFactory(string factory, string factoryName, string serviceName, string address, string source, out bool failed)
        {
            failed = false;
            Type factoryType = FindType(factory);
            if (factoryType == null || !typeof(ServiceHostFactoryBase).IsAssignableFrom(factoryType))
            {
                failed = true;
                Fail(address, source, factoryType == null
                    ? $"The CLR Type '{factoryName}' could not be loaded during service compilation. Verify that this type is available and that it is properly installed."
                    : $"The factory type '{factoryName}' must derive from System.ServiceModel.Activation.ServiceHostFactoryBase.");
                return null;
            }
            var baseAddresses = _siteAddresses.Select(site => new Uri(site, address.TrimStart('/'))).ToArray();
            ServicePlanContext.Current = new ServicePlanContext { ApplyConfiguration = h => ApplyHostConfiguration(h, serviceName) };
            try
            {
                var made = ((ServiceHostFactoryBase)Activator.CreateInstance(factoryType)).CreateServiceHost(serviceName, baseAddresses);
                if (made is not ServiceHost host)
                {
                    _log($"{source}: its factory {factoryName} made a {made?.GetType().FullName ?? "null"}, not a ServiceHost: the service is served as web.config configures it");
                    return null;
                }
                host.Open();
                _log($"{source}: its factory {factoryName} run ({host.GetType().FullName}, {host.Description.Behaviors.Count} service behaviors, {host.CodeEndpoints.Count} endpoints added in code)");
                return host;
            }
            catch (Exception e)
            {
                e = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
                _log($"{source}: its factory {factoryName} failed as the application started ({e.GetType().Name}: {e.Message}; on .NET Framework it ran at the service's first request, with the request's HttpContext.Current): the service is served as web.config configures it");
                return null;
            }
            finally
            {
                ServicePlanContext.Current = null;
            }
        }

        // web.config's behaviors of the service, onto a factory's host's description (its ApplyConfiguration): serviceDebug's
        // settings, serviceMetadata.
        private void ApplyHostConfiguration(ServiceHost host, string serviceName)
        {
            XElement element = _config.Service(serviceName) ?? (host.Description.ServiceType != null ? _config.Service(host.Description.ServiceType.FullName) : null);
            XElement behavior = _config.ServiceBehavior((string)element?.Attribute("behaviorConfiguration"));
            if (behavior == null) return;
            foreach (XElement setting in behavior.Elements())
            {
                switch (setting.Name.LocalName)
                {
                    case "serviceDebug":
                        ServiceDebugBehavior debug = host.Description.Behaviors.Find<ServiceDebugBehavior>();
                        if (debug == null) host.Description.Behaviors.Add(debug = new ServiceDebugBehavior());
                        debug.IncludeExceptionDetailInFaults = True(setting, "includeExceptionDetailInFaults");
                        if (setting.Attribute("httpHelpPageEnabled") != null) debug.HttpHelpPageEnabled = True(setting, "httpHelpPageEnabled");
                        break;
                    case "serviceMetadata":
                        if (host.Description.Behaviors.Find<ServiceMetadataBehavior>() == null)
                        {
                            host.Description.Behaviors.Add(new ServiceMetadataBehavior { HttpGetEnabled = True(setting, "httpGetEnabled"), HttpsGetEnabled = True(setting, "httpsGetEnabled") });
                        }
                        break;
                }
            }
        }

        // What the factory's host's description says of the debug and metadata behaviors (web.config's, as its code changed
        // them): the service's settings. Its other behaviors are given to CoreWCF's host (WebFormsServiceModelExtensions).
        private void ApplyHostBehaviors(Service service, ServiceHost host)
        {
            if (host.Description.Behaviors.Find<ServiceDebugBehavior>() is { } debug)
            {
                service.IncludeExceptionDetailInFaults = debug.IncludeExceptionDetailInFaults;
                service.HttpHelpPageEnabled = debug.HttpHelpPageEnabled;
            }
            if (host.Description.Behaviors.Find<ServiceMetadataBehavior>() is { } metadata)
            {
                HttpGetEnabled |= metadata.HttpGetEnabled;
                HttpsGetEnabled |= metadata.HttpsGetEnabled;
            }
        }

        // AspNetCompatibilityRequirements against the application's mode, as WCF validates it as the service is activated
        // (referencesource: HostedAspNetEnvironment.ValidateCompatibilityRequirements; observed on IIS 10): NotAllowed in
        // compatibility mode, Required without it. The attribute's default, and a service's without it, is Allowed for an
        // application targeting .NET Framework 4.5 or later (httpRuntime targetFramework), NotAllowed for one targeting 4.0
        // (AspNetCompatibilityRequirementsAttribute: "The default has been changed in 4.5 to Allowed").
        private string CompatibilityError(Type type, ServiceHost host)
        {
            AspNetCompatibilityRequirementsMode mode = _config.TargetsAtLeast45 ? AspNetCompatibilityRequirementsMode.Allowed : AspNetCompatibilityRequirementsMode.NotAllowed;
            CustomAttributeData attribute = type.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType == typeof(AspNetCompatibilityRequirementsAttribute));
            if (attribute?.NamedArguments.FirstOrDefault(a => a.MemberName == nameof(AspNetCompatibilityRequirementsAttribute.RequirementsMode)) is { MemberInfo: not null } named)
            {
                mode = (AspNetCompatibilityRequirementsMode)(int)named.TypedValue.Value;
            }
            if (host?.Description.Behaviors.Find<AspNetCompatibilityRequirementsAttribute>() is { } added && added.Explicit)
            {
                mode = added.RequirementsMode;
            }
            if (_config.AspNetCompatibilityEnabled && mode == AspNetCompatibilityRequirementsMode.NotAllowed)
            {
                return "The service cannot be activated because it does not support ASP.NET compatibility. ASP.NET compatibility is enabled for this application. Turn off ASP.NET compatibility mode in the web.config or add the AspNetCompatibilityRequirements attribute to the service type with RequirementsMode setting as 'Allowed' or 'Required'.";
            }
            if (!_config.AspNetCompatibilityEnabled && mode == AspNetCompatibilityRequirementsMode.Required)
            {
                return "The service cannot be activated because it requires ASP.NET compatibility. ASP.NET compatibility is not enabled for this application. Either enable ASP.NET compatibility in web.config or set the AspNetCompatibilityRequirementsAttribute.AspNetCompatibilityRequirementsMode property to a value other than Required.";
            }
            return null;
        }

        private void AddEndpoint(Service service, Type contract, string bindingKind, string bindingConfiguration, string address, XElement behavior, string source, bool webScript = false)
        {
            XElement configuration = _config.Binding(bindingKind, bindingConfiguration);
            if (!string.IsNullOrEmpty(bindingConfiguration) && configuration == null)
            {
                _log($"{source}: the binding configuration {bindingConfiguration} ({bindingKind}) is not in web.config, the binding's defaults used");
            }
            // The endpoints at one address of one binding's configuration (each contract's default endpoint, two contracts'
            // endpoints in web.config) share its binding: CoreWCF listens at an address with one binding (another instance
            // of the same was "A binding instance has already been associated to listen URI": the application did not start).
            var key = (address.ToLowerInvariant(), bindingKind, bindingConfiguration ?? "");
            if (!service.Bindings.TryGetValue(key, out Binding binding))
            {
                binding = CreateBinding(bindingKind, configuration, source);
                if (binding == null)
                {
                    return;
                }
                service.Bindings[key] = binding;
            }
            var endpoint = new Endpoint { Contract = contract, Binding = binding, Address = address, Web = binding is CoreWCF.WebHttpBinding, WebScript = webScript && binding is CoreWCF.WebHttpBinding };
            if (behavior != null)
            {
                foreach (XElement element in behavior.Elements())
                {
                    switch (element.Name.LocalName)
                    {
                        case "webHttp":
                            endpoint.WebHttp = element;
                            break;
                        case "enableWebScript":
                            if (binding is not CoreWCF.WebHttpBinding)
                            {
                                _log($"{source}: enableWebScript on {bindingKind} (it is webHttpBinding's), its endpoint {address} left out");
                                return;
                            }
                            endpoint.WebScript = true;
                            break;
                        default:
                            _log($"{source}: the endpoint behavior {element.Name.LocalName} is not applied");
                            break;
                    }
                }
            }
            service.Endpoints.Add(endpoint);
        }

        private void ApplyServiceBehavior(Service service, XElement behavior, string source)
        {
            if (behavior == null)
            {
                return;
            }
            foreach (XElement element in behavior.Elements())
            {
                switch (element.Name.LocalName)
                {
                    case "serviceMetadata":
                        HttpGetEnabled |= True(element, "httpGetEnabled");
                        HttpsGetEnabled |= True(element, "httpsGetEnabled");
                        break;
                    case "serviceDebug":
                        service.IncludeExceptionDetailInFaults = True(element, "includeExceptionDetailInFaults");
                        if (element.Attribute("httpHelpPageEnabled") != null)
                        {
                            service.HttpHelpPageEnabled = True(element, "httpHelpPageEnabled");
                        }
                        break;
                    default:
                        _log($"{source}: the service behavior {element.Name.LocalName} is not applied");
                        break;
                }
            }
        }

        private static bool True(XElement element, string attribute) =>
            string.Equals((string)element.Attribute(attribute), "true", StringComparison.OrdinalIgnoreCase);

        // An endpoint's address, relative to its service's (the .svc file's): "" the service's, "rest" below it, an absolute
        // URI's path as it is.
        private static string EndpointAddress(string serviceAddress, string address)
        {
            if (string.IsNullOrEmpty(address))
            {
                return serviceAddress;
            }
            if (Uri.TryCreate(address, UriKind.Absolute, out Uri absolute) && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps || absolute.Scheme == Uri.UriSchemeNetTcp))
            {
                return absolute.AbsolutePath;
            }
            return serviceAddress.TrimEnd('/') + "/" + address.TrimStart('/');
        }

        private Binding CreateBinding(string kind, XElement configuration, string source)
        {
            string mode = (string)configuration?.Element("security")?.Attribute("mode");
            Binding binding;
            switch (kind)
            {
                case "basicHttpBinding":
                    binding = new CoreWCF.BasicHttpBinding(Parse(mode, CoreWCF.Channels.BasicHttpSecurityMode.None));
                    break;
                case "basicHttpsBinding":
                    binding = new CoreWCF.BasicHttpBinding(Parse(mode, CoreWCF.Channels.BasicHttpSecurityMode.Transport));
                    break;
                case "wsHttpBinding":
                    binding = new CoreWCF.WSHttpBinding(Parse(mode, CoreWCF.SecurityMode.Message));
                    break;
                case "webHttpBinding":
                    binding = new CoreWCF.WebHttpBinding(Parse(mode, CoreWCF.WebHttpSecurityMode.None));
                    break;
                case "netTcpBinding":
                    // CoreWCF's NetTcp, on the host's port of its own (UseWebFormsNetTcp: IIS's net.tcp binding, 808 unless
                    // configured); its default security is Transport, Windows' (Negotiate). (Not in compatibility mode: Add.)
                    binding = new CoreWCF.NetTcpBinding(Parse(mode, CoreWCF.SecurityMode.Transport));
                    NetTcp = true;
                    break;
                default:
                    _log($"{source}: the binding {kind} is not served by CoreWCF in the site (basicHttpBinding, basicHttpsBinding, wsHttpBinding, webHttpBinding, netTcpBinding are)");
                    return null;
            }
            if (configuration != null)
            {
                Apply(binding, configuration, $"{source}: {kind}", "name");
                if (configuration.Element("readerQuotas") is { } quotas && binding.GetType().GetProperty("ReaderQuotas")?.GetValue(binding) is { } readerQuotas)
                {
                    Apply(readerQuotas, quotas, $"{source}: {kind} readerQuotas");
                }
            }
            // What CoreWCF cannot build (wsHttpBinding's message security, its default) leaves this endpoint out: the
            // service's other endpoints are served (UseServiceModel would stop the application on it).
            try
            {
                binding.CreateBindingElements();
            }
            catch (Exception e) when (e is PlatformNotSupportedException || e is NotSupportedException)
            {
                _log($"{source}: the binding {kind}{(mode != null ? $" (security mode {mode})" : kind == "wsHttpBinding" ? " (security mode Message, its default)" : "")} is not served by CoreWCF ({e.Message}), its endpoint not served");
                return null;
            }
            return binding;
        }

        private static T Parse<T>(string value, T otherwise) where T : struct, Enum =>
            !string.IsNullOrEmpty(value) && Enum.TryParse(value, ignoreCase: true, out T parsed) ? parsed : otherwise;

        /// <summary>Configuration attributes onto the properties of the same names (binding, readerQuotas, webHttp behavior).</summary>
        internal void Apply(object target, XElement element, string what, params string[] skipped)
        {
            foreach (XAttribute attribute in element.Attributes())
            {
                string name = attribute.Name.LocalName;
                if (skipped.Contains(name) || attribute.IsNamespaceDeclaration)
                {
                    continue;
                }
                PropertyInfo property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                if (property == null || !property.CanWrite)
                {
                    _log($"{what}: {name} is not applied");
                    continue;
                }
                try
                {
                    property.SetValue(target, ConvertValue(attribute.Value, property.PropertyType));
                }
                catch (Exception e)
                {
                    _log($"{what}: {name}=\"{attribute.Value}\" is not applied ({e.GetBaseException().Message})");
                }
            }
        }

        private static object ConvertValue(string value, Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsEnum)
            {
                return Enum.Parse(type, value, ignoreCase: true);
            }
            if (type == typeof(TimeSpan))
            {
                return TimeSpan.Parse(value, CultureInfo.InvariantCulture);
            }
            if (type == typeof(Encoding))
            {
                return Encoding.GetEncoding(value);
            }
            if (type == typeof(Uri))
            {
                return new Uri(value, UriKind.RelativeOrAbsolute);
            }
            return System.Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------------------------------
        // Types

        private static bool IsContract(Type type) =>
            type.GetCustomAttributesData().Any(a => a.AttributeType.Name == "ServiceContractAttribute");

        private static string ConfigurationName(Type contract) =>
            contract.GetCustomAttributesData().Where(a => a.AttributeType.Name == "ServiceContractAttribute")
                .SelectMany(a => a.NamedArguments).Where(a => a.MemberName == "ConfigurationName").Select(a => a.TypedValue.Value as string)
                .FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? contract.FullName;

        /// <summary>The contracts a service implements (its interfaces with ServiceContract, and itself when it has it).</summary>
        internal static IEnumerable<Type> Contracts(Type service) =>
            service.GetInterfaces().Where(IsContract).Concat(IsContract(service) ? new[] { service } : Array.Empty<Type>());

        private static Type FindContract(Type service, string name) =>
            Contracts(service).FirstOrDefault(c => ConfigurationName(c) == name || c.FullName == name || c.Name == name);

        /// <summary>A type by its name ("Namespace.Type" or "Namespace.Type, Assembly"): in the loaded assemblies, else the application's (bin).</summary>
        internal static Type FindType(string name)
        {
            Type type = Type.GetType(name, throwOnError: false);
            if (type != null)
            {
                return type;
            }
            string typeName = name.Split(',')[0].Trim();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = assembly.GetType(typeName, throwOnError: false);
                if (type != null)
                {
                    return type;
                }
            }
            // bin (where this assembly is): AppContext.BaseDirectory is the site's root under FrameworkOnCore, as on .NET Framework.
            var bin = Path.GetDirectoryName(typeof(ServicePlan).Assembly.Location);
            foreach (string dll in Directory.EnumerateFiles(string.IsNullOrEmpty(bin) ? AppContext.BaseDirectory : bin, "*.dll"))
            {
                try
                {
                    type = Assembly.Load(AssemblyName.GetAssemblyName(dll)).GetType(typeName, throwOnError: false);
                    if (type != null)
                    {
                        return type;
                    }
                }
                catch (Exception e) when (e is BadImageFormatException or FileLoadException or FileNotFoundException)
                {
                }
            }
            return null;
        }
    }
}
