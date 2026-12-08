import { statusInfo } from "./sourceVideoHelpers";

export default function StatusChip({ status }) {
  const info = statusInfo(status);
  const Icon = info.icon;
  return (
    <span
      className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full border type-caption font-label whitespace-nowrap"
      style={{ backgroundColor: info.bg, borderColor: info.border, color: info.color }}
    >
      <Icon className={`w-3 h-3 ${info.spin ? "animate-spin" : ""}`} />
      {info.label}
    </span>
  );
}
