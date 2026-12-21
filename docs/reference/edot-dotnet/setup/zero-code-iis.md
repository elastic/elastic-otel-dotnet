---
navigation_title: Zero code on IIS
description: Tutorial for instrumenting an ASP.NET Core MVC application hosted in IIS with EDOT .NET zero-code instrumentation and sending the data through Elastic Agent in OTel mode.
applies_to:
  stack:
  serverless:
    observability:
  product:
    edot_dotnet: ga
products:
  - id: cloud-serverless
  - id: observability
  - id: edot-sdk

---

# Tutorial: Instrument an ASP.NET Core application on IIS with EDOT .NET

In this tutorial you instrument an ASP.NET Core MVC application hosted in Internet Information Services (IIS) with {{edot}} .NET zero-code instrumentation. You don't change the application code. The telemetry goes to Elastic Agent running in OTel mode on the same server, and from there to Elastic Observability. You then use the data to find a slow product and a failing product in the sample shop.

```text
Browser / traffic script → IIS (w3wp.exe + EDOT .NET profiler) → Elastic Agent (OTel mode, localhost:4318) → Elastic Observability
```

## Before you begin

You need:

* A Windows Server (2022 or later) or Windows 11 machine where you have administrator rights. Run all commands in an elevated PowerShell window.
* An {{ecloud}} Observability deployment or serverless project, with the [{{motlp}}](opentelemetry://reference/motlp.md) endpoint URL and an API key that can write to it. Refer to [Find your endpoint and create an API key](docs-content://solutions/observability/get-started/opentelemetry/quickstart/ech/hosts_vms.md).
* The sample application from `<APP-REPO-URL>`. It's an ASP.NET Core MVC shop for .NET 10 that has no OpenTelemetry packages or code.
* To build the sample: the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on any machine.

## Step 1: Install IIS and the Hosting Bundle

Install the IIS role:

```powershell
Install-WindowsFeature -Name Web-Server -IncludeManagementTools
```

On Windows 11, turn on **Internet Information Services** in **Turn Windows features on or off** instead.

Download the .NET 10 **Hosting Bundle** from the [.NET download page](https://dotnet.microsoft.com/download/dotnet/10.0), then install it and restart IIS:

```powershell
.\dotnet-hosting-10.0.x-win.exe /install /quiet /norestart
iisreset
```

Replace `10.0.x` with the version you downloaded. The Hosting Bundle installs the ASP.NET Core Module that lets IIS host .NET applications.

Check that IIS loaded the module. In an elevated PowerShell:

```powershell
Import-Module WebAdministration
Get-WebGlobalModule -Name AspNetCoreModuleV2
```

One row is printed. `Image` shows `%ProgramFiles%` unexpanded and may wrap onto a second line:

```text
Name                     Image
----                     -----
AspNetCoreModuleV2       %ProgramFiles%\IIS\Asp.Net Core
                         Module\V2\aspnetcorev2.dll
```

If nothing is printed, the Hosting Bundle was installed before IIS or did not install. Run the installer again, run `iisreset`, and repeat the check.

## Step 2: Run Elastic Agent in OTel mode

1. Download the Windows zip from [Download Elastic Agent](elastic-agent://reference/edot-collector/download.md) and extract it to `C:\elastic-agent`. The zip creates a subfolder named after the version, for example `C:\elastic-agent\elastic-agent-9.6.0-windows-x86_64`.
2. Get your [Managed OTLP endpoint](docs-content://reference/managed-inputs/managed-otlp-endpoint.md) and an API key by following [Find your endpoint and create an API key](docs-content://solutions/observability/get-started/opentelemetry/quickstart/ech/hosts_vms.md#manual-installation). The sample configuration sends data with the OTLP gRPC exporter, whose [`endpoint` setting](https://github.com/open-telemetry/opentelemetry-collector/blob/main/exporter/otlpexporter/README.md) takes the form `host:port`. If the endpoint you copied has no port, add `:443`, for example `https://my-deployment.ingest.us-east-1.aws.elastic.cloud:443`. Without a port, Elastic Agent refuses to start with `missing port in address`.
3. Open PowerShell in the extracted folder and create `otel.yml`. Set your own values on the first two lines. The script stops if they still hold the placeholders or if the endpoint has no port:

   ```powershell
   cd C:\elastic-agent\elastic-agent-9.6.0-windows-x86_64   # use your folder name
   $endpoint = "https://YOUR-ENDPOINT:443"
   $apiKey   = "YOUR-API-KEY"

   if ($endpoint -match "YOUR-|<" -or $apiKey -match "YOUR-|<") { throw "Set `$endpoint and `$apiKey first." }
   if ($endpoint -notmatch ":\d+/?$") { throw "The endpoint needs a port, for example :443." }

   Copy-Item .\otel_samples\managed_otlp\logs_metrics_traces.yml .\otel.yml -Force
   New-Item -ItemType Directory -Force -Path .\data\otelcol | Out-Null

   $content = Get-Content .\otel.yml
   $content = $content -replace '\${env:STORAGE_DIR}', "$PWD\data\otelcol"
   $content = $content -replace '\${env:ELASTIC_OTLP_ENDPOINT}', $endpoint
   $content = $content -replace '\${env:ELASTIC_API_KEY}', $apiKey
   $content | Set-Content .\otel.yml
   ```

4. Start Elastic Agent in a separate PowerShell window, in the same folder, and leave it running:

   ```powershell
   .\elastic-agent.exe otel --config otel.yml
   ```

By default the agent listens for OTLP data on ports 4317 (gRPC) and 4318 (HTTP). To check, run this from another PowerShell window:

```powershell
Test-NetConnection localhost -Port 4318
```

`TcpTestSucceeded : True` for `RemoteAddress : 127.0.0.1` means the agent is listening. A `WARNING: TCP connect to (::1 : 4318) failed` line above it is expected, because the agent listens on IPv4 only.

## Step 3: Deploy the sample application

1. On a machine with the .NET SDK, publish the application:

   ```powershell
   dotnet publish src\IisOtelDemo -c Release -o publish
   ```

2. Copy the `publish` folder to the server as `C:\inetpub\IisOtelDemo`.
3. Create an application pool and a site. ASP.NET Core applications need an application pool with **No Managed Code**:

   ```powershell
   Import-Module WebAdministration

   New-WebAppPool -Name IisOtelDemoPool
   Set-ItemProperty IIS:\AppPools\IisOtelDemoPool -Name managedRuntimeVersion -Value ""

   Remove-Website -Name "Default Web Site" -ErrorAction SilentlyContinue
   New-Website -Name IisOtelDemo -PhysicalPath C:\inetpub\IisOtelDemo -ApplicationPool IisOtelDemoPool -Port 8080
   ```

4. Check that the site works before you instrument it:

   ```powershell
   Invoke-WebRequest http://localhost:8080/ -UseBasicParsing
   ```

   The output starts with `StatusCode        : 200` and `StatusDescription : OK`. A `500.19` or `500.0` error means the Hosting Bundle is missing or was installed before IIS. Go back to step 1.

   :::{image} images/iis-otel-demo-home.png
   :alt: The sample application home page at localhost:8080
   :screenshot:
   :::

5. Check that the application pool has no managed runtime and the site is running:

   ```powershell
   (Get-ItemProperty IIS:\AppPools\IisOtelDemoPool).managedRuntimeVersion
   (Get-Website -Name IisOtelDemo).State
   ```

   The first command prints an empty line. The second prints `Started`.

:::{important}
If the application pool isn't set to **No Managed Code**, the profiler doesn't rewrite any code and the application produces no telemetry.
:::

## Step 4: Install EDOT .NET and register it for IIS

Download the PowerShell module and the Windows archive from the same release, install the EDOT .NET files from the local archive, and register the instrumentation for IIS:

```powershell
$version = "1.8.0"   # use the latest release version
$base = "https://github.com/elastic/elastic-otel-dotnet/releases/download/$version"
$module_path = Join-Path $env:temp "Elastic.OpenTelemetry.DotNet.psm1"
$zip_path = Join-Path $env:temp "elastic-dotnet-instrumentation-windows.zip"

Invoke-WebRequest -Uri "$base/Elastic.OpenTelemetry.DotNet.psm1" -OutFile $module_path -UseBasicParsing
Invoke-WebRequest -Uri "$base/elastic-dotnet-instrumentation-windows.zip" -OutFile $zip_path -UseBasicParsing
Import-Module $module_path

Install-OpenTelemetryCore -LocalPath $zip_path
Register-OpenTelemetryForIIS
```

:::{note}
The 1.8.0 module builds its download URL with a `v` prefix (`.../releases/download/v1.8.0/...`), but the release tag is `1.8.0`, so `Install-OpenTelemetryCore` without `-LocalPath` fails with `Invoke-WebRequest : Not Found`. Downloading the archive yourself and passing `-LocalPath` avoids the problem.
:::

Check the installation:

```powershell
[Environment]::GetEnvironmentVariable("OTEL_DOTNET_AUTO_INSTALL_DIR", "Machine")
Test-Path "$env:ProgramFiles\OpenTelemetry .NET AutoInstrumentation\net\OpenTelemetry.AutoInstrumentation.dll"
Get-OpenTelemetryInstallVersion
```

The first command prints `C:\Program Files\OpenTelemetry .NET AutoInstrumentation`. The second prints `True`. The third prints the version of the bundled upstream OpenTelemetry .NET Automatic Instrumentation, not the EDOT .NET version. For EDOT .NET 1.8.0 it prints `v1.20.0`.

`Register-OpenTelemetryForIIS` sets the environment variables that turn on the profiler for the IIS services (`W3SVC` and `WAS`), including the variable that loads the EDOT .NET plugin, and then restarts IIS. Add `-NoReset` to skip the restart. For the list of variables, refer to [Configure zero-code instrumentation manually](/reference/edot-dotnet/setup/zero-code-manual.md).

## Step 5: Configure the application

Set the service name, the OTLP endpoint, and the names of the application's own `ActivitySource` and `Meter` on the application pool. Application pool variables survive redeployments, unlike `web.config`, which `dotnet publish` overwrites.

```powershell
$vars = @{
    OTEL_SERVICE_NAME                           = "iis-otel-demo"
    OTEL_RESOURCE_ATTRIBUTES                    = "deployment.environment=lab,service.version=1.0.0"
    OTEL_EXPORTER_OTLP_ENDPOINT                 = "http://localhost:4318"
    OTEL_DOTNET_AUTO_TRACES_ADDITIONAL_SOURCES  = "IisOtelDemo"
    OTEL_DOTNET_AUTO_METRICS_ADDITIONAL_SOURCES = "IisOtelDemo"
}

foreach ($name in $vars.Keys) {
    Add-WebConfigurationProperty -PSPath MACHINE/WEBROOT/APPHOST `
        -Filter "system.applicationHost/applicationPools/add[@name='IisOtelDemoPool']/environmentVariables" `
        -Name "." -Value @{ name = $name; value = $vars[$name] }
}

Restart-WebAppPool -Name IisOtelDemoPool
```

The sample application creates an `ActivitySource` and a `Meter` named `IisOtelDemo` with types that ship in .NET. Listing that name in the `ADDITIONAL_SOURCES` variables is what adds those custom spans and metrics to the exported data.

## Step 6: Generate traffic

Run the traffic script from the sample repository. It sends a mix of page views and checkouts for five minutes:

```powershell
.\scripts\Generate-Traffic.ps1 -BaseUrl http://localhost:8080 -DurationSeconds 300 -RequestsPerSecond 2
```

## Step 7: Check that EDOT .NET is loaded

In Kibana, open **Observability** > **Applications** > **Service inventory**. The `iis-otel-demo` service appears after a minute or two.

:::{image} images/iis-otel-demo-service-inventory.png
:alt: The Service inventory page listing the iis-otel-demo service
:screenshot:
:::

To confirm that the {{edot}} plugin is loaded and not just the upstream instrumentation, check the resource attributes of the exported data:

1. Open **Discover**.
2. Switch to **ES|QL** mode with the toggle in the top bar. This mode needs no data view.
3. Run this query. The Managed OTLP Endpoint stores traces in the `traces-generic.otel-default` data stream by default:

   ```esql
   FROM traces-generic.otel-default
   | WHERE resource.attributes.service.name == "iis-otel-demo"
   | KEEP @timestamp, resource.attributes.telemetry.distro.name
   | SORT @timestamp DESC
   | LIMIT 5
   ```

   :::{image} images/iis-otel-demo-discover-distro-name.png
   :alt: Discover in ES|QL mode showing elastic in the telemetry.distro.name column
   :screenshot:
   :::

`resource.attributes.telemetry.distro.name` is `elastic` when the plugin is loaded, and `opentelemetry-dotnet-instrumentation` when it isn't. Refer to [Verify that EDOT .NET is loaded](/reference/edot-dotnet/setup/zero-code-manual.md#verify-that-edot-net-is-loaded).

## Step 8: Find the slow and failing checkouts

Open the `iis-otel-demo` service and look at the checkout requests.

1. On the **Transactions** tab, select the `POST Orders/Checkout` transaction. The failed transaction rate is a few percent, and the average latency is low because most checkouts are fast.

   :::{image} images/iis-otel-demo-transactions.png
   :alt: The Transactions list with the five transaction names
   :screenshot:
   :::
2. In the **Latency distribution** chart, click and drag across the bars on the far right (the slowest requests, around three seconds). A **Selection** chip with the duration range appears at the top right of the chart, and the **Trace sample** panel below it updates to show only those requests. The waterfall shows the incoming `POST Orders/Checkout` request, the custom `ProcessCheckout` span, the outgoing HTTP call, and the inventory request that handles it. The inventory request takes almost all of the time. Select the outgoing `GET` span to see its URL, which ends with `SKU-4242`. Use the arrows next to **Trace sample** to move between the samples in the selection.

   :::{image} images/iis-otel-demo-slow-trace.png
   :alt: The Latency distribution with the slowest requests selected and a trace of about 3 seconds
   :screenshot:
   :::
3. Go back to the service and open the **Errors** tab. The **Errors from logs** section lists an `InvalidOperationException` with the message `Stock record missing for SKU-0000`, one row for each failed checkout. Kibana notes that these are OpenTelemetry exception logs, so they aren't grouped as APM errors.

   :::{image} images/iis-otel-demo-errors.png
   :alt: The Errors tab listing InvalidOperationException under Errors from logs
   :screenshot:
   :::
4. To open a failed checkout, go back to the **Latency distribution** chart. The red bars are failed transactions. Click and drag across a bar that has red in it, for example around 30 ms. In the **Trace sample** panel, use the arrows to find a sample with a `500 Internal Server Error` status and a red `1 Error` badge. The waterfall marks the failed spans with a `failure` badge. The failed inventory request, `GET api/inventory/{sku}`, has a **View error** link.

   :::{image} images/iis-otel-demo-failed-trace.png
   :alt: A failed checkout trace with a 500 status, a 1 Error badge and a View error link
   :screenshot:
   :::

You found two problems without touching the application: the inventory lookup for `SKU-4242` is slow, and the one for `SKU-0000` throws. The custom `ProcessCheckout` span and the `demo.checkouts` counter from the application's own `ActivitySource` and `Meter` appear next to the data that the profiler collected.

## Troubleshooting

* **No service in Kibana.** Check that the application pool is set to **No Managed Code**, that IIS restarted after you registered the instrumentation, and that Elastic Agent is running and listening on port 4318.
* **`telemetry.distro.name` is `opentelemetry-dotnet-instrumentation`.** The `OTEL_DOTNET_AUTO_PLUGINS` variable is missing from the `W3SVC` and `WAS` services. Run `Register-OpenTelemetryForIIS` again.
* **Custom spans or the `demo.checkouts` metric are missing.** Check that the two `ADDITIONAL_SOURCES` variables are set to `IisOtelDemo` on the application pool, then restart the pool.
* **You need the profiler and EDOT logs.** Add `OTEL_DOTNET_AUTO_LOG_DIRECTORY` and `OTEL_LOG_LEVEL=debug` to the application pool, using a folder the pool identity can write to. Refer to [Configure the EDOT .NET SDK](/reference/edot-dotnet/configuration.md).

To remove the instrumentation, run `Unregister-OpenTelemetryForIIS` and `Uninstall-OpenTelemetryCore`.

## Next steps

* [Using profiler-based zero-code instrumentation](/reference/edot-dotnet/setup/zero-code.md)
* [Configure zero-code instrumentation manually](/reference/edot-dotnet/setup/zero-code-manual.md)
* [Configure the EDOT .NET SDK](/reference/edot-dotnet/configuration.md)
* [Instrument an ASP.NET application deployed on IIS](https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation/blob/main/docs/iis-instrumentation.md) in the upstream documentation
