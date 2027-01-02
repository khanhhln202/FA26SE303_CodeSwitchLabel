import assert from "node:assert/strict";
import test from "node:test";
import { createServer } from "vite";

test("load pending reports across pages and assign only selected proposals", async (t) => {
  const server = await createServer({
    configFile: false,
    server: { middlewareMode: true, hmr: false, watch: null },
    optimizeDeps: { noDiscovery: true },
  });
  t.after(() => server.close());
  const { httpClient } = await server.ssrLoadModule("/src/utils/setting.js");
  httpClient.get = async (url, { params }) => {
    assert.equal(url, "/api/tasks/10/reports");
    assert.equal(params.status, "pending");
    return { data: { totalPages: 2, items: [{ proposalId: 100 + params.page }] } };
  };
  httpClient.put = async (url, body) => ({ data: { url, body } });
  const { coordinationService: api } = await server.ssrLoadModule("/src/services/coordinationService.js");
  const rows = await api.getReports(10);
  assert.equal(rows.length, 2);
  assert.deepEqual(await api.assignReports(11, [7], [rows[1].proposalId]), {
    url: "/api/tasks/11/assignments",
    body: { assignments: [{ userId: 7 }], proposalIds: [102] },
  });
});
