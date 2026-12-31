using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Tests.Services;

/// <summary>
/// Gán nhãn bằng luật khi chưa cấu hình LLM. Từ chung của hai câu làm mốc, đoạn giữa hai
/// mốc là nghĩa; câu Việt ngắn hơn để trống chứ không bịa nghĩa.
/// </summary>
[Trait("Category", "Unit")]
public sealed class RuleBasedLabelerTests
{
    [Theory]
    [InlineData("Hôm nay tôi muốn stay up late.", "Hôm nay tôi muốn thức khuya.", 3)]
    [InlineData("Tôi sẽ hang out with friends vào tối nay.", "Tôi sẽ đi chơi với bạn bè vào tối nay.", 4)]
    [InlineData("Tôi muốn video call cho mẹ.", "Tôi muốn gọi video cho mẹ.", 2)]
    [InlineData("Mình sẽ do yoga vào sáng mai.", "Mình sẽ tập yoga vào sáng mai.", 2)]
    [InlineData("Cuối tuần tôi muốn grow strawberries.", "Cuối tuần tôi muốn trồng dâu tây.", 2)]
    [InlineData("Mọi người thấy pack lunch mang lại lợi ích.", "Mọi người thấy mang theo cơm trưa mang lại lợi ích.", 2)]
    public void GanNhan_NhanDuMoiTuTrongCumTiengAnh(string codeSwitch, string vietnamese, int englishWordCount)
    {
        var result = RuleBasedLabeler.Label(codeSwitch, vietnamese);

        Assert.Equal(englishWordCount, CodeSwitchText.CountEnglishWords(result.CsTagged));
    }

    [Fact]
    public void GanNhan_CauKhongDau_VanNhanRaTiengViet()
    {
        var result = RuleBasedLabeler.Label(
            "Em nho upload tai lieu truoc deadline nhe.",
            "Em nhớ đăng tài liệu trước hạn chót nhé.");

        Assert.Equal(
            "[vi]Em nho [en]upload [vi]tai lieu truoc [en]deadline [vi]nhe.",
            result.CsTagged);

        // Câu trộn không dấu vẫn khớp câu thuần Việt có dấu sau khi bỏ dấu.
        Assert.Null(result.SemanticWarning);
    }

    [Fact]
    public void GanNhan_MocCanChinhKhongDau_VanCanDuocNghia()
    {
        var result = RuleBasedLabeler.Label(
            "Em upload file thanh cong.",
            "Em tải tệp thành công.");

        Assert.Collection(
            result.Alignment,
            upload =>
            {
                Assert.Equal("upload", upload.Source);
                Assert.Equal("tải", upload.Target);
            },
            file =>
            {
                Assert.Equal("file", file.Source);
                Assert.Equal("tệp", file.Target);
            });
    }

    [Fact]
    public void GanNhan_TuAnhTrungAmTietViet_KhongBiNhanSai()
    {
        var result = RuleBasedLabeler.Label(
            "The deadline la ngay mai.",
            "Hạn chót là ngày mai.");

        Assert.Equal("[en]The deadline [vi]la ngay mai.", result.CsTagged);
    }

    [Fact]
    public void GanNhan_NghiaNamGiuaHaiTuChung_CoTheNhieuTu()
    {
        var result = RuleBasedLabeler.Label(
            "Em nên scan tài liệu này rồi gửi qua email cho tôi.",
            "Em nên quét tài liệu này rồi gửi qua thư điện tử cho tôi.");

        Assert.Equal(
            "[vi]Em nên [en]scan [vi]tài liệu này rồi gửi qua [en]email [vi]cho tôi.",
            result.CsTagged);

        Assert.Collection(
            result.Alignment,
            word =>
            {
                Assert.Equal("scan", word.Source);
                Assert.Equal("quét", word.Target);
            },
            word =>
            {
                Assert.Equal("email", word.Source);
                Assert.Equal("thư điện tử", word.Target);
            });

        // Nghĩa nhiều từ nằm trong câu thuần Việt nên không bị báo lệch.
        Assert.Null(result.SemanticWarning);
    }

    [Fact]
    public void GanNhan_TuVietTrongCsKhacCauThuanViet_CoCanhBao()
    {
        var result = RuleBasedLabeler.Label(
            "Em nên scan hồ sơ này.",
            "Em nên quét tài liệu này.");

        Assert.NotNull(result.SemanticWarning);
        Assert.Contains("hồ", result.SemanticWarning);
        Assert.Contains("sơ", result.SemanticWarning);
    }

