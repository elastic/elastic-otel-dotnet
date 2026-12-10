// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Diagnostics;

namespace Elastic.OpenTelemetry.Tests.Diagnostics;

public class EndOfLifeRuntimeTests
{
	[Theory]
	[InlineData(".NET 6.0.36", null, null, true, false)]
	[InlineData(".NET 8.0.11", null, null, true, false)]
	[InlineData(".NET 9.0.0", null, null, true, false)]
	[InlineData(".NET Core 3.1.32", null, null, true, false)]
	[InlineData(".NET Core 2.1.30", null, null, true, false)]
	[InlineData(".NET 10.0.0", null, null, false, false)]
	[InlineData(".NET 10.0.0-preview.1.25080.5", null, null, false, false)]
	[InlineData(".NET 11.0.0", null, null, false, false)]
	[InlineData(".NET Framework 4.8.9300.0", null, null, false, false)]
	[InlineData(".NET Framework 4.7.3190.0", null, null, false, false)]
	// Registry Release value is definitive
	[InlineData(".NET Framework 4.0.30319.42000", 394802, null, false, false)] // 4.6.2
	[InlineData(".NET Framework 4.0.30319.42000", 460798, null, false, false)] // 4.7
	[InlineData(".NET Framework 4.0.30319.42000", 394271, null, true, false)] // 4.6.1
	[InlineData(".NET Framework 4.0.30319.42000", 379893, null, true, false)] // 4.5.2
	[InlineData(".NET Framework 4.0.30319.42000", 394271, "4.6.1590.0", true, false)] // registry wins
																					  // No registry value: mscorlib fallback is approximate
	[InlineData(".NET Framework 4.0.30319.42000", null, "4.6.1590.0", false, false)] // 4.6.2
	[InlineData(".NET Framework 4.0.30319.42000", null, "4.6.1080.0", true, true)] // 4.6.1
	[InlineData(".NET Framework 4.0.30319.42000", null, "4.0.30319.34209", true, true)] // 4.5
	[InlineData(".NET Framework 4.0.30319.42000", null, null, false, false)] // unknown: do not warn
	[InlineData("Mono 6.12.0", null, null, false, false)]
	[InlineData(".NET xyz", null, null, false, false)]
	[InlineData("", null, null, false, false)]
	[InlineData(null, null, null, false, false)]
	public void GetEndOfLifeReason_ReturnsExpected(string? description, int? release, string? mscorlib, bool isEndOfLife, bool isApproximate)
	{
		var reason = EndOfLifeRuntime.GetEndOfLifeReason(description, release, mscorlib, out var approximate);

		if (isEndOfLife)
			Assert.False(string.IsNullOrEmpty(reason));
		else
			Assert.Null(reason);

		Assert.Equal(isApproximate, approximate);
	}

	[Fact]
	public void LogWarningIfEndOfLife_LogsWarning_OnlyWhenCurrentRuntimeIsEndOfLife()
	{
		var logger = new CapturingLogger();

		EndOfLifeRuntime.LogWarningIfEndOfLife(logger);

		// Current test runtimes are .NET 10+, so no warning is expected.
		var expectEndOfLife = EndOfLifeRuntime.GetEndOfLifeReason(
			System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, null, null, out _) is not null;

		if (expectEndOfLife)
		{
			var (Level, Message) = Assert.Single(logger.Entries);
			Assert.Equal(LogLevel.Warning, Level);
			Assert.Contains("past end of life", Message);
		}
		else
		{
			Assert.Empty(logger.Entries);
		}
	}

	private sealed class CapturingLogger : ILogger
	{
		public List<(LogLevel Level, string Message)> Entries { get; } = [];

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			Entries.Add((logLevel, formatter(state, exception)));
	}
}
