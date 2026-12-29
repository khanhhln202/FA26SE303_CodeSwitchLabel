using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Services.Audio;

public record AsrProvider(string? Host, string Model, bool KeyPresent, string? ConfigurationIssue)
{
    internal static AsrProvider Describe(AsrOptions options)
    {
        Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var uri);
        var key = !string.IsNullOrWhiteSpace(options.ApiKey);
        var issue = string.IsNullOrWhiteSpace(options.Endpoint) ? "missing_endpoint"
            : uri?.Scheme is not ("http" or "https") ? "invalid_endpoint"
            : string.IsNullOrWhiteSpace(options.Model) ? "missing_model"
            : uri.Host == "openrouter.ai" && !key ? "missing_api_key" : null;
        return new(uri?.Host, options.Model, key, issue);
    }
}

public record AsrRun(DateTimeOffset CompletedUtc, string Workflow, string Route,
    string? FallbackReason, string? Failure);

public record AsrSnapshot(AsrProvider Primary, AsrProvider? Fallback, AsrRun[] Recent);

/// <summary>Process-local history. Never retain request data, provider bodies or exception messages.</summary>
public sealed class AsrDiagnostics(IOptions<AsrOptions> options, TimeProvider clock)
{
    private readonly Queue<AsrRun> recent = new();

    public AsrSnapshot Snapshot()
    {
        var config = options.Value;
        lock (recent)
            return new(AsrProvider.Describe(config),
                config.Fallback is { } fallback ? AsrProvider.Describe(fallback) : null,
                recent.Reverse().ToArray());
    }

    internal static string Reason(Exception error) => error switch
    {
        UnprocessableException { Code: "asr_failed" } => error.Data[nameof(AsrDiagnostics)] switch
        {
            int status => $"http_{status}",
            "timeout" => "timeout",
            "network" => "network",
            _ => "asr_failed"
        },
        UnprocessableException { Code: "asr_not_configured" } => "asr_not_configured",
        UnprocessableException { Code: "asr_parse_error" } => "asr_parse_error",
        UnprocessableException { Code: "asr_rate_limited" } => "asr_rate_limited",
        UnprocessableException { Code: "asr_empty_audio" } => "asr_empty_audio",
        OperationCanceledException => "cancelled",
        _ => "unexpected_error"
    };

    internal void Record(string workflow, string? fallbackReason, Exception? error)
    {
        lock (recent)
        {
            if (recent.Count >= 20) recent.Dequeue();
            recent.Enqueue(new(clock.GetUtcNow(), workflow, fallbackReason == null ? "primary" : "fallback",
                fallbackReason, error == null ? null : Reason(error)));
        }
    }
}
