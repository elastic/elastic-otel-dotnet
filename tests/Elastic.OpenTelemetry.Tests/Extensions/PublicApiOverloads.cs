// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Reflection;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;

namespace Elastic.OpenTelemetry.Tests.Extensions;

/// <summary>
/// Reflection over the entry overloads of the package: every public extension method on the six
/// extension classes, plus the single internal <c>AddElasticOpenTelemetry(IServiceCollection, IConfiguration, ElasticOpenTelemetryOptions)</c>.
/// Tests are driven from this so that a new overload is covered without anyone remembering to add a row.
/// </summary>
internal static class PublicApiOverloads
{
	public const int ExpectedPublicOverloads = 44;
	public const int ExpectedInternalOverloads = 1;

	private static readonly string[] ExtensionClassNames =
	[
		"OpenTelemetry.OpenTelemetryBuilderExtensions",
		"OpenTelemetry.TracerProviderBuilderExtensions",
		"OpenTelemetry.MeterProviderBuilderExtensions",
		"OpenTelemetry.LoggerProviderBuilderExtensions",
		"Microsoft.Extensions.DependencyInjection.ServiceCollectionExtensions",
		"Microsoft.Extensions.Hosting.HostApplicationBuilderExtensions"
	];

	private static readonly MethodInfo NoOpMethod =
		typeof(PublicApiOverloads).GetMethod(nameof(NoOp), BindingFlags.Static | BindingFlags.NonPublic)!;

	private static readonly Lazy<IReadOnlyDictionary<string, MethodInfo>> DefaultOverloads = new(GetOverloads);

	/// <summary>
	/// The entry overloads keyed by <see cref="Key(MethodInfo)"/>, which is unique per overload.
	/// </summary>
	public static IReadOnlyDictionary<string, MethodInfo> Default => DefaultOverloads.Value;

	private static Dictionary<string, MethodInfo> GetOverloads()
	{
		var distro = typeof(ElasticOpenTelemetryOptions).Assembly;
		var overloads = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);

		foreach (var className in ExtensionClassNames)
		{
			var type = distro.GetType(className, throwOnError: true)!;

			foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
			{
				// Everything public on these classes is an entry overload. The only non-public entry overload is the
				// internal `AddElasticOpenTelemetry`; the `...Core` methods and local functions are not entry overloads.
				if (method.IsPublic || (method.IsAssembly && method.Name == "AddElasticOpenTelemetry"))
					overloads.Add(Key(method), method);
			}
		}

