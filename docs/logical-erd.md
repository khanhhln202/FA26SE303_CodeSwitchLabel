# CodeSwitchLabel Logical ERD

Compare the [conceptual model](diagrams/Conceptual%20ERD.mmd) and [logical diagram](diagrams/Logical%20ERD.mmd) with the [PostgreSQL schema](FA26SE303_CodeSwitchLabel.sql) for exact constraints.

Enum values remain field types; partition child tables and trigger-only rules are omitted. audit_log.entity_id is polymorphic, not a foreign key. In Mermaid, columns that are both primary and foreign keys display PK only; connectors still show the foreign-key relationships.

## Task coordination

In [V77](../migrations/V77__task_coordination.sql), `task.parent_task_id` links a follow-up task to its parent. Use `task_script.root_task_script_id` to trace a reassignment to its original assignment. A script ID alone can match several speakers. The `task_reserve_script` view exposes buffer rows already in `task_script`. Counting both sources would double-count reserve scripts.


## Core workflows

The main diagram covers 36 tables. The [background processing diagram](#background-processing) shows six additional tables and their links to users and segments.

<!-- mermaid:id=complete_logical_erd -->
```mermaid
erDiagram
  accTitle: Core workflow relationships
  accDescr: One consolidated entity relationship diagram for access, consent, sentence curation, work allocation, source video, recordings, reviews, and datasets.
  role {
    SMALLINT role_id PK
    VARCHAR role_name UK
  }
  app_user {
    BIGINT user_id PK
    SMALLINT role_id FK
    VARCHAR email UK
    user_status status
    VARCHAR full_name
  }
  speaker_profile {
    BIGINT user_id PK
    speaker_region region
    NUMERIC english_level
    occupation occupation
  }
  consent_document {
    VARCHAR version PK
    BIGINT created_by FK
    BOOLEAN is_active
  }
  user_consent {
    BIGINT user_id PK
    VARCHAR version FK
    TIMESTAMPTZ accepted_at
  }
  user_consent_signature {
    BIGINT signature_id PK
    BIGINT user_id FK
    VARCHAR version FK
    TIMESTAMPTZ accepted_at
  }
  domain {
    TEXT code PK
    CHAR id_digit UK
    TEXT name
    BOOLEAN is_active
  }
  user_domain {
    BIGINT user_id PK
    TEXT domain PK
    TIMESTAMPTZ assigned_at
  }
  system_config {
    SMALLINT config_id PK
    VARCHAR config_key UK
    BIGINT updated_by FK
  }
  audit_log {
    BIGINT audit_id PK
    TIMESTAMPTZ changed_at PK
    BIGINT user_id FK
    VARCHAR entity_type
    VARCHAR entity_id
  }
  import_batch {
    BIGINT batch_id PK
    BIGINT imported_by FK
    BIGINT merged_into_batch_id FK
  }
  script {
    VARCHAR script_id PK
    TEXT cs_content
    TEXT vi_content
    script_status status
    TEXT domain FK
    BIGINT created_by FK
    BIGINT import_batch_id FK
    BIGINT contribution_task_id FK
    BIGINT wave_id FK
  }
  script_word {
    VARCHAR script_id PK
    SMALLINT word_position PK
    VARCHAR en_word
    VARCHAR vi_word
  }
  script_error_reason {
    SMALLINT reason_id PK
    VARCHAR reason_code UK
  }
  script_review {
    BIGINT script_review_id PK
    VARCHAR script_id FK
    BIGINT user_id FK
    SMALLINT error_reason_id FK
    script_review_action action
  }
  script_proposal {
    BIGINT proposal_id PK
    VARCHAR script_id FK
    BIGINT proposer_id FK
    SMALLINT error_reason_id FK
    BIGINT draft_saved_by FK
    BIGINT decided_by FK
    BIGINT report_task_script_id FK
    BIGINT review_task_id FK
    proposal_status status
  }
  wave {
    BIGINT wave_id PK
    TEXT domain FK
    BIGINT created_by FK
    BIGINT assigned_to FK
    wave_status status
  }
  wave_registration {
    BIGINT wave_id PK
    BIGINT speaker_id PK
    TIMESTAMPTZ registered_at
  }
  task {
    BIGINT task_id PK
    BIGINT wave_id FK
    BIGINT created_by FK
    BIGINT assigned_manager_id FK
    BIGINT import_batch_id FK
    TEXT domain FK
    task_type task_type
  }
  task_assignment {
    BIGINT assignment_id PK
    BIGINT task_id FK
    BIGINT user_id FK
    assignment_status status
    INT target_qty
  }
  task_script {
    BIGINT task_script_id PK
    BIGINT task_id FK
    VARCHAR script_id FK
    BIGINT assignee_user_id FK
  }
  free_batch {
    BIGINT free_batch_id PK
    BIGINT created_by FK
    VARCHAR name
  }
  free_batch_script {
    BIGINT free_batch_id PK
    VARCHAR script_id PK
    TIMESTAMPTZ added_at
  }
  free_batch_source {
    BIGINT free_batch_source_id PK
    BIGINT free_batch_id FK
    BIGINT source_free_batch_id FK
    BIGINT source_wave_id FK
  }
  script_queue {
    BIGINT queue_id PK
    VARCHAR script_id FK
    BIGINT claimed_by FK
    BIGINT task_id FK
    queue_stage stage
    queue_state state
  }
  source_video {
    BIGINT source_video_id PK
    BIGINT submitted_by FK
    BIGINT claimed_by FK
    BIGINT transcript_assigned_to FK
    BIGINT labels_assigned_to FK
    BIGINT transcript_reviewed_by FK
    BIGINT labels_reviewed_by FK
    source_video_status status
  }
  source_segment {
    BIGINT source_segment_id PK
    BIGINT source_video_id FK
    INT position
    NUMERIC start_sec
    NUMERIC end_sec
    VARCHAR language
  }
  task_video {
    BIGINT task_id PK
    BIGINT source_video_id PK
    BIGINT reviewer_user_id FK
    BIGINT labels_reviewer_user_id FK
    task_video_status status
  }
  recording {
    VARCHAR recording_id PK
    VARCHAR script_id FK
    BIGINT speaker_id FK
    BIGINT task_id FK
    sentence_variant variant
    recording_status status
  }
  task_recording {
    BIGINT task_id PK
    VARCHAR recording_id PK
    task_recording_status status
  }
  rejection_reason {
    SMALLINT reason_id PK
    VARCHAR reason_code UK
    rejection_category category
  }
  review {
    BIGINT review_id PK
    VARCHAR recording_id FK
    BIGINT reviewer_id FK
    BIGINT task_id FK
    review_decision decision
    SMALLINT review_round
  }
  review_rejection_reason {
    BIGINT review_id PK
    SMALLINT reason_id PK
  }
  ai_review {
    BIGINT ai_review_id PK
    VARCHAR recording_id FK
    BIGINT review_id FK
    VARCHAR model
    NUMERIC wer
    VARCHAR verdict
  }
  dataset {
    BIGINT dataset_id PK
    BIGINT released_by FK
    VARCHAR dataset_name
    VARCHAR version
    dataset_status status
  }
  dataset_recording {
    BIGINT dataset_id PK
    VARCHAR recording_id PK
    TIMESTAMPTZ included_at
  }
  role ||--o{ app_user : "assigned role"
  app_user ||--o| speaker_profile : "profile"
  app_user ||--o| user_consent : "current consent"
  consent_document ||--o{ user_consent : "accepted version"
  user_consent ||--o{ user_consent_signature : "signature history"
  consent_document ||--o{ user_consent_signature : "signed version"
  app_user o|--o{ consent_document : "creates"
  app_user ||--o{ user_domain : "domain qualification"
  domain ||--o{ user_domain : "qualified domain"
  app_user o|--o{ system_config : "updates"
  app_user o|--o{ audit_log : "actor"
  app_user ||--o{ import_batch : "imports"
  import_batch o|--o{ import_batch : "merge target"
  domain ||--o{ script : "topic"
  app_user ||--o{ script : "creates"
  import_batch o|--o{ script : "source batch"
  task o|--o{ script : "contribution task"
  wave o|--o{ script : "wave"
  script ||--o{ script_word : "aligned words"
  script ||--o{ script_review : "text reviews"
  app_user ||--o{ script_review : "reviewer"
  script_error_reason o|--o{ script_review : "optional reason"
  script ||--o{ script_proposal : "proposals"
  app_user ||--o{ script_proposal : "proposer"
  script_error_reason o|--o{ script_proposal : "optional reason"
  app_user o|--o{ script_proposal : "draft saver"
  app_user o|--o{ script_proposal : "decision maker"
  task_script o|--o{ script_proposal : "reported task item"
  task o|--o{ script_proposal : "review task"
  domain ||--o{ wave : "topic"
  app_user ||--o{ wave : "creates"
  wave o|--o{ task : "contains"
  app_user ||--o{ task : "creates"
  app_user o|--o{ task : "assigned manager"
  import_batch o|--o{ task : "source batch"
  domain ||--o{ task : "topic"
  task ||--o{ task_script : "sentence work"
  app_user o|--o{ task_script : "optional assignee"
  app_user o|--o{ wave : "assigned manager"
  wave ||--o{ wave_registration : "registrations"
  app_user ||--o{ wave_registration : "speaker"
  task ||--o{ task_assignment : "assignments"
  app_user ||--o{ task_assignment : "assignee"
  script ||--o{ task_script : "sentence"
  app_user ||--o{ free_batch : "creates"
  free_batch ||--o{ free_batch_script : "contains"
  script ||--o{ free_batch_script : "included sentence"
  free_batch ||--o{ free_batch_source : "derived pool"
  free_batch o|--o{ free_batch_source : "source pool"
  wave o|--o{ free_batch_source : "source wave"
  script ||--o{ script_queue : "queue entries"
  app_user o|--o{ script_queue : "claim owner"
  task o|--o{ script_queue : "optional review task"
  app_user ||--o{ source_video : "submits"
  app_user o|--o{ source_video : "claimed by"
  app_user o|--o{ source_video : "transcript assignee"
  app_user o|--o{ source_video : "labels assignee"
  app_user o|--o{ source_video : "transcript reviewer"
  app_user o|--o{ source_video : "labels reviewer"
  source_video ||--o{ source_segment : "timed segments"
  task ||--o{ task_video : "video work"
  source_video ||--o{ task_video : "assigned video"
  app_user o|--o{ task_video : "transcript reviewer"
  app_user o|--o{ task_video : "labels reviewer"
  script ||--o{ recording : "recorded sentence"
  app_user ||--o{ recording : "speaker"
  task o|--o{ recording : "optional recording task"
  task ||--o{ task_recording : "review queue"
  recording ||--o{ task_recording : "queued recording"
  recording ||--o{ review : "human reviews"
  app_user ||--o{ review : "reviewer"
  task o|--o{ review : "optional review task"
  review ||--o{ review_rejection_reason : "rejection reasons"
  rejection_reason ||--o{ review_rejection_reason : "selected reason"
  recording ||--o{ ai_review : "AI analysis"
  review ||--o{ ai_review : "AI review evidence"
  app_user o|--o{ dataset : "releases"
  dataset ||--o{ dataset_recording : "included recordings"
  recording ||--o{ dataset_recording : "dataset membership"
  app_user o|--o{ recording : "discard actor"
%% portable-canonical-v2:eyJhY2Nlc3NpYmlsaXR5IjoiT25lIGNvbnNvbGlkYXRlZCBlbnRpdHkgcmVsYXRpb25zaGlwIGRpYWdyYW0gZm9yIGFjY2VzcywgY29uc2VudCwgc2VudGVuY2UgY3VyYXRpb24sIHdvcmsgYWxsb2NhdGlvbiwgc291cmNlIHZpZGVvLCByZWNvcmRpbmdzLCByZXZpZXdzLCBhbmQgZGF0YXNldHMuIiwiZGF0YSI6eyJlbnRpdGllcyI6W3siYXR0cmlidXRlcyI6WyJTTUFMTElOVCByb2xlX2lkIFBLIiwiVkFSQ0hBUiByb2xlX25hbWUgVUsiXSwiaWQiOiJyb2xlIn0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCB1c2VyX2lkIFBLIiwiU01BTExJTlQgcm9sZV9pZCBGSyIsIlZBUkNIQVIgZW1haWwgVUsiLCJ1c2VyX3N0YXR1cyBzdGF0dXMiLCJWQVJDSEFSIGZ1bGxfbmFtZSJdLCJpZCI6ImFwcF91c2VyIn0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCB1c2VyX2lkIFBLIiwic3BlYWtlcl9yZWdpb24gcmVnaW9uIiwiTlVNRVJJQyBlbmdsaXNoX2xldmVsIiwib2NjdXBhdGlvbiBvY2N1cGF0aW9uIl0sImlkIjoic3BlYWtlcl9wcm9maWxlIn0seyJhdHRyaWJ1dGVzIjpbIlZBUkNIQVIgdmVyc2lvbiBQSyIsIkJJR0lOVCBjcmVhdGVkX2J5IEZLIiwiQk9PTEVBTiBpc19hY3RpdmUiXSwiaWQiOiJjb25zZW50X2RvY3VtZW50In0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCB1c2VyX2lkIFBLIiwiVkFSQ0hBUiB2ZXJzaW9uIEZLIiwiVElNRVNUQU1QVFogYWNjZXB0ZWRfYXQiXSwiaWQiOiJ1c2VyX2NvbnNlbnQifSx7ImF0dHJpYnV0ZXMiOlsiQklHSU5UIHNpZ25hdHVyZV9pZCBQSyIsIkJJR0lOVCB1c2VyX2lkIEZLIiwiVkFSQ0hBUiB2ZXJzaW9uIEZLIiwiVElNRVNUQU1QVFogYWNjZXB0ZWRfYXQiXSwiaWQiOiJ1c2VyX2NvbnNlbnRfc2lnbmF0dXJlIn0seyJhdHRyaWJ1dGVzIjpbIlRFWFQgY29kZSBQSyIsIkNIQVIgaWRfZGlnaXQgVUsiLCJURVhUIG5hbWUiLCJCT09MRUFOIGlzX2FjdGl2ZSJdLCJpZCI6ImRvbWFpbiJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgdXNlcl9pZCBQSyIsIlRFWFQgZG9tYWluIFBLIiwiVElNRVNUQU1QVFogYXNzaWduZWRfYXQiXSwiaWQiOiJ1c2VyX2RvbWFpbiJ9LHsiYXR0cmlidXRlcyI6WyJTTUFMTElOVCBjb25maWdfaWQgUEsiLCJWQVJDSEFSIGNvbmZpZ19rZXkgVUsiLCJCSUdJTlQgdXBkYXRlZF9ieSBGSyJdLCJpZCI6InN5c3RlbV9jb25maWcifSx7ImF0dHJpYnV0ZXMiOlsiQklHSU5UIGF1ZGl0X2lkIFBLIiwiVElNRVNUQU1QVFogY2hhbmdlZF9hdCBQSyIsIkJJR0lOVCB1c2VyX2lkIEZLIiwiVkFSQ0hBUiBlbnRpdHlfdHlwZSIsIlZBUkNIQVIgZW50aXR5X2lkIl0sImlkIjoiYXVkaXRfbG9nIn0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCBiYXRjaF9pZCBQSyIsIkJJR0lOVCBpbXBvcnRlZF9ieSBGSyIsIkJJR0lOVCBtZXJnZWRfaW50b19iYXRjaF9pZCBGSyJdLCJpZCI6ImltcG9ydF9iYXRjaCJ9LHsiYXR0cmlidXRlcyI6WyJWQVJDSEFSIHNjcmlwdF9pZCBQSyIsIlRFWFQgY3NfY29udGVudCIsIlRFWFQgdmlfY29udGVudCIsInNjcmlwdF9zdGF0dXMgc3RhdHVzIiwiVEVYVCBkb21haW4gRksiLCJCSUdJTlQgY3JlYXRlZF9ieSBGSyIsIkJJR0lOVCBpbXBvcnRfYmF0Y2hfaWQgRksiLCJCSUdJTlQgY29udHJpYnV0aW9uX3Rhc2tfaWQgRksiLCJCSUdJTlQgd2F2ZV9pZCBGSyJdLCJpZCI6InNjcmlwdCJ9LHsiYXR0cmlidXRlcyI6WyJWQVJDSEFSIHNjcmlwdF9pZCBQSyIsIlNNQUxMSU5UIHdvcmRfcG9zaXRpb24gUEsiLCJWQVJDSEFSIGVuX3dvcmQiLCJWQVJDSEFSIHZpX3dvcmQiXSwiaWQiOiJzY3JpcHRfd29yZCJ9LHsiYXR0cmlidXRlcyI6WyJTTUFMTElOVCByZWFzb25faWQgUEsiLCJWQVJDSEFSIHJlYXNvbl9jb2RlIFVLIl0sImlkIjoic2NyaXB0X2Vycm9yX3JlYXNvbiJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgc2NyaXB0X3Jldmlld19pZCBQSyIsIlZBUkNIQVIgc2NyaXB0X2lkIEZLIiwiQklHSU5UIHVzZXJfaWQgRksiLCJTTUFMTElOVCBlcnJvcl9yZWFzb25faWQgRksiLCJzY3JpcHRfcmV2aWV3X2FjdGlvbiBhY3Rpb24iXSwiaWQiOiJzY3JpcHRfcmV2aWV3In0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCBwcm9wb3NhbF9pZCBQSyIsIlZBUkNIQVIgc2NyaXB0X2lkIEZLIiwiQklHSU5UIHByb3Bvc2VyX2lkIEZLIiwiU01BTExJTlQgZXJyb3JfcmVhc29uX2lkIEZLIiwiQklHSU5UIGRyYWZ0X3NhdmVkX2J5IEZLIiwiQklHSU5UIGRlY2lkZWRfYnkgRksiLCJCSUdJTlQgcmVwb3J0X3Rhc2tfc2NyaXB0X2lkIEZLIiwiQklHSU5UIHJldmlld190YXNrX2lkIEZLIiwicHJvcG9zYWxfc3RhdHVzIHN0YXR1cyJdLCJpZCI6InNjcmlwdF9wcm9wb3NhbCJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgd2F2ZV9pZCBQSyIsIlRFWFQgZG9tYWluIEZLIiwiQklHSU5UIGNyZWF0ZWRfYnkgRksiLCJCSUdJTlQgYXNzaWduZWRfdG8gRksiLCJ3YXZlX3N0YXR1cyBzdGF0dXMiXSwiaWQiOiJ3YXZlIn0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCB3YXZlX2lkIFBLIiwiQklHSU5UIHNwZWFrZXJfaWQgUEsiLCJUSU1FU1RBTVBUWiByZWdpc3RlcmVkX2F0Il0sImlkIjoid2F2ZV9yZWdpc3RyYXRpb24ifSx7ImF0dHJpYnV0ZXMiOlsiQklHSU5UIHRhc2tfaWQgUEsiLCJCSUdJTlQgd2F2ZV9pZCBGSyIsIkJJR0lOVCBjcmVhdGVkX2J5IEZLIiwiQklHSU5UIGFzc2lnbmVkX21hbmFnZXJfaWQgRksiLCJCSUdJTlQgaW1wb3J0X2JhdGNoX2lkIEZLIiwiVEVYVCBkb21haW4gRksiLCJ0YXNrX3R5cGUgdGFza190eXBlIl0sImlkIjoidGFzayJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgYXNzaWdubWVudF9pZCBQSyIsIkJJR0lOVCB0YXNrX2lkIEZLIiwiQklHSU5UIHVzZXJfaWQgRksiLCJhc3NpZ25tZW50X3N0YXR1cyBzdGF0dXMiLCJJTlQgdGFyZ2V0X3F0eSJdLCJpZCI6InRhc2tfYXNzaWdubWVudCJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgdGFza19zY3JpcHRfaWQgUEsiLCJCSUdJTlQgdGFza19pZCBGSyIsIlZBUkNIQVIgc2NyaXB0X2lkIEZLIiwiQklHSU5UIGFzc2lnbmVlX3VzZXJfaWQgRksiXSwiaWQiOiJ0YXNrX3NjcmlwdCJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgZnJlZV9iYXRjaF9pZCBQSyIsIkJJR0lOVCBjcmVhdGVkX2J5IEZLIiwiVkFSQ0hBUiBuYW1lIl0sImlkIjoiZnJlZV9iYXRjaCJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgZnJlZV9iYXRjaF9pZCBQSyIsIlZBUkNIQVIgc2NyaXB0X2lkIFBLIiwiVElNRVNUQU1QVFogYWRkZWRfYXQiXSwiaWQiOiJmcmVlX2JhdGNoX3NjcmlwdCJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgZnJlZV9iYXRjaF9zb3VyY2VfaWQgUEsiLCJCSUdJTlQgZnJlZV9iYXRjaF9pZCBGSyIsIkJJR0lOVCBzb3VyY2VfZnJlZV9iYXRjaF9pZCBGSyIsIkJJR0lOVCBzb3VyY2Vfd2F2ZV9pZCBGSyJdLCJpZCI6ImZyZWVfYmF0Y2hfc291cmNlIn0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCBxdWV1ZV9pZCBQSyIsIlZBUkNIQVIgc2NyaXB0X2lkIEZLIiwiQklHSU5UIGNsYWltZWRfYnkgRksiLCJCSUdJTlQgdGFza19pZCBGSyIsInF1ZXVlX3N0YWdlIHN0YWdlIiwicXVldWVfc3RhdGUgc3RhdGUiXSwiaWQiOiJzY3JpcHRfcXVldWUifSx7ImF0dHJpYnV0ZXMiOlsiQklHSU5UIHNvdXJjZV92aWRlb19pZCBQSyIsIkJJR0lOVCBzdWJtaXR0ZWRfYnkgRksiLCJCSUdJTlQgY2xhaW1lZF9ieSBGSyIsIkJJR0lOVCB0cmFuc2NyaXB0X2Fzc2lnbmVkX3RvIEZLIiwiQklHSU5UIGxhYmVsc19hc3NpZ25lZF90byBGSyIsIkJJR0lOVCB0cmFuc2NyaXB0X3Jldmlld2VkX2J5IEZLIiwiQklHSU5UIGxhYmVsc19yZXZpZXdlZF9ieSBGSyIsInNvdXJjZV92aWRlb19zdGF0dXMgc3RhdHVzIl0sImlkIjoic291cmNlX3ZpZGVvIn0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCBzb3VyY2Vfc2VnbWVudF9pZCBQSyIsIkJJR0lOVCBzb3VyY2VfdmlkZW9faWQgRksiLCJJTlQgcG9zaXRpb24iLCJOVU1FUklDIHN0YXJ0X3NlYyIsIk5VTUVSSUMgZW5kX3NlYyIsIlZBUkNIQVIgbGFuZ3VhZ2UiXSwiaWQiOiJzb3VyY2Vfc2VnbWVudCJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgdGFza19pZCBQSyIsIkJJR0lOVCBzb3VyY2VfdmlkZW9faWQgUEsiLCJCSUdJTlQgcmV2aWV3ZXJfdXNlcl9pZCBGSyIsIkJJR0lOVCBsYWJlbHNfcmV2aWV3ZXJfdXNlcl9pZCBGSyIsInRhc2tfdmlkZW9fc3RhdHVzIHN0YXR1cyJdLCJpZCI6InRhc2tfdmlkZW8ifSx7ImF0dHJpYnV0ZXMiOlsiVkFSQ0hBUiByZWNvcmRpbmdfaWQgUEsiLCJWQVJDSEFSIHNjcmlwdF9pZCBGSyIsIkJJR0lOVCBzcGVha2VyX2lkIEZLIiwiQklHSU5UIHRhc2tfaWQgRksiLCJzZW50ZW5jZV92YXJpYW50IHZhcmlhbnQiLCJyZWNvcmRpbmdfc3RhdHVzIHN0YXR1cyJdLCJpZCI6InJlY29yZGluZyJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgdGFza19pZCBQSyIsIlZBUkNIQVIgcmVjb3JkaW5nX2lkIFBLIiwidGFza19yZWNvcmRpbmdfc3RhdHVzIHN0YXR1cyJdLCJpZCI6InRhc2tfcmVjb3JkaW5nIn0seyJhdHRyaWJ1dGVzIjpbIlNNQUxMSU5UIHJlYXNvbl9pZCBQSyIsIlZBUkNIQVIgcmVhc29uX2NvZGUgVUsiLCJyZWplY3Rpb25fY2F0ZWdvcnkgY2F0ZWdvcnkiXSwiaWQiOiJyZWplY3Rpb25fcmVhc29uIn0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCByZXZpZXdfaWQgUEsiLCJWQVJDSEFSIHJlY29yZGluZ19pZCBGSyIsIkJJR0lOVCByZXZpZXdlcl9pZCBGSyIsIkJJR0lOVCB0YXNrX2lkIEZLIiwicmV2aWV3X2RlY2lzaW9uIGRlY2lzaW9uIiwiU01BTExJTlQgcmV2aWV3X3JvdW5kIl0sImlkIjoicmV2aWV3In0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCByZXZpZXdfaWQgUEsiLCJTTUFMTElOVCByZWFzb25faWQgUEsiXSwiaWQiOiJyZXZpZXdfcmVqZWN0aW9uX3JlYXNvbiJ9LHsiYXR0cmlidXRlcyI6WyJCSUdJTlQgYWlfcmV2aWV3X2lkIFBLIiwiVkFSQ0hBUiByZWNvcmRpbmdfaWQgRksiLCJCSUdJTlQgcmV2aWV3X2lkIEZLIiwiVkFSQ0hBUiBtb2RlbCIsIk5VTUVSSUMgd2VyIiwiVkFSQ0hBUiB2ZXJkaWN0Il0sImlkIjoiYWlfcmV2aWV3In0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCBkYXRhc2V0X2lkIFBLIiwiQklHSU5UIHJlbGVhc2VkX2J5IEZLIiwiVkFSQ0hBUiBkYXRhc2V0X25hbWUiLCJWQVJDSEFSIHZlcnNpb24iLCJkYXRhc2V0X3N0YXR1cyBzdGF0dXMiXSwiaWQiOiJkYXRhc2V0In0seyJhdHRyaWJ1dGVzIjpbIkJJR0lOVCBkYXRhc2V0X2lkIFBLIiwiVkFSQ0hBUiByZWNvcmRpbmdfaWQgUEsiLCJUSU1FU1RBTVBUWiBpbmNsdWRlZF9hdCJdLCJpZCI6ImRhdGFzZXRfcmVjb3JkaW5nIn1dLCJyZWxhdGlvbnNoaXBzIjpbeyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJyb2xlIiwibGFiZWwiOiJhc3NpZ25lZCByb2xlIiwidG8iOiJhcHBfdXNlciJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3wiLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6InByb2ZpbGUiLCJ0byI6InNwZWFrZXJfcHJvZmlsZSJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3wiLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6ImN1cnJlbnQgY29uc2VudCIsInRvIjoidXNlcl9jb25zZW50In0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJjb25zZW50X2RvY3VtZW50IiwibGFiZWwiOiJhY2NlcHRlZCB2ZXJzaW9uIiwidG8iOiJ1c2VyX2NvbnNlbnQifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6InVzZXJfY29uc2VudCIsImxhYmVsIjoic2lnbmF0dXJlIGhpc3RvcnkiLCJ0byI6InVzZXJfY29uc2VudF9zaWduYXR1cmUifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6ImNvbnNlbnRfZG9jdW1lbnQiLCJsYWJlbCI6InNpZ25lZCB2ZXJzaW9uIiwidG8iOiJ1c2VyX2NvbnNlbnRfc2lnbmF0dXJlIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoiY3JlYXRlcyIsInRvIjoiY29uc2VudF9kb2N1bWVudCJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6ImRvbWFpbiBxdWFsaWZpY2F0aW9uIiwidG8iOiJ1c2VyX2RvbWFpbiJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoiZG9tYWluIiwibGFiZWwiOiJxdWFsaWZpZWQgZG9tYWluIiwidG8iOiJ1c2VyX2RvbWFpbiJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6InVwZGF0ZXMiLCJ0byI6InN5c3RlbV9jb25maWcifSx7ImNhcmRpbmFsaXR5Ijoib3wtLW97IiwiZnJvbSI6ImFwcF91c2VyIiwibGFiZWwiOiJhY3RvciIsInRvIjoiYXVkaXRfbG9nIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoiaW1wb3J0cyIsInRvIjoiaW1wb3J0X2JhdGNoIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJpbXBvcnRfYmF0Y2giLCJsYWJlbCI6Im1lcmdlIHRhcmdldCIsInRvIjoiaW1wb3J0X2JhdGNoIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJkb21haW4iLCJsYWJlbCI6InRvcGljIiwidG8iOiJzY3JpcHQifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6ImFwcF91c2VyIiwibGFiZWwiOiJjcmVhdGVzIiwidG8iOiJzY3JpcHQifSx7ImNhcmRpbmFsaXR5Ijoib3wtLW97IiwiZnJvbSI6ImltcG9ydF9iYXRjaCIsImxhYmVsIjoic291cmNlIGJhdGNoIiwidG8iOiJzY3JpcHQifSx7ImNhcmRpbmFsaXR5Ijoib3wtLW97IiwiZnJvbSI6InRhc2siLCJsYWJlbCI6ImNvbnRyaWJ1dGlvbiB0YXNrIiwidG8iOiJzY3JpcHQifSx7ImNhcmRpbmFsaXR5Ijoib3wtLW97IiwiZnJvbSI6IndhdmUiLCJsYWJlbCI6IndhdmUiLCJ0byI6InNjcmlwdCJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoic2NyaXB0IiwibGFiZWwiOiJhbGlnbmVkIHdvcmRzIiwidG8iOiJzY3JpcHRfd29yZCJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoic2NyaXB0IiwibGFiZWwiOiJ0ZXh0IHJldmlld3MiLCJ0byI6InNjcmlwdF9yZXZpZXcifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6ImFwcF91c2VyIiwibGFiZWwiOiJyZXZpZXdlciIsInRvIjoic2NyaXB0X3JldmlldyJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoic2NyaXB0X2Vycm9yX3JlYXNvbiIsImxhYmVsIjoib3B0aW9uYWwgcmVhc29uIiwidG8iOiJzY3JpcHRfcmV2aWV3In0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJzY3JpcHQiLCJsYWJlbCI6InByb3Bvc2FscyIsInRvIjoic2NyaXB0X3Byb3Bvc2FsIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoicHJvcG9zZXIiLCJ0byI6InNjcmlwdF9wcm9wb3NhbCJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoic2NyaXB0X2Vycm9yX3JlYXNvbiIsImxhYmVsIjoib3B0aW9uYWwgcmVhc29uIiwidG8iOiJzY3JpcHRfcHJvcG9zYWwifSx7ImNhcmRpbmFsaXR5Ijoib3wtLW97IiwiZnJvbSI6ImFwcF91c2VyIiwibGFiZWwiOiJkcmFmdCBzYXZlciIsInRvIjoic2NyaXB0X3Byb3Bvc2FsIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoiZGVjaXNpb24gbWFrZXIiLCJ0byI6InNjcmlwdF9wcm9wb3NhbCJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoidGFza19zY3JpcHQiLCJsYWJlbCI6InJlcG9ydGVkIHRhc2sgaXRlbSIsInRvIjoic2NyaXB0X3Byb3Bvc2FsIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJ0YXNrIiwibGFiZWwiOiJyZXZpZXcgdGFzayIsInRvIjoic2NyaXB0X3Byb3Bvc2FsIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJkb21haW4iLCJsYWJlbCI6InRvcGljIiwidG8iOiJ3YXZlIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoiY3JlYXRlcyIsInRvIjoid2F2ZSJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoid2F2ZSIsImxhYmVsIjoiY29udGFpbnMiLCJ0byI6InRhc2sifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6ImFwcF91c2VyIiwibGFiZWwiOiJjcmVhdGVzIiwidG8iOiJ0YXNrIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoiYXNzaWduZWQgbWFuYWdlciIsInRvIjoidGFzayJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoiaW1wb3J0X2JhdGNoIiwibGFiZWwiOiJzb3VyY2UgYmF0Y2giLCJ0byI6InRhc2sifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6ImRvbWFpbiIsImxhYmVsIjoidG9waWMiLCJ0byI6InRhc2sifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6InRhc2siLCJsYWJlbCI6InNlbnRlbmNlIHdvcmsiLCJ0byI6InRhc2tfc2NyaXB0In0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoib3B0aW9uYWwgYXNzaWduZWUiLCJ0byI6InRhc2tfc2NyaXB0In0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoiYXNzaWduZWQgbWFuYWdlciIsInRvIjoid2F2ZSJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoid2F2ZSIsImxhYmVsIjoicmVnaXN0cmF0aW9ucyIsInRvIjoid2F2ZV9yZWdpc3RyYXRpb24ifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6ImFwcF91c2VyIiwibGFiZWwiOiJzcGVha2VyIiwidG8iOiJ3YXZlX3JlZ2lzdHJhdGlvbiJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoidGFzayIsImxhYmVsIjoiYXNzaWdubWVudHMiLCJ0byI6InRhc2tfYXNzaWdubWVudCJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6ImFzc2lnbmVlIiwidG8iOiJ0YXNrX2Fzc2lnbm1lbnQifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6InNjcmlwdCIsImxhYmVsIjoic2VudGVuY2UiLCJ0byI6InRhc2tfc2NyaXB0In0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoiY3JlYXRlcyIsInRvIjoiZnJlZV9iYXRjaCJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoiZnJlZV9iYXRjaCIsImxhYmVsIjoiY29udGFpbnMiLCJ0byI6ImZyZWVfYmF0Y2hfc2NyaXB0In0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJzY3JpcHQiLCJsYWJlbCI6ImluY2x1ZGVkIHNlbnRlbmNlIiwidG8iOiJmcmVlX2JhdGNoX3NjcmlwdCJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoiZnJlZV9iYXRjaCIsImxhYmVsIjoiZGVyaXZlZCBwb29sIiwidG8iOiJmcmVlX2JhdGNoX3NvdXJjZSJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoiZnJlZV9iYXRjaCIsImxhYmVsIjoic291cmNlIHBvb2wiLCJ0byI6ImZyZWVfYmF0Y2hfc291cmNlIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJ3YXZlIiwibGFiZWwiOiJzb3VyY2Ugd2F2ZSIsInRvIjoiZnJlZV9iYXRjaF9zb3VyY2UifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6InNjcmlwdCIsImxhYmVsIjoicXVldWUgZW50cmllcyIsInRvIjoic2NyaXB0X3F1ZXVlIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoiY2xhaW0gb3duZXIiLCJ0byI6InNjcmlwdF9xdWV1ZSJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoidGFzayIsImxhYmVsIjoib3B0aW9uYWwgcmV2aWV3IHRhc2siLCJ0byI6InNjcmlwdF9xdWV1ZSJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6InN1Ym1pdHMiLCJ0byI6InNvdXJjZV92aWRlbyJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6ImNsYWltZWQgYnkiLCJ0byI6InNvdXJjZV92aWRlbyJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6InRyYW5zY3JpcHQgYXNzaWduZWUiLCJ0byI6InNvdXJjZV92aWRlbyJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6ImxhYmVscyBhc3NpZ25lZSIsInRvIjoic291cmNlX3ZpZGVvIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoidHJhbnNjcmlwdCByZXZpZXdlciIsInRvIjoic291cmNlX3ZpZGVvIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoibGFiZWxzIHJldmlld2VyIiwidG8iOiJzb3VyY2VfdmlkZW8ifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6InNvdXJjZV92aWRlbyIsImxhYmVsIjoidGltZWQgc2VnbWVudHMiLCJ0byI6InNvdXJjZV9zZWdtZW50In0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJ0YXNrIiwibGFiZWwiOiJ2aWRlbyB3b3JrIiwidG8iOiJ0YXNrX3ZpZGVvIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJzb3VyY2VfdmlkZW8iLCJsYWJlbCI6ImFzc2lnbmVkIHZpZGVvIiwidG8iOiJ0YXNrX3ZpZGVvIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoidHJhbnNjcmlwdCByZXZpZXdlciIsInRvIjoidGFza192aWRlbyJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6ImxhYmVscyByZXZpZXdlciIsInRvIjoidGFza192aWRlbyJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoic2NyaXB0IiwibGFiZWwiOiJyZWNvcmRlZCBzZW50ZW5jZSIsInRvIjoicmVjb3JkaW5nIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJhcHBfdXNlciIsImxhYmVsIjoic3BlYWtlciIsInRvIjoicmVjb3JkaW5nIn0seyJjYXJkaW5hbGl0eSI6Im98LS1veyIsImZyb20iOiJ0YXNrIiwibGFiZWwiOiJvcHRpb25hbCByZWNvcmRpbmcgdGFzayIsInRvIjoicmVjb3JkaW5nIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJ0YXNrIiwibGFiZWwiOiJyZXZpZXcgcXVldWUiLCJ0byI6InRhc2tfcmVjb3JkaW5nIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJyZWNvcmRpbmciLCJsYWJlbCI6InF1ZXVlZCByZWNvcmRpbmciLCJ0byI6InRhc2tfcmVjb3JkaW5nIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJyZWNvcmRpbmciLCJsYWJlbCI6Imh1bWFuIHJldmlld3MiLCJ0byI6InJldmlldyJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6InJldmlld2VyIiwidG8iOiJyZXZpZXcifSx7ImNhcmRpbmFsaXR5Ijoib3wtLW97IiwiZnJvbSI6InRhc2siLCJsYWJlbCI6Im9wdGlvbmFsIHJldmlldyB0YXNrIiwidG8iOiJyZXZpZXcifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6InJldmlldyIsImxhYmVsIjoicmVqZWN0aW9uIHJlYXNvbnMiLCJ0byI6InJldmlld19yZWplY3Rpb25fcmVhc29uIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJyZWplY3Rpb25fcmVhc29uIiwibGFiZWwiOiJzZWxlY3RlZCByZWFzb24iLCJ0byI6InJldmlld19yZWplY3Rpb25fcmVhc29uIn0seyJjYXJkaW5hbGl0eSI6Inx8LS1veyIsImZyb20iOiJyZWNvcmRpbmciLCJsYWJlbCI6IkFJIGFuYWx5c2lzIiwidG8iOiJhaV9yZXZpZXcifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6InJldmlldyIsImxhYmVsIjoiQUkgcmV2aWV3IGV2aWRlbmNlIiwidG8iOiJhaV9yZXZpZXcifSx7ImNhcmRpbmFsaXR5Ijoib3wtLW97IiwiZnJvbSI6ImFwcF91c2VyIiwibGFiZWwiOiJyZWxlYXNlcyIsInRvIjoiZGF0YXNldCJ9LHsiY2FyZGluYWxpdHkiOiJ8fC0tb3siLCJmcm9tIjoiZGF0YXNldCIsImxhYmVsIjoiaW5jbHVkZWQgcmVjb3JkaW5ncyIsInRvIjoiZGF0YXNldF9yZWNvcmRpbmcifSx7ImNhcmRpbmFsaXR5IjoifHwtLW97IiwiZnJvbSI6InJlY29yZGluZyIsImxhYmVsIjoiZGF0YXNldCBtZW1iZXJzaGlwIiwidG8iOiJkYXRhc2V0X3JlY29yZGluZyJ9LHsiY2FyZGluYWxpdHkiOiJvfC0tb3siLCJmcm9tIjoiYXBwX3VzZXIiLCJsYWJlbCI6ImRpc2NhcmQgYWN0b3IiLCJ0byI6InJlY29yZGluZyJ9XX0sImRlc2NyaXB0aW9uIjoiQWxsIDM2IGxvZ2ljYWwgdGFibGVzIGFuZCBkZWNsYXJlZCBmb3JlaWduLWtleSByZWxhdGlvbnNoaXBzIGluIG9uZSBkaWFncmFtLiBTaGFyZWQgZW50aXRpZXMgYXJlIHJlcHJlc2VudGVkIG9uY2UuIiwiaWQiOiJjb21wbGV0ZV9sb2dpY2FsX2VyZCIsImtpbmQiOiJlciIsInNvdXJjZVNoYTI1NiI6IjIyMzMyMmU3Mjg3MzM2NTdkZDk0ZGUzYzA0NjdjZWQ0ZjkwYTBhNmUxMzM1NzYzMGIwMjQ2N2FlNTdkNDdkZDYiLCJzdHlsZXMiOltdLCJ0aXRsZSI6IkNvbXBsZXRlIGxvZ2ljYWwgRVJEIiwidmVyc2lvbiI6MX0
```

## Derived recording pairs

[V83](../migrations/V83__recording_pair_index.sql) maintains one row per speaker and script in recording_pair_index. Its cs_id and vi_id identify the latest takes. The recording_pair_source view recomputes the same rows for verification.

## Background processing

In [V82](database-v82.md), each background job belongs to its submitter. The updatable script_import_job view exposes only imports. A segment can have at most one pending retry because `source_segment_id` is the primary key of `llm_label_retry`. Deleting the segment also deletes its retry. The other four tables have no declared foreign keys.

```mermaid
erDiagram
  app_user ||--o{ background_job : submits
  source_segment ||--o| llm_label_retry : awaits
  background_job {
    bigint job_id PK
    text kind
    jsonb request
    uuid claim_id
    int attempts
    timestamptz available_at
    bigint submitted_by FK
    varchar status
    int total
    int processed
  }
  llm_label_retry {
    bigint source_segment_id PK, FK
    text stage
    timestamptz next_attempt_at
    int attempts
  }
  learned_word {
    varchar word PK
    int vi_votes
    int en_votes
    int name_votes
  }
  llm_config_state {
    boolean singleton PK
    bigint version
  }
  llm_configs {
    uuid id PK
    varchar stage
    int priority
    boolean is_enabled
  }
  llm_model_health {
    text identity_hash PK
    timestamptz retry_at
  }
```
