using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Repositories.Enums;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeSwitchLabel.Api.BackgroundJobs;
using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Options;
using CodeSwitchLabel.Services.Seeding;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------- cấu hình

var connectionString = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException(
        "Thiếu ConnectionStrings:Postgres. Xem appsettings.Development.json.");

// Mọi mục cấu hình đều kiểm tra ngay lúc khởi động thay vì đợi request đầu tiên mới phát hiện
// thiếu khóa ký hay địa chỉ kho lưu trữ thì phải dừng `dotnet run`,
// không phải đợi có người đăng nhập hay nộp bản ghi.
builder.Services
    .AddOptions<JwtOptions>()
    .Bind(builder.Configuration.GetSection(JwtOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.Configure<GoogleAuthOptions>(
    builder.Configuration.GetSection(GoogleAuthOptions.SectionName));

builder.Services
    .AddOptions<ObjectStorageOptions>()
    .Bind(builder.Configuration.GetSection(ObjectStorageOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddOptions<AudioOptions>()
    .Bind(builder.Configuration.GetSection(AudioOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Endpoint LLM có thể để trống: API vẫn chạy, import .txt chuyển sang gán nhãn bằng luật.
foreach (var sectionName in new[] { LlmOptions.SectionName, LlmOptions.CrossCheckSectionName })
{
    var section = builder.Configuration.GetSection(sectionName);
    var optionsName = sectionName == LlmOptions.SectionName ? Options.DefaultName : sectionName;
    builder.Services.AddOptions<LlmOptions>(optionsName)
        .Bind(section)
        .Configure(options =>
        {
            var json = section["FallbacksJson"];
            if (string.IsNullOrWhiteSpace(json)) return;
            try
            {
                options.Fallbacks = JsonSerializer.Deserialize<List<LlmFallbackOptions>>(json, JsonSerializerOptions.Web)
                    ?? throw new JsonException();
            }
            catch (JsonException)
            {
                throw new InvalidOperationException($"{sectionName}:FallbacksJson must be a JSON array.");
            }
        })
        .Validate(options => options.HasValidFallbacks(), $"Invalid {sectionName} fallback configuration.")
        .ValidateOnStart();
}

// Endpoint ASR cũng vậy: để trống thì API vẫn chạy, chỉ máy duyệt báo `asr_not_configured`.
builder.Services.Configure<AsrOptions>(
    builder.Configuration.GetSection(AsrOptions.SectionName));

// Corpus hội thoại: yt-dlp + ffmpeg + ASR cục bộ. Thiếu yt-dlp thì API vẫn chạy,
// chỉ job tải video ghi lỗi vào hàng của nó.
builder.Services.AddOptions<SourceCorpusOptions>()
    .Bind(builder.Configuration.GetSection(SourceCorpusOptions.SectionName))
    .Validate(o => o.GlobalSlots is >= 1 and <= 32 && o.HeartbeatSeconds > 0
        && o.LeaseSeconds >= 3L * o.HeartbeatSeconds && o.RetryDelaySeconds is > 0 and <= 3600
        && o.MaxAttempts > 0, "Invalid source video worker settings.")
    .ValidateOnStart();

// ---------------------------------------------------------------- dịch vụ

builder.Services.AddCodeSwitchLabel(connectionString);

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

// Khóa ký lấy từ IOptions<JwtOptions>, KHÔNG chụp cấu hình ngay tại đây. Chụp sớm thì cấu hình ghi đè
// sau đó (biến môi trường lúc deploy hoặc WebApplicationFactory trong test) chỉ áp dụng cho bên cấp token
// mà không áp dụng cho bên kiểm token, khiến lỗi 401 "signature key was not found" rất khó lần.
builder.Services
    .AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtOptions>>((options, jwtOptions) =>
    {
        var jwt = jwtOptions.Value;

        // Giữ nguyên tên claim như trong token. Mặc định ASP.NET đổi "sub" thành
        // một URI dài của schema SOAP cũ, khiến code đọc claim "sub" lặng lẽ trả null.
        options.MapInboundClaims = false;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),

            // Mặc định .NET cho lệch 5 phút. Đặt về 0 để token hết hạn đúng lúc hết hạn.
            ClockSkew = TimeSpan.Zero
        };

        // Đối chiếu token với database ở mỗi request: khóa tài khoản hay đổi vai có hiệu lực NGAY,
        // không phải đợi token hết hạn.
        options.Events = new JwtBearerEvents { OnTokenValidated = AccountStateValidator.ValidateAsync };
    });

builder.Services.AddAuthorization();

// C3: sai vai trả 403 JSON có mã thay vì body rỗng.
builder.Services.AddSingleton<
    Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler,
    JsonAuthorizationHandler>();

builder.Services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        // Trả enum dưới dạng chuỗi: "Validated" dễ hiểu hơn 1 với người đọc API,
        // và frontend không phải giữ một bảng tra số sang tên.
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

// Tự gọi máy duyệt cho các bản ghi đang ở thế hai người duyệt lệch nhau. Đăng ký luôn,
// nhưng nó chỉ thật sự làm gì khi ai_review.auto_enabled = true trong cấu hình hệ thống —
// nên deploy bản này KHÔNG tự đổi hành vi của máy chủ.
builder.Services.AddHostedService<AiReviewWorker>();

// Tải audio YouTube + phiên âm cho corpus hội thoại. Chạy tuần tự từng video.
builder.Services.AddHostedService<SourceVideoWorker>();
builder.Services.AddHostedService<LabelRetryWorker>();
builder.Services.AddHostedService<CoordinationWorker>();
builder.Services.AddHostedService<ScriptImportWorker>();
builder.Services.AddHostedService<ExportWorker>();

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "CodeSwitchLabel API",
        Version = "v1",
        Description = """
            Hệ thống thu thập và kiểm soát chất lượng dữ liệu tiếng nói Việt–Anh (code-switching).

            **Bắt đầu** — Mở Authentication → POST /api/auth/login → Try it out. Thay email và password, nhấn Execute.
            Sao chép riêng `accessToken` vào **Authorize** (không thêm `Bearer`). Gọi GET /api/auth/me để kiểm tra tài khoản.

            **Dữ liệu mẫu** — Thay ID, thời hạn và danh mục bằng dữ liệu của môi trường đang dùng. Mở Schema để xem kiểu, enum và ràng buộc.
            Với danh sách phân trang, kiểm tra `hasNext` trước khi tăng `page`. Thao tác ghi thay đổi dữ liệu thật.

            **Khi gặp lỗi** — Với ProblemDetails, đọc `title`, `code` hoặc `errors` nếu có. Gửi `traceId` khi báo lỗi, không gửi JWT hoặc mật khẩu.

            Dùng ô lọc để tìm nhóm theo nghiệp vụ, ví dụ **Tasks** (giao việc), **Task Coordination** (lịch và giao bù) hoặc **Reviewer Reports** (lịch sử duyệt).
            """
    });

    // Swagger UI dùng định nghĩa này để gửi JWT. Middleware xác thực vẫn chạy độc lập.
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Dán thẳng access token vào ô dưới, KHÔNG cần gõ chữ Bearer ở đầu."
    });

    // Từ Swashbuckle 10 (thư viện OpenAPI 2.x), yêu cầu bảo mật trỏ tới định nghĩa ở trên
    // bằng một đối tượng tham chiếu gắn với tài liệu, nên phải truyền vào dưới dạng hàm.
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });

    // Nhóm endpoint xếp theo thứ tự khai báo ở ApiTags, không theo thứ tự chữ cái.
    options.DocumentFilter<ApiTagsDocumentFilter>();
    options.DocumentFilter<ApiFieldGuide>();
    options.OrderActionsBy(description => ApiTags.Order(description.RelativePath));

    // Kéo chú thích /// trong controller lên trang Swagger.
    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath)) options.IncludeXmlComments(xmlPath);
    var dtoXml = Path.Combine(AppContext.BaseDirectory, "CodeSwitchLabel.Services.xml");
    if (File.Exists(dtoXml)) options.IncludeXmlComments(dtoXml);
    options.OperationFilter<ApiAuthorizationOperationFilter>();
    options.OperationFilter<ApiUsageOperationFilter>();
});

