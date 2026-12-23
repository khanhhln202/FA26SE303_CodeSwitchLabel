import GuideLayout from "../../../components/Guide/GuideLayout";
import { SPEAKER_ACCENT } from "../../../constants/theme";
import { RECORD_GUIDE } from "./guideContent";

// Trang "Hướng dẫn ghi âm" cho Speaker (khung chung ở components/Guide)
export default function RecordGuide() {
  return <GuideLayout guide={RECORD_GUIDE} accent={SPEAKER_ACCENT} />;
}
