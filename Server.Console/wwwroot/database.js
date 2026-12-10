// Generic database editor: items, monsters, NPCs, magic, maps.
// Field lists come from /api/db/{type}/schema, so new fields in the C# classes show up automatically.
(() => {
  const { api, el, $, setMsg, pager, refreshDirty } = window.Admin;

  // Chinese labels for common field names; anything missing falls back to the C# field name.
  const FIELD_LABELS = {
    Index: '编号', Name: '名称', Type: '类型', Grade: '品质', Level: '等级', Image: '外观', Shape: '形状',
    Weight: '重量', Light: '亮度', Durability: '持久', Price: '价格', StackSize: '堆叠数量', Effect: '特效',
    RequiredType: '需求类型', RequiredAmount: '需求数值', RequiredClass: '职业需求', RequiredGender: '性别需求',
    Set: '套装', StartItem: '新手物品', NeedIdentify: '需要鉴定', ShowGroupPickup: '组队拾取提示',
    GlobalDropNotify: '全服掉落公告', ClassBased: '按职业区分', LevelBased: '按等级区分', CanMine: '可挖矿',
    CanFastRun: '可快速跑', CanAwakening: '可觉醒', Bind: '绑定方式', Unique: '特殊属性', RandomStatsId: '随机属性编号',
    ToolTip: '提示文本', Slots: '镶嵌孔数', Stats: '属性',
    AI: 'AI', ViewRange: '视野', CoolEye: '火眼几率', AttackSpeed: '攻击间隔(ms)', MoveSpeed: '移动间隔(ms)',
    Experience: '经验', DropPath: '掉落文件', CanTame: '可诱惑', CanPush: '可推动', AutoRev: '自动复活',
    Undead: '不死系', CanRecall: '可召回', IsBoss: 'BOSS', HasSpawnScript: '有出生脚本', HasDieScript: '有死亡脚本',
    FileName: '文件名', MapIndex: '地图编号', Location: '坐标', Rate: '价格倍率', Colour: '颜色',
    TimeVisible: '按时间显示', HourStart: '开始小时', MinuteStart: '开始分钟', HourEnd: '结束小时', MinuteEnd: '结束分钟',
    MinLev: '最低等级', MaxLev: '最高等级', DayofWeek: '星期', ClassRequired: '职业限制', Sabuk: '沙巴克',
    FlagNeeded: '需要标记', Conquest: '攻城编号', ShowOnBigMap: '大地图显示', BigMapIcon: '大地图图标',
    CanTeleportTo: '可传送', ConquestVisible: '攻城时显示',
    Spell: '技能', BaseCost: '基础耗蓝', LevelCost: '每级耗蓝', Icon: '图标', Level1: '1 级需求等级',
    Level2: '2 级需求等级', Level3: '3 级需求等级', Need1: '1 级经验', Need2: '2 级经验', Need3: '3 级经验',
    DelayBase: '基础冷却', DelayReduction: '冷却缩减', PowerBase: '基础威力', PowerBonus: '威力加成',
    MPowerBase: '基础魔法威力', MPowerBonus: '魔法威力加成', MultiplierBase: '基础倍率', MultiplierBonus: '倍率加成',
    Range: '范围',
    MonsterIndex: '怪物', Count: '数量', Spread: '范围', Delay: '刷新间隔(分)', RandomDelay: '随机间隔(分)',
    Direction: '方向', RoutePath: '巡逻路线', SaveRespawnTime: '保存刷新时间', RespawnTicks: '刷新刻度',
    Size: '大小', StartPoint: '出生点', Source: '起点', Destination: '终点', NeedMove: '需要移动', ConquestIndex: '攻城编号',
    Mine: '矿类型', FullMap: '全图', PalaceIndex: '皇宫地图', ExtraMaps: '附加地图', ConquestGuards: '弓箭手',
    ConquestGates: '城门', ConquestWalls: '城墙', ConquestSieges: '攻城器械', ConquestFlags: '旗帜', ControlPoints: '控制点',
    StartHour: '开始时间(时)', WarLength: '持续(分钟)', Game: '玩法', Monday: '周一', Tuesday: '周二', Wednesday: '周三',
    Thursday: '周四', Friday: '周五', Saturday: '周六', Sunday: '周日', KingLocation: '国王位置', KingSize: '国王范围',
    MobIndex: '怪物', RepairCost: '修理费用', GIndex: '商城编号', ItemIndex: '物品', GoldPrice: '金币价格', CreditPrice: '元宝价格',
    Category: '分类', Class: '职业', Stock: '库存', iStock: '个人限购', Deal: '特价', TopItem: '热卖',
    CanBuyGold: '可用金币买', CanBuyCredit: '可用元宝买', Group: '分组', RequiredQuest: '前置任务',
    RequiredMinLevel: '最低等级', RequiredMaxLevel: '最高等级', GotoMessage: '前往提示', KillMessage: '击杀提示',
    ItemMessage: '物品提示', FlagMessage: '标记提示', TimeLimitInSeconds: '时限(秒)', Respawns: '刷怪点', SafeZones: '安全区', Movements: '传送点', MineZones: '矿区',
    Title: '地图名', MiniMap: '小地图', BigMap: '大地图', Music: '音乐', MapDarkLight: '暗度', MineIndex: '矿区编号',
    GTIndex: '行会领地编号', RequiredGroupSize: '需要组队人数', FireWallCount: '火墙上限', NoReconnectMap: '断线回城地图',
    FireDamage: '火焰伤害', LightningDamage: '雷电伤害', WeatherParticles: '天气',
    NoTeleport: '禁止传送', NoReconnect: '禁止断线重连', NoRandom: '禁止随机', NoEscape: '禁止回城',
    NoRecall: '禁止召唤', NoDrug: '禁止吃药', NoPosition: '禁止记录位置', NoFight: '禁止战斗', NoThrowItem: '禁止扔物品',
    NoDropPlayer: '玩家不掉物品', NoDropMonster: '怪物不掉物品', NoNames: '隐藏名字', NoMount: '禁止骑马',
    NeedBridle: '需要缰绳', Fight: '战斗地图', NeedHole: '需要洞穴', Fire: '火焰地图', Lightning: '雷电地图',
    NoTownTeleport: '禁止回城传送', NoReincarnation: '禁止复活', NoExperience: '无经验', NoGroup: '禁止组队',
    NoPets: '禁止宠物', NoIntelligentCreatures: '禁止灵物', NoHero: '禁止英雄',
  };

  let types = [];
  let labels = {};
  let current = null;           // type definition
  let schema = [];
  let page = 1;
  let selected = null;

  const label = f => FIELD_LABELS[f] || f;
  const enumLabel = (type, name) => labels[`${type}_${name}`] && labels[`${type}_${name}`] !== name
    ? `${labels[`${type}_${name}`]} (${name})` : name;

  async function init() {
    const [t, l] = await Promise.all([api('/api/db/types'), Object.keys(labels).length ? labels : api('/api/db/labels')]);
    labels = l;
    types = t.types;
    const sel = $('dbType');
    if (!sel.options.length) {
      types.forEach(x => sel.append(Object.assign(document.createElement('option'), { value: x.key, textContent: `${x.label}（${x.count}）` })));
      sel.onchange = () => selectType(sel.value);
    }
    await selectType(current?.key || types[0].key, true);
  }

  async function selectType(key, keepPage) {
    const changed = current?.key !== key;
    current = types.find(t => t.key === key);
    $('dbType').value = key;
    $('dbCreateBtn').disabled = !current.canCreate;
    if (changed) {
      schema = await api(`/api/db/${key}/schema`);
      selected = null;
      $('dbEditor').replaceChildren(el('div', '选择左侧的记录进行编辑。修改先保存在编辑副本里，点上方“应用修改”后才会生效。', 'msg'));
    }
    await load(changed || !keepPage ? 1 : page);
  }

  function display(v, fieldName) {
    if (v === null || v === undefined) return '';
    if (typeof v === 'boolean') return v ? '是' : '';
    if (typeof v === 'object' && 'x' in v) return `${v.x}, ${v.y}`;
    const f = schema.find(s => s.name === fieldName);
    if (f?.kind === 'enum') return enumLabel(f.enumType, v);
    return String(v);
  }

  async function load(p = page) {
    page = p;
    const q = encodeURIComponent($('dbSearch').value.trim());
    const data = await api(`/api/db/${current.key}?q=${q}&page=${page}&size=50`);
    const head = el('tr');
    current.columns.forEach(c => head.append(el('th', label(c))));
    $('dbHead').replaceChildren(head);
    $('dbRows').replaceChildren(...data.rows.map(r => {
      const tr = el('tr');
      if (r.key === selected) tr.className = 'selected';
      current.columns.forEach(c => tr.append(el('td', display(r.values[c], c))));
      tr.onclick = () => open(r.key);
      return tr;
    }));
    pager($('dbPager'), data, load);

    // Show names for index columns (e.g. ItemIndex in the shop list).
    current.columns.forEach(async (c, col) => {
      if (!REFS[c] || REFS[c] === current.key) return;
      const m = await names(REFS[c]);
      [...$('dbRows').children].forEach((tr, i) => {
        const v = data.rows[i]?.values[c];
        if (tr.children[col]) tr.children[col].textContent = `${v} ${m.get(v) ?? '（不存在）'}`;
      });
    });
  }

  function enumSelect(f, value) {
    const s = document.createElement('select');
    f.enumValues.forEach(v => s.append(Object.assign(document.createElement('option'), { value: v.name, textContent: enumLabel(f.enumType, v.name) })));
    s.value = value;
    return s;
  }

  function statsEditor(f, value) {
    const wrap = el('div');
    const rows = el('div');
    const addRow = (stat, amount) => {
      const r = el('div', undefined, 'statRow');
      const s = enumSelect(f, stat || f.enumValues[0].name);
      const n = Object.assign(document.createElement('input'), { type: 'number', value: amount ?? 0, step: 1 });
      const del = el('button', '删除', 'danger');
      del.onclick = () => r.remove();
      r.append(s, n, del);
      rows.append(r);
    };
    Object.entries(value || {}).forEach(([k, v]) => addRow(k, v));
    const add = el('button', '+ 添加属性');
    add.onclick = () => addRow();
    wrap.append(rows, add);
    wrap.read = () => {
      const out = {};
      rows.querySelectorAll('.statRow').forEach(r => {
        const [s, n] = r.querySelectorAll('select, input');
        const v = parseInt(n.value, 10);
        if (v) out[s.value] = v;
      });
      return out;
    };
    return wrap;
  }

  // ---- index fields: show the referenced record's name next to the number
  const REFS = { MonsterIndex: 'monsters', MobIndex: 'monsters', MapIndex: 'maps', PalaceIndex: 'maps', ItemIndex: 'items', NpcIndex: 'npcs' };
  const nameCache = {};
  async function names(type) {
    if (!nameCache[type]) nameCache[type] = api(`/api/db/${type}/names`).then(list => new Map(list.map(x => [x.key, x.name])));
    return nameCache[type];
  }
  function withRefHint(f, control) {
    const type = REFS[f.name];
    if (!type) return control;
    const wrap = el('div', undefined, 'ref');
    const hint = el('span', '', 'refName');
    const update = async () => {
      const m = await names(type);
      const n = m.get(Number(control.value));
      hint.textContent = n ?? '不存在';
      hint.classList.toggle('bad', n === undefined);
    };
    control.addEventListener('input', update);
    update();
    wrap.append(control, hint);
    wrap.read = control.read;
    return wrap;
  }

  // ---- nested lists (map respawns, safe zones, movements, mine zones)
  function listEditor(f, rows) {
    const wrap = el('div', undefined, 'listEditor');
    const visible = f.itemFields.filter(x => !x.readOnly);
    const table = el('table');
    const head = el('tr');
    head.append(el('th', '#'));
    visible.forEach(x => head.append(el('th', label(x.name))));
    head.append(el('th'));
    table.append(head);
    const body = el('tbody');
    table.append(body);

    const addRow = (row = {}) => {
      const tr = el('tr');
      tr.append(el('td', String(body.children.length + 1), 'muted'));
      const cells = visible.map(x => {
        const control = input(x, row[x.name] ?? (x.kind === 'string' ? '' : x.kind === 'bool' ? false : x.kind === 'point' ? { x: 0, y: 0 } : x.kind === 'enum' ? x.enumValues[0].name : 0));
        const td = el('td'); td.append(control); tr.append(td);
        return [x.name, control];
      });
      const del = el('button', '删除', 'danger');
      del.onclick = () => { tr.remove(); renumber(); };
      const td = el('td'); td.append(del); tr.append(td);
      // Same key order as the server sends, so unchanged lists compare equal.
      const controls = Object.fromEntries(cells);
      tr.read = () => Object.fromEntries(f.itemFields.map(x => [x.name, x.readOnly ? row[x.name] : controls[x.name].read()]));
      body.append(tr);
    };
    const renumber = () => [...body.children].forEach((tr, i) => tr.firstChild.textContent = String(i + 1));

    (rows || []).forEach(r => addRow(r));
    const add = el('button', `+ 添加${f.label}`);
    add.onclick = () => { addRow(); body.lastChild.scrollIntoView({ block: 'nearest' }); };
    const count = el('span', `共 ${(rows || []).length} 条`, 'muted');
    const bar = el('div', undefined, 'row'); bar.append(add, count);
    const scroller = el('div', undefined, 'listScroll'); scroller.append(table);
    wrap.append(scroller, bar);
    wrap.read = () => [...body.children].map(tr => tr.read());
    return wrap;
  }

  function input(f, value) {
    switch (f.kind) {
      case 'bool': {
        const c = Object.assign(document.createElement('input'), { type: 'checkbox', checked: !!value });
        c.read = () => c.checked; return c;
      }
      case 'enum': {
        if (f.flags) {
          // One checkbox per single-bit value; combined names like WarWizTao are just shortcuts.
          const bits = f.enumValues.filter(v => v.value > 0 && (v.value & (v.value - 1)) === 0);
          const current = f.enumValues.filter(v => String(value).split(', ').includes(v.name))
            .reduce((acc, v) => acc | v.value, 0);
          const wrap = el('div', undefined, 'row');
          const boxes = bits.map(b => {
            const c = Object.assign(document.createElement('input'), { type: 'checkbox', checked: (current & b.value) !== 0 });
            const lab = el('label'); lab.append(c, ' ' + enumLabel(f.enumType, b.name));
            wrap.append(lab);
            return [c, b.value];
          });
          wrap.read = () => {
            const n = boxes.reduce((acc, [c, v]) => c.checked ? acc | v : acc, 0);
            const exact = f.enumValues.find(v => v.value === n);
            return exact ? exact.name : n;
          };
          return wrap;
        }
        const s = enumSelect(f, value); s.read = () => s.value; return s;
      }
      case 'stats': return statsEditor(f, value);
      case 'list': return listEditor(f, value);
      case 'intlist': {
        const t = Object.assign(document.createElement('input'), { type: 'text', value: (value || []).join(', '), placeholder: '编号，用逗号分隔' });
        const hint = el('div', '', 'refName');
        const update = async () => {
          const m = await names(f.refTable);
          hint.textContent = t.read().map(v => `${v}:${m.get(v) ?? '不存在'}`).join('  ');
        };
        t.read = () => t.value.split(/[,，\s]+/).filter(Boolean).map(Number);
        t.addEventListener('input', update); update();
        const w = el('div'); w.append(t, hint); w.read = t.read; return w;
      }
      case 'point': {
        const p = el('div', undefined, 'pair');
        const x = Object.assign(document.createElement('input'), { type: 'number', value: value?.x ?? 0 });
        const y = Object.assign(document.createElement('input'), { type: 'number', value: value?.y ?? 0 });
        p.append(x, y);
        p.read = () => ({ x: parseInt(x.value, 10) || 0, y: parseInt(y.value, 10) || 0 });
        return p;
      }
      case 'color': {
        const t = Object.assign(document.createElement('input'), { type: 'text', value, placeholder: '#AARRGGBB' });
        t.read = () => t.value; return t;
      }
      case 'int': case 'float': {
        const n = Object.assign(document.createElement('input'), { type: 'number', value, step: f.kind === 'int' ? 1 : 'any' });
        if (f.range) { n.min = f.range.min; n.max = f.range.max; }
        n.read = () => Number(n.value);
        return withRefHint(f, n);
      }
      default: {
        const long = f.name === 'ToolTip';
        const t = document.createElement(long ? 'textarea' : 'input');
        if (!long) t.type = 'text';
        t.value = value ?? '';
        t.read = () => t.value; return t;
      }
    }
  }

  async function open(key) {
    selected = key;
    const record = await api(`/api/db/${current.key}/${key}`);
    const box = $('dbEditor');
    const title = record.Name || record.Title || record.Spell || (record.ItemIndex !== undefined ? (await names('items')).get(record.ItemIndex) : null) || key;
    box.replaceChildren(el('h2', `${current.label}：${title}（编号 ${key}）`));

    const form = el('div', undefined, 'form');
    const inputs = {};
    schema.forEach(f => {
      const lab = el('label', label(f.name));
      if (FIELD_LABELS[f.name]) lab.append(el('small', f.name));
      if (f.readOnly) { form.append(lab, el('div', display(record[f.name], f.name))); return; }
      const i = input(f, record[f.name]);
      inputs[f.name] = { input: i, original: JSON.stringify(record[f.name]) };
      form.append(lab, i);
    });
    box.append(form);

    const msg = el('div', undefined, 'msg');
    const save = el('button', '保存到编辑副本', 'primary');
    save.onclick = async () => {
      const body = {};
      for (const [name, { input: i, original }] of Object.entries(inputs)) {
        const v = i.read();
        if (JSON.stringify(v) !== original) body[name] = v;
      }
      if (!Object.keys(body).length) { setMsg(msg, '没有修改'); return; }
      if ('Name' in body && (current.key === 'items' || current.key === 'monsters') &&
          !confirm(`掉落文件（Envir/Drops）和 NPC 脚本是按名称引用${current.label}的。\n改名后，引用旧名称“${JSON.parse(inputs.Name.original)}”的地方会失效，需要手动修改这些文件。\n确定改名吗？`)) return;
      try {
        await api(`/api/db/${current.key}/${key}`, { method: 'PUT', body: JSON.stringify(body) });
        setMsg(msg, `已保存 ${Object.keys(body).length} 个字段。点上方“应用修改”后生效。`, 'ok');
        refreshDirty();
        load();
        Object.entries(body).forEach(([n, v]) => inputs[n].original = JSON.stringify(v));
      } catch (e) { setMsg(msg, '保存失败：' + e.message, 'error'); }
    };
    const actions = el('div', undefined, 'actions');
    actions.append(save);
    if (current.key === 'maps') {
      const vis = el('button', '可视化编辑');
      vis.onclick = () => window.MapEditor.open(key, title);
      actions.append(vis);
    }
    if (current.canDelete) {
      const del = el('button', '删除', 'danger');
      del.onclick = () => remove(key, title, msg);
      actions.append(del);
    }
    actions.append(msg);
    box.append(actions);
    load();
  }

  function describeRefs(refs) {
    const lines = list => list.map(r => `· [${r.where}] ${r.what}`).join('\n');
    let text = '';
    if (refs.blocking.length) text += `以下数据还在引用它，需要先修改或删除：\n${lines(refs.blocking.slice(0, 20))}\n`;
    if (refs.warnings.length) {
      text += `${text ? '\n' : ''}以下地方提到了它（共 ${refs.warningTotal} 处${refs.warningTotal > refs.warnings.length ? '，只列出前 ' + refs.warnings.length + ' 处' : ''}）：\n`;
      text += lines(refs.warnings.slice(0, 20));
      if (refs.warnings.length > 20) text += `\n……还有 ${refs.warningTotal - 20} 处`;
    }
    return text;
  }

  async function remove(key, title, msg) {
    let refs;
    try { refs = await api(`/api/db/${current.key}/${key}/references`); }
    catch (e) { setMsg(msg, '检查引用失败：' + e.message, 'error'); return; }

    if (refs.blocking.length) { alert(`不能删除“${title}”。\n\n${describeRefs(refs)}`); return; }
    const warn = refs.warningTotal ? `\n\n${describeRefs(refs)}\n\n删除后，玩家身上的这些物品、文件里的这些行会失效。` : '';
    if (!confirm(`从编辑副本删除${current.label}“${title}”？点“应用修改”后才会真正生效。${warn}`)) return;

    try {
      await api(`/api/db/${current.key}/${key}?force=${refs.warningTotal > 0}`, { method: 'DELETE' });
      selected = null;
      $('dbEditor').replaceChildren(el('div', `已删除“${title}”。点上方“应用修改”后生效，点“放弃修改”可以撤销。`, 'msg ok'));
      refreshDirty();
      load();
    } catch (e) {
      if (e.body?.references) alert(`删除失败：${e.message}\n\n${describeRefs(e.body.references)}`);
      else setMsg(msg, '删除失败：' + e.message, 'error');
    }
  }

  $('dbSearchBtn').onclick = () => load(1);
  $('dbSearch').onkeydown = e => { if (e.key === 'Enter') load(1); };
  $('dbCreateBtn').onclick = async () => {
    let query = '';
    if (current.createNeedsItem) {
      const v = prompt('要上架的物品编号（可以先在“物品”里搜索编号）');
      if (!v) return;
      query = '?item=' + encodeURIComponent(v.trim());
    } else if (!confirm(`新增一条${current.label}记录？`)) return;
    let key;
    try { ({ key } = await api(`/api/db/${current.key}${query}`, { method: 'POST' })); }
    catch (e) { alert('新增失败：' + e.message); return; }
    refreshDirty();
    $('dbSearch').value = String(key);
    await load(1);
    open(key);
  };

  window.Admin.onView('database', () => init().catch(e => console.error(e)));
})();
