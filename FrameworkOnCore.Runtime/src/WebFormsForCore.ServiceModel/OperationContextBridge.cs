// What an operation of a converted service finds around it, as on .NET Framework:
//
// - OperationContext.Current. The service was compiled against .NET's WCF client (its "using System.ServiceModel" finds the
//   client's System.ServiceModel.OperationContext), whose Current is null inside CoreWCF's dispatch: a service reading its
//   caller's address, a header, its request's URL failed with NullReferenceException. Here it is the client's type, set
//   for the operation from CoreWCF's request: its headers (To, Action, the others as they were sent), its properties (Via,
//   httpRequest as the client's HttpRequestMessageProperty, the caller's address as RemoteEndpointMessageProperty, the
//   others as CoreWCF has them), its version, RequestContext.RequestMessage (the request, its body as CoreWCF's message
//   writes it); what the operation adds to OutgoingMessageProperties (httpResponse: a status, headers) and
//   OutgoingMessageHeaders is sent with the reply, OperationCompleted raised after it. Observed on IIS 10
//   (experiments/wf4c/wcf-oracle): a REST request's message has the To header only, its properties HttpOperationName,
//   RemoteEndpointMessageProperty, UriMatched, UriTemplateMatchResults, Via, httpRequest; a SOAP request's To and Action.
//   Channel, Host, EndpointDispatcher, InstanceContext and ServiceSecurityContext are not (the client's types of them are
//   not CoreWCF's): code that needs them is to use CoreWCF.OperationContext.
//
// - HttpContext.Current, in ASP.NET compatibility mode (aspNetCompatibilityEnabled): the request's, which ASP.NET's
//   pipeline ran for (AspNetCompatibilityHandler), on the operation's thread.

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Description;
using CoreWCF.Dispatcher;

namespace System.ServiceModel.Activation
{
    internal sealed class OperationContextBridge : IServiceBehavior, ICallContextInitializer, IDispatchMessageInspector
    {
        /// <summary>The request's System.Web context in ASP.NET compatibility mode (set by its handler for CoreWCF's dispatch).</summary>
        internal static readonly AsyncLocal<System.Web.HttpContext> CompatibilityContext = new AsyncLocal<System.Web.HttpContext>();

        /// <summary>The request as it came (its body, which the operation's formatter reads), for RequestContext.RequestMessage.</summary>
        private const string RequestBuffer = "FrameworkOnCore.RequestBuffer";

        public void AddBindingParameters(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase, Collection<ServiceEndpoint> endpoints, CoreWCF.Channels.BindingParameterCollection bindingParameters)
        {
        }

        public void ApplyDispatchBehavior(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase)
        {
            foreach (ChannelDispatcherBase dispatcherBase in serviceHostBase.ChannelDispatchers)
            {
                if (dispatcherBase is not ChannelDispatcher dispatcher) continue;
                foreach (EndpointDispatcher endpoint in dispatcher.Endpoints)
                {
                    // (a streamed binding's request is not buffered: its message has no body to give again)
                    if (!serviceDescription.Endpoints.Any(e => e.Address?.Uri == endpoint.EndpointAddress?.Uri && Streamed(e.Binding)))
                    {
                        endpoint.DispatchRuntime.MessageInspectors.Insert(0, this);
                    }
                    foreach (DispatchOperation operation in endpoint.DispatchRuntime.Operations)
                    {
                        operation.CallContextInitializers.Add(this);
                    }
                }
            }
        }

        // A streamed binding (TransferMode Streamed, StreamedRequest).
        private static bool Streamed(CoreWCF.Channels.Binding binding) =>
            binding?.GetType().GetProperty("TransferMode")?.GetValue(binding)?.ToString() is "Streamed" or "StreamedRequest";

        // The request kept as it came, before the operation's formatter reads it (WCF's buffered message wrote its body again
        // for RequestMessage.ToString(); CoreWCF's, once read, writes "...").
        public object AfterReceiveRequest(ref CoreWCF.Channels.Message request, CoreWCF.IClientChannel channel, CoreWCF.InstanceContext instanceContext)
        {
            if (request == null || request.IsEmpty) return null;
            CoreWCF.Channels.MessageBuffer buffer = request.CreateBufferedCopy(int.MaxValue);
            request = buffer.CreateMessage();
            request.Properties[RequestBuffer] = buffer;
            return null;
        }

