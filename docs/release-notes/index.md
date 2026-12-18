---
navigation_title: EDOT .NET
description: Release notes for Elastic Distribution of OpenTelemetry .NET.
applies_to:
  stack:
  serverless:
    observability:
products:
  - id: cloud-serverless
  - id: observability
  - id: edot-sdk
---

# {{product.edot-dotnet}} release notes [edot-dotnet-release-notes]

Review the changes, fixes, and more in each version of {{product.edot-dotnet}}.

To check for security updates, go to [Security announcements for the Elastic stack](https://discuss.elastic.co/c/announcements/security-announcements/31).

% Release notes include only features, enhancements, and fixes. Add breaking changes, deprecations, and known issues to the applicable release notes sections.

% ## version.next [edot-dotnet-X.X.X-release-notes]

% ### Features and enhancements [edot-dotnet-X.X.X-features-enhancements]
% *

% ### Fixes [edot-dotnet-X.X.X-fixes]
% *

## 1.9.0 [edot-dotnet-1.9.0-release-notes]

### Features and enhancements [edot-dotnet-1.9.0-features-enhancements]

- Update to latest upstream packages (SDK 1.22.0 and instrumentation 1.21.0). [#522](https://github.com/elastic/elastic-otel-dotnet/pull/522)
- Add opt-in HTTP server header capture for ASP.NET Core (.NET 10 or later) and ASP.NET. No headers are captured by default, and captured values aren't redacted. [480](https://github.com/elastic/elastic-otel-dotnet/pull/480)
- Log a warning when the application runs on an end-of-life runtime. [505](https://github.com/elastic/elastic-otel-dotnet/pull/505)

### Fixes [edot-dotnet-1.9.0-fixes]

- Make registration validation and diagnostics consistent. Repeated registration calls on the same service collection no longer duplicate exporters or instrumentation, and `OTEL_RESOURCE_ATTRIBUTES` and `OTEL_SERVICE_NAME` now override resource detector values. Refer to [breaking changes](/release-notes/breaking-changes.md#edot-dotnet-1.9.0-breaking-changes). [481](https://github.com/elastic/elastic-otel-dotnet/pull/481)
- Prevent host shutdown from disposing shared EDOT components. [493](https://github.com/elastic/elastic-otel-dotnet/pull/493)
- Respect the configured metrics temporality in the auto-instrumentation plugin. The delta default now applies only when no preference is configured. [499](https://github.com/elastic/elastic-otel-dotnet/pull/499)
- Flush the file logger when the process exits. [500](https://github.com/elastic/elastic-otel-dotnet/pull/500)
- Preserve NuGet signal configuration and respect zero-code instrumentation settings. In zero-code installations, the `Elastic.Transport` activity source now follows the upstream instrumentation configuration. [506](https://github.com/elastic/elastic-otel-dotnet/pull/506)
- Apply same temporality parsing as the SDK. [511](https://github.com/elastic/elastic-otel-dotnet/pull/511)
- Ensure process exit shutdown diagnostic logs are written. [512](https://github.com/elastic/elastic-otel-dotnet/pull/512)
- Register referenced contrib instrumentation in trimmed applications, and register the ASP.NET Core exception enricher on Native AOT. Native AOT applications that deploy the contrib HTTP or Runtime instrumentation assemblies now log a warning, because those packages must be registered manually. [515](https://github.com/elastic/elastic-otel-dotnet/pull/515)
- Fix the zero-code installer scripts, which downloaded from a release tag that doesn't exist, and the Windows `Update-OpenTelemetryCore` version detection. Refer to the [known issue](/release-notes/known-issues.md#edot-dotnet-1.6.0-known-issues) for earlier versions. [520](https://github.com/elastic/elastic-otel-dotnet/pull/520)

## 1.8.0 [edot-dotnet-1.8.0-release-notes]

### Features and enhancements [edot-dotnet-1.8.0-features-enhancements]

- Support .NET 11 targets and drop support for the end-of-life .NET 8 and .NET 9 runtimes. Applications that remain on .NET 8 or .NET 9 lose features such as central configuration (OpAMP) and Native AOT support. Refer to [breaking changes](/release-notes/breaking-changes.md#edot-dotnet-1.8.0-breaking-changes) before upgrading. [#476](https://github.com/elastic/elastic-otel-dotnet/pull/476)
- Update to latest upstream packages (SDK 1.21.0 and instrumentation 1.20.0). [#476](https://github.com/elastic/elastic-otel-dotnet/pull/476)

## 1.7.0 [edot-dotnet-1.7.0-release-notes]

### Features and enhancements [edot-dotnet-1.7.0-features-enhancements]

- Update to latest upstream packages (SDK 1.20.1 and instrumentation 1.18.0). [#452](https://github.com/elastic/elastic-otel-dotnet/pull/452)
- Notify subscribers when OpAMP remote configuration has no usable log level. [#453](https://github.com/elastic/elastic-otel-dotnet/pull/453)

### Fixes [edot-dotnet-1.7.0-fixes]

- Fix to ensure `OTEL_DOTNET_AUTO_METRICS_INSTRUMENTATION_ENABLED` is honored. [#451](https://github.com/elastic/elastic-otel-dotnet/pull/451)
- Fix redaction of header secrets, such as OTLP authorization headers, in the diagnostics output for `IConfiguration` and for machine and user environment variables. [#455](https://github.com/elastic/elastic-otel-dotnet/pull/455)
- Fix options equality. [#457](https://github.com/elastic/elastic-otel-dotnet/pull/457)
- Fix safety timer. [#461](https://github.com/elastic/elastic-otel-dotnet/pull/461)
- Fix low-severity cleanups. [#463](https://github.com/elastic/elastic-otel-dotnet/pull/463)
- Fix file logger disposal. [#464](https://github.com/elastic/elastic-otel-dotnet/pull/464)
- Fix orphaned composite logger. [#465](https://github.com/elastic/elastic-otel-dotnet/pull/465)
- Fix pre-activation logger ownership across concurrent bootstrap flows. [#467](https://github.com/elastic/elastic-otel-dotnet/pull/467)

## 1.6.1 [edot-dotnet-1.6.1-release-notes]

### Features and enhancements [edot-dotnet-1.6.1-features-enhancements]

- Update the operator dockerfile to align with upstream [#437](https://github.com/elastic/elastic-otel-dotnet/pull/442)

## 1.6.0 [edot-dotnet-1.6.0-release-notes]

### Features and enhancements [edot-dotnet-1.6.0-features-enhancements]

- Update to latest upstream packages (SDK 1.19.1 and instrumentation 1.17.0). [#437](https://github.com/elastic/elastic-otel-dotnet/pull/437)
- Add ASP.NET classic example. [#97](https://github.com/elastic/elastic-otel-dotnet/pull/97)
- Use `UserAgentProductIdentifier` rather than custom `HttpClientFactory` [#438](https://github.com/elastic/elastic-otel-dotnet/pull/438)

## 1.5.0 [edot-dotnet-1.5.0-release-notes]

### Fixes [edot-dotnet-1.5.0-fixes]

- Avoid multiple activation attempts on the composite logger. [#424](https://github.com/elastic/elastic-otel-dotnet/pull/424)

### Features and enhancements [edot-dotnet-1.5.0-features-enhancements]

- Improve diagnostic logging for loaded assemblies. [#416](https://github.com/elastic/elastic-otel-dotnet/pull/416)
- Update to 1.16.x SDK, zero-code instrumentation distribution and latest instrumentation packages. [#426](https://github.com/elastic/elastic-otel-dotnet/pull/426)

## 1.4.0 [edot-dotnet-1.4.0-release-notes]

:::{important}
This release includes a behavior change by re-enabling `IncludeScopes` for logging.
This ensures richer attributes on logs, but can increase storage costs. This is
now safe to use using EDOT collector and managed OTLP endpoints.
:::

:::{note}
This release updates to the latest upstream releases for the OpenTelemetry SDK,
contrib and auto-instrumentation components. For core components the version
used is 1.15.3 and for auto-instrumentation it is 1.15.0.
:::

### Features and enhancements [edot-dotnet-1.4.0-features-enhancements]

- Add Central Configuration (using OpAMP) Support. [#392](https://github.com/elastic/elastic-otel-dotnet/pull/392)
- Reenable include scopes by default. [#399](https://github.com/elastic/elastic-otel-dotnet/pull/399)
- Update to latest upstream packages. [#409](https://github.com/elastic/elastic-otel-dotnet/pull/409)

## 1.3.0 [edot-dotnet-1.3.0-release-notes]

:::{note}
This release includes preparatory work for OpAMP configuration and central configuration.These options do not currently have any impact and should not be used.
:::

### Features and enhancements [edot-dotnet-1.3.0-features-enhancements]

- Add initial config options to configure OpAmp client. [#372](https://github.com/elastic/elastic-otel-dotnet/pull/372)
- Redact and log the OpAmp header option. [#374](https://github.com/elastic/elastic-otel-dotnet/pull/374)
- Update k8s operator to use wolfi-base. [#383](https://github.com/elastic/elastic-otel-dotnet/pull/383)
- Update to latest upstream packages. [#385](https://github.com/elastic/elastic-otel-dotnet/pull/385)

## 1.2.2 [edot-dotnet-1.2.2-release-notes]

### Fixes [edot-dotnet-1.2.2-fixes]

- Fix file logging when configured in `appSettings`. [#370](https://github.com/elastic/elastic-otel-dotnet/pull/370)

## 1.2.1 [edot-dotnet-1.2.1-release-notes]

### Fixes [edot-dotnet-1.2.1-fixes]

- Ensure environment variable resource attributes apply after EDOT defaults. [#368](https://github.com/elastic/elastic-otel-dotnet/pull/368)

## 1.2.0 [edot-dotnet-1.2.0-release-notes]

### Features and enhancements [edot-dotnet-1.2.0-features-enhancements]

- Upgrade to .NET 10 SDK [#339](https://github.com/elastic/elastic-otel-dotnet/pull/339)
- Update upstream OTel package dependencies. 1.14.0 for SDK and contrib, 1.13.0 for instrumentation. [#343](https://github.com/elastic/elastic-otel-dotnet/pull/343)
- Enhance diagnostic logging capabilities. [#348](https://github.com/elastic/elastic-otel-dotnet/pull/348)

### Fixes [edot-dotnet-1.2.0-fixes]

- Fix version numbers in packaging of PowerShell module. [#297](https://github.com/elastic/elastic-otel-dotnet/pull/297)
- Ensure correct execution order for user-provided delegates. [#325](https://github.com/elastic/elastic-otel-dotnet/pull/325)

## 1.1.0 [edot-dotnet-1.1.0-release-notes]

### Features and enhancements [edot-dotnet-1.1.0-features-enhancements]

- Update to 1.12.x upstream packages. [#287](https://github.com/elastic/elastic-otel-dotnet/pull/287)
- Treat `EventLevel.Verbose` as debug log level when subscribing to SDK events for diagnostics. [#288](https://github.com/elastic/elastic-otel-dotnet/pull/288)

## 1.0.2 [edot-dotnet-1.0.2-release-notes]

### Features and enhancements [edot-dotnet-1.0.2-features-enhancements]

- Log after adding AspNetCore trace instrumentation. Improves the trace logging for diagnostic and support purposes. [#262](https://github.com/elastic/elastic-otel-dotnet/pull/262)

### Fixes [edot-dotnet-1.0.2-fixes]

- No longer default to IncludeScopes. The upstream SDK isn't spec-compliant regarding not exporting duplicate attributes. As such, when using IncludeScopes in ASP.NET Core, log entries often include a duplicated RequestId attribute. The {{es}}` exporter component of the collector expects the data to comply with the spec and, for performance reasons, doesn't attempt to de-duplicate, resulting in export errors for the log record. EDOT .NET no longer enables IncludeScopes by default as a partial workaround. This will be re-enabled in a future release, once the risk of data loss is resolved upstream. [#265](https://github.com/elastic/elastic-otel-dotnet/pull/265)

## 1.0.1 [edot-dotnet-1.0.1-release-notes]

### Features and enhancements [edot-dotnet-1.0.1-features-enhancements]

- Removed invalid prefix from minver command. [#261](https://github.com/elastic/elastic-otel-dotnet/pull/261)

## 1.0.0 [edot-dotnet-1.0.0-release-notes]

### Features and enhancements [edot-dotnet-1.0.0-features-enhancements]

- Update docs for GA. [#256](https://github.com/elastic/elastic-otel-dotnet/pull/256)
- Simplify reflection to work on classic ASP.NET and singlefile publish. [#257](https://github.com/elastic/elastic-otel-dotnet/pull/257)
- Ignore warning for unstable dependencies. [#258](https://github.com/elastic/elastic-otel-dotnet/pull/258)
- Disable generateapichanges for release. [#259](https://github.com/elastic/elastic-otel-dotnet/pull/259)