		return overloads;
	}

	/// <summary>
	/// <c>Class.Method(parameter names)</c>, built from parts short enough to be shown in full in test names.
	/// </summary>
	public static string Key(MethodInfo method) => Key(method.DeclaringType!.Name, method.Name, ParameterNames(method));

	private static string Key(string extensionClass, string method, string parameters) => $"{extensionClass}.{method}({parameters})";

	private static string ParameterNames(MethodInfo method) => string.Join(", ", method.GetParameters().Select(p => p.Name));

	/// <summary>
	/// Finds the overload for a row produced by <see cref="Overloads"/> or <see cref="NullArgumentCases"/>.
	/// </summary>
	public static MethodInfo Find(this IReadOnlyDictionary<string, MethodInfo> overloads, string extensionClass, string method, string parameters) =>
		overloads[Key(extensionClass, method, parameters)];

	/// <summary>
	/// The name each overload is expected to report as <c>BuilderOptions.CalleeName</c>, derived from its actual
	/// signature: <c>Namespace.Class.Method(this ReceiverType receiver, Type name, ...)</c>.
	/// </summary>
	public static string ExpectedCalleeName(MethodInfo method)
	{
		var parameters = method.GetParameters()
			.Select((p, i) => $"{(i == 0 ? "this " : string.Empty)}{TypeName(p.ParameterType)} {p.Name}");

		return $"{method.DeclaringType!.FullName}.{method.Name}({string.Join(", ", parameters)})";
	}

	private static string TypeName(Type type) => type.IsGenericType
		? $"{type.Name[..type.Name.IndexOf('`')]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
		: type.Name;

	/// <summary>Creates valid arguments for every parameter of <paramref name="method"/>.</summary>
	public static object?[] CreateArguments(MethodInfo method) =>
		[.. method.GetParameters().Select(p => CreateArgument(p.ParameterType))];

	public static object CreateArgument(Type type)
	{
		if (type == typeof(TracerProviderBuilder))
			return Sdk.CreateTracerProviderBuilder();

		if (type == typeof(MeterProviderBuilder))
			return Sdk.CreateMeterProviderBuilder();

		if (type == typeof(LoggerProviderBuilder))
			return CreateLoggerProviderBuilder();

		if (type == typeof(IOpenTelemetryBuilder))
			return new ServiceCollection().AddOpenTelemetry();

		if (type == typeof(IServiceCollection))
			return new ServiceCollection();

		if (type == typeof(IHostApplicationBuilder))
			return Host.CreateEmptyApplicationBuilder(null);

		if (type == typeof(IConfiguration))
			return new ConfigurationBuilder().Build();

		if (type == typeof(ElasticOpenTelemetryOptions))
			return new ElasticOpenTelemetryOptions();

		if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Action<>))
			return NoOpMethod.MakeGenericMethod(type.GetGenericArguments()).CreateDelegate(type);

		throw new NotSupportedException($"No test argument is defined for a parameter of type '{type}'.");
	}

	/// <summary>
	/// The SDK has no public factory for a standalone <see cref="LoggerProviderBuilder"/>, so one is captured
	/// from an <see cref="IOpenTelemetryBuilder"/>.
	/// </summary>
	public static LoggerProviderBuilder CreateLoggerProviderBuilder()
	{
		LoggerProviderBuilder? captured = null;
		new ServiceCollection().AddOpenTelemetry().WithLogging(builder => captured = builder);
		return captured ?? throw new InvalidOperationException("The logging configuration callback was not invoked synchronously.");
	}

	/// <summary>Invokes <paramref name="method"/> and returns the exception it threw, or <c>null</c>.</summary>
	public static Exception? Invoke(MethodInfo method, object?[] arguments)
	{
		try
		{
			method.Invoke(null, arguments);
			return null;
		}
		catch (TargetInvocationException ex)
		{
			return ex.InnerException;
		}
	}

	/// <summary>
	/// One row per nullable position of every entry overload, as
	/// <c>(extensionClass, method, parameters, nullIndex, trailingNulls)</c>.
	/// With <c>trailingNulls</c> every later argument is null as well, which pins the order in which
	/// arguments are checked (the first null argument must be the one reported).
	/// </summary>
	public static TheoryData<string, string, string, int, bool> NullArgumentCases()
	{
		var data = new TheoryData<string, string, string, int, bool>();

		foreach (var method in Default.Values)
		{
			var count = method.GetParameters().Length;
			var extensionClass = method.DeclaringType!.Name;
			var parameters = ParameterNames(method);

			for (var index = 0; index < count; index++)
			{
				data.Add(extensionClass, method.Name, parameters, index, false);

				// For the last parameter this would be the same case as above.
				if (index < count - 1)
					data.Add(extensionClass, method.Name, parameters, index, true);
			}
		}

		return data;
	}

	/// <summary>One row per entry overload, as <c>(extensionClass, method, parameters)</c>.</summary>
	public static TheoryData<string, string, string> Overloads() => CreateOverloadData(Default.Values);

	public static TheoryData<string, string, string> CallbackOverloads() => CreateOverloadData(Default.Values
		.Where(method => typeof(Delegate).IsAssignableFrom(method.GetParameters()[^1].ParameterType)));

	public static TheoryData<string, string, string> OptionsAndCallbackOverloads() => CreateOverloadData(Default.Values
		.Where(method => typeof(Delegate).IsAssignableFrom(method.GetParameters()[^1].ParameterType) &&
			method.GetParameters().Any(parameter => parameter.ParameterType == typeof(ElasticOpenTelemetryOptions))));

	private static TheoryData<string, string, string> CreateOverloadData(IEnumerable<MethodInfo> methods)
	{
		var data = new TheoryData<string, string, string>();

		// Strings keep theory rows serializable; each test resolves its MethodInfo from the same key.
		foreach (var method in methods)
			data.Add(method.DeclaringType!.Name, method.Name, ParameterNames(method));

		return data;
	}

	/// <summary>Builds the arguments for a <see cref="NullArgumentCases"/> row.</summary>
	public static object?[] CreateArgumentsWithNulls(MethodInfo method, int nullIndex, bool trailingNulls)
	{
		var arguments = CreateArguments(method);

		for (var i = nullIndex; i < arguments.Length; i++)
		{
			if (i == nullIndex || trailingNulls)
				arguments[i] = null;
		}

		return arguments;
	}

	private static void NoOp<T>(T _)
	{
	}
}
