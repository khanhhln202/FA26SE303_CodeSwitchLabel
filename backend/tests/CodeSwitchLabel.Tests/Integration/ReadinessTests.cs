using System.Net;
using CodeSwitchLabel.Tests.Infrastructure;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class ReadinessTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task ReadinessRequiresStorageWhileHealthStillReportsDatabaseAccess()
    {
        using var ready = await GetAsync("/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        Fixture.ObjectStorageAvailable = false;
        try
        {
            using var unavailable = await GetAsync("/ready");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);

            using var healthy = await GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);
        }
        finally
        {
            Fixture.ObjectStorageAvailable = true;
        }
    }
}
