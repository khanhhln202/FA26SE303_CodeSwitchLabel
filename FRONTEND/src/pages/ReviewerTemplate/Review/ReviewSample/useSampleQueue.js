import { useState } from "react";

// Hàng chờ của trang mẫu: chọn nhiệm vụ, chọn câu, xử lý xong thì câu rời danh sách và mở câu kế tiếp
export default function useSampleQueue(initialTasks) {
  const [tasks, setTasks] = useState(initialTasks);
  const [taskId, setTaskId] = useState(initialTasks[0].taskId);
  const [selectedId, setSelectedId] = useState(null);
  const [page, setPage] = useState(1);
  const task = tasks.find((t) => t.taskId === taskId);
  const { items } = task;
  const current = items.find((it) => it.scriptId === selectedId) ?? items[0] ?? null;

  const reset = () => {
    setSelectedId(null);
    setPage(1);
  };
  return {
    current,
    layout: {
      tasks, task, items, current, page,
      onTask: (id) => { setTaskId(id); reset(); },
      onSelect: setSelectedId,
      onPage: (n) => { setPage(n); setSelectedId(items[(n - 1) * 10]?.scriptId ?? null); },
    },
    finish: () => {
      const at = items.findIndex((it) => it.scriptId === current.scriptId);
      setSelectedId((items[at + 1] ?? items[at - 1])?.scriptId ?? null);
      setTasks((list) => list.map((t) => (t.taskId === taskId ? { ...t, done: t.done + 1, items: t.items.filter((it) => it.scriptId !== current.scriptId) } : t)));
    },
  };
}
