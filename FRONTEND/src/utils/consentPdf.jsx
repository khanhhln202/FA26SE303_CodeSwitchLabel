import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import ConsentPaper from "../components/Consent/ConsentPaper";

/**
 * Dựng tờ giấy đồng ý đã điền + chữ ký thành file PDF (A4) ngay trên trình duyệt,
 * để gửi kèm POST /api/auth/consent (trường `document`, tối đa 10 MB).
 * jspdf + html2canvas-pro chỉ tải khi cần (không làm nặng bundle trang khác).
 */
export async function createConsentPdf({ doc, info, signatureDataUrl, signedAt = new Date() }) {
  const [{ default: html2canvas }, { jsPDF }] = await Promise.all([import("html2canvas-pro"), import("jspdf")]);

  // Vẽ tờ giấy ngoài màn hình, rộng đúng khổ A4 ở 96dpi
  const host = document.createElement("div");
  host.style.cssText = "position:fixed;left:-10000px;top:0;width:794px;background:#fff;";
  document.body.appendChild(host);
  const root = createRoot(host);

  try {
    flushSync(() => {
      root.render(<ConsentPaper doc={doc} info={info} signatureDataUrl={signatureDataUrl} signedAt={signedAt} print />);
    });
    // Chờ ảnh chữ ký tải xong rồi mới chụp
    await Promise.all(
      [...host.querySelectorAll("img")].map((img) =>
        img.complete ? null : new Promise((resolve) => { img.onload = resolve; img.onerror = resolve; }),
      ),
    );

    const canvas = await html2canvas(host, { scale: 2, backgroundColor: "#ffffff" });

    // Cắt ảnh dài thành từng trang A4, chừa lề trên/dưới 15mm
    const pdf = new jsPDF({ unit: "mm", format: "a4" });
    const pageW = 210;
    const margin = 15;
    const pxPerMm = canvas.width / pageW;
    const pagePx = Math.floor((297 - margin * 2) * pxPerMm);
    const srcCtx = canvas.getContext("2d", { willReadFrequently: true });
    // Dòng ảnh toàn màu trắng = khe giữa hai dòng chữ -> cắt trang ở đó để không chém ngang chữ
    const isBlankRow = (y) => {
      const data = srcCtx.getImageData(0, y, canvas.width, 1).data;
      for (let i = 0; i < data.length; i += 4) if (data[i] < 245 || data[i + 1] < 245 || data[i + 2] < 245) return false;
      return true;
    };
    const slice = document.createElement("canvas");
    slice.width = canvas.width;

    for (let y = 0, page = 0; y < canvas.height; page += 1) {
      let h = Math.min(pagePx, canvas.height - y);
      if (y + h < canvas.height) {
        let cut = y + h;
        const lowest = y + Math.floor(h * 0.75);
        while (cut > lowest && !isBlankRow(cut)) cut -= 1;
        if (cut > lowest) h = cut - y;
      }
      slice.height = h;
      const ctx = slice.getContext("2d");
      ctx.fillStyle = "#ffffff";
      ctx.fillRect(0, 0, slice.width, h);
      ctx.drawImage(canvas, 0, y, canvas.width, h, 0, 0, canvas.width, h);
      if (page > 0) pdf.addPage();
      pdf.addImage(slice.toDataURL("image/jpeg", 0.9), "JPEG", 0, page === 0 ? 0 : margin, pageW, h / pxPerMm);
      y += h;
    }

    const blob = pdf.output("blob");
    return new File([blob], `giay-dong-y-${doc.version}.pdf`, { type: "application/pdf" });
  } finally {
    root.unmount();
    host.remove();
  }
}