    [Fact]
    public void GanNhan_NghiaDaiKhongLamLechTuPhiaSau()
    {
        var result = RuleBasedLabeler.Label(
            "Em gửi email và file cho tôi.",
            "Em gửi thư điện tử và tệp cho tôi.");

        Assert.Collection(
            result.Alignment,
            word =>
            {
                Assert.Equal("email", word.Source);
                Assert.Equal("thư điện tử", word.Target);
            },
            word =>
            {
                Assert.Equal("file", word.Source);
                Assert.Equal("tệp", word.Target);
            });
    }

    [Fact]
    public void GanNhan_TuGiongNhauOHaiCau_LayChinhTuDo()
    {
        var result = RuleBasedLabeler.Label(
            "Mình dùng file này.",
            "Mình dùng file này.");

        Assert.Equal("[vi]Mình dùng [en]file [vi]này.", result.CsTagged);

        var word = Assert.Single(result.Alignment);
        Assert.Equal("file", word.Source);
        Assert.Equal("file", word.Target);
    }

    [Fact]
    public void GanNhan_DoanVietNganHon_VanLayTuDauTienConLai()
    {
        var result = RuleBasedLabeler.Label(
            "Em scan rất lẹ.",
            "Em quét nhanh.");

        var word = Assert.Single(result.Alignment);
        Assert.Equal("scan", word.Source);
        Assert.Equal("quét", word.Target);
    }

    [Fact]
    public void GanNhan_DoanVietDoiTruocTuTiengAnh_VanLayDungTu()
    {
        var result = RuleBasedLabeler.Label(
            "Em scan tài liệu này.",
            "Mình quét tài liệu này.");

        var word = Assert.Single(result.Alignment);
        Assert.Equal("scan", word.Source);
        Assert.Equal("quét", word.Target);
    }

    [Fact]
    public void GanNhan_HaiTuLienNhau_MoiTuMotDong()
    {
        var result = RuleBasedLabeler.Label(
            "Em nên scan file này.",
            "Em nên quét tệp này.");

        Assert.Equal("[vi]Em nên [en]scan file [vi]này.", result.CsTagged);
        Assert.Collection(
            result.Alignment,
            word =>
            {
                Assert.Equal("scan", word.Source);
                Assert.Equal("quét", word.Target);
            },
            word =>
            {
                Assert.Equal("file", word.Source);
                Assert.Equal("tệp", word.Target);
            });
    }

    [Fact]
    public void GanNhan_GiuNguyenKhoangTrangVaDauCau()
    {
        var result = RuleBasedLabeler.Label(
            "Em  nên scan, tài liệu này!",
            "Em nên quét, tài liệu này!");

        Assert.Equal("[vi]Em  nên [en]scan, [vi]tài liệu này!", result.CsTagged);
    }

    [Fact]
    public void GanNhan_CauVietNganHon_NghiaDeTrong()
    {
        var result = RuleBasedLabeler.Label("Em nên scan.", "Em nên.");

        Assert.Equal("[vi]Em nên [en]scan.", result.CsTagged);

        var word = Assert.Single(result.Alignment);
        Assert.Equal("scan", word.Source);
        Assert.Equal(string.Empty, word.Target);
    }

    [Fact]
    public void GanNhan_CauDaCoNhan_TuChoi()
    {
        var ex = Assert.Throws<UnprocessableException>(() =>
            RuleBasedLabeler.Label("[vi]Em nên scan.", "Em nên quét."));

        Assert.Equal("invalid_text_format", ex.Code);
    }

