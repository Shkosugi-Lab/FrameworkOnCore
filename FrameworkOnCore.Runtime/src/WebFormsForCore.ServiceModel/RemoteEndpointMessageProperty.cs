// .NET Framework's System.ServiceModel.Channels.RemoteEndpointMessageProperty, which .NET's WCF client has not: the
// client's address and port of a request, in OperationContext.Current.IncomingMessageProperties under its Name (the
// usual way a service finds its caller's IP address). OperationContextBridge puts it there from CoreWCF's.

namespace System.ServiceModel.Channels
{
    public sealed class RemoteEndpointMessageProperty
    {
        public RemoteEndpointMessageProperty(string address, int port)
        {
            if (string.IsNullOrEmpty(address)) throw new ArgumentNullException(nameof(address));
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            Address = address;
            Port = port;
        }

        public static string Name => "System.ServiceModel.Channels.RemoteEndpointMessageProperty";

        public string Address { get; }

        public int Port { get; }
    }
}
