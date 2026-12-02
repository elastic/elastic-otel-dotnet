// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Elastic.OpenTelemetry.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Elastic.OpenTelemetry.Core;

/// <summary>
/// Records which EDOT registrations have already been made on an <see cref="IServiceCollection"/>.
/// </summary>
/// <remarks>
/// <para>
///   The hosting APIs return a new builder instance on every call, so whether defaults were already applied can only be
///   answered per service collection. The state is held in a <see cref="ConditionalWeakTable{TKey, TValue}"/> so
///   two collections never share it and it never outlives its collection.
/// </para>
/// <para>
///   <c>TryClaim*</c> returns <see langword="true"/> for the first caller only, who must then do the work. <c>Release*</c>
///   withdraws a claim when that work throws. An <see cref="IServiceCollection"/> is not safe for concurrent modification,
///   so the lock only keeps this bookkeeping consistent.
/// </para>
/// </remarks>
internal sealed class SignalRegistrations
{
#pragma warning disable IDE0028 // Simplify collection initialization
	private static readonly ConditionalWeakTable<IServiceCollection, SignalRegistrations> Table = new();
#pragma warning restore IDE0028 // Simplify collection initialization

	private readonly Lock _lock = new();

	private Signals _defaultsApplied = Signals.None;
	private Signals _otlpExporterAdded = Signals.None;
	private bool _otlpExporterOptionsConfigured;

	private SignalRegistrations() { }

	internal static SignalRegistrations GetOrAdd(IServiceCollection services) =>
		Table.GetValue(services, static _ => new SignalRegistrations());

	internal static bool TryGet(IServiceCollection services, [NotNullWhen(true)] out SignalRegistrations? registrations) =>
		Table.TryGetValue(services, out registrations);

	internal bool TryClaimDefaults(Signals signal)
	{
		using (_lock.EnterScope())
		{
			if ((_defaultsApplied & signal) == signal)
				return false;

			_defaultsApplied |= signal;
			return true;
		}
	}

	internal void ReleaseDefaults(Signals signal)
	{
		using (_lock.EnterScope())
			_defaultsApplied &= ~signal;
	}

	internal bool TryClaimOtlpExporter(Signals signal)
	{
		using (_lock.EnterScope())
		{
			if ((_otlpExporterAdded & signal) == signal)
				return false;

			_otlpExporterAdded |= signal;
			return true;
		}
	}

	internal void ReleaseOtlpExporter(Signals signal)
	{
		using (_lock.EnterScope())
			_otlpExporterAdded &= ~signal;
	}

	internal bool TryClaimOtlpExporterOptions()
	{
		using (_lock.EnterScope())
		{
			if (_otlpExporterOptionsConfigured)
				return false;

			_otlpExporterOptionsConfigured = true;
			return true;
		}
	}

	internal void ReleaseOtlpExporterOptions()
	{
		using (_lock.EnterScope())
			_otlpExporterOptionsConfigured = false;
	}
}
