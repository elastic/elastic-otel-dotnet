// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Resources;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using Xunit.Abstractions;

namespace Elastic.OpenTelemetry.Tests.Extensions;

/// <summary>
/// Registration-level tests for the order in which EDOT defaults are applied to the OpenTelemetry SDK builders:
/// resource defaults, then OTLP exporter options, then signal-specific defaults, then the user callback and,
/// last, the OTLP exporter.
/// </summary>
/// <remarks>
/// Every public entry path is exercised through the same assertions. Nothing here matches on diagnostic log
/// text (other than the two tests that pin a warning) and nothing opens a socket: <see cref="OtlpCapture"/>
/// stands in for the OTLP endpoint through <see cref="OtlpExporterOptions.HttpClientFactory"/>.
/// </remarks>
[Collection("CompositeLoggerSingleton")]
public class ElasticDefaultsPipelineTests(ITestOutputHelper output)
{
	private const string ElasticUserAgentPrefix = "elastic-otlp-dotnet/";
	private const string DistroNameAttribute = "telemetry.distro.name";
	private const string OptionsDifferWarning = "differ from the options already in use";

	private readonly ITestOutputHelper _output = output;

	/// <summary>The public entry paths through which a consumer can apply EDOT defaults.</summary>
	public enum Entry
	{
		/// <summary><c>Sdk.CreateTracerProviderBuilder().WithElasticDefaults(...)</c></summary>
		TracerProviderBuilder,

		/// <summary><c>Sdk.CreateMeterProviderBuilder().WithElasticDefaults(...)</c></summary>
		MeterProviderBuilder,

		/// <summary><c>services.AddOpenTelemetry().WithLogging(l => l.WithElasticDefaults(...))</c></summary>
		LoggerProviderBuilder,

		/// <summary><c>services.AddOpenTelemetry().WithElasticDefaults(...)</c></summary>
		OpenTelemetryBuilderWithElasticDefaults,

		/// <summary><c>services.AddOpenTelemetry().WithElasticTracing(...)</c></summary>
		OpenTelemetryBuilderWithElasticTracing,

		/// <summary><c>services.AddOpenTelemetry().WithElasticMetrics(...)</c></summary>
		OpenTelemetryBuilderWithElasticMetrics,

		/// <summary><c>services.AddOpenTelemetry().WithElasticLogging(...)</c></summary>
		OpenTelemetryBuilderWithElasticLogging,

		/// <summary><c>services.AddElasticOpenTelemetry(...)</c></summary>
		ServiceCollection,

		/// <summary><c>hostApplicationBuilder.AddElasticOpenTelemetry(...)</c></summary>
		HostApplicationBuilder
	}

	public static TheoryData<Entry> AllEntries => ToTheoryData(Enum.GetValues<Entry>());

	/// <summary><c>WithElasticLogging</c> has no overload that accepts configuration, so it cannot opt out of the exporter.</summary>
	public static TheoryData<Entry> EntriesAcceptingOptions =>
		ToTheoryData(Enum.GetValues<Entry>().Where(e => e is not Entry.OpenTelemetryBuilderWithElasticLogging));

	// ---------------------------------------------------------------------------------------------------------
	// Defaults: what every entry path must register.
	// ---------------------------------------------------------------------------------------------------------

	[Theory]
	[MemberData(nameof(AllEntries))]
	public void EveryEntryPath_AppliesTheSignalDefaults_AndOneOtlpExporterPerSignal(Entry entry)
	{
		using var built = Build(entry);

		var (traces, metrics, logs) = SignalsCoveredBy(entry);

		Assert.Equal(traces ? 1 : 0, built.TraceExporters);
		Assert.Equal(metrics ? 1 : 0, built.MetricExporters);
		Assert.Equal(logs ? 1 : 0, built.LogExporters);

		if (traces)
			Assert.Equal("elastic", ResourceAttribute(built.TracerProvider!, DistroNameAttribute));

		if (metrics)
		{
			Assert.Equal("elastic", ResourceAttribute(built.MeterProvider!, DistroNameAttribute));
			Assert.Equal(MetricReaderTemporalityPreference.Delta, Options<MetricReaderOptions>(built).TemporalityPreference);
		}

		if (logs)
		{
			Assert.Equal("elastic", ResourceAttribute(built.LoggerProvider!, DistroNameAttribute));
			Assert.True(Options<OpenTelemetryLoggerOptions>(built).IncludeFormattedMessage);
			Assert.True(Options<OpenTelemetryLoggerOptions>(built).IncludeScopes);
		}
	}

	/// <summary>
	/// Defect 2: the Elastic OTLP user agent was only configured by <c>AddElasticOpenTelemetry</c> and by the
	/// standalone provider builders. The <see cref="IOpenTelemetryBuilder"/> paths assumed a caller had done it.
	/// </summary>
	[Theory]
	[MemberData(nameof(AllEntries))]
	public void EveryEntryPath_ConfiguresTheElasticOtlpUserAgent(Entry entry)
	{
		using var built = Build(entry);

		Assert.StartsWith(ElasticUserAgentPrefix, Options<OtlpExporterOptions>(built).UserAgentProductIdentifier);
	}

	[Theory]
	[MemberData(nameof(EntriesAcceptingOptions))]
	public void SkipOtlpExporter_AddsNoOtlpExporter_ButStillAppliesTheDefaults(Entry entry)
	{
		using var built = Build(entry, skipOtlpExporter: true);

		var (traces, metrics, logs) = SignalsCoveredBy(entry);

		Assert.Equal(0, built.Otlp.ExportersBuilt);

		if (traces)
			Assert.Equal("elastic", ResourceAttribute(built.TracerProvider!, DistroNameAttribute));

		if (metrics)
			Assert.Equal(MetricReaderTemporalityPreference.Delta, Options<MetricReaderOptions>(built).TemporalityPreference);

		if (logs)
			Assert.True(Options<OpenTelemetryLoggerOptions>(built).IncludeFormattedMessage);
	}

	// ---------------------------------------------------------------------------------------------------------
	// Idempotency: "already applied here?"
	// ---------------------------------------------------------------------------------------------------------

	/// <summary>
	/// Defect 1: idempotency was keyed on the builder instance, but the hosting paths get a fresh builder on
	/// every call, so applying the defaults twice to one <see cref="IServiceCollection"/> added two exporters.
	/// For the standalone builders "twice" means twice on the same builder instance.
	/// </summary>
	[Theory]
	[MemberData(nameof(AllEntries))]
	public void EveryEntryPath_AppliedTwice_StillAddsOneOtlpExporterPerSignal(Entry entry)
	{
		using var built = Build(entry, times: 2);

		var (traces, metrics, logs) = SignalsCoveredBy(entry);

		Assert.Equal(traces ? 1 : 0, built.TraceExporters);
		Assert.Equal(metrics ? 1 : 0, built.MetricExporters);
		Assert.Equal(logs ? 1 : 0, built.LogExporters);
	}

