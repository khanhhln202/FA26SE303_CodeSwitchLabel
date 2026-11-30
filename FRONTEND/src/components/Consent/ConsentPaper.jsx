/**
 * Tờ "Giấy đồng ý" dùng chung cho bước Cam kết (Đăng ký), popup ký ở Hồ sơ và bản PDF gửi server.
 * - doc: bản cam kết từ API { version, title, body } - body in nguyên văn (chỉ thêm in đậm theo dòng)
 * - info: thông tin tình nguyện viên FE tự điền { fullName, gender, birthYear, region, phone, email, isAdult }
 * - signatureDataUrl: chữ ký vừa vẽ - hiện ngay ở cuối giấy (mục "Chữ ký tình nguyện viên")
 * - signatureFallback: chữ thay cho ảnh khi không có ảnh chữ ký (vd. xem lại bản đã ký - API không trả ảnh)
 * Mục II: nếu body có dòng tiêu đề "II." và "III." thì phần giữa được thay bằng thông tin FE điền;
 * không có thì khối thông tin đặt ở đầu giấy.
 * Màu và font viết inline bằng hex để html2canvas chụp ra PDF giống hệt màn hình.
 */

const GENDER_LABEL = { Male: "Nam", Female: "Nữ", Other: "Khác" };
const REGION_LABEL = { North: "Bắc", Central: "Trung", South: "Nam" };

// Các dòng FE đã tự in (quốc hiệu, tiêu đề, ngày ký, khung chữ ký) -> bỏ nếu body cũng có, tránh in 2 lần
const norm = (s) => s.normalize("NFC").toLowerCase().replace(/[\s.\-–—:]+/g, " ").trim();
const FE_PRINTED = ["cộng hòa xã hội chủ nghĩa việt nam", "cộng hoà xã hội chủ nghĩa việt nam", "độc lập tự do hạnh phúc",
  "chữ ký tình nguyện viên", "(ký và ghi rõ họ tên)"].map(norm);
const isFePrinted = (line, title) => {
  const n = norm(line);
  if (!n) return false;
  return FE_PRINTED.includes(n) || (title && n === norm(title)) || /^tp ?hcm, ngày/.test(n);
};

const INK = "#1F2023";
const MUTED = "#6E7078";
const FAINT = "#9A9CA3";

const SECTION_RE = /^[IVX]+\.\s/;
// Dòng có nhãn "Xxx:" ở đầu (có thể sau ●, –, 1.) -> in đậm phần nhãn (giống file Word).
// Nhãn không chứa dấu chấm để câu dài kết thúc bằng ":" không bị in đậm cả câu.
const LABELED_RE = /^((?:●|•|·|–|-|\d+\.)\s*)?([^:.]{2,80}:)(.*)$/;

function Box({ checked }) {
  return (
    <span
      style={{
        display: "inline-flex", alignItems: "center", justifyContent: "center",
        width: 13, height: 13, border: `1px solid ${INK}`, fontSize: 10, lineHeight: 1,
        marginRight: 6, verticalAlign: "-1px",
      }}
    >
      {checked ? "✓" : ""}
    </span>
  );
}

function Choices({ options, value }) {
  return (
    <span style={{ display: "inline-flex", columnGap: 20, flexWrap: "wrap" }}>
      {Object.entries(options).map(([key, label]) => (
        <span key={key}><Box checked={value === key} />{label}</span>
      ))}
    </span>
  );
}

const dash = (value) => (value === null || value === undefined || value === "" ? "—" : value);

// Một dòng của body: tiêu đề mục in đậm, nhãn đầu dòng in đậm, dòng "–" thụt vào
function BodyLine({ text }) {
  if (!text.trim()) return <div style={{ height: 8 }} />;
  const trimmed = text.trim();
  if (SECTION_RE.test(trimmed)) return <p style={{ fontWeight: 700, margin: "6px 0 2px" }}>{trimmed}</p>;
  const indent = /^[–-]\s/.test(trimmed) ? 18 : 0;
  const m = trimmed.match(LABELED_RE);
  return (
    <p style={{ margin: 0, paddingLeft: indent, textAlign: "justify" }}>
      {m ? <>{m[1] ?? ""}<strong>{m[2]}</strong>{m[3]}</> : trimmed}
    </p>
  );
}

