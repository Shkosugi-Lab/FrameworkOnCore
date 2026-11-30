using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FrameworkOnCore.Runtime.Tests.Wcf;

/// <summary>
/// WCF's services of a converted application (FrameworkOnCore.ServiceModel over CoreWCF) held to what IIS 10 and .NET Framework
/// 4.8 do with the same site (experiments/wf4c/wcf-oracle: record-wcf-oracle.ps1, wcf-oracle.golden.json; its keys are
/// the expectations' names here): in ASP.NET compatibility mode the request goes through the application's pipeline
/// (its module's BeginRequest, AuthenticateRequest, PostAcquireRequestState, EndRequest), the operation has
/// HttpContext.Current, the session, the user; OperationContext.Current (.NET's client's type, which a converted service is
/// compiled against) is the request's in either mode; AspNetCompatibilityRequirements' activation errors; an application's
/// own ServiceHostFactory, its host's behavior and its endpoint added in code.
/// </summary>
public static class WcfRequests
{
    public sealed record Answer(int Status, Dictionary<string, string> Headers, string Text, JsonElement? Json)
    {
        public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
        public string this[string key] => Json is { } json && json.TryGetProperty(key, out var value) ? (value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind == JsonValueKind.Null ? null : value.GetRawText()) : null;
        public override string ToString() => $"{Status} {string.Join("; ", Headers.Select(h => h.Key + ": " + h.Value))}\n{Text}";
    }

    public static Answer Send(WcfSite site, HttpMethod method, string path, string body = null, string contentType = null, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(method, path);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        if (body != null)
        {
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);
        }
        HttpResponseMessage sent;
        try { sent = site.Client.Send(request); }
        catch (HttpRequestException e) { throw new Xunit.Sdk.XunitException($"{method} {path}: {e.Message}\nthe server's output:\n{site.Output}"); }
        using var response = sent;
        var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers.Concat(response.Content.Headers)) all[header.Key] = string.Join(", ", header.Value);
        JsonElement? json = null;
        var trimmed = text.Trim();
        try
        {
            if (trimmed.StartsWith('{')) json = JsonDocument.Parse(trimmed).RootElement;
            else if (System.Text.RegularExpressions.Regex.Match(trimmed, "<ProbeResult>(.*)</ProbeResult>", System.Text.RegularExpressions.RegexOptions.Singleline) is { Success: true } soap)
                json = JsonDocument.Parse(WebUtility.HtmlDecode(soap.Groups[1].Value)).RootElement;
        }
        catch (JsonException) { }
        return new Answer((int)response.StatusCode, all, text, json);
    }

    public static string Soap(string text) =>
        $"<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><Probe xmlns=\"http://tempuri.org/\"><text>{text}</text></Probe></s:Body></s:Envelope>";

    public static Answer SoapProbe(WcfSite site, string path, params (string Name, string Value)[] headers) =>
        Send(site, HttpMethod.Post, path, Soap("hi"), "text/xml; charset=utf-8", headers.Append(("SOAPAction", "\"http://tempuri.org/ISoap/Probe\"")).ToArray());
}

public sealed class CompatibilitySite : IDisposable
{
    public readonly WcfSite Site = new WcfSite(compatibility: true);
    public void Dispose() => Site.Dispose();
}

public sealed class SideBySideSite : IDisposable
{
    public readonly WcfSite Site = new WcfSite(compatibility: false);
    public void Dispose() => Site.Dispose();
}

[Collection("Wcf")]
public class WcfCompatibilityTests : IClassFixture<CompatibilitySite>
{
    readonly WcfSite site;
    public WcfCompatibilityTests(CompatibilitySite fixture) => site = fixture.Site;

    static readonly (string, string)[] User = { ("X-User", "alice"), ("X-Custom", "c") };

