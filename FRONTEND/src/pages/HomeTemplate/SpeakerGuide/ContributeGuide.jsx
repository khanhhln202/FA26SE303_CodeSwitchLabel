import GuideLayout from "../../../components/Guide/GuideLayout";
import { SPEAKER_ACCENT } from "../../../constants/theme";
import { CONTRIBUTE_GUIDE } from "./guideContent";

// Trang "Hướng dẫn đóng góp" cho Speaker (khung chung ở components/Guide)
export default function ContributeGuide() {
  return <GuideLayout guide={CONTRIBUTE_GUIDE} accent={SPEAKER_ACCENT} />;
}
