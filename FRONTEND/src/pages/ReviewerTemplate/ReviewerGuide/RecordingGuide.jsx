import GuideLayout from "../../../components/Guide/GuideLayout";
import { REVIEWER_ACCENT } from "../../../constants/theme";
import { RECORDING_GUIDE } from "./guideContent";

// Trang "Hướng dẫn duyệt ghi âm" cho Reviewer (khung chung ở components/Guide)
export default function RecordingGuide() {
  return <GuideLayout guide={RECORDING_GUIDE} accent={REVIEWER_ACCENT} />;
}
