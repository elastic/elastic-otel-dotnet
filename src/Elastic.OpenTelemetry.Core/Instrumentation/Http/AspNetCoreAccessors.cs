// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NET
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Primitives;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// The only coupling to ASP.NET Core: type and member names in strings, bound by the runtime
/// through <see cref="UnsafeAccessorAttribute"/> and <see cref="UnsafeAccessorTypeAttribute"/>.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here adds an assembly reference to ASP.NET Core, and nothing here uses reflection to invoke members, so
/// the assembly carries no <c>Microsoft.AspNetCore.*</c> reference and stays compatible with trimming and native AOT.
/// </para>
/// <para>
/// The price is that binding moves from compile time to first use. A member that does not exist on the running
/// ASP.NET Core surfaces as a <see cref="MissingMemberException"/> (or a type load failure) on the first call, not
/// as a build error. The accessors are bound once with null receivers, without invoking application getters.
/// <see cref="BindingFailure"/> retains a failure so an incompatible binding does not cost an exception per request.
/// </para>
/// <para>
/// Accessors do not check the runtime type of their argument. Passing an object of the wrong type is memory-unsafe,
/// so the raw accessors are private and, apart from the null-receiver binding probes, every entry point takes an
/// object that <see cref="IsHttpContext"/>, <see cref="IsHttpRequest"/> or <see cref="IsHttpResponse"/> accepted.
/// </para>
/// </remarks>
internal static class AspNetCoreAccessors
{
	private const string AbstractionsAssembly = ", Microsoft.AspNetCore.Http.Abstractions";
	private const string FeaturesAssembly = ", Microsoft.AspNetCore.Http.Features";

	internal const string HttpContextTypeName = "Microsoft.AspNetCore.Http.HttpContext" + AbstractionsAssembly;
	private const string HttpRequestTypeName = "Microsoft.AspNetCore.Http.HttpRequest" + AbstractionsAssembly;
	private const string HttpResponseTypeName = "Microsoft.AspNetCore.Http.HttpResponse" + AbstractionsAssembly;
	private const string HeaderDictionaryTypeName = "Microsoft.AspNetCore.Http.IHeaderDictionary" + FeaturesAssembly;
	private const string FeatureCollectionTypeName = "Microsoft.AspNetCore.Http.Features.IFeatureCollection, Microsoft.Extensions.Features";
	private const string BodyDetectionFeatureTypeName = "Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature" + FeaturesAssembly;

	// A constant type name: resolves to null when ASP.NET Core is not part of the application. First touched when an
	// event is handled, never during listener discovery.
	private static readonly Type? HttpContextType = Type.GetType(HttpContextTypeName);

	// Resolved only when HttpContext resolved, so non-web applications do not probe for the other types.
	private static readonly Type? HttpRequestType = HttpContextType is null ? null : Type.GetType(HttpRequestTypeName);
	private static readonly Type? HttpResponseType = HttpContextType is null ? null : Type.GetType(HttpResponseTypeName);

	// Resolved only when ASP.NET Core is present, as the key of the body detection feature.
	private static readonly Type? BodyDetectionFeatureType = HttpContextType is null ? null : Type.GetType(BodyDetectionFeatureTypeName);

	internal static Exception? BindingFailure { get; } = HttpContextType is null
		? null
		: GetBindingFailure(GetRequest)
		  ?? GetBindingFailure(GetResponse)
		  ?? GetBindingFailure(GetRequestHeaders)
		  ?? GetBindingFailure(GetResponseHeaders);

	/// <summary>
	/// The first failure binding a member used only by request body capture. Kept apart from <see cref="BindingFailure"/>
	/// so that a body binding failure disables body capture without disabling header capture.
	/// </summary>
	internal static Exception? BodyBindingFailure { get; } = HttpContextType is null
		? null
		: GetBindingFailure(GetRequestBodyStream)
		  ?? GetBindingFailure(GetRequestHttpContext)
		  ?? GetBindingFailure(GetResponseHttpContext)
		  ?? GetBindingFailure(static request => { SetRequestBodyStream(request, Stream.Null); return request; })
		  ?? GetBindingFailure(static request => GetRequestContentType(request)!)
		  ?? GetBindingFailure(static response => { RegisterOnCompleted(response, static _ => Task.CompletedTask, response); return response; })
		  ?? GetBindingFailure(GetFeatures)
		  ?? GetBindingFailure(static features => GetFeatureItem(features, typeof(object))!)
		  ?? GetBindingFailure(static features => { SetFeatureItem(features, typeof(object), null); return features; })
		  ?? GetBindingFailure(static feature => GetCanHaveBody(feature))
		  ?? (BodyDetectionFeatureType is null ? new TypeLoadException($"'{BodyDetectionFeatureTypeName}' could not be resolved.") : null);

