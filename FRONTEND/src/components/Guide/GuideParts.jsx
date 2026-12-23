import { ArrowRight, Check, X } from "lucide-react";
import CodeSwitchText from "../CodeSwitchText/CodeSwitchText";
import { generatePeaks } from "../../utils/audio";
import { AUDIO_PRIMARY, BORDER_LIGHT, SURFACE_PAGE, TEXT_BODY, TEXT_HEADING } from "../../constants/theme";

/** Phần dựng sẵn cho các trang hướng dẫn (Speaker, Reviewer). */

// Màu "đạt" và "không đạt": khác cả icon lẫn màu, không chỉ dựa vào màu
const GOOD = "#1E7A4F";
const BAD = "#B42318";

// Khối hình: trình đọc màn hình đọc một câu mô tả thay vì đọc từng nút giả
export function Picture({ label, children }) {
  return <div role="img" aria-label={label} className="w-full max-w-xl flex flex-col gap-3 select-none">{children}</div>;
}

// Câu ví dụ: có nhãn [vi]/[en] thì tô màu từ tiếng Anh; đoạn bọc trong *...* là chỗ sai, gạch dưới đỏ
function Sample({ text }) {
  if (text.startsWith("[vi]")) return <CodeSwitchText transcript={text} accent={AUDIO_PRIMARY} />;
  return text.split(/(\*[^*]+\*)/).map((part, i) =>
    part.startsWith("*")
      ? <span key={i} className="underline decoration-2 underline-offset-4" style={{ textDecorationColor: BAD }}>{part.slice(1, -1)}</span>
      : part,
  );
}

// Sóng âm minh hoạ, đoạn cần chú ý được tô nền. Các đoạn tính theo vạch: [từ, đến), tổng WAVE_BARS vạch.
// quiet = đoạn im lặng, marks = đoạn tô nền (mặc định là các đoạn im lặng), noisy = có tiếng ồn nền nên đoạn im lặng vẫn có sóng
const WAVE_BARS = 44;
const WAVE_PEAKS = generatePeaks("huong-dan", WAVE_BARS);
function WaveShape({ quiet, marks = quiet, noisy = false, color }) {
  const within = (ranges, i) => ranges.some(([from, to]) => i >= from && i < to);
  const heightOf = (peak, i) => {
    if (within(quiet, i)) return noisy ? `${18 + ((i * 7) % 5) * 4}%` : 2;
    // Đoạn tô nền mà không im lặng (câu bị cắt): giọng đọc còn to ở sát mép
    return `${within(marks, i) ? 78 : Math.max(22, Math.sqrt(peak) * 80)}%`;
  };
  return (
    <div className="relative h-12 rounded-lg bg-white overflow-hidden flex items-center gap-x-[0.8%]">
      {marks.map(([from, to]) => (
        <span key={from} className="absolute inset-y-0" style={{ left: `${(from / WAVE_BARS) * 100}%`, width: `${((to - from) / WAVE_BARS) * 100}%`, background: `${color}26` }} />
      ))}
      {WAVE_PEAKS.map((peak, i) => (
        <span key={i} className="relative flex-1 rounded-full" style={{ height: heightOf(peak, i), background: within(marks, i) ? color : `${AUDIO_PRIMARY}99` }} />
      ))}
    </div>
  );
}

// Sóng âm kèm chú thích độ dài khoảng lặng. silence = số vạch im lặng mỗi đầu
const SilenceWave = ({ silence, label, color }) => (
  <div className="mt-3" role="img" aria-label={`Sóng âm: im lặng ${label} ở đầu và cuối, giọng đọc ở giữa`}>
    <WaveShape quiet={[[0, silence], [WAVE_BARS - silence, WAVE_BARS]]} color={color} />
    <div className="mt-1 flex justify-between text-meta" style={{ color }}>
      <span>{label}</span><span style={{ color: TEXT_BODY }}>Giọng đọc</span><span>{label}</span>
    </div>
  </div>
);

// Nối từ với nghĩa (hoặc từ sai với từ đúng), cùng kiểu mục "Nghĩa từ" ở trang duyệt câu
const WordPairs = ({ label, items, color }) => (
  <div className="mt-3 flex flex-wrap items-center gap-2">
    <span className="w-full text-meta" style={{ color: TEXT_BODY }}>{label}</span>
    {items.map(([from, to]) => (
      <span key={from} className="h-8 px-3 rounded-lg bg-white inline-flex items-center gap-2 text-ui font-label" style={{ border: `1px solid ${color}40`, color: TEXT_HEADING }}>
        {from} <ArrowRight className="w-3.5 h-3.5" style={{ color }} aria-label="là" /> {to}
      </span>
    ))}
  </div>
);

