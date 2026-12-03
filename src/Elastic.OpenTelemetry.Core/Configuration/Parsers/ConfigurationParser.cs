// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Tracing;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using static Elastic.OpenTelemetry.Configuration.Parsers.SharedParsers;

namespace Elastic.OpenTelemetry.Configuration.Parsers;

[UnconditionalSuppressMessage("AssemblyLoadTrimming", "IL2026:RequiresUnreferencedCode", Justification = "Manually verified")]
[UnconditionalSuppressMessage("AssemblyLoadTrimming", "IL3050:RequiresDynamicCode", Justification = "Manually verified")]
internal class ConfigurationParser
{
	private readonly IConfiguration _configuration;

	internal string? LoggingSectionLogLevel { get; }

	internal ConfigurationParser(IConfiguration configuration)
	{
		_configuration = configuration;

		// This will be used as a fallback if a more specific configuration is not provided.
		// We also store the logging level to use it within the logging event listener to determine the most verbose level to subscribe to.
		LoggingSectionLogLevel = configuration.GetValue<string>($"Logging:LogLevel:{CompositeLogger.LogCategory}");

		// Fall	back to the default logging level if the specific category is not configured.
		if (string.IsNullOrEmpty(LoggingSectionLogLevel))
			LoggingSectionLogLevel = configuration.GetValue<string>("Logging:LogLevel:Default");
	}

	/// <summary>
	/// Binds settings from their declared <see cref="IConfiguration"/> keys.
	/// </summary>
	internal void Bind(ConfigCell[] cells, ICollection<ConfigParsingDiagnostic> diagnostics)
	{
		foreach (var cell in cells)
			cell.AssignFromConfiguration(_configuration, diagnostics);
	}

	/// <summary>
	/// Reads a header-name list as an array or comma-separated scalar, preferring the array when both exist.
	/// Returns <see langword="null"/> for an unset value or empty array.
	/// </summary>
	internal static string[]? ReadHeaderNameList(IConfiguration configuration, string configurationKey, string settingKey, ICollection<ConfigParsingDiagnostic>? diagnostics)
	{
		var section = configuration.GetSection(configurationKey);

		List<string?>? childValues = null;
		foreach (var child in section.GetChildren())
			(childValues ??= []).Add(child.Value);

		return childValues is not null
			? HeaderNameNormalizer.Normalize(childValues, settingKey, ConfigSource.IConfiguration, diagnostics)
			: HeaderNameListParser(section.Value, settingKey, ConfigSource.IConfiguration, diagnostics);
	}

	/// <summary>
	/// When no source has configured the log level, falls back to the application's logging configuration:
	/// <c>Logging:LogLevel:Elastic.OpenTelemetry</c>, then <c>Logging:LogLevel:Default</c>.
	/// </summary>
	internal void ApplyLoggingSectionFallback(ConfigCell<LogLevel?> logLevel)
	{
		if (!string.IsNullOrEmpty(LoggingSectionLogLevel) && logLevel.Snapshot().Source == ConfigSource.Default)
		{
			var level = LogLevelHelpers.ToLogLevel(LoggingSectionLogLevel!);
			logLevel.AssignFromConfiguration(level);
		}
	}

	internal static EventLevel LogLevelToEventLevel(LogLevel? eventLogLevel) =>
		eventLogLevel switch
		{
			LogLevel.Trace or LogLevel.Debug => EventLevel.LogAlways,
			LogLevel.Information => EventLevel.Informational,
			LogLevel.Warning => EventLevel.Warning,
			LogLevel.Error => EventLevel.Error,
			LogLevel.Critical => EventLevel.Critical,
			_ => EventLevel.Informational // fallback to info level
		};
}
