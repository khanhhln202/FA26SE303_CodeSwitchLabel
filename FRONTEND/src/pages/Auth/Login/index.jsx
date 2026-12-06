import { useEffect } from "react";
import { Navigate, useLocation, useNavigate, useSearchParams } from "react-router-dom";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useFormik } from "formik";
import { toast } from "sonner";
import * as Yup from "yup";
import { AlertCircle } from "lucide-react";
import { getPostLoginPath, ONBOARDING_PATH, ROLE_HOME_PATH } from "../../../constants/auth";
import { googleLoginApi, loginApi } from "../../../services/authApi";
import { getCurrentUser, saveSession } from "../../../utils/authStorage";
import { LOGIN_API, GOOGLE_LOGIN_API, GET_ME_API } from "../../../utils/queryKey";
import AuthSplitLayout from "../../../components/Auth/AuthSplitLayout";
import AuthTabs from "../../../components/Auth/AuthTabs";
import GoogleSignInButton from "../../../components/Auth/GoogleSignInButton";
import {
  FormField, TextInput, PasswordInput, PrimaryButton, Divider,
} from "../../../components/Auth/FormControls";

const loginSchema = Yup.object({
  email: Yup.string().trim().required("Vui lòng nhập email").email("Email không đúng định dạng"),
  password: Yup.string().required("Vui lòng nhập mật khẩu"),
});

// Trang cần tới sau khi đăng nhập: quay lại trang người dùng định mở (ProtectedRoute gửi qua state.from)
// nếu trang đó thuộc vai của họ; Speaker chưa có hồ sơ vẫn phải qua Onboarding trước.
function getRedirectPath(user, from) {
  const defaultPath = getPostLoginPath(user);
  if (defaultPath === ONBOARDING_PATH) return defaultPath;
  // So theo phần đầu đường dẫn của vai (vd. /task-manager/...), vì trang mặc định có thể là trang con
  const roleRoot = ROLE_HOME_PATH[user.role]?.split("/")[1];
  return from && roleRoot && from.split("/")[1] === roleRoot ? from : defaultPath;
}

