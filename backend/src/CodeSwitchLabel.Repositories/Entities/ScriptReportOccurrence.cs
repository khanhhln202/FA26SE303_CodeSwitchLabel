namespace CodeSwitchLabel.Repositories.Entities;

public class ScriptReportOccurrence
{
    public long ProposalId { get; set; }
    public long TaskScriptId { get; set; }
    public long RootTaskId { get; set; }
    public long SpeakerId { get; set; }
    public short ErrorReasonId { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public ScriptErrorReason ErrorReason { get; set; } = null!;
}
