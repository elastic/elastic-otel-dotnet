---
navigation_title: Zero-code manual setup
description: Environment variables required to configure EDOT .NET profiler-based zero-code instrumentation manually, including Kubernetes with the OpenTelemetry Operator.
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

# Configure zero-code instrumentation manually

The [installer scripts](/reference/edot-dotnet/setup/zero-code.md) set the environment variables that enable profiler-based zero-code instrumentation for you. If you can't use them, for example when you build container images, configure Windows services or IIS, or deploy with the OpenTelemetry Operator, you must set those variables yourself.

EDOT .NET is a plugin that runs inside the upstream OpenTelemetry .NET automatic instrumentation. If you set up only the upstream variables, the upstream instrumentation runs but the EDOT plugin doesn't load.

:::{important}
You must set `OTEL_DOTNET_AUTO_PLUGINS` for every manual setup that uses environment variables. Without it you get upstream OpenTelemetry .NET automatic instrumentation without the Elastic defaults. If you use a [declarative configuration file](#declarative-configuration), the variable is ignored and you must list the plugin in the file instead.
:::

## Required for all scenarios

`OTEL_DOTNET_AUTO_PLUGINS`

Not used in declarative mode. Refer to [Declarative configuration](#declarative-configuration).

Loads the EDOT .NET plugin. Set it to exactly:

```text
Elastic.OpenTelemetry.AutoInstrumentationPlugin, Elastic.OpenTelemetry.AutoInstrumentation
```

`OTEL_DOTNET_AUTO_HOME`

The directory where the EDOT .NET distribution is installed, for example `$HOME/.otel-dotnet-auto`.

`DOTNET_STARTUP_HOOKS`

Path to `net/OpenTelemetry.AutoInstrumentation.StartupHook.dll` under `OTEL_DOTNET_AUTO_HOME`. If the variable already has a value, add the path to the existing list.

## Profiler variables by platform

Set the variables for your platform in addition to the [required variables](#required-for-all-scenarios). `<HOME>` is the value of `OTEL_DOTNET_AUTO_HOME`.

### Linux and macOS

| Variable | Value |
|---|---|
| `CORECLR_ENABLE_PROFILING` | `1` |
| `CORECLR_PROFILER` | `{918728DD-259F-4A6A-AC2B-B85E1B658318}` |
| `CORECLR_PROFILER_PATH` | `<HOME>/<RID>/OpenTelemetry.AutoInstrumentation.Native.so` on Linux, or `.dylib` on macOS |

Use one of these runtime identifiers (RID) in `CORECLR_PROFILER_PATH`:

| Platform | RID |
|---|---|
| Linux (glibc) | `linux-x64`, `linux-arm64` |
| Linux (musl, for example Alpine) | `linux-musl-x64`, `linux-musl-arm64` |
| macOS | `osx-x64`, `osx-arm64` |

### Windows

| Variable | Value | Applies to |
|---|---|---|
| `CORECLR_ENABLE_PROFILING` | `1` | .NET |
| `CORECLR_PROFILER` | `{918728DD-259F-4A6A-AC2B-B85E1B658318}` | .NET |
| `CORECLR_PROFILER_PATH_64` | `<HOME>\win-x64\OpenTelemetry.AutoInstrumentation.Native.dll` | .NET |
| `CORECLR_PROFILER_PATH_32` | `<HOME>\win-x86\OpenTelemetry.AutoInstrumentation.Native.dll` | .NET |
| `COR_ENABLE_PROFILING` | `1` | .NET Framework |
| `COR_PROFILER` | `{918728DD-259F-4A6A-AC2B-B85E1B658318}` | .NET Framework |
| `COR_PROFILER_PATH_64` | `<HOME>\win-x64\OpenTelemetry.AutoInstrumentation.Native.dll` | .NET Framework |
| `COR_PROFILER_PATH_32` | `<HOME>\win-x86\OpenTelemetry.AutoInstrumentation.Native.dll` | .NET Framework |
| `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES` | `OpenTelemetry.AutoInstrumentation.AspNetCoreBootstrapper` | ASP.NET Core |

The `COR_` prefix configures .NET Framework and the `CORECLR_` prefix configures .NET. The PowerShell module sets these, together with `OTEL_DOTNET_AUTO_HOME`, `DOTNET_STARTUP_HOOKS`, and `OTEL_DOTNET_AUTO_PLUGINS`, for the current session or for a Windows service.

## Kubernetes with the OpenTelemetry Operator

The [OpenTelemetry Operator](https://github.com/open-telemetry/opentelemetry-operator) injects the upstream variables into the application container. It sets `CORECLR_ENABLE_PROFILING`, `CORECLR_PROFILER`, `CORECLR_PROFILER_PATH`, `DOTNET_STARTUP_HOOKS`, `DOTNET_ADDITIONAL_DEPS`, `DOTNET_SHARED_STORE`, and `OTEL_DOTNET_AUTO_HOME`. It doesn't set `OTEL_DOTNET_AUTO_PLUGINS`.

Add it to the `dotnet` section of your `Instrumentation` resource, next to the EDOT .NET image:

```yaml
apiVersion: opentelemetry.io/v1alpha1
kind: Instrumentation
metadata:
  name: elastic-instrumentation
spec:
  dotnet:
    image: docker.elastic.co/observability/elastic-otel-dotnet:<VERSION>
    env:
      - name: OTEL_DOTNET_AUTO_PLUGINS
        value: "Elastic.OpenTelemetry.AutoInstrumentationPlugin, Elastic.OpenTelemetry.AutoInstrumentation"
```

Replace `<VERSION>` with the [EDOT .NET release](https://github.com/elastic/elastic-otel-dotnet/releases) you want to use. If you deploy with the kube-stack Helm chart, set the same `env` under `instrumentation.dotnet` in your values file.

If you switch the application to a declarative configuration file, list the plugin in the file instead. The `OTEL_DOTNET_AUTO_PLUGINS` value set here has no effect in that mode. Refer to [Declarative configuration](#declarative-configuration).

The operator injects environment variables when it creates a pod, so restart existing workloads after you change the `Instrumentation` resource.

For the full Kubernetes workflow, including annotations and troubleshooting, refer to [Instrument applications on Kubernetes](docs-content://solutions/observability/get-started/opentelemetry/use-cases/kubernetes/instrumenting-applications.md).

## Declarative configuration

The upstream automatic instrumentation can read its configuration from a YAML file instead of environment variables. This is the declarative (file-based) configuration mode. EDOT .NET works in this mode, but the plugin loads only if the file lists it.

Declarative configuration is experimental in the upstream automatic instrumentation. Its settings, including the keys that end in `/development`, might change in future releases.

### Turn on declarative mode

Set `OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED`, and optionally `OTEL_CONFIG_FILE`:

| Variable | Value |
|---|---|
| `OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED` | `true` |
| `OTEL_CONFIG_FILE` | Path to the configuration file. Defaults to `config.yaml` in the working directory. Use an absolute path, especially for Windows services and IIS, where the working directory is often not the application folder. |

`OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED` turns on declarative mode, and its value must be exactly `true`, in lowercase. `OTEL_CONFIG_FILE` only names the file. If you set `OTEL_CONFIG_FILE` without `OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED=true`, the instrumentation ignores the file and reads environment variables as usual.

### List the EDOT plugin in the file

In declarative mode the instrumentation ignores `OTEL_DOTNET_AUTO_PLUGINS` and doesn't log a warning about it. Add the EDOT .NET plugin under `plugins/development` in the file:

```yaml
plugins/development:
  plugins:
    - Elastic.OpenTelemetry.AutoInstrumentationPlugin, Elastic.OpenTelemetry.AutoInstrumentation
```

Without this entry, the application runs as plain upstream OpenTelemetry .NET automatic instrumentation. There are no Elastic defaults, no EDOT startup message, and no error.

The `plugins` entry takes the plugin type name followed by the assembly name, the same value that `OTEL_DOTNET_AUTO_PLUGINS` takes. Upstream also accepts `plugins_list`, a colon-separated string in the format of `OTEL_DOTNET_AUTO_PLUGINS`, and the file can read environment variables with `${NAME}` substitution. So `plugins_list: ${OTEL_DOTNET_AUTO_PLUGINS}` also loads the plugin when that variable is set.

A minimal file that loads the plugin and traces outgoing HTTP requests:

```yaml
file_format: "1.0"
tracer_provider:
  processors:
    - batch:
        exporter:
          otlp_http:
instrumentation/development:
  dotnet:
    traces:
      httpclient:
plugins/development:
  plugins:
    - Elastic.OpenTelemetry.AutoInstrumentationPlugin, Elastic.OpenTelemetry.AutoInstrumentation
```

The profiler variables from the previous sections are still required. Refer to the upstream [file-based configuration documentation](https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation/blob/main/docs/file-based-configuration.md) for the other sections of the file.

:::{note}
The EDOT .NET plugin reads its own settings, the `ELASTIC_OTEL_*` variables, from environment variables only. It doesn't read them from the configuration file.
:::

## Verify that EDOT .NET is loaded

Check the resource attributes of the exported telemetry:

| Attribute | EDOT .NET plugin loaded | Plugin not loaded |
|---|---|---|
| `telemetry.distro.name` | `elastic` | `opentelemetry-dotnet-instrumentation` |
| `telemetry.distro.version` | The EDOT .NET version | The upstream instrumentation version |

If you see `opentelemetry-dotnet-instrumentation`, check how you configure the instrumentation:

- With environment variables, check that `OTEL_DOTNET_AUTO_PLUGINS` is set in the application's environment. In Kubernetes, run `kubectl describe pod` and look at the container environment.
- With a [declarative configuration file](#declarative-configuration), check that `OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED` is `true` and that the file lists the plugin under `plugins/development`. Setting `OTEL_DOTNET_AUTO_PLUGINS` has no effect in this mode.