    [Fact] // compat.rest.get: the application's pipeline around the operation, HttpContext.Current and its state in it
    public void An_operation_has_the_requests_HttpContext_in_compatibility_mode()
    {
        var answer = WcfRequests.Send(site, HttpMethod.Get, "/Rest.svc/probe?q=1", headers: User);
        Assert.True(answer.Status == 200, answer + "\n" + site.Output);
        Assert.Equal("true", answer["httpContext"]);
        Assert.Equal("yes", answer["items.begin"]);
        Assert.Equal("/Rest.svc/probe", answer["request.path"]);
        Assert.Equal("/Rest.svc", answer["request.filePath"]);
        Assert.Equal("/probe", answer["request.pathInfo"]);
        Assert.Equal("GET", answer["request.httpMethod"]);
        Assert.Equal("alice", answer["user"]);
        Assert.Equal("System.ServiceModel.Activation.ServiceHttpHandlerFactory+ServiceHttpHandler", answer["handler"]);
        Assert.Equal("true", answer["session"]);
        Assert.Equal("false", answer["session.readOnly"]);
        // (WCF read the request's body: ASP.NET's buffered input refused after its bufferless one)
        Assert.StartsWith("!HttpException", answer["request.inputStream"]);
        // the module before and after (its EndRequest sees CoreWCF's answer), the operation's headers and cookie on HttpContext.Current.Response
        Assert.Equal("1", answer.Header("X-Begin"));
        Assert.Equal("200 application/json; charset=utf-8", answer.Header("X-End"));
        Assert.Equal("System.ServiceModel.Activation.ServiceHttpHandlerFactory+ServiceHttpHandler", answer.Header("X-Handler"));
        Assert.Equal("yes", answer.Header("X-Session"));
        Assert.Equal("1", answer.Header("X-Op"));
        Assert.Equal("1", answer.Header("X-OpProperty"));
        Assert.Contains("op=1; path=/", answer.Header("Set-Cookie"));
        Assert.Equal("application/json; charset=utf-8", answer.Header("Content-Type"));
    }

    [Fact] // compat.rest.get.again: the session's state kept between requests
    public void The_session_is_the_operations()
    {
        var first = WcfRequests.Send(site, HttpMethod.Get, "/Rest.svc/probe?q=1", headers: User);
        var second = WcfRequests.Send(site, HttpMethod.Get, "/Rest.svc/probe?q=2", headers: User);
        Assert.Equal(int.Parse(first["session.n"]) + 1, int.Parse(second["session.n"]));
    }

    [Fact] // compat.rest.post: the request's body is CoreWCF's to read
    public void A_posted_body_reaches_the_operation()
    {
        var answer = WcfRequests.Send(site, HttpMethod.Post, "/Rest.svc/post", "hello", "application/octet-stream", User);
        Assert.True(answer.Status == 200, answer + "\n" + site.Output);
        Assert.Equal("hello", answer["body"]);
        // (OperationContext's request: its raw body as WCF wrote it on IIS)
        Assert.Equal("<Binary>aGVsbG8=</Binary>", answer["op.requestMessage.toString"]);
        Assert.Equal("/post", answer["request.pathInfo"]);
        Assert.Equal("POST", answer["request.httpMethod"]);
    }

    [Fact] // compat.soap
    public void A_SOAP_operation_has_the_requests_HttpContext()
    {
        var answer = WcfRequests.SoapProbe(site, "/Soap.svc", User);
        Assert.True(answer.Status == 200, answer + "\n" + site.Output);
        Assert.Equal("true", answer["httpContext"]);
        Assert.Equal("alice", answer["user"]);
        Assert.Equal("hi", answer["text"]);
        Assert.Equal("200 text/xml; charset=utf-8", answer.Header("X-End"));
        Assert.Equal("text/xml; charset=utf-8", answer.Header("Content-Type"));
    }

    [Fact] // compat.noAttribute, compat.required: activated; compat.notAllowed: WCF's activation error, ASP.NET's error page
    public void AspNetCompatibilityRequirements_is_held_to_compatibility_mode()
    {
        Assert.Equal(200, WcfRequests.Send(site, HttpMethod.Get, "/NoAttribute.svc/probe?q=1").Status);
        Assert.Equal(200, WcfRequests.Send(site, HttpMethod.Get, "/Required.svc/probe?q=1").Status);
        var refused = WcfRequests.Send(site, HttpMethod.Get, "/NotAllowed.svc/probe?q=1");
        Assert.Equal(500, refused.Status);
        Assert.Contains("The service cannot be activated because it does not support ASP.NET compatibility.", refused.Text);
    }

