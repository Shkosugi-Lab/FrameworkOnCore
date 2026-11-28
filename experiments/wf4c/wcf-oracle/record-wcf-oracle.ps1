# What a WCF service sees on IIS and .NET Framework 4.8 (the oracle of FrameworkOnCore.ServiceModel's ASP.NET
# compatibility mode, custom ServiceHostFactory and OperationContext.Current): the site's folder (site/) as two
# applications of an IIS site of its own, "compat" (aspNetCompatibilityEnabled="true") and "sbs" (side by side: "false"),
# each request's status, the headers the probe's module and operation set, and what the operation saw (its JSON).
# Written to wcf-oracle.golden.json. Needs IIS with WCF's HTTP activation (WCF-HTTP-Activation45), run elevated.
#
#   powershell -ExecutionPolicy Bypass -File record-wcf-oracle.ps1 [-Port 5140] [-Keep]

param([int]$Port = 5140, [switch]$Keep)
$ErrorActionPreference = 'Stop'
Import-Module WebAdministration

$name = 'agent-wcf-oracle'
$root = Join-Path $env:SystemDrive "inetpub\$name"
$site = Join-Path $PSScriptRoot 'site'

if (Test-Path "IIS:\Sites\$name") { Remove-Website -Name $name }
if (Test-Path "IIS:\AppPools\$name") { Remove-WebAppPool -Name $name }
if (Test-Path $root) { Remove-Item $root -Recurse -Force }
foreach ($app in 'compat', 'sbs', 'compat40') {
    $folder = Join-Path $root $app
    New-Item -ItemType Directory -Force $folder | Out-Null
    Copy-Item "$site\*" $folder -Recurse -Force
    # (compat40: no httpRuntime targetFramework, an application of .NET Framework 4.0's behaviors)
    if ($app -eq 'compat40') {
        $config = Join-Path $folder 'Web.config'
        (Get-Content $config -Raw).Replace('<httpRuntime targetFramework="4.8" />', '<httpRuntime />') | Set-Content $config -Encoding utf8
    }
    if ($app -eq 'sbs') {
        $config = Join-Path $folder 'Web.config'
        (Get-Content $config -Raw).Replace('aspNetCompatibilityEnabled="true"', 'aspNetCompatibilityEnabled="false"') | Set-Content $config -Encoding utf8
    }
}
New-WebAppPool -Name $name | Out-Null
Set-ItemProperty "IIS:\AppPools\$name" -Name managedRuntimeVersion -Value 'v4.0'
Set-ItemProperty "IIS:\AppPools\$name" -Name managedPipelineMode -Value 0
New-Item -ItemType Directory -Force (Join-Path $root 'root') | Out-Null
New-Website -Name $name -Port $Port -PhysicalPath (Join-Path $root 'root') -ApplicationPool $name | Out-Null
foreach ($app in 'compat', 'sbs', 'compat40') { New-WebApplication -Site $name -Name $app -PhysicalPath (Join-Path $root $app) -ApplicationPool $name | Out-Null }
& icacls $root /grant "IIS AppPool\${name}:(OI)(CI)RX" /T /Q | Out-Null
Start-Sleep -Seconds 2

Add-Type -AssemblyName System.Net.Http
$handler = New-Object System.Net.Http.HttpClientHandler
$handler.UseCookies = $true
$handler.CookieContainer = New-Object System.Net.CookieContainer
$client = New-Object System.Net.Http.HttpClient($handler)
$client.Timeout = [TimeSpan]::FromSeconds(120)

function Soap([string]$text) {
    "<s:Envelope xmlns:s=`"http://schemas.xmlsoap.org/soap/envelope/`"><s:Body><Probe xmlns=`"http://tempuri.org/`"><text>$text</text></Probe></s:Body></s:Envelope>"
}

