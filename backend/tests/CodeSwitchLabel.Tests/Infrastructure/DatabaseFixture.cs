using CodeSwitchLabel.Api.BackgroundJobs;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using CodeSwitchLabel.Services.Seeding;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace CodeSwitchLabel.Tests.Infrastructure;

/// <summary>
/// Combined fixture: PostgreSQL Testcontainer + WebApplicationFactory.
/// Tests in the "Database" collection share one PostgreSQL container. Use distinct test data
/// rather than assuming each test starts with an empty database.
/// </summary>
public sealed class DatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container;
    private readonly ILogger<DatabaseFixture> _logger;
    private WebApplicationFactory<Program>? _factory;
    private IServiceProvider? _serviceProvider;
    private readonly Dictionary<string, byte[]> _storedObjects = new(StringComparer.Ordinal);

    public DatabaseFixture()
    {
        using var loggerFactory = LoggerFactory.Create(b => b.AddConsole());
        _logger = loggerFactory.CreateLogger<DatabaseFixture>();

        _container = new PostgreSqlBuilder("postgres:16-alpine")
            .WithDatabase("codeswitchlabel")
            .WithUsername("csl")
            .WithPassword("csl_test_password")
            .WithPortBinding(5432, true)
            .Build();
    }

    /// <summary>Connection string for direct database access (e.g., repositories, EF Core).</summary>
    public string ConnectionString => new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
    {
        IncludeErrorDetail = true
    }.ConnectionString;

    /// <summary>HTTP client for API calls (no auth).</summary>
    public HttpClient Client { get; private set; } = null!;

    internal IServiceScope CreateScope() => _serviceProvider!.CreateScope();

    public bool ObjectStorageAvailable { get; set; } = true;

    /// <summary>Fake ffprobe duration; tests can override to exercise QC pass/fail branches.</summary>
    /// <remarks>Khóa khi đọc/ghi vì E2E đổi qua lại giữa các test chạy tuần tự.</remarks>
    public decimal ProbeDurationSec
    {
        get { lock (_audioFakeLock) return _probeDurationSec; }
        set { lock (_audioFakeLock) _probeDurationSec = value; }
    }

    /// <summary>Fake signal metrics; default is a clean recording.</summary>
    public AudioSignalMetrics SignalMetrics
    {
        get { lock (_audioFakeLock) return _signalMetrics; }
        set { lock (_audioFakeLock) _signalMetrics = value; }
    }

    private readonly object _audioFakeLock = new();
    private decimal _probeDurationSec = 5.0m;
    private AudioSignalMetrics _signalMetrics = new(0.1m, 0.1m, -23.5m, -1.2m, false);

    /// <summary>Trả fake âm thanh về mặc định sau mỗi test đổi nó (dùng trong try/finally).</summary>
    public void ResetAudioFakes()
    {
        ProbeDurationSec = 5.0m;
        SignalMetrics = new AudioSignalMetrics(0.1m, 0.1m, -23.5m, -1.2m, false);
    }

    public async ValueTask InitializeAsync()
    {
        _logger.LogInformation("Starting PostgreSQL Testcontainer...");
        await _container.StartAsync(TestContext.Current.CancellationToken);

        _logger.LogInformation("Running database schema initialization (docs/FA26SE303_CodeSwitchLabel.sql)...");
        await InitializeDatabaseAsync();

        _logger.LogInformation("Seeding common test data...");
        await SeedTestDataAsync();

        _logger.LogInformation("Building WebApplicationFactory...");
        await BuildWebApplicationFactoryAsync();

        _logger.LogInformation("DatabaseFixture ready at {ConnectionString}", ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        _logger.LogInformation("Disposing DatabaseFixture...");
        Client?.Dispose();
        _factory?.Dispose();
        _logger.LogInformation("Stopping PostgreSQL Testcontainer...");
        await _container.DisposeAsync();
    }

    /// <summary>Create an authenticated HTTP client with Bearer token.</summary>
    public HttpClient CreateClientWithAuth(string accessToken)
    {
        var client = _factory!.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    /// <summary>Issue an access token for a test user directly via IAccessTokenIssuer.</summary>
    public async Task<string> GetAccessTokenAsync(string email)
    {
        if (_serviceProvider == null)
            throw new InvalidOperationException("Fixture not initialized");

        using var scope = _serviceProvider.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CodeSwitchLabelDbContext>();
        var issuer = sp.GetRequiredService<IAccessTokenIssuer>();

        var user = await db.AppUsers.Include(u => u.Role).FirstAsync(u => u.Email == email, TestContext.Current.CancellationToken);
        var token = issuer.Issue(user);
        return token.AccessToken;
    }

    /// <summary>Issue access tokens for common test roles (production seed emails).</summary>
    public async Task<string> GetAdminTokenAsync() => await GetAccessTokenAsync("admin@codeswitchlabel.local");
    public async Task<string> GetManagerTokenAsync() => await GetAccessTokenAsync("manager@codeswitchlabel.local");
    public async Task<string> GetReviewerTokenAsync() => await GetAccessTokenAsync("reviewer@codeswitchlabel.local");
    public async Task<string> GetReviewer2TokenAsync() => await GetAccessTokenAsync("reviewer2@codeswitchlabel.local");
    public async Task<string> GetReviewer3TokenAsync() => await GetAccessTokenAsync("reviewer3@codeswitchlabel.local");
    public async Task<string> GetSpeakerTokenAsync() => await GetAccessTokenAsync("speaker1@codeswitchlabel.local");

    private async Task BuildWebApplicationFactoryAsync()
    {
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                // PHẢI đặt bằng UseSetting, không phải ConfigureAppConfiguration: Program.cs đọc chuỗi kết nối
                // ngay lúc dựng builder, trước khi ConfigureAppConfiguration được áp. Đặt sai chỗ thì API trong
                // test nối vào database dev trên máy lập trình viên, ghi rác vào đó, còn phần kiểm tra lại đọc
                // database tạm nên không thấy gì.
                builder.UseSetting("ConnectionStrings:Postgres", ConnectionString);

                builder.ConfigureAppConfiguration((context, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Postgres"] = ConnectionString,
                        ["Jwt:Issuer"] = "codeswitchlabel-api",
                        ["Jwt:Audience"] = "codeswitchlabel-web",
                        ["Jwt:Key"] = "test-signing-key-32-bytes-minimum-length!!",
                        ["Jwt:ExpiryMinutes"] = "60",
                        ["ObjectStorage:ServiceUrl"] = "http://localhost:9000",
                        ["ObjectStorage:AccessKey"] = "test",
                        ["ObjectStorage:SecretKey"] = "test",
                        ["ObjectStorage:BucketName"] = "recordings",
                        ["ObjectStorage:Region"] = "us-east-1",
                        ["ObjectStorage:ForcePathStyle"] = "true",
                        ["ObjectStorage:PresignedUrlMinutes"] = "15",
                        ["Audio:FfmpegPath"] = "ffmpeg",
                        ["Audio:FfprobePath"] = "ffprobe",
                        ["Audio:TargetSampleRate"] = "16000",
                        ["Audio:TargetChannels"] = "1",
                        ["Audio:ProcessTimeoutSeconds"] = "60",
                        ["Audio:MaxUploadMegabytes"] = "20",
                        ["Cors:AllowedOrigins:0"] = "http://localhost:5173",
                        ["Seed:DefaultPassword"] = "Codeswitch@2026"
                    }!);
                });

                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll(typeof(IObjectStorage));
                    services.RemoveAll(typeof(IAudioProcessor));
                    services.RemoveAll(typeof(TimeProvider));

                    // Job integration tests drive the queue with their own storage mock.
                    var retryWorker = services.SingleOrDefault(x => x.ImplementationType == typeof(LabelRetryWorker));
                    if (retryWorker is not null) services.Remove(retryWorker);
                    var scriptImportWorker = services.SingleOrDefault(service =>
                        service.ServiceType == typeof(IHostedService) &&
                        service.ImplementationType == typeof(ScriptImportWorker));
                    if (scriptImportWorker is not null)
                        services.Remove(scriptImportWorker);

                    // KHÔNG tắt AccountStateValidator ở đây. Nó là chỗ thực thi luật "khoá tài khoản,
                    // đổi vai hay đổi mật khẩu có hiệu lực ngay"; tắt đi thì luật đó không còn test nào phủ,
                    // và test cũng không còn giống môi trường thật. Cái giá là một truy vấn theo khoá chính
                    // cho mỗi request — không đáng kể so với thời gian chạy một test tích hợp.

                    var mockStorage = new Mock<IObjectStorage>();
                    mockStorage.Setup(s => s.EnsureBucketAsync(It.IsAny<CancellationToken>()))
                        .Returns(Task.CompletedTask);
                    mockStorage.Setup(s => s.CheckBucketAccessAsync(It.IsAny<CancellationToken>()))
                        .Returns(() => ObjectStorageAvailable
                            ? Task.CompletedTask
                            : Task.FromException(new IOException("Object storage unavailable")));
                    mockStorage.Setup(s => s.UploadAsync(
                            It.IsAny<string>(),
                            It.IsAny<string>(),
                            It.IsAny<string>(),
                            It.IsAny<CancellationToken>()))
                        .Returns((string key, string filePath, string _, CancellationToken _) =>
                        {
                            _storedObjects[key] = File.ReadAllBytes(filePath);
                            return Task.CompletedTask;
                        });
                    mockStorage.Setup(s => s.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                        .Returns((string key, CancellationToken _) =>
                        {
                            _storedObjects.Remove(key);
                            return Task.CompletedTask;
                        });
                    mockStorage.Setup(s => s.GetDownloadUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                        .ReturnsAsync(("http://localhost:9000/test.wav", DateTimeOffset.UtcNow.AddHours(1)));
                    mockStorage.Setup(s => s.GetObjectUrl(It.IsAny<string>()))
                        .Returns((string key) => $"http://localhost:9000/recordings/{key}");
                    mockStorage.Setup(s => s.GetObjectKey(It.IsAny<string>()))
                        .Returns("test.wav");
                    mockStorage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                        .Returns((string key, CancellationToken _) => Task.FromResult<Stream>(
                            _storedObjects.TryGetValue(key, out var stored)
                                ? new MemoryStream(stored)
                                : key.StartsWith("consent-signatures/", StringComparison.Ordinal)
                                    ? new MemoryStream(Convert.FromBase64String(
                                        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/l3sAAAAASUVORK5CYII="))
                                : new MemoryStream([0x52, 0x49, 0x46, 0x46])));
                    services.AddSingleton(mockStorage.Object);

                    var mockAudio = new Mock<IAudioProcessor>();
                    mockAudio.Setup(a => a.ProbeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                        .ReturnsAsync(() => new AudioProbeResult(ProbeDurationSec, 16000, 1, "pcm_s16le"));
                    mockAudio.Setup(a => a.ConvertToWavAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                        .Returns((string _, string outputPath, CancellationToken _, int? _) =>
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                            File.WriteAllBytes(outputPath, [0x52, 0x49, 0x46, 0x46]);
                            return Task.CompletedTask;
                        });
                    mockAudio.Setup(a => a.AnalyzeSignalAsync(
                            It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<decimal>(), It.IsAny<decimal>(),
                            It.IsAny<CancellationToken>()))
                        .ReturnsAsync(() => SignalMetrics);
                    services.AddSingleton(mockAudio.Object);

                    services.AddSingleton(TimeProvider.System);
                });
            });

        Client = _factory.CreateClient();

        // Use factory's service provider for token generation to ensure key matches
        _serviceProvider = _factory.Services;
    }

    private async Task InitializeDatabaseAsync()
    {
        var sqlPath = FindSchemaFile();
        var sql = await File.ReadAllTextAsync(sqlPath, TestContext.Current.CancellationToken);

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var migrationPath = FindV40Migration();
        await using var migration = new NpgsqlCommand(
            await File.ReadAllTextAsync(migrationPath, TestContext.Current.CancellationToken), connection);
        await migration.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var followUpPath = FindV45Migration();
        await using var followUp = new NpgsqlCommand(
            await File.ReadAllTextAsync(followUpPath, TestContext.Current.CancellationToken), connection);
        await followUp.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var stageReviewersMigrationPath = FindV46Migration();
        await using var stageReviewersMigration = new NpgsqlCommand(
            await File.ReadAllTextAsync(stageReviewersMigrationPath, TestContext.Current.CancellationToken), connection);
        await stageReviewersMigration.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var videoProgressMigrationPath = FindV49Migration();
        await using var videoProgressMigration = new NpgsqlCommand(
            await File.ReadAllTextAsync(videoProgressMigrationPath, TestContext.Current.CancellationToken), connection);
        await videoProgressMigration.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var waveMergeMigrationPath = FindV62Migration();
        await using var waveMergeMigration = new NpgsqlCommand(
            await File.ReadAllTextAsync(waveMergeMigrationPath, TestContext.Current.CancellationToken), connection);
        await waveMergeMigration.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var domainWarehouseMigrationPath = FindV67Migration();
        await using var domainWarehouseMigration = new NpgsqlCommand(
            await File.ReadAllTextAsync(domainWarehouseMigrationPath, TestContext.Current.CancellationToken), connection);
        await domainWarehouseMigration.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        // The consolidated schema contains V71; reapply it after the fixture's legacy overrides.
        var warehouseMigrationPath = FindWarehouseMigration();
        await using var warehouseMigration = new NpgsqlCommand(
            await File.ReadAllTextAsync(warehouseMigrationPath, TestContext.Current.CancellationToken), connection);
        await warehouseMigration.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var sharedWarehousePath = Path.Combine(Path.GetDirectoryName(warehouseMigrationPath)!,
            "V73__shared_warehouse_imports.sql");
        await using var sharedWarehouse = new NpgsqlCommand(
            await File.ReadAllTextAsync(sharedWarehousePath, TestContext.Current.CancellationToken), connection);
        await sharedWarehouse.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var llmPath = Path.Combine(Path.GetDirectoryName(warehouseMigrationPath)!, "V74__llm_configurations.sql");
        await using var llm = new NpgsqlCommand(await File.ReadAllTextAsync(llmPath, TestContext.Current.CancellationToken), connection);
        await llm.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        var retryPath = Path.Combine(Path.GetDirectoryName(llmPath)!, "V76__llm_label_retry.sql");
        await using var retry = new NpgsqlCommand(await File.ReadAllTextAsync(retryPath, TestContext.Current.CancellationToken), connection);
        await retry.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static string FindV40Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "migrations", "V40__free_batch_and_report_quota.sql");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("V40 migration file not found under the repository.");
    }

    private static string FindV45Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "migrations", "V45__free_batch_sources_and_review_report_task.sql");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("V45 migration file not found under the repository.");
    }

    private static string FindV46Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "migrations", "V46__task_video_stage_reviewers.sql");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("V46 migration file not found under the repository.");
    }

    private static string FindV49Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "migrations", "V49__task_video_progress_without_claim_expiry.sql");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("V49 migration file not found under the repository.");
    }

    private static string FindV62Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "migrations", "V62__allow_admin_to_reparent_wave_tasks.sql");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("V62 migration file not found under the repository.");
    }

    private static string FindV67Migration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "migrations", "V67__domain_free_warehouse_and_free_batch_migration.sql");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("V67 migration file not found under the repository.");
    }

    private static string FindWarehouseMigration()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "migrations", "V71__warehouse_wave_sources.sql");
            if (File.Exists(path)) return path;
        }

        throw new FileNotFoundException("V71 migration file not found under the repository.");
    }

