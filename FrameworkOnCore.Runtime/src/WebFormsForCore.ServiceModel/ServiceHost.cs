// .NET Framework's System.ServiceModel.ServiceHost, which .NET's WCF (the client) has not, for an application's own
// ServiceHostFactory (mojoPortal's mojoServiceHostFactory) and its host: what the factory's host describes (its service
// behaviors, its endpoints added in code, a singleton instance) is what CoreWCF's host of the service gets (ServicePlan,
// WebFormsServiceModelExtensions). It is a description: CoreWCF hosts the service, this host is never its runtime. On
// .NET Framework the factory ran at the service's first request (its activation), here as the application starts:
// CoreWCF's services are all known then.
//
// Its steps are .NET Framework's (observed on IIS 10, experiments/wf4c/wcf-oracle): the constructor applies the
// configuration (ApplyConfiguration: web.config's service behaviors), the host is opened (OnOpening, OnOpened: what a
// host of a dependency injection container adds there is had), InitializeRuntime is not run (CoreWCF's host builds the
// dispatchers; the behaviors' ApplyDispatchBehavior is run on CoreWCF's).

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.ServiceModel.Activation;
using System.Threading;
using System.Threading.Tasks;
using CoreWCF;
using CoreWCF.Description;

namespace System.ServiceModel
{
    public class ServiceHost : ServiceHostBase
    {
        private readonly Type _serviceType;
        private readonly object _singletonInstance;
        internal readonly List<CodeEndpoint> CodeEndpoints = new List<CodeEndpoint>();

        /// <summary>An endpoint the host added in code (AddServiceEndpoint): its contract's type, binding and address (relative to the service's, or absolute).</summary>
        internal sealed class CodeEndpoint
        {
            public Type Contract;
            public CoreWCF.Channels.Binding Binding;
            public string Address;
            public ServiceEndpoint Endpoint;
        }

        protected ServiceHost()
        {
        }

        public ServiceHost(Type serviceType, params Uri[] baseAddresses)
        {
            _serviceType = serviceType ?? throw new ArgumentNullException(nameof(serviceType));
            InitializeDescription(serviceType, new UriSchemeKeyedCollection(baseAddresses ?? Array.Empty<Uri>()));
        }

        public ServiceHost(object singletonInstance, params Uri[] baseAddresses)
        {
            _singletonInstance = singletonInstance ?? throw new ArgumentNullException(nameof(singletonInstance));
            _serviceType = singletonInstance.GetType();
            InitializeDescription(singletonInstance, new UriSchemeKeyedCollection(baseAddresses ?? Array.Empty<Uri>()));
        }

        /// <summary>The instance the host was made of (ServiceHost(object, ...)): every call's, as InstanceContextMode.Single's.</summary>
        public object SingletonInstance => _singletonInstance;

        protected void InitializeDescription(Type serviceType, UriSchemeKeyedCollection baseAddresses) => InitializeDescription(baseAddresses);

        protected void InitializeDescription(object singletonInstance, UriSchemeKeyedCollection baseAddresses) => InitializeDescription(baseAddresses);

        protected override ServiceDescription CreateDescription(out IDictionary<string, ContractDescription> implementedContracts)
        {
            implementedContracts = new Dictionary<string, ContractDescription>();
            Type type = _serviceType ?? GetType();
            var description = new ServiceDescription
            {
                ServiceType = type,
                Name = type.Name,
                Namespace = "http://tempuri.org/",
                ConfigurationName = type.FullName,
            };
            // The service type's behaviors (its attributes: ServiceBehavior, AspNetCompatibilityRequirements...), as WCF's
            // description has them.
            foreach (object attribute in type.GetCustomAttributes(inherit: true))
            {
                if (attribute is IServiceBehavior behavior && !description.Behaviors.Contains(attribute.GetType()))
                {
                    description.Behaviors.Add(behavior);
                }
            }
            if (!description.Behaviors.Contains(typeof(ServiceBehaviorAttribute)))
            {
                description.Behaviors.Add(new ServiceBehaviorAttribute());
            }
            description.Behaviors.Add(new ServiceDebugBehavior());
            return description;
        }

