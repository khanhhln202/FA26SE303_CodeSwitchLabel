namespace CodeSwitchLabel.Services.Options;

/// <summary>
/// Danh sách endpoint OpenAI-compatible cho bước gán nhãn hoặc đối chiếu [vi]/[en].
/// Khi không cấu hình mô hình gán nhãn, quy trình có thể dùng luật thay thế.
/// </summary>
public class LlmOptions
{
    public const string SectionName = "Llm";
    public const string CrossCheckSectionName = "LlmCrossCheck";

    /// <summary>Base URL, ví dụ <c>https://api.openai.com/v1</c> hoặc <c>http://localhost:11434/v1</c>.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>Không bắt buộc — endpoint nội bộ thường không cần khoá.</summary>
    public string ApiKey { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = 60;

    public List<LlmFallbackOptions> Fallbacks { get; set; } = [];

    public IEnumerable<LlmTarget> Targets(string stage)
    {
        var priority = 1;
        if (HasEndpoint(Endpoint) && !string.IsNullOrWhiteSpace(Model))
            yield return new(stage, priority++, "primary", Endpoint.Trim(), Model.Trim(), ApiKey, TimeoutSeconds);

        foreach (var fallback in Fallbacks)
            yield return new(stage, priority++, fallback.Name.Trim(), fallback.Endpoint.Trim(),
                fallback.Model.Trim(), fallback.ApiKey, fallback.TimeoutSeconds ?? TimeoutSeconds);
    }

    public bool HasValidFallbacks() =>
        Fallbacks.All(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Name) &&
            !entry.Name.Trim().Equals("primary", StringComparison.OrdinalIgnoreCase) &&
            HasEndpoint(entry.Endpoint) && !string.IsNullOrWhiteSpace(entry.Model) &&
            (entry.TimeoutSeconds is null or > 0)) &&
        Fallbacks.Select(entry => entry.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Fallbacks.Count;

    private static bool HasEndpoint(string endpoint) =>
        Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0;
}

public sealed class LlmFallbackOptions
{
    public string Name { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public int? TimeoutSeconds { get; set; }
}

public sealed class LlmTarget(string stage, int priority, string name, string endpoint, string model,
    string apiKey, int timeoutSeconds)
{
    public Guid ConfigId { get; init; }
    public string Stage { get; } = stage;
    public int Priority { get; } = priority;
    public string Name { get; } = name;
    public string Endpoint { get; } = endpoint;
    public string Model { get; } = model;
    public string ApiKey { get; } = apiKey;
    public int TimeoutSeconds { get; } = Math.Max(1, timeoutSeconds);
}
