using Microsoft.EntityFrameworkCore;
using Npgsql;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Tests.Infrastructure;

namespace CodeSwitchLabel.Tests.Integration.Repositories;

/// <summary>Integration tests for ReviewRepository.</summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public class ReviewRepositoryTests : IntegrationTestBase
{
    private readonly string connectionString;

    public ReviewRepositoryTests(DatabaseFixture fixture) : base(fixture)
    {
        connectionString = fixture.ConnectionString;
    }

    [Fact]
    public async Task GetReviewsAsync_ReturnsEmpty_WhenNoReviews()
    {
        // Arrange
        var script = await CreateScriptAsync(
            "[vi]Test [en]review [vi]this",
            "[vi]Test duyệt cái này",
            "ItTechnology",
            AdminUserId);

        var recording = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        // Act
        var reviews = await Reviews.GetReviewsAsync(recording.RecordingId, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(reviews);
        Assert.Empty(reviews);
    }

    [Fact]
    public async Task GetActiveTaskProgressAsync_ExcludesExpiredTasks()
    {
        var now = DateTimeOffset.UtcNow;
        var task = new WorkTask
        {
            CreatedBy = ManagerUserId,
            TaskType = TaskType.Review,
            Domain = "ItTechnology",
            TargetQty = 1,
            Deadline = now.AddMinutes(-1),
            Status = WorkTaskStatus.InProgress,
            CreatedAt = now
        };
        Db.WorkTasks.Add(task);
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        Db.TaskAssignments.Add(new TaskAssignment
        {
            TaskId = task.TaskId,
            UserId = ReviewerUserId,
            AssignedAt = now,
            AssignmentStatus = AssignmentStatus.Active,
            TargetQty = 1
        });
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var progress = await Reviews.GetActiveTaskProgressAsync(
            ReviewerUserId, now, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(progress, item => item.TaskId == task.TaskId);
    }

    [Fact]
    public async Task GetNextForReviewerAsync_ReturnsRecording_WhenAvailable()
    {
        // Arrange — người đọc riêng cho test này. Hàng đợi duyệt là hàng đợi CHUNG của cả hệ thống:
        // hỏi mà không kèm bộ lọc thì bản ghi do test khác tạo trong cùng database tạm cũng lọt vào,
        // và test hỏng hay không là tuỳ thứ tự chạy.
        var speaker = await CreateUserAsync(NewUniqueEmail("speaker-next"), RoleName.Speaker);

        var script = await CreateScriptAsync(
            "[vi]Test [en]next [vi]recording",
            "[vi]Test bản ghi tiếp theo",
            "ItTechnology",
            AdminUserId);

        var recording = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);

        // Act
        var result = await Reviews.GetNextForReviewerAsync(
            ReviewerUserId, null, speaker.UserId, false, 3,
            // null = không giấu thế hoà nào; bản ghi này chưa ai duyệt nên không liên quan,
            // nhưng truyền tường minh để test không phụ thuộc vào giá trị mặc định.
            null, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(recording.RecordingId, result.RecordingId);
    }

    [Fact]
    public async Task GetWithScriptAsync_ReturnsRecordingWithScript()
    {
        // Arrange
        var script = await CreateScriptAsync(
            "[vi]Test [en]with [vi]script",
            "[vi]Test có script",
            "ItTechnology",
            AdminUserId);

        var recording = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        // Act
        var result = await Reviews.GetWithScriptAsync(recording.RecordingId, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result.Script);
        Assert.Equal(script.ScriptId, result.Script.ScriptId);
    }

    [Fact]
    public async Task GetRecordingStatusAsync_ReturnsPendingReview_ForNewRecording()
    {
        // Arrange
        var script = await CreateScriptAsync(
            "[vi]Test [en]status [vi]check",
            "[vi]Test trạng thái",
            "ItTechnology",
            AdminUserId);

        var recording = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        // Act
        var status = await Reviews.GetRecordingStatusAsync(recording.RecordingId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(RecordingStatus.PendingReview, status);
    }

    [Fact]
    public async Task LockRecordingAsync_BlocksConcurrentSiblingUpdate()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = await CreateScriptAsync("[vi]Khóa [en]pair", "[vi]Khóa cặp", "ItTechnology", AdminUserId);
        Db.ScriptWords.Add(new ScriptWord
        {
            ScriptId = script.ScriptId, WordPosition = 1, EnWord = "pair", ViWord = "cặp"
        });
        var cs = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.PureVietnamese);
        await CommitTestTransactionAsync();
        await using var tx = await Db.Database.BeginTransactionAsync(ct);
        Assert.NotNull(await Reviews.LockRecordingAsync(vi.RecordingId, ct));
        await using var other = new NpgsqlConnection(connectionString);
        await other.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT recording_id FROM recording WHERE recording_id = $1 FOR UPDATE NOWAIT", other);
        command.Parameters.AddWithValue(cs.RecordingId);
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync(ct));
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
    }

    [Fact]
    public async Task LockRecordingAsync_ReturnsRecording_WhenExists()
    {
        // Arrange
        var script = await CreateScriptAsync(
            "[vi]Test [en]lock [vi]recording",
            "[vi]Test khóa bản ghi",
            "ItTechnology",
            AdminUserId);

        var recording = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        // Act — IntegrationTestBase đã mở transaction cho cả bài test, nên không mở thêm:
        // mở chồng transaction trên cùng connection là lỗi của Npgsql/EF.
        var locked = await Reviews.LockRecordingAsync(recording.RecordingId, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(locked);
        Assert.Equal(recording.RecordingId, locked.RecordingId);
    }
}
