ALTER TABLE task_video
    ADD COLUMN IF NOT EXISTS labels_reviewer_user_id BIGINT REFERENCES app_user(user_id);

UPDATE task_video
SET labels_reviewer_user_id = reviewer_user_id
WHERE labels_reviewer_user_id IS NULL
  AND reviewer_user_id IS NOT NULL;

UPDATE source_video AS video
SET transcript_assigned_to = COALESCE(video.transcript_assigned_to, task_video.reviewer_user_id),
    labels_assigned_to = COALESCE(video.labels_assigned_to, task_video.labels_reviewer_user_id)
FROM task_video
WHERE task_video.source_video_id = video.source_video_id
  AND task_video.status IN ('queued', 'in_review');
