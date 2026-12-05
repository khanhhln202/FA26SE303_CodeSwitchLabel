using CodeSwitchLabel.Tests.Infrastructure;
using Npgsql;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class WaveDateMigrationTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task V58_PreservesWaveDatesOnExistingTasks()
    {
        var ct = TestContext.Current.CancellationToken;
        var schema = $"v58_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(ct);

        try
        {
            await ExecuteAsync(connection, $$"""
                CREATE SCHEMA "{{schema}}";
                SET search_path TO "{{schema}}";
                CREATE TYPE task_type AS ENUM ('recording', 'review', 'contribution', 'video');
                CREATE TABLE wave (
                    wave_id bigint PRIMARY KEY,
                    wave_name text NOT NULL,
                    domain text NOT NULL,
                    target_qty integer NOT NULL,
                    start_date date NOT NULL,
                    end_date date NOT NULL,
                    status text NOT NULL,
                    assigned_to bigint,
                    CONSTRAINT ck_wave_dates CHECK (start_date <= end_date)
                );
                CREATE TABLE task (
                    task_id bigint PRIMARY KEY,
                    wave_id bigint REFERENCES wave(wave_id),
                    task_type task_type NOT NULL,
                    target_qty integer NOT NULL,
                    status text NOT NULL,
                    start_date date,
                    deadline timestamptz
                );
                CREATE INDEX idx_wave_dates ON wave(start_date, end_date);
                CREATE VIEW v_wave_progress AS SELECT wave_id FROM wave;
                INSERT INTO wave VALUES (1, 'Existing wave', 'ItTechnology', 2000,
                    DATE '2026-05-01', DATE '2026-05-31', 'in_progress', 1);
                INSERT INTO task VALUES
                    (1, 1, 'recording', 10, 'in_progress', NULL, NULL),
                    (2, 1, 'review', 10, 'in_progress', DATE '2026-05-04', TIMESTAMPTZ '2026-05-10 12:00:00+00');
                """, ct);

            await ExecuteAsync(connection, await File.ReadAllTextAsync(FindMigrationPath(), ct), ct);

            await using var command = new NpgsqlCommand(
                "SELECT task_id, start_date, deadline FROM task ORDER BY task_id", connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(1L, reader.GetInt64(0));
            Assert.Equal(new DateTime(2026, 5, 1), reader.GetDateTime(1));
            Assert.Equal(DateTimeOffset.Parse("2026-05-31T16:59:59.999999Z"), reader.GetFieldValue<DateTimeOffset>(2));
            Assert.True(await reader.ReadAsync(ct));
            Assert.Equal(2L, reader.GetInt64(0));
            Assert.Equal(new DateTime(2026, 5, 4), reader.GetDateTime(1));
            Assert.Equal(DateTimeOffset.Parse("2026-05-10T12:00:00Z"), reader.GetFieldValue<DateTimeOffset>(2));
        }
        finally
        {
            await ExecuteAsync(connection, $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;", ct);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string FindMigrationPath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "migrations", "V58__wave_dates_belong_to_tasks.sql");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("Could not find V58__wave_dates_belong_to_tasks.sql.");
    }
}