export default function Login({ onLoginSuccess }) {
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const from = useLocation().state?.from;

  // Bị interceptor đưa về đây vì token hết hạn (401, URL có ?expired=1) -> báo lý do.
  // id cố định: StrictMode chạy effect 2 lần ở dev cũng chỉ hiện 1 thông báo.
  const isExpiredRedirect = Boolean(searchParams.get("expired"));
  useEffect(() => {
    if (isExpiredRedirect) {
      toast.error("Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.", { id: "session-expired" });
    }
  }, [isExpiredRedirect]);

  const queryClient = useQueryClient();
  // Mutation đăng nhập
  const { mutate: login, isPending: isLoggingIn, error: loginError, reset: clearLoginError } = useMutation({
    mutationKey: [LOGIN_API],
    mutationFn: loginApi,
    onSuccess: (data) => {
      // Lưu token + thông tin người dùng, đưa sẵn user vào cache để header dùng ngay
      saveSession(data);
      queryClient.setQueryData([GET_ME_API], data.user);

      // Chuyển trang ngay - Toaster gắn ở gốc app nên thông báo vẫn hiện tiếp ở trang mới
      toast.success(`Chào mừng ${data.user.fullName}!`);
      if (onLoginSuccess) onLoginSuccess(data.user);
      // Speaker chưa có hồ sơ -> màn Hoàn thiện hồ sơ, còn lại về trang chủ của vai
      navigate(getRedirectPath(data.user, from), { replace: true });
    },
    // Sai email/mật khẩu, tài khoản bị khoá, máy chủ không phản hồi... -> hiện khung lỗi ngay trên form (loginError), không dùng toast
  });

  // Đăng nhập bằng Google - email chưa có tài khoản thì backend tự tạo tài khoản Speaker
  // (dưới form đã ghi "Bằng việc tiếp tục, bạn đồng ý với Điều khoản..." nên gửi consentAccepted)
  const { mutate: googleLogin, isPending: isGoogleLoggingIn, error: googleError, reset: clearGoogleError } = useMutation({
    mutationKey: [GOOGLE_LOGIN_API],
    mutationFn: googleLoginApi,
    onSuccess: (data) => {
      saveSession(data);
      queryClient.setQueryData([GET_ME_API], data.user);
      toast.success(`Chào mừng ${data.user.fullName}!`);
      if (onLoginSuccess) onLoginSuccess(data.user);
      navigate(getRedirectPath(data.user, from), { replace: true });
    },
  });
  const handleGoogleCredential = (credential) => {
    if (loginError) clearLoginError();
    // Không gửi consentVersion -> server ghi theo bản cam kết đang hiệu lực
    googleLogin({ credential, consentAccepted: true });
  };
  const authError = loginError || googleError;

  const formik = useFormik({
    initialValues: { email: "", password: "" },
    validationSchema: loginSchema,
    onSubmit: (values) => {
      if (isLoggingIn) return;
      login({ email: values.email.trim().toLowerCase(), password: values.password });
    },
  });

  // Đã đăng nhập (vd. bấm Back từ trang làm việc về đây) -> vào thẳng trang của vai, không hiện lại form
  const sessionUser = getCurrentUser();
  if (sessionUser) return <Navigate to={getRedirectPath(sessionUser, from)} replace />;

  const errorOf = (name) => (formik.touched[name] && formik.errors[name]) || undefined;
  // Gõ lại vào ô nào thì ẩn khung lỗi đăng nhập
  const handleChange = (e) => {
    if (loginError) clearLoginError();
    if (googleError) clearGoogleError();
    formik.handleChange(e);
  };

  return (
    <AuthSplitLayout
      centeredCard
      footer={<>Bằng việc tiếp tục, bạn đồng ý với Điều khoản sử dụng và Chính sách bảo mật.</>}
    >
      <h1 className="text-center text-[26px] leading-9 font-emphasis tracking-tight text-[var(--auth-heading)]">Chào mừng bạn trở lại</h1>
      <AuthTabs active="login" />

      <form onSubmit={formik.handleSubmit} noValidate className="mt-7 flex flex-col gap-3.5">
        {/* Lỗi đăng nhập hiện ngay trong form như các trang lớn (không tự biến mất) */}
        {authError && (
          <div role="alert" className="flex items-start gap-2 rounded-xl border border-[#F3C9C9] bg-[#FDEAEA] px-3 py-2.5 text-[#9F2D2D]">
            <AlertCircle className="w-4 h-4 mt-0.5 shrink-0" />
            <div className="type-meta">
              <p className="font-emphasis">{authError.message}</p>
              <p>Kiểm tra lại rồi thử lần nữa.</p>
            </div>
          </div>
        )}

        <FormField id="email" label="Email" error={errorOf("email")}>
          <TextInput
            id="email"
            name="email"
            type="email"
            autoComplete="email"
            placeholder="ban@gmail.com"
            value={formik.values.email}
            onChange={handleChange}
            onBlur={formik.handleBlur}
            invalid={Boolean(errorOf("email") || loginError)}
          />
        </FormField>

        <FormField id="password" label="Mật khẩu" error={errorOf("password")}>
          <PasswordInput
            id="password"
            name="password"
            autoComplete="current-password"
            placeholder="Nhập mật khẩu"
            value={formik.values.password}
            onChange={handleChange}
            onBlur={formik.handleBlur}
            invalid={Boolean(errorOf("password") || loginError)}
          />
        </FormField>

        <PrimaryButton type="submit" disabled={isLoggingIn || isGoogleLoggingIn} className="mt-1">
          {isLoggingIn ? "Đang đăng nhập..." : "Đăng nhập"}
        </PrimaryButton>
      </form>
      <Divider>hoặc</Divider>
      <GoogleSignInButton onCredential={handleGoogleCredential} pending={isGoogleLoggingIn} />
      <p className="type-meta mt-5 text-center text-[var(--auth-body)]">
        Cần trợ giúp? Liên hệ quản trị viên.
      </p>
    </AuthSplitLayout>
  );
}
