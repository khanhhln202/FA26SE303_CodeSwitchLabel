using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Admin xem bản ghi theo CẶP, và trạng thái cặp phải khớp lịch sử Reviewer/Speaker:
/// một bản đạt mà bản kia còn chờ thì cặp vẫn chờ, không được báo "đã duyệt".
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class AdminRecordingPairTests : IntegrationTestBase
{
    private readonly IAdminRecordingService _pairs;

    public AdminRecordingPairTests(DatabaseFixture fixture) : base(fixture)
    {
        _pairs = Services.GetRequiredService<IAdminRecordingService>();
    }

    [Fact]
    public async Task PairIndexTracksChangedAndDeletedTakes()
    {
        var ct = TestContext.Current.CancellationToken;
        var script = await CreatePairScriptAsync();
        var take = await CreateRecordingAsync(script.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);
        async Task<int> CountPairs() => await Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM recording_pair_index
            WHERE script_id = {script.ScriptId} AND speaker_id = {SpeakerUserId}
            """).SingleAsync(ct);
        Assert.Equal(1, await CountPairs());
        take.Status = RecordingStatus.Rejected;
        await Db.SaveChangesAsync(ct);
        var result = await _pairs.GetPairsAsync(new PairSearch { Keywords = script.ScriptId, PairStatus = "Rejected" }, ct);
        Assert.Contains(result.Items, x => x.ScriptId == script.ScriptId);
        Db.Recordings.Remove(take);
        await Db.SaveChangesAsync(ct);
        Assert.Equal(0, await CountPairs());
    }

    private async Task<AppUser> ApprovedReviewerAsync()
        => await CreateUserWithBuilderAsync(RoleName.Reviewer, fullName: "Người duyệt thứ hai");

    private async Task AddReviewsAsync(
        Recording recording, long otherReviewerId, ReviewDecision decision, CancellationToken ct)
    {
        Db.Reviews.Add(new TestDataBuilders.ReviewBuilder()
            .WithRecordingId(recording.RecordingId).WithReviewerId(ReviewerUserId).WithRound(1)
            .WithDecision(decision).Build());
        Db.Reviews.Add(new TestDataBuilders.ReviewBuilder()
            .WithRecordingId(recording.RecordingId).WithReviewerId(otherReviewerId).WithRound(2)
            .WithDecision(decision).Build());
        await Db.SaveChangesAsync(ct);
        await Db.Entry(recording).ReloadAsync(ct);
    }

    private Task<Script> CreatePairScriptAsync()
        => CreateScriptAsync(
            "[vi]Mai [en]deploy [vi]bản mới nhé.", "[vi]Mai triển khai bản mới nhé.",
            "ItTechnology", AdminUserId);

    /// <summary>
    /// Cặp của đúng bài test này. Cả bộ test dùng chung database nên không được
    /// Assert.Single trên cả trang — sẽ vấp dữ liệu của test khác.
    /// </summary>
    private async Task<AdminRecordingPairDto> PairAsync(
        string scriptId, long speakerId, CancellationToken ct)
    {
        for (var pageNo = 1; ; pageNo++)
        {
            var page = await _pairs.GetPairsAsync(new PageRequest { Page = pageNo, PageSize = 100 }, ct);
            var hit = page.Items.FirstOrDefault(p => p.ScriptId == scriptId && p.SpeakerId == speakerId);
            if (hit is not null) return hit;
            Assert.True(pageNo < page.TotalPages, $"Không thấy cặp {scriptId}/{speakerId} trong danh sách.");
        }
    }

    [Fact]
    public async Task MotBanDat_MotBanCho_CapVanCho()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync(NewUniqueEmail("pair"), RoleName.Speaker, "Người đọc cặp");
        var script = await CreatePairScriptAsync();
        var other = await ApprovedReviewerAsync();

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        await AddReviewsAsync(cs, other.UserId, ReviewDecision.Approved, ct);

        var pair = await PairAsync(script.ScriptId, speaker.UserId, ct);

        var filtered = await _pairs.GetPairsAsync(new PairSearch
        {
            PairStatus = "Pending", Topic = "Công nghệ thông tin", Speaker = speaker.FullName,
            Keywords = script.ScriptId + " deploy", ReviewedFrom = DateTimeOffset.UnixEpoch, HideQcFailed = true
        }, ct);
        Assert.Contains(filtered.Items, x => x.SpeakerId == speaker.UserId && x.ScriptId == script.ScriptId);
        Assert.Contains(speaker.FullName, (await _pairs.FiltersAsync(ct)).Speakers);
        Assert.True((await _pairs.SummaryAsync(ct)).Pending > 0);
        Assert.Equal(RecordingStatus.PendingReview, pair.Status);
        Assert.Equal(RecordingStatus.Approved, pair.CsStatus);
        Assert.Equal(RecordingStatus.PendingReview, pair.ViStatus);
        Assert.Equal(cs.RecordingId, pair.CsRecordingId);
        Assert.Equal(vi.RecordingId, pair.ViRecordingId);
        Assert.Equal(2, pair.Reviews.Count);
        Assert.All(pair.Reviews, r => Assert.False(string.IsNullOrWhiteSpace(r.ReviewerName)));
        Assert.All(pair.Reviews, r => Assert.Equal(cs.RecordingId, r.RecordingId));
    }

    [Fact]
    public async Task CaHaiBanDat_CapDat()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync(NewUniqueEmail("pair"), RoleName.Speaker);
        var script = await CreatePairScriptAsync();
        var other = await ApprovedReviewerAsync();

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        await AddReviewsAsync(cs, other.UserId, ReviewDecision.Approved, ct);
        await AddReviewsAsync(vi, other.UserId, ReviewDecision.Approved, ct);

        var pair = await PairAsync(script.ScriptId, speaker.UserId, ct);

        Assert.Equal(RecordingStatus.Approved, pair.Status);
        Assert.Equal(RecordingStatus.Approved, pair.CsStatus);
        Assert.Equal(RecordingStatus.Approved, pair.ViStatus);
    }

    [Fact]
    public async Task MotBanBiTuChoi_CapTuChoi()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync(NewUniqueEmail("pair"), RoleName.Speaker);
        var script = await CreatePairScriptAsync();
        var other = await ApprovedReviewerAsync();

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        await AddReviewsAsync(cs, other.UserId, ReviewDecision.Rejected, ct);
        await AddReviewsAsync(vi, other.UserId, ReviewDecision.Approved, ct);

        var pair = await PairAsync(script.ScriptId, speaker.UserId, ct);

        Assert.Equal(RecordingStatus.Rejected, pair.Status);
        Assert.Equal(RecordingStatus.Rejected, pair.CsStatus);
        Assert.Equal(RecordingStatus.Approved, pair.ViStatus);
    }

    [Fact]
    public async Task TakeMoiNhatQuyetDinh_BanCuBiTuChoiKhongKeoCapTheo()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync(NewUniqueEmail("pair"), RoleName.Speaker);
        var script = await CreatePairScriptAsync();
        var other = await ApprovedReviewerAsync();

        var csOld = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        await AddReviewsAsync(csOld, other.UserId, ReviewDecision.Rejected, ct);

        // Chỉ thu lại được khi bản cũ đã bị từ chối (index chỉ cho một bản chờ/đạt mỗi biến thể).
        var csNew = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);

        csOld.RecordedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        csNew.RecordedAt = DateTimeOffset.UtcNow;
        await Db.SaveChangesAsync(ct);

        await AddReviewsAsync(csNew, other.UserId, ReviewDecision.Approved, ct);
        await AddReviewsAsync(vi, other.UserId, ReviewDecision.Approved, ct);

        var pair = await PairAsync(script.ScriptId, speaker.UserId, ct);

        Assert.Equal(RecordingStatus.Approved, pair.Status);
        Assert.Equal(csNew.RecordingId, pair.CsRecordingId);
        Assert.DoesNotContain(pair.Reviews, r => r.RecordingId == csOld.RecordingId);
    }

    [Fact]
    public async Task TongThoiLuong_ChiTinhHaiTakeMoiNhat()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync(NewUniqueEmail("pair"), RoleName.Speaker);
        var script = await CreatePairScriptAsync();
        var other = await ApprovedReviewerAsync();

        var csOld = await CreateRecordingAsync(
            script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching, durationSec: 5.0m);
        await AddReviewsAsync(csOld, other.UserId, ReviewDecision.Rejected, ct);

        var csNew = await CreateRecordingAsync(
            script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching, durationSec: 3.0m);
        var vi = await CreateRecordingAsync(
            script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese, durationSec: 4.0m);

        csOld.RecordedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        csNew.RecordedAt = DateTimeOffset.UtcNow;
        await Db.SaveChangesAsync(ct);

        var pair = await PairAsync(script.ScriptId, speaker.UserId, ct);

        Assert.Equal(csNew.RecordingId, pair.CsRecordingId);
        Assert.Equal(7.0m, pair.TotalDurationSec);
    }

    [Fact]
    public async Task CaHaiBanTruotQc_CapBaoLoiChatLuong()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync(NewUniqueEmail("pair"), RoleName.Speaker);
        var script = await CreatePairScriptAsync();

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        cs.Status = RecordingStatus.QcFailed;
        vi.Status = RecordingStatus.QcFailed;
        await Db.SaveChangesAsync(ct);

        var pair = await PairAsync(script.ScriptId, speaker.UserId, ct);

        Assert.Equal(RecordingStatus.QcFailed, pair.Status);
        Assert.Equal(RecordingStatus.QcFailed, pair.CsStatus);
        Assert.Equal(RecordingStatus.QcFailed, pair.ViStatus);
    }

    [Fact]
    public async Task MotBanLoiQc_MotBanDat_CapLoiQc_ThuLaiBanLoi_CapChoDuyet()
    {
        var ct = TestContext.Current.CancellationToken;
        var speaker = await CreateUserAsync(NewUniqueEmail("pair"), RoleName.Speaker);
        var script = await CreatePairScriptAsync();
        var other = await ApprovedReviewerAsync();

        var cs = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        var vi = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        await AddReviewsAsync(cs, other.UserId, ReviewDecision.Approved, ct);
        vi.Status = RecordingStatus.QcFailed;
        vi.RecordedAt = DateTimeOffset.UtcNow.AddMinutes(-2);
        await Db.SaveChangesAsync(ct);

        var pairBefore = await PairAsync(script.ScriptId, speaker.UserId, ct);
        Assert.Equal(RecordingStatus.QcFailed, pairBefore.Status);

        var viRetry = await CreateRecordingAsync(script.ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        viRetry.RecordedAt = DateTimeOffset.UtcNow;
        await Db.SaveChangesAsync(ct);

        var pairAfter = await PairAsync(script.ScriptId, speaker.UserId, ct);
        Assert.Equal(RecordingStatus.PendingReview, pairAfter.Status);
        Assert.Equal(viRetry.RecordingId, pairAfter.ViRecordingId);
    }
}
