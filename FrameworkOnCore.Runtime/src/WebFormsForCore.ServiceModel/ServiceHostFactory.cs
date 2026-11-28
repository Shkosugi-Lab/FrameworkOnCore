// .NET Framework's ServiceHostFactoryBase, ServiceHostFactory, WebServiceHostFactory and WebScriptServiceHostFactory
// (System.ServiceModel.Activation), which CoreWCF has not: a .svc file's Factory (<%@ ServiceHost Factory="..." %>) or a
// serviceActivations' factory of the application's derives from them and is run (ServicePlan): its host
// (CreateServiceHost) describes the service CoreWCF serves. ServiceHostFactory.CreateServiceHost(string, Uri[]) finds the
// service's type by its name (the directive's Service) and calls CreateServiceHost(Type, Uri[]), whose host is a
// ServiceHost of the type, as .NET Framework's (referencesource: System.ServiceModel.Activation/ServiceHostFactory.cs).

using CoreWCF;

namespace System.ServiceModel.Activation
{
    public abstract class ServiceHostFactoryBase
    {
        /// <param name="constructorString">The directive's Service (a type's name, or what the factory makes of it).</param>
        /// <param name="baseAddresses">The service's addresses: the .svc file's URL at each of the site's addresses.</param>
        public abstract ServiceHostBase CreateServiceHost(string constructorString, Uri[] baseAddresses);
    }

    public class ServiceHostFactory : ServiceHostFactoryBase
    {
        public override ServiceHostBase CreateServiceHost(string constructorString, Uri[] baseAddresses)
        {
            if (string.IsNullOrEmpty(constructorString))
            {
                throw new ArgumentException("The value of the Service attribute in the ServiceHost directive cannot be empty.", nameof(constructorString));
            }
            Type type = ServicePlan.FindType(constructorString)
                ?? throw new InvalidOperationException($"The type '{constructorString}', provided as the Service attribute value in the ServiceHost directive, or provided in the configuration element system.serviceModel/serviceHostingEnvironment/serviceActivations could not be found.");
            return CreateServiceHost(type, baseAddresses);
        }

        protected virtual ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses) => new ServiceHost(serviceType, baseAddresses);
    }

    /// <summary>A WebServiceHost: its default endpoint webHttpBinding's, with the webHttp behavior (one contract only).</summary>
    public class WebServiceHostFactory : ServiceHostFactory
    {
        protected override ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses) => new CoreWCF.Web.WebServiceHost(serviceType, baseAddresses);
    }

    /// <summary>ASP.NET AJAX's: its default endpoint webHttpBinding's with enableWebScript (WebScriptEnablingBehavior).</summary>
    public class WebScriptServiceHostFactory : ServiceHostFactory
    {
        protected override ServiceHost CreateServiceHost(Type serviceType, Uri[] baseAddresses) => new WebScriptServiceHost(serviceType, baseAddresses);
    }

    internal sealed class WebScriptServiceHost : ServiceHost
    {
        public WebScriptServiceHost(Type serviceType, params Uri[] baseAddresses) : base(serviceType, baseAddresses)
        {
        }
    }
}

// System.ServiceModel.Web's WebServiceHost, in the namespace the converter moves System.ServiceModel.Web to (CoreWCF.Web:
// the build's WebGet, WebInvoke, WebOperationContext are CoreWCF's there).
namespace CoreWCF.Web
{
    using System;

    public class WebServiceHost : System.ServiceModel.ServiceHost
    {
        public WebServiceHost()
        {
        }

        public WebServiceHost(Type serviceType, params Uri[] baseAddresses) : base(serviceType, baseAddresses)
        {
        }

        public WebServiceHost(object singletonInstance, params Uri[] baseAddresses) : base(singletonInstance, baseAddresses)
        {
        }
    }
}
