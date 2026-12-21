---
navigation_title: Known issues 
description: Known issues for Elastic Distribution of OpenTelemetry .NET.
applies_to:
  stack:
  serverless:
    observability:
products:
  - id: cloud-serverless
  - id: observability
  - id: edot-sdk
---

# Elastic Distribution of OpenTelemetry .NET known issues

## 1.6.0 to 1.8.0 [edot-dotnet-1.6.0-known-issues]

::::{dropdown} Zero-code installer scripts download from a release tag that doesn't exist
Applies to: EDOT .NET 1.6.0, 1.6.1, 1.7.0 and 1.8.0

The installer scripts in these releases request a `v`-prefixed release tag, for example `v1.8.0`. EDOT .NET release tags have no prefix, for example `1.8.0`.

**Impact**<br> `Install-OpenTelemetryCore` fails with `Invoke-WebRequest : Not Found`, and `Register-OpenTelemetryForIIS` then fails because OpenTelemetry Core isn't set up. `Update-OpenTelemetryCore` also fails to compare versions correctly. The Bash installer uses the same release tag format when it downloads without an explicit version.

**Workaround**<br> Download the zip for your version from the [releases page](https://github.com/elastic/elastic-otel-dotnet/releases) and install from the local file:

```powershell
Install-OpenTelemetryCore -LocalPath "$env:temp\elastic-dotnet-instrumentation-windows.zip"
```

**Resolved**<br> Fixed in 1.9.0. View [PR #520](https://github.com/elastic/elastic-otel-dotnet/pull/520).
::::