BEGIN;

UPDATE consent_document
SET is_active = FALSE
WHERE is_active = TRUE;

INSERT INTO consent_document (
    version, title, body, effective_from, is_active, created_at
)
VALUES (
    'v2',
    'GIẤY ĐỒNG Ý THAM GIA NGHIÊN CỨU',
    $consent$CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM
Độc lập - Tự do - Hạnh phúc

GIẤY ĐỒNG Ý THAM GIA VÀO NGHIÊN CỨU

I. THÔNG TIN DỰ ÁN VÀ NHÓM NGHIÊN CỨU
Tên dự án: VECS: A Vietnamese–English Code-Switching Speech Dataset for Vietnamese Automatic Speech Recognition.
Nhóm nghiên cứu (đồng thời là nhóm sở hữu dữ liệu): Truong Thi My Ngoc, Truong Quang Khai, Tran Ngoc My Tien, Le Thuy Thuy Hien, Nguyen Phuoc Nhat Duy, Chau Thanh Duc, Quan Thanh Tho.
Đơn vị công tác:
1. Trường Đại học Bách khoa, Đại học Quốc gia Thành phố Hồ Chí Minh.
2. Trường Đại học Khoa học tự nhiên, Đại học Quốc gia Thành phố Hồ Chí Minh.
Liên hệ: 25N1110955@student.hcmus.edu.vn

II. THÔNG TIN TÌNH NGUYỆN VIÊN
Họ và tên: ..........................................................................................................................................
Giới tính: ☐ Nam    ☐ Nữ    ☐ Khác
Năm sinh: ..........................................................................................................................................
Vùng miền/giọng nói: ☐ Bắc    ☐ Trung    ☐ Nam
Số điện thoại: ....................................................................................................................................
Email: ................................................................................................................................................
☐ Tôi xác nhận mình đủ 18 tuổi trở lên.

III. QUY TRÌNH THỰC HIỆN, RỦI RO VÀ LỢI ÍCH
· Quy trình thu thập: Tình nguyện viên thu âm theo kịch bản do Nhóm nghiên cứu cung cấp, trong môi trường yên tĩnh. Có quyền nghe lại và thu âm lại cho đến khi đạt chất lượng mong muốn.
· Rủi ro và bất tiện:
· Nội dung thu âm: Nghiên cứu hoàn toàn không thu thập hay truy cập các thông tin, cuộc trò chuyện cá nhân/riêng tư của bạn. Tình nguyện viên chỉ cần đọc/nói theo danh sách câu và kịch bản đã được soạn sẵn từ Nhóm nghiên cứu.
· Thời gian và sức khỏe: Nghiên cứu không gây rủi ro lớn hơn các hoạt động giao tiếp hằng ngày. Nhóm nghiên cứu đã thiết kế trang web hỗ trợ ghi âm riêng, cho phép tình nguyện viên hoàn toàn chủ động và linh hoạt về thời gian. Có thể tạm dừng, chia nhỏ các đợt thu âm tùy theo lịch trình cá nhân mà không lo bị quá sức hay mỏi mệt.
· Lợi ích: Đóng góp trực tiếp vào việc xây dựng và phát triển công nghệ nhận dạng giọng nói tự động (ASR) cho cộng đồng ngôn ngữ tiếng Việt.

IV. QUYỀN SỞ HỮU VÀ ĐỒNG Ý CÔNG BỐ BỘ DỮ LIỆU
Tôi tự nguyện tham gia đóng góp dữ liệu giọng nói cho dự án. Tôi đã hiểu rõ và đồng ý với các điều khoản sau:
1. Quyền sở hữu: Toàn bộ dữ liệu thu thập trong dự án (file ghi âm, bản ký âm/transcript và siêu dữ liệu kèm theo) thuộc quyền sở hữu của Nhóm nghiên cứu (07 thành viên nêu ở Mục I). Tôi cho phép Nhóm nghiên cứu sử dụng, xử lý, công bố và phân phối dữ liệu này theo giấy tờ này.
2. Đồng ý công bố: Tôi đồng ý để Nhóm nghiên cứu công bố công khai bộ dữ liệu trên các nền tảng/kho lưu trữ dữ liệu nghiên cứu mở, cũng như trích dẫn, minh họa trong các công trình khoa học (bài báo, hội thảo, tạp chí).
3. Mục đích sử dụng: Dữ liệu được thu thập để nghiên cứu khoa học, huấn luyện, phát triển và đánh giá các mô hình học máy/trí tuệ nhân tạo. Tôi hiểu rằng khi dữ liệu đã được công bố mở, bên thứ ba có thể sử dụng lại theo điều khoản của giấy phép nêu trên và Nhóm nghiên cứu không thể kiểm soát hoàn toàn việc này.
4. Thông tin được công bố và bảo mật danh tính: Họ tên, email và số điện thoại của tôi sẽ không được công bố; tôi chỉ được thể hiện bằng mã số người nói (Speaker ID). Các thông tin như giới tính, năm sinh/độ tuổi và vùng miền có thể được công bố kèm theo dưới dạng siêu dữ liệu. Tôi hiểu rằng giọng nói tự nó có thể mang đặc điểm giúp nhận ra một người.
5. Lưu trữ thông tin cá nhân: Thông tin liên hệ của tôi chỉ được lưu nội bộ, chỉ thành viên Nhóm nghiên cứu được truy cập, và chỉ dùng để quản lý dự án và xử lý yêu cầu của tôi.
6. Tính tự nguyện và quyền rút lui:
· Việc tham gia hoàn toàn tự nguyện, phục vụ khoa học phi lợi nhuận và tình nguyện viên không nhận thù lao tài chính.
· Tôi có quyền dừng tham gia và yêu cầu xóa dữ liệu giọng nói của mình bất kỳ lúc nào trước khi bộ dữ liệu được đóng gói và công bố chính thức, mà không cần nêu lý do, bằng cách liên hệ qua thông tin ở Mục I.
· Sau khi dữ liệu đã được xử lý, đưa vào huấn luyện mô hình hoặc công bố mở, tôi hiểu và đồng ý rằng dữ liệu không thể thu hồi hoặc xóa bỏ.

V. XÁC NHẬN CỦA TÌNH NGUYỆN VIÊN
Tôi đã đọc, hiểu rõ và chấp nhận toàn bộ các điều khoản nêu trên.
TP.HCM, ngày 29 tháng 10 năm 2026
Chữ ký tình nguyện viên
(Ký và ghi rõ họ tên)

INFORMED CONSENT FORM FOR RESEARCH PARTICIPATION
(English translation)

I. PROJECT AND RESEARCH TEAM INFORMATION
Project title: VECS: A Vietnamese–English Code-Switching Speech Dataset for Vietnamese Automatic Speech Recognition.
Research team (also the data owners): Truong Thi My Ngoc, Truong Quang Khai, Tran Ngoc My Tien, Le Thuy Thuy Hien, Nguyen Phuoc Nhat Duy, Chau Thanh Duc, Quan Thanh Tho.
Affiliation:
1. Faculty of Computer Science and Engineering, Ho Chi Minh City University of Technology (HCMUT), Ho Chi Minh City, Vietnam.
2. Vietnam National University Ho Chi Minh City, Ho Chi Minh City, Vietnam.
Contact via: 25N1110955@student.hcmus.edu.vn

II. VOLUNTEER INFORMATION
Full name: .........................................................................................................................................
Gender: ☐ Male    ☐ Female    ☐ Other
Year of birth: .....................................................................................................................................
Region/accent: ☐ North    ☐ Central    ☐ South
Phone number: ..................................................................................................................................
Email: ................................................................................................................................................
☐ I confirm that I am at least 18 years old.

III. PROCEDURE, RISKS AND BENEFITS
· Procedure: Volunteers record speech following a script provided by the research team, in a quiet environment. You may listen back and re-record until you are satisfied with the quality.
· Risks and discomforts:
· Content privacy: The study does NOT collect, access, or record any personal or private conversations/information. Participants are only required to read/speak according to pre-provided sentences and scripts.
· Time flexibility and physical strain: The study poses no risk greater than everyday communication. We have designed a dedicated recording website that allows you full flexibility to manage your recording schedule. You can pause, rest, or split your recording into multiple short sessions at your convenience without feeling overworked or strained.
· Benefits: Your contribution directly supports the development of automatic speech recognition (ASR) technology for the Vietnamese-speaking community.

IV. OWNERSHIP AND CONSENT TO DATASET RELEASE
I voluntarily participate in contributing speech data to this project. I have understood and agree to the following terms:
· Ownership: All data collected in this project (audio recordings, transcripts and accompanying metadata) is owned by the research team (the seven members listed in Section I). I permit the research team to use, process, publish and distribute this data as described in this form.
· Consent to open release: I agree that the research team may publicly release the dataset on open research data platforms/repositories, and may cite and illustrate it in scientific publications (papers, conferences, journals).
· Purpose of use: The data is collected for scientific research and for training, developing and evaluating machine learning/artificial intelligence models. I understand that once the data is openly released, third parties may reuse it under the terms of the above license, and the research team cannot fully control such reuse.
· Published information and identity protection: My name, email and phone number will not be published; I will be represented only by a Speaker ID. Information such as gender, year of birth/age and region may be released as accompanying metadata. I understand that a voice itself may carry characteristics that allow a person to be recognized.
· Storage of personal information: My contact information will be stored internally only, accessible only to research team members, and used solely for project management and for handling my requests.
· Voluntariness and right to withdraw:
· Participation is entirely voluntary, for non-profit scientific purposes, and volunteers receive no financial compensation.
· I may stop participating and request deletion of my speech data at any time before the dataset is packaged and officially released, without giving a reason, by contacting the team via the details in Section I.
· Once the data has been processed, used in model training or openly released, I understand and agree that it cannot be withdrawn or deleted.

V. VOLUNTEER'S CONFIRMATION
I have read, understood and accepted all of the terms above.
Ho Chi Minh City, 29/10/2026
Volunteer's signature
(Sign and write full name)$consent$,
    DATE '2026-10-29',
    TRUE,
    now()
) ON CONFLICT (version) DO NOTHING;

UPDATE consent_document
SET is_active = TRUE
WHERE version = 'v2';

COMMIT;