        public void BeforeSendReply(ref CoreWCF.Channels.Message reply, object correlationState)
        {
        }

        public void Validate(ServiceDescription serviceDescription, ServiceHostBase serviceHostBase)
        {
        }

        private sealed class State
        {
            public System.ServiceModel.OperationContext Previous;
            public System.ServiceModel.OperationContext Context;
            public bool SetHttpContext;
            public System.Web.HttpContext PreviousHttpContext;
        }

        public object BeforeInvoke(CoreWCF.InstanceContext instanceContext, CoreWCF.IClientChannel channel, CoreWCF.Channels.Message message)
        {
            var state = new State { Previous = System.ServiceModel.OperationContext.Current };
            state.Context = ClientContext(message);
            System.ServiceModel.OperationContext.Current = state.Context;
            if (CompatibilityContext.Value is { } http)
            {
                state.SetHttpContext = true;
                state.PreviousHttpContext = System.Web.HttpContext.Current;
                System.Web.HttpContext.Current = http;
            }
            return state;
        }

        public void AfterInvoke(object correlationState)
        {
            if (correlationState is not State state) return;
            try
            {
                Outgoing(state.Context);
                s_fireOperationCompleted?.Invoke(state.Context, null);
            }
            finally
            {
                System.ServiceModel.OperationContext.Current = state.Previous;
                if (state.SetHttpContext) System.Web.HttpContext.Current = state.PreviousHttpContext;
            }
        }

        // ------------------------------------------------------------------------------------------
        // The client's OperationContext of CoreWCF's request (System.ServiceModel.Primitives' own constructor of a service's
        // context, and its request: internal; System.ServiceModel.Http 10.0.652802, the version the package references).

