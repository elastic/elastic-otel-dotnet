// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NETFRAMEWORK
using System.Collections.Specialized;
using System.Diagnostics;
using System.Web;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Builds the ASP.NET (.NET Framework) request and response enrichers that capture configured headers and the request
/// body. They chain any enricher already assigned on the contrib ASP.NET instrumentation options, which always runs first.
/// </summary>
/// <remarks>
/// Header and body capture are independent steps: a skip or failure in one never prevents the other. Body capture is
/// handled by <see cref="AspNetRequestBodyCapture"/>.
/// </remarks>
internal static class AspNetHttpCapture
{
	/// <summary>
	/// Creates the request enricher, invoked by contrib at request start for data-requested Activities.
	/// </summary>
	internal static Action<Activity, HttpRequestBase> CreateRequestEnricher(
		HttpServerCaptureRegistration registration,
		ILogger logger,
		Action<Activity, HttpRequestBase>? prior) =>
		(activity, request) =>
		{
			// An exception from the prior enricher propagates exactly as it would without EDOT.
			prior?.Invoke(activity, request);

			if (!registration.IsActive || activity is null || !activity.IsAllDataRequested)
				return;

			var settings = registration.TraceSettings.Current.HttpServerCapture;

			try
			{
				if (settings.RequestHeaders.Length > 0)
					CaptureHeaders(activity, request.Headers, settings.RequestHeaders);
			}
			catch (Exception ex)
			{
				ReportFailure(registration, logger, ex);
			}

			try
			{
				if (settings.RequestBody.CapturesHttpServerRequests)
					AspNetRequestBodyCapture.Start(registration, logger, activity, request, settings.RequestBody);
			}
			catch (Exception ex)
			{
				ReportFailure(registration, logger, ex);
			}
		};

	/// <summary>
	/// Creates the response enricher, invoked by contrib at request end for data-requested Activities.
	/// </summary>
	/// <param name="registration">The capture registration whose settings and flags are used.</param>
	/// <param name="logger">The logger for once-only capture diagnostics.</param>
	/// <param name="prior">The enricher already assigned, if any.</param>
	/// <param name="usingIntegratedPipeline">
	/// Whether IIS runs the integrated pipeline. Response headers cannot be read in classic mode.
	/// Production passes <see cref="UsingIntegratedPipeline"/>.
	/// </param>
	/// <param name="currentContext">
	/// The context of the request being handled, from which the request body is read. Production passes
	/// <see cref="CurrentContext"/>.
	/// </param>
	internal static Action<Activity, HttpResponseBase> CreateResponseEnricher(
		HttpServerCaptureRegistration registration,
		ILogger logger,
		Action<Activity, HttpResponseBase>? prior,
		Func<bool> usingIntegratedPipeline,
		Func<HttpContextBase?> currentContext) =>
		(activity, response) =>
		{
			prior?.Invoke(activity, response);

			if (activity is null)
				return;

			// One read of the settings serves both steps.
			var settings = registration.TraceSettings.Current.HttpServerCapture;

			try
			{
				if (registration.IsActive && settings.ResponseHeaders.Length > 0 && activity.IsAllDataRequested)
				{
					if (usingIntegratedPipeline())
						CaptureHeaders(activity, response.Headers, settings.ResponseHeaders);
					else if (registration.TryClaimIntegratedPipelineWarning())
						logger.LogAspNetResponseHeaderCaptureUnavailable();
				}
			}
			catch (Exception ex)
			{
				ReportFailure(registration, logger, ex);
			}

			// Runs even when capture is no longer active, so the state kept at request start is always removed.
			try
			{
				AspNetRequestBodyCapture.Complete(registration, logger, activity, currentContext, settings.RequestBody);
			}
			catch (Exception ex)
			{
				ReportFailure(registration, logger, ex);
			}
		};

	internal static bool UsingIntegratedPipeline() => HttpRuntime.UsingIntegratedPipeline;

	internal static HttpContextBase? CurrentContext() => HttpContext.Current is { } context ? new HttpContextWrapper(context) : null;

	private static void CaptureHeaders(Activity activity, NameValueCollection headers, CapturedHeader[] capturedHeaders)
	{
		foreach (var header in capturedHeaders)
		{
			// Never overwrite a value another instrumentation already set.
			if (activity.GetTagItem(header.AttributeKey) is not null)
				continue;

			// IIS can expose repeated header lines as a single comma-joined value; values are kept as exposed.
			var values = headers.GetValues(header.Name);
			if (values is null || values.Length == 0)
				continue;

			var copiedValues = new string?[values.Length];
			for (var i = 0; i < values.Length; i++)
				copiedValues[i] = values[i];

			activity.SetTag(header.AttributeKey, copiedValues);
		}
	}

	private static void ReportFailure(HttpServerCaptureRegistration registration, ILogger logger, Exception exception)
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
#endif
