// Character editor: basic data, inventory/equipment, skills, flags, and actions on online players.
(() => {
  const { api, el, $, fmtDate, setMsg, pager, CLASS_NAMES, GENDER_NAMES } = window.Admin;
  let page = 1;
  let selected = null;
  let itemNames = null;
  let magicList = null;

  const EQUIP_SLOTS = ['武器', '衣服', '头盔', '照明物', '项链', '左手镯', '右手镯', '左戒指', '右戒指', '护身符', '腰带', '鞋子', '宝石', '坐骑'];
  const slotName = (container, slot) =>
    container === 'equipment' ? EQUIP_SLOTS[slot] ?? `装备 ${slot}`
      : container === 'quest' ? `任务 ${slot + 1}`
      : slot < 6 ? `腰带 ${slot + 1}` : `背包 ${slot - 5}`;

  async function load(p = page) {
    page = p;
    const q = encodeURIComponent($('chrSearch').value.trim());
    const del = $('chrDeleted').checked;
    const data = await api(`/api/characters?q=${q}&deleted=${del}&page=${page}&size=50`);
    $('chrRows').replaceChildren(...data.rows.map(c => {
      const tr = el('tr');
      if (c.index === selected) tr.className = 'selected';
      tr.append(el('td', c.index), el('td', c.name), el('td', c.level), el('td', CLASS_NAMES[c.playerClass] || c.playerClass),
        el('td', c.account), el('td', c.map), el('td', c.deleted ? '已删除' : c.online ? '在线' : ''));
      tr.onclick = () => open(c.index);
      return tr;
    }));
    pager($('chrPager'), data, load);
  }

  const input = (type, value, extra = {}) => Object.assign(document.createElement('input'), { type, value: value ?? '', ...extra });
  const check = v => Object.assign(document.createElement('input'), { type: 'checkbox', checked: !!v });
  const button = (text, cls, onclick) => { const b = el('button', text, cls); b.onclick = onclick; return b; };

  async function call(path, options, msg, okText) {
    try {
      const r = await api(path, options);
      if (msg) setMsg(msg, okText || '已保存', 'ok');
      return r;
    } catch (e) {
      if (msg) setMsg(msg, '失败：' + e.message, 'error');
      throw e;
    }
  }

  async function open(index, keepScroll) {
    selected = index;
    const scroll = $('chrEditor').scrollTop;
    const c = await api(`/api/characters/${index}`);
    render(c);
    if (keepScroll) $('chrEditor').scrollTop = scroll;
    load();
  }

  function render(c) {
    const box = $('chrEditor');
    const locked = c.accountOnline;
    box.replaceChildren(el('h2', `角色 ${c.name}（编号 ${c.summary.index}，账号 ${c.summary.account}）`));

    const banner = el('div', locked ? '该账号在线：只能执行下方的在线操作和禁言。修改数据前请先踢下线。' : '账号离线，可以修改。', 'msg ' + (locked ? 'error' : 'ok'));
    box.append(banner);

    // ---- online actions
    box.append(el('h3', '在线操作'));
    const act = el('div', undefined, 'row');
    const actMsg = el('div', undefined, 'msg');
    const doAction = (a, confirmText, body) => async () => {
      if (confirmText && !confirm(confirmText)) return;
      await call(`/api/characters/${c.summary.index}/action/${a}`, { method: 'POST', body: JSON.stringify(body || {}) }, actMsg, '已执行').catch(() => {});
      setTimeout(() => open(c.summary.index, true), 500);
    };
    const msgInput = input('text', '', { placeholder: '发给该玩家的消息', maxLength: 200 });
    act.append(
      button('踢下线', 'danger', doAction('kick', `确定将 ${c.name} 踢下线？`)),
      button('杀死', 'danger', doAction('kill', `确定杀死 ${c.name}？`)),
      button('杀死宠物', '', doAction('killpets', '确定杀死该玩家的所有宠物？')),
      button('送回绑定点', '', doAction('safezone')),
    );
    const msgRow = el('div', undefined, 'row');
    msgRow.append(msgInput, button('发送消息', '', () => doAction('message', null, { message: msgInput.value })()));
    box.append(act, msgRow, actMsg);

    // ---- basic fields
    box.append(el('h3', '基本信息'));
    const form = el('div', undefined, 'form');
    const fields = {};
    const add = (label, key, control) => { form.append(el('label', label), control); if (key) fields[key] = control; return control; };
    add('角色名', 'name', input('text', c.name, { maxLength: 15 }));
    add('职业', null, el('div', CLASS_NAMES[c.summary.playerClass] || c.summary.playerClass));
    const gender = document.createElement('select');
    ['Male', 'Female'].forEach(g => gender.append(Object.assign(document.createElement('option'), { value: g, textContent: GENDER_NAMES[g] })));
    gender.value = c.gender;
    add('性别', 'gender', gender);
    add('发型', 'hair', input('number', c.hair, { min: 0, max: 255 }));
    add('等级', 'level', input('number', c.level, { min: 1, max: 65535 }));
    add('经验', 'experience', input('number', c.experience, { min: 0 }));
    add('PK 值', 'pkPoints', input('number', c.pkPoints));
    add('金币（账号）', 'gold', input('number', c.gold, { min: 0 }));
    add('元宝（账号）', 'credit', input('number', c.credit, { min: 0 }));
    const pos = (map, loc) => {
      const w = el('div', undefined, 'pair');
      const m = input('number', map); const x = input('number', loc.x); const y = input('number', loc.y);
      m.title = '地图编号'; x.title = 'X'; y.title = 'Y';
      w.append(m, x, y);
      return [w, m, x, y];
    };
    const [curW, curM, curX, curY] = pos(c.currentMapIndex, c.currentLocation);
    add(`当前位置（${c.summary.map}）`, null, curW);
    const [bindW, bindM, bindX, bindY] = pos(c.bindMapIndex, c.bindLocation);
    add('绑定点', null, bindW);
    const deleted = add('已删除', 'deleted', check(c.deleted));
    [['创建时间', fmtDate(c.creationDate)], ['创建 IP', c.creationIP], ['最后 IP', c.lastIP],
     ['任务', `进行中 ${c.currentQuests}，已完成 ${c.completedQuests}`]]
      .forEach(([k, v]) => form.append(el('label', k), el('div', v || '—')));
    box.append(form);

    const saveMsg = el('div', undefined, 'msg');
    const save = button('保存基本信息', 'primary', async () => {
      const body = {};
      const num = n => Number(n.value);
      if (fields.name.value.trim() !== c.name) body.name = fields.name.value.trim();
      if (gender.value !== c.gender) body.gender = gender.value;
      for (const k of ['hair', 'level', 'experience', 'pkPoints', 'gold', 'credit'])
        if (num(fields[k]) !== c[k]) body[k] = num(fields[k]);
      if (num(curM) !== c.currentMapIndex) body.currentMapIndex = num(curM);
      if (num(curX) !== c.currentLocation.x || num(curY) !== c.currentLocation.y) body.currentLocation = { x: num(curX), y: num(curY) };
      if (num(bindM) !== c.bindMapIndex) body.bindMapIndex = num(bindM);
      if (num(bindX) !== c.bindLocation.x || num(bindY) !== c.bindLocation.y) body.bindLocation = { x: num(bindX), y: num(bindY) };
      if (deleted.checked !== c.deleted) body.deleted = deleted.checked;
      if (!Object.keys(body).length) { setMsg(saveMsg, '没有修改'); return; }
      if (body.name && !confirm('改名后，行会成员、好友、师徒、夫妻等记录里的旧名字不会自动更新。确定改名吗？')) return;
      await call(`/api/characters/${c.summary.index}`, { method: 'PUT', body: JSON.stringify(body) }, saveMsg).then(() => open(c.summary.index, true)).catch(() => {});
    });
    save.disabled = locked;
    const actions = el('div', undefined, 'actions'); actions.append(save, saveMsg);
    box.append(actions);

    // ---- chat ban (allowed online)
    box.append(el('h3', '禁言'));
    box.append(el('div', '服务端不把禁言写进存档，服务器重启后禁言会失效（WinForms 版也是这样）。', 'muted'));
    const cbRow = el('div', undefined, 'row');
    const cb = check(c.chatBanned);
    const cbDate = input('datetime-local', c.chatBanExpiryDate && !c.chatBanExpiryDate.startsWith('0001') ? c.chatBanExpiryDate.slice(0, 16) : '');
    const cbMsg = el('div', undefined, 'msg');
    const cbLabel = el('label'); cbLabel.append(cb, ' 禁言到');
    cbRow.append(cbLabel, cbDate, button('保存禁言', '', async () => {
      if (cb.checked && !cbDate.value) { setMsg(cbMsg, '请设置禁言到期时间', 'error'); return; }
      const body = { chatBanned: cb.checked };
      if (cbDate.value) body.chatBanExpiryDate = cbDate.value + ':00';
      await call(`/api/characters/${c.summary.index}`, { method: 'PUT', body: JSON.stringify(body) }, cbMsg).catch(() => {});
    }));
    box.append(cbRow, cbMsg);

    // ---- items
    box.append(el('h3', '物品'));
    const itemMsg = el('div', undefined, 'msg');
    const t = el('table');
    const head = el('tr');
    ['位置', '物品', '数量', '持久', '附加属性', ''].forEach(h => head.append(el('th', h)));
    t.append(head);
    [...c.equipment, ...c.inventory, ...c.questInventory].forEach(it => {
      const tr = el('tr');
      const count = input('number', it.count, { min: 1, max: it.stackSize, style: 'width:70px' });
      const cur = input('number', it.currentDura, { min: 0, style: 'width:70px' });
      const max = input('number', it.maxDura, { min: 0, style: 'width:70px' });
      const dura = el('div', undefined, 'inline'); dura.append(cur, el('span', '/'), max);
      const stats = Object.entries(it.addedStats || {}).map(([k, v]) => `${k}+${v}`).join(' ');
      const ops = el('div', undefined, 'inline');
      ops.append(
        button('保存', '', async () => {
          const body = {};
          if (Number(count.value) !== it.count) body.count = Number(count.value);
          if (Number(cur.value) !== it.currentDura) body.currentDura = Number(cur.value);
          if (Number(max.value) !== it.maxDura) body.maxDura = Number(max.value);
          if (!Object.keys(body).length) return;
          await call(`/api/characters/${c.summary.index}/items/${it.container}/${it.slot}`, { method: 'PUT', body: JSON.stringify(body) }, itemMsg).then(() => open(c.summary.index, true)).catch(() => {});
        }),
        button('删除', 'danger', async () => {
          if (!confirm(`删除 ${slotName(it.container, it.slot)} 的 ${it.name}？`)) return;
          await call(`/api/characters/${c.summary.index}/items/${it.container}/${it.slot}`, { method: 'DELETE' }, itemMsg, '已删除').then(() => open(c.summary.index, true)).catch(() => {});
        }));
      [count, cur, max, ...ops.querySelectorAll('button')].forEach(x => x.disabled = locked);
      tr.append(el('td', slotName(it.container, it.slot)), el('td', it.name), tdOf(count), tdOf(dura), el('td', stats, 'muted'), tdOf(ops));
      t.append(tr);
    });
    const itemScroll = el('div', undefined, 'listScroll'); itemScroll.append(t); box.append(itemScroll);

    const addRow = el('div', undefined, 'row');
    const addIdx = input('number', '', { placeholder: '物品编号', style: 'width:110px' });
    const addHint = el('span', '', 'refName');
    addIdx.addEventListener('input', async () => {
      itemNames ??= new Map((await api('/api/db/items/names')).map(x => [x.key, x.name]));
      addHint.textContent = itemNames.get(Number(addIdx.value)) ?? '不存在';
    });
    const addCount = input('number', 1, { min: 1, style: 'width:80px' });
    const addTo = document.createElement('select');
    [['inventory', '背包'], ['quest', '任务背包']].forEach(([v, l]) => addTo.append(Object.assign(document.createElement('option'), { value: v, textContent: l })));
    const addBtn = button('添加物品', '', async () => {
      await call(`/api/characters/${c.summary.index}/items`, { method: 'POST', body: JSON.stringify({ itemIndex: Number(addIdx.value), count: Number(addCount.value), container: addTo.value }) }, itemMsg, '已添加')
        .then(() => open(c.summary.index, true)).catch(() => {});
    });
    [addIdx, addCount, addTo, addBtn].forEach(x => x.disabled = locked);
    addRow.append(addIdx, addHint, el('span', '数量'), addCount, addTo, addBtn);
    box.append(addRow, itemMsg);

    // ---- skills
    box.append(el('h3', `技能（${c.magics.length}）`));
    const magicMsg = el('div', undefined, 'msg');
    const mt = el('table');
    const mh = el('tr'); ['技能', '等级', '快捷键', '经验', ''].forEach(h => mh.append(el('th', h))); mt.append(mh);
    c.magics.forEach(m => {
      const tr = el('tr');
      const lv = input('number', m.level, { min: 0, max: 3, style: 'width:60px' });
      const key = input('number', m.key, { min: 0, max: 16, style: 'width:60px' });
      const ops = el('div', undefined, 'inline');
      ops.append(
        button('保存', '', () => call(`/api/characters/${c.summary.index}/magics/${m.spell}`, { method: 'PUT', body: JSON.stringify({ level: Number(lv.value), key: Number(key.value) }) }, magicMsg).catch(() => {})),
        button('删除', 'danger', async () => {
          if (!confirm(`删除技能 ${m.name || m.spell}？`)) return;
          await call(`/api/characters/${c.summary.index}/magics/${m.spell}`, { method: 'DELETE' }, magicMsg, '已删除').then(() => open(c.summary.index, true)).catch(() => {});
        }));
      [lv, key, ...ops.querySelectorAll('button')].forEach(x => x.disabled = locked);
      tr.append(el('td', `${m.name || ''} (${m.spell})`), tdOf(lv), tdOf(key), el('td', m.experience, 'muted'), tdOf(ops));
      mt.append(tr);
    });
    box.append(mt);
    const mAdd = el('div', undefined, 'row');
    const spellSel = document.createElement('select');
    const mAddBtn = button('学习技能', '', async () => {
      await call(`/api/characters/${c.summary.index}/magics`, { method: 'POST', body: JSON.stringify({ spell: spellSel.value, level: 0 }) }, magicMsg, '已添加')
        .then(() => open(c.summary.index, true)).catch(() => {});
    });
    (async () => {
      magicList ??= await api('/api/db/magics?size=500').then(d => d.rows.map(r => r.values));
      const known = new Set(c.magics.map(m => m.spell));
      magicList.filter(m => !known.has(m.Spell)).forEach(m =>
        spellSel.append(Object.assign(document.createElement('option'), { value: m.Spell, textContent: `${m.Name} (${m.Spell})` })));
    })();
    [spellSel, mAddBtn].forEach(x => x.disabled = locked);
    mAdd.append(spellSel, mAddBtn);
    box.append(mAdd, magicMsg);

    // ---- flags
    box.append(el('h3', '标记（Flags）'));
    const flagMsg = el('div', undefined, 'msg');
    box.append(el('div', c.flags.length ? '已开启：' + c.flags.join(', ') : '没有开启的标记', 'muted'));
    const fRow = el('div', undefined, 'row');
    const fNum = input('number', '', { min: 0, max: c.flagCount - 1, placeholder: '标记编号', style: 'width:120px' });
    const setFlag = v => call(`/api/characters/${c.summary.index}/flags/${Number(fNum.value)}`, { method: 'PUT', body: JSON.stringify({ value: v }) }, flagMsg)
      .then(() => open(c.summary.index, true)).catch(() => {});
    const on = button('开启', '', () => setFlag(true));
    const off = button('关闭', '', () => setFlag(false));
    [fNum, on, off].forEach(x => x.disabled = locked);
    fRow.append(fNum, on, off);
    box.append(fRow, flagMsg);
  }

  function tdOf(node) { const td = el('td'); td.append(node); return td; }

  $('chrSearchBtn').onclick = () => load(1);
  $('chrSearch').onkeydown = e => { if (e.key === 'Enter') load(1); };
  $('chrDeleted').onchange = () => load(1);
  window.Admin.onView('characters', () => load());
})();
