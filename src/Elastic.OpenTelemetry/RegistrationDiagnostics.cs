// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Runtime.CompilerServices;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Elastic.OpenTelemetry;

/// <summary>
/// Shared diagnostics for the extension method overloads which register Elastic Distribution of
/// OpenTelemetry (EDOT) .NET defaults. Each extension class holds one instance for the type it extends.
/// </summary>
/// <remarks>
/// <para>
///   An overload validates its own arguments and then calls <c>CreateBuilderOptions</c>, passing its parameters in declaration
///   order. That one call:
/// </para>
/// <list type="number">
///   <item>Writes the bootstrap log line for the invocation, when bootstrap logging is enabled.</item>
///   <item>Returns the <see cref="BuilderOptions{T}"/> to hand to the <c>...Core</c> method, carrying any user-provided
///   configuration callback and the name of the overload, which is used when logging the caller.</item>
/// </list>
/// <para>
///   The name of the overload and the names of its parameters are captured by the compiler at the call site and are
///   used for diagnostics only. They match the declaration when <c>CreateBuilderOptions</c> is called directly from the overload
///   with the parameters themselves as the arguments.
/// </para>
/// </remarks>
/// <typeparam name="TReceiver">The type which the extension methods of the extensions class extend.</typeparam>
/// <param name="extensionsClass">The static class which declares the extension methods.</param>
internal sealed class RegistrationDiagnostics<TReceiver>(Type extensionsClass) where TReceiver : class
{
	// FullName may return null so we fallback to Name when required.
	private readonly string _className = extensionsClass.FullName ?? extensionsClass.Name;

	/// <summary>
	/// Creates builder options for an overload declared as <c>Method(this TReceiver receiver)</c>.
	/// </summary>
	public BuilderOptions<TBuilder> CreateBuilderOptions<TBuilder>(
		TReceiver receiver,
		[CallerMemberName] string method = "",
		[CallerArgumentExpression(nameof(receiver))] string receiverName = "")
		where TBuilder : class =>
		CreateBuilderOptionsCore<TBuilder>(method, receiver, receiverName);

	/// <summary>
	/// Creates builder options for an overload declared as <c>Method(this TReceiver receiver, Action&lt;TBuilder&gt; configureBuilder)</c>.
	/// </summary>
	public BuilderOptions<TBuilder> CreateBuilderOptions<TBuilder>(
		TReceiver receiver,
		Action<TBuilder> configureBuilder,
		[CallerMemberName] string method = "",
		[CallerArgumentExpression(nameof(receiver))] string receiverName = "",
		[CallerArgumentExpression(nameof(configureBuilder))] string configureBuilderName = "")
		where TBuilder : class =>
		CreateBuilderOptionsCore(method, receiver, receiverName,
			configureBuilder: configureBuilder, configureBuilderName: configureBuilderName);

	/// <summary>
	/// Creates builder options for an overload declared as <c>Method(this TReceiver receiver, ElasticOpenTelemetryOptions options)</c>.
	/// </summary>
	public BuilderOptions<TBuilder> CreateBuilderOptions<TBuilder>(
		TReceiver receiver,
		ElasticOpenTelemetryOptions options,
		[CallerMemberName] string method = "",
		[CallerArgumentExpression(nameof(receiver))] string receiverName = "",
		[CallerArgumentExpression(nameof(options))] string optionsName = "")
		where TBuilder : class =>
		CreateBuilderOptionsCore<TBuilder>(method, receiver, receiverName,
			options: options, optionsName: optionsName);

	/// <summary>
	/// Creates builder options for an overload declared as
	/// <c>Method(this TReceiver receiver, ElasticOpenTelemetryOptions options, Action&lt;TBuilder&gt; configureBuilder)</c>.
	/// </summary>
	public BuilderOptions<TBuilder> CreateBuilderOptions<TBuilder>(
		TReceiver receiver,
		ElasticOpenTelemetryOptions options,
		Action<TBuilder> configureBuilder,
		[CallerMemberName] string method = "",
		[CallerArgumentExpression(nameof(receiver))] string receiverName = "",
		[CallerArgumentExpression(nameof(options))] string optionsName = "",
		[CallerArgumentExpression(nameof(configureBuilder))] string configureBuilderName = "")
		where TBuilder : class =>
		CreateBuilderOptionsCore(method, receiver, receiverName,
			options: options, optionsName: optionsName,
			configureBuilder: configureBuilder, configureBuilderName: configureBuilderName);