    [Fact] // compat.factory.soap: the factory's host's behavior (its inspector's header) and HttpContext.Current
    public void A_factorys_service_has_its_hosts_behavior()
    {
        var answer = WcfRequests.SoapProbe(site, "/Made.svc");
        Assert.True(answer.Status == 200, answer + "\n" + site.Output);
        Assert.Equal("1", answer.Header("X-Factory"));
        Assert.True(answer["httpContext"] == "true", answer.ToString());
        var log = answer["factory.log"];
        Assert.Contains("CreateServiceHost(string) FrameworkOnCore.Runtime.Tests.Wcf.Made", log);
        // (the site's address as the host has it: 127.0.0.1 here; IIS's "*" binding is the machine's name, as SiteAddresses makes "*" and "+")
        Assert.True(log.Contains($"CreateServiceHost(Type) Made base=http://127.0.0.1:{site.Port}/Made.svc"), log);
        // (IIS: the base constructor applies the configuration before the host's own constructor; it is opened; its behavior validated and applied)
        Assert.Contains("ApplyConfiguration endpoints=0 | Host() endpoints=0 | OnOpening | OnOpened", log);
        Assert.Contains("HeaderBehavior.Validate", log);
        Assert.Contains("HeaderBehavior.ApplyDispatchBehavior", log);
        Assert.Contains("service constructed", log);
    }

    [Fact] // a factory that reads System.Configuration as the application starts (mojoPortal's), before ASP.NET's configuration system is set
    public void A_factory_reading_settings_as_the_application_starts_leaves_ASP_NET_its_configuration()
    {
        // (the site started: ASP.NET's configuration system set after the one the factory's reading made, as on .NET
        // Framework where it was set first; the factory's failure said, its service served as web.config configures it)
        Assert.Contains("Settings.svc: its factory FrameworkOnCore.Runtime.Tests.Wcf.SettingsFactory failed as the application started", site.Output);
        var answer = WcfRequests.SoapProbe(site, "/Settings.svc");
        Assert.True(answer.Status == 200, answer + "\n" + site.Output);
        // (the application's code reads web.config's settings)
        Assert.Equal("web.config", answer["setting"]);
    }

    [Fact] // compat.codeEndpoint.rest, compat.codeEndpoint.default: the endpoint added in code, no default endpoint besides
    public void A_factorys_endpoint_added_in_code_is_served_alone()
    {
        var rest = WcfRequests.Send(site, HttpMethod.Get, "/CodeEndpoint.svc/rest/probe?q=1");
        Assert.True(rest.Status == 200, rest + "\n" + site.Output);
        Assert.Equal("/rest/probe", rest["request.pathInfo"]);
        Assert.Equal(404, WcfRequests.SoapProbe(site, "/CodeEndpoint.svc").Status);
    }

    [Fact] // observed on IIS 10: a WebServiceHost of a service of two contracts and no endpoints is not activated; a factory not found neither
    public void A_service_WCF_does_not_activate_is_an_error_page()
    {
        var twice = WcfRequests.Send(site, HttpMethod.Get, "/Twice.svc/probe?q=1");
        Assert.Equal(500, twice.Status);
        Assert.Contains("implements multiple ServiceContract types", twice.Text);
        var missing = WcfRequests.Send(site, HttpMethod.Get, "/Missing.svc/probe?q=1");
        Assert.Equal(500, missing.Status);
        Assert.Contains("could not be loaded during service compilation", missing.Text);
    }

    [Fact] // a host of the factory's instance (WCF's well-known singleton): every call that instance's, made with its constructor's argument
    public void A_factorys_singleton_instance_answers_every_call()
    {
        var first = WcfRequests.Send(site, HttpMethod.Get, "/Single.svc/probe?q=1");
        Assert.True(first.Status == 200, first + "\n" + site.Output);
        Assert.StartsWith("made by the factory ", first["instance"]);
        Assert.Equal(first["instance"], WcfRequests.Send(site, HttpMethod.Get, "/Single.svc/probe?q=2")["instance"]);
    }

