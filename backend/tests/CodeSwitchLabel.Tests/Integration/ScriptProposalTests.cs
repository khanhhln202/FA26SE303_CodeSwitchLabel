using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// TEAM_015 — đề xuất câu (yêu cầu 2.5): Speaker báo lỗi / đề xuất sửa trên câu đã duyệt
/// nội dung; đề xuất vào thẳng hàng chờ Reviewer. Sửa nội dung chỉ dành cho câu chưa thu;
/// báo lỗi (gắn cờ) gửi được cả khi câu đã có bản ghi. Gói câu cố định nằm ở task_script,
/// không còn hàng đợi ghi âm để rút/trả.
///
/// Bất biến cứng nằm ở trigger database (fn_script_proposal_guard,
/// fn_script_proposal_close_on_script) — test ở đây kiểm CẢ service lẫn chốt cuối của lược đồ,
/// vì service chỉ là lớp báo lỗi đẹp chứ không phải nơi giữ luật.
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class ScriptProposalTests : IntegrationTestBase
{
    public ScriptProposalTests(DatabaseFixture fixture) : base(fixture)
    {
    }

    private Task<List<ScriptQueue>> QueueRowsAsync(string scriptId) =>
        Db.ScriptQueue.AsNoTracking()
            .Where(q => q.ScriptId == scriptId)
            .OrderBy(q => q.QueueId)
            .ToListAsync(TestContext.Current.CancellationToken);

    private static int IndexOf(PagedResult<ProposalQueueItemDto> page, long proposalId)
    {
        for (var i = 0; i < page.Items.Count; i++)
        {
            if (page.Items[i].ProposalId == proposalId) return i;
        }

        return -1;
    }

    /// <summary>
    /// Đường chính của yêu cầu 2.5: báo lỗi một câu đã duyệt → đề xuất nằm ngay trong hàng
    /// chờ Reviewer. Gói câu không còn hàng đợi ghi âm nên việc báo lỗi chỉ đụng task_script.
    /// </summary>
    [Fact]
    public async Task BaoLoi_VaoHangChoReviewer()
    {
        var ct = TestContext.Current.CancellationToken;

        var script = await CreateValidatedScriptAsync(
            "[vi]Em nên [en]scan [vi]tài liệu này.", "[vi]Em nên quét tài liệu này.",
            "ItTechnology", SpeakerUserId);

        var tao = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "spelling",
            Comment = "Sai chính tả ở từ scan"
        }, ct);

        Assert.Equal(ProposalStatus.Pending, tao.Status);
        Assert.Equal(ProposalKind.Report, tao.Kind);

        // Không còn hàng đợi ghi âm: câu đã duyệt không sinh dòng stage 'recording'.
        Assert.DoesNotContain(
            await QueueRowsAsync(script.ScriptId), q => q.Stage == QueueStage.Recording);

        // Hàng chờ Reviewer thấy đúng mục: câu gốc + lý do; Report không có bản đề xuất.
        var hangCho = await ProposalService.ListAsync(new ProposalQueueQuery(), ct);
        var muc = Assert.Single(hangCho.Items, i => i.ProposalId == tao.ProposalId);
        Assert.Equal(ProposalKind.Report, muc.Kind);
        Assert.Equal("spelling", muc.ErrorReasonCode);
        Assert.Equal("Test Speaker", muc.ProposerName);
        Assert.Null(muc.Proposed);
        Assert.Contains("scan", muc.Original.CsContent, StringComparison.Ordinal);

        // Mỗi câu tối đa MỘT đề xuất chờ.
        var trung = await Assert.ThrowsAsync<ConflictException>(
            () => ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
            {
                Kind = ProposalKind.Report,
                ErrorReasonCode = "spelling"
            }, ct));
        Assert.Equal("proposal_pending_exists", trung.Code);
    }

    /// <summary>
    /// Đề xuất sửa được duyệt: nội dung mới vào thẳng cặp câu, có lượt duyệt Edited trong
    /// lịch sử, bảng script_word thay theo lời giải mới.
    /// </summary>
    [Fact]
    public async Task SuaDuocDuyet_GhiNoiDungMoi()
    {
        var ct = TestContext.Current.CancellationToken;

        var script = await CreateValidatedScriptAsync(
            "[vi]Em nên [en]scan [vi]tài liệu này.", "[vi]Em nên quét tài liệu này.",
            "ItTechnology", SpeakerUserId);

        // Lời giải gốc của câu: scan → quét.
        Db.ScriptWords.Add(new ScriptWord
        {
            ScriptId = script.ScriptId,
            WordPosition = 1,
            EnWord = "scan",
            ViWord = "quét",
            Relation = ScriptWordRelation.SemanticEquivalent
        });
        await Db.SaveChangesAsync(ct);

        var tao = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Edit,
            ProposedCsContent = "[vi]Em nên [en]scan [vi]tài liệu mới này.",
            ProposedViContent = "[vi]Em nên quét tài liệu mới này.",
            ProposedAlignment = [new AlignmentItem { Source = "scan", Target = "đọc quét" }],
            Comment = "Thêm 'mới' cho đúng nội dung"
        }, ct);

        var hangCho = await ProposalService.ListAsync(new ProposalQueueQuery { Kind = ProposalKind.Edit }, ct);
        var muc = Assert.Single(hangCho.Items, i => i.ProposalId == tao.ProposalId);
        Assert.NotNull(muc.Proposed);
        Assert.Contains("tài liệu mới này", muc.Proposed.CsContent, StringComparison.Ordinal);
        Assert.Equal("đọc quét", Assert.Single(muc.Proposed.Alignment).Target);

        var ketQua = await ProposalService.ResolveAsync(tao.ProposalId, ReviewerUserId, new ResolveProposalRequest
        {
            Decision = ProposalDecision.Accepted,
            AppliedAlignment = [new AlignmentItem { Source = "scan", Target = "máy quét" }]
        }, ct);

        Assert.Equal(ProposalStatus.Accepted, ketQua.Status);
        Assert.Equal(ScriptStatus.Validated, ketQua.ScriptStatus);
        Assert.NotNull(ketQua.ScriptReviewId);

        var luu = await Db.Scripts.AsNoTracking()
            .SingleAsync(s => s.ScriptId == script.ScriptId, ct);
        Assert.Contains("tài liệu mới này", luu.CsContent, StringComparison.Ordinal);
        Assert.Equal(ScriptStatus.Validated, luu.Status);

        // Nội dung đổi lần hai nhờ đề xuất — phải có dấu vết trong lịch sử câu.
        var luotSua = await Db.ScriptReviews.AsNoTracking()
            .SingleAsync(r => r.ScriptReviewId == ketQua.ScriptReviewId!.Value, ct);
        Assert.Equal(ScriptReviewAction.Edited, luotSua.Action);
        Assert.Equal(ReviewerUserId, luotSua.UserId);
        Assert.Contains("tài liệu mới này", luotSua.EditedCsContent, StringComparison.Ordinal);

        // Lời giải thay theo bản chốt, vẫn đúng một dòng cho một từ tiếng Anh.
        var tu = await Db.ScriptWords.AsNoTracking()
            .Where(w => w.ScriptId == script.ScriptId)
            .ToListAsync(ct);
        Assert.Equal("máy quét", Assert.Single(tu).ViWord);

        // Hàng chờ Reviewer không còn mục này nữa.
        var sau = await ProposalService.ListAsync(new ProposalQueueQuery(), ct);
        Assert.DoesNotContain(sau.Items, i => i.ProposalId == tao.ProposalId);
    }

    /// <summary>
    /// Từ chối đề xuất: bắt buộc ghi lý do, câu giữ nguyên nội dung.
    /// Chốt rồi thì không đổi quyết định được nữa.
    /// </summary>
    [Fact]
    public async Task TuChoi_BatBuocGhiLyDo()
    {
        var ct = TestContext.Current.CancellationToken;
        var reviewTaskId = await CreateAssignedReviewTaskAsync();

        var script = await CreateValidatedScriptAsync(
            "[vi]Em nên [en]scan [vi]tài liệu Education này.",
            "[vi]Em nên quét tài liệu Education này.",
            "Education", SpeakerUserId);

        var tao = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "mismatch"
        }, ct);

        var thieuLyDo = await Assert.ThrowsAsync<UnprocessableException>(
            () => ProposalService.ResolveAsync(tao.ProposalId, ReviewerUserId, new ResolveProposalRequest
            {
                Decision = ProposalDecision.Rejected,
                ReviewTaskId = reviewTaskId
            }, ct));
        Assert.Equal("decision_note_required", thieuLyDo.Code);

        var ketQua = await ProposalService.ResolveAsync(tao.ProposalId, ReviewerUserId, new ResolveProposalRequest
        {
            Decision = ProposalDecision.Rejected,
            Comment = "Câu đúng rồi, không sửa.",
            ReviewTaskId = reviewTaskId
        }, ct);

        Assert.Equal(ProposalStatus.Rejected, ketQua.Status);
        Assert.Equal("Câu đúng rồi, không sửa.", ketQua.DecisionNote);

        // Nội dung câu không đổi — từ chối thì không ghi gì vào câu.
        var luu = await Db.Scripts.AsNoTracking()
            .SingleAsync(s => s.ScriptId == script.ScriptId, ct);
        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu Education này.", luu.CsContent);

        // Chốt rồi thì không đổi được — gọi lại trả 409.
        var daXuLy = await Assert.ThrowsAsync<ConflictException>(
            () => ProposalService.ResolveAsync(tao.ProposalId, ReviewerUserId, new ResolveProposalRequest
            {
                Decision = ProposalDecision.Rejected,
                Comment = "Đổi ý",
                ReviewTaskId = reviewTaskId
            }, ct));
        Assert.Equal("proposal_already_decided", daXuLy.Code);
    }

    /// <summary>Duyệt một báo lỗi mà không gửi bản chốt thì câu vẫn sai như cũ — phải bị chặn.</summary>
    [Fact]
    public async Task DuyetBaoLoi_ThieuBanChot_BiChan()
    {
        var ct = TestContext.Current.CancellationToken;
        var reviewTaskId = await CreateAssignedReviewTaskAsync();

        var script = await CreateValidatedScriptAsync(
            "[vi]Mình hẹn ở [en]office Daily cũ.", "[vi]Mình hẹn ở văn phòng Daily cũ.",
            "DailyLife", SpeakerUserId);

        var tao = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "unnatural"
        }, ct);

        var loi = await Assert.ThrowsAsync<UnprocessableException>(
            () => ProposalService.ResolveAsync(tao.ProposalId, ReviewerUserId, new ResolveProposalRequest
            {
                Decision = ProposalDecision.Accepted,
                ReviewTaskId = reviewTaskId
            }, ct));
        Assert.Equal("applied_content_required", loi.Code);
    }

    /// <summary>
    /// Hai chốt ở đường GỬI đề xuất: sửa nội dung câu đã có bản ghi âm thì bị chặn (lệch
    /// transcript), còn báo lỗi/gắn cờ thì gửi được; bản sửa đổi số từ tiếng Anh thì không
    /// được vào hàng chờ (số từ nằm trong mã câu).
    /// </summary>
    [Fact]
    public async Task GuiDeXuat_SuaCauDaThuBiChan_BaoLoiVanDuoc()
    {
        var ct = TestContext.Current.CancellationToken;

        // Câu đã có bản ghi âm → sửa nội dung không gửi được.
        var daThu = await CreateValidatedScriptAsync(
            "[vi]Sáng nay mình [en]scan Git log nhé.", "[vi]Sáng nay mình quét Git log nhé.",
            "ItTechnology", SpeakerUserId);
        await CreateRecordingAsync(daThu.ScriptId, SpeakerUserId, SentenceVariant.CodeSwitching);

        var loiThu = await Assert.ThrowsAsync<ConflictException>(
            () => ProposalService.CreateAsync(daThu.ScriptId, SpeakerUserId, new CreateProposalRequest
            {
                Kind = ProposalKind.Edit,
                ProposedCsContent = "[vi]Sáng nay mình [en]scan Git log mới nhé.",
                ProposedViContent = "[vi]Sáng nay mình quét Git log mới nhé."
            }, ct));
        Assert.Equal("script_already_recorded", loiThu.Code);

        // Báo lỗi (gắn cờ) thì vẫn gửi được cho câu đã thu.
        var baoLoi = await ProposalService.CreateAsync(daThu.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "spelling"
        }, ct);
        Assert.Equal(ProposalStatus.Pending, baoLoi.Status);

        // Bản sửa đổi số từ tiếng Anh → không được vào hàng chờ.
        var script = await CreateValidatedScriptAsync(
            "[vi]Em nên [en]scan [vi]rồi [en]email [vi]tài liệu này.",
            "[vi]Em nên quét rồi gửi thư điện tử tài liệu này.",
            "ItTechnology", SpeakerUserId, enWordCount: 2);

        var loiDem = await Assert.ThrowsAsync<UnprocessableException>(
            () => ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
            {
                Kind = ProposalKind.Edit,
                ProposedCsContent = "[vi]Em nên [en]scan [vi]tài liệu này nhé.",
                ProposedViContent = "[vi]Em nên quét tài liệu này nhé."
            }, ct));
        Assert.Equal("en_word_count_locked", loiDem.Code);

        // Đề xuất sai luật không được để lại dòng nào.
        Assert.Empty(await Db.ScriptProposals
            .Where(p => p.ScriptId == script.ScriptId)
            .ToListAsync(ct));
    }

    /// <summary>Câu chưa duyệt nội dung thì chưa có gì để báo lỗi — phải chờ lượt duyệt đầu tiên.</summary>
    [Fact]
    public async Task GuiDeXuat_KhiCauChuaDuyet_BiChan()
    {
        var ct = TestContext.Current.CancellationToken;

        var script = await CreateScriptAsync(
            "[vi]Em nên [en]scan [vi]tài liệu chưa duyệt.",
            "[vi]Em nên quét tài liệu chưa duyệt.",
            "ItTechnology", SpeakerUserId);

        var loi = await Assert.ThrowsAsync<ConflictException>(
            () => ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
            {
                Kind = ProposalKind.Report,
                ErrorReasonCode = "spelling"
            }, ct));
        Assert.Equal("script_not_validated", loi.Code);
    }

    /// <summary>
    /// Người đọc có thể đã giữ câu TRƯỚC lúc đề xuất được gửi — chốt ở đường nộp bản ghi
    /// để bản thu của nội dung cũ không lọt vào kho.
    /// </summary>
    [Fact]
    public async Task NopBanGhi_KhiCoDeXuatCho_BiChan()
    {
        var ct = TestContext.Current.CancellationToken;

        var script = await CreateValidatedScriptAsync(
            "[vi]Tuần này mình [en]deploy đấy.", "[vi]Tuần này mình triển khai đấy.",
            "ItTechnology", SpeakerUserId);

        await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "other",
            Comment = "Nghe không tự nhiên"
        }, ct);

        // Không cần file thật: service chặn TRƯỚC khi đụng tới file và ffmpeg.
        using var audio = new MemoryStream([1, 2, 3, 4]);

        var loi = await Assert.ThrowsAsync<ConflictException>(
            () => RecordingService.UploadAsync(new UploadRecordingCommand(
                SpeakerUserId, script.ScriptId, SentenceVariant.CodeSwitching, null,
                audio, "take.wav", audio.Length), ct));
        Assert.Equal("script_has_pending_proposal", loi.Code);
    }

    /// <summary>
    /// Câu bị loại khỏi kho trong lúc đề xuất còn chờ thì đề xuất tự đóng — không để lại mục
    /// treo mãi trong hàng chờ Reviewer (trigger fn_script_proposal_close_on_script).
    /// </summary>
    [Fact]
    public async Task CauBiLoai_DeXuatDangCho_TuDongDong()
    {
        var ct = TestContext.Current.CancellationToken;

        var script = await CreateValidatedScriptAsync(
            "[vi]Câu này rồi sẽ [en]reject đấy.", "[vi]Câu này rồi sẽ bị loại đấy.",
            "DailyLife", SpeakerUserId);

        var tao = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "duplicate"
        }, ct);

        // Admin gỡ câu vì trùng lặp trong lúc đề xuất còn chờ.
        script.Status = ScriptStatus.Rejected;
        await Db.SaveChangesAsync(ct);

        var luu = await Db.ScriptProposals.AsNoTracking()
            .SingleAsync(p => p.ProposalId == tao.ProposalId, ct);
        Assert.Equal(ProposalStatus.Rejected, luu.Status);
        Assert.Null(luu.DecidedBy);
        Assert.Contains("tự đóng", luu.DecisionNote, StringComparison.Ordinal);
    }

    /// <summary>
    /// Đường mới của Reviewer: lưu nháp đã kiểm luật lên máy chủ, rồi chốt mà không gửi
    /// kèm nội dung. Duyệt phải dùng đúng bản nháp đã lưu, không phụ thuộc state trình duyệt.
    /// Nháp sai luật bị chặn và không ghi đè bản nháp tốt trước đó.
    /// </summary>
    [Fact]
    public async Task LuuNhap_RoiDuyet_DungBanNhapDaLuu()
    {
        var ct = TestContext.Current.CancellationToken;
        var reviewTaskId = await CreateAssignedReviewTaskAsync();

        var script = await CreateValidatedScriptAsync(
            "[vi]Em nên [en]scan [vi]tài liệu này.", "[vi]Em nên quét tài liệu này.",
            "ItTechnology", SpeakerUserId);

        var tao = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "spelling",
            Comment = "Sai chính tả"
        }, ct);

        var incomplete = await ProposalService.SaveDraftAsync(tao.ProposalId, ReviewerUserId,
            new SaveProposalDraftRequest
            {
                CsContent = "[vi]Em nên [en]scan [vi]tài liệu mới này.",
                ViContent = "[vi]Em nên quét tài liệu mới này.",
                Alignment = [new AlignmentItem { Source = "scan", Target = "" }]
            }, ct);
        Assert.Equal("", Assert.Single(incomplete.Alignment).Target);

        var nhap = await ProposalService.SaveDraftAsync(tao.ProposalId, ReviewerUserId,
            new SaveProposalDraftRequest
            {
                CsContent = "[vi]Em nên [en]scan [vi]tài liệu mới này.",
                ViContent = "[vi]Em nên quét tài liệu mới này.",
                Alignment = [new AlignmentItem { Source = "scan", Target = "đọc quét" }]
            }, ct);

        Assert.Equal("đọc quét", Assert.Single(nhap.Alignment).Target);

        // Hàng chờ trả kèm bản nháp để Reviewer mở lại đúng chỗ đã lưu.
        var muc = Assert.Single(
            (await ProposalService.ListAsync(new ProposalQueueQuery(), ct)).Items,
            i => i.ProposalId == tao.ProposalId);
        Assert.NotNull(muc.Draft);
        Assert.Contains("tài liệu mới này", muc.Draft.CsContent, StringComparison.Ordinal);

        // Nháp sai luật bị chặn và không ghi đè bản đã lưu.
        var loi = await Assert.ThrowsAsync<UnprocessableException>(
            () => ProposalService.SaveDraftAsync(tao.ProposalId, ReviewerUserId,
                new SaveProposalDraftRequest
                {
                    CsContent = "[vi]Em nên quét tài liệu mới này.",
                    ViContent = "[vi]Em nên quét tài liệu mới này."
                }, ct));
        Assert.Equal("en_word_count_out_of_range", loi.Code);

        var giuNhap = await Db.ScriptProposals.AsNoTracking()
            .SingleAsync(p => p.ProposalId == tao.ProposalId, ct);
        Assert.Equal("[vi]Em nên [en]scan [vi]tài liệu mới này.", giuNhap.DraftCsContent);

        // Chốt không gửi applied*: lấy đúng bản nháp.
        var ketQua = await ProposalService.ResolveAsync(
            tao.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Accepted,
                ReviewTaskId = reviewTaskId
            }, ct);

        Assert.Equal(ProposalStatus.Accepted, ketQua.Status);

        var luu = await Db.Scripts.AsNoTracking()
            .SingleAsync(s => s.ScriptId == script.ScriptId, ct);
        Assert.Contains("tài liệu mới này", luu.CsContent, StringComparison.Ordinal);

        var tu = await Db.ScriptWords.AsNoTracking()
            .Where(w => w.ScriptId == script.ScriptId)
            .ToListAsync(ct);
        Assert.Equal("đọc quét", Assert.Single(tu).ViWord);
    }

    [Fact]
    public async Task ReportCannotAcceptUnchangedSentence()
    {
        var ct = TestContext.Current.CancellationToken;
        var taskId = await CreateAssignedReviewTaskAsync();
        var script = await CreateValidatedScriptAsync("[vi]Mình ở [en]office [vi]cũ.",
            "[vi]Mình ở văn phòng cũ.", "DailyLife", SpeakerUserId);
        var report = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId,
            new CreateProposalRequest { Kind = ProposalKind.Report, ErrorReasonCode = "unnatural" }, ct);
        var error = await Assert.ThrowsAsync<UnprocessableException>(() => ProposalService.ResolveAsync(
            report.ProposalId, ReviewerUserId, new ResolveProposalRequest
            {
                Decision = ProposalDecision.Accepted, ReviewTaskId = taskId,
                AppliedCsContent = script.CsContent, AppliedViContent = script.ViContent
            }, ct));
        Assert.Equal("report_unchanged", error.Code);
    }

    /// <summary>
    /// Client cũ vẫn gửi bản chốt trong request `applied*` — đường này phải tiếp tục chạy,
    /// và bản chốt được lưu lại thành nháp cuối để tra cứu sau.
    /// </summary>
    [Fact]
    public async Task DuyetDeXuat_ClientCuGuiApplied_VanChayVaLuuThanhNhap()
    {
        var ct = TestContext.Current.CancellationToken;
        var reviewTaskId = await CreateAssignedReviewTaskAsync();

        var script = await CreateValidatedScriptAsync(
            "[vi]Mình hẹn ở [en]office Daily cũ.", "[vi]Mình hẹn ở văn phòng Daily cũ.",
            "DailyLife", SpeakerUserId);

        var tao = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "unnatural"
        }, ct);

        var ketQua = await ProposalService.ResolveAsync(tao.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Accepted,
                ReviewTaskId = reviewTaskId,
                AppliedCsContent = "[vi]Mình hẹn ở [en]office [vi]mới.",
                AppliedViContent = "[vi]Mình hẹn ở văn phòng mới.",
                AppliedAlignment = [new AlignmentItem { Source = "office", Target = "văn phòng" }]
            }, ct);

        Assert.Equal(ProposalStatus.Accepted, ketQua.Status);

        var luu = await Db.Scripts.AsNoTracking()
            .SingleAsync(s => s.ScriptId == script.ScriptId, ct);
        Assert.Contains("office", luu.CsContent, StringComparison.Ordinal);
        Assert.Contains("văn phòng mới", luu.ViContent, StringComparison.Ordinal);

        var proposal = await Db.ScriptProposals.AsNoTracking()
            .SingleAsync(p => p.ProposalId == tao.ProposalId, ct);
        Assert.Equal("[vi]Mình hẹn ở [en]office [vi]mới.", proposal.DraftCsContent);
        Assert.Equal("[vi]Mình hẹn ở văn phòng mới.", proposal.DraftViContent);
    }

    /// <summary>
    /// "Xoá" một đề xuất: câu chuyển `deactivated` (soft-delete), rời mọi hàng đợi, nhưng
    /// đề xuất và người chốt vẫn còn trong lịch sử. Không ghi lượt duyệt sửa vì nội dung
    /// không được dùng nữa.
    /// </summary>
    [Fact]
    public async Task XoaDeXuat_DeactivateCau_VaGiuLichSu()
    {
        var ct = TestContext.Current.CancellationToken;
        var reviewTaskId = await CreateAssignedReviewTaskAsync();

        var script = await CreateValidatedScriptAsync(
            "[vi]Câu này [en]delete luôn.", "[vi]Câu này xoá luôn.",
            "ItTechnology", SpeakerUserId);

        // Câu đang nằm trong một task thu âm: xoá câu phải đóng luôn mục task.
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 10, ManagerUserId);
        Db.TaskScripts.Add(new TaskScript
        {
            TaskId = task.TaskId, ScriptId = script.ScriptId, Status = TaskScriptStatus.Pending
        });
        await Db.SaveChangesAsync(ct);

        var tao = await ProposalService.CreateAsync(script.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "other",
            Comment = "Không dùng được"
        }, ct);

        var ketQua = await ProposalService.ResolveAsync(tao.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Deleted,
                ReviewTaskId = reviewTaskId,
                Comment = "Câu không dùng được nữa."
            }, ct);

        Assert.Equal(ProposalStatus.Deleted, ketQua.Status);
        Assert.Equal(ScriptStatus.Deactivated, ketQua.ScriptStatus);
        Assert.Null(ketQua.ScriptReviewId);

        var luu = await Db.Scripts.AsNoTracking()
            .SingleAsync(s => s.ScriptId == script.ScriptId, ct);
        Assert.Equal(ScriptStatus.Deactivated, luu.Status);

        var proposal = await Db.ScriptProposals.AsNoTracking()
            .SingleAsync(p => p.ProposalId == tao.ProposalId, ct);
        Assert.Equal(ProposalStatus.Deleted, proposal.Status);
        Assert.Equal(ReviewerUserId, proposal.DecidedBy);
        Assert.NotNull(proposal.DecidedAt);
        Assert.Equal("Câu không dùng được nữa.", proposal.DecisionNote);

        // Câu rời mọi hàng đợi như mọi lần deactivate.
        Assert.Equal(0, await Db.ScriptQueue.CountAsync(
            q => q.ScriptId == script.ScriptId &&
                 (q.State == QueueState.Queued || q.State == QueueState.Claimed), ct));

        // Đề xuất đã chốt không còn trong hàng chờ.
        var hangCho = await ProposalService.ListAsync(new ProposalQueueQuery(), ct);
        Assert.DoesNotContain(hangCho.Items, i => i.ProposalId == tao.ProposalId);

        // Mục công việc cũng chốt là loại, nếu không task không bao giờ đạt chỉ tiêu.
        var item = await Db.TaskScripts.AsNoTracking()
            .SingleAsync(ts => ts.TaskId == task.TaskId && ts.ScriptId == script.ScriptId, ct);
        Assert.Equal(TaskScriptStatus.Rejected, item.Status);
    }

    /// <summary>Hàng chờ lọc theo loại / từ khoá và giữ đúng thứ tự FIFO mặc định.</summary>
    [Fact]
    public async Task HangCho_LocTheoLoaiVaTuKhoa_GiuThuTuCuNhatTruoc()
    {
        var ct = TestContext.Current.CancellationToken;

        var script1 = await CreateValidatedScriptAsync(
            "[vi]Báo lỗi câu có [en]deadline [vi]tuần này.", "[vi]Báo lỗi câu có hạn tuần này.",
            "Education", SpeakerUserId);
        var script2 = await CreateValidatedScriptAsync(
            "[vi]Đề xuất sửa câu có [en]deadline [vi]tháng này.", "[vi]Đề xuất sửa câu có hạn tháng này.",
            "Education", SpeakerUserId);

        var baoLoi = await ProposalService.CreateAsync(script1.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Report,
            ErrorReasonCode = "grammar"
        }, ct);

        var sua = await ProposalService.CreateAsync(script2.ScriptId, SpeakerUserId, new CreateProposalRequest
        {
            Kind = ProposalKind.Edit,
            ProposedCsContent = "[vi]Đề xuất sửa câu có [en]deadline [vi]tháng sau.",
            ProposedViContent = "[vi]Đề xuất sửa câu có hạn tháng sau."
        }, ct);

        // Lọc theo loại.
        var chiBaoLoi = await ProposalService.ListAsync(new ProposalQueueQuery { Kind = ProposalKind.Report }, ct);
        Assert.Contains(chiBaoLoi.Items, i => i.ProposalId == baoLoi.ProposalId);
        Assert.DoesNotContain(chiBaoLoi.Items, i => i.ProposalId == sua.ProposalId);

        // Tìm theo từ khoá trong bản sửa đề xuất.
        var theoTuKhoa = await ProposalService.ListAsync(new ProposalQueueQuery { Keyword = "tháng sau" }, ct);
        Assert.Contains(theoTuKhoa.Items, i => i.ProposalId == sua.ProposalId);
        Assert.DoesNotContain(theoTuKhoa.Items, i => i.ProposalId == baoLoi.ProposalId);

        // Mặc định là hàng chờ: cũ nhất trước.
        var macDinh = await ProposalService.ListAsync(new ProposalQueueQuery { PageSize = 100 }, ct);
        Assert.True(IndexOf(macDinh, baoLoi.ProposalId) < IndexOf(macDinh, sua.ProposalId));

        // Đảo chiều theo mã đề xuất — mới nhất trước.
        var moiNhat = await ProposalService.ListAsync(
            new ProposalQueueQuery { Sort = "proposalId", Dir = "desc", PageSize = 100 }, ct);
        Assert.True(IndexOf(moiNhat, sua.ProposalId) < IndexOf(moiNhat, baoLoi.ProposalId));
    }
}
