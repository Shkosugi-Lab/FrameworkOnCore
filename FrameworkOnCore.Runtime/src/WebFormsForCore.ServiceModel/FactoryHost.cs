// A factory's host's description onto CoreWCF's host of the service (its ConfigureServiceHostBase, before it is opened):
// the service behaviors the factory's host has (an instance provider of a dependency injection container, an error
// handler, a message inspector, ServiceBehavior's settings it changed) in the place of CoreWCF's of the same type, as WCF
// had them in the host it opened; the singleton instance a host was made of (ServiceHost(object, ...)) every call's. The
// debug and metadata behaviors are the service's settings already (ServicePlan.ApplyHostBehaviors).

using System.Collections.ObjectModel;
using System.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Description;
using CoreWCF.Dispatcher;

namespace System.ServiceModel.Activation
{
    internal static class FactoryHost
    {
        public static void Apply(ServiceHost from, ServiceHostBase to)
        {
            foreach (IServiceBehavior behavior in from.Description.Behaviors.ToList())
            {
                if (behavior is ServiceDebugBehavior or ServiceMetadataBehavior)
                {
                    continue;
                }
                // One CoreWCF's host has already (ServiceBehavior, made with its instance provider and the service's
                // dependency injection: replaced, the service's instances were not made, an internal error for each call):
                // the factory's host's settings onto it.
                Type type = behavior.GetType();
                if (to.Description.Behaviors.Contains(type))
                {
                    CopySettings(behavior, to.Description.Behaviors.First(b => b.GetType() == type));
                    continue;
                }
                to.Description.Behaviors.Add(behavior);
            }
            if (from.SingletonInstance != null)
            {
                to.Description.Behaviors.Add(new Singleton(from.SingletonInstance));
            }
        }

        /// <summary>A behavior's settings (its writable properties of simple types) onto another of its type.</summary>
        internal static void CopySettings(object from, object to)
        {
            if (ReferenceEquals(from, to)) return;
            foreach (System.Reflection.PropertyInfo property in from.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0 &&
                    (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(TimeSpan)))
                {
                    try
                    {
                        property.SetValue(to, property.GetValue(from));
                    }
                    catch (System.Reflection.TargetInvocationException)
                    {
                    }
                }
            }
        }

        // WCF's well-known singleton (ServiceBehaviorAttribute.ApplyDispatchBehavior with the host's instance): one instance
        // context of the instance for every endpoint.
        private sealed class Singleton : IServiceBehavior
        {
            private readonly object _instance;

            public Singleton(object instance) => _instance = instance;

            public void AddBindingParameters(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase, Collection<ServiceEndpoint> endpoints, BindingParameterCollection bindingParameters)
            {
            }

            public void ApplyDispatchBehavior(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase)
            {
                var context = new CoreWCF.InstanceContext(serviceHostBase, _instance);
                foreach (ChannelDispatcherBase dispatcherBase in serviceHostBase.ChannelDispatchers)
                {
                    if (dispatcherBase is not ChannelDispatcher dispatcher) continue;
                    foreach (EndpointDispatcher endpoint in dispatcher.Endpoints)
                    {
                        endpoint.DispatchRuntime.SingletonInstanceContext = context;
                    }
                }
            }

            public void Validate(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase)
            {
            }
        }
    }
}
