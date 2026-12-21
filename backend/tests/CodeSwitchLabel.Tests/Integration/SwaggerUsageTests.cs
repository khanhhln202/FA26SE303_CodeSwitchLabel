using System.Net.Http.Json;
using System.Text.Json;
using CodeSwitchLabel.Tests.Infrastructure;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
public sealed class SwaggerUsageTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task EveryOperationHasInstructionsAndExamplesForItsInputs()
    {
        var spec = await fixture.Client.GetFromJsonAsync<JsonElement>(
            "/swagger/v1/swagger.json", TestContext.Current.CancellationToken);
        var groups = spec.GetProperty("tags").EnumerateArray()
            .Select(tag => tag.GetProperty("name").GetString()).ToHashSet();
        Assert.True(groups.SetEquals(CodeSwitchLabel.Api.Infrastructure.ApiTags.Ordered.Select(tag => tag.Name)));
        var paths = spec.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/ready", out _));
        Assert.True(paths.TryGetProperty("/health", out _));
        foreach (var path in paths.EnumerateObject())
        foreach (var method in path.Value.EnumerateObject())
        {
            var api = method.Value;
            var name = $"{method.Name} {path.Name}";
            // Mỗi thao tác có một vị trí duy nhất trong Swagger và bảng tra cứu.
            var group = Assert.Single(api.GetProperty("tags").EnumerateArray()).GetString();
            Assert.Contains(group, groups);
            Assert.True(api.TryGetProperty("summary", out var summary) && !string.IsNullOrWhiteSpace(summary.GetString()), name);
            Assert.Contains("Try it out", api.GetProperty("description").GetString());
            if (api.TryGetProperty("parameters", out var parameters))
            {
                foreach (var parameter in parameters.EnumerateArray())
                {
                    Assert.True(parameter.TryGetProperty("description", out _), name);
                    if (parameter.TryGetProperty("required", out var required) && required.GetBoolean())
                        Assert.True(parameter.TryGetProperty("example", out _), name);
                }
            }

            if (!api.TryGetProperty("requestBody", out var body)) continue;
            var content = body.GetProperty("content");
            if (content.TryGetProperty("application/json", out var json))
                Assert.True(json.TryGetProperty("example", out var example) && example.ValueKind != JsonValueKind.Null, name);
            if (content.TryGetProperty("multipart/form-data", out var form))
                Assert.Contains(form.GetProperty("schema").GetProperty("properties").EnumerateObject(),
                    field => field.Value.TryGetProperty("format", out var format) && format.GetString() == "binary");
        }

        var dataset = paths.GetProperty("/api/datasets/{id}").GetProperty("get");
        Assert.Contains("GET /api/datasets", dataset.GetProperty("parameters")[0].GetProperty("description").GetString());
        Assert.DoesNotContain("Reviewer", dataset.GetProperty("description").GetString());
        var key = paths.GetProperty("/api/llm/configs/{id}/key").GetProperty("put");
        Assert.True(key.GetProperty("responses").TryGetProperty("204", out _));
    }
}
