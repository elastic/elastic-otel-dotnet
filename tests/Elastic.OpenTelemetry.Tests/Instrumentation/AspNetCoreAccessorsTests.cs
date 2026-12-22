// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Runtime.CompilerServices;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// EDOT reaches ASP.NET Core by name instead of by reference. These tests pin what that design relies
/// on: no ASP.NET Core assembly reference, accessors that bind to the running ASP.NET Core, a payload check that
/// keeps wrong objects away from them, and the runtime's behaviour when a named member or type does not exist.
/// </summary>
public sealed class AspNetCoreAccessorsTests
{
	[Fact]
	public void ElasticOpenTelemetryAssembly_HasNoAspNetCoreAssemblyReferences()
	{
		var references = typeof(AspNetCoreAccessors).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToArray();

		Assert.Contains("Microsoft.Extensions.Primitives", references);
		Assert.DoesNotContain(references, name =>
			name.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase)
			|| name.Equals("Microsoft.Extensions.Features", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public void IsAvailable_WhenAspNetCoreIsPresent() => Assert.True(AspNetCoreAccessors.IsAvailable);

	[Fact]
	public void IsHttpContext_AcceptsDerivedHttpContexts_AndRejectsEverythingElse()
	{
		Assert.True(AspNetCoreAccessors.IsHttpContext(new DefaultHttpContext()));
		Assert.True(AspNetCoreAccessors.IsHttpContext(new CustomHttpContext()));

		Assert.False(AspNetCoreAccessors.IsHttpContext(null));
		Assert.False(AspNetCoreAccessors.IsHttpContext(new object()));
		Assert.False(AspNetCoreAccessors.IsHttpContext("HttpContext"));
		Assert.False(AspNetCoreAccessors.IsHttpContext(new DefaultHttpContext().Request));
		Assert.False(AspNetCoreAccessors.IsHttpContext(new { httpContext = new DefaultHttpContext() }));
	}

	[Fact]
	public void IsHttpRequestAndIsHttpResponse_AcceptOnlyTheirOwnType()
	{
		var context = new DefaultHttpContext();

		Assert.True(AspNetCoreAccessors.IsHttpRequest(context.Request), "An HttpRequest should be recognized as an HTTP request.");
		Assert.False(AspNetCoreAccessors.IsHttpRequest(context.Response), "An HttpResponse should not be recognized as an HTTP request.");
		Assert.False(AspNetCoreAccessors.IsHttpRequest(context), "An HttpContext should not be recognized as an HTTP request.");
		Assert.False(AspNetCoreAccessors.IsHttpRequest(null), "Null should not be recognized as an HTTP request.");
		Assert.False(AspNetCoreAccessors.IsHttpRequest(new object()), "An unrelated object should not be recognized as an HTTP request.");

		Assert.True(AspNetCoreAccessors.IsHttpResponse(context.Response), "An HttpResponse should be recognized as an HTTP response.");
		Assert.False(AspNetCoreAccessors.IsHttpResponse(context.Request), "An HttpRequest should not be recognized as an HTTP response.");
		Assert.False(AspNetCoreAccessors.IsHttpResponse(context), "An HttpContext should not be recognized as an HTTP response.");
		Assert.False(AspNetCoreAccessors.IsHttpResponse(null), "Null should not be recognized as an HTTP response.");
		Assert.False(AspNetCoreAccessors.IsHttpResponse(new object()), "An unrelated object should not be recognized as an HTTP response.");
	}

	[Fact]
	public void RequestAndResponseAccessors_ReturnTheSameHeaderDictionariesAsTheTypedApi()
	{
		var context = new DefaultHttpContext();

		Assert.Same(context.Request.Headers, AspNetCoreAccessors.HeadersOfRequest(context.Request));
		Assert.Same(context.Response.Headers, AspNetCoreAccessors.HeadersOfResponse(context.Response));
	}

	[Fact]
	public void Accessors_ReturnTheSameHeaderDictionariesAsTheTypedApi()
	{
		var context = new DefaultHttpContext();
		context.Request.Headers["X-Req"] = "a";
		context.Response.Headers["X-Resp"] = "b";

		var requestHeaders = AspNetCoreAccessors.RequestHeaders(context);
		var responseHeaders = AspNetCoreAccessors.ResponseHeaders(context);

		Assert.Same(context.Request.Headers, requestHeaders);
		Assert.Same(context.Response.Headers, responseHeaders);
		Assert.Equal("a", requestHeaders["x-req"]);
		Assert.Equal("b", responseHeaders["x-resp"]);
	}

	[Fact]
	public void Accessors_DispatchVirtually_ForHttpContextsThatAreNotDefaultHttpContext()
	{
		var context = new CustomHttpContext();
		context.Inner.Request.Headers["X-Req"] = "custom";

		Assert.Same(context.Inner.Request.Headers, AspNetCoreAccessors.RequestHeaders(context));
		Assert.Same(context.Inner.Response.Headers, AspNetCoreAccessors.ResponseHeaders(context));
	}

	[Fact]
	public void BodyCaptureAccessors_BindToTheRunningAspNetCore()
	{
		Assert.Null(AspNetCoreAccessors.BodyBindingFailure);
		Assert.True(AspNetCoreAccessors.IsBodyCaptureAvailable);
	}

	[Fact]
	public void BodyCaptureAccessors_ReadAndWriteThroughTheTypedApi()
	{
		var context = new DefaultHttpContext();
		context.Request.ContentType = "application/json; charset=utf-8";
		var original = context.Request.Body;
		var replacement = new MemoryStream();

		Assert.Same(original, AspNetCoreAccessors.RequestBody(context));
		Assert.Equal("application/json; charset=utf-8", AspNetCoreAccessors.RequestContentType(context));

		AspNetCoreAccessors.SetRequestBody(context, replacement);
		Assert.Same(replacement, context.Request.Body);

		var feature = new object();
		AspNetCoreAccessors.SetFeature(context, typeof(AspNetCoreAccessorsTests), feature);
		Assert.Same(feature, context.Features[typeof(AspNetCoreAccessorsTests)]);
		Assert.Same(feature, AspNetCoreAccessors.Feature(context, typeof(AspNetCoreAccessorsTests)));

		AspNetCoreAccessors.SetFeature(context, typeof(AspNetCoreAccessorsTests), null);
		Assert.Null(context.Features[typeof(AspNetCoreAccessorsTests)]);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void CanHaveBody_ReadsTheBodyDetectionFeature(bool canHaveBody)
	{
		var context = new DefaultHttpContext();
		context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(canHaveBody));

		Assert.Equal(canHaveBody, AspNetCoreAccessors.CanHaveBody(context));
	}

	[Fact]
	public void CanHaveBody_IsUnknown_WithoutABodyDetectionFeature() =>
		Assert.Null(AspNetCoreAccessors.CanHaveBody(new DefaultHttpContext()));

	[Fact]
	public void OnResponseCompleted_RegistersTheCallbackWithTheResponse()
	{
		var completion = new CompletionFeature();
		var context = new DefaultHttpContext();
		context.Features.Set<IHttpResponseFeature>(completion);
		var state = new object();
		object? received = null;

		AspNetCoreAccessors.OnResponseCompleted(context, s => { received = s; return Task.CompletedTask; }, state);

		var (callback, registeredState) = Assert.Single(completion.Completed);
		callback(registeredState);
		Assert.Same(state, received);
	}

	/// <summary>
	/// A member that does not exist on the running ASP.NET Core is reported by the null-receiver binding probe.
	/// </summary>
	[Fact]
	public void MissingMember_SurfacesAtFirstCall_AsABindingFailure()
	{
		var exception = AspNetCoreAccessors.GetBindingFailure(MissingMember);

		Assert.IsType<MissingMethodException>(exception);
	}

	[Fact]
	public void MissingType_SurfacesAtFirstCall_AsABindingFailure()
	{
		var exception = AspNetCoreAccessors.GetBindingFailure(MissingType);

		Assert.NotNull(exception);
		Assert.True(exception is MissingMemberException or TypeLoadException or FileNotFoundException or FileLoadException,
			$"Unexpected exception type: {exception}");
	}

	[Fact]
	public void MissingAssembly_SurfacesAtFirstCall_AsABindingFailure()
	{
		var exception = AspNetCoreAccessors.GetBindingFailure(MissingAssembly);

		Assert.NotNull(exception);
		Assert.True(exception is MissingMemberException or TypeLoadException or FileNotFoundException or FileLoadException,
			$"Unexpected exception type: {exception}");
	}

	[Fact]
	public void ExistingMember_BindsSuccessfullyWithANullReceiver() =>
		Assert.Null(AspNetCoreAccessors.GetBindingFailure(GetRequest));

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Request")]
	[return: UnsafeAccessorType("Microsoft.AspNetCore.Http.HttpRequest, Microsoft.AspNetCore.Http.Abstractions")]
	private static extern object GetRequest([UnsafeAccessorType(AspNetCoreAccessors.HttpContextTypeName)] object httpContext);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_MemberThatDoesNotExist")]
	private static extern object MissingMember([UnsafeAccessorType(AspNetCoreAccessors.HttpContextTypeName)] object httpContext);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Request")]
	private static extern object MissingType(
		[UnsafeAccessorType("Microsoft.AspNetCore.Http.TypeThatDoesNotExist, Microsoft.AspNetCore.Http.Abstractions")] object httpContext);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Request")]
	private static extern object MissingAssembly(
		[UnsafeAccessorType("Microsoft.AspNetCore.Http.HttpContext, Assembly.That.Does.Not.Exist")] object httpContext);

	/// <summary>
	/// An <see cref="HttpContext"/> that is not <see cref="DefaultHttpContext"/>, as a test server or a custom host
	/// may supply.
	/// </summary>
	private sealed class CustomHttpContext : HttpContext
	{
		internal DefaultHttpContext Inner { get; } = new();

		public override IFeatureCollection Features => Inner.Features;
		public override HttpRequest Request => Inner.Request;
		public override HttpResponse Response => Inner.Response;
		public override ConnectionInfo Connection => Inner.Connection;
		public override WebSocketManager WebSockets => Inner.WebSockets;
		public override System.Security.Claims.ClaimsPrincipal User { get => Inner.User; set => Inner.User = value; }
		public override IDictionary<object, object?> Items { get => Inner.Items; set => Inner.Items = value; }
		public override IServiceProvider RequestServices { get => Inner.RequestServices; set => Inner.RequestServices = value; }
		public override CancellationToken RequestAborted { get => Inner.RequestAborted; set => Inner.RequestAborted = value; }
		public override string TraceIdentifier { get => Inner.TraceIdentifier; set => Inner.TraceIdentifier = value; }
		public override ISession Session { get => Inner.Session; set => Inner.Session = value; }
		public override void Abort() => Inner.Abort();
	}

	private sealed class BodyDetection(bool canHaveBody) : IHttpRequestBodyDetectionFeature
	{
		public bool CanHaveBody { get; } = canHaveBody;
	}

	private sealed class CompletionFeature : HttpResponseFeature
	{
		internal List<(Func<object, Task> Callback, object State)> Completed { get; } = [];

		public override void OnCompleted(Func<object, Task> callback, object state) => Completed.Add((callback, state));
	}
}
