// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Configuration;

internal static class EnvironmentVariables
{
	internal const string ELASTIC_OTEL_SKIP_OTLP_EXPORTER = nameof(ELASTIC_OTEL_SKIP_OTLP_EXPORTER);
	internal const string ELASTIC_OTEL_SKIP_ASSEMBLY_SCANNING = nameof(ELASTIC_OTEL_SKIP_ASSEMBLY_SCANNING);
	internal const string ELASTIC_OTEL_LOG_TARGETS = nameof(ELASTIC_OTEL_LOG_TARGETS);
	internal const string ELASTIC_OTEL_OPAMP_ENDPOINT = nameof(ELASTIC_OTEL_OPAMP_ENDPOINT);
	internal const string ELASTIC_OTEL_OPAMP_HEADERS = nameof(ELASTIC_OTEL_OPAMP_HEADERS);
	internal const string ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS = nameof(ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS);
	internal const string ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS = nameof(ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS);
	internal const string ELASTIC_OTEL_CAPTURE_BODY_ENABLED = nameof(ELASTIC_OTEL_CAPTURE_BODY_ENABLED);
	internal const string ELASTIC_OTEL_CAPTURE_BODY_SCOPES = nameof(ELASTIC_OTEL_CAPTURE_BODY_SCOPES);
	internal const string ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE = nameof(ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE);
	internal const string ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES = nameof(ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES);

	internal const string OTEL_DOTNET_AUTO_LOG_DIRECTORY = nameof(OTEL_DOTNET_AUTO_LOG_DIRECTORY);
	internal const string OTEL_LOG_LEVEL = nameof(OTEL_LOG_LEVEL);

	internal const string DOTNET_RUNNING_IN_CONTAINER = nameof(DOTNET_RUNNING_IN_CONTAINER);
	internal const string OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED = nameof(OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED);

	internal const string OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED = nameof(OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED);
	internal const string OTEL_DOTNET_AUTO_METRICS_INSTRUMENTATION_ENABLED = nameof(OTEL_DOTNET_AUTO_METRICS_INSTRUMENTATION_ENABLED);
	internal const string OTEL_DOTNET_AUTO_LOGS_INSTRUMENTATION_ENABLED = nameof(OTEL_DOTNET_AUTO_LOGS_INSTRUMENTATION_ENABLED);

	internal const string OTEL_EXPORTER_OTLP_ENDPOINT = nameof(OTEL_EXPORTER_OTLP_ENDPOINT);
	internal const string OTEL_EXPORTER_OTLP_TRACES_ENDPOINT = nameof(OTEL_EXPORTER_OTLP_TRACES_ENDPOINT);
	internal const string OTEL_EXPORTER_OTLP_METRICS_ENDPOINT = nameof(OTEL_EXPORTER_OTLP_METRICS_ENDPOINT);
	internal const string OTEL_EXPORTER_OTLP_LOGS_ENDPOINT = nameof(OTEL_EXPORTER_OTLP_LOGS_ENDPOINT);

	internal const string OTEL_EXPORTER_OTLP_PROTOCOL = nameof(OTEL_EXPORTER_OTLP_PROTOCOL);
	internal const string OTEL_EXPORTER_OTLP_TRACES_PROTOCOL = nameof(OTEL_EXPORTER_OTLP_TRACES_PROTOCOL);
	internal const string OTEL_EXPORTER_OTLP_METRICS_PROTOCOL = nameof(OTEL_EXPORTER_OTLP_METRICS_PROTOCOL);
	internal const string OTEL_EXPORTER_OTLP_LOGS_PROTOCOL = nameof(OTEL_EXPORTER_OTLP_LOGS_PROTOCOL);

	internal const string OTEL_EXPORTER_OTLP_TIMEOUT = nameof(OTEL_EXPORTER_OTLP_TIMEOUT);
	internal const string OTEL_EXPORTER_OTLP_TRACES_TIMEOUT = nameof(OTEL_EXPORTER_OTLP_TRACES_TIMEOUT);
	internal const string OTEL_EXPORTER_OTLP_METRICS_TIMEOUT = nameof(OTEL_EXPORTER_OTLP_METRICS_TIMEOUT);
	internal const string OTEL_EXPORTER_OTLP_LOGS_TIMEOUT = nameof(OTEL_EXPORTER_OTLP_LOGS_TIMEOUT);

	internal const string OTEL_EXPORTER_OTLP_HEADERS = nameof(OTEL_EXPORTER_OTLP_HEADERS);
	internal const string OTEL_EXPORTER_OTLP_TRACES_HEADERS = nameof(OTEL_EXPORTER_OTLP_TRACES_HEADERS);
	internal const string OTEL_EXPORTER_OTLP_METRICS_HEADERS = nameof(OTEL_EXPORTER_OTLP_METRICS_HEADERS);
	internal const string OTEL_EXPORTER_OTLP_LOGS_HEADERS = nameof(OTEL_EXPORTER_OTLP_LOGS_HEADERS);

	internal const string OTEL_SERVICE_NAME = nameof(OTEL_SERVICE_NAME);
	internal const string OTEL_RESOURCE_ATTRIBUTES = nameof(OTEL_RESOURCE_ATTRIBUTES);

	// Sensitive variables that are read by the OpenTelemetry SDK rather than bound to one of our settings.
	private static readonly string[] SensitiveSdkEnvironmentVariables =
	[
		OTEL_EXPORTER_OTLP_HEADERS,
		OTEL_EXPORTER_OTLP_TRACES_HEADERS,
		OTEL_EXPORTER_OTLP_METRICS_HEADERS,
		OTEL_EXPORTER_OTLP_LOGS_HEADERS
	];

	private static string[]? SensitiveVariables;

	/// <summary>
	/// The environment variables whose values must never be logged: those of the OpenTelemetry SDK that carry
	/// credentials, and that of every setting in <see cref="ConfigSettings"/> declared with a redactor.
	/// </summary>
	// Resolved on first use, not in a field initialiser, so that initialising this type never depends on ConfigSettings.
	internal static string[] SensitiveEnvironmentVariables => SensitiveVariables ??=
	[
		.. SensitiveSdkEnvironmentVariables,
		.. ConfigSettings.All.Where(s => s.Redact is not null && s.EnvironmentVariable is not null).Select(s => s.EnvironmentVariable!)
	];

	/// <summary>
	/// Returns <c>&lt;redacted&gt;</c> in place of <paramref name="value"/> when <paramref name="environmentVariable"/>
	/// is one of the <see cref="SensitiveEnvironmentVariables"/> (matched case-insensitively);
	/// otherwise returns <paramref name="value"/> unchanged.
	/// </summary>
	internal static string RedactIfSensitive(string environmentVariable, string value) =>
		SensitiveEnvironmentVariables.Contains(environmentVariable, StringComparer.OrdinalIgnoreCase)
			? "<redacted>"
			: value;
}
