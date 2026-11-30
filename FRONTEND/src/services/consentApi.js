import { httpClient } from "../utils/setting";

// Bản cam kết đang hiệu lực: GET /api/consent (không cần đăng nhập)
// Trả về { version, title, body (giữ xuống dòng - hiện bằng white-space: pre-wrap), effectiveFrom, isActive }
// 404 consent_document_missing = chưa có bản nào hiệu lực -> trả null, UI không cho bấm đồng ý
export const getActiveConsentApi = async () => {
  try {
    const response = await httpClient.get("/api/consent", { skipAuthRedirect: true });
    return response.data;
  } catch (error) {
    if (error.response?.status === 404) return null;
    const message = error.response?.data?.title || "Không tải được bản cam kết!";
    throw new Error(message, { cause: error });
  }
};

// Bản cam kết mình đã đồng ý: GET /api/me/consent
// Trả về { userId, version, acceptedAt, documentKey, documentName }; 204 = chưa từng đồng ý -> null
export const getMyConsentApi = async () => {
  try {
    const response = await httpClient.get("/api/me/consent");
    return response.status === 204 || !response.data ? null : response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không tải được thông tin cam kết!";
    throw new Error(message, { cause: error });
  }
};

// Nội dung một phiên bản cụ thể (kể cả bản cũ): GET /api/consent/{version}
export const getConsentByVersionApi = async (version) => {
  try {
    const response = await httpClient.get(`/api/consent/${encodeURIComponent(version)}`);
    return response.data;
  } catch (error) {
    const message = error.response?.data?.title || "Không tải được bản cam kết!";
    throw new Error(message, { cause: error });
  }
};

// Ký cam kết: POST /api/me/consent
// values: { consentAccepted: true, consentVersion, signatureDataUrl (ảnh PNG dạng data URL) }
// 422 consent_version_unknown = mã phiên bản không có; 404 = chưa có bản nào hiệu lực
export const recordConsentApi = async (values) => {
  try {
    const response = await httpClient.post("/api/me/consent", values);
    return response.data;
  } catch (error) {
    const message = error.response?.data?.detail || error.response?.data?.title || "Không ký được bản cam kết!";
    throw new Error(message, { cause: error });
  }
};

// Gửi bản giấy đồng ý đã điền + chữ ký: POST /api/auth/consent (multipart, gọi sau khi đăng nhập)
// values: { version, signatureDataUrl, document (File PDF do FE tạo, tối đa 10 MB) } -> 204
// version + document bắt buộc; backend lưu nguyên file, không tự ghép chữ ký (signatureDataUrl chỉ để tương thích)
export const uploadConsentDocumentApi = async ({ version, signatureDataUrl, document }) => {
  const form = new FormData();
  form.append("Version", version);
  form.append("SignatureDataUrl", signatureDataUrl);
  if (document) form.append("document", document);
  try {
    // Ghi đè Content-Type JSON mặc định để trình duyệt tự gắn boundary của multipart
    await httpClient.post("/api/auth/consent", form, { headers: { "Content-Type": "multipart/form-data" } });
  } catch (error) {
    const message = error.response?.data?.detail || error.response?.data?.title || "Không lưu được bản giấy đồng ý!";
    throw new Error(message, { cause: error });
  }
};

// Nguyên bản PDF cam kết đã ký của chính mình: GET /api/me/consent/document -> Blob PDF
// 404 / 422 = chưa có bản giấy (vd. ký trước khi có tính năng nộp PDF) -> null, UI hiện tờ giấy dựng lại
export const getMyConsentDocumentApi = async () => {
  try {
    const response = await httpClient.get("/api/me/consent/document", { responseType: "blob" });
    return response.data;
  } catch (error) {
    if ([404, 422].includes(error.response?.status)) return null;
    throw new Error("Không tải được bản PDF đã ký!", { cause: error });
  }
};
