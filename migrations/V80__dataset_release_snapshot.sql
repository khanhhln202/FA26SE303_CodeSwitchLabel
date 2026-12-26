CREATE TABLE IF NOT EXISTS dataset_release_snapshot (
    dataset_id BIGINT PRIMARY KEY REFERENCES dataset(dataset_id) ON DELETE CASCADE,
    recordings JSONB NOT NULL
);

-- Older releases have no historical metadata. Freeze the values still available.
INSERT INTO dataset_release_snapshot (dataset_id, recordings)
SELECT d.dataset_id, COALESCE((
    SELECT jsonb_agg(jsonb_build_object(
        'RecordingId', r.recording_id, 'CloudLink', r.cloud_link,
        'ScriptId', r.script_id, 'SpeakerId', r.speaker_id,
        'SentenceVariant', CASE r.sentence_variant WHEN 'code_switching' THEN 0 ELSE 1 END,
        'CsContent', s.cs_content, 'ViContent', s.vi_content,
        'DurationSec', r.duration_sec, 'WaveId', t.wave_id, 'WaveName', w.wave_name
    ) ORDER BY r.script_id, r.recording_id)
    FROM dataset_recording dr
    JOIN recording r ON r.recording_id = dr.recording_id
    JOIN script s ON s.script_id = r.script_id
    LEFT JOIN task t ON t.task_id = r.task_id
    LEFT JOIN wave w ON w.wave_id = t.wave_id
    WHERE dr.dataset_id = d.dataset_id
), '[]'::jsonb)
FROM dataset d
WHERE d.status IN ('released', 'archived')
ON CONFLICT (dataset_id) DO NOTHING;