function VolunteerInfo({ info, heading, print }) {
  const row = { display: "grid", gridTemplateColumns: print ? "170px 1fr" : "148px 1fr", gap: 8, padding: "1px 0" };
  return (
    <div style={{ margin: "0 0 4px" }}>
      <p style={{ fontWeight: 700, margin: "6px 0 2px" }}>{heading}</p>
      <div style={row}><span style={{ color: MUTED }}>Họ và tên:</span><strong>{dash(info.fullName)}</strong></div>
      <div style={row}><span style={{ color: MUTED }}>Giới tính:</span><Choices options={GENDER_LABEL} value={info.gender} /></div>
      <div style={row}><span style={{ color: MUTED }}>Năm sinh:</span><span>{dash(info.birthYear)}</span></div>
      <div style={row}><span style={{ color: MUTED }}>Vùng miền/giọng nói:</span><Choices options={REGION_LABEL} value={info.region} /></div>
      <div style={row}><span style={{ color: MUTED }}>Số điện thoại:</span><span>{dash(info.phone)}</span></div>
      <div style={row}><span style={{ color: MUTED }}>Email:</span><span>{dash(info.email)}</span></div>
      <p style={{ margin: "4px 0 0" }}><Box checked={info.isAdult} />Tôi xác nhận mình đủ 18 tuổi trở lên.</p>
    </div>
  );
}

export default function ConsentPaper({ doc, info, signatureDataUrl, signatureFallback, signedAt, print = false }) {
  const size = print ? 14 : 13;
  const date = signedAt ?? new Date();

  // Tách body quanh mục II để chèn thông tin tình nguyện viên đúng chỗ
  const lines = (doc.body ?? "")
    .replace(/\r\n/g, "\n")
    .split("\n")
    .filter((l) => !isFePrinted(l, doc.title) && !/^giấy đồng ý tham gia (vào )?nghiên cứu$/.test(norm(l)));
  // Bỏ dòng trống thừa ở đầu / cuối sau khi lọc
  while (lines.length && !lines[0].trim()) lines.shift();
  while (lines.length && !lines[lines.length - 1].trim()) lines.pop();
  const iSec2 = lines.findIndex((l) => /^II\.\s/.test(l.trim()));
  const iSec3 = iSec2 >= 0 ? lines.findIndex((l, i) => i > iSec2 && /^III\.\s/.test(l.trim())) : -1;
  const hasSlot = iSec2 >= 0 && iSec3 > iSec2;
  const before = hasSlot ? lines.slice(0, iSec2) : [];
  const after = hasSlot ? lines.slice(iSec3) : lines;

  return (
    <div
      style={{
        fontFamily: '"Times New Roman", Times, serif', fontSize: size, lineHeight: 1.55, color: INK,
        background: "#FFFFFF", padding: print ? "56px 64px" : 0,
      }}
    >
      <p style={{ textAlign: "center", fontWeight: 700, margin: 0 }}>CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM</p>
      <p style={{ textAlign: "center", fontWeight: 700, margin: 0 }}>
        <span style={{ borderBottom: `1px solid ${INK}`, paddingBottom: 1 }}>Độc lập - Tự do - Hạnh phúc</span>
      </p>
      <p style={{ textAlign: "center", fontWeight: 700, fontSize: size + 3, textTransform: "uppercase", margin: "18px 0 0" }}>
        {doc.title || "Giấy đồng ý tham gia vào nghiên cứu"}
      </p>
      <p style={{ textAlign: "center", fontStyle: "italic", color: FAINT, fontSize: size - 2, margin: "0 0 12px" }}>
        Phiên bản {doc.version}
      </p>

      {before.map((line, i) => <BodyLine key={`b${i}`} text={line} />)}
      <VolunteerInfo info={info} print={print} heading={hasSlot ? lines[iSec2].trim() : "THÔNG TIN TÌNH NGUYỆN VIÊN"} />
      {after.map((line, i) => <BodyLine key={`a${i}`} text={line} />)}

      {/* Ngày ký + chữ ký: chữ ký vẽ ở khung bên dưới hiện ngay tại đây */}
      <div style={{ marginTop: 14, marginLeft: "auto", width: print ? 300 : 240, textAlign: "center" }}>
        <p style={{ fontStyle: "italic", margin: 0 }}>
          TP.HCM, ngày {date.getDate()} tháng {date.getMonth() + 1} năm {date.getFullYear()}
        </p>
        <p style={{ fontWeight: 700, margin: "2px 0 0" }}>Chữ ký tình nguyện viên</p>
        {signatureDataUrl ? (
          <img src={signatureDataUrl} alt="Chữ ký" style={{ display: "block", height: print ? 90 : 64, maxWidth: "100%", margin: "2px auto" }} />
        ) : (
          <p style={{ fontStyle: "italic", color: signatureFallback ? "#1F5C3F" : FAINT, margin: 0, height: print ? 94 : 68, paddingTop: 2 }}>
            {signatureFallback || "(Ký và ghi rõ họ tên)"}
          </p>
        )}
        <p style={{ fontWeight: 700, margin: 0 }}>{info.fullName}</p>
      </div>
    </div>
  );
}