	/// <summary>Defect 1, as seen on the wire: one span must produce one export request.</summary>
	[Fact]
	public void AddElasticOpenTelemetry_CalledTwice_ExportsEachSpanOnce_WithTheElasticUserAgent()
	{
		var sourceName = NewName();
		using var source = new ActivitySource(sourceName);
		var otlp = new OtlpCapture();

		var services = new ServiceCollection();
		services.Configure<OtlpExporterOptions>(otlp.Configure);

		services.AddElasticOpenTelemetry();
		services.AddElasticOpenTelemetry();
		services.AddOpenTelemetry().WithTracing(t => t.AddSource(sourceName));

		using var serviceProvider = services.BuildServiceProvider();
		var tracerProvider = serviceProvider.GetRequiredService<TracerProvider>();

		using (source.StartActivity("probe"))
		{ }

		tracerProvider.ForceFlush(10_000);

		var request = Assert.Single(otlp.RequestsTo("/v1/traces", containing: sourceName));
		Assert.StartsWith(ElasticUserAgentPrefix, request.UserAgent);
	}

	/// <summary>Defect 2, as seen on the wire.</summary>
	[Fact]
	public void WithElasticDefaults_OnOpenTelemetryBuilder_ExportsWithTheElasticUserAgent()
	{
		var sourceName = NewName();
		using var source = new ActivitySource(sourceName);
		var otlp = new OtlpCapture();

		var services = new ServiceCollection();
		services.Configure<OtlpExporterOptions>(otlp.Configure);

		services.AddOpenTelemetry().WithElasticDefaults(b => b.WithTracing(t => t.AddSource(sourceName)));

		using var serviceProvider = services.BuildServiceProvider();
		var tracerProvider = serviceProvider.GetRequiredService<TracerProvider>();

		using (source.StartActivity("probe"))
		{ }

		tracerProvider.ForceFlush(10_000);

		var request = Assert.Single(otlp.RequestsTo("/v1/traces", containing: sourceName));
		Assert.StartsWith(ElasticUserAgentPrefix, request.UserAgent);
	}

	[Fact]
	public void DifferentEntryPaths_OnOneServiceCollection_AddOneOtlpExporterPerSignal()
	{
		using var built = BuildHosted(services =>
		{
			services.AddOpenTelemetry().WithElasticTracing();
			services.AddOpenTelemetry().WithElasticDefaults();
			services.AddElasticOpenTelemetry();
			services.AddOpenTelemetry().WithTracing(t => t.WithElasticDefaults());
		});

		Assert.Equal(1, built.TraceExporters);
		Assert.Equal(1, built.MetricExporters);
		Assert.Equal(1, built.LogExporters);
	}

	[Fact]
	public void TwoServiceCollections_EachGetTheirOwnOtlpExporters()
	{
		using var first = BuildHosted(services => services.AddElasticOpenTelemetry());
		using var second = BuildHosted(services => services.AddElasticOpenTelemetry());

		Assert.Equal((1, 1, 1), (first.TraceExporters, first.MetricExporters, first.LogExporters));
		Assert.Equal((1, 1, 1), (second.TraceExporters, second.MetricExporters, second.LogExporters));
	}

	/// <summary>
	/// A repeated call must not lose the consumer's configuration: the callback of the second call still runs,
	/// but the EDOT defaults and the exporter are not registered again.
	/// </summary>
	[Fact]
	public void AddElasticOpenTelemetry_SecondCallWithCallback_StillInvokesTheCallback_AndAddsNoSecondExporter()
	{
		var callbackInvocations = 0;

		using var built = BuildHosted(services =>
		{
			services.AddElasticOpenTelemetry();
			services.AddElasticOpenTelemetry(_ => callbackInvocations++);
		});

		Assert.Equal(1, callbackInvocations);
		Assert.Equal((1, 1, 1), (built.TraceExporters, built.MetricExporters, built.LogExporters));
	}

