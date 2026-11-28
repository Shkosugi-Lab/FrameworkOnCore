// A binding of .NET's WCF client as CoreWCF's: an application compiled against the client's types (its "using
// System.ServiceModel" finds System.ServiceModel.BasicHttpBinding) adds an endpoint in code to its own ServiceHost
// (ServiceHost.AddServiceEndpoint), which CoreWCF serves. The binding of the same kind, its security mode, its settings
// of the same names (MaxReceivedMessageSize, the timeouts, TextEncoding...), its reader quotas.

using System.Reflection;

namespace System.ServiceModel.Activation
{
    internal static class ClientBindings
    {
        public static CoreWCF.Channels.Binding ToCoreWcf(System.ServiceModel.Channels.Binding binding)
        {
            if (binding == null)
            {
                return null;
            }
            string mode = binding.GetType().GetProperty("Security")?.GetValue(binding) is { } security
                ? security.GetType().GetProperty("Mode")?.GetValue(security)?.ToString()
                : null;
            CoreWCF.Channels.Binding made = binding.GetType().Name switch
            {
                "BasicHttpBinding" => new CoreWCF.BasicHttpBinding(Parse(mode, CoreWCF.Channels.BasicHttpSecurityMode.None)),
                "BasicHttpsBinding" => new CoreWCF.BasicHttpBinding(Parse(mode, CoreWCF.Channels.BasicHttpSecurityMode.Transport)),
                "WSHttpBinding" => new CoreWCF.WSHttpBinding(Parse(mode, CoreWCF.SecurityMode.Message)),
                "NetHttpBinding" => new CoreWCF.NetHttpBinding(Parse(mode, CoreWCF.Channels.BasicHttpSecurityMode.None)),
                "NetTcpBinding" => new CoreWCF.NetTcpBinding(Parse(mode, CoreWCF.SecurityMode.Transport)),
                _ => throw new NotSupportedException($"The binding {binding.GetType().FullName} has no CoreWCF counterpart served in the site (BasicHttpBinding, BasicHttpsBinding, WSHttpBinding, NetHttpBinding, NetTcpBinding do)."),
            };
            Copy(binding, made);
            if (binding.GetType().GetProperty("ReaderQuotas")?.GetValue(binding) is { } quotas && made.GetType().GetProperty("ReaderQuotas")?.GetValue(made) is { } madeQuotas)
            {
                Copy(quotas, madeQuotas);
            }
            return made;
        }

        private static T Parse<T>(string value, T otherwise) where T : struct, Enum =>
            !string.IsNullOrEmpty(value) && Enum.TryParse(value, ignoreCase: true, out T parsed) ? parsed : otherwise;

        // The writable settings of the same name and a simple type (numbers, TimeSpan, bool, Encoding, an enum by its name).
        private static void Copy(object from, object to)
        {
            foreach (PropertyInfo source in from.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!source.CanRead || source.GetIndexParameters().Length > 0 || source.Name is "Scheme" or "Name" or "Namespace")
                {
                    continue;
                }
                PropertyInfo target = to.GetType().GetProperty(source.Name, BindingFlags.Public | BindingFlags.Instance);
                if (target == null || !target.CanWrite)
                {
                    continue;
                }
                Type type = Nullable.GetUnderlyingType(source.PropertyType) ?? source.PropertyType;
                if (!(type.IsPrimitive || type == typeof(TimeSpan) || type == typeof(System.Text.Encoding) || type.IsEnum || type == typeof(string)))
                {
                    continue;
                }
                try
                {
                    object value = source.GetValue(from);
                    if (type.IsEnum && target.PropertyType.IsEnum && target.PropertyType != type)
                    {
                        if (!Enum.TryParse(target.PropertyType, value?.ToString(), out value)) continue;
                    }
                    target.SetValue(to, value);
                }
                catch (Exception e) when (e is ArgumentException or TargetInvocationException)
                {
                }
            }
        }
    }
}