	/// <summary>
	/// Creates builder options for an overload declared as <c>Method(this TReceiver receiver, IConfiguration configuration)</c>.
	/// </summary>
	public BuilderOptions<TBuilder> CreateBuilderOptions<TBuilder>(
		TReceiver receiver,
		IConfiguration configuration,
		[CallerMemberName] string method = "",
		[CallerArgumentExpression(nameof(receiver))] string receiverName = "",
		[CallerArgumentExpression(nameof(configuration))] string configurationName = "")
		where TBuilder : class =>
		CreateBuilderOptionsCore<TBuilder>(method, receiver, receiverName,
			configurationName: configurationName);

	/// <summary>
	/// Creates builder options for an overload declared as
	/// <c>Method(this TReceiver receiver, IConfiguration configuration, Action&lt;TBuilder&gt; configureBuilder)</c>.
	/// </summary>
	public BuilderOptions<TBuilder> CreateBuilderOptions<TBuilder>(
		TReceiver receiver,
		IConfiguration configuration,
		Action<TBuilder> configureBuilder,
		[CallerMemberName] string method = "",
		[CallerArgumentExpression(nameof(receiver))] string receiverName = "",
		[CallerArgumentExpression(nameof(configuration))] string configurationName = "",
		[CallerArgumentExpression(nameof(configureBuilder))] string configureBuilderName = "")
		where TBuilder : class =>
		CreateBuilderOptionsCore(method, receiver, receiverName,
			configurationName: configurationName,
			configureBuilder: configureBuilder, configureBuilderName: configureBuilderName);

	/// <summary>
	/// Creates builder options for an overload declared as
	/// <c>Method(this TReceiver receiver, IConfiguration configuration, ElasticOpenTelemetryOptions options)</c>.
	/// </summary>
	public BuilderOptions<TBuilder> CreateBuilderOptions<TBuilder>(
		TReceiver receiver,
		IConfiguration configuration,
		ElasticOpenTelemetryOptions options,
		[CallerMemberName] string method = "",
		[CallerArgumentExpression(nameof(receiver))] string receiverName = "",
		[CallerArgumentExpression(nameof(configuration))] string configurationName = "",
		[CallerArgumentExpression(nameof(options))] string optionsName = "")
		where TBuilder : class =>
		CreateBuilderOptionsCore<TBuilder>(method, receiver, receiverName,
			configurationName: configurationName,
			options: options, optionsName: optionsName);

	/// <summary>
	/// The one implementation behind every shape of overload. A parameter which an overload does not declare
	/// has no name, and is not included in the name of the overload.
	/// </summary>
	private BuilderOptions<TBuilder> CreateBuilderOptionsCore<TBuilder>(
		string method,
		TReceiver receiver,
		string receiverName,
		string? configurationName = null,
		ElasticOpenTelemetryOptions? options = null,
		string? optionsName = null,
		Action<TBuilder>? configureBuilder = null,
		string? configureBuilderName = null)
		where TBuilder : class
	{
		// For example: `OpenTelemetry.TracerProviderBuilderExtensions.WithElasticDefaults(this TracerProviderBuilder builder,
		// ElasticOpenTelemetryOptions options, Action<TracerProviderBuilder> configureBuilder)`.
		// This is used for diagnostics/logging purposes only.
		var calleeName = $"{_className}.{method}(this {typeof(TReceiver).Name} {receiverName}"
			+ (configurationName is null ? string.Empty : $", {nameof(IConfiguration)} {configurationName}")
			+ (optionsName is null ? string.Empty : $", {nameof(ElasticOpenTelemetryOptions)} {optionsName}")
			+ (configureBuilderName is null ? string.Empty : $", Action<{typeof(TBuilder).Name}> {configureBuilderName}")
			+ ")";

		// We don't capture the stack trace here as we'll have that logged deeper in the call stack if needed.
		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log(EntryLine(calleeName, receiver, options));

		// `DeferAddOtlpExporter` and `SkipLogCallerInfo` are only ever set by internal callers of the `...Core` methods.
		return new BuilderOptions<TBuilder>
		{
			UserProvidedConfigureBuilder = configureBuilder,
			CalleeName = calleeName
		};
	}

	/// <summary>
	/// The bootstrap log line written for an invocation of the overload named <paramref name="calleeName"/>.
	/// </summary>
	internal static string EntryLine(string calleeName, TReceiver receiver, ElasticOpenTelemetryOptions? options)
	{
		// Decided by the type being extended, not by the runtime type of the receiver.
		var target = typeof(TReceiver) == typeof(IServiceCollection)
			? "`IServiceCollection`"
			: $"builder with object hash '{RuntimeHelpers.GetHashCode(receiver)}'";

		return $"{calleeName} invoked on {target}." + (options is null ? string.Empty :
			$"{Environment.NewLine}    Invoked with `{nameof(ElasticOpenTelemetryOptions)}` instance '{options.InstanceId}'.");
	}
}