    [Fact] // compat.rest.get's op.*: OperationContext.Current, the client's type, of the request
    public void OperationContext_Current_is_the_requests_in_compatibility_mode()
    {
        var answer = WcfRequests.Send(site, HttpMethod.Get, "/Rest.svc/probe?q=1", headers: User);
        OperationContextTests.Rest(answer, site, "/Rest.svc/probe?q=1");
    }
}

[Collection("Wcf")]
public class WcfSideBySideTests : IClassFixture<SideBySideSite>
{
    readonly WcfSite site;
    public WcfSideBySideTests(SideBySideSite fixture) => site = fixture.Site;

    [Fact] // sbs.rest.get: no HttpContext.Current in the operation (CoreWCF in front of the application's pipeline)
    public void An_operation_has_no_HttpContext_side_by_side()
    {
        var answer = WcfRequests.Send(site, HttpMethod.Get, "/Rest.svc/probe?q=1", headers: new[] { ("X-Custom", "c") });
        Assert.True(answer.Status == 200, answer + "\n" + site.Output);
        Assert.Equal("false", answer["httpContext"]);
        Assert.Equal("1", answer.Header("X-OpProperty"));
        OperationContextTests.Rest(answer, site, "/Rest.svc/probe?q=1");
    }

    [Fact] // sbs.soap
    public void OperationContext_Current_is_a_SOAP_requests()
    {
        var answer = WcfRequests.SoapProbe(site, "/Soap.svc", ("X-Custom", "c"));
        Assert.True(answer.Status == 200, answer + "\n" + site.Output);
        Assert.Equal("true", answer["operationContext"]);
        Assert.Equal($"http://127.0.0.1:{site.Port}/Soap.svc", answer["op.to"]);
        Assert.Equal("http://tempuri.org/ISoap/Probe", answer["op.action"]);
        Assert.Equal("2", answer["op.headerCount"]);
        Assert.Equal("Soap11 (http://schemas.xmlsoap.org/soap/envelope/) AddressingNone (http://schemas.microsoft.com/ws/2005/05/addressing/none)", answer["op.version"]);
        Assert.True(answer["op.httpRequest"] == "POST  X-Custom=c", answer["op.httpRequest.type"] + " " + answer["op.httpRequest"]);
        Assert.Equal("false", answer["op.requestMessage.isEmpty"]);
        var message = answer["op.requestMessage.toString"];
        Assert.True(message.Contains("<text>hi</text>"), message);
        Assert.Contains("<s:Envelope", message);
        Assert.Equal("hi", answer["text"]);
    }

    [Fact] // sbs.required: WCF's activation error; sbs.notAllowed: activated
    public void Required_is_refused_side_by_side()
    {
        var refused = WcfRequests.Send(site, HttpMethod.Get, "/Required.svc/probe?q=1");
        Assert.Equal(500, refused.Status);
        Assert.Contains("The service cannot be activated because it requires ASP.NET compatibility.", refused.Text);
        Assert.Equal(200, WcfRequests.Send(site, HttpMethod.Get, "/NotAllowed.svc/probe?q=1").Status);
    }

    [Fact] // sbs.factory.soap
    public void A_factorys_service_has_its_hosts_behavior_side_by_side()
    {
        var answer = WcfRequests.SoapProbe(site, "/Made.svc");
        Assert.True(answer.Status == 200, answer + "\n" + site.Output);
        Assert.Equal("1", answer.Header("X-Factory"));
        Assert.Equal("false", answer["httpContext"]);
    }
}

[CollectionDefinition("Wcf", DisableParallelization = true)]
public class WcfCollection { }

