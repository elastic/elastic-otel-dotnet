// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NET
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// ASP.NET Core header capture shared by the hosting observer and the enrichers EDOT chains onto the contrib ASP.NET Core
/// instrumentation options.
/// </summary>
/// <remarks>
/// <para>
/// The contrib instrumentation can replace the hosting Activity with one it creates and exports instead: for a new root
/// span, or when a propagator that is not W3C-only extracts a parent that differs from the one ASP.NET Core found. The
/// hosting observer then captures onto the right Activity for one direction only, depending on whether the listener calls
/// it before or after contrib. Contrib calls its request enricher after creating the replacement and its response enricher
/// before stopping it, so the enrichers capture onto the exported Activity in either order.
/// </para>
/// <para>
/// The hosting observer stays as the fallback: for applications without the contrib instrumentation, for native AOT, and
/// when a later callback replaces EDOT's enrichers. Neither path overwrites an attribute that is already set, so when both
/// capture onto the same Activity the second does nothing.
/// </para>
/// <para>
/// Nothing here names an ASP.NET Core type. The enricher methods take <see cref="object"/> and are bound to the contrib
/// delegate types through parameter contravariance; arguments are reached through <c>AspNetCoreAccessors</c>.
/// </para>
/// </remarks>
internal static class AspNetCoreHttpCapture
{
	internal const string RequestEnricherPropertyName = "EnrichWithHttpRequest";
	internal const string ResponseEnricherPropertyName = "EnrichWithHttpResponse";

	/// <summary>
	/// Sets an attribute for each configured header present in <paramref name="headers"/>, unless the attribute is already set.
	/// </summary>
	internal static void CaptureHeaders(Activity activity, IDictionary<string, StringValues> headers, CapturedHeader[] capturedHeaders)
	{
		foreach (var header in capturedHeaders)
		{
			// Never overwrite a value another instrumentation, or the other capture path, already set.
			if (activity.GetTagItem(header.AttributeKey) is not null)
				continue;

			if (!headers.TryGetValue(header.Name, out var values) || values.Count == 0)
				continue;

			// StringValues.ToArray can return the framework's backing array, so copy into an array this span owns.
			var copiedValues = new string?[values.Count];
			for (var i = 0; i < values.Count; i++)
				copiedValues[i] = values[i];

			activity.SetTag(header.AttributeKey, copiedValues);
		}
	}

	/// <summary>
	/// Chains EDOT's request and response enrichers after those already assigned on a contrib
	/// <c>AspNetCoreTraceInstrumentationOptions</c> instance. Runs while contrib resolves its options, so it never throws.
	/// </summary>
	/// <remarks>
	/// Enrichers already assigned run first, and their exceptions propagate as they would without EDOT. Options that
	/// already hold EDOT's enrichers are left unchanged. A callback that runs later and assigns an enricher replaces EDOT's
	/// unless it chains the previous delegate; the hosting observer then still captures.
	/// </remarks>
	/// <param name="options">The contrib options instance.</param>
	/// <param name="requestEnricherProperty">Its <c>EnrichWithHttpRequest</c> property.</param>
	/// <param name="responseEnricherProperty">Its <c>EnrichWithHttpResponse</c> property.</param>
	/// <param name="registration">The capture registration whose settings and flags the enrichers use.</param>
	/// <param name="logger">The logger for installation and once-only capture diagnostics.</param>
	internal static void InstallEnrichers(
		object options,
		PropertyInfo? requestEnricherProperty,
		PropertyInfo? responseEnricherProperty,
		HttpServerCaptureRegistration registration,
		ILogger logger)
	{
		try
		{
			if (!IsDelegateProperty(requestEnricherProperty) || !IsDelegateProperty(responseEnricherProperty))
			{
				logger.LogDebug("Skipped installing the ASP.NET Core header capture enrichers because the '{RequestProperty}' or '{ResponseProperty}' " +
					"property or one of its accessors is not available, for example because it was removed by trimming.",
					RequestEnricherPropertyName, ResponseEnricherPropertyName);
				return;
			}

			var priorRequestEnricher = (Delegate?)requestEnricherProperty.GetValue(options);
			var priorResponseEnricher = (Delegate?)responseEnricherProperty.GetValue(options);

			// A second registration for the same options, such as from a second provider builder, would only repeat the capture.
			if (ContainsEnricher(priorRequestEnricher) || ContainsEnricher(priorResponseEnricher))
				return;

			var enricher = new Enricher(registration, logger);

			// Bound to each property's exact delegate type, because Delegate.Combine requires both delegates to have the same
			// runtime type. Parameter contravariance binds the object parameter to HttpRequest or HttpResponse.
			var requestEnricher = Delegate.CreateDelegate(requestEnricherProperty.PropertyType, enricher,
				((Action<Activity, object?>)enricher.OnRequest).Method);
			var responseEnricher = Delegate.CreateDelegate(responseEnricherProperty.PropertyType, enricher,
				((Action<Activity, object?>)enricher.OnResponse).Method);

			// Both are combined before either is assigned, so a failure leaves the options unchanged.
			var request = Delegate.Combine(NormalizeEnricher(priorRequestEnricher, requestEnricherProperty.PropertyType), requestEnricher);
			var response = Delegate.Combine(NormalizeEnricher(priorResponseEnricher, responseEnricherProperty.PropertyType), responseEnricher);

			requestEnricherProperty.SetValue(options, request);
			responseEnricherProperty.SetValue(options, response);

			logger.LogAspNetCoreHeaderCaptureEnrichersInstalled(priorRequestEnricher is not null, priorResponseEnricher is not null);
		}
		catch (Exception ex)
		{
			try
			{
				logger.LogAspNetCoreHeaderCaptureEnricherInstallationFailed(ex);
			}
			catch
			{
				// Never let EDOT break contrib's options resolution, and so application startup.
			}
		}
	}

