using System.ComponentModel.DataAnnotations;
using CodeSwitchLabel.Repositories.Enums;

namespace CodeSwitchLabel.Services.Dtos;

public record UserListItemDto(
    long UserId,
    string FullName,
    string Email,
    string? Phone,
    RoleName Role,
    UserStatus Status,
    DateTimeOffset CreatedAt);

public record SpeakerProfileDto(
    short? BirthYear,
    string? BirthPlace,
    string? Province,
    SpeakerRegion? Region,
    decimal? EnglishLevel,
    Occupation? Occupation,
    Gender? Gender,
    string? Major);

/// <summary>Một dòng trong bảng Speaker của Admin. ApprovedPairs đếm cặp đủ cả bản CS và VI đã duyệt.</summary>
public record SpeakerListItemDto(
    long UserId,
    string FullName,
    string Email,
    Gender? Gender,
    UserStatus Status,
    int ApprovedPairs);

public record SpeakerSearchRequest : PageRequest
{
    /// <summary>Chỉ lấy Speaker có ít nhất một cặp đã duyệt trong chiến dịch này.</summary>
    public long? WaveId { get; init; }

    /// <summary>Tìm theo họ tên hoặc email.</summary>
    public string? Keyword { get; init; }
}

/// <summary>Task đang chạy mà người dùng này là người nhận.</summary>
public record UserTaskDto(long TaskId, TaskType TaskType, string? Description, WorkTaskStatus Status);

/// <param name="SpeakerProfile">Chỉ có với tài khoản từng là người đọc.</param>
/// <param name="ActiveTasks">Task chưa xong mà người này đang nhận — cần giao lại trước khi đổi vai.</param>
public record UserDetailDto(
    long UserId,
    string FullName,
    string Email,
    string? Phone,
    RoleName Role,
    UserStatus Status,
    DateTimeOffset CreatedAt,
    SpeakerProfileDto? SpeakerProfile,
    IReadOnlyList<UserTaskDto> ActiveTasks);

/// <param name="TemporaryPassword">
/// Mật khẩu tạm, CHỈ trả đúng lần này — database chỉ lưu bản băm. Admin chuyển cho người dùng,
/// người dùng đổi lại bằng PUT /api/me/password.
/// </param>
public record CreateUserResult(UserDetailDto User, string TemporaryPassword);

public record ResetPasswordResult(long UserId, string TemporaryPassword);

public record AssignableUserDto(
    long UserId,
    string FullName,
    string Email,
    string? Phone,
    RoleName Role,
    int ActiveTasks,
    int TotalTarget,
    decimal? ApprovalRatePct,
    int OverdueTasks,
    int ActiveVideoCount = 0, long ReviewedCount=0, long ApprovedCount=0,
    int Doing = 0, int Waiting = 0);

public record PersonTaskDto(long TaskId, string TaskName, TaskType TaskType, int Stage,
    DateTimeOffset? Deadline, int Done, int Target, bool Report, string State);

public record TaskPersonDto(long UserId, string FullName, RoleName Role, int Doing, int Waiting,
    long ReviewedCount, long ApprovedCount, decimal? ApprovalRatePct, IReadOnlyList<PersonTaskDto> Tasks);

public record UserSearchRequest : PageRequest
{
    protected override int MaxPageSize => 200;
    public RoleName? Role { get; init; }
    public UserStatus? Status { get; init; }

    /// <summary>Tìm theo họ tên hoặc email.</summary>
    public string? Keyword { get; init; }
}

public record CreateUserRequest
{
    [Required(ErrorMessage = "Phải nhập họ tên.")]
    [StringLength(255)]
    public string FullName { get; init; } = string.Empty;

    [Required(ErrorMessage = "Phải nhập email.")]
    [EmailAddress(ErrorMessage = "Email không đúng định dạng.")]
    [StringLength(255)]
    public string Email { get; init; } = string.Empty;

    [StringLength(32)]
    public string? Phone { get; init; }

    [Required(ErrorMessage = "Phải chọn vai: Speaker, Reviewer, TaskManager hoặc Admin.")]
    public RoleName? Role { get; init; }
}

/// <summary>Trường nào để trống thì giữ nguyên.</summary>
public record UpdateUserRequest
{
    [StringLength(255, MinimumLength = 1)]
    public string? FullName { get; init; }

    [StringLength(32)]
    public string? Phone { get; init; }
}

public record ChangeRoleRequest
{
    [Required(ErrorMessage = "Phải chọn vai mới.")]
    public RoleName? Role { get; init; }
}

/// <summary>
/// Đặt lại toàn bộ chủ đề một Reviewer đủ trình độ duyệt. Gửi danh sách rỗng để thu hết chủ đề.
/// </summary>
public record SetDomainsRequest
{
    public List<string> Domains { get; init; } = [];
}

public record ChangePasswordRequest
{
    [Required(ErrorMessage = "Phải nhập mật khẩu hiện tại.")]
    public string CurrentPassword { get; init; } = string.Empty;

    /// <summary>Tối thiểu 8 ký tự — đề xuất của nhóm backend, đề tài không quy định.</summary>
    [Required(ErrorMessage = "Phải nhập mật khẩu mới.")]
    [StringLength(128, MinimumLength = 8, ErrorMessage = "Mật khẩu mới phải từ 8 đến 128 ký tự.")]
    public string NewPassword { get; init; } = string.Empty;
}

/// <summary>Giới hạn lấy đúng theo ràng buộc CHECK của bảng speaker_profile.</summary>
public record UpdateSpeakerProfileRequest
{
    [Range(1900, 2100, ErrorMessage = "Năm sinh phải từ 1900 đến 2100.")]
    public short? BirthYear { get; init; }

    [StringLength(100)]
    public string? BirthPlace { get; init; }

    [StringLength(100)]
    public string? Province { get; init; }

    /// <summary>Vùng miền giọng nói. Để trống nghĩa là chưa cập nhật, không phải sai.</summary>
    public SpeakerRegion? Region { get; init; }

    /// <summary>Điểm IELTS quy đổi, từ 0.0 đến 9.0.</summary>
    [Range(typeof(decimal), "0.0", "9.0", ErrorMessage = "Trình độ tiếng Anh phải từ 0.0 đến 9.0 (thang IELTS).")]
    public decimal? EnglishLevel { get; init; }

    public Occupation? Occupation { get; init; }

    public Gender? Gender { get; init; }

    [StringLength(100)]
    public string? Major { get; init; }
}
