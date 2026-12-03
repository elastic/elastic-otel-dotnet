// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Microsoft.Extensions.Configuration;

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// A setting's value and source for one options instance.
/// </summary>
internal abstract class ConfigCell
{
	/// <summary>
	/// The declaration of the setting this cell holds the value of.
	/// </summary>
	internal abstract ConfigSetting Setting { get; }

	/// <summary>
	/// The source of the current value, read consistently with any concurrent assignment.
	/// </summary>
	internal abstract ConfigSource SnapshotSource();

	/// <summary>
	/// Parses <paramref name="text"/> with the setting's parser and, if that yields a value, assigns it from <paramref name="source"/>.
	/// </summary>
	internal abstract void AssignFromText(string? text, ConfigSource source, ICollection<ConfigParsingDiagnostic>? diagnostics = null);

	/// <summary>
	/// Reads the setting from <paramref name="configuration"/> using the setting's <see cref="ConfigSetting.ConfigurationKey"/>
	/// and, if it is configured there, assigns it from <see cref="ConfigSource.IConfiguration"/>.
	/// </summary>
	internal abstract void AssignFromConfiguration(IConfiguration configuration, ICollection<ConfigParsingDiagnostic>? diagnostics = null);

	/// <summary>
	/// Reads the setting from <paramref name="options"/> and, if it is configured there, assigns it from <see cref="ConfigSource.Options"/>.
	/// </summary>
	internal abstract void CopyFrom(ElasticOpenTelemetryOptions options, ICollection<ConfigParsingDiagnostic>? diagnostics = null);

	/// <summary>
	/// Compares the locally configured value of this cell with that of <paramref name="other"/>.
	/// </summary>
	internal abstract bool LocalValueEquals(ConfigCell other);

	/// <summary>
	/// A hash of the locally configured value, consistent with <see cref="LocalValueEquals"/>.
	/// </summary>
	internal abstract int GetLocalValueHashCode();
}

/// <inheritdoc cref="ConfigCell"/>
internal sealed class ConfigCell<T> : ConfigCell
{
	private readonly Lock _lock = new();
	private readonly ConfigSetting<T> _setting;

	private T? _localValue;

	internal ConfigCell(ConfigSetting<T> setting)
	{
		_setting = setting;
		Value = setting.Default;
		_localValue = setting.Default;
	}

	/// <summary>
	/// Creates a cell for a setting that is not declared in <see cref="ConfigSettings"/>.
	/// </summary>
	internal ConfigCell(string key, T? value) : this(new ConfigSetting<T>(key, value)) { }

	internal override ConfigSetting Setting => _setting;

	internal string Key => _setting.Name;

	internal T? Value { get; private set; }

	/// <summary>
	/// The value from local sources, excluding <see cref="ConfigSource.CentralConfig"/> updates.
	/// </summary>
	internal T? LocalValue
	{
		get
		{
			lock (_lock)
				return _localValue;
		}
	}

	internal ConfigSource Source { get; private set; } = ConfigSource.Default;

	internal void AssignFromEnvironmentVariable(T value) =>
		Assign(value, ConfigSource.Environment);

	internal void AssignFromConfiguration(T value) =>
		Assign(value, ConfigSource.IConfiguration);

	internal void AssignFromOptions(T value) =>
		Assign(value, ConfigSource.Options);

	internal void AssignFromProperty(T value) =>
		Assign(value, ConfigSource.Property);

	internal void AssignFromCentralConfig(T value) =>
		Assign(value, ConfigSource.CentralConfig);

	internal override void AssignFromText(string? text, ConfigSource source, ICollection<ConfigParsingDiagnostic>? diagnostics = null)
	{
		var parsed = _setting.ParseWithDiagnostics is { } parseWithDiagnostics
			? parseWithDiagnostics(text, source, diagnostics)
			: _setting.Parse is { } parse ? parse(text) : default;

		if (parsed is null)
			return;

		Assign(parsed, source);
	}

	internal override void AssignFromConfiguration(IConfiguration configuration, ICollection<ConfigParsingDiagnostic>? diagnostics = null)
	{
		if (_setting.ConfigurationKey is not { } key)
			return;

		if (_setting.ReadConfiguration is { } read)
		{
			var value = read(configuration, key, _setting.Name, diagnostics);

			if (value is not null)
				Assign(value, ConfigSource.IConfiguration);

			return;
		}

		// Values are only ever read as strings, which keeps this trim and AOT compatible.
		var lookup = configuration.GetValue<string>(key);

		if (lookup is null)
			return;

		AssignFromText(lookup, ConfigSource.IConfiguration, diagnostics);
	}

	internal override void CopyFrom(ElasticOpenTelemetryOptions options, ICollection<ConfigParsingDiagnostic>? diagnostics = null)
	{
		var value = _setting.FromOptionsWithDiagnostics is { } withDiagnostics
			? withDiagnostics(options, diagnostics)
			: _setting.FromOptions is { } fromOptions ? fromOptions(options) : default;

		if (value is null)
			return;

		Assign(value, ConfigSource.Options);
	}

	/// <summary>
	/// Sets the value and source. A lower-precedence source cannot overwrite a
	/// higher-precedence one — precedence is defined by <see cref="ConfigSource"/> ordinal.
	/// Uses strict less-than so that same-source updates (e.g. successive CentralConfig
	/// pushes) are permitted.
	/// </summary>
	private void Assign(T value, ConfigSource source)
	{
		lock (_lock)
		{
			if (source < Source)
				return;

			Value = value;
			Source = source;

			if (source != ConfigSource.CentralConfig)
				_localValue = value;
		}
	}

	/// <summary>
	/// Returns a consistent snapshot of both <see cref="Value"/> and <see cref="Source"/>.
	/// </summary>
	internal (T? Value, ConfigSource Source) Snapshot()
	{
		lock (_lock)
			return (Value, Source);
	}

	internal override ConfigSource SnapshotSource() => Snapshot().Source;

	// The value compared for equality is the locally configured one (so central config is ignored), falling
	// back to the declared default (so an unparseable value assigned as null compares as "not configured").
	private T? LocalValueOrDefault => LocalValue ?? _setting.Default;

	internal override bool LocalValueEquals(ConfigCell other) =>
		other is ConfigCell<T> typed && _setting.Comparer.Equals(LocalValueOrDefault!, typed.LocalValueOrDefault!);

	internal override int GetLocalValueHashCode()
	{
		var value = LocalValueOrDefault;
		return value is null ? 0 : _setting.Comparer.GetHashCode(value);
	}

	public override string ToString()
	{
		var (value, source) = Snapshot();
		return $"{Key}: '{(value == null ? "<null>" : Redacted(value))}' from [{source}]";
	}

	private object Redacted(T value) =>
		_setting.Format is { } format ? format(value) :
		_setting.Redact is { } redact ? redact(value?.ToString() ?? string.Empty) : value!;
}
