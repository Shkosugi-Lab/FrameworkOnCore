// .NET Framework's System.ServiceModel.Activation.AspNetCompatibilityRequirementsAttribute, which CoreWCF has not: whether a
// service runs in ASP.NET compatibility mode (aspNetCompatibilityEnabled), Required, Allowed or NotAllowed. Its requirement
// is held to the application's mode as the service is activated (ServicePlan.CompatibilityError: a service that does not
// meet it is answered with WCF's activation error, 500, as on IIS). Its default is Allowed (an application targeting .NET
// Framework 4.5 or later; NotAllowed for 4.0: ServicePlan takes the application's httpRuntime targetFramework when the
// attribute does not set it).

using System.Collections.ObjectModel;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;

namespace System.ServiceModel.Activation
{
    public enum AspNetCompatibilityRequirementsMode
    {
        NotAllowed = 0,
        Allowed = 1,
        Required = 2,
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class AspNetCompatibilityRequirementsAttribute : Attribute, IServiceBehavior
    {
        private AspNetCompatibilityRequirementsMode _mode = AspNetCompatibilityRequirementsMode.Allowed;

        public AspNetCompatibilityRequirementsMode RequirementsMode
        {
            get => _mode;
            set
            {
                if (value < AspNetCompatibilityRequirementsMode.NotAllowed || value > AspNetCompatibilityRequirementsMode.Required)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }
                _mode = value;
                Explicit = true;
            }
        }

        /// <summary>RequirementsMode was set (else the application's target framework's default).</summary>
        internal bool Explicit { get; private set; }

        void IServiceBehavior.AddBindingParameters(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase, Collection<ServiceEndpoint> endpoints, BindingParameterCollection bindingParameters)
        {
        }

        void IServiceBehavior.ApplyDispatchBehavior(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase)
        {
        }

        void IServiceBehavior.Validate(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase)
        {
        }
    }
}