// Trình duyệt kiểm tra CORS khi SPA và API khác origin, kể cả khi chỉ khác cổng.
// Danh sách origin đọc từ cấu hình — không mở toàn bộ bằng AllowAnyOrigin.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod());
});

// Caddy terminates TLS. Use its public scheme for absolute Location headers
// and its client IP for rate limiting, keeping the existing proxy trust boundary.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("172.16.0.0"), 12));
});

// Giới hạn tốc độ đăng nhập / đăng ký: 10 lần mỗi phút trên mỗi IP, ngăn brute-force
// và dò email trên endpoint công khai.
builder.Services.AddRateLimiter(options =>
{
    options.AddConcurrencyLimiter("dataset-export", limiter =>
    {
        limiter.PermitLimit = 1;
        limiter.QueueLimit = 0;
    });
    // Queue submission only persists metadata. Keep the global file-transfer limit on downloads.
    options.AddPolicy("job-submit", context =>
        RateLimitPartition.GetFixedWindowLimiter(context.User.GetUserId(), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1)
        }));
    options.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Environment.IsDevelopment() ? 100000 : 10,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
});

// ---------------------------------------------------------------- pipeline

var app = builder.Build();

// Explicit maintenance command. Exit before schema setup, seeding or background workers.
if (args.Any(arg => arg.StartsWith("--review-quotas", StringComparison.Ordinal)))
{
    var mode = builder.Configuration["review-quotas"];
    if (mode is not ("preview" or "apply"))
        throw new ArgumentException("Use --review-quotas=preview or --review-quotas=apply");
    await using var scan = app.Services.CreateAsyncScope();
    var ids = await scan.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>().WorkTasks
        .Where(t => t.TaskType == TaskType.Review && t.RecordingTaskId != null &&
            t.Status == WorkTaskStatus.InProgress)
        .OrderBy(t => t.TaskId).Select(t => t.TaskId).ToListAsync();
    foreach (var id in ids)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ITaskService>();
        var changes = await service.RecalculateRecordingQuotasAsync(id, mode == "apply");
        foreach (var change in changes) Console.WriteLine(JsonSerializer.Serialize(change));
    }
    return;
}

