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
        var ui = await fixture.Client.GetStringAsync("/index.html", TestContext.Current.CancellationToken);
        Assert.Contains("CodeSwitchLabel API", ui);
        var config = await fixture.Client.GetStringAsync("/index.js", TestContext.Current.CancellationToken);
        Assert.Contains("/swagger/v1/swagger.json", config);
        var groups = spec.GetProperty("tags").EnumerateArray()
            .Select(tag => tag.GetProperty("name").GetString()).ToArray();
        Assert.Equal(CodeSwitchLabel.Api.Infrastructure.ApiTags.Ordered.Select(tag => tag.Name), groups);
        foreach (var tag in spec.GetProperty("tags").EnumerateArray())
            Assert.Contains("**Luồng nghiệp vụ**", tag.GetProperty("description").GetString());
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
            var description = api.GetProperty("description").GetString()!;
            var sections = description.Split("**Cách thử**");
            Assert.Equal(2, sections.Length);
            Assert.DoesNotContain("**Luồng nghiệp vụ**", description);
            var remarks = sections[0].Split(["Vai trò yêu cầu:", "Yêu cầu đăng nhập bằng JWT."], StringSplitOptions.None)[0].Trim();
            Assert.True(remarks.Length >= 60, name);
            foreach (var response in api.GetProperty("responses").EnumerateObject())
                Assert.False(string.IsNullOrWhiteSpace(response.Value.GetProperty("description").GetString()), name);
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
            var bodySchema = content.EnumerateObject().First().Value.GetProperty("schema");
            if (bodySchema.TryGetProperty("type", out var type) && type.GetString() == "boolean")
                Assert.Contains("`false`", api.GetProperty("description").GetString());
            else
                Assert.Contains("Dữ liệu gửi", api.GetProperty("description").GetString());
            if (content.TryGetProperty("application/json", out var json))
                Assert.True(json.TryGetProperty("example", out var example) && example.ValueKind != JsonValueKind.Null, name);
            if (content.TryGetProperty("multipart/form-data", out var form))
                Assert.Contains(form.GetProperty("schema").GetProperty("properties").EnumerateObject(),
                    field => field.Value.TryGetProperty("format", out var format) && format.GetString() == "binary");
        }

        var coordination = paths.GetProperty("/api/tasks/{id}/advance").GetProperty("post");
        Assert.Contains("request_id_reused", coordination.GetProperty("description").GetString());
        var source = paths.GetProperty("/api/source-videos/upload").GetProperty("post");
        Assert.Contains("media_too_large", source.GetProperty("description").GetString());
        var login = paths.GetProperty("/api/auth/login").GetProperty("post");
        Assert.Contains("Địa chỉ email", login.GetProperty("description").GetString());
        Assert.Contains("expiresAt", login.GetProperty("responses").GetProperty("200").GetProperty("description").GetString());
        var routes = paths.EnumerateObject().Select(p => p.Name).ToList();
        Assert.True(routes.IndexOf("/api/reviewer/review-checklist") < routes.IndexOf("/api/reviewer/recordings/next"));
        var upload = paths.GetProperty("/api/recordings").GetProperty("post");
        Assert.Contains("qcPassed", upload.GetProperty("responses").GetProperty("201").GetProperty("description").GetString());
        Assert.Contains("tệp", upload.GetProperty("requestBody").GetProperty("content").GetProperty("multipart/form-data")
            .GetProperty("schema").GetProperty("properties").GetProperty("Audio").GetProperty("description").GetString());
        var release = paths.GetProperty("/api/datasets/{id}/release").GetProperty("post").GetProperty("description").GetString();
        Assert.Contains("ưu tiên", release);
        Assert.Contains("manifest.json", release);
        Assert.Contains("metadata.csv", release);
        var dataset = paths.GetProperty("/api/datasets/{id}").GetProperty("get");
        Assert.Contains("GET /api/datasets", dataset.GetProperty("parameters")[0].GetProperty("description").GetString());
        Assert.DoesNotContain("Reviewer", dataset.GetProperty("description").GetString());
        var key = paths.GetProperty("/api/llm/configs/{id}/key").GetProperty("put");
        Assert.True(key.GetProperty("responses").TryGetProperty("204", out _));
    }
}
