// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics.Tracing;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Configuration.Parsers;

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
	internal static string[]? ReadHeaderNameList(IConfiguration configuration, string configurationKey, string settingKey, ICollection<ConfigParsingDiagnostic>? diagnostics) =>
		ReadList(configuration, configurationKey, entries => HeaderNameNormalizer.Normalize(entries, settingKey, ConfigSource.IConfiguration, diagnostics));

	/// <summary>
	/// Reads a list as an array section or a comma-separated scalar, preferring the array when both exist, and applies
	/// <paramref name="normalize"/> to its entries. An empty JSON array is indistinguishable from an unset or empty
	/// scalar and returns <see langword="null"/>; a comma-only scalar sets an explicit empty list.
	/// </summary>
	internal static string[]? ReadList(IConfiguration configuration, string configurationKey, Func<string[], string[]> normalize)
	{
		var section = configuration.GetSection(configurationKey);

		List<string?>? childValues = null;
		foreach (var child in section.GetChildren())
			(childValues ??= []).Add(child.Value);

		if (childValues is not null)
			return normalize(ListValueParser.ParseList(childValues));

		return ListValueParser.ParseCommaSeparated(section.Value) is { } entries ? normalize(entries) : null;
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
