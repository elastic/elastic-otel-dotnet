// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.IntegrationTests.Helpers;

namespace Elastic.OpenTelemetry.IntegrationTests;

public class LocalNuGetFeedTests
{
	[Fact]
	public void FindsExactPackageIdWithoutSelectingAutoInstrumentation()
	{
		using var feed = new LocalNuGetFeed();
		var package = Path.Combine(feed.FeedPath, "Elastic.OpenTelemetry.1.0.0.nupkg");
		File.WriteAllText(package, string.Empty);
		File.WriteAllText(Path.Combine(feed.FeedPath, "Elastic.OpenTelemetry.AutoInstrumentation.2.0.0.nupkg"), string.Empty);

		Assert.Equal(package, LocalNuGetFeed.FindPackage(feed.FeedPath, "Elastic.OpenTelemetry"));
		Assert.Equal("1.0.0", feed.GetPackageVersion("Elastic.OpenTelemetry"));
	}

	[Theory]
	[InlineData(0)]
	[InlineData(2)]
	public void RejectsMissingOrAmbiguousArtifacts(int packageCount)
	{
		using var feed = new LocalNuGetFeed();
		for (var i = 0; i < packageCount; i++)
			File.WriteAllText(Path.Combine(feed.FeedPath, $"Elastic.OpenTelemetry.1.0.{i}.nupkg"), string.Empty);

		var exception = Assert.Throws<InvalidOperationException>(() => LocalNuGetFeed.FindPackage(feed.FeedPath, "Elastic.OpenTelemetry"));
		Assert.Contains(feed.FeedPath, exception.Message);
	}
}
