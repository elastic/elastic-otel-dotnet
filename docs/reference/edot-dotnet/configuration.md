---
navigation_title: Configuration
description: Configure the Elastic Distribution of OpenTelemetry .NET (EDOT .NET) to send data to Elastic.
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

# Configure the EDOT .NET SDK

Configure the {{edot}} .NET (EDOT .NET) to send data to Elastic.

## Configuration methods

Configure the OpenTelemetry SDK using the mechanisms listed in the [OpenTelemetry documentation](https://opentelemetry.io/docs/languages/net/automatic/configuration/),
including:

* Setting [environment variables](#environment-variables).
* Using the [`IConfiguration` integration](#iconfiguration-integration).
* [Manually configuring](#manual-configuration) EDOT .NET.
* [Central configuration](#central-configuration).

Configuration options set manually in code take precedence over environment variables, and environment variables take precedence over configuration options set using the `IConfiguration` system. Central configuration is evaluated last and takes precedence over all other
configuration sources.

### Environment variables

You can configure EDOT .NET using environment variables. This is a cross-platform way to configure EDOT .NET and is especially useful in containerized environments.

Environment variables are read at startup and can be used to configure EDOT .NET. For details of the various EDOT-specific options available and their corresponding environment variable names, see [Configuration options](#configuration-options).

All OpenTelemetry environment variables from the contrib SDK may also be used to configure the SDK behavior for features such as resources, samples and exporters.

### IConfiguration integration

In applications that use the [".NET generic host"](https://learn.microsoft.com/dotnet/core/extensions/generic-host), such as [ASP.NET Core](https://learn.microsoft.com/aspnet/core/introduction-to-aspnet-core) and [worker services](https://learn.microsoft.com/dotnet/core/extensions/workers), EDOT .NET can be configured using the `IConfiguration` integration.

When using an `IHostApplicationBuilder` in modern ASP.NET Core applications, the `AddElasticOpenTelemetry` extension method turns on EDOT .NET and configuration from `IHostApplicationBuilder.Configuration` is passed in automatically. For example:

```csharp
var builder = WebApplication.CreateBuilder(args);
// Configuration is automatically bound and can be provided
// via the `appsettings.json` file.
builder.AddElasticOpenTelemetry();
```

By default, at this stage the configuration is populated from the default configuration sources, including the `appsettings.json` file(s) and command-line arguments. You can use these sources to define the configuration for the {{edot}} .NET.

For example, you can define the configuration for the {{edot}} .NET in the `appsettings.json` file:

```json
{
  "Elastic": {
    "OpenTelemetry": {
      "LogDirectory": "C:\\Logs"
    }
  }
}
```

:::{note}
This example sets the file log directory to `C:\Logs` which activates diagnostic file logging.
:::

Configuration parsed from the `Elastic:OpenTelemetry` section of the `IConfiguration` instance is bound to the `ElasticOpenTelemetryOptions` instance used to configure EDOT .NET.

In situations where the application might not depend on the hosting APIs, but uses the dependency injection APIs instead, an `IConfiguration` instance can be passed in manually. This is usually the case with console applications. For example:

```csharp
var configuration = new ConfigurationBuilder()
    .AddInMemoryCollection(new Dictionary<string, string?>()
    {
        ["Elastic:OpenTelemetry:LogDirectory"] = "C:\\Logs"
    })
    .Build();

var services = new ServiceCollection();
services.AddElasticOpenTelemetry(configuration);
```

To learn more about the Microsoft configuration system, see [Configuration in ASP.NET Core](https://learn.microsoft.com/aspnet/core/fundamentals/configuration).

### Manual configuration

In all other scenarios, you can configure EDOT .NET manually in code.

Create an instance of `ElasticOpenTelemetryOptions` and pass it to an overload of the `WithElasticDefaults` extension methods available on the `IHostApplicationBuilder`, the `IServiceCollection` and the specific signal providers such as `TracerProviderBuilder`.

For example, in traditional console applications, you can configure the {{edot}} .NET like this:

```csharp
using OpenTelemetry;
using Elastic.OpenTelemetry;

// Create an instance of `ElasticOpenTelemetryOptions`.
var options = new ElasticOpenTelemetryOptions
{
  // This example sets the file log directory to `C:\Logs`
  // which enables diagnostic file logging.
  FileLogDirectory = "C:\\Logs"
};

// Pass the `ElasticOpenTelemetryOptions` instance to the
// `WithElasticDefaults` extension method for the `IOpenTelemetryBuilder`
//  to configure EDOT .NET.
using var sdk = OpenTelemetrySdk.Create(builder => builder
  .WithElasticDefaults(options));
```

## Configuration options

Because the {{edot}} .NET (EDOT .NET) is an extension of the [OpenTelemetry .NET SDK](https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation), it supports both:

* General OpenTelemetry SDK configuration options
* Elastic-specific configuration options that are only available when using EDOT .NET

### OpenTelemetry SDK configuration options

EDOT .NET supports all configuration options listed in the [OpenTelemetry General SDK Configuration documentation](https://opentelemetry.io/docs/languages/sdk-configuration/general/).

### Elastic-specific configuration options

EDOT .NET supports the following Elastic-specific options.

#### `LogDirectory`

* Type: String
* Default: `string.Empty`

A string specifying the output directory where the {{edot}} .NET writes diagnostic log files. When not provided, no file logging occurs. Each new .NET process creates a new log file in the specified directory.

| Configuration method | Key |
|---|---|
| Environment variable | `OTEL_DOTNET_AUTO_LOG_DIRECTORY` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:LogDirectory` |

#### `LogLevel`

* Type: String
* Default: `Warning`

Sets the logging level for EDOT .NET. Valid options are `Critical`, `Error`, `Warning`, `Information`, `Debug`, `Trace`, and `None`. `None` disables the logging.

When using `IConfiguration` and `Elastic:OpenTelemetry:LogLevel` is not set, EDOT .NET falls back to the standard .NET `Logging:LogLevel` section, using `Logging:LogLevel:Elastic.OpenTelemetry` if present, otherwise `Logging:LogLevel:Default`.

| Configuration method | Key |
|---|---|
| Environment variable | `OTEL_LOG_LEVEL` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:LogLevel` |

#### `LogTargets`

* Type: String
* Default: Depends on the environment (see below)

A comma-separated list of targets for log output. When global logging is not configured (a log directory or target is not specified) this defaults to `none`. When the instrumented application is running within a container, this defaults to direct logs to `stdout`. Otherwise defaults to `file`.

Valid options are `file`, `stdout` and `none`. `None` disables the logging.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_LOG_TARGETS` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:LogTargets` |

#### `SkipOtlpExporter`

* Type: Bool
* Default: `false`

Allows EDOT .NET to be used with its defaults, but without enabling the export of telemetry data to
an OTLP endpoint. This can be useful when you want to test applications without sending telemetry data.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_SKIP_OTLP_EXPORTER` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:SkipOtlpExporter` |

#### `SkipInstrumentationAssemblyScanning`

* Type: Bool
* Default: `false`

Allows EDOT .NET to be used without the instrumentation assembly scanning feature turned on. This prevents the automatic registration of instrumentation from referenced [OpenTelemetry contrib](https://github.com/open-telemetry/opentelemetry-dotnet-contrib) instrumentation packages.

For custom instrumentation selection in the NuGet installation, set this option to `true` and register the instrumentation you need explicitly. This doesn't turn off the native activity source and meter subscriptions or the built-in resource detectors in EDOT. It also prevents registration of resource detectors discovered through assembly scanning.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_SKIP_ASSEMBLY_SCANNING` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:SkipInstrumentationAssemblyScanning` |

#### `OpAmpEndpoint`

* Type: String
* Default: `string.Empty`

The OpAMP server endpoint used for [central configuration](#central-configuration). When set, EDOT .NET connects to the specified endpoint to receive remote configuration updates. Setting this option also requires a service name. EDOT .NET resolves the service name from `OTEL_SERVICE_NAME` first; if that is not set, it falls back to the `service.name` key within `OTEL_RESOURCE_ATTRIBUTES`. If neither is configured, central configuration is silently deactivated.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_OPAMP_ENDPOINT` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:OpAmpEndpoint` |

#### `OpAmpHeaders`

* Type: String
* Default: `string.Empty`

A comma-separated list of HTTP headers in `Key=Value` format to include in requests to the OpAMP server. Use this to pass authentication credentials required by the OpAMP server.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_OPAMP_HEADERS` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:OpAmpHeaders` |

### HTTP header capture

EDOT .NET can add selected HTTP request and response headers to traces of incoming requests. **No headers are captured by default.** Choose the header names you want to record.

This works with ASP.NET Core on .NET 10 or later and ASP.NET on .NET Framework 4.6.2 or later, using either the NuGet package or zero-code installation. HTTP server instrumentation must also be enabled. For native AOT applications, register ASP.NET Core instrumentation explicitly.

:::{important}
Only capture headers whose values are safe to store. EDOT .NET does not hide sensitive values or filter out headers such as `Authorization` or `Cookie`. If you need redaction, apply it in your application or the Collector before storing the data.
:::

Use exact header names, such as `X-Request-Id`. Names are case-insensitive. Wildcards are not supported, and invalid header names are ignored.

#### `HttpServer.CaptureRequestHeaders`

The request headers to capture. Defaults to none.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:HttpServer:CaptureRequestHeaders` |
| Options | `ElasticOpenTelemetryOptions.HttpServer.CaptureRequestHeaders` |

#### `HttpServer.CaptureResponseHeaders`

The response headers to capture. Defaults to none.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:HttpServer:CaptureResponseHeaders` |
| Options | `ElasticOpenTelemetryOptions.HttpServer.CaptureResponseHeaders` |

#### Setting the header lists

Use comma-separated header names in environment variables:

```sh
export ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS="X-Request-Id,Accept"
export ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS="Content-Type"
```

In `appsettings.json`, use an array or a comma-separated string:

```json
{
  "Elastic": {
    "OpenTelemetry": {
      "HttpServer": {
        "CaptureRequestHeaders": [ "X-Request-Id", "Accept" ],
        "CaptureResponseHeaders": "Content-Type"
      }
    }
  }
}
```

Or configure the lists in code:

```csharp
var options = new ElasticOpenTelemetryOptions
{
  HttpServer = new()
  {
    CaptureRequestHeaders = ["X-Request-Id", "Accept"],
    CaptureResponseHeaders = ["Content-Type"]
  }
};

builder.AddElasticOpenTelemetry(options);
```

Settings in code override environment variables, which override `IConfiguration`. Each list replaces the previous list rather than adding to it.

To turn capture off, use an empty list in code or set the environment variable to `,`. An empty environment variable is treated as not set.

:::{note}
If you set these lists in multiple .NET configuration sources, use comma-separated strings consistently. Arrays can retain entries from another source. Alternatively, override the list using an environment variable or code.
:::

#### Captured data and limitations

Request headers appear on the server span as `http.request.header.<name>` and response headers as `http.response.header.<name>`. Names are lower-case, for example `http.request.header.x-request-id`. Values are string arrays as supplied by the web framework. IIS can combine repeated values into one comma-separated string. Missing headers are omitted, and existing span attributes are not overwritten.

* Captured headers cannot be used in sampling rules because they are added after the sampling decision.
* Response trailers are not captured.
* On ASP.NET (.NET Framework), response header capture requires IIS integrated pipeline mode.
* If you customize the `EnrichWithHttpRequest` or `EnrichWithHttpResponse` callbacks after configuring EDOT .NET, call the previous callback to preserve header capture. Custom callbacks should handle expected failures without throwing.
* With zero-code instrumentation, avoid configuring the same header through both Elastic and OpenTelemetry header capture settings. OpenTelemetry's value takes precedence.
* Header capture settings cannot yet be managed through central configuration.

### HTTP request body capture

EDOT .NET can record the body of incoming server HTTP requests as the `http.request.body.content` attribute on the server span, for ASP.NET Core and ASP.NET (.NET Framework), in both the NuGet and the zero-code (profiler) installation. Capture is off by default.

Request body capture requires .NET 10 or later, or .NET Framework 4.6.2 or later. The option names and capture rules follow the cross-EDOT specification for HTTP request body capture, except for the ASP.NET (.NET Framework) side effects described below.

:::{important}
Captured body text is exported without redaction. Request bodies often hold personal data, credentials and tokens. Only turn capture on where the captured content is safe to store, and apply any redaction you require before export or storage. Changing the application's parsed body does not redact bytes that EDOT .NET has already captured. Form bodies (`application/x-www-form-urlencoded`) are not captured by default. When you add a pattern that matches them, form content, including fields such as passwords, can be captured as raw text, and EDOT .NET logs a warning.
:::

What is captured:

* EDOT .NET captures a prefix of up to `CaptureBody.MaxSize` bytes. On ASP.NET Core it observes reads through the request stream without reading ahead itself; application readers and pipes can read ahead. On ASP.NET (.NET Framework) it rereads the available buffered body at request end, which can include bytes the application did not consume. A body the application never reads is not captured.
* The body is decoded with the `charset` of the `Content-Type` header, or UTF-8 when there is none. UTF-8 and ISO-8859-1 are always supported, as are the other encodings available to the runtime (UTF-16, UTF-32 and US-ASCII on .NET 10 and later). Decoding is strict: the captured text ends before the first byte sequence that is not valid in the charset, and no replacement characters are added. When the body is truncated at `MaxSize`, a character cut by the truncation is dropped, so the captured text can be shorter than `MaxSize` bytes.
* Only requests whose media type matches `CaptureBody.HttpMediaTypes` are captured. `multipart/*` bodies are never captured. A body with a `Content-Encoding` other than `identity`, such as a compressed body, is not captured. A request with a missing or invalid `Content-Type`, an unsupported charset or an empty body is not captured.
* The body is captured only on spans that are recording. Requests that are sampled out are not buffered.
* EDOT .NET never overwrites an attribute that is already present on the span.

Requirements and limitations:

* The body is added when the request ends, so it is not available to samplers.
* Capturing bodies does not register server instrumentation. Your application must still trace incoming requests, as for [HTTP header capture](#http-header-capture). As for header capture, if you customize the `EnrichWithHttpRequest` or `EnrichWithHttpResponse` callbacks after configuring EDOT .NET, call the previous callback to preserve body capture.
* ASP.NET Core: EDOT .NET wraps the request body stream when the request starts and keeps a copy of the first bytes read through it. Bytes read ahead by readers or by the request pipe are captured too, so a capture can include bytes the application did not process. Applications that call `EnableBuffering` are supported: the bytes are captured on the first read. The buffer is rented from the shared array pool and returned, cleared, when the response completes. Request decompression is not supported: compressed bodies are skipped.
* ASP.NET (.NET Framework): EDOT .NET reads the available buffered prefix when the request ends, after the application has accessed `Request.InputStream` or `Request.Form` (as MVC model binding does), or when System.Web has persisted content read through `GetBufferedInputStream`. Persisted content can be partial, including after a buffered stream was disposed or failed. A body read with `GetBufferlessInputStream`, or never read, is not captured. EDOT .NET restores the stream position after its read and does not close the stream.

:::{important}
ASP.NET (.NET Framework) capture is best effort and deviates from the cross-EDOT rule that capture must not cause application side effects. Obtaining `InputStream` at request end can retry an earlier failed body load or execute an installed request filter. `CaptureBody.MaxSize` bounds EDOT .NET's subsequent copy, not the I/O, allocations or CPU used by that System.Web getter or filter. ASP.NET Core capture does not perform this extra read.
:::

The central configuration keys `capture_body_enabled`, `capture_body_scopes`, `capture_body_max_size` and `capture_body_http_media_types` are reserved for these settings but are not yet applied by central configuration.

#### `CaptureBody.Enabled`

* Type: Boolean (`true` or `false`)
* Default: `false`

Turns request body capture on. Only `true` and `false` are accepted, in any letter case. Any other value, including `1` and `0`, is ignored with a warning, as if the setting were not set.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_CAPTURE_BODY_ENABLED` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:CaptureBody:Enabled` |
| Options | `ElasticOpenTelemetryOptions.CaptureBody.Enabled` |

#### `CaptureBody.Scopes`

* Type: List of scope patterns
* Default: `http.server.request`

The kinds of body to capture. EDOT .NET supports one scope, `http.server.request`, the body of incoming HTTP requests. Patterns can use the `*` and `?` wildcards and are case-sensitive, so `http.*` and `*` also select it. An explicit empty list turns capture off; JSON `[]` is treated as not set instead, as explained under [Setting the body capture options](#setting-the-body-capture-options).

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_CAPTURE_BODY_SCOPES` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:CaptureBody:Scopes` |
| Options | `ElasticOpenTelemetryOptions.CaptureBody.Scopes` |

#### `CaptureBody.MaxSize`

* Type: Integer (bytes)
* Default: `1024`

The maximum number of body bytes captured, before decoding. The value must be 1 or more. A zero, negative or unparseable value is ignored with a warning, as if the setting were not set; it does not turn capture off. Use `CaptureBody.Enabled` for that. The limit applies to the captured bytes, not to the decoded text or to the memory used while capturing, and backends and exporters can apply their own attribute length limits.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:CaptureBody:MaxSize` |
| Options | `ElasticOpenTelemetryOptions.CaptureBody.MaxSize` |

#### `CaptureBody.HttpMediaTypes`

* Type: List of media type patterns
* Default: `text/*`, `*/json`, `*+json`, `*/xml`, `*+xml`, `*/yaml`, `*+yaml`

The media types of the bodies to capture, matched against the media type of the `Content-Type` header without its parameters. Patterns can use the `*` and `?` wildcards and are matched case-insensitively. There is no implicit structured-suffix matching: `application/json` matches only `application/json`, and `*+json` matches `application/problem+json`. Patterns that can never match a media type are ignored with a warning: patterns with parameters (`;`), spaces or non-ASCII characters, patterns without a `/` or wildcard, and patterns that only match `multipart/*`. An explicit empty list turns capture off; JSON `[]` is treated as not set instead.

| Configuration method | Key |
|---|---|
| Environment variable | `ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES` |
| `IConfiguration` integration | `Elastic:OpenTelemetry:CaptureBody:HttpMediaTypes` |
| Options | `ElasticOpenTelemetryOptions.CaptureBody.HttpMediaTypes` |

#### Setting the body capture options

Environment variables take comma-separated lists. As for the header lists, an empty value is treated as not set, and `,` sets an empty list:

```sh
export ELASTIC_OTEL_CAPTURE_BODY_ENABLED=true
export ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE=4096
export ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES="application/json,*+json"
```

In `IConfiguration`, lists can be arrays or comma-separated strings:

:::{important}
An empty JSON array (`[]`), an empty string and an absent value are all treated as not set. With `CaptureBody.Enabled=true`, setting `Scopes` or `HttpMediaTypes` to `[]` therefore leaves their non-empty defaults in effect; it does **not** disable capture, even with a single configuration provider.

To disable capture, set `CaptureBody.Enabled=false`. To set an explicit empty list, use `"Scopes": ","` or `"HttpMediaTypes": ","`, use `,` in the corresponding environment variable, or assign an empty list through `CaptureBodyOptions` in code. The usual source precedence still applies. For layered `IConfiguration` providers, use comma-separated strings consistently: a scalar cannot remove array children from another provider.
:::

```json
{
  "Elastic": {
    "OpenTelemetry": {
      "CaptureBody": {
        "Enabled": true,
        "MaxSize": 4096,
        "HttpMediaTypes": [ "application/json", "*+json" ]
      }
    }
  }
}
```

In code, set the options on a new `CaptureBodyOptions` instance:

```csharp
var options = new ElasticOpenTelemetryOptions
{
  CaptureBody = new()
  {
    Enabled = true,
    MaxSize = 4096,
    HttpMediaTypes = ["application/json", "*+json"]
  }
};

builder.AddElasticOpenTelemetry(options);
```

A value from a higher-precedence source replaces a lower one entirely. Lists are not merged. Media type patterns are lower-cased and de-duplicated. The note on `IConfiguration` arrays under [HTTP header capture](#http-header-capture) also applies to these lists.

### TLS configuration for OTLP endpoint

To secure the connection to the OTLP endpoint using TLS, you can configure the following environment variables as documented in the [OpenTelemetry OTLP Exporter specification](https://opentelemetry.io/docs/specs/otel/protocol/exporter/):

| Option | Description |
|---|---|
| `OTEL_EXPORTER_OTLP_CERTIFICATE` | Path to a PEM-encoded file containing the trusted certificate(s) to verify the server's TLS credentials. |
| `OTEL_EXPORTER_OTLP_CLIENT_CERTIFICATE` | Path to a PEM-encoded file containing the client certificate for mTLS. |
| `OTEL_EXPORTER_OTLP_CLIENT_KEY` | Path to a PEM-encoded file containing the client's private key for mTLS. |

Signal-specific variants are also supported: `OTEL_EXPORTER_OTLP_{TRACES,METRICS,LOGS}_CERTIFICATE`, `OTEL_EXPORTER_OTLP_{TRACES,METRICS,LOGS}_CLIENT_CERTIFICATE`, and `OTEL_EXPORTER_OTLP_{TRACES,METRICS,LOGS}_CLIENT_KEY`.

:::{note}
HTTPS endpoints are supported for the OpAMP connection used by [central configuration](#central-configuration). Custom certificate verification and mutual TLS (mTLS) for the OpAMP endpoint are not yet available.
:::

## Central configuration

:::{note}
Central configuration is available since 1.4.0 of EDOT .NET.
:::

Central configuration allows you to manage EDOT .NET settings remotely without redeploying. When turned on, EDOT .NET connects to an OpAMP-compatible server (the EDOT Collector configured with the Elastic APM Config Extension) and receives configuration at startup from Elastic Observability.

Central configuration takes precedence over all other configuration sources (environment variables and `IConfiguration`). When a remote value is removed, the locally configured value is restored on the next agent startup.

### Activation

To turn on the central configuration, set the OpAMP server endpoint using one of the following methods:

**Environment variable:**

```sh
export ELASTIC_OTEL_OPAMP_ENDPOINT=http://your-collector:4320/v1/opamp
```

```powershell
$env:ELASTIC_OTEL_OPAMP_ENDPOINT = "http://your-collector:4320/v1/opamp"
```

**`IConfiguration` (for example, `appsettings.json`):**

```json
{
  "Elastic": {
    "OpenTelemetry": {
      "OpAmpEndpoint": "http://your-collector:4320/v1/opamp"
    }
  }
}
```

**Code:**

```csharp
var options = new ElasticOpenTelemetryOptions
{
    OpAmpClientOptions = new OpAmpClientOptions
    {
        Endpoint = "http://your-collector:4320/v1/opamp"
    }
};
```

Central configuration also requires a service name so that EDOT .NET can identify itself to the OpAMP server. EDOT .NET resolves the service name in the following order:

1. `OTEL_SERVICE_NAME` environment variable (or the same key in `IConfiguration`)
2. The `service.name` key within `OTEL_RESOURCE_ATTRIBUTES` (used as a fallback if `OTEL_SERVICE_NAME` is not set)

For example, using `OTEL_SERVICE_NAME`:

```sh
export OTEL_SERVICE_NAME=my-service
```

```powershell
$env:OTEL_SERVICE_NAME = "my-service"
```

Or embedding it in the resource attributes:

```sh
export OTEL_RESOURCE_ATTRIBUTES="service.name=my-service,service.version=1.0.0"
```

```powershell
$env:OTEL_RESOURCE_ATTRIBUTES = "service.name=my-service,service.version=1.0.0"
```

If neither is configured, central configuration is silently deactivated.

To pass authentication credentials to the OpAMP server, set the headers option alongside the endpoint:

```sh
export ELASTIC_OTEL_OPAMP_HEADERS="Authorization=Bearer <token>"
```

```powershell
$env:ELASTIC_OTEL_OPAMP_HEADERS = "Authorization=Bearer <token>"
```

### TLS

HTTPS endpoints are supported for the OpAMP connection. Custom certificate verification and mutual TLS (mTLS) for the OpAMP endpoint are not yet available.

### Remotely configurable settings

The following settings can be changed through central configuration:

| Setting | Type |
|---|---|
| Log level | Static (requires restart) |

## Prevent logs export

To prevent logs from being exported, set `OTEL_LOGS_EXPORTER` to `none`. However, application logs might still be gathered and exported by the Collector through the `filelog` receiver.

To prevent application logs from being collected and exported by the Collector, refer to [Exclude paths from logs collection](elastic-agent://reference/edot-collector/config/configure-logs-collection.md#exclude-logs-paths).