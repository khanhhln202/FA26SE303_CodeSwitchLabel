import { readFileSync, writeFileSync } from 'node:fs';

// Chỉ đọc hợp đồng OpenAPI. Không gửi yêu cầu tới các API nghiệp vụ.
const file = process.argv[2];
if (!file) throw new Error('node scripts/api-index.mjs <swagger.json>');
const spec = JSON.parse(readFileSync(file, 'utf8'));
const groups = new Map(spec.tags.map(tag => [tag.name, []]));
const cell = text => text.replace(/\s+/g, ' ').replaceAll('|', '&#124;').trim();

for (const [path, item] of Object.entries(spec.paths)) {
  for (const verb of ['get', 'post', 'put', 'patch', 'delete', 'head', 'options', 'trace']) {
    const op = item[verb];
    if (!op) continue;
    const route = verb.toUpperCase() + ' ' + path;
    const rows = groups.get(op.tags?.[0]);
    if (!rows || op.tags.length !== 1 || !op.summary?.trim()) throw new Error(route);

    // ApiAuthorizationOperationFilter ghi từng ràng buộc vai trò vào description.
    // security bị bỏ qua khi kế thừa JWT toàn cục, [] là truy cập công khai.
    const roles = op.description?.match(/Vai trò yêu cầu: ([^.]+)\./)?.[1];
    const access = (op.security ?? spec.security)?.length
      ? roles?.replaceAll('**', '') ?? 'JWT'
      : 'Công khai';
    const query = (op.parameters ?? []).filter(p => p.in === 'query')
      .map(p => p.name + (p.required ? ' (bắt buộc)' : ''));
    const body = op.requestBody?.content;
    if (body) query.push(body['application/json'] ? 'JSON' : Object.keys(body).join(', '));
    rows.push(['`' + route + '`', access, query.join(', ') || '—', op.summary].map(cell).join(' | '));
  }
}

const lines = [
  '# Tra cứu API theo nghiệp vụ', '',
  '<!-- Tạo bằng scripts/api-index.mjs. Sửa XML, thuộc tính controller hoặc ApiTags rồi tạo lại. -->', '',
  'Xem [hướng dẫn tích hợp](FE-INTEGRATION.md) và [quy trình điều phối](task-coordination-api.md).',
  'Tên vai trò trong bảng luôn yêu cầu JWT. Cột quyền chỉ mô tả xác thực và vai trò ở cấp endpoint. Dịch vụ có thể kiểm tra thêm người được giao, trạng thái và thời hạn.',
  'Thay phần trong ngoặc nhọn bằng ID thực. Cột đầu vào liệt kê tham số truy vấn và định dạng thân yêu cầu. Mở Swagger để xem trường dữ liệu, ví dụ và mã trả về.', '',
];
for (const [name, rows] of groups) {
  if (!rows.length) throw new Error(name);
  lines.push('- [' + name + '](#' + name.toLowerCase().replaceAll('&', '').replaceAll(' ', '-') + ') (' + rows.length + ')');
}
for (const {name, description} of spec.tags) {
  lines.push('', '## ' + name, '', description, '',
    'Phương thức và đường dẫn | Quyền | Truy vấn và thân yêu cầu | Mục đích',
    '--- | --- | --- | ---', ...groups.get(name));
}
writeFileSync(new URL('../docs/api-index.md', import.meta.url), lines.join('\n') + '\n');
