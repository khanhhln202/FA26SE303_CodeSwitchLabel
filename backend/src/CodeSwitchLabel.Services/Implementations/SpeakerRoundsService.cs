using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Reviews;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Implementations;

public class SpeakerRoundsService(
    CodeSwitchLabelDbContext db,
    IObjectStorage storage,
    ISystemConfigService config,
    TimeProvider clock, InteractiveReads? reads = null,
    SharedQuery<(long, int), LeaderboardDto>? boards = null) : ISpeakerRoundsService
{
    public async Task<SpeakerRoundDto?> GetCurrentAsync(long speakerId, CancellationToken ct = default)
    {
        // Đợt đang làm = chiến dịch của task thu âm còn nhận việc, hạn gần nhất trước.
        // task đã đủ chỉ tiêu vẫn còn nhận việc nên vẫn nằm trong danh sách,
        // nhưng xếp SAU các task còn dở để hero không nhảy sang đợt đã xong khi còn việc khác.
        var waveId = await db.TaskAssignments.AsNoTracking()
            .Where(a => a.UserId == speakerId && a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled)
            .Where(a => a.Task.TaskType == TaskType.Recording)
            .Where(a => a.Task.Status != WorkTaskStatus.Cancelled)
            // Chỉ xét task THUỘC MỘT ĐỢT. Trước đây lấy task hạn gần nhất rồi mới đọc
            // waveId, nên ai có một task lẻ (không thuộc đợt nào) đến hạn sớm hơn là
            // mất sạch khối "đợt đang tham gia", dù đang nhận việc trong hai đợt khác.
            .Where(a => a.Task.WaveId != null)
            .OrderBy(a => a.Task.Status == WorkTaskStatus.Completed)
            .ThenBy(a => a.Task.Deadline)
            .Select(a => a.Task.WaveId)
            .FirstOrDefaultAsync(ct);



        // Không đăng ký chiến dịch nào cũng ghi âm được — việc thu dẫn ra từ task được giao.
        // Nên "đợt đang làm" cũng lấy theo task: không có task thì không có đợt, thay vì dựng
        // một đợt từ việc đăng ký mà việc đăng ký không còn là điều kiện gì.
        if (waveId is null) return null;

        return await BuildRoundAsync(waveId.Value, speakerId, ct);
    }

    public async Task<IReadOnlyList<UpcomingRoundDto>> GetUpcomingAsync(
        long speakerId, CancellationToken ct = default)
    {
        // đợt chưa có nhiệm vụ nào (Open) thì người đọc còn đăng ký được;
        // đợt đã có nhiệm vụ rồi thì việc đến từ task, không phải từ đăng ký.
        // Trước đây lọc cả `Draft` — trạng thái đó không tồn tại nữa, và đợt mới tạo đã là Open.
        var waves = await db.Waves.AsNoTracking()
            .Where(c => c.Status == WaveStatus.Open)
            .OrderByDescending(c => c.WaveId)
            .Take(3)
            .Select(c => new { c.WaveId, c.WaveName, c.TargetQty, Registered = db.WaveRegistrations.Any(r => r.SpeakerId == speakerId && r.WaveId == c.WaveId) })
            .ToListAsync(ct);

        return [.. waves.Select(c => new UpcomingRoundDto(
            c.WaveId,
            c.WaveName,
            null,
            c.TargetQty,
            "Chưa có task",
            null,
            null,
            c.Registered))];
    }

    public async Task<LeaderboardDto> GetLeaderboardAsync(
        long waveId, long speakerId, int top, CancellationToken ct = default)
    {
        top = Math.Clamp(top, 1, 50);
        var board = boards == null || !InteractiveReads.OutsideTransaction(db)
            ? await LoadBoardAsync(waveId, top, ct)
            : await boards.RunAsync((waveId, top), () => LoadBoardAsync(waveId, top, ct), ct);
        return board with { Items = board.Items.Select(x => x with { IsMe = x.UserId == speakerId }).ToArray() };
    }

    private async Task<LeaderboardDto> LoadBoardAsync(long waveId, int top, CancellationToken ct)
    {
        var chiTieu = await db.Waves.AsNoTracking()
            .Where(c => c.WaveId == waveId)
            .Select(c => (int?)c.TargetQty)
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");

        // Giữ hai số tổng hợp legacy trong response; tiến độ Speaker bên dưới dùng quota cá nhân.
        var daChia = await db.WorkTasks.AsNoTracking()
            .Where(t => t.WaveId == waveId && t.TaskType == TaskType.Recording)
            .SumAsync(t => (int?)t.TargetQty, ct) ?? 0;

        // xếp hạng theo CÂU ĐÃ NỘP — đếm mọi bản ghi đã qua kiểm tra tự động
        // (chờ duyệt / đạt / bị từ chối), không chỉ bản được duyệt. Bản trượt QC không tính.
        var daNop = await db.Recordings.AsNoTracking()
            .Where(r => r.Status != RecordingStatus.QcFailed)
            .Where(r => r.Task != null && r.Task.WaveId == waveId)
            .GroupBy(r => new { r.SpeakerId, r.Speaker.FullName })
            .Select(g => new { g.Key.SpeakerId, g.Key.FullName, Submitted = g.Count() })
            .ToListAsync(ct);

        // Chỉ tiêu riêng từng người: quota trên từng lượt giao, không phải chỉ tiêu cả task.
        var chiTieuRieng = await PersonalTargetsAsync(waveId, ct);

        // Người ĐƯỢC GIAO việc trong đợt nhưng chưa thu câu nào vẫn có mặt, với 0 bản đã nộp.
        // Không có họ thì đợt vừa mở ra bảng rỗng trơn, trong khi cả nhóm đã nhận chỉ tiêu —
        // màn hình không nói được "bạn mới làm 0/625" cho tới khi ai đó thu bản đầu tiên.
        var chuaThu = chiTieuRieng.Keys.Except(daNop.Select(x => x.SpeakerId)).ToArray();

        var tenNguoiChuaThu = chuaThu.Length == 0
            ? []
            : await db.AppUsers.AsNoTracking()
                .Where(u => chuaThu.Contains(u.UserId))
                .Select(u => new { SpeakerId = u.UserId, u.FullName, Submitted = 0 })
                .ToListAsync(ct);

        // Xếp theo số đã nộp; bằng nhau thì theo tên, để thứ tự không đổi giữa hai lần gọi
        // (giờ có cả một nhóm cùng đứng ở 0).
        var rows = daNop.Concat(tenNguoiChuaThu)
            .OrderByDescending(x => x.Submitted)
            .ThenBy(x => x.FullName)
            .Take(Math.Clamp(top, 1, 50))
            .ToList();

        return new LeaderboardDto(chiTieu, daChia,
            [.. rows.Select((x, i) =>
            {
                var target = chiTieuRieng.GetValueOrDefault(x.SpeakerId);

                return new LeaderboardEntryDto(
                    i + 1, x.SpeakerId, x.FullName, x.Submitted, false,
                    target,
                    target > 0 ? Math.Min(x.Submitted, target) : x.Submitted);
            })]);
    }

    public async Task<SpeakerRoundDto> RegisterAsync(
        long waveId, long speakerId, CancellationToken ct = default)
    {
        var wave = await db.Waves.FirstOrDefaultAsync(c => c.WaveId == waveId, ct)
            ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");

        // đợt chỉ còn Open/InProgress/Completed, và trạng thái đợt là hàm của task —
        // đăng ký là việc của người đọc chứ không phải việc của task, nên đợt đang chạy hay
        // đã xong đều không chặn. Luật cũ chặn cả Completed lẫn Cancelled đã bị gỡ.
        var exists = await db.WaveRegistrations.AnyAsync(
            r => r.WaveId == waveId && r.SpeakerId == speakerId, ct);

        if (exists)
        {
            throw new ConflictException(
                "already_registered", $"Bạn đã đăng ký chiến dịch #{waveId} rồi.");
        }

        db.WaveRegistrations.Add(new WaveRegistration
        {
            WaveId = waveId,
            SpeakerId = speakerId,
            RegisteredAt = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);

        return (await BuildRoundAsync(waveId, speakerId, ct))!;
    }

    public async Task UnregisterAsync(long waveId, long speakerId, CancellationToken ct = default)
    {
        var reg = await db.WaveRegistrations.FirstOrDefaultAsync(
            r => r.WaveId == waveId && r.SpeakerId == speakerId, ct)
            ?? throw new NotFoundException(
                "registration_not_found", $"Bạn chưa đăng ký chiến dịch #{waveId}.");

        db.WaveRegistrations.Remove(reg);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<RejectedPairDto>> GetRejectedAsync(
        long speakerId, int limit, CancellationToken ct = default)
    {
        // Một dòng là một CẶP. Trước đây mỗi bản thu một dòng, nên từ khi "từ chối là từ chối
        // cả cặp" thì cặp nào cũng hiện hai dòng trùng nội dung trên màn hình chờ thu lại.
        var capBiLoai = await db.Recordings.AsNoTracking()
            .Where(r => r.SpeakerId == speakerId && r.Status == RecordingStatus.Rejected)
            .GroupBy(r => r.ScriptId)
            .Select(g => new { ScriptId = g.Key, BiLoaiLuc = g.Max(r => r.RecordedAt) })
            .OrderByDescending(x => x.BiLoaiLuc)
            .Take(Math.Clamp(limit, 1, 20))
            .ToListAsync(ct);

        if (capBiLoai.Count == 0) return [];

        var maCap = capBiLoai.Select(x => x.ScriptId).ToList();

        // Kéo MỌI bản thu của các cặp đó, không riêng bản bị loại: biến thể đã thu lại rồi
        // thì không còn nợ nữa, mà điều đó chỉ thấy được khi nhìn cả lượt thu mới.
        var banThu = await db.Recordings.AsNoTracking()
            .Include(r => r.Script)
            .Include(r => r.Reviews).ThenInclude(v => v.RejectionReasons).ThenInclude(rr => rr.Reason)
            .Where(r => maCap.Contains(r.ScriptId) && r.SpeakerId == speakerId)
            .OrderByDescending(r => r.RecordedAt)
            .ToListAsync(ct);

        var theoCap = banThu.ToLookup(r => r.ScriptId);
        var ketQua = new List<RejectedPairDto>(capBiLoai.Count);

        foreach (var cap in capBiLoai)
        {
            var cua = theoCap[cap.ScriptId].ToList();
            var moiNhat = cua
                .GroupBy(r => r.SentenceVariant)
                .ToDictionary(g => g.Key, g => g.First());

            var cauVan = cua[0].Script;

            // Biến thể còn nợ: bản mới nhất của nó không phải bản đang chờ duyệt hay đã đạt.
            // Cùng luật với GET /api/speaker/scripts/next, để hai màn hình không nói khác nhau.
            var conNo = new[] { SentenceVariant.CodeSwitching, SentenceVariant.PureVietnamese }
                .Where(v => !moiNhat.TryGetValue(v, out var ban)
                            || ban.Status is not (RecordingStatus.PendingReview or RecordingStatus.Approved))
                .ToArray();

            var lyDo = cua
                .Where(r => r.Status == RecordingStatus.Rejected)
                .SelectMany(r => r.Reviews)
                .SelectMany(v => v.RejectionReasons.Select(rr => rr.Reason.Description ?? rr.Reason.ReasonCode))
                .FirstOrDefault();

            ketQua.Add(new RejectedPairDto(
                cap.ScriptId,
                cauVan.CsContent,
                ScriptPairRules.SafeStrip(cauVan.CsContent),
                cauVan.ViContent,
                ScriptPairRules.SafeStrip(cauVan.ViContent),
                lyDo,
                cap.BiLoaiLuc,
                cauVan.Status,
                cauVan.Status == ScriptStatus.Validated,
                conNo,
                await BanCuAsync(moiNhat, SentenceVariant.CodeSwitching, ct),
                await BanCuAsync(moiNhat, SentenceVariant.PureVietnamese, ct)));
        }

        return ketQua;
    }

    /// <summary>
    /// Bản thu cũ của một biến thể kèm link nghe lại. Link hỏng thì để null chứ không bỏ cả
    /// dòng: người đọc vẫn cần biết bản nào phải thu lại.
    /// </summary>
    private async Task<RejectedTakeDto?> BanCuAsync(
        Dictionary<SentenceVariant, Recording> moiNhat, SentenceVariant variant, CancellationToken ct)
    {
        if (!moiNhat.TryGetValue(variant, out var ban)) return null;

        var url = await SignAsync(ban, ct);

        return new RejectedTakeDto(
            ban.RecordingId, variant, url,
            url is null ? null : clock.GetUtcNow().AddMinutes(15));
    }

    public async Task<PagedResult<SpeakerRecordingHistoryDto>> GetRecordingHistoryAsync(
        long speakerId, SpeakerHistoryQuery query, CancellationToken ct = default)
    {
        var q = db.Recordings.AsNoTracking()
            .Include(r => r.Script)
            .Include(r => r.Task)
            .Include(r => r.Reviews).ThenInclude(v => v.RejectionReasons).ThenInclude(rr => rr.Reason)
            .Where(r => r.SpeakerId == speakerId);

        // Cùng tham số mà ReviewService và trigger trg_review_majority đọc, nên "x/3" ở đây
        // không thể lệch với số vòng thật.
        var soVongCan = await config.GetIntAsync(
            ConfigKeys.ReviewRoundsRequired, ReviewRules.DefaultRoundsRequired, ct);

        if (query.TaskId.HasValue) q = q.Where(r => r.TaskId == query.TaskId.Value);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var needle = query.Search.Trim();
            q = q.Where(r => r.RecordingId.Contains(needle)
                || r.Script.CsContent.Contains(needle)
                || r.Script.ViContent.Contains(needle));
        }

        if (query.Status.HasValue)
        {
            var wanted = query.Status.Value;
            // Lọc theo trạng thái CẶP dựa trên lần thu mới nhất của từng biến thể để không làm rơi bản anh em.
            var matchingScriptIds = db.Recordings.AsNoTracking()
                .Where(r => r.SpeakerId == speakerId)
                .GroupBy(r => new { r.ScriptId, r.SentenceVariant })
                .Select(g => new
                {
                    g.Key.ScriptId,
                    g.Key.SentenceVariant,
                    Status = g.OrderByDescending(x => x.RecordedAt).ThenByDescending(x => x.RecordingId)
                        .Select(x => x.Status).FirstOrDefault()
                });

            q = wanted switch
            {
                RecordingStatus.Rejected => q.Where(r =>
                    matchingScriptIds.Any(m => m.ScriptId == r.ScriptId && m.Status == RecordingStatus.Rejected)),
                RecordingStatus.QcFailed => q.Where(r =>
                    !matchingScriptIds.Any(m => m.ScriptId == r.ScriptId && m.Status == RecordingStatus.Rejected) &&
                    matchingScriptIds.Any(m => m.ScriptId == r.ScriptId && m.Status == RecordingStatus.QcFailed)),
                RecordingStatus.Approved => q.Where(r =>
                    matchingScriptIds.Any(m => m.ScriptId == r.ScriptId && m.SentenceVariant == SentenceVariant.CodeSwitching && m.Status == RecordingStatus.Approved) &&
                    matchingScriptIds.Any(m => m.ScriptId == r.ScriptId && m.SentenceVariant == SentenceVariant.PureVietnamese && m.Status == RecordingStatus.Approved)),
                _ => q.Where(r =>
                    !matchingScriptIds.Any(m => m.ScriptId == r.ScriptId && (m.Status == RecordingStatus.Rejected || m.Status == RecordingStatus.QcFailed)) &&
                    !(matchingScriptIds.Any(m => m.ScriptId == r.ScriptId && m.SentenceVariant == SentenceVariant.CodeSwitching && m.Status == RecordingStatus.Approved) &&
                      matchingScriptIds.Any(m => m.ScriptId == r.ScriptId && m.SentenceVariant == SentenceVariant.PureVietnamese && m.Status == RecordingStatus.Approved)))
            };
        }

        // Một dòng là MỘT CẶP bản ghi, nên phân trang theo cặp chứ không theo bản ghi:
        // gom scriptId theo mốc bản ghi mới nhất rồi mới kéo bản ghi của đúng các cặp đó.
        // (Distinct + OrderBy RecordedAt thì Postgres không nhận, nên gom bằng GroupBy/Max.)
        var sort = query.ToSort<SpeakerPairSortField>();
        int total;
        List<string> pageScripts;
        if (reads != null && InteractiveReads.OutsideTransaction(db) && sort.Field == null &&
            query.TaskId == null && query.Status == null && string.IsNullOrWhiteSpace(query.Search) &&
            query.Page > 0 && query.PageSize is > 0 and <= 100)
        {
            (pageScripts, total) = await reads.PairPageAsync(speakerId, query.Page, query.PageSize, ct);
        }
        else
        {
            total = await q.Select(r => r.ScriptId).Distinct().CountAsync(ct);

            var pairs = q
                .GroupBy(r => r.ScriptId)
                .Select(g => new { ScriptId = g.Key, Last = g.Max(r => r.RecordedAt) });


// chỉ hai cột của cặp là sắp xếp được trước khi cắt trang. Trạng thái và
            // thời lượng của cặp là thứ TÍNH RA ở dưới, nên không có trong SpeakerPairSortField.
            var orderedPairs = sort.Field switch
            {
                SpeakerPairSortField.ScriptId => sort.Descending
                    ? pairs.OrderByDescending(x => x.ScriptId)
                    : pairs.OrderBy(x => x.ScriptId),
                SpeakerPairSortField.LastRecordedAt => sort.Descending
                    ? pairs.OrderByDescending(x => x.Last)
                    : pairs.OrderBy(x => x.Last),
                _ => pairs.OrderByDescending(x => x.Last)
            };

            pageScripts = await orderedPairs
                .ThenBy(x => x.ScriptId)
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize)
                .Select(x => x.ScriptId)
                .ToListAsync(ct);
        }
        if (pageScripts.Count == 0) return new([], query.Page, query.PageSize, total);

        var rows = await q
            .Where(r => pageScripts.Contains(r.ScriptId))
            .OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId)
            .ToListAsync(ct);

        // Mỗi biến thể lấy lần thu mới nhất; link nghe cấp sau khi đã lấy đủ dòng, và mỗi
        // bản một lần gọi kho lưu trữ — bản trỏ sang kho khác thì để null chứ không làm
        // hỏng cả dòng lịch sử.
        var items = new List<SpeakerRecordingHistoryDto>(pageScripts.Count);

        // dựng dòng theo đúng thứ tự pageScripts đã cắt trang, KHÔNG theo thứ tự
        // của `rows` — `rows` xếp theo thời điểm thu, nên `?sort=scriptId` sẽ trả về thứ tự
        // khác hẳn thứ tự client yêu cầu.
        var rowsByScript = rows.ToLookup(r => r.ScriptId);

        foreach (var scriptId in pageScripts)
        {
            var pair = rowsByScript[scriptId];
            var cs = pair.Where(r => r.SentenceVariant == SentenceVariant.CodeSwitching)
                .OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId).FirstOrDefault();
            var vi = pair.Where(r => r.SentenceVariant == SentenceVariant.PureVietnamese)
                .OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId).FirstOrDefault();

            var takes = new[] { cs, vi }.OfType<Recording>().ToArray();

            items.Add(new SpeakerRecordingHistoryDto(
                scriptId,
                (cs ?? vi)?.Task?.Description,
                (cs ?? vi)!.Script.CsContent,
                ScriptPairRules.SafeStrip((cs ?? vi)!.Script.CsContent),
                (cs ?? vi)!.Script.ViContent,
                ScriptPairRules.SafeStrip((cs ?? vi)!.Script.ViContent),
                cs?.RecordingId,
                vi?.RecordingId,
                await SignAsync(cs, ct),
                await SignAsync(vi, ct),
                cs?.DurationSec ?? vi?.DurationSec ?? 0,
                ReviewRules.PairOutcome(cs?.Status, vi?.Status),
                takes.Max(r => r.RecordedAt),
                // Hiện lượt duyệt NGAY, không chờ bản ghi chốt: người đọc cần biết đã có ai
                // xem bản của mình chưa. Trước đây chỉ hiện khi đã chốt nên bản đang ở 1/3
                // trả về mảng rỗng, nhìn như chưa ai duyệt.
                //
                // Giữ đủ lượt của CẢ HAI bản, mỗi lượt kèm recordingId. Bản cũ gom theo số
                // vòng rồi lấy một dòng, nên lượt vòng 1 của bản vi bị lượt vòng 1 của bản cs
                // nuốt mất — hai bản là hai cuộc duyệt riêng, không phải một.
                [.. takes
                    .SelectMany(r => r.Reviews)
                    .OrderBy(v => v.RecordingId)
                    .ThenBy(v => v.ReviewRound)
                    .Select(v => new HistoryReviewDto(
                        v.ReviewRound, v.Decision.ToString(), ReviewDisplay.ReasonOf(v),
                        v.RecordingId, v.ReviewedAt))],
                takes.Length > 0 ? takes.Min(r => r.Reviews.Count) : 0,
                soVongCan,
                // Trạng thái RIÊNG của từng bản. Cặp gộp lấy bản chậm nhất, nên bản cs đã đạt
                // mà bản vi chưa ai duyệt thì cả dòng hiện "đang chờ" — hai trường này để màn
                // hình nói đúng "VI-EN: Đạt · VI: Chờ duyệt".
                cs?.Status,
                vi?.Status,
                cs?.QcMetrics,
                vi?.QcMetrics));
        }

        return new PagedResult<SpeakerRecordingHistoryDto>(items, query.Page, query.PageSize, total);
    }

    /// <summary>Link nghe tạm của một bản ghi; hỏng thì để null chứ không làm hỏng cả dòng lịch sử.</summary>
    private async Task<string?> SignAsync(Recording? rec, CancellationToken ct)
    {
        if (rec is null) return null;
        try
        {
            var key = storage.GetObjectKey(rec.CloudLink);
            return key is null ? null : (await storage.GetDownloadUrlAsync(key, ct)).Url;
        }
        catch { return null; }
    }

    public async Task<PagedResult<SpeakerContributionHistoryDto>> GetContributionHistoryAsync(
        long speakerId, SpeakerContributionHistoryQuery query, CancellationToken ct = default)
    {
        var q = db.Scripts.AsNoTracking()
            .Include(s => s.Words)
            .Include(s => s.Reviews).ThenInclude(r => r.ErrorReason)
            .Include(s => s.Reviews).ThenInclude(r => r.User)
            .Where(s => s.CreatedBy == speakerId);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var needle = query.Search.Trim();
            q = q.Where(s => s.ScriptId.Contains(needle)
                || s.CsContent.Contains(needle)
                || s.ViContent.Contains(needle));
        }

        // Lọc theo tên category tiếng Việt của FE (giữ tương thích mock).
        var domain = ParseCategory(query.Category);
        if (domain is not null) q = q.Where(s => s.Domain == domain);

        var total = await q.CountAsync(ct);

        if (total == 0) return new([], query.Page, query.PageSize, 0);
        var sort = query.ToSort<ScriptSortField>();

        // cùng bộ cột với GET /api/scripts vì hai danh sách này đọc cùng bảng.
        var ordered = sort.Field switch
        {
            ScriptSortField.ScriptId => sort.Descending
                ? q.OrderByDescending(s => s.ScriptId)
                : q.OrderBy(s => s.ScriptId),
            ScriptSortField.CreatedAt => sort.Descending
                ? q.OrderByDescending(s => s.CreatedAt)
                : q.OrderBy(s => s.CreatedAt),
            ScriptSortField.Domain => sort.Descending
                ? q.OrderByDescending(s => s.Domain)
                : q.OrderBy(s => s.Domain),
            ScriptSortField.Status => sort.Descending
                ? q.OrderByDescending(s => s.Status)
                : q.OrderBy(s => s.Status),
            _ => q.OrderByDescending(s => s.CreatedAt)
        };

        var rows = await ordered
            .ThenBy(s => s.ScriptId)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);

        var items = rows.Select(s => new SpeakerContributionHistoryDto(
            s.ScriptId,
            DomainName(s.Domain),
            s.CsContent,
            ScriptPairRules.SafeStrip(s.CsContent),
            s.ViContent,
            ScriptPairRules.SafeStrip(s.ViContent),
            [.. s.Words.OrderBy(w => w.WordPosition).Select(w => new AlignmentItem
            {
                Source = w.EnWord,
                SourceLang = "en",
                Target = w.ViWord,
                TargetLang = "vi",
                Relation = w.Relation == ScriptWordRelation.ProperNoun ? "proper_noun" : "semantic_equivalent"
            })],
            s.CreatedAt,
            s.Status,
            // Một câu chỉ một lượt duyệt. Vài câu cũ còn hai lượt từ trước khi siết luật,
            // nên lấy lượt mới nhất thay vì giả định chỉ có một dòng.
            s.Reviews
                .OrderByDescending(r => r.ReviewedAt)
                .ThenByDescending(r => r.ScriptReviewId)
                .Select(r => new ContributionReviewDto(
                    r.ScriptReviewId, r.Action.ToString(), r.UserId, r.User.FullName,
                    r.ErrorReason?.ReasonCode, r.ErrorReason?.Description,
                    r.Comment, r.ReviewedAt))
                .FirstOrDefault())).ToList();

        return new PagedResult<SpeakerContributionHistoryDto>(items, query.Page, query.PageSize, total);
    }

    public async Task<SpeakerStatsDto> GetStatsAsync(long speakerId, CancellationToken ct = default)
    {
        int approved, rejected, pending, qcFailed;
        if (reads != null && InteractiveReads.OutsideTransaction(db))
        {
            (_, approved, rejected, pending, qcFailed) = await reads.TotalsAsync(speakerId, ct);
        }
        else
        {
            var recordings = await db.Recordings.AsNoTracking()
                .Where(r => r.SpeakerId == speakerId)
                .GroupBy(r => r.Status)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct);

            var byRecordingStatus = recordings.ToDictionary(x => x.Key, x => x.Count);
            approved = byRecordingStatus.GetValueOrDefault(RecordingStatus.Approved);
            rejected = byRecordingStatus.GetValueOrDefault(RecordingStatus.Rejected);
            pending = byRecordingStatus.GetValueOrDefault(RecordingStatus.PendingReview);
            qcFailed = byRecordingStatus.GetValueOrDefault(RecordingStatus.QcFailed);
        }

        // Câu do chính người đọc nộp: cùng cách gom theo trạng thái như bản ghi.
        var scripts = await db.Scripts.AsNoTracking()
            .Where(s => s.CreatedBy == speakerId)
            .GroupBy(s => s.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var byScriptStatus = scripts.ToDictionary(x => x.Key, x => x.Count);
        var validated = byScriptStatus.GetValueOrDefault(ScriptStatus.Validated);
        var scriptsRejected = byScriptStatus.GetValueOrDefault(ScriptStatus.Rejected)
            + byScriptStatus.GetValueOrDefault(ScriptStatus.Deactivated);
        var scriptsPending = byScriptStatus.GetValueOrDefault(ScriptStatus.PendingValidation);

        return new SpeakerStatsDto(
            new RecordingStats(approved + rejected + pending + qcFailed, approved, rejected, pending, qcFailed),
            new ContributionStats(
                validated + scriptsRejected + scriptsPending, validated, scriptsRejected, scriptsPending));
    }

    // ----------------------------------------------------------------- nội bộ

    private async Task<SpeakerRoundDto?> BuildRoundAsync(
        long waveId, long speakerId, CancellationToken ct)
    {
        var wave = await db.Waves.AsNoTracking()
            .FirstOrDefaultAsync(c => c.WaveId == waveId, ct);

        if (wave is null) return null;

        var today = VietnamTime.Today(clock.GetUtcNow());
        var taskDates = await db.WorkTasks.AsNoTracking()
            .Where(t => t.WaveId == waveId && t.TaskType == TaskType.Recording)
            .Select(t => new { t.StartDate, t.Deadline })
            .ToListAsync(ct);
        var startDate = taskDates.Where(t => t.StartDate.HasValue).Select(t => t.StartDate).Min();
        var endDate = taskDates.Where(t => t.Deadline.HasValue)
            .Select(t => (DateOnly?)VietnamTime.Today(t.Deadline!.Value))
            .Max();

        var speakerCounts = await db.Recordings.AsNoTracking()
            .Where(r => r.SpeakerId == speakerId)
            .Where(r => r.Task != null && r.Task.WaveId == waveId)
            .GroupBy(r => r.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var byStatus = speakerCounts.ToDictionary(x => x.Key, x => x.Count);
        var approved = byStatus.GetValueOrDefault(RecordingStatus.Approved);
        var rejected = byStatus.GetValueOrDefault(RecordingStatus.Rejected);
        var pending = byStatus.GetValueOrDefault(RecordingStatus.PendingReview);
        var submitted = approved + rejected + pending;

        var speakersInWave = await db.Recordings.AsNoTracking()
            .Where(r => r.Task != null && r.Task.WaveId == waveId)
            .Select(r => r.SpeakerId)
            .Distinct()
            .CountAsync(ct);

        var registered = await db.WaveRegistrations.AsNoTracking()
            .Where(r => r.WaveId == waveId)
            .Select(r => r.SpeakerId)
            .Distinct()
            .CountAsync(ct);

        var isRegistered = await db.WaveRegistrations.AsNoTracking()
            .AnyAsync(r => r.WaveId == waveId && r.SpeakerId == speakerId, ct);

        var topic = await DominantTopicAsync(waveId, ct);

        // Trang chủ hiện tiến độ của chính người đọc, nên chỉ tiêu cũng phải là quota cá nhân.
        var target = (await PersonalTargetsAsync(waveId, ct)).GetValueOrDefault(speakerId);

        return new SpeakerRoundDto(
            wave.WaveId,
            wave.WaveName,
            topic,
            wave.Status,
            startDate,
            endDate,
            endDate.HasValue ? HumanizeDays((endDate.Value.ToDateTime(TimeOnly.MinValue) - today.ToDateTime(TimeOnly.MinValue)).Days) : null,
            Math.Max(speakersInWave, registered),
            target,
            submitted,
            approved,
            pending,
            isRegistered);
    }

    /// <summary>
    /// Chỉ tiêu riêng của từng người trong đợt: cộng quota trên các lượt giao task thu âm
    /// còn hiệu lực. Dùng đúng quy tắc của API tiến độ Speaker — lượt giao cũ chưa có quota
    /// thì chia theo vị trí trong danh sách người nhận (sắp theo tên) để hai màn hình khớp nhau.
    /// </summary>
    private async Task<Dictionary<long, int>> PersonalTargetsAsync(
        long waveId, CancellationToken ct)
    {
        var assignments = await db.TaskAssignments.AsNoTracking()
            .Where(a => a.AssignmentStatus != AssignmentStatus.Reassigned && a.AssignmentStatus != AssignmentStatus.Cancelled)
            .Where(a => a.Task.Status != WorkTaskStatus.Cancelled)
            .Where(a => a.Task.WaveId == waveId && a.Task.TaskType == TaskType.Recording)
            .Select(a => new
            {
                a.UserId,
                a.TargetQty,
                TaskTargetQty = a.Task.TargetQty,
                Assignees = a.Task.Assignments
                    .Where(x => x.AssignmentStatus != AssignmentStatus.Reassigned && x.AssignmentStatus != AssignmentStatus.Cancelled)
                    .OrderBy(x => x.User.FullName)
                    .ThenBy(x => x.UserId)
                    .Select(x => new { x.UserId, x.TargetQty })
                    .ToList()
            })
            .ToListAsync(ct);

        return assignments
            .GroupBy(a => a.UserId)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(a => a.TargetQty ?? TaskService.SplitQuotaAt(
                    a.TaskTargetQty,
                    a.Assignees.Count,
                    a.Assignees.FindIndex(x => x.UserId == g.Key))));
    }

    private async Task<string?> DominantTopicAsync(long waveId, CancellationToken ct)
    {
        var top = await db.TaskScripts.AsNoTracking()
            .Where(ts => ts.Task.WaveId == waveId)
            .GroupBy(ts => ts.Script.Domain)
            .Select(g => new { Domain = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .FirstOrDefaultAsync(ct);

        return top is null ? null : DomainName(top.Domain);
    }

    private static string DomainName(string domain) => domain switch
    {
        "ItTechnology" => "Công nghệ thông tin",
        "Education" => "Giáo dục",
        "DailyLife" => "Hội thoại hàng ngày",
        // Chủ đề tự tạo: dùng code làm nhãn cho tới khi FE đọc tên từ /api/config/topics.
        _ => domain,
    };

    private static string? ParseCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return null;
        var c = category.Trim().ToLowerInvariant();
        if (c.Contains("công nghệ") || c.Contains("information") || c.Contains("it")) return "ItTechnology";
        if (c.Contains("giáo dục") || c.Contains("education")) return "Education";
        if (c.Contains("hàng ngày") || c.Contains("daily") || c.Contains("hội thoại")) return "DailyLife";
        return null;
    }

    private static string HumanizeDays(int days) => days switch
    {
        < 0 => "Đã kết thúc",
        0 => "Hôm nay",
        1 => "1 ngày",
        _ => $"{days} ngày",
    };
}