private async Task SeedTestDataAsync()
        {
            _serviceProvider = BuildServiceProvider(ConnectionString);
            using var scope = _serviceProvider.CreateScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CodeSwitchLabelDbContext>();
            var hasher = sp.GetRequiredService<IPasswordHasher>();

            var adminRole = await db.Roles.FirstAsync(r => r.RoleName == RoleName.Admin, TestContext.Current.CancellationToken);
            var managerRole = await db.Roles.FirstAsync(r => r.RoleName == RoleName.TaskManager, TestContext.Current.CancellationToken);
            var reviewerRole = await db.Roles.FirstAsync(r => r.RoleName == RoleName.Reviewer, TestContext.Current.CancellationToken);
            var speakerRole = await db.Roles.FirstAsync(r => r.RoleName == RoleName.Speaker, TestContext.Current.CancellationToken);

            // Test users (@test.local) - for integration tests using IntegrationTestBase
            var admin = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "admin@test.local", TestContext.Current.CancellationToken);
            if (admin == null)
            {
                admin = new AppUser
                {
                    RoleId = adminRole.RoleId,
                    FullName = "Test Admin",
                    Email = "admin@test.local",
                    PasswordHash = hasher.Hash("Test@123456"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(admin);
            }

            var manager = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "manager@test.local", TestContext.Current.CancellationToken);
            if (manager == null)
            {
                manager = new AppUser
                {
                    RoleId = managerRole.RoleId,
                    FullName = "Test Manager",
                    Email = "manager@test.local",
                    PasswordHash = hasher.Hash("Test@123456"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(manager);
            }

            var reviewer = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "reviewer@test.local", TestContext.Current.CancellationToken);
            if (reviewer == null)
            {
                reviewer = new AppUser
                {
                    RoleId = reviewerRole.RoleId,
                    FullName = "Test Reviewer",
                    Email = "reviewer@test.local",
                    PasswordHash = hasher.Hash("Test@123456"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(reviewer);
            }

            var reviewer2 = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "reviewer2@test.local", TestContext.Current.CancellationToken);
            if (reviewer2 == null)
            {
                reviewer2 = new AppUser
                {
                    RoleId = reviewerRole.RoleId,
                    FullName = "Test Reviewer 2",
                    Email = "reviewer2@test.local",
                    PasswordHash = hasher.Hash("Test@123456"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(reviewer2);
            }

            var reviewer3 = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "reviewer3@test.local", TestContext.Current.CancellationToken);
            if (reviewer3 == null)
            {
                reviewer3 = new AppUser
                {
                    RoleId = reviewerRole.RoleId,
                    FullName = "Test Reviewer 3",
                    Email = "reviewer3@test.local",
                    PasswordHash = hasher.Hash("Test@123456"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(reviewer3);
            }

            var speaker = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "speaker@test.local", TestContext.Current.CancellationToken);
            if (speaker == null)
            {
                speaker = new AppUser
                {
                    RoleId = speakerRole.RoleId,
                    FullName = "Test Speaker",
                    Email = "speaker@test.local",
                    PasswordHash = hasher.Hash("Test@123456"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow,
                    SpeakerProfile = new SpeakerProfile
                    {
                        BirthYear = 2000,
                        Province = "TP. Hồ Chí Minh",
                        EnglishLevel = 6.5m,
                        Occupation = Occupation.Student,
                        Major = "IT"
                    }
                };
                db.AppUsers.Add(speaker);
            }

            // Production seed users (@codeswitchlabel.local) - for WebApplicationFactory e2e tests
            // Matches appsettings.Development.json Seed:DefaultPassword = "Codeswitch@2026"
            var prodAdmin = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "admin@codeswitchlabel.local", TestContext.Current.CancellationToken);
            if (prodAdmin == null)
            {
                prodAdmin = new AppUser
                {
                    RoleId = adminRole.RoleId,
                    FullName = "Quản trị hệ thống",
                    Email = "admin@codeswitchlabel.local",
                    PasswordHash = hasher.Hash("Codeswitch@2026"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(prodAdmin);
            }

            var prodManager = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "manager@codeswitchlabel.local", TestContext.Current.CancellationToken);
            if (prodManager == null)
            {
                prodManager = new AppUser
                {
                    RoleId = managerRole.RoleId,
                    FullName = "Điều phối viên",
                    Email = "manager@codeswitchlabel.local",
                    PasswordHash = hasher.Hash("Codeswitch@2026"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(prodManager);
            }

            var prodReviewer = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "reviewer@codeswitchlabel.local", TestContext.Current.CancellationToken);
            if (prodReviewer == null)
            {
                prodReviewer = new AppUser
                {
                    RoleId = reviewerRole.RoleId,
                    FullName = "Người kiểm duyệt",
                    Email = "reviewer@codeswitchlabel.local",
                    PasswordHash = hasher.Hash("Codeswitch@2026"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(prodReviewer);
            }

            var prodReviewer2 = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "reviewer2@codeswitchlabel.local", TestContext.Current.CancellationToken);
            if (prodReviewer2 == null)
            {
                prodReviewer2 = new AppUser
                {
                    RoleId = reviewerRole.RoleId,
                    FullName = "Người kiểm duyệt số 2",
                    Email = "reviewer2@codeswitchlabel.local",
                    PasswordHash = hasher.Hash("Codeswitch@2026"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(prodReviewer2);
            }

            var prodReviewer3 = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "reviewer3@codeswitchlabel.local", TestContext.Current.CancellationToken);
            if (prodReviewer3 == null)
            {
                prodReviewer3 = new AppUser
                {
                    RoleId = reviewerRole.RoleId,
                    FullName = "Người kiểm duyệt số 3",
                    Email = "reviewer3@codeswitchlabel.local",
                    PasswordHash = hasher.Hash("Codeswitch@2026"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.AppUsers.Add(prodReviewer3);
            }

            var prodSpeaker1 = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "speaker1@codeswitchlabel.local", TestContext.Current.CancellationToken);
            if (prodSpeaker1 == null)
            {
                prodSpeaker1 = new AppUser
                {
                    RoleId = speakerRole.RoleId,
                    FullName = "Người đọc số 1",
                    Email = "speaker1@codeswitchlabel.local",
                    PasswordHash = hasher.Hash("Codeswitch@2026"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow,
                    SpeakerProfile = new SpeakerProfile
                    {
                        BirthYear = 2002,
                        Province = "TP. Hồ Chí Minh",
                        EnglishLevel = 6.5m,
                        Occupation = Occupation.Student,
                        Major = "IT"
                    }
                };
                db.AppUsers.Add(prodSpeaker1);
            }

            var prodSpeaker2 = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == "speaker2@codeswitchlabel.local", TestContext.Current.CancellationToken);
            if (prodSpeaker2 == null)
            {
                prodSpeaker2 = new AppUser
                {
                    RoleId = speakerRole.RoleId,
                    FullName = "Người đọc số 2",
                    Email = "speaker2@codeswitchlabel.local",
                    PasswordHash = hasher.Hash("Codeswitch@2026"),
                    Status = UserStatus.Active,
                    CreatedAt = DateTimeOffset.UtcNow,
                    SpeakerProfile = new SpeakerProfile
                    {
                        BirthYear = 2002,
                        Province = "Hà Nội",
                        EnglishLevel = 7.0m,
                        Occupation = Occupation.Student,
                        Major = "Business"
                    }
                };
                db.AppUsers.Add(prodSpeaker2);
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);

            // Đảm bảo mọi tài khoản prod đều có hash thật, kể cả hàng admin SQL seed
            // để trống password_hash (gap #3: không lưu hash cứng trong lược đồ).
            foreach (var u in new[] { prodAdmin, prodManager, prodReviewer, prodReviewer2, prodReviewer3, prodSpeaker1, prodSpeaker2 })
            {
                u.PasswordHash = hasher.Hash("Codeswitch@2026");
            }
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);

            admin = await db.AppUsers.FirstAsync(u => u.Email == "admin@test.local", TestContext.Current.CancellationToken);
            manager = await db.AppUsers.FirstAsync(u => u.Email == "manager@test.local", TestContext.Current.CancellationToken);
            reviewer = await db.AppUsers.FirstAsync(u => u.Email == "reviewer@test.local", TestContext.Current.CancellationToken);
            speaker = await db.AppUsers.FirstAsync(u => u.Email == "speaker@test.local", TestContext.Current.CancellationToken);

            foreach (var domain in new[] { "ItTechnology", "Education", "DailyLife" })
            {
                var exists = await db.UserDomains.AnyAsync(d => d.UserId == reviewer.UserId && d.Domain == domain, TestContext.Current.CancellationToken);
                if (!exists)
                {
                    db.UserDomains.Add(new UserDomain
                    {
                        UserId = reviewer.UserId,
                        Domain = domain,
                        AssignedAt = DateTimeOffset.UtcNow
                    });
                }
            }

            // Also assign domains to production reviewers
            var prodReviewers = await db.AppUsers
                .Where(u => u.Email.StartsWith("reviewer@codeswitchlabel"))
                .Select(u => u.UserId)
                .ToListAsync(TestContext.Current.CancellationToken);

            foreach (var userId in prodReviewers)
            {
                foreach (var domain in new[] { "ItTechnology", "Education", "DailyLife" })
                {
                    var exists = await db.UserDomains.AnyAsync(d => d.UserId == userId && d.Domain == domain, TestContext.Current.CancellationToken);
                    if (!exists)
                    {
                        db.UserDomains.Add(new UserDomain
                        {
                            UserId = userId,
                            Domain = domain,
                            AssignedAt = DateTimeOffset.UtcNow
                        });
                    }
                }
            }

            var wave = await db.Waves.FirstOrDefaultAsync(c => c.WaveName == "Test Wave", TestContext.Current.CancellationToken);
            if (wave == null)
            {
                wave = new Wave
                {
                    WaveName = "Test Wave",
                    Domain = "ItTechnology",
                    TargetQty = 2000,
                    Status = WaveStatus.Open,
                    CreatedBy = admin.UserId,
                    AssignedTo = manager.UserId,
                    CreatedAt = DateTimeOffset.UtcNow
                };
                db.Waves.Add(wave);
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

    private static IServiceProvider BuildServiceProvider(string connectionString)
    {
        var services = new ServiceCollection();

        services.AddLogging(b => b.AddConsole().SetMinimumLevel(LogLevel.Warning));

        services.AddCodeSwitchLabel(connectionString);

        services.Configure<JwtOptions>(o =>
        {
            o.Issuer = "codeswitchlabel-api";
            o.Audience = "codeswitchlabel-web";
            o.Key = "test-signing-key-32-bytes-minimum-length!!";
            o.ExpiryMinutes = 60;
        });

        services.Configure<ObjectStorageOptions>(o =>
        {
            o.ServiceUrl = "http://localhost:9000";
            o.AccessKey = "test";
            o.SecretKey = "test";
            o.BucketName = "recordings";
            o.Region = "us-east-1";
            o.ForcePathStyle = true;
            o.PresignedUrlMinutes = 15;
        });

        services.Configure<AudioOptions>(o =>
        {
            o.FfmpegPath = "ffmpeg";
            o.FfprobePath = "ffprobe";
            o.TargetSampleRate = 16000;
            o.TargetChannels = 1;
            o.ProcessTimeoutSeconds = 60;
            o.MaxUploadMegabytes = 20;
        });

        services.AddSingleton(TimeProvider.System);

        var mockStorage = new Mock<IObjectStorage>();
        mockStorage.Setup(s => s.EnsureBucketAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        mockStorage.Setup(s => s.GetDownloadUrlAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(("http://localhost:9000/test.wav", DateTimeOffset.UtcNow.AddHours(1)));
        mockStorage.Setup(s => s.GetObjectUrl(It.IsAny<string>()))
            .Returns((string key) => $"http://localhost:9000/recordings/{key}");
        mockStorage.Setup(s => s.GetObjectKey(It.IsAny<string>()))
            .Returns("test.wav");
        mockStorage.Setup(s => s.OpenReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult<Stream>(new MemoryStream([0x52, 0x49, 0x46, 0x46])));

        services.AddSingleton(mockStorage.Object);

        var mockAudio = new Mock<IAudioProcessor>();
        mockAudio.Setup(a => a.ProbeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AudioProbeResult(5.0m, 16000, 1, "pcm_s16le"));
        mockAudio.Setup(a => a.ConvertToWavAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string outputPath, CancellationToken _, int? _) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                File.WriteAllBytes(outputPath, [0x52, 0x49, 0x46, 0x46]);
                return Task.CompletedTask;
            });
        mockAudio.Setup(a => a.AnalyzeSignalAsync(
                It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<decimal>(), It.IsAny<decimal>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AudioSignalMetrics(0.1m, 0.1m, -23.5m, -1.2m, false));

        services.AddSingleton(mockAudio.Object);

        return services.BuildServiceProvider();
    }

    private static string FindSchemaFile()
    {
        // Bản chép sang thư mục build (xem .csproj) là đường đi thường gặp; nếu không có thì đi ngược
        // lên cây thư mục tìm docs/FA26SE303_CodeSwitchLabel.sql. Cách này không phụ thuộc repo nằm ở đâu trên
        // máy nào, nên chạy được cả trên máy dev lẫn CI — đường dẫn cứng thì không.
        var tried = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "FA26SE303_CodeSwitchLabel.sql")
        };

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            tried.Add(Path.Combine(dir.FullName, "docs", "FA26SE303_CodeSwitchLabel.sql"));
        }

        foreach (var path in tried)
        {
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException(
            $"Schema file not found. Tried: {string.Join(", ", tried)}. " +
            "Ensure docs/FA26SE303_CodeSwitchLabel.sql exists in the repository.");
    }
}

/// <summary>
/// Collection fixture: single DatabaseFixture for all integration + e2e tests.
/// DisableParallelization ensures sequential execution (shared container).
/// </summary>
[CollectionDefinition("Database", DisableParallelization = true)]
public sealed class DatabaseCollection : ICollectionFixture<DatabaseFixture>
{
}
