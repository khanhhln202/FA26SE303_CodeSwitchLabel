FROM ghcr.io/speaches-ai/speaches:latest-cpu@sha256:21e3df06d842fb7802ab470dd77c25f0e8c0d22950e8d8c6ae886e851af53ef8

# faster-whisper 1.1.1 encodes the same 30-second window twice for short
# auto-detected clips. Share the transcription window within this request.
RUN python - <<'PY'
from hashlib import sha256
from pathlib import Path
from sysconfig import get_path
from textwrap import indent

path = Path(get_path("purelib")) / "faster_whisper/transcribe.py"
if sha256(path.read_bytes()).hexdigest() != "9222e2201d4e548521b42badf35387bfe67033dad34bbc895db29f32a4b6a04f":
    raise RuntimeError("Review short-clip encoder reuse against the new faster-whisper version")

source = path.read_text()
call = source.index("                ) = self.detect_language(")
start = source.rindex("                (\n", 0, call)
end = source.index("\n\n", call)
fast_path = """                if (
                    clip_timestamps == "0"
                    and language_detection_segments == 1
                    and 0 < content_frames < self.feature_extractor.nb_max_frames
                ):
                    # Match generate_segments: exclude the trailing padding frame.
                    encoder_output = self.encode(pad_or_trim(features[:, :content_frames]))
                    results = self.model.detect_language(encoder_output)[0]
                    all_language_probs = [(token[2:-2], prob) for token, prob in results]
                    language, language_probability = all_language_probs[0]
                    self.logger.debug("Reusing short-clip encoder output")
                else:
"""
patched = source[:start] + fast_path + indent(source[start:end], "    ") + source[end:]
compile(patched, str(path), "exec")
path.write_text(patched)
PY
