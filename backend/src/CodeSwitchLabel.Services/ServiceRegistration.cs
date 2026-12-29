using Amazon.Runtime;
using Amazon.S3;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CodeSwitchLabel.Services;

public static class ServiceRegistration
{
    public static IServiceCollection AddCodeSwitchLabel(
        this IServiceCollection services, string connectionString)
    {
        // Một NpgsqlDataSource dùng chung: nó giữ pool kết nối và bảng ánh xạ kiểu ENUM.
        //
        // đăng ký bằng FACTORY chứ không phải bằng instance dựng sẵn. Container KHÔNG
        // dispose service mà nó không tự tạo, nên instance dựng sẵn sẽ sống mãi cùng provider —
        // và mỗi test integration dựng một provider riêng (IntegrationTestBase), tức là mỗi test
        // để lại một pool kết nối. PostgreSQL của testcontainer chỉ chịu 100 connection, nên suite
        // chết giữa chừng với "sorry, too many clients already". Đăng ký bằng factory thì container
        // giữ trách nhiệm dispose, và dựng data source cũng chậm lại tới lúc thật sự cần.
        services.AddSingleton(_ => BuildDataSource(connectionString));

        services.AddDbContextPool<CodeSwitchLabelDbContext>((sp, options) =>
            options.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), npgsql =>
            {
                // Phải khai báo ở CẢ HAI chỗ. Data source lo phần đọc ghi ở mức ADO.NET,
                // còn dòng này cho EF biết thuộc tính enum ánh xạ sang kiểu ENUM của PostgreSQL —
                // thiếu nó là EF đọc cột enum thành số nguyên rồi ném InvalidCastException.
                foreach (var (clr, pgName) in PostgresEnums) npgsql.MapEnum(clr, pgName);
            }));

        // Lược đồ để password_hash 60 ký tự, đúng bằng độ dài chuỗi bcrypt.
        services.AddSingleton<IPasswordHasher, BcryptPasswordHasher>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();

        // TimeProvider thay cho DateTimeOffset.UtcNow rải rác: test giả được thời gian.
        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<IAmazonS3>(sp =>
        {
            var o = sp.GetRequiredService<IOptions<ObjectStorageOptions>>().Value;

            var s3Config = new AmazonS3Config
            {
                ServiceURL = o.ServiceUrl,
                ForcePathStyle = o.ForcePathStyle,
                AuthenticationRegion = o.Region,

                // Bản AWS SDK mới mặc định tính checksum cho mọi request; server tự host tương thích S3
                // không phải cái nào cũng hỗ trợ đủ, nên chỉ tính khi thao tác bắt buộc.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };

            return new AmazonS3Client(new BasicAWSCredentials(o.AccessKey, o.SecretKey), s3Config);
        });

        services.AddSingleton<IObjectStorage, S3ObjectStorage>();
        services.AddSingleton<IAudioProcessor, FfmpegAudioProcessor>();

        // Timeout đặt theo từng request; client dùng chung thì không tự cắt.
        services.AddSingleton(_ => new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
        services.AddScoped<LlmConfigStore>();
        services.AddSingleton<LlmHttpClient>();
        services.AddSingleton(sp => new LlmTransport(sp.GetRequiredService<LlmHttpClient>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<LlmTransport>>(), sp.GetService<Npgsql.NpgsqlDataSource>()));
        services.AddScoped<ILabelingService, LabelingService>();
        services.AddScoped<LabelingPipeline>();

        // Máy duyệt bản ghi: dùng chung HttpClient ở trên, timeout cũng đặt theo từng request.
        //
        // Khai Asr:Fallback:Endpoint thì bọc thêm một lớp tự lùi đường: gọi dịch vụ chính
        // trước, hỏng thì gọi dịch vụ dự phòng. Không khai thì chỉ có một client như cũ,
        // nên cấu hình cũ chạy y nguyên.
        // One quota window per configured endpoint/model across scoped clients.
        var cooldowns = new System.Collections.Concurrent.ConcurrentDictionary<(string?, string?), AsrCooldown>();
        AsrCooldown Window(AsrOptions o) => cooldowns.GetOrAdd((o.Endpoint, o.Model), _ => new());
        services.AddSingleton<AsrDiagnostics>();
        services.AddScoped<IAsrClient>(sp =>
        {
            var http = sp.GetRequiredService<HttpClient>();
            var loggers = sp.GetRequiredService<ILoggerFactory>();
            var options = sp.GetRequiredService<IOptions<AsrOptions>>().Value;

            var chinh = new WhisperAsrClient(http, options, loggers.CreateLogger<WhisperAsrClient>()) { Cooldown = Window(options) };

            var lui = string.IsNullOrWhiteSpace(options.Fallback?.Endpoint) ? null
                : new WhisperAsrClient(http, options.Fallback, loggers.CreateLogger<WhisperAsrClient>())
                    { Cooldown = Window(options.Fallback) };

            return new FallbackAsrClient(chinh, lui, loggers.CreateLogger<FallbackAsrClient>(),
                sp.GetRequiredService<AsrDiagnostics>());
        });
        // Corpus hội thoại: CHỈ dùng endpoint ASR cục bộ đã cấu hình, cố ý không bọc
        // FallbackAsrClient — video nguồn không được lặng lẽ đẩy sang nhà cung cấp khác.
        services.AddScoped<ITimedAsrClient>(sp =>
        {
            var http = sp.GetRequiredService<HttpClient>();
            var loggers = sp.GetRequiredService<ILoggerFactory>();
            var asrOptions = sp.GetRequiredService<IOptions<AsrOptions>>().Value;
            var corpus = sp.GetRequiredService<IOptions<SourceCorpusOptions>>().Value;

            var timed = new AsrOptions
            {
                Endpoint = asrOptions.Endpoint,
                ApiKey = asrOptions.ApiKey,
                Model = asrOptions.Model,
                // Để trống: câu trộn Việt–Anh phải được mô hình tự nhận.
                Language = string.Empty,
                TimeoutSeconds = corpus.AsrTimeoutSeconds
            };

            return new WhisperAsrClient(
                http, timed, loggers.CreateLogger<WhisperAsrClient>()) { Cooldown = Window(timed), Diagnostics = sp.GetRequiredService<AsrDiagnostics>() };
        });

        services.AddScoped<IAiReviewRepository, AiReviewRepository>();
        services.AddScoped<IAiReviewService, AiReviewService>();

        services.AddSingleton<InteractiveReads>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IScriptRepository, ScriptRepository>();
        services.AddScoped<IScriptQueueRepository, ScriptQueueRepository>();
        services.AddScoped<IScriptQueueService, ScriptQueueService>();
        // đề xuất câu — hàng chờ riêng của Reviewer, không đi qua script_queue.
        services.AddScoped<IScriptProposalRepository, ScriptProposalRepository>();
        services.AddScoped<IRecordingRepository, RecordingRepository>();
        services.AddScoped<IReviewRepository, ReviewRepository>();
        services.AddScoped<ITaskRepository, TaskRepository>();
        services.AddScoped<IWaveRepository, WaveRepository>();
        services.AddScoped<IUserDomainRepository, UserDomainRepository>();
        services.AddScoped<ISystemConfigRepository, SystemConfigRepository>();
        services.AddScoped<IReasonRepository, ReasonRepository>();
        services.AddScoped<IStatisticsRepository, StatisticsRepository>();

        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IScriptService, ScriptService>();
        services.AddScoped<IScriptImportJobService, ScriptImportJobService>();
        services.AddScoped<IScriptProposalService, ScriptProposalService>();
        services.AddScoped<IScriptAssignmentService, ScriptAssignmentService>();
        services.AddScoped<IRecordingService, RecordingService>();
        services.AddScoped<IReviewService, ReviewService>();

        // Tracker dùng chung DbContext scoped với service gọi nó, nhờ vậy thay đổi tiến độ task
        // nằm chung transaction với việc nộp bản ghi hay duyệt.
        services.AddScoped<ITaskProgressTracker, TaskProgressTracker>();
        services.AddSingleton(typeof(SharedQuery<,>));
        services.AddScoped<ITaskService, TaskService>();
        services.AddScoped<CodeSwitchLabel.Services.WorkTasks.CoordinationService>();
        services.AddScoped<IWaveService, WaveService>();

        services.AddScoped<IConsentService, ConsentService>();
        services.AddScoped<ISystemConfigService, SystemConfigService>();
        services.AddScoped<IDomainService, DomainService>();
        services.AddScoped<IReasonService, ReasonService>();
        services.AddScoped<IStatisticsService, StatisticsService>();
        services.AddScoped<ISpeakerRoundsService, SpeakerRoundsService>();
        services.AddScoped<IReviewerStatsService, ReviewerStatsService>();
        services.AddScoped<IAdminRecordingService, AdminRecordingService>();
        services.AddScoped<IFreeBatchService, FreeBatchService>();
        services.AddScoped<IDatasetService, DatasetService>();
        services.AddScoped<SourceVideoService>();
        services.AddScoped<ISourceVideoService>(sp => sp.GetRequiredService<SourceVideoService>());
        services.AddScoped<ISourceVideoQualityService, SourceVideoQualityService>();

        return services;
    }

    /// <summary>
    /// 20 kiểu ENUM của lược đồ: enum trong code ứng với kiểu nào dưới PostgreSQL.
    /// Thiếu một dòng ở đây là mọi truy vấn chạm tới cột đó đều lỗi lúc chạy,
    /// nên danh sách phải khớp đúng docs/FA26SE303_CodeSwitchLabel.sql.
    /// </summary>
    private static readonly (Type Clr, string PgName)[] PostgresEnums =
    [
        (typeof(UserStatus), "user_status"),
        (typeof(Occupation), "occupation"),
        (typeof(Gender), "gender"),
        (typeof(SpeakerRegion), "speaker_region"),
        (typeof(ConfigValueType), "config_value_type"),
        (typeof(AuditAction), "audit_action"),
        (typeof(ScriptStatus), "script_status"),
        (typeof(ScriptReviewAction), "script_review_action"),
        (typeof(ScriptWordRelation), "script_word_relation"),
        (typeof(TaskType), "task_type"),
        (typeof(WorkTaskStatus), "task_status"),
        (typeof(WaveStatus), "wave_status"),
        (typeof(AssignmentStatus), "assignment_status"),
        (typeof(TaskScriptStatus), "task_script_status"),
        (typeof(SentenceVariant), "sentence_variant"),
        (typeof(RecordingStatus), "recording_status"),
        (typeof(TaskRecordingStatus), "task_recording_status"),
        (typeof(TaskVideoStatus), "task_video_status"),
        (typeof(ReviewDecision), "review_decision"),
        (typeof(RejectionCategory), "rejection_category"),
        (typeof(DatasetStatus), "dataset_status"),
        (typeof(DatasetFileFormat), "dataset_file_format"),
        // TEAM_010
        (typeof(QueueStage), "queue_stage"),
        (typeof(QueueState), "queue_state"),
        // TEAM_015
        (typeof(ProposalKind), "proposal_kind"),
        (typeof(ProposalStatus), "proposal_status"),
        // Corpus hội thoại
        (typeof(SourceVideoStatus), "source_video_status")
    ];

    private static NpgsqlDataSource BuildDataSource(string connectionString)
    {
        // Leave headroom for migrations, monitoring and other processes on a 100-slot server.
        // Explicit per-replica pool settings take precedence.
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        if (!settings.ShouldSerialize("Maximum Pool Size"))
            settings.MaxPoolSize = Math.Max(32, settings.MinPoolSize);
        // Reuse query plans on busy connections. Allow poolers to explicitly disable this.
        if (!settings.ShouldSerialize("Max Auto Prepare"))
            settings.MaxAutoPrepare = 64;
        var builder = new NpgsqlDataSourceBuilder(settings.ConnectionString);

        foreach (var (clr, pgName) in PostgresEnums) builder.MapEnum(clr, pgName);

        return builder.Build();
    }
}
