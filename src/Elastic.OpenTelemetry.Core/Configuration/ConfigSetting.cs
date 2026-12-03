// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Microsoft.Extensions.Configuration;

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// Defines a setting's sources, parsing, comparison and diagnostic representation.
/// </summary>
internal abstract class ConfigSetting
{
	private string? _configurationKey;

	private protected ConfigSetting(string name) => Name = name;

	/// <summary>
	/// The name of the setting. This is its key in the diagnostic logs and, when
	/// <see cref="InElasticSection"/> is set, its key within the <c>Elastic:OpenTelemetry</c> section.
	/// </summary>
	internal string Name { get; }

	/// <summary>
	/// The position of the setting within <see cref="ConfigSettings.All"/>, or <c>-1</c> when the setting
	/// was not declared there.
	/// </summary>
	internal int Ordinal { get; set; } = -1;

	/// <summary>
	/// The environment variable the setting is bound from, if any.
	/// </summary>
	internal string? EnvironmentVariable { get; init; }

	/// <summary>
	/// When <see langword="true"/>, the setting is bound from <c>Elastic:OpenTelemetry:{Name}</c>.
	/// </summary>
	internal bool InElasticSection { get; init; }

	/// <summary>
	/// A root-level <see cref="IConfiguration"/> key the setting is bound
	/// from, for the settings that are not read from the <c>Elastic:OpenTelemetry</c> section.
	/// </summary>
	internal string? RootConfigurationKey { get; init; }

	/// <summary>
	/// The full <see cref="IConfiguration"/> key the setting is bound from, if any.
	/// </summary>
	internal string? ConfigurationKey =>
		_configurationKey ??= InElasticSection ? $"{ConfigSettings.ElasticSection}:{Name}" : RootConfigurationKey;

	/// <summary>
	/// Redacts values in diagnostic logs and marks the environment variable as sensitive.
	/// </summary>
	internal Func<string, string>? Redact { get; init; }

	/// <summary>
	/// Whether an unconfigured value is derived from other settings or platform defaults.
	/// </summary>
	// Derived settings need explicit resolved-value comparison and hashing in CompositeElasticOpenTelemetryOptions.
	internal bool DerivedDefault { get; init; }

	/// <summary>
	/// Whether the setting can be copied from a user-provided <see cref="ElasticOpenTelemetryOptions"/>.
	/// </summary>
	internal abstract bool HasOptionsSource { get; }

	/// <summary>
	/// Creates the cell that holds the value of this setting for one options instance.
	/// </summary>
	internal abstract ConfigCell CreateCell();
}

/// <inheritdoc cref="ConfigSetting"/>
internal sealed class ConfigSetting<T>(string name, T? defaultValue) : ConfigSetting(name)
{
	/// <summary>
	/// The value of the setting when no source configures it.
	/// </summary>
	internal T? Default { get; } = defaultValue;

	/// <summary>
	/// Parses the text read from an environment variable or <see cref="IConfiguration"/>
	/// key. A <see langword="null"/> result means "not configured" and leaves the setting untouched.
	/// </summary>
	internal Func<string?, T?>? Parse { get; init; }

	/// <summary>
	/// Used instead of <see cref="Parse"/> by settings whose parser records <see cref="ConfigParsingDiagnostic"/>s.
	/// </summary>
	internal Func<string?, ConfigSource, ICollection<ConfigParsingDiagnostic>?, T?>? ParseWithDiagnostics { get; init; }

	/// <summary>
	/// Reads the setting from <see cref="IConfiguration"/> instead of reading a single string value, for settings
	/// that accept more than one shape. Receives the full configuration key and the diagnostic setting name.
	/// </summary>
	internal Func<IConfiguration, string, string, ICollection<ConfigParsingDiagnostic>?, T?>? ReadConfiguration { get; init; }

	/// <summary>
	/// Reads the setting from a user-provided <see cref="ElasticOpenTelemetryOptions"/>. A <see langword="null"/>
	/// result means "not configured" and leaves the setting untouched.
	/// </summary>
	internal Func<ElasticOpenTelemetryOptions, T?>? FromOptions { get; init; }

	/// <summary>
	/// Used instead of <see cref="FromOptions"/> by settings whose conversion records <see cref="ConfigParsingDiagnostic"/>s.
	/// </summary>
	internal Func<ElasticOpenTelemetryOptions, ICollection<ConfigParsingDiagnostic>?, T?>? FromOptionsWithDiagnostics { get; init; }

	/// <summary>
	/// Formats a value for diagnostic logs when <see cref="object.ToString"/> would not be readable (such as for arrays).
	/// </summary>
	internal Func<T, string>? Format { get; init; }

	/// <summary>
	/// Compares (and hashes) values of the setting for options equality.
	/// </summary>
	internal IEqualityComparer<T> Comparer { get; init; } = EqualityComparer<T>.Default;

	internal override bool HasOptionsSource => FromOptions is not null || FromOptionsWithDiagnostics is not null;

	internal override ConfigCell CreateCell() => new ConfigCell<T>(this);
}
