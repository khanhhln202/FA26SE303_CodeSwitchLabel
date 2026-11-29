-- Enum values must be committed before application SQL can use them.
ALTER TYPE source_video_status RENAME VALUE 'ready_for_review' TO 'ready_for_transcript_review';
ALTER TYPE source_video_status RENAME VALUE 'in_review' TO 'transcript_in_review';
ALTER TYPE source_video_status ADD VALUE 'ready_for_label_review';
ALTER TYPE source_video_status ADD VALUE 'label_in_review';