        // web.config's service behaviors (serviceDebug, serviceMetadata), as WCF's ApplyConfiguration applied them before the
        // factory's code changes them: the service's (ServicePlan gives them while the factory runs). Not CoreWCF's own
        // (its authorization and credentials behaviors need the host CoreWCF makes: NullReferenceException here); CoreWCF's
        // host of the service has them.
        protected override void ApplyConfiguration()
        {
            ServicePlanContext.Current?.ApplyConfiguration?.Invoke(this);
        }

        public ServiceEndpoint AddServiceEndpoint(Type implementedContract, CoreWCF.Channels.Binding binding, string address) =>
            Add(implementedContract, binding, address);

        public ServiceEndpoint AddServiceEndpoint(Type implementedContract, CoreWCF.Channels.Binding binding, Uri address) =>
            Add(implementedContract, binding, address?.IsAbsoluteUri == true ? address.AbsoluteUri : address?.OriginalString);

        public ServiceEndpoint AddServiceEndpoint(string implementedContract, CoreWCF.Channels.Binding binding, string address) =>
            Add(FindContract(implementedContract), binding, address);

        // A binding of .NET's WCF client (the application's "new BasicHttpBinding()", compiled against it): CoreWCF's of the
        // same kind and settings (ClientBindings).
        public ServiceEndpoint AddServiceEndpoint(Type implementedContract, System.ServiceModel.Channels.Binding binding, string address) =>
            Add(implementedContract, ClientBindings.ToCoreWcf(binding), address);

        public ServiceEndpoint AddServiceEndpoint(Type implementedContract, System.ServiceModel.Channels.Binding binding, Uri address) =>
            Add(implementedContract, ClientBindings.ToCoreWcf(binding), address?.IsAbsoluteUri == true ? address.AbsoluteUri : address?.OriginalString);

        public ServiceEndpoint AddServiceEndpoint(string implementedContract, System.ServiceModel.Channels.Binding binding, string address) =>
            Add(FindContract(implementedContract), ClientBindings.ToCoreWcf(binding), address);

        private Type FindContract(string name) =>
            System.ServiceModel.Activation.ServicePlan.Contracts(_serviceType).FirstOrDefault(c => c.FullName == name || c.Name == name)
            ?? throw new InvalidOperationException($"The contract name '{name}' could not be found in the list of contracts implemented by the service {_serviceType?.Name}.");

        private ServiceEndpoint Add(Type contract, CoreWCF.Channels.Binding binding, string address)
        {
            if (contract == null) throw new ArgumentNullException("implementedContract");
            if (binding == null) throw new ArgumentNullException(nameof(binding));
            var endpoint = new ServiceEndpoint(new ContractDescription(contract.Name, "http://tempuri.org/") { ContractType = contract }, binding,
                Uri.TryCreate(address ?? "", UriKind.Absolute, out Uri absolute) ? new CoreWCF.EndpointAddress(absolute) : null);
            Description.Endpoints.Add(endpoint);
            CodeEndpoints.Add(new CodeEndpoint { Contract = contract, Binding = binding, Address = address ?? "", Endpoint = endpoint });
            return endpoint;
        }

        protected override void OnAbort()
        {
        }

        protected override Task OnOpenAsync(CancellationToken token) => Task.CompletedTask;

        protected override Task OnCloseAsync(CancellationToken token) => Task.CompletedTask;

        public void Open() => OpenAsync().GetAwaiter().GetResult();

        public void Close() => CloseAsync().GetAwaiter().GetResult();
    }
}

namespace System.ServiceModel.Activation
{
    /// <summary>What a factory's host is told while ServicePlan runs it: the configuration it applies.</summary>
    internal sealed class ServicePlanContext
    {
        [ThreadStatic] private static ServicePlanContext s_current;
        public static ServicePlanContext Current { get => s_current; set => s_current = value; }
        public Action<ServiceHost> ApplyConfiguration;
    }
}
