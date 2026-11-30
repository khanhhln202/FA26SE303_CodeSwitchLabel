import { useEffect, useRef, useState } from "react";
import { Navigate, useNavigate } from "react-router-dom";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useFormik } from "formik";
import { toast } from "sonner";
import * as Yup from "yup";
import { AlertCircle, ArrowLeft, ArrowRight, Check } from "lucide-react";
import { getPostLoginPath } from "../../../constants/auth";
import { PROVINCES } from "../../../constants/provinces";
import { getActiveConsentApi, uploadConsentDocumentApi } from "../../../services/consentApi";
import { createConsentPdf } from "../../../utils/consentPdf";
import { googleLoginApi, registerSpeakerApi } from "../../../services/authApi";
import { getCurrentUser, saveSession } from "../../../utils/authStorage";
import { REGISTER_SPEAKER_API, GOOGLE_LOGIN_API, GET_ME_API, GET_ACTIVE_CONSENT_API } from "../../../utils/queryKey";
import AuthSplitLayout from "../../../components/Auth/AuthSplitLayout";
import AuthTabs from "../../../components/Auth/AuthTabs";
import GoogleSignInButton from "../../../components/Auth/GoogleSignInButton";
import SignaturePad from "../../../components/Auth/SignaturePad";
import ConsentPaper from "../../../components/Consent/ConsentPaper";
import {
  FormField, TextInput, PasswordInput, SelectInput, SegmentedInput, PrimaryButton, Divider,
} from "../../../components/Auth/FormControls";

/**
 * Đăng ký 3 bước: 1. Tài khoản -> 2. Hồ sơ người đọc -> 3. Cam kết + chữ ký.
 * API: POST /api/auth/register-speaker - gửi tài khoản + speakerProfile (backend lưu hồ sơ luôn,
 * nên không phải qua màn /onboarding nữa).
 * Cam kết: hiện như tờ "Giấy đồng ý" - nội dung lấy từ GET /api/consent (bản đang hiệu lực), phần
 * thông tin tình nguyện viên FE tự điền từ bước 1-2. Đồng ý gửi kèm khi đăng ký
 * (consentAccepted + consentVersion + signatureDataUrl là ảnh chữ ký dạng data URL).
 * Sau khi tạo tài khoản: FE dựng tờ giấy đã điền + chữ ký thành PDF, gửi POST /api/auth/consent
 * (trường document). Gửi PDF lỗi thì vẫn vào app - ký lại được ở trang Hồ sơ.
 */

const STEPS = ["Tài khoản", "Hồ sơ", "Cam kết"];

// API nhận Male / Female / Other
const GENDERS = [
  { value: "Male", label: "Nam" },
  { value: "Female", label: "Nữ" },
  { value: "Other", label: "Khác" },
];

const OCCUPATIONS = [
  { value: "Student", label: "Sinh viên" },
  { value: "Employed", label: "Đi làm" },
  { value: "Other", label: "Khác" },
];

const REGIONS = [
  { value: "North", label: "Miền Bắc" },
  { value: "Central", label: "Miền Trung" },
  { value: "South", label: "Miền Nam" },
];

// "" = chưa có chứng chỉ; còn lại là điểm IELTS 3.0 -> 9.0 (bước 0.5)
const ENGLISH_LEVELS = [
  { value: "", label: "Chưa có" },
  ...Array.from({ length: 13 }, (_, i) => {
    const score = (3 + i * 0.5).toFixed(1);
    return { value: score, label: score };
  }),
];

const CURRENT_YEAR = new Date().getFullYear();

const accountSchema = Yup.object({
  fullName: Yup.string()
    .trim()
    .required("Vui lòng nhập họ và tên")
    .min(2, "Họ và tên quá ngắn")
    .max(100, "Họ và tên tối đa 100 ký tự")
    .matches(/^[\p{L}\s]+$/u, "Họ và tên chỉ gồm chữ cái và khoảng trắng"),
  email: Yup.string().trim().required("Vui lòng nhập email").email("Email không đúng định dạng"),
  password: Yup.string()
    .required("Vui lòng nhập mật khẩu")
    .min(8, "Mật khẩu ít nhất 8 ký tự")
    .max(128, "Mật khẩu tối đa 128 ký tự")
    .matches(/[A-Za-z]/, "Mật khẩu cần có chữ cái")
    .matches(/\d/, "Mật khẩu cần có chữ số"),
});

