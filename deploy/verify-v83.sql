-- Run before opening traffic. The derived index must match the latest immutable take IDs,
-- timestamps, durations and statuses, including removed or reassigned recordings.
DO $$
BEGIN
    IF EXISTS (
        SELECT FROM recording_pair_source s FULL JOIN recording_pair_index i
            USING (speaker_id, script_id)
        WHERE s.speaker_id IS NULL OR i.speaker_id IS NULL
           OR (s.last_at, s.duration, s.cs_id, s.vi_id, s.cs_status, s.vi_status)
              IS DISTINCT FROM
              (i.last_at, i.duration, i.cs_id, i.vi_id, i.cs_status, i.vi_status)
    ) THEN
        RAISE EXCEPTION 'Recording pair reconciliation failed. Keep writers stopped.';
    END IF;
END $$;