        private static readonly ConstructorInfo s_constructor = typeof(System.ServiceModel.OperationContext).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(System.ServiceModel.Channels.MessageVersion) }, null);
        private static readonly FieldInfo s_request = typeof(System.ServiceModel.OperationContext).GetField("_request", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo s_fireOperationCompleted = typeof(System.ServiceModel.OperationContext).GetMethod("FireOperationCompleted", BindingFlags.NonPublic | BindingFlags.Instance);

        internal static System.ServiceModel.OperationContext ClientContext(CoreWCF.Channels.Message message)
        {
            if (s_constructor == null || s_request == null || message == null) return null;
            var request = new BridgedMessage(message);
            var context = (System.ServiceModel.OperationContext)s_constructor.Invoke(new object[] { request.Version });
            s_request.SetValue(context, request);
            context.RequestContext = new BridgedRequestContext(request);
            return context;
        }

        // What the operation put in the client's context for its reply: CoreWCF's reply has it.
        private static void Outgoing(System.ServiceModel.OperationContext context)
        {
            CoreWCF.OperationContext core = CoreWCF.OperationContext.Current;
            if (context == null || core == null) return;
            System.ServiceModel.Channels.MessageProperties properties = context.OutgoingMessageProperties;
            if (properties.TryGetValue(System.ServiceModel.Channels.HttpResponseMessageProperty.Name, out object value) &&
                value is System.ServiceModel.Channels.HttpResponseMessageProperty response)
            {
                var coreResponse = core.OutgoingMessageProperties.TryGetValue(CoreWCF.Channels.HttpResponseMessageProperty.Name, out object existing) && existing is CoreWCF.Channels.HttpResponseMessageProperty had
                    ? had : new CoreWCF.Channels.HttpResponseMessageProperty();
                if (response.StatusCode != System.Net.HttpStatusCode.OK || coreResponse.StatusCode == System.Net.HttpStatusCode.OK)
                {
                    coreResponse.StatusCode = response.StatusCode;
                }
                if (!string.IsNullOrEmpty(response.StatusDescription)) coreResponse.StatusDescription = response.StatusDescription;
                foreach (string name in response.Headers.AllKeys)
                {
                    coreResponse.Headers[name] = response.Headers[name];
                }
                core.OutgoingMessageProperties[CoreWCF.Channels.HttpResponseMessageProperty.Name] = coreResponse;
            }
            foreach (KeyValuePair<string, object> property in properties)
            {
                if (property.Key != System.ServiceModel.Channels.HttpResponseMessageProperty.Name && !core.OutgoingMessageProperties.ContainsKey(property.Key))
                {
                    core.OutgoingMessageProperties[property.Key] = property.Value;
                }
            }
            System.ServiceModel.Channels.MessageHeaders headers = context.OutgoingMessageHeaders;
            for (int i = 0; i < headers.Count; i++)
            {
                var element = new XElement("x");
                using (XmlWriter writer = element.CreateWriter())
                {
                    headers.WriteHeader(i, XmlDictionaryWriter.CreateDictionaryWriter(writer));
                }
                if (element.Elements().FirstOrDefault() is { } header)
                {
                    core.OutgoingMessageHeaders.Add(new CoreXmlHeader(header));
                }
            }
        }

        // ------------------------------------------------------------------------------------------
        // CoreWCF's request as the client's Message: its version, headers and properties made when they are asked for
        // (an operation that does not look at them costs nothing more), its body as CoreWCF's message writes it.

        internal sealed class BridgedMessage : System.ServiceModel.Channels.Message
        {
            private readonly CoreWCF.Channels.Message _core;
            private System.ServiceModel.Channels.MessageHeaders _headers;
            private System.ServiceModel.Channels.MessageProperties _properties;
            private List<XNode> _body;
            private bool _bodyRead;

            public BridgedMessage(CoreWCF.Channels.Message core)
            {
                _core = core;
                Version = ClientVersion(core.Version);
            }

            public override System.ServiceModel.Channels.MessageVersion Version { get; }

            public override System.ServiceModel.Channels.MessageHeaders Headers => _headers ??= ClientHeaders(_core, Version);

            public override System.ServiceModel.Channels.MessageProperties Properties => _properties ??= ClientProperties(_core);

            public override bool IsEmpty => Body().Count == 0;

            // Without an envelope (REST) the body as it is: nothing for none, as WCF's on IIS ("", "<Binary>aGVsbG8=</Binary>" of a
            // raw "hello"; the client's Message wrote nothing as a document: "Token Text in state Document would result in an
            // invalid XML document").
            public override string ToString() =>
                Version.Envelope == System.ServiceModel.EnvelopeVersion.None ? string.Concat(Body().Select(n => n.ToString()))
                // (without the XML declaration the client's writes: WCF's on .NET Framework has none)
                : System.Text.RegularExpressions.Regex.Replace(base.ToString(), @"^<\?xml[^>]*\?>\s*", "");

            // (the client's Message writes "..." for a body it does not know to be buffered: this one is)
            protected override void OnBodyToString(XmlDictionaryWriter writer) => OnWriteBodyContents(writer);

            protected override void OnWriteBodyContents(XmlDictionaryWriter writer)
            {
                foreach (XNode node in Body())
                {
                    node.WriteTo(writer);
                }
            }

            // The body's nodes: the request as it came (OperationContextBridge.AfterReceiveRequest's copy, read again), or
            // none (a streamed binding's, whose body the operation reads).
            private List<XNode> Body()
            {
                if (_bodyRead) return _body;
                _bodyRead = true;
                _body = new List<XNode>();
                if (!(_core.Properties.TryGetValue(RequestBuffer, out object kept) && kept is CoreWCF.Channels.MessageBuffer buffer))
                {
                    return _body;
                }
                try
                {
                    CoreWCF.Channels.Message copy = buffer.CreateMessage();
                    if (copy.IsEmpty) return _body;
                    using XmlDictionaryReader reader = copy.GetReaderAtBodyContents();
                    reader.MoveToContent();
                    while (!reader.EOF && reader.NodeType != XmlNodeType.EndElement)
                    {
                        if (reader.NodeType is XmlNodeType.Element or XmlNodeType.Text or XmlNodeType.CDATA)
                        {
                            _body.Add(XNode.ReadFrom(reader));
                        }
                        else
                        {
                            reader.Read();
                        }
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or XmlException or CoreWCF.CommunicationException)
                {
                }
                return _body;
            }
        }

        private sealed class BridgedRequestContext : System.ServiceModel.Channels.RequestContext
        {
            public BridgedRequestContext(System.ServiceModel.Channels.Message request) => RequestMessage = request;
            public override System.ServiceModel.Channels.Message RequestMessage { get; }
            public override void Abort() { }
            public override void Close() { }
            public override void Close(TimeSpan timeout) { }
            // (CoreWCF sends the operation's reply)
            public override void Reply(System.ServiceModel.Channels.Message message) => throw new NotSupportedException("The reply of a CoreWCF operation is its return value.");
            public override void Reply(System.ServiceModel.Channels.Message message, TimeSpan timeout) => Reply(message);
            public override IAsyncResult BeginReply(System.ServiceModel.Channels.Message message, AsyncCallback callback, object state) => throw new NotSupportedException("The reply of a CoreWCF operation is its return value.");
            public override IAsyncResult BeginReply(System.ServiceModel.Channels.Message message, TimeSpan timeout, AsyncCallback callback, object state) => BeginReply(message, callback, state);
            public override void EndReply(IAsyncResult result) { }
        }

        internal static System.ServiceModel.Channels.MessageVersion ClientVersion(CoreWCF.Channels.MessageVersion version)
        {
            System.ServiceModel.EnvelopeVersion envelope =
                version.Envelope == CoreWCF.EnvelopeVersion.Soap11 ? System.ServiceModel.EnvelopeVersion.Soap11
                : version.Envelope == CoreWCF.EnvelopeVersion.Soap12 ? System.ServiceModel.EnvelopeVersion.Soap12
                : System.ServiceModel.EnvelopeVersion.None;
            System.ServiceModel.Channels.AddressingVersion addressing =
                version.Addressing == CoreWCF.Channels.AddressingVersion.WSAddressing10 ? System.ServiceModel.Channels.AddressingVersion.WSAddressing10
                : version.Addressing == CoreWCF.Channels.AddressingVersion.WSAddressingAugust2004 ? System.ServiceModel.Channels.AddressingVersion.WSAddressingAugust2004
                : System.ServiceModel.Channels.AddressingVersion.None;
            return System.ServiceModel.Channels.MessageVersion.CreateVersion(envelope, addressing);
        }

        private const string NoAddressing = "http://schemas.microsoft.com/ws/2005/05/addressing/none";

        private static System.ServiceModel.Channels.MessageHeaders ClientHeaders(CoreWCF.Channels.Message core, System.ServiceModel.Channels.MessageVersion version)
        {
            var headers = new System.ServiceModel.Channels.MessageHeaders(version);
            CoreWCF.Channels.MessageHeaders from = core.Headers;
            string addressing = version.Addressing == System.ServiceModel.Channels.AddressingVersion.WSAddressing10 ? "http://www.w3.org/2005/08/addressing"
                : version.Addressing == System.ServiceModel.Channels.AddressingVersion.WSAddressingAugust2004 ? "http://schemas.xmlsoap.org/ws/2004/08/addressing"
                : NoAddressing;
            for (int i = 0; i < from.Count; i++)
            {
                CoreWCF.Channels.MessageHeaderInfo info = from[i];
                if (info.Namespace == addressing || info.Namespace == NoAddressing)
                {
                    try
                    {
                        switch (info.Name)
                        {
                            case "To": headers.To = from.To; continue;
                            case "Action": headers.Action = from.Action; continue;
                            case "MessageID": headers.MessageId = from.MessageId; continue;
                            case "RelatesTo": headers.RelatesTo = from.RelatesTo; continue;
                            case "ReplyTo": headers.ReplyTo = ClientAddress(from.ReplyTo); continue;
                            case "FaultTo": headers.FaultTo = ClientAddress(from.FaultTo); continue;
                            case "From": headers.From = ClientAddress(from.From); continue;
                        }
                    }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException or ProtocolException or CommunicationException)
                    {
                        continue;
                    }
                }
                using XmlDictionaryReader reader = from.GetReaderAtHeader(i);
                headers.Add(new ClientXmlHeader((XElement)XNode.ReadFrom(reader)));
            }
            return headers;
        }

        private static System.ServiceModel.EndpointAddress ClientAddress(CoreWCF.EndpointAddress address) =>
            address == null ? null : new System.ServiceModel.EndpointAddress(address.Uri);

        private static System.ServiceModel.Channels.MessageProperties ClientProperties(CoreWCF.Channels.Message core)
        {
            var properties = new System.ServiceModel.Channels.MessageProperties();
            foreach (KeyValuePair<string, object> property in core.Properties)
            {
                switch (property.Value)
                {
                    case CoreWCF.Channels.HttpRequestMessageProperty request:
                        var http = new System.ServiceModel.Channels.HttpRequestMessageProperty
                        {
                            Method = request.Method,
                            QueryString = request.QueryString,
                            SuppressEntityBody = request.SuppressEntityBody,
                        };
                        foreach (string name in request.Headers.AllKeys)
                        {
                            http.Headers[name] = request.Headers[name];
                        }
                        properties[property.Key] = http;
                        break;
                    case CoreWCF.Channels.RemoteEndpointMessageProperty remote:
                        properties[System.ServiceModel.Channels.RemoteEndpointMessageProperty.Name] = new System.ServiceModel.Channels.RemoteEndpointMessageProperty(remote.Address, remote.Port);
                        break;
                    default:
                        if (property.Key == RequestBuffer)
                        {
                        }
                        else if (property.Key == "Via")
                        {
                            properties.Via = core.Properties.Via;
                        }
                        else if (property.Key is "Encoder" or "AllowOutputBatching" or "Security")
                        {
                            // (the client's MessageProperties holds these as its own types: CoreWCF's encoder is no client's MessageEncoder)
                        }
                        else
                        {
                            properties[property.Key] = property.Value;
                        }
                        break;
                }
            }
            return properties;
        }

        // A header as it was sent (its element, its attributes), for the client's message and for CoreWCF's reply.
        private sealed class ClientXmlHeader : System.ServiceModel.Channels.MessageHeader
        {
            private readonly XElement _element;
            public ClientXmlHeader(XElement element) => _element = element;
            public override string Name => _element.Name.LocalName;
            public override string Namespace => _element.Name.NamespaceName;
            public override bool MustUnderstand => XmlHeaders.MustUnderstand(_element);
            public override string Actor => XmlHeaders.Actor(_element);
            protected override void OnWriteStartHeader(XmlDictionaryWriter writer, System.ServiceModel.Channels.MessageVersion messageVersion) => XmlHeaders.WriteStart(writer, _element);
            protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, System.ServiceModel.Channels.MessageVersion messageVersion) => XmlHeaders.WriteContents(writer, _element);
        }

        private sealed class CoreXmlHeader : CoreWCF.Channels.MessageHeader
        {
            private readonly XElement _element;
            public CoreXmlHeader(XElement element) => _element = element;
            public override string Name => _element.Name.LocalName;
            public override string Namespace => _element.Name.NamespaceName;
            public override bool MustUnderstand => XmlHeaders.MustUnderstand(_element);
            public override string Actor => XmlHeaders.Actor(_element);
            protected override void OnWriteStartHeader(XmlDictionaryWriter writer, CoreWCF.Channels.MessageVersion messageVersion) => XmlHeaders.WriteStart(writer, _element);
            protected override void OnWriteHeaderContents(XmlDictionaryWriter writer, CoreWCF.Channels.MessageVersion messageVersion) => XmlHeaders.WriteContents(writer, _element);
        }

        private static class XmlHeaders
        {
            private static readonly string[] s_envelopes = { "http://schemas.xmlsoap.org/soap/envelope/", "http://www.w3.org/2003/05/soap-envelope" };

            private static XAttribute Envelope(XElement element, string name) =>
                element.Attributes().FirstOrDefault(a => a.Name.LocalName == name && s_envelopes.Contains(a.Name.NamespaceName));

            public static bool MustUnderstand(XElement element) => Envelope(element, "mustUnderstand") is { } a && (a.Value == "1" || a.Value == "true");

            public static string Actor(XElement element) => (string)(Envelope(element, "actor") ?? Envelope(element, "role")) ?? "";

            public static void WriteStart(XmlDictionaryWriter writer, XElement element)
            {
                writer.WriteStartElement(element.GetPrefixOfNamespace(element.Name.Namespace) ?? "", element.Name.LocalName, element.Name.NamespaceName);
                foreach (XAttribute attribute in element.Attributes())
                {
                    if (attribute.IsNamespaceDeclaration) continue;
                    writer.WriteAttributeString(element.GetPrefixOfNamespace(attribute.Name.Namespace) ?? "", attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value);
                }
            }

            public static void WriteContents(XmlDictionaryWriter writer, XElement element)
            {
                foreach (XNode node in element.Nodes())
                {
                    node.WriteTo(writer);
                }
            }
        }
    }
}
