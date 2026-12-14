using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeSwitchLabel.Tests.Infrastructure;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
public sealed class LlmUsageApiTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task OnlyAdminCanReadUsage()
    {
        const string path = "/api/llm/usage";
        var cancellationToken = TestContext.Current.CancellationToken;
        using var anonymous = await Client.GetAsync(path, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var manager = CreateAuthenticatedClient(await GetManagerTokenAsync());
        using var forbidden = await manager.GetAsync(path, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var admin = CreateAuthenticatedClient(await GetAdminTokenAsync());
        using var success = await admin.GetAsync(path, cancellationToken);
        success.EnsureSuccessStatusCode();
        Assert.True(success.Headers.CacheControl?.NoStore);
        var rows = await success.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        Assert.Equal(JsonValueKind.Array, rows.ValueKind);
    }
}