	/// <summary>
	/// <c>true</c> when the <c>HttpContext</c> type resolved and no accessor has failed to bind.
	/// </summary>
	internal static bool IsAvailable => HttpContextType is not null && BindingFailure is null;

	/// <summary>
	/// <c>true</c> when <see cref="IsAvailable"/> and every member used by request body capture bound.
	/// </summary>
	internal static bool IsBodyCaptureAvailable => IsAvailable && BodyBindingFailure is null;

	/// <summary>
	/// The assembly-qualified name of the resolved <c>HttpContext</c> type, for diagnostics.
	/// </summary>
	internal static string ResolvedHttpContextTypeName => HttpContextType?.AssemblyQualifiedName ?? "unresolved";

	/// <summary>
	/// <c>true</c> when <paramref name="payload"/> is an <c>HttpContext</c> the accessors may be used with.
	/// </summary>
	internal static bool IsHttpContext([NotNullWhen(true)] object? payload) =>
		payload is not null && BindingFailure is null && HttpContextType is { } httpContextType && httpContextType.IsInstanceOfType(payload);

	/// <summary>
	/// <c>true</c> when <paramref name="payload"/> is an <c>HttpRequest</c> the accessors may be used with.
	/// </summary>
	internal static bool IsHttpRequest([NotNullWhen(true)] object? payload) =>
		payload is not null && BindingFailure is null && HttpRequestType is { } httpRequestType && httpRequestType.IsInstanceOfType(payload);

	/// <summary>
	/// <c>true</c> when <paramref name="payload"/> is an <c>HttpResponse</c> the accessors may be used with.
	/// </summary>
	internal static bool IsHttpResponse([NotNullWhen(true)] object? payload) =>
		payload is not null && BindingFailure is null && HttpResponseType is { } httpResponseType && httpResponseType.IsInstanceOfType(payload);

	/// <summary>
	/// Headers of an object accepted by <see cref="IsHttpRequest"/>.
	/// </summary>
	internal static IDictionary<string, StringValues> HeadersOfRequest(object httpRequest) =>
		(IDictionary<string, StringValues>)GetRequestHeaders(httpRequest);

	/// <summary>
	/// Headers of an object accepted by <see cref="IsHttpResponse"/>.
	/// </summary>
	internal static IDictionary<string, StringValues> HeadersOfResponse(object httpResponse) =>
		(IDictionary<string, StringValues>)GetResponseHeaders(httpResponse);

	/// <summary>
	/// Request headers of an object accepted by <see cref="IsHttpContext"/>. <c>IHeaderDictionary</c> is consumed
	/// through the BCL dictionary interface it extends.
	/// </summary>
	internal static IDictionary<string, StringValues> RequestHeaders(object httpContext) =>
		(IDictionary<string, StringValues>)GetRequestHeaders(GetRequest(httpContext));

	/// <summary>
	/// Response headers of an object accepted by <see cref="IsHttpContext"/>.
	/// </summary>
	internal static IDictionary<string, StringValues> ResponseHeaders(object httpContext) =>
		(IDictionary<string, StringValues>)GetResponseHeaders(GetResponse(httpContext));

	/// <summary>
	/// The <c>HttpContext</c> of an object accepted by <see cref="IsHttpRequest"/>, when <see cref="IsBodyCaptureAvailable"/>.
	/// </summary>
	internal static object ContextOfRequest(object httpRequest) => GetRequestHttpContext(httpRequest);

	/// <summary>
	/// The <c>HttpContext</c> of an object accepted by <see cref="IsHttpResponse"/>, when <see cref="IsBodyCaptureAvailable"/>.
	/// </summary>
	internal static object ContextOfResponse(object httpResponse) => GetResponseHttpContext(httpResponse);

	/// <summary>
	/// The request body stream of an object accepted by <see cref="IsHttpContext"/>, when
	/// <see cref="IsBodyCaptureAvailable"/>.
	/// </summary>
	internal static Stream RequestBody(object httpContext) => GetRequestBodyStream(GetRequest(httpContext));

	/// <summary>
	/// Replaces the request body stream of an object accepted by <see cref="IsHttpContext"/>.
	/// </summary>
	internal static void SetRequestBody(object httpContext, Stream body) => SetRequestBodyStream(GetRequest(httpContext), body);