const profileSchema = Yup.object({
  gender: Yup.string().required("Vui lòng chọn giới tính").oneOf(GENDERS.map((g) => g.value)),
  // Giấy đồng ý yêu cầu tình nguyện viên đủ 18 tuổi
  birthYear: Yup.number()
    .typeError("Năm sinh phải là số")
    .required("Vui lòng nhập năm sinh")
    .integer("Năm sinh phải là số nguyên")
    .min(1940, "Năm sinh không hợp lệ")
    .max(CURRENT_YEAR - 18, "Bạn cần đủ 18 tuổi để tham gia"),
  phone: Yup.string().trim().matches(/^0\d{9}$/, "Số điện thoại gồm 10 chữ số, bắt đầu bằng 0"),
  province: Yup.string().required("Vui lòng chọn tỉnh / thành phố"),
  occupation: Yup.string().required("Vui lòng chọn nghề nghiệp").oneOf(OCCUPATIONS.map((o) => o.value)),
  major: Yup.string().trim().max(100, "Chuyên ngành tối đa 100 ký tự"),
});

const consentSchema = Yup.object({
  isAdult: Yup.boolean().oneOf([true], "Vui lòng xác nhận bạn đủ 18 tuổi"),
  signature: Yup.string().nullable().required("Vui lòng ký tên"),
  agreed: Yup.boolean().oneOf([true], "Vui lòng xác nhận đồng ý"),
});

const SCHEMAS = [accountSchema, profileSchema, consentSchema];

function Stepper({ step }) {
  return (
    <ol className="mt-5 flex items-center" aria-label="Các bước đăng ký">
      {STEPS.map((label, i) => {
        const done = i < step;
        const current = i === step;
        return (
          <li key={label} className={`flex items-center ${i < STEPS.length - 1 ? "flex-1" : ""}`}>
            <span className="flex items-center gap-1.5 shrink-0" aria-current={current ? "step" : undefined}>
              <span
                className={`w-6 h-6 rounded-full flex items-center justify-center type-caption font-emphasis transition-colors ${
                  done || current
                    ? "bg-[var(--auth-brand)] text-white"
                    : "border border-[var(--auth-border-strong)] text-[var(--auth-faint)]"
                }`}
              >
                {done ? <Check className="w-3.5 h-3.5" strokeWidth={3} /> : i + 1}
              </span>
              <span
                className={`type-meta font-label ${
                  current ? "text-[var(--auth-heading)]" : done ? "text-[var(--auth-brand-hover)]" : "text-[var(--auth-faint)]"
                }`}
              >
                {label}
              </span>
            </span>
            {i < STEPS.length - 1 && (
              <span className={`flex-1 h-0.5 mx-2 rounded-full ${done ? "bg-[var(--auth-brand)]" : "bg-[var(--auth-border)]"}`} />
            )}
          </li>
        );
      })}
    </ol>
  );
}

function SecondaryButton({ children, ...props }) {
  return (
    <button
      type="button"
      {...props}
      className="h-[46px] px-4 rounded-xl border border-[var(--auth-border)] bg-white type-button text-[var(--auth-heading)] inline-flex items-center justify-center gap-1.5 cursor-pointer transition-colors hover:bg-[var(--auth-field)] shrink-0"
    >
      {children}
    </button>
  );
}

const formatToday = () =>
  new Date().toLocaleDateString("vi-VN", { day: "2-digit", month: "2-digit", year: "numeric" });

// Ô tích dùng chung cho "đủ 18 tuổi" và "đồng ý"
function CheckRow({ name, checked, onChange, onBlur, error, children }) {
  return (
    <div>
      <label className="flex items-start gap-2.5 type-ui text-[var(--auth-body)] cursor-pointer">
        <input type="checkbox" name={name} checked={checked} onChange={onChange} onBlur={onBlur} className="peer sr-only" />
        <span
          className={`mt-0.5 w-[18px] h-[18px] shrink-0 rounded-[5px] border flex items-center justify-center transition-colors peer-focus-visible:ring-3 peer-focus-visible:ring-[var(--auth-brand-ring)] ${
            checked
              ? "bg-[var(--auth-brand)] border-[var(--auth-brand)] text-white"
              : error ? "border-[var(--auth-error)] bg-white" : "border-[var(--auth-border)] bg-white"
          }`}
          aria-hidden="true"
        >
          {checked && <Check className="w-3 h-3" strokeWidth={3} />}
        </span>
        <span>{children}</span>
      </label>
      {error && <p className="type-caption text-[var(--auth-error)] mt-1.5 ml-7" role="alert">{error}</p>}
    </div>
  );
}

