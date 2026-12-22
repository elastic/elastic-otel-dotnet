// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// A problem found while normalising a configured value. Parsers record these because they run before the
/// self-diagnostics logger is active; the owner emits them later through a logger.
/// </summary>
/// <param name="Kind">What was wrong with the value.</param>
/// <param name="SettingKey">The setting key, as used by <c>IConfiguration</c> and the config-source logs.</param>
/// <param name="Source">The configuration source that supplied the value.</param>
/// <param name="Value">The offending entry, as configured.</param>
internal readonly record struct ConfigParsingDiagnostic(ConfigParsingDiagnosticKind Kind, string SettingKey, ConfigSource Source, string Value)
{
	internal void Emit(ILogger logger)
	{
		switch (Kind)
		{
			case ConfigParsingDiagnosticKind.HeaderNameWildcardIgnored:
				logger.LogHttpServerCaptureWildcardIgnored(SettingKey, Source);
				break;
			case ConfigParsingDiagnosticKind.InvalidHeaderName:
				logger.LogHttpServerCaptureInvalidHeaderName(Value, SettingKey, Source);
				break;
			case ConfigParsingDiagnosticKind.HeaderNameAsteriskIsLiteral:
				logger.LogHttpServerCaptureAsteriskIsLiteral(Value, SettingKey, Source);
				break;
			case ConfigParsingDiagnosticKind.InvalidCaptureBodyEnabled:
				logger.LogHttpServerBodyCaptureInvalidSetting(Value, SettingKey, Source, "true or false");
				break;
			case ConfigParsingDiagnosticKind.InvalidCaptureBodyMaxSize:
				logger.LogHttpServerBodyCaptureInvalidSetting(Value, SettingKey, Source, "an integer of 1 or more");
				break;
			case ConfigParsingDiagnosticKind.MediaTypePatternHasParameters:
				logger.LogHttpServerBodyCaptureInvalidMediaType(Value, SettingKey, Source,
					"it contains parameters (';'); patterns match only the media type, without parameters");
				break;
			case ConfigParsingDiagnosticKind.MediaTypePatternInvalidCharacter:
				logger.LogHttpServerBodyCaptureInvalidMediaType(Value, SettingKey, Source,
					"it contains whitespace, a control character or a non-ASCII character");
				break;
			case ConfigParsingDiagnosticKind.MediaTypePatternCannotMatch:
				logger.LogHttpServerBodyCaptureInvalidMediaType(Value, SettingKey, Source,
					"it contains neither '/' nor a wildcard");
				break;
			case ConfigParsingDiagnosticKind.MediaTypePatternMultipart:
				logger.LogHttpServerBodyCaptureInvalidMediaType(Value, SettingKey, Source,
					"multipart bodies are never captured");
				break;
		}
	}
}