$results = [ordered]@{}
function Send([string]$key, [string]$method, [string]$path, [string]$body = $null, [string]$contentType = $null, [hashtable]$headers = @{}) {
    $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($method), "http://localhost:$Port$path")
    foreach ($h in $headers.Keys) { $request.Headers.TryAddWithoutValidation($h, $headers[$h]) | Out-Null }
    if ($body -ne $null -and $body -ne '') {
        $request.Content = New-Object System.Net.Http.StringContent($body, [Text.Encoding]::UTF8)
        $request.Content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse($contentType)
    }
    $response = $client.SendAsync($request).GetAwaiter().GetResult()
    $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    $seen = [ordered]@{ status = [int]$response.StatusCode }
    foreach ($h in 'X-Begin', 'X-End', 'X-Op', 'X-OpProperty', 'X-Factory', 'X-Handler', 'X-Session', 'Set-Cookie', 'Content-Type') {
        $values = $null
        if ($response.Headers.TryGetValues($h, [ref]$values) -or $response.Content.Headers.TryGetValues($h, [ref]$values)) { $seen[$h] = ($values -join ', ') }
    }
    $json = $null
    $trimmed = $text.Trim()
    if ($trimmed.StartsWith('{')) { try { $json = $trimmed | ConvertFrom-Json } catch { } }
    elseif ($trimmed -match '<ProbeResult>(.*)</ProbeResult>') { try { $json = [System.Net.WebUtility]::HtmlDecode($Matches[1]) | ConvertFrom-Json } catch { } }
    if ($json -ne $null) { $seen['body'] = $json } else { $seen['text'] = if ($text.Length -gt 600) { $text.Substring(0, 600) } else { $text } }
    $results[$key] = $seen
    Write-Host "$key $($seen.status)"
}

foreach ($app in 'compat', 'sbs') {
    $user = @{ 'X-User' = 'alice'; 'X-Custom' = 'c' }
    Send "$app.rest.get" GET "/$app/Rest.svc/probe?q=1" -headers $user
    Send "$app.rest.get.again" GET "/$app/Rest.svc/probe?q=2" -headers $user
    Send "$app.rest.post" POST "/$app/Rest.svc/post" 'hello' 'application/octet-stream' $user
    Send "$app.soap" POST "/$app/Soap.svc" (Soap 'hi') 'text/xml; charset=utf-8' (@{ SOAPAction = '"http://tempuri.org/ISoap/Probe"'; 'X-User' = 'alice'; 'X-Custom' = 'c' })
    Send "$app.noAttribute" GET "/$app/NoAttribute.svc/probe?q=1"
    Send "$app.notAllowed" GET "/$app/NotAllowed.svc/probe?q=1"
    Send "$app.required" GET "/$app/Required.svc/probe?q=1"
    Send "$app.factory.soap" POST "/$app/Made.svc" (Soap 'hi') 'text/xml; charset=utf-8' (@{ SOAPAction = '"http://tempuri.org/ISoap/Probe"' })
    Send "$app.factory.soap.again" POST "/$app/Made.svc" (Soap 'hi') 'text/xml; charset=utf-8' (@{ SOAPAction = '"http://tempuri.org/ISoap/Probe"' })
    Send "$app.codeEndpoint.rest" GET "/$app/CodeEndpoint.svc/rest/probe?q=1"
    Send "$app.codeEndpoint.default" POST "/$app/CodeEndpoint.svc" (Soap 'hi') 'text/xml; charset=utf-8' (@{ SOAPAction = '"http://tempuri.org/ISoap/Probe"' })
}

Send 'compat40.noAttribute' GET '/compat40/NoAttribute.svc/probe?q=1'
Send 'compat40.allowed' GET '/compat40/Rest.svc/probe?q=1'

# (the machine's name, which WCF's addresses have, left out)
$json = $results | ConvertTo-Json -Depth 6
$json = [regex]::Replace($json, [regex]::Escape([Environment]::MachineName), '{machine}', 'IgnoreCase')
$json | Set-Content (Join-Path $PSScriptRoot 'wcf-oracle.golden.json') -Encoding utf8

if (-not $Keep) {
    Remove-Website -Name $name
    Remove-WebAppPool -Name $name
    Remove-Item $root -Recurse -Force
}