static class OperationContextTests
{
    // compat.rest.get / sbs.rest.get: a REST request's message has the To header only, its properties those of IIS's (CoreWCF's
    // names), the caller's address, the HTTP request's method, query and headers; its message empty.
    public static void Rest(WcfRequests.Answer answer, WcfSite site, string target)
    {
        Assert.Equal("true", answer["operationContext"]);
        Assert.Equal($"http://127.0.0.1:{site.Port}{target}", answer["op.to"]);
        Assert.Null(answer["op.action"]);
        Assert.Equal("1", answer["op.headerCount"]);
        Assert.Equal("EnvelopeNone (http://schemas.microsoft.com/ws/2005/05/envelope/none) AddressingNone (http://schemas.microsoft.com/ws/2005/05/addressing/none)", answer["op.version"]);
        var properties = answer["op.properties"].Split(',');
        foreach (var expected in new[] { "System.ServiceModel.Channels.RemoteEndpointMessageProperty", "Via", "httpRequest" })
            Assert.Contains(expected, properties);
        Assert.Equal($"http://127.0.0.1:{site.Port}{target}", answer["op.via"]);
        Assert.Equal("127.0.0.1 port>0=True", answer["op.remote"]);
        Assert.Equal($"GET {target[(target.IndexOf('?') + 1)..]} X-Custom=c", answer["op.httpRequest"]);
        Assert.Equal("true", answer["op.requestContext"]);
        Assert.Equal("", answer["op.requestMessage.toString"]);
        Assert.Equal("true", answer["op.requestMessage.isEmpty"]);
        Assert.Equal("false", answer["op.isUserContext"]);
    }
}

// compat40.noAttribute, compat40.allowed (observed on IIS 10): an application without httpRuntime targetFramework (.NET Framework
// 4.0's behaviors) has NotAllowed as the default of AspNetCompatibilityRequirements: a service without it is not activated in
// compatibility mode (referencesource: "The default has been changed in 4.5 to Allowed").
[Collection("Wcf")]
public class WcfFramework40Tests
{
    [Fact]
    public void A_service_without_the_attribute_is_refused_in_compatibility_mode_targeting_4_0()
    {
        using var site = new WcfSite(compatibility: true, targetFramework: null);
        var refused = WcfRequests.Send(site, HttpMethod.Get, "/NoAttribute.svc/probe?q=1");
        Assert.Equal(500, refused.Status);
        Assert.Contains("The service cannot be activated because it does not support ASP.NET compatibility.", refused.Text);
        Assert.Equal(200, WcfRequests.Send(site, HttpMethod.Get, "/Rest.svc/probe?q=1").Status);
    }
}

// netTcpBinding's endpoint (web.config's), served by CoreWCF's NetTcp on the host's port (UseWebFormsNetTcp, NetTcp:Port),
// called by .NET's WCF client; its basicHttpBinding endpoint beside it. Documented (learn.microsoft.com, "WCF services and
// ASP.NET"): not in compatibility mode, where it is WCF's activation error.
[Collection("Wcf")]
public class WcfNetTcpTests
{
    [Fact]
    public void A_netTcpBinding_endpoint_is_served()
    {
        using var site = new WcfSite(compatibility: false, netTcp: true);
        var factory = new System.ServiceModel.ChannelFactory<ISoap>(new System.ServiceModel.NetTcpBinding(System.ServiceModel.SecurityMode.None),
            new System.ServiceModel.EndpointAddress($"net.tcp://127.0.0.1:{site.NetTcpPort}/Tcp.svc"));
        try
        {
            var answer = JsonDocument.Parse(factory.CreateChannel().Probe("tcp")).RootElement;
            Assert.Equal("tcp", answer.GetProperty("text").GetString());
            Assert.True(answer.GetProperty("operationContext").GetBoolean());
        }
        catch (Exception e) when (e is System.ServiceModel.CommunicationException or TimeoutException)
        {
            throw new Xunit.Sdk.XunitException(e + "\nthe server's output:\n" + site.Output);
        }
        finally { factory.Abort(); }
        Assert.Equal(200, WcfRequests.SoapProbe(site, "/Tcp.svc").Status);
    }

    [Fact]
    public void A_netTcpBinding_endpoint_is_refused_in_compatibility_mode()
    {
        using var site = new WcfSite(compatibility: true, netTcp: true);
        var refused = WcfRequests.SoapProbe(site, "/Tcp.svc");
        Assert.Equal(500, refused.Status);
        Assert.Contains("Protocols other than HTTP/HTTPS are not supported under ASP.NET compatibility mode.", refused.Text);
    }
}
