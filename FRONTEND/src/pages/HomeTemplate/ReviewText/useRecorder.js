import { useCallback, useEffect, useRef, useState } from "react";

/**
 * Ghi âm từ micro, mỗi lúc 1 bản. Bản ghi nằm trong trình duyệt cho tới khi trang gọi API gửi.
 * - part: phần đang ghi ("cs" | "vi") hoặc null.
 * - analyser: nguồn vẽ sóng trực tiếp khi đang ghi.
 * - start(part) trả về false nếu không mở được micro; stop() trả về { url, blob } (null nếu không ghi gì).
 */
export default function useRecorder() {
  const [part, setPart] = useState(null);
  const [analyser, setAnalyser] = useState(null);
  const sessionRef = useRef(null);
  const startingRef = useRef(false);
  const mountedRef = useRef(true);

  const release = useCallback(() => {
    const session = sessionRef.current;
    if (!session) return;
    sessionRef.current = null;
    session.stream.getTracks().forEach((t) => t.stop());
    session.context.close();
  }, []);

  // Rời trang khi đang ghi: tắt micro
  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      release();
    };
  }, [release]);

  const start = async (nextPart) => {
    // Đang chờ người dùng cho phép micro thì bỏ qua lần bấm thêm
    if (startingRef.current || sessionRef.current) return true;
    startingRef.current = true;
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      if (!mountedRef.current) {
        stream.getTracks().forEach((t) => t.stop());
        return true;
      }
      const context = new AudioContext();
      const node = context.createAnalyser();
      node.fftSize = 1024;
      context.createMediaStreamSource(stream).connect(node);

      const recorder = new MediaRecorder(stream);
      const chunks = [];
      recorder.ondataavailable = (e) => e.data.size > 0 && chunks.push(e.data);
      sessionRef.current = { stream, context, recorder, chunks };
      recorder.start();
      setAnalyser(node);
      setPart(nextPart);
      return true;
    } catch {
      return false;
    } finally {
      startingRef.current = false;
    }
  };

  const stop = () =>
    new Promise((resolve) => {
      const session = sessionRef.current;
      if (!session || session.recorder.state === "inactive") {
        resolve(null);
        return;
      }
      const { recorder, chunks } = session;
      recorder.onstop = () => {
        release();
        setPart(null);
        setAnalyser(null);
        const blob = new Blob(chunks, { type: recorder.mimeType || "audio/webm" });
        resolve({ url: URL.createObjectURL(blob), blob });
      };
      recorder.stop();
    });

  return { part, analyser, start, stop };
}
