import GuideLayout from "../../../components/Guide/GuideLayout";
import { REVIEWER_ACCENT } from "../../../constants/theme";
import { GUIDES } from "./guideContent";

// Trang "Hướng dẫn" cho Reviewer: cách duyệt cặp câu ghi âm và các lỗi phải từ chối (khung chung ở components/Guide)
export default function ReviewerGuide() {
  return <GuideLayout guides={GUIDES} accent={REVIEWER_ACCENT} />;
}