function Verdict({ good = false, lines, note, wave, pairs }) {
  const color = good ? GOOD : BAD;
  const Icon = good ? Check : X;
  return (
    <div className="px-4 py-3 rounded-xl flex items-start gap-2.5" style={{ background: `${color}0D` }}>
      <Icon className="w-4 h-4 mt-1 shrink-0" strokeWidth={2.75} style={{ color }} role="img" aria-label={good ? "Đúng" : "Sai"} />
      <div className="flex-1 min-w-0">
        {lines.map((line) => <p key={line} className="text-body" style={{ color: TEXT_HEADING }}><Sample text={line} /></p>)}
        <p className="mt-0.5 text-ui" style={{ color }}>{note}</p>
        {wave && <SilenceWave {...wave} color={color} />}
        {pairs && <WordPairs {...pairs} color={color} />}
      </div>
    </div>
  );
}

// So sánh đúng / sai theo từng việc. rows: [{ topic, good, bad }], mỗi bên { lines, note, wave?, pairs? }
export function CompareRows({ rows }) {
  return (
    <div className="space-y-4 md:space-y-2.5">
      {rows.map(({ topic, good, bad }) => (
        <div key={topic} className="grid md:grid-cols-[130px_minmax(0,1fr)_minmax(0,1fr)] gap-2.5">
          <h3 className="md:pt-3 text-body font-label" style={{ color: TEXT_HEADING }}>{topic}</h3>
          <Verdict good {...good} />
          <Verdict {...bad} />
        </div>
      ))}
    </div>
  );
}

// Lưới sóng âm có tên. waves: [{ title, text, good?, quiet, marks?, noisy? }]
export const WaveTiles = ({ waves }) => (
  <ul className="grid sm:grid-cols-2 lg:grid-cols-3 gap-2.5">
    {waves.map(({ title, text, good = false, ...shape }) => {
      const color = good ? GOOD : BAD;
      const Icon = good ? Check : X;
      return (
        <li key={title} className="p-4 rounded-xl" style={{ background: `${color}0D` }}>
          <div aria-hidden="true"><WaveShape {...shape} color={color} /></div>
          <h3 className="mt-3 flex items-center gap-2 text-body font-label" style={{ color: TEXT_HEADING }}>
            <Icon className="w-4 h-4 shrink-0" strokeWidth={2.75} style={{ color }} role="img" aria-label={good ? "Đạt" : "Lỗi"} /> {title}
          </h3>
          <p className="mt-0.5 text-ui" style={{ color: TEXT_BODY }}>{text}</p>
        </li>
      );
    })}
  </ul>
);

// Từ và cách đọc. words: [[từ, cách đọc], ...]
export const WordTiles = ({ words }) => (
  <dl className="grid grid-cols-[repeat(auto-fit,minmax(150px,1fr))] gap-2.5">
    {words.map(([word, reading]) => (
      <div key={word} className="px-4 py-3 rounded-xl" style={{ background: SURFACE_PAGE }}>
        <dt className="text-body font-label" style={{ color: TEXT_HEADING }}>{word}</dt>
        <dd className="text-body" style={{ color: TEXT_BODY }}>{reading}</dd>
      </div>
    ))}
  </dl>
);

// Bảng tra: cột đầu đậm. Màn hình nhỏ thì mỗi dòng xếp dọc. rows: [[ô, ô, ...]], ô = chuỗi hoặc mảng dòng
export const GuideTable = ({ columns, rows }) => (
  <table className="w-full text-left text-body block md:table">
    <thead className="hidden md:table-header-group">
      <tr>{columns.map((name) => <th key={name} scope="col" className="py-2 pr-5 text-ui font-label" style={{ color: TEXT_BODY }}>{name}</th>)}</tr>
    </thead>
    <tbody className="block md:table-row-group">
      {rows.map((cells) => (
        <tr key={String(cells[0])} className="block md:table-row py-3 border-t" style={{ borderColor: BORDER_LIGHT }}>
          {cells.map((cell, i) => (
            <td key={columns[i]} className={`block md:table-cell md:py-3 md:pr-5 align-top ${i ? "" : "font-label md:w-[26%]"}`} style={{ color: i ? TEXT_BODY : TEXT_HEADING }}>
              {i > 1 && <span className="md:hidden text-ui font-label">{columns[i]}:</span>}
              {[].concat(cell).map((line) => <p key={line}><Sample text={line} /></p>)}
            </td>
          ))}
        </tr>
      ))}
    </tbody>
  </table>
);