// Thông tin tình nguyện viên in trên tờ giấy đồng ý
const paperInfoOf = (values) => ({
  fullName: values.fullName.trim(),
  gender: values.gender,
  birthYear: values.birthYear,
  region: values.region,
  phone: values.phone.trim(),
  email: values.email.trim().toLowerCase(),
  isAdult: values.isAdult,
});

export default function Register() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [step, setStep] = useState(0);
  // Bước 3: phải cuộn đọc hết bản cam kết mới được ký
  const [readToEnd, setReadToEnd] = useState(false);
  // Đang dựng PDF giấy đồng ý (trước khi gọi API đăng ký)
  const [isPreparing, setIsPreparing] = useState(false);
  // Bản giấy chờ gửi sau khi có token: { version, signatureDataUrl, document }
  const pendingPaperRef = useRef(null);
  const paperFailedRef = useRef(false);

  // Bản cam kết đang hiệu lực - null (404) = chưa có bản nào, không cho bấm đồng ý
  const { data: consent, isLoading: consentLoading, isError: consentError, refetch: refetchConsent } = useQuery({
    queryKey: [GET_ACTIVE_CONSENT_API],
    queryFn: getActiveConsentApi,
    staleTime: 10 * 60 * 1000,
  });
  const consentTitle = consent?.title || "Bản cam kết";
  // Bản cam kết ngắn, không cần cuộn -> coi như đã đọc hết
  const consentBoxRef = useRef(null);
  useEffect(() => {
    const el = consentBoxRef.current;
    if (step === 2 && consent && el && el.scrollHeight <= el.clientHeight + 8) setReadToEnd(true);
  }, [step, consent]);

  // Mutation đăng ký - thành công thì đăng nhập luôn rồi vào trang của vai
  const { mutate: register, isPending: isRegistering, error: registerError, reset: clearRegisterError } = useMutation({
    mutationKey: [REGISTER_SPEAKER_API],
    mutationFn: registerSpeakerApi,
    onSuccess: async (data) => {
      saveSession(data);
      queryClient.setQueryData([GET_ME_API], data.user);
      // Có token rồi mới gửi được bản giấy - lỗi thì báo nhẹ, không chặn vào app
      if (pendingPaperRef.current) {
        try {
          await uploadConsentDocumentApi(pendingPaperRef.current);
        } catch {
          toast.warning("Chưa lưu được bản giấy đồng ý. Bạn có thể ký lại ở trang Hồ sơ.");
        }
        pendingPaperRef.current = null;
      } else if (paperFailedRef.current) {
        toast.warning("Chưa tạo được bản giấy đồng ý. Bạn có thể ký lại ở trang Hồ sơ.");
      }
      toast.success(`Chào mừng ${data.user.fullName}! Bắt đầu ghi âm thôi.`);
      navigate(getPostLoginPath(data.user), { replace: true });
    },
    // Trùng email (409), dữ liệu không hợp lệ (400), mất mạng... -> hiện khung lỗi ngay trên form, không dùng toast
  });

  // Đăng ký / đăng nhập bằng Google - email chưa có tài khoản thì backend tạo tài khoản Speaker
  // (dưới form đã ghi "Bằng việc tiếp tục, bạn đồng ý với Điều khoản..." nên gửi consentAccepted)
  const { mutate: googleLogin, isPending: isGoogleLoggingIn, error: googleError, reset: clearGoogleError } = useMutation({
    mutationKey: [GOOGLE_LOGIN_API],
    mutationFn: googleLoginApi,
    onSuccess: (data) => {
      saveSession(data);
      queryClient.setQueryData([GET_ME_API], data.user);
      toast.success(`Chào mừng ${data.user.fullName}!`);
      // Speaker mới chưa có hồ sơ -> /onboarding; tài khoản sẵn có -> trang của vai
      navigate(getPostLoginPath(data.user), { replace: true });
    },
  });
  const handleGoogleCredential = (credential) => {
    if (registerError) clearRegisterError();
    // Có bản cam kết thì ghi đúng mã; chưa tải được thì để server ghi theo bản đang hiệu lực
    googleLogin({ credential, consentAccepted: true, ...(consent ? { consentVersion: consent.version } : {}) });
  };
  const authError = registerError || googleError;

  const formik = useFormik({
    initialValues: {
      fullName: "", email: "", password: "",
      gender: "", birthYear: "", phone: "", province: "", occupation: "", major: "", englishLevel: "", region: "",
      isAdult: false, signature: null, agreed: false,
    },
    // Mỗi bước chỉ kiểm tra các trường của bước đó
    validationSchema: SCHEMAS[step],
    onSubmit: async (values, helpers) => {
      if (step < STEPS.length - 1) {
        helpers.setTouched({}, false);
        setStep(step + 1);
        return;
      }
      if (isRegistering || isPreparing) return;
      // Dựng PDF trước (không cần mạng); lỗi thì vẫn đăng ký, chỉ gửi chữ ký không kèm file
      setIsPreparing(true);
      const paperFile = await createConsentPdf({ doc: consent, info: paperInfoOf(values), signatureDataUrl: values.signature })
        .catch(() => null);
      setIsPreparing(false);
      // API bắt buộc có file PDF - không dựng được thì bỏ qua bước gửi giấy, báo người dùng ký lại ở Hồ sơ
      pendingPaperRef.current = paperFile
        ? { version: consent.version, signatureDataUrl: values.signature, document: paperFile }
        : null;
      paperFailedRef.current = !paperFile;

      const phone = values.phone.trim();
      register({
        fullName: values.fullName.trim(),
        email: values.email.trim().toLowerCase(),
        password: values.password,
        ...(phone && { phone }),
        speakerProfile: {
          gender: values.gender,
          birthYear: Number(values.birthYear),
          province: values.province,
          occupation: values.occupation,
          major: values.major.trim() || null,
          englishLevel: values.englishLevel ? Number(values.englishLevel) : null,
          region: values.region || null,
        },
        consentAccepted: true,
        consentVersion: consent.version,
        signatureDataUrl: values.signature,
      });
    },
  });

  // Đã đăng nhập -> không cần đăng ký, vào thẳng trang của vai
  const sessionUser = getCurrentUser();
  if (sessionUser) return <Navigate to={getPostLoginPath(sessionUser)} replace />;

  const errorOf = (name) => (formik.touched[name] && formik.errors[name]) || undefined;
  const fieldProps = (name) => ({
    id: name,
    name,
    value: formik.values[name],
    // Gõ lại vào ô nào thì ẩn khung lỗi đăng ký
    onChange: (e) => {
      if (registerError) clearRegisterError();
      if (googleError) clearGoogleError();
      formik.handleChange(e);
    },
    onBlur: formik.handleBlur,
    invalid: Boolean(errorOf(name)),
  });

  const goBack = () => {
    formik.setTouched({}, false);
    setStep((s) => Math.max(0, s - 1));
  };

  const handleConsentScroll = (e) => {
    const el = e.currentTarget;
    if (!readToEnd && el.scrollTop + el.clientHeight >= el.scrollHeight - 8) setReadToEnd(true);
  };

  const canFinish =
    Boolean(consent) && readToEnd && formik.values.isAdult && Boolean(formik.values.signature) && formik.values.agreed;
  const isFinishing = isPreparing || isRegistering;

  return (
    <AuthSplitLayout
      centeredCard
      footer={<>Bằng việc tiếp tục, bạn đồng ý với Điều khoản sử dụng và Chính sách bảo mật.</>}
    >
      <h1 className="text-center text-[26px] leading-9 font-emphasis tracking-tight text-[var(--auth-heading)]">Bắt đầu đóng góp giọng nói</h1>
      <AuthTabs active="register" />
      <Stepper step={step} />

      {/* Cả 3 bước cùng chiều cao (bằng bước Cam kết) để khung không nhảy khi chuyển bước; nút luôn ở đáy */}
      <div className="mt-5 flex flex-col min-h-[var(--register-step-h)]" style={{ "--register-step-h": "460px" }}>
      <form onSubmit={formik.handleSubmit} noValidate className="flex-1 flex flex-col gap-3.5">
        {/* Lỗi đăng ký hiện ngay trong form (cùng kiểu trang Đăng nhập) */}
        {authError && (
          <div role="alert" className="flex items-start gap-2 rounded-xl border border-[#F3C9C9] bg-[#FDEAEA] px-3 py-2.5 text-[#9F2D2D]">
            <AlertCircle className="w-4 h-4 mt-0.5 shrink-0" />
            <div className="min-w-0">
              <p className="type-meta font-emphasis">{authError.message}</p>
              {registerError && step > 0 && (
                <button type="button" onClick={() => setStep(0)} className="mt-0.5 type-caption font-label underline cursor-pointer">
                  Sửa thông tin tài khoản
                </button>
              )}
            </div>
          </div>
        )}

        {/* BƯỚC 1 - TÀI KHOẢN */}
        {step === 0 && (
          <>
            <FormField id="fullName" label="Họ và tên" error={errorOf("fullName")}>
              <TextInput {...fieldProps("fullName")} autoComplete="name" placeholder="Nguyễn Văn A" />
            </FormField>
            <FormField id="email" label="Email" error={errorOf("email")}>
              <TextInput {...fieldProps("email")} type="email" autoComplete="email" placeholder="ban@gmail.com" />
            </FormField>
            <FormField id="password" label="Mật khẩu" error={errorOf("password")} hint="Tối thiểu 8 ký tự, gồm chữ cái và số.">
              <PasswordInput {...fieldProps("password")} autoComplete="new-password" placeholder="Tạo mật khẩu" />
            </FormField>
            <PrimaryButton type="submit" disabled={isGoogleLoggingIn} className="mt-auto">
              {/* Bọc span chữ trắng: AuthSplitLayout ép mọi nút có icon svg thành chữ đen */}
              <span className="inline-flex items-center gap-2 text-white">Tiếp tục <ArrowRight className="w-4 h-4" /></span>
            </PrimaryButton>
          </>
        )}

        {/* BƯỚC 2 - HỒ SƠ NGƯỜI ĐỌC (cùng trường với trang Hồ sơ) */}
        {step === 1 && (
          <>
            <p className="type-meta text-[var(--auth-body)] -mt-1">
              Thông tin giúp phân loại giọng nói cho nghiên cứu. Bạn có thể sửa lại trong Hồ sơ.
            </p>
            <FormField id="gender" label="Giới tính" required error={errorOf("gender")}>
              <SegmentedInput
                name="gender"
                options={GENDERS}
                value={formik.values.gender}
                onChange={(name, value) => {
                  formik.setFieldValue(name, value);
                  formik.setFieldTouched(name, true, false);
                }}
                invalid={Boolean(errorOf("gender"))}
              />
            </FormField>

            <div className="grid grid-cols-2 gap-3">
              <FormField id="birthYear" label="Năm sinh" required error={errorOf("birthYear")}>
                <TextInput {...fieldProps("birthYear")} inputMode="numeric" maxLength={4} placeholder="2003" />
              </FormField>
              <FormField id="phone" label="Số điện thoại" optionalText="· tuỳ chọn" error={errorOf("phone")}>
                <TextInput {...fieldProps("phone")} type="tel" inputMode="numeric" maxLength={10} autoComplete="tel" placeholder="0901234567" />
              </FormField>
            </div>

            <div className="grid grid-cols-2 gap-3">
              <FormField id="province" label="Tỉnh / Thành phố" required error={errorOf("province")}>
                <SelectInput {...fieldProps("province")} options={PROVINCES} placeholder="Chọn" />
              </FormField>
              <FormField id="region" label="Giọng gần nhất" optionalText="· tuỳ chọn">
                <SelectInput {...fieldProps("region")} options={REGIONS} placeholder="Chọn" />
              </FormField>
            </div>

            <FormField id="occupation" label="Nghề nghiệp" required error={errorOf("occupation")}>
              <SegmentedInput
                name="occupation"
                options={OCCUPATIONS}
                value={formik.values.occupation}
                onChange={(name, value) => {
                  formik.setFieldValue(name, value);
                  formik.setFieldTouched(name, true, false);
                }}
                invalid={Boolean(errorOf("occupation"))}
              />
            </FormField>

            <div className="grid grid-cols-2 gap-3">
              <FormField id="major" label="Chuyên ngành" optionalText="· tuỳ chọn" error={errorOf("major")}>
                <TextInput {...fieldProps("major")} placeholder="Công nghệ thông tin..." />
              </FormField>
              <FormField id="englishLevel" label="IELTS" optionalText="· tuỳ chọn">
                <SelectInput {...fieldProps("englishLevel")} options={ENGLISH_LEVELS} />
              </FormField>
            </div>

            <div className="flex gap-2.5 mt-auto pt-1">
              <SecondaryButton onClick={goBack}>
                <ArrowLeft className="w-4 h-4" /> Quay lại
              </SecondaryButton>
              <PrimaryButton type="submit">
                {/* Bọc span chữ trắng: AuthSplitLayout ép mọi nút có icon svg thành chữ đen */}
              <span className="inline-flex items-center gap-2 text-white">Tiếp tục <ArrowRight className="w-4 h-4" /></span>
              </PrimaryButton>
            </div>
          </>
        )}

        {/* BƯỚC 3 - GIẤY ĐỒNG Ý (nội dung từ API, thông tin tình nguyện viên tự điền) + CHỮ KÝ */}
        {step === 2 && (
          <>
            <div
              ref={consentBoxRef}
              onScroll={handleConsentScroll}
              tabIndex={0}
              aria-label={consentTitle}
              className="max-h-[260px] overflow-y-auto rounded-xl border border-[var(--auth-border)] bg-white px-4 py-3.5 outline-none focus-visible:ring-3 focus-visible:ring-[var(--auth-brand-ring)]"
            >
              {consentLoading && <p className="type-meta text-[var(--auth-faint)]">Đang tải bản cam kết...</p>}
              {consentError && (
                <p className="type-meta text-[var(--auth-body)]">
                  Không tải được bản cam kết.{" "}
                  <button type="button" onClick={() => refetchConsent()} className="font-label underline cursor-pointer">Thử lại</button>
                </p>
              )}
              {!consentLoading && !consentError && !consent && (
                <p className="type-meta text-[var(--auth-body)]">Hệ thống chưa có bản cam kết đang hiệu lực nên chưa tạo tài khoản được. Vui lòng quay lại sau.</p>
              )}
              {consent && <ConsentPaper doc={consent} info={paperInfoOf(formik.values)} signatureDataUrl={formik.values.signature} />}
            </div>
            {consent && (
              <button type="button" onClick={goBack} className="-mt-2 self-start type-caption font-label text-[var(--auth-brand-hover)] underline cursor-pointer">
                Sửa thông tin tình nguyện viên
              </button>
            )}
            {!readToEnd && (
              <p className="type-caption text-[var(--auth-faint)] -mt-2">Cuộn đọc hết giấy đồng ý để ký tên.</p>
            )}

            <CheckRow
              name="isAdult"
              checked={formik.values.isAdult}
              onChange={formik.handleChange}
              onBlur={formik.handleBlur}
              error={errorOf("isAdult")}
            >
              Tôi xác nhận mình đủ 18 tuổi trở lên.
            </CheckRow>

            <FormField id="signature" label="Chữ ký của bạn" required error={errorOf("signature")}>
              <div className={readToEnd ? "" : "opacity-50 pointer-events-none"} aria-disabled={!readToEnd}>
                <SignaturePad
                  height={104}
                  invalid={Boolean(errorOf("signature"))}
                  onChange={(dataUrl) => {
                    // Nét ký đầu tiên -> cuộn giấy xuống cuối để thấy chữ ký hiện trong mục "Chữ ký tình nguyện viên"
                    if (dataUrl && !formik.values.signature) {
                      consentBoxRef.current?.scrollTo({ top: consentBoxRef.current.scrollHeight, behavior: "smooth" });
                    }
                    formik.setFieldValue("signature", dataUrl);
                    if (dataUrl) formik.setFieldTouched("signature", true, false);
                  }}
                />
              </div>
            </FormField>
            <p className="type-caption text-[var(--auth-faint)] -mt-2">Ngày ký: {formatToday()}</p>

            <CheckRow
              name="agreed"
              checked={formik.values.agreed}
              onChange={formik.handleChange}
              onBlur={formik.handleBlur}
              error={errorOf("agreed")}
            >
              Tôi đã đọc, hiểu và tự nguyện đồng ý với giấy đồng ý trên.
            </CheckRow>

            <div className="flex gap-2.5 mt-auto pt-1">
              <SecondaryButton onClick={goBack}>
                <ArrowLeft className="w-4 h-4" /> Quay lại
              </SecondaryButton>
              <PrimaryButton type="submit" disabled={!canFinish || isFinishing}>
                {isPreparing ? "Đang tạo giấy đồng ý..." : isRegistering ? "Đang tạo tài khoản..." : "Tạo tài khoản"}
              </PrimaryButton>
            </div>
          </>
        )}
      </form>

      {/* Google chỉ hiện ở bước 1 - đăng ký Google không qua 3 bước */}
      {step === 0 && (
        <>
          <Divider>hoặc</Divider>
          <GoogleSignInButton onCredential={handleGoogleCredential} pending={isGoogleLoggingIn} />
        </>
      )}
      </div>
    </AuthSplitLayout>
  );
}
