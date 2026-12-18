using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeSwitchLabel.Tests.Infrastructure;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
public sealed class LlmUsageApiTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task SavesEncryptedKeysAndDoesNotRestoreEnvironmentAfterDeletingAll()
    {
        var ct = TestContext.Current.CancellationToken;
        const string path = "/api/llm/configs";
        using var admin = CreateAuthenticatedClient(await GetAdminTokenAsync());
        using var manager = CreateAuthenticatedClient(await GetManagerTokenAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(path, ct)).StatusCode);
        var original = Environment.GetEnvironmentVariable("LLM_ENCRYPTION_KEY");
        await using var db = new Npgsql.NpgsqlConnection(Fixture.ConnectionString);
        await db.OpenAsync(ct);
        try
        {
            Environment.SetEnvironmentVariable("LLM_ENCRYPTION_KEY", Convert.ToBase64String(
                System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
            var before = await admin.GetFromJsonAsync<JsonElement>(path, ct);
            Assert.Equal(".env", before.GetProperty("source").GetString());
            var row = new CodeSwitchLabel.Services.Implementations.LlmEntry(Guid.NewGuid(),
                "test", "Custom", "https://example.org/v1", "demo", "initial", 10, true, "secret-test-key");
            var save = new CodeSwitchLabel.Services.Implementations.LlmSave(0, [row]);
            var first = await admin.PutAsJsonAsync(path, save, ct);
            first.EnsureSuccessStatusCode();
            Assert.DoesNotContain("secret-test-key", await first.Content.ReadAsStringAsync(ct));
            await using var select = new Npgsql.NpgsqlCommand("SELECT api_key_encrypted FROM llm_configs", db);
            var encrypted = Assert.IsType<string>(await select.ExecuteScalarAsync(ct));
            Assert.DoesNotContain("secret-test-key", encrypted);
            Assert.Equal(row.ApiKey, CodeSwitchLabel.Services.Implementations.LlmConfigStore.Crypt(
                encrypted, row.Id, row.Endpoint, false));
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(path, save, ct)).StatusCode);
            var backup = row with { Id = Guid.NewGuid(), Name = "backup", ApiKey = "" };
            var order = save with { Version = 1, Items = [backup, row with { ApiKey = null }] };
            (await admin.PutAsJsonAsync(path, order, ct)).EnsureSuccessStatusCode();
            var usage = await admin.GetFromJsonAsync<JsonElement>("/api/llm/usage", ct);
            Assert.Equal("backup", usage[0].GetProperty("name").GetString());
            Assert.Equal(2, usage[1].GetProperty("priority").GetInt32());
            var workingKey = Environment.GetEnvironmentVariable("LLM_ENCRYPTION_KEY");
            Environment.SetEnvironmentVariable("LLM_ENCRYPTION_KEY", Convert.ToBase64String(new byte[32]));
            var available = await admin.GetFromJsonAsync<JsonElement>("/api/llm/usage", ct);
            Assert.Equal("backup", Assert.Single(available.EnumerateArray()).GetProperty("name").GetString());
            Environment.SetEnvironmentVariable("LLM_ENCRYPTION_KEY", workingKey);
            // Simulate a stored HTTP endpoint whose host is no longer trusted.
            await using (var revoke = new NpgsqlCommand(
                "UPDATE llm_configs SET endpoint = 'http://revoked.example/v1' WHERE priority = 1", db))
                await revoke.ExecuteNonQueryAsync(ct);
            var trusted = await admin.GetFromJsonAsync<JsonElement>("/api/llm/usage", ct);
            Assert.Equal("test", Assert.Single(trusted.EnumerateArray()).GetProperty("name").GetString());
            var edit = save with { Version = 2, Items = [row with { ApiKey = null, IsEnabled = false }] };
            var unsafeEdit = edit with { Items = [edit.Items[0] with { Endpoint = "https://example.net" }] };
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsJsonAsync(path, unsafeEdit, ct)).StatusCode);
            (await admin.PutAsJsonAsync(path, edit, ct)).EnsureSuccessStatusCode();
            var after = await admin.GetFromJsonAsync<JsonElement>(path, ct);
            Assert.True(after.GetProperty("items")[0].GetProperty("hasKey").GetBoolean());
            Assert.False(after.GetProperty("items")[0].GetProperty("isEnabled").GetBoolean());
            Environment.SetEnvironmentVariable("LLM_ENCRYPTION_KEY", Convert.ToBase64String(new byte[32]));
            var locked = await admin.GetFromJsonAsync<JsonElement>(path, ct);
            Assert.True(locked.GetProperty("items")[0].GetProperty("hasKey").GetBoolean());
            Assert.Equal(HttpStatusCode.UnprocessableEntity,
                (await admin.PutAsJsonAsync(path, edit with { Version = 3 }, ct)).StatusCode);
            var keyPath = $"{path}/{row.Id}/key";
            var update = new { version = 3, apiKey = "replacement-test-key" };
            Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync(keyPath, update, ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync(keyPath, update, ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(keyPath, update, ct)).StatusCode);
            var replacement = Assert.IsType<string>(await select.ExecuteScalarAsync(ct));
            Assert.Equal(update.apiKey, LlmConfigStore.Crypt(replacement, row.Id, row.Endpoint, false));
            var rotated = await admin.GetFromJsonAsync<JsonElement>(path, ct);
            Assert.False(rotated.GetProperty("items")[0].GetProperty("isEnabled").GetBoolean());
            Environment.SetEnvironmentVariable("LLM_ENCRYPTION_KEY", null);
            (await admin.PutAsJsonAsync(path, save with
                { Version = 4, Items = [row with { ApiKey = "" }] }, ct)).EnsureSuccessStatusCode();
            var cleared = await admin.GetFromJsonAsync<JsonElement>(path, ct);
            Assert.False(cleared.GetProperty("items")[0].GetProperty("hasKey").GetBoolean());

            var settings = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString)
                { MaxPoolSize = 1, Timeout = 3 };
            await using var pool = NpgsqlDataSource.Create(settings.ConnectionString);
            var store = new LlmConfigStore(pool, Options.Create(new LlmOptions()),
                Moq.Mock.Of<IOptionsMonitor<LlmOptions>>());
            (await admin.PutAsJsonAsync(path, save with { Version = 5 }, ct)).EnsureSuccessStatusCode();
            var derived = Assert.IsType<string>(await select.ExecuteScalarAsync(ct));
            Assert.StartsWith("jwt-v1:", derived);
            Assert.DoesNotContain(row.ApiKey!, derived);
            var preserve = save with { Version = 6, Items = [row with { ApiKey = null }] };
            (await admin.PutAsJsonAsync(path, preserve, ct)).EnsureSuccessStatusCode();
            Environment.SetEnvironmentVariable("LLM_ENCRYPTION_KEY", workingKey);
            (await admin.PutAsJsonAsync(path, preserve with { Version = 7 }, ct)).EnsureSuccessStatusCode();
            var migrated = Assert.IsType<string>(await select.ExecuteScalarAsync(ct));
            Assert.Equal(row.ApiKey, LlmConfigStore.Crypt(migrated, row.Id, row.Endpoint, false));
            await store.SaveAsync(new LlmSave(8, []), 1, ct);
            var empty = await admin.GetFromJsonAsync<JsonElement>(path, ct);
            Assert.Equal("Database", empty.GetProperty("source").GetString());
            Assert.Equal(0, empty.GetProperty("items").GetArrayLength());
        }
        finally
        {
            Environment.SetEnvironmentVariable("LLM_ENCRYPTION_KEY", original);
            await using var reset = new Npgsql.NpgsqlCommand(
                "DELETE FROM llm_configs; UPDATE llm_config_state SET version=0,activated_at=null,updated_by=null", db);
            await reset.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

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
