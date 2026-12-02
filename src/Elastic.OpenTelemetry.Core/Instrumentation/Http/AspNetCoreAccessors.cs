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
/// object that <see cref="IsHttpContext"/> accepted.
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

	// A constant type name: resolves to null when ASP.NET Core is not part of the application. First touched when an
	// event is handled, never during listener discovery.
	private static readonly Type? HttpContextType = Type.GetType(HttpContextTypeName);

	internal static Exception? BindingFailure { get; } = HttpContextType is null
		? null
		: GetBindingFailure(GetRequest)
		  ?? GetBindingFailure(GetResponse)
		  ?? GetBindingFailure(GetRequestHeaders)
		  ?? GetBindingFailure(GetResponseHeaders);

	/// <summary>
	/// <c>true</c> when the <c>HttpContext</c> type resolved and no accessor has failed to bind.
	/// </summary>
	internal static bool IsAvailable => HttpContextType is not null && BindingFailure is null;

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
}
#endif
