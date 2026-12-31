# Sample UI audit for backend work

Scope at commit 64ab3a9. All 18 routed sample paths in [the route table](../FRONTEND/src/routes/index.jsx) are covered below. This is a static contract review. It compares sample actions, service calls, controller permissions, DTOs and business rules. It does not establish that the running API or deployed database passes these flows. Paths below omit /api.

## Changes to prioritize

### 1. Decide how to close a task below quota

[The coordination sample](../FRONTEND/src/pages/TaskManagerTemplate/TaskManagerCoordinationSample/stageLogic.js) explicitly closes Reserve with a deficit and returns unfinished sentences. It can also finish contribution review after fewer submissions than requested. [CoordinationRules.Next and Complete](../backend/src/CodeSwitchLabel.Services/WorkTasks/CoordinationRules.cs) require zero pending reviews and the full approved recording target or full submission target with all contributions reviewed. Expiry alone cannot finish a short Reserve. POST tasks/{id}/advance can return 409 stage_incomplete. PATCH status or target on a coordinated task returns coordinated_task.

If closing short is intended, add an explicit close-short operation for the responsible manager or Admin. Require a reason, expected stage, version and request ID. Preserve actual counts, record the shortfall, release unsubmitted reservations, and reject closure while reviews remain. Test duplicate requests, stale versions, open children and inventory after close. Never simulate approvals as the sample does.

### 2. Return enough detail to assign and undo rework

[StagePanels](../FRONTEND/src/pages/TaskManagerTemplate/TaskManagerCoordinationSample/StagePanels.jsx) displays sentence text and specific failure reasons. [CoordinationItem](../backend/src/CodeSwitchLabel.Services/Dtos/CoordinationDtos.cs) has IDs, status, owner, deadline and a category. [The recording projection](../backend/src/CodeSwitchLabel.Services/WorkTasks/CoordinationProgress.cs) returns Audio, Text or Unrecorded. Add preview and structured reason codes/comments to the paged items, keyed by taskScriptId and the relevant attempt. Test two speakers recording the same sentence.

The sample can undo one recipient's unstarted split. [Assign](../backend/src/CodeSwitchLabel.Services/WorkTasks/CoordinationChildren.cs) creates one child for the whole assignments list. POST tasks/{childId}/cancel cancels that child and rejects it if work has started. One child per independently cancellable split fits the existing contract. If the entire split must save atomically, add a bulk command returning a child ID per split. Test cancelling one split after a sibling submits.

### 3. Support batch-wide filtering and playback

[Batch detail](../FRONTEND/src/pages/AdminTemplate/AdminBatchDetailSample/index.jsx) searches ID, untagged text, Vietnamese text, speaker and task, filters inventory, then paginates. [GetWaveScriptsAsync and GetBatchScriptsAsync](../backend/src/CodeSwitchLabel.Services/Implementations/ScriptService.cs) page by script ID before mapping inventory. PageRequest has no search or inventory filter. Add query and group filters before Count and pagination. Share inventory classification with the summary counts. Test a match only on page two, reported sentences, and pending audio versus pending text.

History already exists. ImportBatchScriptDto lacks recording IDs. GET recordings?scriptId=… followed by GET recordings/{id}/audio-url is available. Include eligible recording IDs, variants and statuses in the row to avoid extra lookups and ambiguity across attempts. Keep signed URLs on demand. CSV can be assembled from all result pages. A server export is optional for large batches.

### 4. Make team allocation recoverable

[Received tasks](../FRONTEND/src/pages/TaskManagerTemplate/TaskManagerReceivedTasksSample/index.jsx) saves speaker quotas, finds or creates a linked review task, updates its target and saves reviewer quotas separately. Failure midway leaves a partial allocation. The paired creation APIs cover new pairs. For an existing parent, consider one transactional split command with idempotency and the linked review ID in the result. Test invalid reviewer quota rolls back speaker changes and retry creates no duplicate review.

## Route coverage and existing API choices