app.UseForwardedHeaders();

// Lược đồ database rỗng nhận docs/FA26SE303_CodeSwitchLabel.sql; database đang chạy nhận
// migrations/V*.sql qua deploy/deploy.sh. API chỉ kiểm tra lược đồ, không tự sửa.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
    await DatabaseSeeder.EnsureSchemaAsync(db);
    await new CodeSwitchLabel.Repositories.Repositories.ScriptRepository(db)
        .BackfillLookupAsync(app.Lifetime.ApplicationStopping);
}

app.UseExceptionHandler();

// Ba thứ dưới đây trước kia chỉ bật ở môi trường dev. Nay mỗi thứ có công tắc riêng, vì máy chủ
// thử nghiệm cho đội frontend cần Swagger và dữ liệu mẫu, nhưng KHÔNG được chạy ở chế độ Development:
// chế độ đó trả nguyên nội dung lỗi ra ngoài.
if (builder.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment()))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "CodeSwitchLabel API v1");
        options.DocumentTitle = "CodeSwitchLabel API";

        options.EnableFilter();
        options.DocExpansion(Swashbuckle.AspNetCore.SwaggerUI.DocExpansion.None);

        // Mở localhost là vào thẳng Swagger, khỏi phải gõ thêm /swagger.
        options.RoutePrefix = string.Empty;

        options.DefaultModelsExpandDepth(0);
        options.EnableDeepLinking();
    });
}

// Có khóa Seed:DefaultPassword thì tạo tài khoản và câu mẫu, bất kể môi trường nào.
// Bản chạy thật bỏ trống khóa này là không seed gì cả.
var seedPassword = builder.Configuration["Seed:DefaultPassword"];

if (!string.IsNullOrWhiteSpace(seedPassword))
{
    try
    {
        await DatabaseSeeder.SeedAsync(app.Services, seedPassword);
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Demo seed thất bại, API vẫn chạy.");
    }
}

CodeSwitchLabel.Services.Implementations.RecordingService.CleanupStaleTempFiles(app.Logger);

try
{
    // Luôn thử tạo bucket: máy chủ mới dựng thì chưa có, thiếu nó là mọi endpoint bản ghi âm hỏng.
    await app.Services.GetRequiredService<IObjectStorage>().EnsureBucketAsync();
}
catch (Exception ex)
{
    // Kho lưu trữ chưa bật thì API vẫn chạy, chỉ riêng phần bản ghi âm không dùng được.
    // Nhờ vậy ai đang làm module khác không bị buộc phải bật đủ mọi dịch vụ.
    // Phân biệt với THIẾU CẤU HÌNH ở trên: thiếu cấu hình là lỗi cài đặt, phải dừng ngay.
    app.Logger.LogWarning(ex, "Không kết nối được kho lưu trữ file — các endpoint bản ghi âm sẽ lỗi.");
}

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// Sau xác thực: từ đây mọi thay đổi dữ liệu đều được nhật ký ghi kèm người thực hiện.
app.UseMiddleware<AuditUserMiddleware>();

app.MapControllers();

app.MapGet("/health", async (CodeSwitchLabelDbContext db, CancellationToken ct) =>
{
    IResult result = Results.Ok(new { status = "ok", utc = DateTimeOffset.UtcNow });
    if (!await db.Database.CanConnectAsync(ct))
    {
        result = Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    return result;
})
   .WithTags(ApiTags.Health)
   .WithSummary("Kiểm tra kết nối cơ sở dữ liệu của API")
   .WithDescription("Dùng để kiểm tra kết nối PostgreSQL. Phản hồi 200 có status và utc theo giờ máy chủ. Khi nhận 503, không đọc JSON vì phản hồi không có body. Muốn kiểm tra thêm kho âm thanh, gọi GET /ready.");

app.MapGet("/ready", async (CodeSwitchLabelDbContext db, IObjectStorage storage, CancellationToken ct) =>
{
    if (!await db.Database.CanConnectAsync(ct))
        return Results.Json(new { status = "unavailable", dependency = "database" }, statusCode: 503);

    try
    {
        await storage.CheckBucketAccessAsync(ct);
    }
    catch (Exception ex) when (!ct.IsCancellationRequested)
    {
        app.Logger.LogWarning(ex, "Object storage readiness check failed.");
        return Results.Json(new { status = "unavailable", dependency = "storage" }, statusCode: 503);
    }

    return Results.Ok(new { status = "ok" });
})
   .WithTags(ApiTags.Health)
   .WithSummary("Kiểm tra PostgreSQL và quyền truy cập kho âm thanh")
   .WithDescription("Kiểm tra PostgreSQL trước rồi mới truy cập kho âm thanh. Với 503, đọc dependency. Giá trị database nghĩa là chưa kiểm tra kho, còn storage nghĩa là đã kết nối được cơ sở dữ liệu nhưng bước kiểm tra kho thất bại.");

app.Run();
