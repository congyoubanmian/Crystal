// Text file editor for Envir/ (drops, quest text, recipes, NPC scripts, routes, name lists).
(() => {
  const { api, el, $, setMsg } = window.Admin;
  let roots = [];
  let root = null;
  let open = null; // { path, modified }
  let savedText = '';

  async function init() {
    if (!roots.length) {
      roots = await api('/api/files');
      const sel = $('fileRoot');
      roots.forEach(r => sel.append(Object.assign(document.createElement('option'), { value: r.key, textContent: r.label })));
      sel.onchange = () => selectRoot(sel.value);
      await selectRoot(roots[0].key);
    }
  }

  function dirty() { return open && $('fileText').value !== savedText; }

  async function selectRoot(key) {
    if (dirty() && !confirm('当前文件有未保存的修改，确定离开？')) { $('fileRoot').value = root.key; return; }
    root = roots.find(r => r.key === key);
    $('fileReloadBtn').classList.toggle('hidden', !root.reload);
    $('fileReloadBtn').textContent = { drops: '重新加载掉落', npcs: '重新加载 NPC 脚本', settings: '应用设置（重启游戏世界）' }[root.reload] || '重新加载';
    closeFile();
    await list();
  }

  async function list() {
    const q = encodeURIComponent($('fileSearch').value.trim());
    const files = await api(`/api/files/${root.key}?q=${q}`);
    $('fileCount').textContent = `${files.length} 个文件`;
    $('fileRows').replaceChildren(...files.map(f => {
      const tr = el('tr');
      if (open?.path === f.path) tr.className = 'selected';
      tr.append(el('td', f.path), el('td', (f.size / 1024).toFixed(1) + ' KB', 'muted'));
      tr.onclick = () => openFile(f.path);
      return tr;
    }));
  }

  function closeFile() {
    open = null; savedText = '';
    $('fileText').value = '';
    $('fileText').disabled = true;
    $('fileTitle').textContent = '选择左侧的文件';
    $('fileIssues').replaceChildren();
    setMsg($('fileMsg'), '');
  }

  async function openFile(path) {
    if (dirty() && !confirm('当前文件有未保存的修改，确定离开？')) return;
    const f = await api(`/api/files/${root.key}/content?path=${encodeURIComponent(path)}`);
    open = { path: f.path, modified: f.modified };
    savedText = f.content;
    $('fileText').value = f.content;
    $('fileText').disabled = false;
    $('fileTitle').textContent = `${root.label} / ${f.path}`;
    showIssues(f.issues);
    setMsg($('fileMsg'), '');
    list();
  }

  function jumpToLine(n) {
    const ta = $('fileText');
    const lines = ta.value.split('\n');
    const start = lines.slice(0, n - 1).reduce((s, l) => s + l.length + 1, 0);
    ta.focus();
    ta.setSelectionRange(start, start + (lines[n - 1] || '').length);
    const lineHeight = parseFloat(getComputedStyle(ta).lineHeight) || 18;
    ta.scrollTop = Math.max(0, (n - 5) * lineHeight);
  }

  function showIssues(issues) {
    const box = $('fileIssues');
    if (!issues?.length) { box.replaceChildren(el('div', root.key === 'drops' || root.key === 'recipes' ? '检查通过，没有发现问题。' : '', 'msg ok')); return; }
    box.replaceChildren(...issues.map(i => {
      const d = el('div', `第 ${i.line} 行：${i.message}`, 'issue ' + i.level);
      d.onclick = () => jumpToLine(i.line);
      return d;
    }));
  }

  async function save(force) {
    if (!open) return;
    try {
      const r = await api(`/api/files/${root.key}/content?path=${encodeURIComponent(open.path)}`, {
        method: 'PUT', body: JSON.stringify({ content: $('fileText').value, modified: open.modified, force: !!force, create: !!open.isNew }),
      });
      open.modified = r.modified; open.isNew = false;
      savedText = $('fileText').value;
      showIssues(r.issues);
      setMsg($('fileMsg'), root.reload === 'settings' ? '已保存。点“应用设置”后生效。' : root.reload ? '已保存。点“重新加载”让运行中的服务器使用新内容。' : '已保存。需要重启游戏世界才会生效。', 'ok');
      list();
    } catch (e) {
      if (e.body?.issues) {
        showIssues(e.body.issues);
        if (confirm('内容有错误（见下方列表）。仍然保存吗？')) return save(true);
        setMsg($('fileMsg'), '未保存：' + e.message, 'error');
      } else {
        setMsg($('fileMsg'), '保存失败：' + e.message, 'error');
      }
    }
  }

  $('fileSearchBtn').onclick = list;
  $('fileSearch').onkeydown = e => { if (e.key === 'Enter') list(); };
  $('fileSaveBtn').onclick = () => save(false);
  $('fileCheckBtn').onclick = async () => {
    if (!open) return;
    const issues = await api(`/api/files/${root.key}/validate?path=${encodeURIComponent(open.path)}`, {
      method: 'POST', body: JSON.stringify({ content: $('fileText').value }),
    });
    showIssues(issues);
  };
  $('fileNewBtn').onclick = () => {
    const name = prompt('新文件的路径（相对于当前目录，以 .txt 结尾），例如：新怪物.txt');
    if (!name) return;
    if (dirty() && !confirm('当前文件有未保存的修改，确定离开？')) return;
    open = { path: name.trim(), modified: null, isNew: true };
    savedText = '';
    $('fileText').value = '';
    $('fileText').disabled = false;
    $('fileTitle').textContent = `${root.label} / ${open.path}（新文件，保存后创建）`;
    $('fileIssues').replaceChildren();
  };
  $('fileReloadBtn').onclick = async () => {
    if (root.reload === 'settings' && !confirm('重新读取 Configs 下的所有设置并重启游戏世界，在线玩家会被断开。确定吗？')) return;
    try { await api(`/api/reload/${root.reload}`, { method: 'POST' }); setMsg($('fileMsg'), '已重新加载', 'ok'); }
    catch (e) { setMsg($('fileMsg'), '重新加载失败：' + e.message, 'error'); }
  };
  $('fileText').addEventListener('keydown', e => {
    if ((e.ctrlKey || e.metaKey) && e.key === 's') { e.preventDefault(); save(false); }
  });
  window.addEventListener('beforeunload', e => { if (dirty()) { e.preventDefault(); e.returnValue = ''; } });

  window.Admin.onView('files', () => init().catch(e => console.error(e)));
})();