Each combined Admin and Task Manager row applies to both prefixes. List and detail paths count separately.

| Sample route | Existing support and differences |
| --- | --- |
| /speaker/review-text-sample | GET speaker/tasks/{taskId}/scripts includes status, both variants and retake feedback. POST recordings uploads each take. POST speaker/scripts/{scriptId}/proposals reports an error. One sample submit spans two uploads, so partial pairs need retry handling. |
| /reviewer/contribution-sample | GET reviewer/tasks/{id}/contributions and POST scripts/{id}/review handle contributions. GET reviewer/proposals, PUT reviewer/proposals/{id}/draft and POST reviewer/proposals/{id}/resolve handle reports. Use Accepted with edits, Rejected to keep the sentence, Deleted to remove it. Contribution rejection requires an error reason code. |
| /reviewer/source-video-sample and /:videoId | GET tasks/{id}/videos has both progress counts. GET reviewer/source-videos/next takes taskId, sourceVideoId and stage=Combined. Save review and segment progress separately. The sample enables final approval once labels are complete. [Combined approval](../backend/src/CodeSwitchLabel.Services/Implementations/SourceVideoService.cs) also validates checklist version and results from GET reviewer/source-videos/checklist. Keep that validation. |
| /admin and /task-manager → source-videos-sample and /:videoId | POST source-videos accepts a URL. Use admin/source-videos plus source-videos/{id} for Admin and task-manager/source-videos plus its detail for managers. Segment times, audio URL, tagged text and alignment support inspection. Admin retry and export permissions do not extend to managers. |
| /admin and /task-manager → recording-batches-sample and /:batchId | Use waves/import, waves, waves/{id}/scripts, free-batches/domain-pools, waves/merge with includeDomainPool, or waves/from-domain-pool with count for a pool alone. The admin/recording-batches/merge alias is Admin-only. A wave ID and scripts/import/batches ID are different identifiers. See item 3. |
| /admin and /task-manager → assign-tasks-sample | POST tasks supports description, startDate, deadline, managerId, waveId and videoIds. PATCH tasks/{id} supports ordinary extensions. Managers create for themselves. Assigning a wave to another manager via waves/{id}/assign is Admin-only. |
| /admin/assign-tasks-new-sample | This sample calls real services. POST tasks already accepts videoIds and managerId. The second video PUT and reviewer-clearing calls are separate writes. [TaskService](../backend/src/CodeSwitchLabel.Services/Implementations/TaskService.cs) enforces 1–3 videos while sample pickers only require at least one. Requests for 200 or 500 tasks exceed the [100-row page limit](../backend/src/CodeSwitchLabel.Services/Dtos/CommonDtos.cs). Use linked reviewTaskId and pagination. |
| /task-manager/received-tasks-sample | GET tasks, tasks/{id}, tasks/assignable-users and recording-review/minimum-reviewers support loading. PUT tasks/{id}/videos or assignments supports splitting. PATCH, cancel and DELETE have task-state restrictions. See item 4. |
| /task-manager/coordination-sample | GET tasks/{id}/coordination, GET/PUT recording-schedule or contribution-schedule under the task, POST advance, reserve and children cover the main operations. Stage extensions need schedule updates. Hard deletion of coordinated history is blocked. See items 1–2. |
| /task-manager/people-sample | GET tasks/people?role=Speaker or Reviewer returns doing, waiting, reviewed and approved counts, rate and task rows with stage, state, report flag and deadline. [TasksController](../backend/src/CodeSwitchLabel.Api/Controllers/TasksController.cs) contains this route even though the checked-in API index omits it. No additional endpoint identified. |

## Verification order

Run manager ownership and reviewer assignment checks with separate identities. Exercise complete and partial recording pairs, each approval path, overdue and short tasks, cancelled rework, and paginated search. Confirm a failed operation leaves counts, assignments and inventory unchanged. Treat the sample's generated results and unrestricted status changes as examples pending business approval.
