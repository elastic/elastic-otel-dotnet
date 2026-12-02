// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation.Http;
using OpenTelemetry;
using static Elastic.OpenTelemetry.Configuration.EnvironmentVariables;
using static Elastic.OpenTelemetry.Tests.Instrumentation.HttpCaptureTestSupport;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

[Collection("CompositeLoggerSingleton")]
public class HttpServerCaptureLifecycleTests
{
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

	private static ElasticOpenTelemetryComponents CreateComponents(CompositeElasticOpenTelemetryOptions options)
	{
		var logger = new CompositeLogger(options);
		var eventListener = new LoggingEventListener(logger, options);
		return new ElasticOpenTelemetryComponents(logger, eventListener, options);
	}

	private static void AddShared(ElasticOpenTelemetryComponents components)
	{
		using (ElasticOpenTelemetry.Lock.EnterScope())
			ElasticOpenTelemetry.SharedComponents.Add(components);
	}

	// ----- Registration condition -----

	[Fact]
	public void NoCaptureSettingsAndNoOpAmp_RegistersNothing_AndLogsConfiguredAtDebug()
	{
		using var components = HttpCaptureTestSupport.CreateComponents((string[]?)null);
		var logger = new CapturingLogger();

		components.ConfigureHttpServerCapture(logger);

		Assert.Null(components.HttpServerCaptureSubscriber);
		var configured = Assert.Single(logger.WithEventId(230));
		Assert.Equal(LogLevel.Debug, configured.Level);
		Assert.Contains("disabled", configured.Message);
	}

	[Fact]
	public void ExplicitEmptyLists_RegisterNothing()
	{
		using var components = HttpCaptureTestSupport.CreateComponents([], []);

		components.ConfigureHttpServerCapture(new CapturingLogger());

		Assert.Null(components.HttpServerCaptureSubscriber);
	}

	[Fact]
	public void CaptureConfigured_RegistersAndLogsConfiguredAtInformation()
	{
		using var components = HttpCaptureTestSupport.CreateComponents(["X-Request-Id"], ["Content-Type"]);
		var logger = new CapturingLogger();

		components.ConfigureHttpServerCapture(logger);

		var subscriber = components.HttpServerCaptureSubscriber;
		Assert.NotNull(subscriber);
		Assert.True(subscriber.IsSubscribedToAllListeners);
		var configured = Assert.Single(logger.WithEventId(230));
		Assert.Equal(LogLevel.Information, configured.Level);
		Assert.Contains("x-request-id", configured.Message);
		Assert.Contains("content-type", configured.Message);
	}