	private static bool IsDelegateProperty([NotNullWhen(true)] PropertyInfo? property) =>
		property is { GetMethod: not null, SetMethod: not null } && typeof(Delegate).IsAssignableFrom(property.PropertyType);

	private static Delegate? NormalizeEnricher(Delegate? enricher, Type delegateType)
	{
		if (enricher is null || enricher.GetType() == delegateType)
			return enricher;

		// Bind Invoke rather than Method so a contravariant multicast delegate keeps its complete invocation list.
		return Delegate.CreateDelegate(delegateType, enricher, enricher.GetType().GetMethod("Invoke")!);
	}

	private static bool ContainsEnricher(Delegate? enricher)
	{
		if (enricher is null)
			return false;

		foreach (var entry in enricher.GetInvocationList())
		{
			if (entry.Target is Enricher)
				return true;
		}

		return false;
	}

	/// <summary>
	/// The enricher methods bound to the contrib delegates. Contrib calls them only for Activities that record data.
	/// </summary>
	internal sealed class Enricher(HttpServerCaptureRegistration registration, ILogger logger)
	{
		/// <summary>
		/// Bound to <c>Action&lt;Activity, HttpRequest&gt;</c>. Called after contrib has created the Activity it exports.
		/// </summary>
		internal void OnRequest(Activity activity, object? httpRequest)
		{
			try
			{
				if (!TryGetCapturedHeaders(activity, isRequest: true, out var capturedHeaders))
					return;

				if (!AspNetCoreAccessors.IsHttpRequest(httpRequest))
				{
					ReportUnusableArgument(httpRequest);
					return;
				}

				CaptureHeaders(activity, AspNetCoreAccessors.HeadersOfRequest(httpRequest), capturedHeaders);
			}
			catch (Exception ex)
			{
				ReportFailure(ex);
			}
		}

		/// <summary>
		/// Bound to <c>Action&lt;Activity, HttpResponse&gt;</c>. Called before contrib stops the Activity it exports.
		/// </summary>
		internal void OnResponse(Activity activity, object? httpResponse)
		{
			try
			{
				if (!TryGetCapturedHeaders(activity, isRequest: false, out var capturedHeaders))
					return;

				if (!AspNetCoreAccessors.IsHttpResponse(httpResponse))
				{
					ReportUnusableArgument(httpResponse);
					return;
				}

				CaptureHeaders(activity, AspNetCoreAccessors.HeadersOfResponse(httpResponse), capturedHeaders);
			}
			catch (Exception ex)
			{
				ReportFailure(ex);
			}
		}

		// Cheapest checks first: a disabled policy or a direction with no headers never touches ASP.NET Core.
		private bool TryGetCapturedHeaders(Activity? activity, bool isRequest, out CapturedHeader[] capturedHeaders)
		{
			capturedHeaders = [];

			if (!registration.IsActive || activity is not { IsAllDataRequested: true })
				return false;

			// Contrib passes Activity.Current at the Stop event. A middleware that started an Activity and never stopped it
			// leaves that Activity current, and its span must not receive the headers. Contrib's own Activity keeps the
			// hosting operation name, and in the other case the hosting observer finds the hosting Activity among the ancestors.
			if (activity.OperationName != AspNetCoreHttpCaptureObserver.ActivityName)
				return false;

			var settings = registration.TraceSettings.Current.HttpServerCapture;
			if (!settings.IsEnabled)
				return false;

			capturedHeaders = isRequest ? settings.RequestHeaders : settings.ResponseHeaders;
			return capturedHeaders.Length != 0;
		}

		// Contrib always passes the request or response, so an argument the accessors cannot use means capture is not
		// working: ASP.NET Core could not be bound, or the argument comes from another copy of ASP.NET Core.
		private void ReportUnusableArgument(object? argument) =>
			ReportFailure(AspNetCoreAccessors.BindingFailure ?? new InvalidOperationException(
				$"HTTP capture cannot read the enricher argument of type '{argument?.GetType().AssemblyQualifiedName ?? "null"}'."));

		private void ReportFailure(Exception exception)
		{
			if (!registration.TryClaimHandlerFailureLog())
				return;

			try
			{
				logger.LogHttpServerCaptureHandlerFailed(exception);
			}
			catch
			{
				// Logging must never let an exception escape into the request pipeline.
			}
		}
	}
}
#endif
