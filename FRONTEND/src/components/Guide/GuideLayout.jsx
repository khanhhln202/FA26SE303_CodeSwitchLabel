import { Link } from "react-router-dom";
import { ArrowRight } from "lucide-react";
import { BORDER_LIGHT, TEXT_BODY, TEXT_HEADING } from "../../constants/theme";
import { CompareRows, GuideTable, WaveTiles, WordTiles } from "./GuideParts";

/**
 * Khung trang hướng dẫn dùng chung (Speaker, Reviewer): một trang cuộn, mọi thứ hiện sẵn, không phải bấm mở.
 * Các bước (chữ cạnh hình) -> các phần bên dưới (so sánh đúng / sai, bảng, cách đọc từ). Nội dung tĩnh, không gọi API.
 *
 * guide: {
 *   title, intro, action: {label, to},
 *   steps: [{title, text, Scene}],
 *   sections: [{ title, text?, compare | waves | words | table }],  // dữ liệu truyền cho CompareRows | WaveTiles | WordTiles | GuideTable
 * }
 * accent: màu nhấn của vai trò.
 */

const H2 = "text-title font-label";

function ActionLink({ action, accent }) {
  return (
    <Link
      to={action.to}
      className="shrink-0 h-11 px-5 rounded-xl inline-flex items-center gap-2 text-body font-label text-white transition-all hover:brightness-95 outline-none focus-visible:ring-2 focus-visible:ring-offset-2 focus-visible:ring-[#3563C9]"
      style={{ background: accent }}
    >
      {action.label} <ArrowRight className="w-4 h-4" />
    </Link>
  );
}

export default function GuideLayout({ guide, accent }) {
  const { title, intro, action, steps, sections } = guide;
  return (
    <article className="max-w-5xl mx-auto px-5 sm:px-8 py-7 bg-white rounded-2xl text-left font-sans" style={{ border: `1px solid ${BORDER_LIGHT}` }}>
      <header className="flex flex-col sm:flex-row items-start sm:items-center justify-between gap-x-8 gap-y-4">
        <div className="min-w-0">
          <h1 className="text-[24px] leading-8 font-label" style={{ color: TEXT_HEADING }}>{title}</h1>
          <p className="mt-1 text-title" style={{ color: TEXT_BODY }}>{intro}</p>
        </div>
        <ActionLink action={action} accent={accent} />
      </header>

      <section aria-labelledby="guide-steps" className="mt-8">
        <h2 id="guide-steps" className={H2} style={{ color: TEXT_HEADING }}>{steps.length} bước</h2>
        <ol>
          {steps.map(({ title: name, text, Scene }, i) => (
            <li key={name} className="py-6 grid lg:grid-cols-[minmax(0,2fr)_minmax(0,3fr)] items-center gap-x-10 gap-y-4 border-b" style={{ borderColor: BORDER_LIGHT }}>
              <div className="flex items-start gap-3.5">
                <span className="w-8 h-8 shrink-0 rounded-full inline-flex items-center justify-center text-body font-label tabular-nums" style={{ background: `${accent}14`, color: accent }} aria-hidden="true">{i + 1}</span>
                <div className="min-w-0 pt-0.5">
                  <h3 className="text-title font-label" style={{ color: TEXT_HEADING }}>{name}</h3>
                  <p className="mt-1 text-body" style={{ color: TEXT_BODY }}>{text}</p>
                </div>
              </div>
              <div className="min-w-0 flex justify-center"><Scene /></div>
            </li>
          ))}
        </ol>
      </section>

      {sections.map(({ title: name, text, compare, waves, words, table }) => (
        <section key={name} className="mt-9">
          <h2 className={H2} style={{ color: TEXT_HEADING }}>{name}</h2>
          {text && <p className="mt-1 text-body" style={{ color: TEXT_BODY }}>{text}</p>}
          <div className="mt-4">
            {compare && <CompareRows rows={compare} />}
            {waves && <WaveTiles waves={waves} />}
            {words && <WordTiles words={words} />}
            {table && <GuideTable {...table} />}
          </div>
        </section>
      ))}

      <footer className="mt-8 flex justify-end"><ActionLink action={action} accent={accent} /></footer>
    </article>
  );
}