	/// <summary>
	/// The raw <c>Content-Type</c> of the request of an object accepted by <see cref="IsHttpContext"/>.
	/// </summary>
	internal static string? RequestContentType(object httpContext) => GetRequestContentType(GetRequest(httpContext));

	/// <summary>
	/// Registers a callback that the server invokes once the response of an object accepted by <see cref="IsHttpContext"/>
	/// has been sent.
	/// </summary>
	internal static void OnResponseCompleted(object httpContext, Func<object, Task> callback, object state) =>
		RegisterOnCompleted(GetResponse(httpContext), callback, state);

	/// <summary>
	/// The feature of an object accepted by <see cref="IsHttpContext"/> stored under <paramref name="key"/>, or <c>null</c>.
	/// </summary>
	internal static object? Feature(object httpContext, Type key) => GetFeatureItem(GetFeatures(httpContext), key);

	/// <summary>
	/// Stores <paramref name="feature"/> under <paramref name="key"/>; <c>null</c> removes it.
	/// </summary>
	internal static void SetFeature(object httpContext, Type key, object? feature) => SetFeatureItem(GetFeatures(httpContext), key, feature);

	/// <summary>
	/// Whether the request of an object accepted by <see cref="IsHttpContext"/> can have a body; <c>null</c> when the server
	/// does not provide body detection.
	/// </summary>
	internal static bool? CanHaveBody(object httpContext)
	{
		if (BodyDetectionFeatureType is not { } featureType)
			return null;

		// The type check keeps the accessor memory-safe even if the collection holds an unexpected object under this key.
		var feature = Feature(httpContext, featureType);
		return feature is not null && featureType.IsInstanceOfType(feature) ? GetCanHaveBody(feature) : null;
	}

	/// <summary>
	/// Binds a virtual getter without invoking an application implementation. A null receiver raises
	/// <see cref="NullReferenceException"/> after successful binding; any other exception is a binding failure.
	/// </summary>
	internal static Exception? GetBindingFailure(Func<object, object> accessor)
	{
		try
		{
			accessor(null!);
		}
		catch (NullReferenceException) { }
		catch (Exception ex)
		{
			return ex;
		}

		return null;
	}

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Request")]
	[return: UnsafeAccessorType(HttpRequestTypeName)]
	private static extern object GetRequest([UnsafeAccessorType(HttpContextTypeName)] object httpContext);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Response")]
	[return: UnsafeAccessorType(HttpResponseTypeName)]
	private static extern object GetResponse([UnsafeAccessorType(HttpContextTypeName)] object httpContext);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Headers")]
	[return: UnsafeAccessorType(HeaderDictionaryTypeName)]
	private static extern object GetRequestHeaders([UnsafeAccessorType(HttpRequestTypeName)] object httpRequest);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Headers")]
	[return: UnsafeAccessorType(HeaderDictionaryTypeName)]
	private static extern object GetResponseHeaders([UnsafeAccessorType(HttpResponseTypeName)] object httpResponse);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_HttpContext")]
	[return: UnsafeAccessorType(HttpContextTypeName)]
	private static extern object GetRequestHttpContext([UnsafeAccessorType(HttpRequestTypeName)] object httpRequest);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_HttpContext")]
	[return: UnsafeAccessorType(HttpContextTypeName)]
	private static extern object GetResponseHttpContext([UnsafeAccessorType(HttpResponseTypeName)] object httpResponse);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Body")]
	private static extern Stream GetRequestBodyStream([UnsafeAccessorType(HttpRequestTypeName)] object httpRequest);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Body")]
	private static extern void SetRequestBodyStream([UnsafeAccessorType(HttpRequestTypeName)] object httpRequest, Stream body);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_ContentType")]
	private static extern string? GetRequestContentType([UnsafeAccessorType(HttpRequestTypeName)] object httpRequest);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "OnCompleted")]
	private static extern void RegisterOnCompleted([UnsafeAccessorType(HttpResponseTypeName)] object httpResponse, Func<object, Task> callback, object state);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Features")]
	[return: UnsafeAccessorType(FeatureCollectionTypeName)]
	private static extern object GetFeatures([UnsafeAccessorType(HttpContextTypeName)] object httpContext);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Item")]
	private static extern object? GetFeatureItem([UnsafeAccessorType(FeatureCollectionTypeName)] object features, Type key);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Item")]
	private static extern void SetFeatureItem([UnsafeAccessorType(FeatureCollectionTypeName)] object features, Type key, object? feature);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_CanHaveBody")]
	private static extern bool GetCanHaveBody([UnsafeAccessorType(BodyDetectionFeatureTypeName)] object feature);
}
#endif