	/// <summary>
	/// A second call with different options on one <see cref="IServiceCollection"/> does not replace the
	/// components (and so the options) which the first call registered. Here the first call wins, and the
	/// second call logs one warning, however many signals it configures.
	/// </summary>
	[Fact]
	public void AddElasticOpenTelemetry_SecondCallWithDifferentOptions_KeepsTheFirstCallsOptions_AndLogsOneWarning()
	{
		var logger = new TestLogger(_output);

		using var built = BuildHosted(services =>
		{
			services.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = true });
			services.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = false });
		});

		Assert.Equal(0, built.Otlp.ExportersBuilt);
		Assert.Single(logger.Messages, m => m.Contains(OptionsDifferWarning, StringComparison.Ordinal));
	}

	/// <summary>The warning is only for a call which asks for something other than what is in use.</summary>
	[Fact]
	public void AddElasticOpenTelemetry_SecondCallWithEqualOptions_LogsNoOptionsWarning()
	{
		var logger = new TestLogger(_output);

		using var built = BuildHosted(services =>
		{
			services.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = true });
			services.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = true });
		});

		Assert.DoesNotContain(logger.Messages, m => m.Contains(OptionsDifferWarning, StringComparison.Ordinal));
	}

	[Fact]
	public void SecondCallWithoutOptions_LogsNoOptionsWarning()
	{
		var logger = new TestLogger(_output);

		using var built = BuildHosted(services =>
		{
			services.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = true });
			services.AddOpenTelemetry().WithElasticTracing();
		});

		Assert.DoesNotContain(logger.Messages, m => m.Contains(OptionsDifferWarning, StringComparison.Ordinal));
		Assert.Equal(0, built.Otlp.ExportersBuilt);
	}

	[Fact]
	public void SameTracerProviderBuilder_ConfiguredTwiceWithDifferentOptions_KeepsTheFirstCallsOptions_AndLogsOneWarning()
	{
		var logger = new TestLogger(_output);
		var otlp = new OtlpCapture();

		using var tracerProvider = Sdk.CreateTracerProviderBuilder()
			.ConfigureServices(s => s.Configure<OtlpExporterOptions>(otlp.Configure))
			.WithElasticDefaults(new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = true })
			.WithElasticDefaults(new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = false })
			.Build();

		Assert.Equal(0, otlp.ExportersBuilt);
		Assert.Single(logger.Messages, m => m.Contains(OptionsDifferWarning, StringComparison.Ordinal));
	}

	// ---------------------------------------------------------------------------------------------------------
	// Repeated calls: every callback runs, on every path.
	// ---------------------------------------------------------------------------------------------------------

	/// <summary>The paths on which a consumer can pass a callback, and call again.</summary>
	public enum RepeatedCallEntry
	{
		/// <summary>The same <c>TracerProviderBuilder</c> instance is configured twice.</summary>
		SameTracerProviderBuilder,

		/// <summary>The same <c>IOpenTelemetryBuilder</c> instance is configured twice.</summary>
		SameOpenTelemetryBuilder,

		/// <summary><c>AddElasticOpenTelemetry</c> on one <c>IServiceCollection</c>, twice.</summary>
		ServiceCollection,

		/// <summary><c>AddElasticOpenTelemetry</c> on one <c>IHostApplicationBuilder</c>, twice.</summary>
		HostApplicationBuilder,

		/// <summary><c>AddOpenTelemetry().WithElasticDefaults</c>, twice.</summary>
		OpenTelemetryBuilderWithElasticDefaults,

		/// <summary><c>AddOpenTelemetry().WithElasticTracing</c>, twice.</summary>
		OpenTelemetryBuilderWithElasticTracing,

		/// <summary><c>AddOpenTelemetry().WithElasticMetrics</c>, twice.</summary>
		OpenTelemetryBuilderWithElasticMetrics,

		/// <summary><c>AddOpenTelemetry().WithElasticLogging</c>, twice.</summary>
		OpenTelemetryBuilderWithElasticLogging
	}

	public static TheoryData<RepeatedCallEntry> AllRepeatedCallEntries => ToRepeatedCallTheoryData(Enum.GetValues<RepeatedCallEntry>());

	/// <summary>
	/// Each call's callback runs, in call order, and the second call adds no second OTLP exporter. On `main` the
	/// callback of a second call on the same builder instance was dropped.
	/// </summary>
	[Theory]
	[MemberData(nameof(AllRepeatedCallEntries))]
	public void RepeatedCall_RunsEveryCallback_AndAddsOneOtlpExporterPerSignal(RepeatedCallEntry entry)
	{
		var invocations = new List<string>();
		var options = new ElasticOpenTelemetryOptions { SkipOtlpExporter = false };
		var otlp = new OtlpCapture();
		Built built;

		switch (entry)
		{
			case RepeatedCallEntry.SameTracerProviderBuilder:
				{
					var tracerProvider = Sdk.CreateTracerProviderBuilder()
						.ConfigureServices(s => s.Configure<OtlpExporterOptions>(otlp.Configure))
						.WithElasticDefaults(options, _ => invocations.Add("first"))
						.WithElasticDefaults(options, _ => invocations.Add("second"))
						.Build()!;

					built = new Built(otlp, new ServiceCollection().BuildServiceProvider(), tracerProvider, new ServiceCollection())
					{
						TraceExporters = otlp.ExportersBuilt
					};
					break;
				}

			case RepeatedCallEntry.HostApplicationBuilder:
				{
					var hostBuilder = Host.CreateApplicationBuilder();
					hostBuilder.Services.Configure<OtlpExporterOptions>(otlp.Configure);
					hostBuilder.AddElasticOpenTelemetry(options, _ => invocations.Add("first"));
					hostBuilder.AddElasticOpenTelemetry(options, _ => invocations.Add("second"));

					var host = hostBuilder.Build();
					built = Resolve(otlp, host.Services, host, hostBuilder.Services);
					break;
				}

			case RepeatedCallEntry.SameOpenTelemetryBuilder:
				built = BuildHosted(s =>
				{
					var builder = s.AddOpenTelemetry();
					builder.WithElasticDefaults(options, _ => invocations.Add("first"));
					builder.WithElasticDefaults(options, _ => invocations.Add("second"));
				}, otlp);
				break;

			default:
				built = BuildHosted(s =>
				{
					foreach (var call in new[] { "first", "second" })
					{
						_ = entry switch
						{
							RepeatedCallEntry.ServiceCollection => s.AddElasticOpenTelemetry(options, _ => invocations.Add(call)),
							RepeatedCallEntry.OpenTelemetryBuilderWithElasticDefaults => s.AddOpenTelemetry().WithElasticDefaults(options, _ => invocations.Add(call)),
							RepeatedCallEntry.OpenTelemetryBuilderWithElasticTracing => s.AddOpenTelemetry().WithElasticTracing(_ => invocations.Add(call)),
							RepeatedCallEntry.OpenTelemetryBuilderWithElasticMetrics => s.AddOpenTelemetry().WithElasticMetrics(_ => invocations.Add(call)),
							RepeatedCallEntry.OpenTelemetryBuilderWithElasticLogging => s.AddOpenTelemetry().WithElasticLogging(_ => invocations.Add(call)),
							_ => throw new ArgumentOutOfRangeException(nameof(entry))
						};
					}
				}, otlp);
				break;
		}

		using (built)
		{
			Assert.Equal(["first", "second"], invocations);

			var (traces, metrics, logs) = RepeatedCallSignalsCoveredBy(entry);
			Assert.Equal(traces ? 1 : 0, built.TraceExporters);
			Assert.Equal(metrics ? 1 : 0, built.MetricExporters);
			Assert.Equal(logs ? 1 : 0, built.LogExporters);
		}
	}

	/// <summary>
	/// The callback of a repeated call registers after EDOT's exporter, which the first call added. That is
	/// what the XML remarks of the public overloads document.
	/// </summary>
	[Theory]
	[InlineData(RepeatedCallEntry.SameTracerProviderBuilder)]
	[InlineData(RepeatedCallEntry.ServiceCollection)]
	public void RepeatedCall_Callback_RegistersAfterTheOtlpExporter(RepeatedCallEntry entry)
	{
		var sourceName = NewName();
		using var source = new ActivitySource(sourceName);

		var sequence = new List<string>();
		var otlp = new OtlpCapture
		{
			OnRequest = (path, body) =>
			{
				if (path.EndsWith("/v1/traces", StringComparison.Ordinal) && body.Contains(sourceName, StringComparison.Ordinal))
					sequence.Add("otlp-exporter");
			}
		};

		bool IsProbe(Activity activity) => activity.Source.Name == sourceName;
		void First(TracerProviderBuilder t) => t.AddSource(sourceName).AddProcessor(new RecordingProcessor<Activity>("first-callback", sequence, IsProbe));
		void Second(TracerProviderBuilder t) => t.AddProcessor(new RecordingProcessor<Activity>("second-callback", sequence, IsProbe));
		var options = new ElasticOpenTelemetryOptions { SkipOtlpExporter = false };

		IDisposable owner;
		TracerProvider tracerProvider;

		if (entry is RepeatedCallEntry.SameTracerProviderBuilder)
		{
			tracerProvider = Sdk.CreateTracerProviderBuilder()
				.ConfigureServices(s => s.Configure<OtlpExporterOptions>(otlp.Configure))
				.WithElasticDefaults(options, First)
				.WithElasticDefaults(options, Second)
				.Build()!;

			owner = tracerProvider;
		}
		else
		{
			var services = new ServiceCollection();
			services.Configure<OtlpExporterOptions>(otlp.Configure);
			services.AddElasticOpenTelemetry(options, b => b.WithTracing(First));
			services.AddElasticOpenTelemetry(options, b => b.WithTracing(Second));

			var serviceProvider = services.BuildServiceProvider();
			tracerProvider = serviceProvider.GetRequiredService<TracerProvider>();
			owner = serviceProvider;
		}

		using (owner)
		{
			using (source.StartActivity("probe"))
			{ }

			tracerProvider.ForceFlush(10_000);
		}

		Assert.Equal(["first-callback", "otlp-exporter", "second-callback"], sequence);
	}

	/// <summary>Pins the per-builder duplicate-call detection and its warning. The callback of the second call still runs.</summary>
	[Fact]
	public void SameTracerProviderBuilder_ConfiguredTwice_LogsTheDuplicateCallWarning_AndRunsTheSecondCallback()
	{
		var logger = new TestLogger(_output);
		var options = new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = true };
		var secondCallbackInvoked = false;

		using var tracerProvider = Sdk.CreateTracerProviderBuilder()
			.WithElasticDefaults(options)
			.WithElasticDefaults(options, _ => secondCallbackInvoked = true)
			.Build();

		// On main, the second call on an already configured builder instance was ignored entirely, including its callback.
		Assert.True(secondCallbackInvoked);

		var messages = logger.Messages.ToArray();
		Assert.Contains(messages, m => m.Contains("has already been configured with EDOT defaults", StringComparison.Ordinal));
		Assert.Contains(messages, m => m.Contains("has been called 2 times on the same", StringComparison.Ordinal));
	}

	/// <summary>Pins the existing per-builder duplicate-call detection for the composite builder.</summary>
	[Fact]
	public void SameOpenTelemetryBuilder_ConfiguredTwice_LogsTheDuplicateCallWarning()
	{
		var logger = new TestLogger(_output);
		var options = new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = true };

		var services = new ServiceCollection();
		var builder = services.AddOpenTelemetry();

		builder.WithElasticDefaults(options);
		builder.WithElasticDefaults(options);

		var messages = logger.Messages.ToArray();
		Assert.Contains(messages, m => m.Contains("has already been configured with EDOT defaults", StringComparison.Ordinal));
		Assert.Contains(messages, m => m.Contains("has been called 2 times on the same", StringComparison.Ordinal));
	}

	// ---------------------------------------------------------------------------------------------------------
	// Ordering: EDOT defaults, then the user callback, then the OTLP exporter (PR #325).
	// ---------------------------------------------------------------------------------------------------------

	private static readonly string[] ExpectedSequence = ["user-callback", "otlp-exporter", "after-return"];

	public enum TracingCallbackEntry
	{
		TracerProviderBuilder,
		OpenTelemetryBuilderWithElasticDefaults,
		OpenTelemetryBuilderWithElasticTracing,
		ServiceCollection,
		HostApplicationBuilder
	}

	/// <summary>
	/// The exporter is configured with a simple (synchronous) export processor, so the order in which the
	/// processors observe the end of a span is exactly the order in which they were registered.
	/// </summary>
	[Theory]
	[InlineData(TracingCallbackEntry.TracerProviderBuilder)]
	[InlineData(TracingCallbackEntry.OpenTelemetryBuilderWithElasticDefaults)]
	[InlineData(TracingCallbackEntry.OpenTelemetryBuilderWithElasticTracing)]
	[InlineData(TracingCallbackEntry.ServiceCollection)]
	[InlineData(TracingCallbackEntry.HostApplicationBuilder)]
	public void Tracing_UserCallbackRuns_BeforeTheOtlpExporterIsAdded(TracingCallbackEntry entry)
	{
		var sourceName = NewName();
		using var source = new ActivitySource(sourceName);

		// The EDOT defaults also observe other sources, such as `System.Net.Http`, so anything which did not come
		// from the source created by this test is ignored. That keeps the test independent of tests running in parallel.
		var sequence = new List<string>();
		var otlp = new OtlpCapture
		{
			OnRequest = (path, body) =>
			{
				if (path.EndsWith("/v1/traces", StringComparison.Ordinal) && body.Contains(sourceName, StringComparison.Ordinal))
					sequence.Add("otlp-exporter");
			}
		};

		bool IsProbe(Activity activity) => activity.Source.Name == sourceName;
		void InCallback(TracerProviderBuilder t) => t.AddSource(sourceName).AddProcessor(new RecordingProcessor<Activity>("user-callback", sequence, IsProbe));
		void AfterReturn(TracerProviderBuilder t) => t.AddProcessor(new RecordingProcessor<Activity>("after-return", sequence, IsProbe));

		IDisposable owner;
		TracerProvider tracerProvider;

		if (entry is TracingCallbackEntry.TracerProviderBuilder)
		{
			tracerProvider = Sdk.CreateTracerProviderBuilder()
				.ConfigureServices(s => s.Configure<OtlpExporterOptions>(otlp.Configure))
				.WithElasticDefaults(InCallback)
				.AddProcessor(new RecordingProcessor<Activity>("after-return", sequence, IsProbe))
				.Build()!;

			owner = tracerProvider;
		}
		else if (entry is TracingCallbackEntry.HostApplicationBuilder)
		{
			var hostBuilder = Host.CreateApplicationBuilder();
			hostBuilder.Services.Configure<OtlpExporterOptions>(otlp.Configure);
			hostBuilder.AddElasticOpenTelemetry(b => b.WithTracing(InCallback));
			hostBuilder.Services.AddOpenTelemetry().WithTracing(AfterReturn);

			var host = hostBuilder.Build();
			tracerProvider = host.Services.GetRequiredService<TracerProvider>();
			owner = host;
		}
		else
		{
			var services = new ServiceCollection();
			services.Configure<OtlpExporterOptions>(otlp.Configure);

			var builder = entry switch
			{
				TracingCallbackEntry.OpenTelemetryBuilderWithElasticDefaults => services.AddOpenTelemetry().WithElasticDefaults(b => b.WithTracing(InCallback)),
				TracingCallbackEntry.OpenTelemetryBuilderWithElasticTracing => services.AddOpenTelemetry().WithElasticTracing(InCallback),
				_ => services.AddElasticOpenTelemetry(b => b.WithTracing(InCallback))
			};

			builder.WithTracing(AfterReturn);

			var serviceProvider = services.BuildServiceProvider();
			tracerProvider = serviceProvider.GetRequiredService<TracerProvider>();
			owner = serviceProvider;
		}

		using (owner)
		{
			using (source.StartActivity("probe"))
			{ }

			tracerProvider.ForceFlush(10_000);
		}

		Assert.Equal(ExpectedSequence, sequence);
	}

	[Fact]
	public void Logging_UserCallbackRuns_BeforeTheOtlpExporterIsAdded()
	{
		var categoryName = NewName();
		var sequence = new List<string>();
		var otlp = new OtlpCapture
		{
			OnRequest = (path, body) =>
			{
				if (path.EndsWith("/v1/logs", StringComparison.Ordinal) && body.Contains(categoryName, StringComparison.Ordinal))
					sequence.Add("otlp-exporter");
			}
		};

		bool IsProbe(LogRecord logRecord) => logRecord.CategoryName == categoryName;

		var services = new ServiceCollection();
		services.Configure<OtlpExporterOptions>(otlp.Configure);

		services.AddOpenTelemetry()
			.WithElasticLogging(l => l.AddProcessor(new RecordingProcessor<LogRecord>("user-callback", sequence, IsProbe)))
			.WithLogging(l => l.AddProcessor(new RecordingProcessor<LogRecord>("after-return", sequence, IsProbe)));

		using (var serviceProvider = services.BuildServiceProvider())
		{
			var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(categoryName);
			logger.LogWarning("probe");

			serviceProvider.GetRequiredService<LoggerProvider>().ForceFlush(10_000);
		}

		Assert.Equal(ExpectedSequence, sequence);
	}

	/// <summary>
	/// The user callback runs after the EDOT defaults, so where both set the same thing the consumer wins.
	/// </summary>
	[Fact]
	public void UserCallbackRuns_AfterTheSignalDefaults_SoTheConsumerWins()
	{
		KeyValuePair<string, object>[] customDistroName = [new(DistroNameAttribute, "from-user-callback")];

		using var built = BuildHosted(services => services.AddOpenTelemetry()
			.WithElasticTracing(t => t.ConfigureResource(r => r.AddAttributes(customDistroName)))
			.WithElasticMetrics(m => m.ConfigureServices(s => s.Configure<MetricReaderOptions>(o => o.TemporalityPreference = MetricReaderTemporalityPreference.Cumulative)))
			.WithElasticLogging(l => l.ConfigureServices(s => s.Configure<OpenTelemetryLoggerOptions>(o => o.IncludeScopes = false))));

		Assert.Equal("from-user-callback", ResourceAttribute(built.TracerProvider!, DistroNameAttribute));
		Assert.Equal(MetricReaderTemporalityPreference.Cumulative, Options<MetricReaderOptions>(built).TemporalityPreference);
		Assert.False(Options<OpenTelemetryLoggerOptions>(built).IncludeScopes);
		Assert.True(Options<OpenTelemetryLoggerOptions>(built).IncludeFormattedMessage);
	}

	[Fact]
	public void SignalBuilders_UserCallbackRuns_AfterTheSignalDefaults_SoTheConsumerWins()
	{
		var otlp = new OtlpCapture();
		IServiceProvider? meterServices = null;

		using var meterProvider = Sdk.CreateMeterProviderBuilder()
			.ConfigureServices(s => s.Configure<OtlpExporterOptions>(otlp.Configure))
			.AddInstrumentation(sp => new ServiceProviderProbe(meterServices = sp))
			.WithElasticDefaults(m => m.ConfigureServices(s => s.Configure<MetricReaderOptions>(o => o.TemporalityPreference = MetricReaderTemporalityPreference.Cumulative)))
			.Build();

		using var logging = BuildHosted(services => services.AddOpenTelemetry().WithLogging(l =>
			l.WithElasticDefaults(b => b.ConfigureServices(s => s.Configure<OpenTelemetryLoggerOptions>(o => o.IncludeScopes = false)))));

		Assert.Equal(MetricReaderTemporalityPreference.Cumulative,
			meterServices!.GetRequiredService<IOptionsMonitor<MetricReaderOptions>>().CurrentValue.TemporalityPreference);
		Assert.False(Options<OpenTelemetryLoggerOptions>(logging).IncludeScopes);
	}

	// ---------------------------------------------------------------------------------------------------------
	// Disabled signals.
	// ---------------------------------------------------------------------------------------------------------

	[Theory]
	[InlineData("OTEL_DOTNET_AUTO_LOGS_ILOGGER_INSTRUMENTATION_ENABLED=false", false)]
	[InlineData("OTEL_DOTNET_AUTO_LOGS_ILOGGER_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_LOGS_NLOG_INSTRUMENTATION_ENABLED=true", false)]
	[InlineData("OTEL_DOTNET_AUTO_LOGS_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_LOGS_NLOG_INSTRUMENTATION_ENABLED=true", false)]
	[InlineData("OTEL_DOTNET_AUTO_LOGS_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_LOGS_ILOGGER_INSTRUMENTATION_ENABLED=true", true)]
	public void LegacyLogSwitches_PreserveHostedProviderAndExportSelection(string variables, bool logsEnabled)
	{
		var environment = new Hashtable();
		foreach (var variable in variables.Split(';'))
		{
			var pair = variable.Split('=', 2);
			environment[pair[0]] = pair[1];
		}
		var options = new CompositeElasticOpenTelemetryOptions(environment);
		using var built = BuildHosted(services =>
		{
			services.AddLogging();
			services.AddElasticOpenTelemetryCore(options, default);
		});
		var category = NewName();
		built.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category).LogWarning("probe");
		built.LoggerProvider?.ForceFlush(10_000);

		Assert.Equal(logsEnabled, built.LoggerProvider is not null);
		Assert.Equal(logsEnabled ? 1 : 0, built.LogExporters);
		Assert.Equal(logsEnabled ? 1 : 0, built.Otlp.RequestsTo("/v1/logs", containing: category).Length);
	}

	[Fact]
	public void DisabledSignal_IsNotConfigured_OnTheCompositePath()
	{
		// Signals can only be disabled through environment variables, which the internal constructor accepts for tests.
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ "OTEL_DOTNET_AUTO_METRICS_INSTRUMENTATION_ENABLED", "false" }
		});

		using var built = BuildHosted(services => services.AddElasticOpenTelemetryCore(options, default));

		Assert.Equal(1, built.TraceExporters);
		Assert.Equal(0, built.MetricExporters);
		Assert.Equal(1, built.LogExporters);
		Assert.Null(built.MeterProvider);
	}

	// Pins the assumption in `SignalBuilder.ApplySignalDefaults`: the upstream `ConfigureServices` invokes its callback
	// synchronously, so the pipeline can find the `IServiceCollection` and detect repeated registrations.
	[Theory]
	[InlineData("Traces")]
	[InlineData("Metrics")]
	[InlineData("Logs")]
	public void UpstreamBuilders_ExposeTheServiceCollectionSynchronously(string signalName)
	{
		var signal = Enum.Parse<Signals>(signalName);
		var services = new ServiceCollection();
		var builder = services.AddOpenTelemetry();

		_ = signal switch
		{
			Signals.Traces => builder.WithElasticTracing(),
			Signals.Metrics => builder.WithElasticMetrics(),
			_ => builder.WithElasticLogging()
		};

		Assert.True(SignalRegistrations.TryGet(services, out var registrations));
		Assert.False(registrations.TryClaimDefaults(signal));
	}

	[Fact]
	public void DisabledSignal_ReturnsEarly_OnTheSignalBuilder()
	{
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ "OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED", "false" }
		});

		var otlp = new OtlpCapture();
		var callbackInvoked = false;

		var builder = Sdk.CreateTracerProviderBuilder()
			.ConfigureServices(s => s.Configure<OtlpExporterOptions>(otlp.Configure));

		builder.WithElasticDefaultsCore(options, null, null, new() { UserProvidedConfigureBuilder = _ => callbackInvoked = true });

		using var tracerProvider = builder.Build();

		Assert.False(callbackInvoked);
		Assert.Equal(0, otlp.ExportersBuilt);
		Assert.Null(ResourceAttribute(tracerProvider, DistroNameAttribute));
	}

	[Fact]
	public void SignalsNone_SkipsBootstrap_OnTheCompositePath()
	{
		// NOTE: Disabling the three signals one by one does not produce `Signals.None`, because `Signals.All` is `~0`.
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ "OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED", "false" }
		});

		var callbackInvoked = false;

		using var built = BuildHosted(services =>
			services.AddOpenTelemetry().WithElasticDefaultsCore(options, new() { UserProvidedConfigureBuilder = _ => callbackInvoked = true }));

		Assert.False(callbackInvoked);
		Assert.Equal(0, built.Otlp.ExportersBuilt);
		Assert.Null(built.TracerProvider);
		Assert.Null(built.MeterProvider);
		Assert.Null(built.LoggerProvider);
		Assert.DoesNotContain(built.Registered, d => d.ServiceType == typeof(ElasticOpenTelemetryComponents));
	}

	/// <summary>
	/// Pins what <c>AddElasticOpenTelemetry</c> has always done: the OTLP exporter options are registered ahead of
	/// the <c>Signals.None</c> early return, so a consumer who adds their own OTLP exporter still sends the
	/// Elastic user agent.
	/// </summary>
	[Fact]
	public void SignalsNone_ViaAddElasticOpenTelemetry_StillConfiguresTheElasticOtlpUserAgent()
	{
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ "OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED", "false" }
		});

		using var built = BuildHosted(services => services.AddElasticOpenTelemetryCore(options, default));

		Assert.Equal(0, built.Otlp.ExportersBuilt);
		Assert.StartsWith(ElasticUserAgentPrefix, Options<OtlpExporterOptions>(built).UserAgentProductIdentifier);
	}

	// ---------------------------------------------------------------------------------------------------------
	// Resource precedence, lowest to highest: detectors, then OTEL_RESOURCE_ATTRIBUTES and OTEL_SERVICE_NAME,
	// then application code.
	// ---------------------------------------------------------------------------------------------------------

	public enum ResourceEntry
	{
		TracerProviderBuilder,
		MeterProviderBuilder,
		OpenTelemetryBuilderWithElasticDefaults,
		ServiceCollection
	}

	public static TheoryData<ResourceEntry> AllResourceEntries
	{
		get
		{
			var data = new TheoryData<ResourceEntry>();

			foreach (var entry in Enum.GetValues<ResourceEntry>())
				data.Add(entry);

			return data;
		}
	}

	/// <summary>
	/// <c>host.name</c> is supplied by the host detector and by the environment, so the environment wins.
	/// <c>process.runtime.name</c> is supplied by the process runtime detector, the environment and application code, so
	/// application code wins. <c>service.name</c> comes from <c>OTEL_SERVICE_NAME</c> because application code did not set it.
	/// The SDK's environment detectors read the <see cref="IConfiguration"/> in the provider's services, which avoids
	/// mutating the environment of the test process. On `main` the NuGet path had the detectors above the environment.
	/// </summary>
	[Theory]
	[MemberData(nameof(AllResourceEntries))]
	public void ResourcePrecedence_DetectorsThenEnvironmentThenApplicationCode(ResourceEntry entry)
	{
		var (providers, owner) = BuildResourceProviders(entry, EnvironmentConfiguration, r => r.AddAttributes(
		[
			new(ProcessRuntimeNameAttribute, "from-application"),
			new(MarkerAttribute, "from-application")
		]));

		using (owner)
		{
			Assert.NotEmpty(providers);

			foreach (var provider in providers)
			{
				// The environment beats the detector (the host detector supplies the machine name).
				Assert.Equal("from-environment", ResourceAttribute(provider, "host.name"));

				// Application code beats the environment, and the detector.
				Assert.Equal("from-application", ResourceAttribute(provider, ProcessRuntimeNameAttribute));
				Assert.Equal("from-application", ResourceAttribute(provider, MarkerAttribute));

				// OTEL_SERVICE_NAME applies when application code does not set the service name.
				Assert.Equal("from-environment-service", ResourceAttribute(provider, "service.name"));
			}
		}
	}

	[Theory]
	[MemberData(nameof(AllResourceEntries))]
	public void ResourcePrecedence_ApplicationCodeBeatsOtelServiceName(ResourceEntry entry)
	{
		var (providers, owner) = BuildResourceProviders(entry, EnvironmentConfiguration, r => r.AddService("from-application-service"));

		using (owner)
		{
			Assert.NotEmpty(providers);

			foreach (var provider in providers)
				Assert.Equal("from-application-service", ResourceAttribute(provider, "service.name"));
		}
	}

	/// <summary>
	/// The profiler install already used this order. The upstream auto-instrumentation builds the resource in
	/// <c>ResourceConfigurator.CreateResourceBuilder</c> (v1.20.0, the version EDOT builds against): the enabled detectors, then
	/// the environment variable detector, then its own attributes, and only then it invokes the plugins. This reproduces that
	/// order and hands the builder to the same call as <c>AutoInstrumentationPlugin.ConfigureResource</c> makes, so
	/// it covers EDOT's part: nothing it adds may lift the detectors above the environment.
	/// </summary>
	[Fact]
	public void ProfilerInstallPath_ResourceOrder_KeepsTheEnvironmentAboveTheDetectors()
	{
		var upstream = ResourceBuilder.CreateEmpty()
			.AddDetector(new FixedDetector("host.name", Environment.MachineName))
			.AddEnvironmentVariableDetector();

		var components = ElasticOpenTelemetry.Bootstrap(SdkActivationMethod.NuGet,
			new CompositeElasticOpenTelemetryOptions(new ElasticOpenTelemetryOptions { SkipOtlpExporter = true }), null);

		// What `AutoInstrumentationPlugin.ConfigureResource` does.
		upstream.WithElasticDefaultsCore(components, null, null);

		using var tracerProvider = Sdk.CreateTracerProviderBuilder()
			.ConfigureServices(s => s.AddSingleton(EnvironmentConfiguration))
			.SetResourceBuilder(upstream)
			.Build()!;

		Assert.Equal("from-environment", ResourceAttribute(tracerProvider, "host.name"));
		Assert.Equal("from-environment-service", ResourceAttribute(tracerProvider, "service.name"));
		Assert.Equal("elastic", ResourceAttribute(tracerProvider, DistroNameAttribute));
	}

	private const string ProcessRuntimeNameAttribute = "process.runtime.name";
	private const string MarkerAttribute = "edot.test.marker";

	private static IConfiguration EnvironmentConfiguration => new ConfigurationBuilder()
		.AddInMemoryCollection(new Dictionary<string, string?>
		{
			["OTEL_RESOURCE_ATTRIBUTES"] = $"host.name=from-environment,{ProcessRuntimeNameAttribute}=from-environment,{MarkerAttribute}=from-environment",
			["OTEL_SERVICE_NAME"] = "from-environment-service"
		})
		.Build();

	private static (List<BaseProvider> Providers, IDisposable Owner) BuildResourceProviders(
		ResourceEntry entry, IConfiguration configuration, Action<ResourceBuilder> application)
	{
		var options = new ElasticOpenTelemetryOptions { SkipOtlpExporter = true };

		switch (entry)
		{
			case ResourceEntry.TracerProviderBuilder:
				{
					var provider = Sdk.CreateTracerProviderBuilder()
						.ConfigureServices(s => s.AddSingleton(configuration))
						.WithElasticDefaults(options, t => t.ConfigureResource(application))
						.Build()!;

					return ([provider], provider);
				}

			case ResourceEntry.MeterProviderBuilder:
				{
					var provider = Sdk.CreateMeterProviderBuilder()
						.ConfigureServices(s => s.AddSingleton(configuration))
						.WithElasticDefaults(options, m => m.ConfigureResource(application))
						.Build()!;

					return ([provider], provider);
				}

			default:
				{
					var services = new ServiceCollection();
					services.AddSingleton(configuration);

					if (entry is ResourceEntry.ServiceCollection)
						services.AddElasticOpenTelemetry(options, b => b.ConfigureResource(application));
					else
						services.AddOpenTelemetry().WithElasticDefaults(options, b => b.ConfigureResource(application));

					var serviceProvider = services.BuildServiceProvider();

					return (
						[
							serviceProvider.GetRequiredService<TracerProvider>(),
							serviceProvider.GetRequiredService<MeterProvider>(),
							serviceProvider.GetRequiredService<LoggerProvider>()
						],
						serviceProvider);
				}
		}
	}

	private sealed class FixedDetector(string key, string value) : IResourceDetector
	{
		public Resource Detect() => new([new KeyValuePair<string, object>(key, value)]);
	}

	// ---------------------------------------------------------------------------------------------------------
	// Harness.
	// ---------------------------------------------------------------------------------------------------------

	private static string NewName() => "edot-pipeline-" + Guid.NewGuid().ToString("N");

	private static TheoryData<Entry> ToTheoryData(IEnumerable<Entry> entries)
	{
		var data = new TheoryData<Entry>();

		foreach (var entry in entries)
			data.Add(entry);

		return data;
	}

	private static TheoryData<RepeatedCallEntry> ToRepeatedCallTheoryData(IEnumerable<RepeatedCallEntry> entries)
	{
		var data = new TheoryData<RepeatedCallEntry>();

		foreach (var entry in entries)
			data.Add(entry);

		return data;
	}

	private static (bool Traces, bool Metrics, bool Logs) RepeatedCallSignalsCoveredBy(RepeatedCallEntry entry) => entry switch
	{
		RepeatedCallEntry.SameTracerProviderBuilder or RepeatedCallEntry.OpenTelemetryBuilderWithElasticTracing => (true, false, false),
		RepeatedCallEntry.OpenTelemetryBuilderWithElasticMetrics => (false, true, false),
		RepeatedCallEntry.OpenTelemetryBuilderWithElasticLogging => (false, false, true),
		_ => (true, true, true)
	};

	private static (bool Traces, bool Metrics, bool Logs) SignalsCoveredBy(Entry entry) => entry switch
	{
		Entry.TracerProviderBuilder or Entry.OpenTelemetryBuilderWithElasticTracing => (true, false, false),
		Entry.MeterProviderBuilder or Entry.OpenTelemetryBuilderWithElasticMetrics => (false, true, false),
		Entry.LoggerProviderBuilder or Entry.OpenTelemetryBuilderWithElasticLogging => (false, false, true),
		_ => (true, true, true)
	};

	private static T Options<T>(Built built) where T : class =>
		built.Services.GetRequiredService<IOptionsMonitor<T>>().CurrentValue;

	private static object? ResourceAttribute(BaseProvider provider, string key) =>
		provider.GetResource().Attributes.Where(a => a.Key == key).Select(a => a.Value).SingleOrDefault();

	/// <summary>Applies the EDOT defaults through <paramref name="entry"/> the requested number of times and builds the provider(s).</summary>
	private static Built Build(Entry entry, bool skipOtlpExporter = false, int times = 1)
	{
		var options = new ElasticOpenTelemetryOptions { SkipOtlpExporter = skipOtlpExporter };

		var configuration = new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { ["Elastic:OpenTelemetry:SkipOtlpExporter"] = skipOtlpExporter.ToString() })
			.Build();

		var otlp = new OtlpCapture();
		IServiceProvider? services = null;

		switch (entry)
		{
			case Entry.TracerProviderBuilder:
				{
					var builder = Sdk.CreateTracerProviderBuilder()
						.ConfigureServices(s => s.Configure<OtlpExporterOptions>(otlp.Configure))
						.AddInstrumentation(sp => new ServiceProviderProbe(services = sp));

					for (var i = 0; i < times; i++)
						builder.WithElasticDefaults(options);

					var provider = builder.Build()!;
					return new Built(otlp, services!, provider, new ServiceCollection()) { TracerProvider = provider, TraceExporters = otlp.ExportersBuilt };
				}

			case Entry.MeterProviderBuilder:
				{
					var builder = Sdk.CreateMeterProviderBuilder()
						.ConfigureServices(s => s.Configure<OtlpExporterOptions>(otlp.Configure))
						.AddInstrumentation(sp => new ServiceProviderProbe(services = sp));

					for (var i = 0; i < times; i++)
						builder.WithElasticDefaults(options);

					var provider = builder.Build()!;
					return new Built(otlp, services!, provider, new ServiceCollection()) { MeterProvider = provider, MetricExporters = otlp.ExportersBuilt };
				}

			case Entry.LoggerProviderBuilder:
				// There is no public way to create a standalone `LoggerProviderBuilder`, so consumers reach this
				// overload through `WithLogging`. The EDOT extension is not told about the `IServiceCollection`.
				return BuildHosted(s => s.AddOpenTelemetry().WithLogging(l =>
				{
					for (var i = 0; i < times; i++)
						l.WithElasticDefaults(options);
				}), otlp);

			case Entry.HostApplicationBuilder:
				{
					var hostBuilder = Host.CreateApplicationBuilder();
					hostBuilder.Services.Configure<OtlpExporterOptions>(otlp.Configure);

					for (var i = 0; i < times; i++)
						hostBuilder.AddElasticOpenTelemetry(options);

					var host = hostBuilder.Build();
					return Resolve(otlp, host.Services, host, hostBuilder.Services);
				}

			default:
				return BuildHosted(s =>
				{
					for (var i = 0; i < times; i++)
					{
						_ = entry switch
						{
							Entry.OpenTelemetryBuilderWithElasticDefaults => s.AddOpenTelemetry().WithElasticDefaults(options),
							Entry.OpenTelemetryBuilderWithElasticTracing => skipOtlpExporter
								? s.AddOpenTelemetry().WithElasticTracing(configuration)
								: s.AddOpenTelemetry().WithElasticTracing(),
							Entry.OpenTelemetryBuilderWithElasticMetrics => skipOtlpExporter
								? s.AddOpenTelemetry().WithElasticMetrics(configuration)
								: s.AddOpenTelemetry().WithElasticMetrics(),
							Entry.OpenTelemetryBuilderWithElasticLogging => s.AddOpenTelemetry().WithElasticLogging(),
							Entry.ServiceCollection => s.AddElasticOpenTelemetry(options),
							_ => throw new ArgumentOutOfRangeException(nameof(entry))
						};
					}
				}, otlp);
		}
	}

	private static Built BuildHosted(Action<IServiceCollection> register, OtlpCapture? otlp = null)
	{
		otlp ??= new OtlpCapture();

		var services = new ServiceCollection();
		services.Configure<OtlpExporterOptions>(otlp.Configure);

		register(services);

		var serviceProvider = services.BuildServiceProvider();
		return Resolve(otlp, serviceProvider, serviceProvider, services);
	}

	/// <summary>
	/// Resolves each provider in turn. The OTLP exporters are created when their provider is, which attributes
	/// each exporter to its signal. A host creates the logger provider while it is being built, so the log
	/// exporters are whatever the trace and metric providers do not account for.
	/// </summary>
	private static Built Resolve(OtlpCapture otlp, IServiceProvider services, IDisposable owner, IServiceCollection registered)
	{
		var built = new Built(otlp, services, owner, registered);

		var before = otlp.ExportersBuilt;
		built.TracerProvider = services.GetService<TracerProvider>();
		built.TraceExporters = otlp.ExportersBuilt - before;

		before = otlp.ExportersBuilt;
		built.MeterProvider = services.GetService<MeterProvider>();
		built.MetricExporters = otlp.ExportersBuilt - before;

		built.LoggerProvider = services.GetService<LoggerProvider>();
		built.LogExporters = otlp.ExportersBuilt - built.TraceExporters - built.MetricExporters;

		return built;
	}

	private sealed class Built(OtlpCapture otlp, IServiceProvider services, IDisposable owner, IServiceCollection registered) : IDisposable
	{
		public OtlpCapture Otlp { get; } = otlp;

		public IServiceProvider Services { get; } = services;

		public IServiceCollection Registered { get; } = registered;

		public TracerProvider? TracerProvider { get; set; }

		public MeterProvider? MeterProvider { get; set; }

		public LoggerProvider? LoggerProvider { get; set; }

		public int TraceExporters { get; set; }

		public int MetricExporters { get; set; }

		public int LogExporters { get; set; }

		public void Dispose() => owner.Dispose();
	}

	/// <summary>Captures the <see cref="IServiceProvider"/> of a standalone provider builder.</summary>
	private sealed class ServiceProviderProbe(IServiceProvider serviceProvider)
	{
		public IServiceProvider ServiceProvider { get; } = serviceProvider;
	}

	private sealed class RecordingProcessor<T>(string name, List<string> sequence, Func<T, bool> isProbe) : BaseProcessor<T> where T : class
	{
		public override void OnEnd(T data)
		{
			if (isProbe(data))
				sequence.Add(name);
		}
	}

	/// <summary>
	/// Stands in for the OTLP endpoint. The exporter creates one <see cref="HttpClient"/> when it is constructed,
	/// so the number of clients created is the number of OTLP exporters which were registered.
	/// </summary>
	private sealed class OtlpCapture : HttpMessageHandler
	{
		private readonly ConcurrentQueue<(string Path, string UserAgent, string Body)> _requests = new();
		private int _exportersBuilt;

		/// <summary>Invoked with the path and the body of each export request.</summary>
		public Action<string, string>? OnRequest { get; init; }

		public int ExportersBuilt => Volatile.Read(ref _exportersBuilt);

		/// <summary>
		/// The export requests for a signal which carry <paramref name="containing"/>, such as the name of the
		/// <see cref="ActivitySource"/> created by the test. Names are strings in the OTLP payload, so they can be found
		/// without decoding it.
		/// </summary>
		public (string Path, string UserAgent, string Body)[] RequestsTo(string path, string containing) =>
			[.. _requests.Where(r => r.Path.EndsWith(path, StringComparison.Ordinal) && r.Body.Contains(containing, StringComparison.Ordinal))];

		public void Configure(OtlpExporterOptions options)
		{
			options.Protocol = OtlpExportProtocol.HttpProtobuf;
			options.ExportProcessorType = ExportProcessorType.Simple;
			options.HttpClientFactory = () =>
			{
				Interlocked.Increment(ref _exportersBuilt);
				return new HttpClient(this, disposeHandler: false);
			};
		}

		protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var path = request.RequestUri?.AbsolutePath ?? string.Empty;
			var userAgent = request.Headers.TryGetValues("User-Agent", out var values) ? string.Join(" ", values) : string.Empty;
			var body = string.Empty;

			if (request.Content is not null)
			{
				using var buffer = new MemoryStream();
				request.Content.CopyTo(buffer, null, cancellationToken);
				body = Encoding.Latin1.GetString(buffer.ToArray());
			}

			_requests.Enqueue((path, userAgent, body));
			OnRequest?.Invoke(path, body);

			return new HttpResponseMessage(HttpStatusCode.OK);
		}

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(Send(request, cancellationToken));
	}
}
