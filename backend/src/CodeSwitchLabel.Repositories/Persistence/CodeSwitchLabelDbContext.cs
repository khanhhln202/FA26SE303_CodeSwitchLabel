using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Repositories.Persistence;

/// <summary>
/// Ánh xạ vào lược đồ có sẵn ở docs/FA26SE303_CodeSwitchLabel.sql.
///
/// DỰ ÁN KHÔNG DÙNG MIGRATION. File .sql của nhóm là nguồn sự thật duy nhất; PostgreSQL chạy nó
/// một lần lúc tạo database. Lớp này chỉ mô tả lại lược đồ đó cho EF, không tạo ra nó.
/// Sửa lược đồ thì sửa file .sql trước, rồi sửa lớp này cho khớp.
/// </summary>
public class CodeSwitchLabelDbContext(DbContextOptions<CodeSwitchLabelDbContext> options)
    : DbContext(options)
{
    public async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginTransactionIfNeededAsync(CancellationToken ct) =>
        Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(ct) : null;

    /// <summary>
    /// Người đang thao tác, dùng cho trigger fn_audit. Middleware đặt giá trị này mỗi request.
    /// Null nghĩa là hệ thống tự chạy, ví dụ lúc seed.
    /// </summary>
    public long? AuditUserId { get; set; }

    // EF resets tracked entities when a pooled context returns, but not application fields.
    public override void Dispose()
    {
        AuditUserId = null;
        base.Dispose();
    }

    public override ValueTask DisposeAsync()
    {
        AuditUserId = null;
        return base.DisposeAsync();
    }

    public DbSet<Role> Roles => Set<Role>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<SpeakerProfile> SpeakerProfiles => Set<SpeakerProfile>();
    public DbSet<Domain> Domains => Set<Domain>();
    public DbSet<UserDomain> UserDomains => Set<UserDomain>();
    public DbSet<UserConsent> UserConsents => Set<UserConsent>();
    public DbSet<UserConsentSignature> UserConsentSignatures => Set<UserConsentSignature>();
    public DbSet<ConsentDocument> ConsentDocuments => Set<ConsentDocument>();
    public DbSet<SystemConfig> SystemConfigs => Set<SystemConfig>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<ScriptImportJob> ScriptImportJobs => Set<ScriptImportJob>();
    public DbSet<FreeBatch> FreeBatches => Set<FreeBatch>();
    public DbSet<FreeBatchSource> FreeBatchSources => Set<FreeBatchSource>();
    public DbSet<FreeBatchScript> FreeBatchScripts => Set<FreeBatchScript>();
    public DbSet<Script> Scripts => Set<Script>();
    public DbSet<ScriptWord> ScriptWords => Set<ScriptWord>();
    public DbSet<ScriptErrorReason> ScriptErrorReasons => Set<ScriptErrorReason>();
    public DbSet<ScriptReview> ScriptReviews => Set<ScriptReview>();

    /// <summary>đề xuất của Speaker (báo lỗi / đề xuất sửa) — hàng chờ của Reviewer.</summary>
    public DbSet<ScriptProposal> ScriptProposals => Set<ScriptProposal>();

    // hàng đợi chung cho duyệt văn bản và ghi âm. Chỉ đọc — hàng do
    // trigger fn_script_queue_sync sinh và hàm fn_queue_claim_next xử lý giữ chỗ.
    public DbSet<ScriptQueue> ScriptQueue => Set<ScriptQueue>();

    public DbSet<Wave> Waves => Set<Wave>();
    public DbSet<WaveRegistration> WaveRegistrations => Set<WaveRegistration>();
    public DbSet<TaskRework> Rework => Set<TaskRework>();
    public DbSet<CoordinationEvent> CoordinationEvents => Set<CoordinationEvent>();
    public DbSet<WorkTask> WorkTasks => Set<WorkTask>();
    public DbSet<TaskAssignment> TaskAssignments => Set<TaskAssignment>();
    public DbSet<TaskScript> TaskScripts => Set<TaskScript>();
    public DbSet<TaskRecording> TaskRecordings => Set<TaskRecording>();
    public DbSet<TaskVideo> TaskVideos => Set<TaskVideo>();

    public DbSet<Recording> Recordings => Set<Recording>();
    public DbSet<RejectionReason> RejectionReasons => Set<RejectionReason>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<ReviewRejectionReason> ReviewRejectionReasons => Set<ReviewRejectionReason>();
    public DbSet<AiReview> AiReviews => Set<AiReview>();

    public DbSet<Dataset> Datasets => Set<Dataset>();
    public DbSet<DatasetRecording> DatasetRecordings => Set<DatasetRecording>();

    public DbSet<SourceVideo> SourceVideos => Set<SourceVideo>();
    public DbSet<SourceSegment> SourceSegments => Set<SourceSegment>();
    public DbSet<LearnedWord> LearnedWords => Set<LearnedWord>();

    public DbSet<DashboardSummary> DashboardSummary => Set<DashboardSummary>();
    public DbSet<SpeakerPerformance> SpeakerPerformance => Set<SpeakerPerformance>();
    public DbSet<ReviewerPerformance> ReviewerPerformance => Set<ReviewerPerformance>();
    public DbSet<RejectionReasonStat> RejectionReasonStats => Set<RejectionReasonStat>();
    public DbSet<WaveProgress> WaveProgress => Set<WaveProgress>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        DeclarePostgresEnums(modelBuilder);
        MapUsers(modelBuilder);
        MapScripts(modelBuilder);
        MapTasks(modelBuilder);
        MapRecordings(modelBuilder);
        MapSourceCorpus(modelBuilder);
        MapSystem(modelBuilder);
        MapViews(modelBuilder);

        modelBuilder.ApplySnakeCaseNames();
    }

    /// <summary>
    /// Ghi đè để trigger fn_audit biết ai đang thao tác: nó đọc biến phiên app.user_id.
    /// set_config với tham số thứ ba là true nghĩa là chỉ có hiệu lực trong transaction hiện tại,
    /// nên giá trị không rò sang request khác khi connection quay lại pool.
    /// </summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (AuditUserId is null) return await base.SaveChangesAsync(cancellationToken);

        if (Database.CurrentTransaction is not null)
        {
            await ApplyAuditUserAsync(cancellationToken);
            return await base.SaveChangesAsync(cancellationToken);
        }

        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);

        await ApplyAuditUserAsync(cancellationToken);
        var written = await base.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return written;
    }

    private Task ApplyAuditUserAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlInterpolatedAsync(
            $"SELECT set_config('app.user_id', {AuditUserId.ToString()}, true)", cancellationToken);

    private static void DeclarePostgresEnums(ModelBuilder modelBuilder)
    {
        // Tên kiểu trong database suy ra từ tên enum theo snake_case, trừ hai chỗ đặt tên khác.
        modelBuilder.HasPostgresEnum<UserStatus>();
        modelBuilder.HasPostgresEnum<Occupation>();
        modelBuilder.HasPostgresEnum<Gender>();
        modelBuilder.HasPostgresEnum<SpeakerRegion>();
        modelBuilder.HasPostgresEnum<ConfigValueType>();
        modelBuilder.HasPostgresEnum<AuditAction>();
        modelBuilder.HasPostgresEnum<ScriptStatus>();
        modelBuilder.HasPostgresEnum<ScriptReviewAction>();
        modelBuilder.HasPostgresEnum<ScriptWordRelation>();
        modelBuilder.HasPostgresEnum<TaskType>();
        modelBuilder.HasPostgresEnum<WorkTaskStatus>(name: "task_status");
        modelBuilder.HasPostgresEnum<WaveStatus>();
        modelBuilder.HasPostgresEnum<AssignmentStatus>();
        modelBuilder.HasPostgresEnum<TaskScriptStatus>();
        modelBuilder.HasPostgresEnum<SentenceVariant>();
        modelBuilder.HasPostgresEnum<RecordingStatus>();
        modelBuilder.HasPostgresEnum<TaskRecordingStatus>();
        modelBuilder.HasPostgresEnum<TaskVideoStatus>();
        modelBuilder.HasPostgresEnum<ReviewDecision>();
        modelBuilder.HasPostgresEnum<RejectionCategory>();
        modelBuilder.HasPostgresEnum<DatasetStatus>();
        modelBuilder.HasPostgresEnum<DatasetFileFormat>();
        // TEAM_010
        modelBuilder.HasPostgresEnum<QueueStage>();
        modelBuilder.HasPostgresEnum<QueueState>();
        // TEAM_015
        modelBuilder.HasPostgresEnum<ProposalKind>();
        modelBuilder.HasPostgresEnum<ProposalStatus>();
        modelBuilder.HasPostgresEnum<SourceVideoStatus>();
    }

    private static void MapUsers(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Domain>(e =>
        {
            e.ToTable("domain");
            e.HasKey(x => x.Code);
            e.Property(x => x.IdDigit).HasMaxLength(1);
        });

        modelBuilder.Entity<Role>(e =>
        {
            e.ToTable("role");
            e.HasKey(x => x.RoleId);

            // Bảng role lưu vai dưới dạng chuỗi chứ không phải kiểu ENUM.
            e.Property(x => x.RoleName)
                .HasMaxLength(32)
                .HasConversion(v => SnakeCaseNaming.ToSnakeCase(v.ToString()), v => ParseRole(v));

            e.HasIndex(x => x.RoleName).IsUnique();
        });

        modelBuilder.Entity<AppUser>(e =>
        {
            e.ToTable("app_user");
            e.HasKey(x => x.UserId);
            e.Property(x => x.FullName).HasMaxLength(255);
            e.Property(x => x.Email).HasMaxLength(255);
            e.Property(x => x.Phone).HasMaxLength(32);
            e.Property(x => x.PasswordHash).HasMaxLength(60);
            e.HasIndex(x => x.Email).IsUnique();

            e.HasOne(x => x.Role).WithMany(r => r.Users).HasForeignKey(x => x.RoleId);
        });

        modelBuilder.Entity<SpeakerProfile>(e =>
        {
            e.ToTable("speaker_profile");
            e.HasKey(x => x.UserId);
            e.Property(x => x.BirthPlace).HasMaxLength(100);
            e.Property(x => x.Province).HasMaxLength(100);
            e.Property(x => x.Major).HasMaxLength(100);
            e.Property(x => x.EnglishLevel).HasPrecision(2, 1);

            e.HasOne(x => x.User).WithOne(u => u.SpeakerProfile)
                .HasForeignKey<SpeakerProfile>(x => x.UserId);
        });

        modelBuilder.Entity<UserDomain>(e =>
        {
            e.ToTable("user_domain");
            e.HasKey(x => new { x.UserId, x.Domain });

            e.HasOne(x => x.User).WithMany(u => u.Domains).HasForeignKey(x => x.UserId);
        });

        modelBuilder.Entity<UserConsent>(e =>
        {
            e.ToTable("user_consent");
            e.HasKey(x => x.UserId);
            e.Property(x => x.Version).HasMaxLength(32);
            e.Property(x => x.DocumentName).HasMaxLength(255);
            e.Property(x => x.SignatureKey).HasMaxLength(1024);
            e.Property(x => x.ProfileSnapshot).HasColumnType("jsonb");
            e.HasOne(x => x.User).WithOne(u => u.Consent)
                .HasForeignKey<UserConsent>(x => x.UserId);

            // Không Cascade: bản cam kết đã có người ký thì không được xoá, vì xoá nó là
            // xoá bằng chứng người ta đã đồng ý điều gì. Khoá ngoại nằm ở cả database (V39).
            e.HasOne(x => x.Document).WithMany(d => d.Acceptances)
                .HasForeignKey(x => x.Version)
                .HasPrincipalKey(d => d.Version)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Signatures).WithOne()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserConsentSignature>(e =>
        {
            e.ToTable("user_consent_signature");
            e.HasKey(x => x.SignatureId);
            e.Property(x => x.Version).HasMaxLength(32);
            e.Property(x => x.SignatureKey).HasMaxLength(1024);
            e.Property(x => x.ProfileSnapshot).HasColumnType("jsonb");
            e.HasOne(x => x.Document).WithMany(d => d.Signatures)
                .HasForeignKey(x => x.Version)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ConsentDocument>(e =>
        {
            e.ToTable("consent_document");
            e.HasKey(x => x.Version);
            e.Property(x => x.Version).HasMaxLength(32);
            e.Property(x => x.Title).HasMaxLength(255);
        });
    }

    private static void MapScripts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportBatch>(e =>
        {
            e.ToTable("import_batch");
            e.HasKey(x => x.BatchId);
            e.HasOne(x => x.Importer).WithMany().HasForeignKey(x => x.ImportedBy);
            e.HasOne(x => x.MergedIntoBatch).WithMany().HasForeignKey(x => x.MergedIntoBatchId)
                .IsRequired(false).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ScriptImportJob>(e =>
        {
            e.ToTable("script_import_job");
            e.Property(x => x.AvailableAt).HasDefaultValueSql("now()");
            e.Property(x => x.ClaimId).IsConcurrencyToken();
            e.HasKey(x => x.JobId);
            e.Property(x => x.FileName).HasMaxLength(255);
            e.Property(x => x.FileKey).HasMaxLength(1024);
            e.Property(x => x.BatchName).HasMaxLength(200);
            e.Property(x => x.Domain).HasMaxLength(64);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.ResultJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.SubmittedBy, x.CreatedAt });
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            e.HasOne(x => x.Submitter).WithMany().HasForeignKey(x => x.SubmittedBy);
        });

        modelBuilder.Entity<FreeBatch>(e =>
        {
            e.ToTable("free_batch");
            e.HasKey(x => x.FreeBatchId);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Domain).HasMaxLength(64);
            e.HasOne(x => x.Creator).WithMany().HasForeignKey(x => x.CreatedBy);
        });

        modelBuilder.Entity<FreeBatchSource>(e =>
        {
            e.ToTable("free_batch_source");
            e.HasKey(x => x.FreeBatchSourceId);
            e.HasOne(x => x.Batch).WithMany(b => b.Sources).HasForeignKey(x => x.FreeBatchId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.SourceFreeBatch).WithMany().HasForeignKey(x => x.SourceFreeBatchId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.SourceWave).WithMany().HasForeignKey(x => x.SourceWaveId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.FreeBatchId, x.SourceFreeBatchId })
                .IsUnique().HasDatabaseName("uq_free_batch_source_batch")
                .HasFilter("source_free_batch_id IS NOT NULL");
            e.HasIndex(x => new { x.FreeBatchId, x.SourceWaveId })
                .IsUnique().HasDatabaseName("uq_free_batch_source_wave")
                .HasFilter("source_wave_id IS NOT NULL");
        });

        modelBuilder.Entity<FreeBatchScript>(e =>
        {
            e.ToTable("free_batch_script");
            e.HasKey(x => new { x.FreeBatchId, x.ScriptId });
            e.Property(x => x.ScriptId).HasMaxLength(16);
            e.HasOne(x => x.Batch).WithMany(b => b.Scripts).HasForeignKey(x => x.FreeBatchId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Script).WithMany(s => s.FreeBatchMemberships).HasForeignKey(x => x.ScriptId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ScriptId).IsUnique()
                .HasDatabaseName("uq_free_batch_script_script");
        });

        modelBuilder.Entity<Script>(e =>
        {
            e.ToTable("script");
            e.HasKey(x => x.ScriptId);
            e.Property(x => x.ScriptId).HasMaxLength(16).ValueGeneratedNever();

            e.HasOne(x => x.Creator).WithMany().HasForeignKey(x => x.CreatedBy);
            e.HasOne(x => x.ImportBatch).WithMany(i => i.Scripts).HasForeignKey(x => x.ImportBatchId);
            e.HasOne(x => x.Wave).WithMany().HasForeignKey(x => x.WaveId);
            e.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.ContributionTaskId);
        });

        modelBuilder.Entity<ScriptWord>(e =>
        {
            e.ToTable("script_word");
            e.HasKey(x => new { x.ScriptId, x.WordPosition });
            e.Property(x => x.ScriptId).HasMaxLength(16);
            e.Property(x => x.EnWord).HasMaxLength(100);
            e.Property(x => x.ViWord).HasMaxLength(100);

            e.HasOne(x => x.Script).WithMany(s => s.Words).HasForeignKey(x => x.ScriptId);
        });

        modelBuilder.Entity<ScriptErrorReason>(e =>
        {
            e.ToTable("script_error_reason");
            e.HasKey(x => x.ReasonId);
            e.Property(x => x.ReasonCode).HasMaxLength(50);
            e.HasIndex(x => x.ReasonCode).IsUnique();
        });

        modelBuilder.Entity<ScriptReview>(e =>
        {
            e.ToTable("script_review");
            e.HasKey(x => x.ScriptReviewId);
            e.Property(x => x.ScriptId).HasMaxLength(16);

            e.HasOne(x => x.Script).WithMany(s => s.Reviews).HasForeignKey(x => x.ScriptId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasOne(x => x.ErrorReason).WithMany().HasForeignKey(x => x.ErrorReasonId);
        });

        // hàng đợi chung. Phải chỉ tường minh — quy ước của EF ghép
        // `ClaimedBy` + `ClaimedByUser` thành khoá ngoại chỉ khi tên cột là
        // `<Navigation>Id` hoặc `<Navigation>Key`. Tên `ClaimedBy` không khớp, nên EF
        // tự sinh cột `claimed_by_user_user_id` — cột không tồn tại trong lược đồ.
        modelBuilder.Entity<ScriptQueue>(e =>
        {
            e.ToTable("script_queue");
            e.HasKey(x => x.QueueId);

            e.HasOne(x => x.Script).WithMany(s => s.QueueRows).HasForeignKey(x => x.ScriptId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.ClaimedByUser).WithMany().HasForeignKey(x => x.ClaimedBy)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId)
                .OnDelete(DeleteBehavior.Cascade);

            // Chỉ hàng ĐANG MỞ mới tính là "trong hàng đợi" — index một phần như lược đồ.
            e.HasIndex(x => new { x.ScriptId, x.Stage })
                .HasDatabaseName("uq_script_queue_open")
                .IsUnique()
                .HasFilter("state IN ('queued','claimed')");
        });

        // đề xuất câu. Khoá ngoại tới app_user phải chỉ tường minh vì tên
        // `DecidedByUser` + cột `decided_by` không khớp quy ước EF (<Navigation>Id).
        modelBuilder.Entity<ScriptReportOccurrence>(e =>
        {
            e.ToTable("script_report_occurrence");
            e.HasKey(x => new { x.ProposalId, x.TaskScriptId });
            e.HasOne<ScriptProposal>().WithMany(x => x.Reports).HasForeignKey(x => x.ProposalId);
            e.HasOne(x => x.ErrorReason).WithMany().HasForeignKey(x => x.ErrorReasonId);
        });

        modelBuilder.Entity<ScriptProposal>(e =>
        {
            e.ToTable("script_proposal");
            e.HasKey(x => x.ProposalId);
            e.Property(x => x.ScriptId).HasMaxLength(16);

            // Lời giải Anh–Việt của bản sửa giữ nguyên dạng JSONB như lược đồ.
            e.Property(x => x.ProposedAlignment).HasColumnType("jsonb");
            e.Property(x => x.DraftAlignment).HasColumnType("jsonb");

            e.HasOne(x => x.Script).WithMany(s => s.Proposals).HasForeignKey(x => x.ScriptId);
            e.HasOne(x => x.Proposer).WithMany().HasForeignKey(x => x.ProposerId);
            e.HasOne(x => x.DecidedByUser).WithMany().HasForeignKey(x => x.DecidedBy);
            e.HasOne(x => x.ErrorReason).WithMany().HasForeignKey(x => x.ErrorReasonId);
            e.HasOne(x => x.ReportTaskScript).WithMany().HasForeignKey(x => x.ReportTaskScriptId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.ReviewTask).WithMany().HasForeignKey(x => x.ReviewTaskId)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.ReviewTaskId)
                .HasDatabaseName("idx_script_proposal_review_task")
                .HasFilter("review_task_id IS NOT NULL");

            // Mỗi câu tối đa MỘT đề xuất chờ — index một phần như lược đồ.
            e.HasIndex(x => x.ScriptId)
                .HasDatabaseName("uq_script_proposal_pending")
                .IsUnique()
                .HasFilter("status = 'pending'");
            e.HasIndex(x => x.ReportTaskScriptId)
                .HasDatabaseName("uq_script_proposal_report_task_script")
                .IsUnique()
                .HasFilter("report_task_script_id IS NOT NULL");
        });
    }

    private static void MapTasks(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Wave>(e =>
        {
            e.ToTable("wave");
            e.HasKey(x => x.WaveId);
            e.Property(x => x.WaveName).HasMaxLength(255);
            e.HasOne(x => x.Creator).WithMany().HasForeignKey(x => x.CreatedBy);
            e.HasOne(x => x.AssignedToUser).WithMany().HasForeignKey(x => x.AssignedTo);
        });

        modelBuilder.Entity<WaveRegistration>(e =>
        {
            e.ToTable("wave_registration");
            e.HasKey(x => new { x.WaveId, x.SpeakerId });

            e.HasOne(x => x.Wave).WithMany().HasForeignKey(x => x.WaveId);
            e.HasOne(x => x.Speaker).WithMany().HasForeignKey(x => x.SpeakerId);
        });

        modelBuilder.Entity<WorkTask>(e =>
        {
            e.ToTable("task");
            e.HasKey(x => x.TaskId);
            e.Property(x => x.StartDate).HasColumnType("date");
            e.HasOne(x => x.Creator).WithMany().HasForeignKey(x => x.CreatedBy);
            e.HasOne(x => x.AssignedManager).WithMany().HasForeignKey(x => x.AssignedManagerId)
                .IsRequired(false).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.ImportBatch).WithMany().HasForeignKey(x => x.ImportBatchId)
                .IsRequired(false).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<WorkTask>().WithMany().HasForeignKey(x => x.RecordingTaskId)
                .IsRequired(false).OnDelete(DeleteBehavior.SetNull);
            // C1/C2: task độc lập (wave_id NULL); xoá wave giữ lại task (SET NULL).
            e.HasOne(x => x.Wave).WithMany(c => c.Tasks).HasForeignKey(x => x.WaveId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<TaskAssignment>(e =>
        {
            e.ToTable("task_assignment");
            e.HasKey(x => x.AssignmentId);

            e.HasOne(x => x.Task).WithMany(t => t.Assignments).HasForeignKey(x => x.TaskId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);

            // một task giao cho NHIỀU người được. Ràng buộc còn lại là cùng
            // một người không được nhận trùng — index một phần trên (task_id, user_id).
            e.HasIndex(x => new { x.TaskId, x.UserId })
                .HasDatabaseName("uq_task_assignment_active_user")
                .IsUnique()
                .HasFilter("assignment_status = 'active'");
        });

        modelBuilder.Entity<TaskScript>(e =>
        {
            e.ToTable("task_script");
            e.HasKey(x => x.TaskScriptId);
            e.Property(x => x.ScriptId).HasMaxLength(16);

            e.HasOne(x => x.Task).WithMany(t => t.TaskScripts).HasForeignKey(x => x.TaskId);
            e.HasOne(x => x.Script).WithMany(s => s.TaskScripts).HasForeignKey(x => x.ScriptId);
            e.HasOne(x => x.AssigneeUser).WithMany().HasForeignKey(x => x.AssigneeUserId);

            // Cùng một cặp câu chỉ một lần cho mỗi Speaker trong task; khác Speaker thì được.
            e.HasIndex(x => new { x.TaskId, x.ScriptId, x.AssigneeUserId })
                .HasDatabaseName("uq_task_script_assignee")
                .IsUnique()
                .HasFilter("assignee_user_id IS NOT NULL");
            e.HasIndex(x => new { x.TaskId, x.ScriptId })
                .HasDatabaseName("uq_task_script_unassigned")
                .IsUnique()
                .HasFilter("assignee_user_id IS NULL");
        });

        modelBuilder.Entity<ReviewPairSlot>(e =>
        {
            e.ToTable("review_pair_slot");
            e.HasKey(x => new { x.TaskId, x.ReviewerId, x.SpeakerId, x.ScriptId });
        });

        modelBuilder.Entity<TaskRecording>(e =>
        {
            e.ToTable("task_recording");
            e.HasKey(x => new { x.TaskId, x.RecordingId });
            e.Property(x => x.RecordingId).HasMaxLength(64);

            e.HasOne(x => x.Task).WithMany(t => t.TaskRecordings).HasForeignKey(x => x.TaskId);
            e.HasOne(x => x.Recording).WithMany(r => r.TaskRecordings).HasForeignKey(x => x.RecordingId);
        });

        modelBuilder.Entity<TaskVideo>(e =>
        {
            e.ToTable("task_video");
            e.HasKey(x => new { x.TaskId, x.SourceVideoId });
            e.HasOne(x => x.Task).WithMany(t => t.TaskVideos).HasForeignKey(x => x.TaskId);
            e.HasOne(x => x.Video).WithMany().HasForeignKey(x => x.SourceVideoId)
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.TranscriptReviewerUserId).HasColumnName("reviewer_user_id");
            e.HasOne(x => x.TranscriptReviewer).WithMany().HasForeignKey(x => x.TranscriptReviewerUserId);
            e.HasOne(x => x.LabelsReviewer).WithMany().HasForeignKey(x => x.LabelsReviewerUserId);
            e.HasIndex(x => x.SourceVideoId)
                .HasDatabaseName("uq_active_task_video")
                .IsUnique()
                .HasFilter("status IN ('queued','in_review')");
        });
    }

    private static void MapRecordings(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Recording>(e =>
        {
            e.ToTable("recording");
            e.HasKey(x => x.RecordingId);
            e.Property(x => x.RecordingId).HasMaxLength(64).ValueGeneratedNever();
            e.Property(x => x.ScriptId).HasMaxLength(16);
            e.Property(x => x.CloudLink).HasMaxLength(1024);
            e.Property(x => x.AudioFormat).HasMaxLength(10);
            e.Property(x => x.DurationSec).HasPrecision(8, 2);
            e.Property(x => x.QcMetrics).HasColumnType("jsonb");
            e.HasIndex(x => x.CloudLink).IsUnique();

            // Blocks concurrent retakes racing HasActiveRecording + CountTakes.
            // Mỗi Speaker có một bản hiệu lực riêng cho từng biến thể; Speaker khác được thu cùng câu.
            e.HasIndex(x => new { x.ScriptId, x.SentenceVariant, x.SpeakerId })
                .HasDatabaseName("uq_recording_active_variant")
                .IsUnique()
                .HasFilter("status IN ('pending_review', 'approved')");

            e.HasOne(x => x.Script).WithMany(s => s.Recordings).HasForeignKey(x => x.ScriptId);
            e.HasOne(x => x.Speaker).WithMany().HasForeignKey(x => x.SpeakerId);
            e.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId);
        });

        modelBuilder.Entity<RejectionReason>(e =>
        {
            e.ToTable("rejection_reason");
            e.HasKey(x => x.ReasonId);
            e.Property(x => x.ReasonCode).HasMaxLength(50);
            e.HasIndex(x => x.ReasonCode).IsUnique();
        });

        modelBuilder.Entity<Review>(e =>
        {
            e.ToTable("review");
            e.HasKey(x => x.ReviewId);
            e.Property(x => x.RecordingId).HasMaxLength(64);
            e.Property(x => x.ChecklistVersion).HasMaxLength(32);
            e.Property(x => x.ChecklistResults).HasColumnType("jsonb");

            e.HasOne(x => x.Recording).WithMany(r => r.Reviews).HasForeignKey(x => x.RecordingId);
            e.HasOne(x => x.Reviewer).WithMany().HasForeignKey(x => x.ReviewerId);
            e.HasOne(x => x.Task).WithMany().HasForeignKey(x => x.TaskId);

            // Hai ràng buộc duy nhất của lược đồ: một vòng chỉ một lượt, một người chỉ duyệt một lần.
            e.HasIndex(x => new { x.RecordingId, x.ReviewRound }).IsUnique();
            e.HasIndex(x => new { x.RecordingId, x.ReviewerId }).IsUnique();
        });

        modelBuilder.Entity<AiReview>(e =>
        {
            e.ToTable("ai_review");
            e.HasKey(x => x.AiReviewId);
            e.Property(x => x.RecordingId).HasMaxLength(64);
            e.Property(x => x.Model).HasMaxLength(120);
            e.Property(x => x.Verdict).HasMaxLength(12);
            e.Property(x => x.Details).HasColumnType("jsonb");

            // (9,4) chứ không (6,4): WER không bị cắt về 1, nên chuỗi ASR rác dài làm
            // tỉ lệ vọt lên rất cao — xem ghi chú trong migration V24.
            e.Property(x => x.Wer).HasPrecision(9, 4);
            e.Property(x => x.WerFolded).HasPrecision(9, 4);

            e.HasOne(x => x.Recording).WithMany().HasForeignKey(x => x.RecordingId);
            e.HasOne(x => x.Review).WithMany().HasForeignKey(x => x.ReviewId);

            e.HasIndex(x => new { x.RecordingId, x.AnalyzedAt });
        });

        modelBuilder.Entity<ReviewRejectionReason>(e =>
        {
            e.ToTable("review_rejection_reason");
            e.HasKey(x => new { x.ReviewId, x.ReasonId });

            e.HasOne(x => x.Review).WithMany(r => r.RejectionReasons).HasForeignKey(x => x.ReviewId);
            e.HasOne(x => x.Reason).WithMany().HasForeignKey(x => x.ReasonId);
        });
    }

    private static void MapSourceCorpus(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SourceVideo>(e =>
        {
            e.ToTable("source_video");
            e.Property(x => x.ProcessingToken).IsConcurrencyToken();
            e.HasKey(x => x.SourceVideoId);
            e.Property(x => x.YoutubeUrl).HasMaxLength(1024);
            e.Property(x => x.YoutubeVideoId).HasMaxLength(32);
            e.Property(x => x.Title).HasMaxLength(500);
            e.Property(x => x.AudioKey).HasMaxLength(1024);
            e.Property(x => x.QualityChecklistVersion).HasMaxLength(32);
            e.Property(x => x.QualityChecklistResults).HasColumnType("jsonb");
            e.Property(x => x.DurationSec).HasPrecision(10, 2);

            e.HasIndex(x => x.YoutubeUrl).IsUnique();
            e.HasIndex(x => x.YoutubeVideoId)
                .HasDatabaseName("uq_source_video_youtube")
                .IsUnique()
                .HasFilter("youtube_video_id IS NOT NULL");
            e.HasIndex(x => new { x.SubmittedBy, x.Status })
                .HasDatabaseName("idx_source_video_submitter_status");

            e.HasOne(x => x.Submitter).WithMany().HasForeignKey(x => x.SubmittedBy);
            e.HasOne(x => x.ClaimedByUser).WithMany().HasForeignKey(x => x.ClaimedBy);
            e.HasOne(x => x.TranscriptAssignedReviewer).WithMany().HasForeignKey(x => x.TranscriptAssignedTo);
            e.HasOne(x => x.LabelsAssignedReviewer).WithMany().HasForeignKey(x => x.LabelsAssignedTo);
            e.HasOne(x => x.TranscriptReviewer).WithMany().HasForeignKey(x => x.TranscriptReviewedBy);
            e.HasOne(x => x.LabelsReviewer).WithMany().HasForeignKey(x => x.LabelsReviewedBy);
            e.HasMany(x => x.Segments).WithOne(s => s.Video)
                .HasForeignKey(s => s.SourceVideoId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LabelRetry>(e =>
        {
            e.ToTable("llm_label_retry");
            e.HasKey(x => x.SourceSegmentId);
            e.Property(x => x.LeaseId).IsConcurrencyToken();
            e.HasOne<SourceSegment>().WithOne(x => x.PendingRetry)
                .HasForeignKey<LabelRetry>(x => x.SourceSegmentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SourceSegment>(e =>
        {
            e.ToTable("source_segment");
            e.HasKey(x => x.SourceSegmentId);
            e.Property(x => x.Text).IsRequired().IsConcurrencyToken();
            e.Property(x => x.TaggedText).IsConcurrencyToken();
            e.Property(x => x.LabelsReviewedBy).IsConcurrencyToken();
            e.Property(x => x.Alignment).HasColumnType("jsonb");
            e.Property(x => x.LabelSuggestionSource).HasMaxLength(32);
            e.Property(x => x.Language).HasMaxLength(8);
            e.Property(x => x.ClipKey).HasMaxLength(1024);
            e.Property(x => x.StartSec).HasPrecision(10, 3);
            e.Property(x => x.EndSec).HasPrecision(10, 3);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.TranscriptReviewedBy)
                .OnDelete(DeleteBehavior.SetNull);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.LabelsReviewedBy)
                .OnDelete(DeleteBehavior.SetNull);

            e.HasIndex(x => new { x.SourceVideoId, x.Position }).IsUnique();
        });

        modelBuilder.Entity<LearnedWord>(e =>
        {
            e.ToTable("learned_word");
            e.HasKey(x => x.Word);
            e.Property(x => x.Word).HasMaxLength(64);
        });
    }

    private static void MapSystem(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SystemConfig>(e =>
        {
            e.ToTable("system_config");
            e.HasKey(x => x.ConfigId);
            e.Property(x => x.ConfigKey).HasMaxLength(100);
            e.HasIndex(x => x.ConfigKey).IsUnique();
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UpdatedBy);
        });

        modelBuilder.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_log");
            e.HasKey(x => new { x.AuditId, x.ChangedAt });
            e.Property(x => x.EntityType).HasMaxLength(50);
            e.Property(x => x.EntityId).HasMaxLength(64);
            e.Property(x => x.OldValue).HasColumnType("jsonb");
            e.Property(x => x.NewValue).HasColumnType("jsonb");
        });

        modelBuilder.Entity<Dataset>(e =>
        {
            e.ToTable("dataset");
            e.HasKey(x => x.DatasetId);
            e.Property(x => x.DatasetName).HasMaxLength(100);
            e.Property(x => x.Version).HasMaxLength(32);
            e.Property(x => x.FileKey).HasMaxLength(255);
            e.Property(x => x.FilterCriteria).HasColumnType("jsonb");
            e.HasIndex(x => new { x.DatasetName, x.Version }).IsUnique();
        });

        modelBuilder.Entity<DatasetRecording>(e =>
        {
            e.ToTable("dataset_recording");
            e.HasKey(x => new { x.DatasetId, x.RecordingId });
            e.Property(x => x.RecordingId).HasMaxLength(64);

            e.HasOne(x => x.Dataset).WithMany(d => d.Recordings).HasForeignKey(x => x.DatasetId);
            e.HasOne(x => x.Recording).WithMany(r => r.DatasetRecordings).HasForeignKey(x => x.RecordingId);
        });
    }

    /// <summary>Bốn view thống kê có sẵn trong lược đồ — chỉ đọc, không khoá chính.</summary>
    private static void MapViews(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DashboardSummary>().HasNoKey().ToView("v_dashboard_summary");
        modelBuilder.Entity<SpeakerPerformance>().HasNoKey().ToView("v_speaker_performance");
        modelBuilder.Entity<ReviewerPerformance>().HasNoKey().ToView("v_reviewer_performance");
        modelBuilder.Entity<RejectionReasonStat>().HasNoKey().ToView("v_rejection_reason_stats");
        modelBuilder.Entity<WaveProgress>().HasNoKey().ToView("v_wave_progress");
    }

    internal static RoleName ParseRole(string value) =>
        Enum.Parse<RoleName>(value.Replace("_", string.Empty), ignoreCase: true);
}
