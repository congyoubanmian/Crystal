// Account editor (live on the running server, like the WinForms account form).
(() => {
  const { api, el, $, fmtDate, setMsg, pager, CLASS_NAMES, GENDER_NAMES } = window.Admin;
  let page = 1;
  let selected = null;

  async function load(p = page) {
    page = p;
    const q = encodeURIComponent($('accSearch').value.trim());
    const data = await api(`/api/accounts?q=${q}&by=${$('accBy').value}&page=${page}&size=50`);
    $('accRows').replaceChildren(...data.rows.map(a => {
      const tr = el('tr');
      if (a.index === selected) tr.className = 'selected';
      tr.append(el('td', a.index), el('td', a.accountId), el('td', a.characters));
      const admin = el('td'); if (a.admin) admin.append(el('span', '管理员', 'badge on'));
      const ban = el('td'); if (a.banned) ban.append(el('span', '已封禁', 'badge bad'));
      tr.append(admin, ban, el('td', fmtDate(a.lastDate)), el('td', a.online ? '在线' : ''));
      tr.onclick = () => open(a.index);
      return tr;
    }));
    pager($('accPager'), data, load);
  }

  // DateTime -> value for <input type="datetime-local">
  function toLocalInput(v) {
    if (!v || v.startsWith('0001') || v.startsWith('9999')) return '';
    return v.slice(0, 16);
  }

  function field(form, label, input) {
    form.append(el('label', label), input);
    return input;
  }

  function checkbox(checked) {
    const c = document.createElement('input'); c.type = 'checkbox'; c.checked = checked; return c;
  }

  async function open(index) {
    selected = index;
    const { account: a, characters } = await api(`/api/accounts/${index}`);
    const box = $('accEditor');
    box.replaceChildren();
    box.append(el('h2', `账号 ${a.accountId}（编号 ${a.index}）`));

    const info = el('div', undefined, 'form');
    [['用户名', a.userName], ['邮箱', a.email], ['注册时间', fmtDate(a.creationDate)], ['注册 IP', a.creationIP],
     ['最后登录', fmtDate(a.lastDate)], ['最后 IP', a.lastIP], ['金币', a.gold], ['元宝', a.credit],
     ['状态', a.online ? '在线' : '离线']]
      .forEach(([k, v]) => info.append(el('label', k), el('div', String(v ?? '—'))));
    box.append(info);

    box.append(el('h3', '权限与封禁'));
    const form = el('div', undefined, 'form');
    const admin = field(form, '管理员账号', checkbox(a.admin));
    const banned = field(form, '封禁', checkbox(a.banned));
    const reason = field(form, '封禁原因', Object.assign(document.createElement('input'), { type: 'text', value: a.banReason || '', maxLength: 200 }));
    const expiryWrap = el('div', undefined, 'row');
    const expiry = Object.assign(document.createElement('input'), { type: 'datetime-local', value: toLocalInput(a.expiryDate) });
    const forever = checkbox(a.expiryDate?.startsWith('9999'));
    expiryWrap.append(expiry, forever, el('span', '永久'));
    field(form, '封禁到期', expiryWrap);
    const quick = el('div', undefined, 'row');
    [['1 天', 1], ['7 天', 7], ['30 天', 30]].forEach(([t, days]) => {
      const b = el('button', t);
      b.onclick = () => {
        const d = new Date(Date.now() + days * 86400000 - new Date().getTimezoneOffset() * 60000);
        expiry.value = d.toISOString().slice(0, 16); forever.checked = false; banned.checked = true;
      };
      quick.append(b);
    });
    field(form, '快捷封禁', quick);
    const mustChange = field(form, '下次登录改密码', checkbox(a.requirePasswordChange));
    box.append(form);

    const msg = el('div', undefined, 'msg');
    const save = el('button', '保存', 'primary');
    save.onclick = async () => {
      const body = {};
      body.adminAccount = admin.checked;
      body.banned = banned.checked;
      body.banReason = reason.value;
      body.requirePasswordChange = mustChange.checked;
      if (forever.checked) body.expiryDate = '9999-12-31T23:59:59';
      else if (expiry.value) body.expiryDate = expiry.value + ':00';
      if (banned.checked && !forever.checked && !expiry.value) { setMsg(msg, '请设置封禁到期时间', 'error'); return; }
      try {
        await api(`/api/accounts/${index}`, { method: 'PUT', body: JSON.stringify(body) });
        setMsg(msg, banned.checked ? '已保存，在线的话已被踢下线' : '已保存', 'ok');
        load();
      } catch (e) { setMsg(msg, '保存失败：' + e.message, 'error'); }
    };
    const actions = el('div', undefined, 'actions'); actions.append(save);
    box.append(actions, msg);

    box.append(el('h3', '重置密码'));
    const pwRow = el('div', undefined, 'row');
    const pw = Object.assign(document.createElement('input'), { type: 'password', placeholder: '新密码（5-15 位）', autocomplete: 'new-password' });
    const pwBtn = el('button', '重置');
    const pwMsg = el('div', undefined, 'msg');
    pwBtn.onclick = async () => {
      try {
        await api(`/api/accounts/${index}/password`, { method: 'POST', body: JSON.stringify({ password: pw.value }) });
        pw.value = ''; setMsg(pwMsg, '密码已重置', 'ok');
      } catch (e) { setMsg(pwMsg, '重置失败：' + e.message, 'error'); }
    };
    pwRow.append(pw, pwBtn);
    box.append(pwRow, pwMsg);

    box.append(el('h3', `角色（${characters.length}）`));
    const t = el('table');
    const head = el('tr');
    ['编号', '角色名', '等级', '职业', '性别', '最后登录', '状态'].forEach(h => head.append(el('th', h)));
    t.append(head);
    characters.forEach(c => {
      const tr = el('tr');
      tr.append(el('td', c.index), el('td', c.name), el('td', c.level), el('td', CLASS_NAMES[c.playerClass] || c.playerClass),
        el('td', GENDER_NAMES[c.gender] || c.gender), el('td', fmtDate(c.lastLogin)),
        el('td', c.deleted ? '已删除' : c.online ? '在线' : ''));
      t.append(tr);
    });
    box.append(t);
    load();
  }

  $('accSearchBtn').onclick = () => load(1);
  $('accSearch').onkeydown = e => { if (e.key === 'Enter') load(1); };
  window.Admin.onView('accounts', () => load());
})();