	[Fact]
	public void OpAmpEnabled_WithNoCaptureSettings_RegistersDormantSubscriber()
	{
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ ELASTIC_OTEL_OPAMP_ENDPOINT, "http://localhost:4320/v1/opamp" },
			{ OTEL_SERVICE_NAME, "capture-tests" },
		});
		options.ResolveOpAmpServiceIdentity();
		using var components = CreateComponents(options);
		var logger = new CapturingLogger();

		components.ConfigureHttpServerCapture(logger);

		Assert.NotNull(components.HttpServerCaptureSubscriber);
		Assert.False(components.TraceSettings.Current.HttpServerCapture.IsEnabled);
		Assert.Equal(LogLevel.Debug, Assert.Single(logger.WithEventId(230)).Level);
	}

	[Fact]
	public void RepeatedRegistration_IsIdempotent_AndConfigurationIsLoggedOnce()
	{
		using var components = HttpCaptureTestSupport.CreateComponents(["x-a"]);
		var logger = new CapturingLogger();

		components.ConfigureHttpServerCapture(logger);
		var first = components.HttpServerCaptureSubscriber;
		components.ConfigureHttpServerCapture(logger);
		components.EnsureHttpServerCaptureRegistered(logger);

		Assert.Same(first, components.HttpServerCaptureSubscriber);
		Assert.Single(logger.WithEventId(230));
	}

	[Fact]
	public void RegistrationThroughWithElasticDefaults_RegistersTheComponentsSubscriber()
	{
		var services = new ServiceCollection();
		services.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = true,
			AdditionalLogger = new CapturingLogger(),
			HttpServer = new() { CaptureRequestHeaders = ["x-registered-through-builder"] }
		}).WithTracing();

		using var provider = services.BuildServiceProvider();
		_ = provider.GetRequiredService<TracerProvider>();
		using var components = provider.GetRequiredService<ElasticOpenTelemetryComponents>();

		Assert.NotNull(components.HttpServerCaptureSubscriber);
	}

	// ----- Disposal -----

	public static TheoryData<bool> DisposalPaths => new() { false, true };

	[Theory]
	[MemberData(nameof(DisposalPaths))]
	public async Task Disposal_FreezesSettings_DeactivatesCapture_AndReleasesSubscriptions(bool async)
	{
		var components = HttpCaptureTestSupport.CreateComponents(["x-disposal"]);

		try
		{
			AddShared(components);
			components.ConfigureHttpServerCapture(new CapturingLogger());
			var subscriber = components.HttpServerCaptureSubscriber!;

			// Other "Microsoft.AspNetCore" listeners may already exist in the test process and be replayed, so
			// compare counts rather than assuming this is the only listener.
			var before = subscriber.ListenerSubscriptionCount;
			using var listener = new DiagnosticListener(HttpServerCaptureSubscriber.AspNetCoreListenerName);
			Assert.Equal(before + 1, subscriber.ListenerSubscriptionCount);
			var final = components.TraceSettings.Current;

			if (async)
				await components.DisposeAsync();
			else
				components.Dispose();

			Assert.Null(components.HttpServerCaptureSubscriber);
			Assert.True(subscriber.IsDisposed);
			Assert.False(subscriber.IsSubscribedToAllListeners);
			Assert.Equal(0, subscriber.ListenerSubscriptionCount);
			Assert.False(components.HttpServerCapture.IsActive);
			Assert.True(components.TraceSettings.IsFrozen);
			Assert.Same(final, components.TraceSettings.Current);
			using (ElasticOpenTelemetry.Lock.EnterScope())
				Assert.DoesNotContain(components, ElasticOpenTelemetry.SharedComponents);

			// A listener created after disposal is not discovered.
			using var later = new DiagnosticListener(HttpServerCaptureSubscriber.AspNetCoreListenerName);
			Assert.Equal(0, subscriber.ListenerSubscriptionCount);
		}
		finally
		{
			components.Dispose();
		}
	}

	[Fact]
	public void RegistrationAfterDisposal_InstallsNothing()
	{
		var components = HttpCaptureTestSupport.CreateComponents(["x-a"]);
		components.Dispose();

		components.ConfigureHttpServerCapture(new CapturingLogger());

		Assert.Null(components.HttpServerCaptureSubscriber);
	}

	[Fact]
	public async Task RegistrationRacingDisposal_LeavesNoLiveSubscription()
	{
		for (var i = 0; i < 100; i++)
		{
			var components = HttpCaptureTestSupport.CreateComponents(["x-race"]);
			using var barrier = new Barrier(2);
			HttpServerCaptureSubscriber? observed = null;

			var register = Task.Run(() =>
			{
				barrier.SignalAndWait();
				components.EnsureHttpServerCaptureRegistered(new CapturingLogger());
				observed = components.HttpServerCaptureSubscriber;
			});
			var dispose = Task.Run(() =>
			{
				barrier.SignalAndWait();
				components.Dispose();
			});

			// WaitAsync throws TimeoutException if the race deadlocks.
			await Task.WhenAll(register, dispose).WaitAsync(Timeout);

			Assert.Null(components.HttpServerCaptureSubscriber);
			Assert.False(components.HttpServerCapture.IsActive);
			if (observed is not null)
			{
				Assert.True(observed.IsDisposed);
				Assert.False(observed.IsSubscribedToAllListeners);
			}
		}
	}

	[Fact]
	public async Task SubscribeRacingDispose_WithReplayedListener_LeavesNoSubscription()
	{
		using var existing = new DiagnosticListener(HttpServerCaptureSubscriber.AspNetCoreListenerName);

		for (var i = 0; i < 100; i++)
		{
			var subscriber = new HttpServerCaptureSubscriber(Registration(["x-race"]), new CapturingLogger());
			using var barrier = new Barrier(2);

			var subscribe = Task.Run(() =>
			{
				barrier.SignalAndWait();
				subscriber.Subscribe();
			});
			var dispose = Task.Run(() =>
			{
				barrier.SignalAndWait();
				subscriber.Dispose();
			});

			await Task.WhenAll(subscribe, dispose).WaitAsync(Timeout);

			Assert.False(subscriber.IsSubscribedToAllListeners);
			Assert.Equal(0, subscriber.ListenerSubscriptionCount);

			using var created = new DiagnosticListener(HttpServerCaptureSubscriber.AspNetCoreListenerName);
			Assert.Equal(0, subscriber.ListenerSubscriptionCount);
		}
	}

	[Fact]
	public void SubscribeAfterDispose_DoesNotSubscribe()
	{
		var subscriber = new HttpServerCaptureSubscriber(Registration(["x-a"]), new CapturingLogger());
		subscriber.Dispose();

		subscriber.Subscribe();

		Assert.False(subscriber.IsSubscribedToAllListeners);
	}

	[Fact]
	public async Task DisposingFromWithinDiscovery_DoesNotDeadlock()
	{
		var subscriber = new HttpServerCaptureSubscriber(Registration(["x-a"]), new CapturingLogger());
		subscriber.Subscribe();
		using var disposer = DiagnosticListener.AllListeners.Subscribe(new DisposeOnDiscovery(subscriber));

		var task = Task.Run(() =>
		{
			using var listener = new DiagnosticListener(HttpServerCaptureSubscriber.AspNetCoreListenerName);
		});

		await task.WaitAsync(Timeout);
		Assert.True(subscriber.IsDisposed);
		Assert.False(subscriber.IsSubscribedToAllListeners);
	}

	private sealed class DisposeOnDiscovery(IDisposable target) : IObserver<DiagnosticListener>
	{
		public void OnNext(DiagnosticListener value)
		{
			if (value.Name == HttpServerCaptureSubscriber.AspNetCoreListenerName)
				target.Dispose();
		}

		public void OnCompleted() { }
		public void OnError(Exception error) { }
	}

	// ----- Settings holder -----

	[Fact]
	public void FrozenHolder_IgnoresSwaps_AndRetainsItsFinalAggregate()
	{
		var final = Capture(["x-a"]);
		var holder = new SettingsHolder<TraceRuntimeSettings>(Capture(null));
		Assert.True(holder.TryPublish(final));

		holder.Freeze();
		holder.Freeze();

		Assert.False(holder.TryPublish(TraceRuntimeSettings.Empty));
		Assert.Same(final, holder.Current);
		Assert.True(holder.IsFrozen);
	}

	[Fact]
	public void Aggregate_ReusesUnchangedMembers()
	{
		var capture = HttpServerCaptureSettings.Create(["x-a"], null);
		var aggregate = new TraceRuntimeSettings(capture);

		Assert.Same(aggregate, aggregate.WithHttpServerCapture(capture));
		Assert.NotSame(aggregate, aggregate.WithHttpServerCapture(HttpServerCaptureSettings.Empty));
	}

	[Fact]
	public void Settings_PrecomputeAttributeKeys()
	{
		var settings = HttpServerCaptureSettings.Create(["x-a"], ["x-b"]);

		Assert.Equal("http.request.header.x-a", Assert.Single(settings.RequestHeaders).AttributeKey);
		Assert.Equal("http.response.header.x-b", Assert.Single(settings.ResponseHeaders).AttributeKey);
		Assert.True(settings.IsEnabled);
		Assert.True(HttpServerCaptureSettings.Create(null, ["x-b"]).IsEnabled);
		Assert.Same(HttpServerCaptureSettings.Empty, HttpServerCaptureSettings.Create([], null));
	}

	// ----- Multiple tracing configurations -----

	[Fact]
	public void DifferentLiveCapturePolicies_WarnWithoutFailingRegistration()
	{
		using var first = HttpCaptureTestSupport.CreateComponents(["x-a"]);
		using var second = HttpCaptureTestSupport.CreateComponents(["x-b"], ["x-c"]);
		AddShared(first);
		AddShared(second);
		var logger = new CapturingLogger();

		first.ConfigureHttpServerCapture(logger);
		second.ConfigureHttpServerCapture(logger);

		Assert.NotNull(second.HttpServerCaptureSubscriber);
		var warning = Assert.Single(logger.WithEventId(239));
		Assert.Equal(LogLevel.Warning, warning.Level);
		Assert.Contains(first.InstanceId.ToString(), warning.Message);
		Assert.Contains(second.InstanceId.ToString(), warning.Message);
		Assert.Contains("[x-a]", warning.Message);
		Assert.Contains("[x-b]", warning.Message);
		Assert.Contains("[x-c]", warning.Message);
		Assert.Contains("neither enforces nor isolates", warning.Message);
	}

	[Fact]
	public void IdenticalEffectiveCapturePolicies_DoNotWarn()
	{
		using var first = HttpCaptureTestSupport.CreateComponents(new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = true,
			HttpServer = new() { CaptureRequestHeaders = ["X-A"], CaptureResponseHeaders = [] }
		});
		using var second = HttpCaptureTestSupport.CreateComponents(new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = false,
			HttpServer = new() { CaptureRequestHeaders = ["x-a"] }
		});
		AddShared(first);
		AddShared(second);
		var logger = new CapturingLogger();

		first.ConfigureHttpServerCapture(logger);
		second.ConfigureHttpServerCapture(logger);

		Assert.Empty(logger.WithEventId(239));
	}

	[Fact]
	public void EnabledVersusRegisteredDisabledPolicy_Warns()
	{
		using var enabled = HttpCaptureTestSupport.CreateComponents(["x-a"]);
		using var disabled = HttpCaptureTestSupport.CreateComponents((string[]?)null);
		AddShared(enabled);
		AddShared(disabled);
		var logger = new CapturingLogger();

		// A dormant (OpAMP-style) registration with an empty policy is still a live capture registration.
		disabled.EnsureHttpServerCaptureRegistered(logger);
		enabled.ConfigureHttpServerCapture(logger);

		Assert.Single(logger.WithEventId(239));
	}

	[Fact]
	public void UnregisteredOrDisposedComponents_AreIgnoredByTheConflictCheck()
	{
		using var loggingOnly = HttpCaptureTestSupport.CreateComponents((string[]?)null);
		var disposed = HttpCaptureTestSupport.CreateComponents(["x-other"]);
		using var current = HttpCaptureTestSupport.CreateComponents(["x-a"]);
		AddShared(loggingOnly);
		AddShared(disposed);
		AddShared(current);
		var logger = new CapturingLogger();

		disposed.ConfigureHttpServerCapture(logger);
		disposed.Dispose();
		current.ConfigureHttpServerCapture(logger);

		Assert.Empty(logger.WithEventId(239));
	}

	// ----- Diagnostics -----

	[Fact]
	public void CredentialHeaders_WarnOncePerName()
	{
		using var components = HttpCaptureTestSupport.CreateComponents(["Authorization", "Cookie", "x-a", "authorization"], ["Set-Cookie", "proxy-authorization", "cookie"]);
		var logger = new CapturingLogger();

		components.HttpServerCapture.LogEffectiveConfiguration(logger);
		components.HttpServerCapture.LogEffectiveConfiguration(logger);
		components.HttpServerCapture.WarnCredentialHeaders(logger, components.TraceSettings.Current.HttpServerCapture);

		var warnings = logger.WithEventId(232).ToArray();
		Assert.Equal(4, warnings.Length);
		Assert.All(warnings, w => Assert.Equal(LogLevel.Warning, w.Level));
		Assert.All(warnings, w => Assert.Contains("without redaction", w.Message));
		foreach (var name in new[] { "'authorization'", "'cookie'", "'set-cookie'", "'proxy-authorization'" })
			Assert.Single(warnings, w => w.Message.Contains(name));
	}

	[Fact]
	public void CredentialHeader_NewlySelectedAfterSwap_StillWarns()
	{
		using var components = HttpCaptureTestSupport.CreateComponents(["x-a"]);
		var logger = new CapturingLogger();
		components.HttpServerCapture.LogEffectiveConfiguration(logger);

		var next = HttpServerCaptureSettings.Create(["authorization"], null);
		components.TraceSettings.TryPublish(components.TraceSettings.Current.WithHttpServerCapture(next));
		components.HttpServerCapture.WarnCredentialHeaders(logger, next);

		Assert.Single(logger.WithEventId(232));
	}

	[Fact]
	public void ParserWarnings_AreEmittedAfterBootstrap_IncludingWhenComponentsAreReused()
	{
		var logger = new CapturingLogger();

		var first = new CompositeElasticOpenTelemetryOptions(new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = true,
			AdditionalLogger = logger,
			HttpServer = new() { CaptureRequestHeaders = ["x-bootstrap-reuse", "*"] }
		});

		// Normalises to the same list, so bootstrap reuses the first components.
		var second = new CompositeElasticOpenTelemetryOptions(new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = true,
			AdditionalLogger = logger,
			HttpServer = new() { CaptureRequestHeaders = ["X-Bootstrap-Reuse", "bad name"] }
		});

		var firstComponents = ElasticOpenTelemetry.Bootstrap(SdkActivationMethod.NuGet, first, null);

		try
		{
			var secondComponents = ElasticOpenTelemetry.Bootstrap(SdkActivationMethod.NuGet, second, null);
			Assert.Same(firstComponents, secondComponents);

			Assert.Single(logger.WithEventId(234));
			var invalid = Assert.Single(logger.WithEventId(233));
			Assert.Contains("'bad name'", invalid.Message);
			Assert.Contains("[Options]", invalid.Message);

			// Emission is once-only per options instance.
			ElasticOpenTelemetry.Bootstrap(SdkActivationMethod.NuGet, second, null);
			Assert.Single(logger.WithEventId(233));
		}
		finally
		{
			firstComponents.Dispose();
		}
	}

	[Fact]
	public void ExceptionEnricher_ChainsPriorDelegate_WithoutDuplicatingOrOverwriting()
	{
		var calls = new List<string>();
		var exception = new InvalidOperationException("boom") { Source = "edot-source" };

		var withoutPrior = global::OpenTelemetry.TracerProviderBuilderExtensions.CreateExceptionEnricher(null);
		var first = new Activity("a");
		withoutPrior(first, exception);
		Assert.Single(first.Events, e => e.Name == "exception");
		Assert.Equal("edot-source", first.GetTagItem("exception.source"));

		var withPrior = global::OpenTelemetry.TracerProviderBuilderExtensions.CreateExceptionEnricher((activity, ex) =>
		{
			calls.Add("prior");
			activity.AddException(ex);
			activity.SetTag("exception.source", "user-source");
		});
		var second = new Activity("b");
		second.AddException(new IOException("earlier"));
		withPrior(second, exception);
		Assert.Equal(["prior"], calls);
		Assert.Equal(["earlier", "boom"], second.Events
			.Where(e => e.Name == "exception")
			.Select(e => (string?)e.Tags.Single(t => t.Key == "exception.message").Value));
		Assert.Equal("user-source", second.GetTagItem("exception.source"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ExceptionEnricher_PreexistingExceptionDoesNotSuppressANewException(bool hasPrior)
	{
		var enricher = global::OpenTelemetry.TracerProviderBuilderExtensions.CreateExceptionEnricher(
			hasPrior ? (activity, _) => activity.SetTag("prior.called", true) : null);
		var activity = new Activity("request");
		activity.AddException(new IOException("earlier handled error"));

		enricher(activity, new InvalidOperationException("current unhandled error"));

		Assert.Equal(["earlier handled error", "current unhandled error"], activity.Events
			.Where(e => e.Name == "exception")
			.Select(e => (string?)e.Tags.Single(t => t.Key == "exception.message").Value));
	}

	[Fact]
	public void ExceptionEnricher_RecordsSuccessiveExceptions()
	{
		var enricher = global::OpenTelemetry.TracerProviderBuilderExtensions.CreateExceptionEnricher(null);
		var activity = new Activity("request");

		enricher(activity, new IOException("first error"));
		enricher(activity, new InvalidOperationException("second error"));

		Assert.Equal(["first error", "second error"], activity.Events
			.Where(e => e.Name == "exception")
			.Select(e => (string?)e.Tags.Single(t => t.Key == "exception.message").Value));
	}

	// ----- Exception enricher configuration guard -----

	private sealed class WritableOptions
	{
		public Action<Activity, Exception>? EnrichWithException { get; set; }
	}

	private sealed class ReadOnlyOptions
	{
		// Stands in for a property whose setter was removed by trimming.
		public Action<Activity, Exception>? EnrichWithException => null;
	}

	private sealed class ThrowingOptions
	{
		public Action<Activity, Exception>? EnrichWithException
		{
			get => throw new InvalidOperationException("getter failure");
			set { }
		}
	}

	private sealed class UnexpectedTypeOptions
	{
		public object? EnrichWithException { get; set; } = "not a delegate";
	}

	private static System.Reflection.PropertyInfo? EnricherProperty<T>() => typeof(T).GetProperty("EnrichWithException");

	[Fact]
	public void ConfigureExceptionEnricher_ChainsAnExistingDelegate()
	{
		var calls = new List<string>();
		var options = new WritableOptions { EnrichWithException = (_, _) => calls.Add("prior") };

		global::OpenTelemetry.TracerProviderBuilderExtensions.ConfigureExceptionEnricher(options, EnricherProperty<WritableOptions>(), new CapturingLogger());
		options.EnrichWithException!(new Activity("a"), new InvalidOperationException());

		Assert.Equal(["prior"], calls);
	}

	[Fact]
	public void ConfigureExceptionEnricher_MissingSetterOrProperty_LeavesOptionsUnchangedWithoutThrowing()
	{
		var logger = new CapturingLogger();

		Assert.Null(Record.Exception(() =>
			global::OpenTelemetry.TracerProviderBuilderExtensions.ConfigureExceptionEnricher(new ReadOnlyOptions(), EnricherProperty<ReadOnlyOptions>(), logger)));
		Assert.Null(Record.Exception(() =>
			global::OpenTelemetry.TracerProviderBuilderExtensions.ConfigureExceptionEnricher(new WritableOptions(), null, logger)));

		Assert.Equal(2, logger.Entries.Count(e => e.Level == LogLevel.Debug));
		Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
	}

	[Fact]
	public void ConfigureExceptionEnricher_UnexpectedType_LeavesValueUnchanged()
	{
		var options = new UnexpectedTypeOptions();

		global::OpenTelemetry.TracerProviderBuilderExtensions.ConfigureExceptionEnricher(options, EnricherProperty<UnexpectedTypeOptions>(), new CapturingLogger());

		Assert.Equal("not a delegate", options.EnrichWithException);
	}

	[Fact]
	public void ConfigureExceptionEnricher_AccessorFailure_IsLoggedAndNotThrown()
	{
		var logger = new CapturingLogger();

		var exception = Record.Exception(() =>
			global::OpenTelemetry.TracerProviderBuilderExtensions.ConfigureExceptionEnricher(new ThrowingOptions(), EnricherProperty<ThrowingOptions>(), logger));

		Assert.Null(exception);
		var error = Assert.Single(logger.WithEventId(245));
		var invocation = Assert.IsType<System.Reflection.TargetInvocationException>(error.Exception);
		Assert.IsType<InvalidOperationException>(invocation.InnerException);
	}

	private sealed class ThrowingLogger : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public bool IsEnabled(LogLevel logLevel) => true;
		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			throw new InvalidOperationException("logger failure");
	}

	[Fact]
	public void ConfigureExceptionEnricher_FailureAndThrowingLogger_DoesNotThrow()
	{
		var exception = Record.Exception(() =>
			global::OpenTelemetry.TracerProviderBuilderExtensions.ConfigureExceptionEnricher(new ThrowingOptions(), EnricherProperty<ThrowingOptions>(), new ThrowingLogger()));

		Assert.Null(exception);
	}
}
