import GuideLayout from "../../../components/Guide/GuideLayout";
import { REVIEWER_ACCENT } from "../../../constants/theme";
import { CONTRIBUTION_GUIDE } from "./guideContent";

// Trang "Hướng dẫn duyệt đóng góp" cho Reviewer (khung chung ở components/Guide)
export default function ContributionGuide() {
  return <GuideLayout guide={CONTRIBUTION_GUIDE} accent={REVIEWER_ACCENT} />;
}
