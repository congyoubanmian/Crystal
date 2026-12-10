// Shared helpers, login, tabs and the overview page.
window.Admin = (() => {
  const $ = id => document.getElementById(id);
  let token = sessionStorage.getItem('adminToken') || '';
  let lastLogId = 0;
  let timer = null;
  const logLines = [];
  const viewHandlers = {};
  let currentView = 'overview';

  const CLASS_NAMES = { Warrior: '战士', Wizard: '法师', Taoist: '道士', Assassin: '刺客', Archer: '弓箭手' };
  const GENDER_NAMES = { Male: '男', Female: '女' };

  async function api(path, options = {}) {
    const res = await fetch(path, {
      ...options,
      headers: { 'Authorization': 'Bearer ' + token, 'Content-Type': 'application/json', ...(options.headers || {}) },
    });
    if (res.status === 401) { logout('令牌无效'); throw new Error('unauthorized'); }
    if (!res.ok) {
      let detail = res.status === 404 ? '记录不存在' : res.statusText;
      let body = null;
      try { body = await res.json(); detail = body.error || body.detail || detail; } catch {}
      const err = new Error(detail);
      err.status = res.status;
      err.body = body;
      throw err;
    }
    const text = await res.text();
    return text ? JSON.parse(text) : null;
  }

  function el(tag, text, cls) {
    const e = document.createElement(tag);
    if (text !== undefined && text !== null) e.textContent = text;
    if (cls) e.className = cls;
    return e;
  }

  function fmtDate(v) {
    if (!v || v.startsWith('0001-01-01')) return '—';
    if (v.startsWith('9999-12-31')) return '永久';
    return v.replace('T', ' ').slice(0, 16);
  }

  function setMsg(node, text, kind) {
    node.textContent = text || '';
    node.className = 'msg' + (kind ? ' ' + kind : '');
  }

  function pager(node, data, onPage) {
    const pages = Math.max(1, Math.ceil(data.total / data.size));
    const prev = el('button', '上一页'); prev.disabled = data.page <= 1;
    const next = el('button', '下一页'); next.disabled = data.page >= pages;
    prev.onclick = () => onPage(data.page - 1);
    next.onclick = () => onPage(data.page + 1);
    node.replaceChildren(prev, el('span', `第 ${data.page} / ${pages} 页，共 ${data.total} 条`), next);
  }

  // ---- overview
  function formatUptime(s) {
    const d = Math.floor(s / 86400), h = Math.floor(s % 86400 / 3600), m = Math.floor(s % 3600 / 60);
    return `${d}天 ${h}时 ${m}分`;
  }

  async function refreshStatus() {
    const s = await api('/api/status');
    $('runState').textContent = s.running ? '● 运行中' : '○ 已停止';
    $('runState').style.color = s.running ? 'var(--ok)' : 'var(--danger)';
    if (currentView !== 'overview') return;
    const items = [
      ['在线玩家', s.players], ['怪物数量', s.monsters], ['连接数', s.connections],
      ['封禁 IP', s.blockedIPs], ['运行时长', formatUptime(s.uptimeSeconds)],
      ['循环次数/秒', `${s.loopTotal} / ${s.loopReal}`],
      ['周期延迟(ms)', [s.cycleDelay, ...s.mobThreadDelays].join(' | ')], ['语言', s.language],
    ];
    $('stats').replaceChildren(...items.map(([k, v]) => {
      const d = el('div', undefined, 'stat');
      d.append(el('div', k, 'k'), el('div', String(v), 'v'));
      return d;
    }));
  }

  async function refreshPlayers() {
    if (currentView !== 'overview') return;
    const list = await api('/api/players');
    $('playerCount').textContent = `(${list.length})`;
    $('players').replaceChildren(...list.map(p => {
      const tr = el('tr');
      [p.index, p.name, p.level, CLASS_NAMES[p.playerClass] || p.playerClass, GENDER_NAMES[p.gender] || p.gender, p.map]
        .forEach(v => tr.append(el('td', String(v))));
      const btn = el('button', '踢下线', 'danger');
      btn.onclick = async () => {
        if (!confirm(`确定将 ${p.name} 踢下线？`)) return;
        await api(`/api/players/${p.index}/kick`, { method: 'POST' });
        refreshPlayers();
      };
      const td = el('td'); td.append(btn); tr.append(td);
      return tr;
    }));
  }

  function renderLogs() {
    const filter = $('logFilter').value;
    const box = $('logs');
    const atBottom = box.scrollTop + box.clientHeight >= box.scrollHeight - 5;
    box.replaceChildren(...logLines
      .filter(l => filter === 'all' || l.channel === filter)
      .map(l => el('div', l.text, l.channel)));
    if (atBottom) box.scrollTop = box.scrollHeight;
  }

  async function refreshLogs() {
    const lines = await api('/api/logs?after=' + lastLogId);
    if (!lines.length) return;
    lastLogId = lines[lines.length - 1].id;
    logLines.push(...lines);
    if (logLines.length > 1000) logLines.splice(0, logLines.length - 1000);
    renderLogs();
  }

  async function refreshDirty() {
    const t = await api('/api/db/types');
    $('dirtyBar').classList.toggle('hidden', !t.dirty);
  }

  async function tick() {
    try { await Promise.all([refreshStatus(), refreshPlayers(), refreshLogs(), refreshDirty()]); }
    catch (e) { if (e.message !== 'unauthorized') console.error(e); }
  }

  function showView(name) {
    currentView = name;
    document.querySelectorAll('.tab').forEach(t => t.classList.toggle('active', t.dataset.view === name));
    document.querySelectorAll('.view').forEach(v => v.classList.toggle('hidden', v.id !== 'view-' + name));
    if (viewHandlers[name]) viewHandlers[name]();
    tick();
  }

  function login() {
    token = $('token').value.trim() || token;
    api('/api/status').then(() => {
      sessionStorage.setItem('adminToken', token);
      $('login').classList.add('hidden');
      $('app').classList.remove('hidden');
      tick();
      clearInterval(timer);
      timer = setInterval(tick, 2000);
    }).catch(() => {});
  }

  function logout(reason) {
    clearInterval(timer);
    sessionStorage.removeItem('adminToken');
    token = '';
    $('app').classList.add('hidden');
    $('login').classList.remove('hidden');
    $('loginMsg').textContent = reason || '已退出';
  }

  $('loginBtn').onclick = login;
  $('token').onkeydown = e => { if (e.key === 'Enter') login(); };
  $('logoutBtn').onclick = () => logout();
  $('logFilter').onchange = renderLogs;
  document.querySelectorAll('.tab').forEach(t => t.onclick = () => showView(t.dataset.view));

  $('broadcastBtn').onclick = async () => {
    const text = $('broadcastText').value.trim();
    if (!text) return;
    try {
      await api('/api/broadcast', { method: 'POST', body: JSON.stringify({ message: text }) });
      $('broadcastText').value = '';
      setMsg($('broadcastMsg'), '已发送', 'ok');
    } catch (e) { setMsg($('broadcastMsg'), '发送失败：' + e.message, 'error'); }
  };

  $('rebootBtn').onclick = async () => {
    if (!confirm('重启会断开所有玩家并重新加载游戏世界，确定吗？')) return;
    await api('/api/reboot', { method: 'POST' });
  };

  $('clearIpBtn').onclick = async () => {
    await api('/api/ipblocks/clear', { method: 'POST' });
    refreshStatus();
  };

  $('applyBtn').onclick = async () => {
    if (!confirm('将保存数据库并重启游戏世界，在线玩家会被断开。确定应用吗？')) return;
    $('applyBtn').disabled = true;
    try { await api('/api/db/apply', { method: 'POST' }); alert('已应用，游戏世界已重启。'); }
    catch (e) { alert('应用失败：' + e.message); }
    finally { $('applyBtn').disabled = false; refreshDirty(); }
  };

  $('discardBtn').onclick = async () => {
    if (!confirm('放弃所有未应用的数据库修改？')) return;
    await api('/api/db/discard', { method: 'POST' });
    refreshDirty();
    if (viewHandlers.database) viewHandlers.database();
  };

  setTimeout(() => { if (token) login(); });

  return {
    api, el, $, fmtDate, setMsg, pager, refreshDirty, CLASS_NAMES, GENDER_NAMES,
    onView: (name, fn) => { viewHandlers[name] = fn; },
  };
})();
