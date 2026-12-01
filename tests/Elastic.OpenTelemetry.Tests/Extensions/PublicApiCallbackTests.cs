// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using OpenTelemetry;
using Xunit.Abstractions;

namespace Elastic.OpenTelemetry.Tests.Extensions;

[Collection("CompositeLoggerSingleton")]
public class PublicApiCallbackTests(ITestOutputHelper output)
{
	[Theory]
	[MemberData(nameof(PublicApiOverloads.CallbackOverloads), MemberType = typeof(PublicApiOverloads))]
	public void FirstRegistration_InvokesCallbackExactlyOnce(string extensionClass, string method, string parameters)
	{
		var overload = PublicApiOverloads.Default.Find(extensionClass, method, parameters);
		var arguments = PublicApiOverloads.CreateArguments(overload);
		var callbackBuilderType = overload.GetParameters()[^1].ParameterType.GetGenericArguments()[0];
		var calls = 0;

		// Callbacks are the final parameter. Action<T> contravariance lets one Action<object> handle every builder type.
		arguments[^1] = (Action<object>)(builder =>
		{
			// The SDK supplies concrete implementations of the declared builder abstractions.
			Assert.IsType(callbackBuilderType, builder, exactMatch: false);
			calls++;
		});

		Assert.Null(PublicApiOverloads.Invoke(overload, arguments));
		Assert.Equal(1, calls);
	}

	[Theory]
	[MemberData(nameof(PublicApiOverloads.OptionsAndCallbackOverloads), MemberType = typeof(PublicApiOverloads))]
	public void FirstRegistration_InvokesCallbackBeforeAddingOtlpExporters(string extensionClass, string method, string parameters)
	{
		const string addedExporter = "Added OTLP exporter for ";

		var overload = PublicApiOverloads.Default.Find(extensionClass, method, parameters);
		var arguments = PublicApiOverloads.CreateArguments(overload);
		var logger = new TestLogger(output);

		// Explicit options attach the logger without priming the receiver, preserving its first registration.
		var options = new ElasticOpenTelemetryOptions
		{
			AdditionalLogger = logger,
			SkipInstrumentationAssemblyScanning = true
		};

		var optionsIndex = Array.FindIndex(overload.GetParameters(), parameter => parameter.ParameterType == typeof(ElasticOpenTelemetryOptions));
		arguments[optionsIndex] = options;

		var calls = 0;

		arguments[^1] = (Action<object>)(_ =>
		{
			calls++;
			// These diagnostics are emitted after exporter registration, so none may exist while the callback runs.
			Assert.DoesNotContain(logger.Messages, message => message.Contains(addedExporter));
		});

		try
		{
			Assert.Null(PublicApiOverloads.Invoke(overload, arguments));

			Assert.Equal(1, calls);
			var expectedExporters = overload.GetParameters()[^1].ParameterType == typeof(Action<IOpenTelemetryBuilder>) ? 3 : 1;
			Assert.Equal(expectedExporters, logger.Messages.Count(message => message.Contains(addedExporter)));
		}
		finally
		{
			if (ElasticOpenTelemetry.TryGetExistingComponents(new CompositeElasticOpenTelemetryOptions(options), null, out var components))
				components.Dispose();
		}
	}
}