    [Fact]
    public void GanNhan_CauCoNgoacVuong_TraLoiNghiepVuKhongNemFormatException()
    {
        var ex = Assert.Throws<UnprocessableException>(() =>
            RuleBasedLabeler.Label("Em dùng [PDF] để scan.", "Em dùng PDF để quét."));

        Assert.Equal("invalid_text_format", ex.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepeatedEnglishWordUsesFirstMeaningAndOriginalPosition(bool expanded)
    {
        List<AlignmentItem> input = [new() { Source = "scan", Target = "quét" }];
        if (expanded) input.Add(new() { Source = "SCAN", Target = "khác" });
        input.Add(new() { Source = "file", Target = "tệp" });
        var words = ScriptPairRules.BuildWords(input, "[en]scan [vi]rồi [en]SCAN file");
        Assert.Equal(new short[] { 1, 2, 3 }, words.Select(w => w.WordPosition));
        Assert.Equal("quét", words[0].ViWord);
        Assert.Equal(words[0].ViWord, words[1].ViWord);
        Assert.Equal(2, ScriptPairRules.ToAlignment(words).Count);
    }

    [Fact]
    public void BuildWords_NghiaTrong_BiTuChoiMacDinh()
    {
        var alignment = new List<AlignmentItem> { new() { Source = "scan", Target = string.Empty } };

        var ex = Assert.Throws<UnprocessableException>(() =>
            ScriptPairRules.BuildWords(alignment, "[en]scan"));

        Assert.Equal("alignment_word_missing", ex.Code);
    }

    [Fact]
    public void BuildWords_NghiaTrong_ChoPhepKhiImportBangLuat()
    {
        var alignment = new List<AlignmentItem> { new() { Source = "scan", Target = string.Empty } };

        var words = ScriptPairRules.BuildWords(alignment, "[en]scan", allowEmptyTargets: true);

        var word = Assert.Single(words);
        Assert.Equal("scan", word.EnWord);
        Assert.Equal(string.Empty, word.ViWord);
    }

    [Fact]
    public void GanNhan_TuVietKhongDauKhongCoTrongCauDich_KhongTuDongGanEn()
    {
        var result = RuleBasedLabeler.Label(
            "trang sinh đang chia se tài liệu rồi scan file.",
            "Màn hình tạo ra tài liệu rồi quét tệp.");

        Assert.Equal("[vi]trang sinh đang chia se tài liệu rồi [en]scan file.", result.CsTagged);
        Assert.True(result.HasUncertainLanguage);
    }

    [Fact]
    public void GanNhan_TenRiengVaMaPhong_KeThuaNgonNguXungQuanh()
    {
        var result = RuleBasedLabeler.Label(
            "Mình họp với Singapore ở phòng A501 và dùng API.",
            "Mình họp với Singapore ở phòng A501 và dùng API.");

        Assert.Equal("[vi]Mình họp với Singapore ở phòng A501 và dùng API.", result.CsTagged);
        Assert.True(result.HasUncertainLanguage);
    }

    [Fact]
    public void LlmLanguagePolicy_TuChoiGanEnChoTenRiengVaMa()
    {
        Assert.False(RuleBasedLabeler.LlmRespectsLanguagePolicy(
            "Mình họp với Singapore ở phòng A501.",
            "Mình họp với Singapore ở phòng A501.",
            "[vi]Mình họp với [en]Singapore [vi]ở phòng [en]A501."));
    }

    [Fact]
    public void GanNhan_VietTatKhongDau_CanLLMKiemTra()
    {
        var result = RuleBasedLabeler.Label("Mình ko rảnh.", string.Empty);

        Assert.Equal("[vi]Mình ko rảnh.", result.CsTagged);
        Assert.True(result.HasUncertainLanguage);
    }

    [Fact]
    public void GanNhan_TuDaHoc_KhongConChacChan()
    {
        var learned = new Dictionary<string, LearnedWordRole>(StringComparer.OrdinalIgnoreCase)
        {
            ["ko"] = LearnedWordRole.Vietnamese,
            ["scan"] = LearnedWordRole.English
        };

        var result = RuleBasedLabeler.Label("Mình ko scan.", string.Empty, learned);

        Assert.Equal("[vi]Mình ko [en]scan.", result.CsTagged);
        Assert.False(result.HasUncertainLanguage);
    }

    [Fact]
    public void GanNhan_TenRiengDauCauTrongCauViet_DuocDuaRaKiemTra()
    {
        Assert.True(RuleBasedLabeler.Label("My vừa đi học về.", string.Empty).HasUncertainLanguage);

        var learned = new Dictionary<string, LearnedWordRole>(StringComparer.OrdinalIgnoreCase)
        {
            ["my"] = LearnedWordRole.Name
        };

        Assert.False(RuleBasedLabeler.Label("My vừa đi học về.", string.Empty, learned)
            .HasUncertainLanguage);
    }

    [Fact]
    public void LlmWordVotes_TachDuocTiengVietTiengAnhVaTenRieng()
    {
        var votes = RuleBasedLabeler.LlmWordVotes(
            "Mình ko scan My.",
            "[vi]Mình [vi]ko [en]scan [vi]My.",
            [
                new AlignmentItem { Source = "scan", Target = "quét", Relation = "semantic_equivalent" },
                new AlignmentItem { Source = "My", Target = "My", Relation = "proper_noun" }
            ]);

        Assert.Contains(votes, vote => vote.Word == "ko" && vote.Role == LearnedWordRole.Vietnamese);
        Assert.Contains(votes, vote => vote.Word == "scan" && vote.Role == LearnedWordRole.English);
        Assert.Contains(votes, vote =>
            string.Equals(vote.Word, "my", StringComparison.OrdinalIgnoreCase) &&
            vote.Role == LearnedWordRole.Name);
        Assert.DoesNotContain(votes, vote => vote.Word == "Mình");
    }

    [Fact]
    public void LlmWordVotes_BoQuaTuDienVaNhanMauThuan()
    {
        Assert.Empty(RuleBasedLabeler.LlmWordVotes("ban", "[en]ban", []));
        Assert.Empty(RuleBasedLabeler.LlmWordVotes("ko ko", "[vi]ko [en]ko", []));
    }
}
