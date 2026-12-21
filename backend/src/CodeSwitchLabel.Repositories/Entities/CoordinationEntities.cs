using System.ComponentModel.DataAnnotations.Schema;

namespace CodeSwitchLabel.Repositories.Entities;

[Table("task_rework")]
public class TaskRework
{
    public long Id { get; set; }
    public long RootTaskId { get; set; }
    public long? RootTaskScriptId { get; set; }
    public long? FromUserId { get; set; }
    public required string Reason { get; set; }
    public int Qty { get; set; }
    public long? ChildTaskId { get; set; }
    public string State { get; set; } = "Waiting";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

[Table("task_coordination_event")]
public class CoordinationEvent
{
    public long Id { get; set; }
    public long TaskId { get; set; }
    public long? ActorId { get; set; }
    public required string Action { get; set; }
    public required string RequestId { get; set; }
    public required string PayloadHash { get; set; }
    [Column(TypeName = "jsonb")]
    public required string Result { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
