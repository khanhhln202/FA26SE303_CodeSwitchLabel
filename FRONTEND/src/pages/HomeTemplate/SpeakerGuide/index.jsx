import GuideLayout from "../../../components/Guide/GuideLayout";
import { SPEAKER_ACCENT } from "../../../constants/theme";
import { GUIDES } from "./guideContent";

// Trang "Hướng dẫn" cho Speaker: ghi âm và đóng góp câu (khung chung ở components/Guide)
export default function SpeakerGuide() {
  return <GuideLayout guides={GUIDES} accent={SPEAKER_ACCENT} />;
}
