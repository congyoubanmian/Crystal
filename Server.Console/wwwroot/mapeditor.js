// Visual map editor (web counterpart of Server.MirForms/VisualMapInfo).
// Draws the walkability grid and lets you place/move/resize spawn points, safe zones, teleports and mine zones.
// Changes are kept locally until "保存到编辑副本", which PUTs the four lists back to /api/db/maps/{index}.
window.MapEditor = (() => {
  const { api, el, setMsg, refreshDirty } = window.Admin;

  const LAYERS = {
    Respawns: { label: '刷怪点', color: '#e0645a', sizeField: 'Spread', defaults: () => ({ MonsterIndex: 1, Location: null, Count: 1, Spread: 5, Delay: 5, RandomDelay: 0, Direction: 0, RoutePath: '', SaveRespawnTime: false, RespawnTicks: 0 }) },
    SafeZones: { label: '安全区', color: '#5ac47a', sizeField: 'Size', defaults: () => ({ Location: null, Size: 5, StartPoint: false }) },
    Movements: { label: '传送点', color: '#5aa8e0', locField: 'Source', defaults: () => ({ MapIndex: 1, Source: null, Destination: { x: 0, y: 0 }, NeedHole: false, NeedMove: false, ShowOnBigMap: false, ConquestIndex: 0, Icon: 0 }) },
    MineZones: { label: '矿区', color: '#d4a24c', sizeField: 'Size', defaults: () => ({ Mine: 0, Location: null, Size: 5 }) },
  };
  const PROPS = {
    Respawns: [['MonsterIndex', '怪物编号', 'ref:monsters'], ['Count', '数量'], ['Spread', '范围'], ['Delay', '刷新间隔(分)'], ['RandomDelay', '随机间隔(分)'], ['Direction', '方向'], ['RoutePath', '巡逻路线', 'text']],
    SafeZones: [['Size', '大小'], ['StartPoint', '出生点', 'bool']],
    Movements: [['MapIndex', '目标地图', 'ref:maps'], ['Destination', '目标坐标', 'point'], ['NeedHole', '需要洞穴', 'bool'], ['NeedMove', '需要移动', 'bool'], ['ShowOnBigMap', '大地图显示', 'bool'], ['Icon', '图标']],
    MineZones: [['Mine', '矿类型'], ['Size', '大小']],
  };

  let state = null;
  let listening = false;

  async function allRows(type) {
    const out = [];
    for (let page = 1; ; page++) {
      const d = await api(`/api/db/${type}?size=500&page=${page}`);
      out.push(...d.rows.map(r => ({ key: r.key, ...r.values })));
      if (page * d.size >= d.total) return out;
    }
  }

  function locOf(layer, item) { return item[LAYERS[layer].locField || 'Location']; }
  function sizeOf(layer, item) { const f = LAYERS[layer].sizeField; return f ? item[f] : 0; }

  async function open(mapKey, title) {
    const [record, grid] = await Promise.all([api(`/api/db/maps/${mapKey}`), api(`/api/maps/${mapKey}/grid`).catch(e => ({ error: e.message }))]);
    if (grid.error) { alert('无法加载地图格子：' + grid.error); return; }
    const [monsters, maps, npcs] = await Promise.all([
      api('/api/db/monsters/names'), api('/api/db/maps/names'),
      allRows('npcs'),
    ]);

    state = {
      mapKey, title, grid,
      data: { Respawns: record.Respawns, SafeZones: record.SafeZones, Movements: record.Movements, MineZones: record.MineZones },
      original: JSON.stringify([record.Respawns, record.SafeZones, record.Movements, record.MineZones]),
      names: { monsters: new Map(monsters.map(x => [x.key, x.name])), maps: new Map(maps.map(x => [x.key, x.name])) },
      npcs: npcs.filter(n => n.MapIndex === mapKey),
      visible: { Respawns: true, SafeZones: true, Movements: true, MineZones: true, NPCs: true },
      tool: 'select', selected: null, scale: 1, ox: 0, oy: 0, drag: null, hover: null,
    };
    buildGridImage();
    buildUI();
  }

  function dirty() { return state && JSON.stringify([state.data.Respawns, state.data.SafeZones, state.data.Movements, state.data.MineZones]) !== state.original; }

  // ---------------------------------------------------------------- UI
  function buildUI() {
    document.getElementById('mapEditor')?.remove();
    const root = el('div', undefined, 'mapEditor'); root.id = 'mapEditor';

    const bar = el('div', undefined, 'meBar');
    bar.append(el('strong', `地图 ${state.mapKey} ${state.title}（${state.grid.fileName}.map，${state.grid.width}×${state.grid.height}）`));
    const tools = el('div', undefined, 'row');
    const toolBtn = (id, text) => {
      const b = el('button', text, 'tab'); b.dataset.tool = id;
      b.onclick = () => { state.tool = id; tools.querySelectorAll('button').forEach(x => x.classList.toggle('active', x.dataset.tool === id)); };
      return b;
    };
    tools.append(toolBtn('select', '选择/移动'), ...Object.entries(LAYERS).map(([k, l]) => toolBtn(k, '+ ' + l.label)));
    tools.firstChild.classList.add('active');
    const layers = el('div', undefined, 'row');
    Object.entries({ ...Object.fromEntries(Object.entries(LAYERS).map(([k, l]) => [k, l.label])), NPCs: 'NPC' }).forEach(([k, label]) => {
      const lab = el('label'); const c = Object.assign(document.createElement('input'), { type: 'checkbox', checked: true });
      c.onchange = () => { state.visible[k] = c.checked; draw(); };
      const sw = el('span', '■'); sw.style.color = (LAYERS[k] || { color: '#c9a0ff' }).color;
      lab.append(c, sw, ' ' + label); layers.append(lab);
    });
    const msg = el('span', '', 'msg'); msg.id = 'meMsg';
    const save = el('button', '保存到编辑副本', 'primary');
    save.onclick = saveAll;
    const close = el('button', '关闭');
    close.onclick = () => { if (dirty() && !confirm('有未保存的修改，确定关闭？')) return; root.remove(); state = null; };
    const fitBtn = el('button', '适应窗口'); fitBtn.onclick = () => { fit(); draw(); };
    bar.append(tools, layers, fitBtn, save, close, msg);

    const body = el('div', undefined, 'meBody');
    const canvas = document.createElement('canvas'); canvas.id = 'meCanvas';
    const side = el('div', undefined, 'meSide'); side.id = 'meSide';
    const status = el('div', '', 'meStatus'); status.id = 'meStatus';
    const wrap = el('div', undefined, 'meCanvasWrap'); wrap.append(canvas, status);
    body.append(wrap, side);
    root.append(bar, body);
    document.body.append(root);

    const resize = () => {
      if (!state) return;
      canvas.width = wrap.clientWidth; canvas.height = wrap.clientHeight;
      if (!state.fitted && canvas.width > 0 && state.gridImage) { fit(); state.fitted = true; }
      draw();
    };
    new ResizeObserver(resize).observe(wrap);
    canvas.addEventListener('wheel', onWheel, { passive: false });
    canvas.addEventListener('mousedown', onDown);
    canvas.addEventListener('contextmenu', e => e.preventDefault());
    if (!listening) {
      listening = true;
      window.addEventListener('mousemove', onMove);
      window.addEventListener('mouseup', onUp);
      window.addEventListener('keydown', onKey);
    }
    renderSide();
  }

  function buildGridImage() {
    const { width: w, height: h, cells } = state.grid;
    const bytes = Uint8Array.from(atob(cells), ch => ch.charCodeAt(0));
    const off = document.createElement('canvas'); off.width = w; off.height = h;
    const ctx = off.getContext('2d');
    const img = ctx.createImageData(w, h);
    const colors = [[58, 62, 70], [18, 19, 22], [92, 70, 48], [18, 19, 22]];
    for (let i = 0; i < w * h; i++) {
      const v = (bytes[i >> 2] >> ((i & 3) * 2)) & 3;
      const c = colors[v];
      img.data.set([c[0], c[1], c[2], 255], i * 4);
    }
    ctx.putImageData(img, 0, 0);
    state.gridImage = off;
  }

  function fit() {
    const c = document.getElementById('meCanvas');
    const s = Math.min(c.width / state.grid.width, c.height / state.grid.height);
    state.scale = Math.max(0.1, s);
    state.ox = (c.width - state.grid.width * state.scale) / 2;
    state.oy = (c.height - state.grid.height * state.scale) / 2;
  }

  const toScreen = (x, y) => [state.ox + x * state.scale, state.oy + y * state.scale];
  const toCell = (sx, sy) => [Math.floor((sx - state.ox) / state.scale), Math.floor((sy - state.oy) / state.scale)];

  // ---------------------------------------------------------------- drawing
  function draw() {
    const c = document.getElementById('meCanvas');
    if (!c || !state?.gridImage) return;
    const ctx = c.getContext('2d');
    ctx.fillStyle = '#0d0e10'; ctx.fillRect(0, 0, c.width, c.height);
    ctx.imageSmoothingEnabled = false;
    ctx.drawImage(state.gridImage, state.ox, state.oy, state.grid.width * state.scale, state.grid.height * state.scale);

    const s = state.scale;
    ctx.font = '12px system-ui, "Noto Sans CJK SC", sans-serif';
    for (const [layer, def] of Object.entries(LAYERS)) {
      if (!state.visible[layer]) continue;
      state.data[layer].forEach((item, i) => {
        const loc = locOf(layer, item); if (!loc) return;
        const r = sizeOf(layer, item);
        const [x, y] = toScreen(loc.x - r, loc.y - r);
        const size = (2 * r + 1) * s;
        const sel = state.selected?.layer === layer && state.selected.index === i;
        ctx.globalAlpha = sel ? 0.35 : 0.07; ctx.fillStyle = def.color;
        if (layer === 'Movements') {
          const [cx, cy] = toScreen(loc.x + 0.5, loc.y + 0.5);
          ctx.globalAlpha = 1; ctx.beginPath(); ctx.arc(cx, cy, Math.max(4, s * 0.8), 0, Math.PI * 2); ctx.fill();
        } else {
          ctx.fillRect(x, y, size, size);
          ctx.globalAlpha = 1; ctx.strokeStyle = def.color; ctx.lineWidth = sel ? 2 : 1; ctx.strokeRect(x, y, size, size);
        }
        ctx.globalAlpha = 1;
        if (sel) { ctx.strokeStyle = '#fff'; ctx.lineWidth = 2; ctx.strokeRect(x - 2, y - 2, size + 4, size + 4); }
        if (s >= 1.5 || sel) {
          const label = layer === 'Respawns' ? `${state.names.monsters.get(item.MonsterIndex) ?? '#' + item.MonsterIndex}×${item.Count}`
            : layer === 'Movements' ? `→ ${state.names.maps.get(item.MapIndex) ?? item.MapIndex}` : '';
          if (label) { ctx.fillStyle = '#fff'; ctx.fillText(label, x + 2, y - 3); }
        }
      });
    }
    if (state.visible.NPCs) {
      ctx.fillStyle = '#c9a0ff';
      state.npcs.forEach(n => {
        const [cx, cy] = toScreen(n.Location.x + 0.5, n.Location.y + 0.5);
        ctx.fillRect(cx - 3, cy - 3, 6, 6);
        if (s >= 2) ctx.fillText(n.Name, cx + 5, cy + 4);
      });
    }
  }

  // ---------------------------------------------------------------- interaction
  function hit(cx, cy) {
    // Smallest shape under the cursor wins, so nested zones stay selectable.
    let best = null;
    for (const layer of Object.keys(LAYERS)) {
      if (!state.visible[layer]) continue;
      state.data[layer].forEach((item, index) => {
        const loc = locOf(layer, item); if (!loc) return;
        const r = Math.max(sizeOf(layer, item), layer === 'Movements' ? Math.ceil(2 / state.scale) : 0);
        if (Math.abs(cx - loc.x) <= r && Math.abs(cy - loc.y) <= r && (!best || r < best.r)) best = { layer, index, r };
      });
    }
    return best;
  }

  function onDown(e) {
    const rect = e.target.getBoundingClientRect();
    const sx = e.clientX - rect.left, sy = e.clientY - rect.top;
    const [cx, cy] = toCell(sx, sy);
    if (e.button === 1 || e.button === 2 || (e.button === 0 && e.altKey)) {
      state.drag = { kind: 'pan', sx, sy, ox: state.ox, oy: state.oy }; return;
    }
    if (state.tool !== 'select') {
      if (cx < 0 || cy < 0 || cx >= state.grid.width || cy >= state.grid.height) return;
      const item = LAYERS[state.tool].defaults();
      item[LAYERS[state.tool].locField || 'Location'] = { x: cx, y: cy };
      state.data[state.tool].push(item);
      state.selected = { layer: state.tool, index: state.data[state.tool].length - 1 };
      renderSide(); draw(); return;
    }
    const h = hit(cx, cy);
    state.selected = h ? { layer: h.layer, index: h.index } : null;
    if (h) {
      const loc = locOf(h.layer, state.data[h.layer][h.index]);
      state.drag = { kind: 'move', dx: cx - loc.x, dy: cy - loc.y };
    } else {
      state.drag = { kind: 'pan', sx, sy, ox: state.ox, oy: state.oy };
    }
    renderSide(); draw();
  }

  function onMove(e) {
    const c = document.getElementById('meCanvas'); if (!c || !state) return;
    const rect = c.getBoundingClientRect();
    const sx = e.clientX - rect.left, sy = e.clientY - rect.top;
    const [cx, cy] = toCell(sx, sy);
    const inside = cx >= 0 && cy >= 0 && cx < state.grid.width && cy < state.grid.height;
    document.getElementById('meStatus').textContent = inside ? `坐标 ${cx}, ${cy}  缩放 ${state.scale.toFixed(2)}x` : '';
    if (!state.drag) return;
    if (state.drag.kind === 'pan') {
      state.ox = state.drag.ox + sx - state.drag.sx; state.oy = state.drag.oy + sy - state.drag.sy; draw();
    } else if (state.drag.kind === 'move' && state.selected && inside) {
      const { layer, index } = state.selected;
      const item = state.data[layer][index];
      item[LAYERS[layer].locField || 'Location'] = { x: cx - state.drag.dx, y: cy - state.drag.dy };
      state.drag.moved = true;
      draw();
    }
  }

  function onUp() { if (state?.drag?.moved) renderSide(); if (state) state.drag = null; }

  function onWheel(e) {
    e.preventDefault();
    const rect = e.target.getBoundingClientRect();
    const sx = e.clientX - rect.left, sy = e.clientY - rect.top;
    const factor = e.deltaY < 0 ? 1.25 : 0.8;
    const ns = Math.min(40, Math.max(0.1, state.scale * factor));
    state.ox = sx - (sx - state.ox) * (ns / state.scale);
    state.oy = sy - (sy - state.oy) * (ns / state.scale);
    state.scale = ns;
    draw();
  }

  function onKey(e) {
    if (!state || !document.getElementById('mapEditor')) return;
    if ((e.key === 'Delete' || e.key === 'Backspace') && state.selected && !/INPUT|TEXTAREA|SELECT/.test(document.activeElement.tagName)) {
      removeSelected();
    }
  }

  function removeSelected() {
    const { layer, index } = state.selected;
    state.data[layer].splice(index, 1);
    state.selected = null;
    renderSide(); draw();
  }

  // ---------------------------------------------------------------- side panel
  function renderSide() {
    const side = document.getElementById('meSide'); if (!side) return;
    side.replaceChildren();
    side.append(el('h3', '统计'));
    Object.entries(LAYERS).forEach(([k, l]) => side.append(el('div', `${l.label}：${state.data[k].length}`, 'muted')));
    side.append(el('div', `NPC：${state.npcs.length}（在 NPC 表里编辑）`, 'muted'));
    side.append(el('div', '滚轮缩放，拖动空白处或右键平移；选中后拖动可移动，按 Delete 删除。', 'msg'));

    if (!state.selected) return;
    const { layer, index } = state.selected;
    const item = state.data[layer][index];
    side.append(el('h3', `${LAYERS[layer].label} #${index + 1}`));
    const form = el('div', undefined, 'form');
    const loc = locOf(layer, item);
    const pair = (p, onChange) => {
      const w = el('div', undefined, 'pair');
      const x = Object.assign(document.createElement('input'), { type: 'number', value: p.x });
      const y = Object.assign(document.createElement('input'), { type: 'number', value: p.y });
      const upd = () => { onChange({ x: Number(x.value), y: Number(y.value) }); draw(); };
      x.oninput = upd; y.oninput = upd; w.append(x, y); return w;
    };
    form.append(el('label', layer === 'Movements' ? '起点' : '中心'), pair(loc, v => item[LAYERS[layer].locField || 'Location'] = v));
    for (const [field, label, kind] of PROPS[layer]) {
      form.append(el('label', label));
      if (kind === 'bool') {
        const c = Object.assign(document.createElement('input'), { type: 'checkbox', checked: !!item[field] });
        c.onchange = () => { item[field] = c.checked; draw(); };
        form.append(c);
      } else if (kind === 'point') {
        form.append(pair(item[field] || { x: 0, y: 0 }, v => item[field] = v));
      } else if (kind === 'text') {
        const t = Object.assign(document.createElement('input'), { type: 'text', value: item[field] ?? '' });
        t.oninput = () => { item[field] = t.value; };
        form.append(t);
      } else {
        const w = el('div', undefined, 'ref');
        const n = Object.assign(document.createElement('input'), { type: 'number', value: item[field] ?? 0 });
        const hint = el('span', '', 'refName');
        const refTable = kind?.startsWith('ref:') ? kind.slice(4) : null;
        const upd = () => {
          item[field] = Number(n.value);
          if (refTable) { const nm = state.names[refTable].get(item[field]); hint.textContent = nm ?? '不存在'; hint.classList.toggle('bad', nm === undefined); }
          draw();
        };
        n.oninput = upd; upd();
        w.append(n, hint); form.append(w);
      }
    }
    side.append(form);
    const del = el('button', '删除', 'danger'); del.onclick = removeSelected;
    side.append(del);
  }

  async function saveAll() {
    const msg = document.getElementById('meMsg');
    try {
      const r = await api(`/api/db/maps/${state.mapKey}`, { method: 'PUT', body: JSON.stringify(state.data) });
      state.data = { Respawns: r.Respawns, SafeZones: r.SafeZones, Movements: r.Movements, MineZones: r.MineZones };
      state.original = JSON.stringify([r.Respawns, r.SafeZones, r.Movements, r.MineZones]);
      state.selected = null;
      setMsg(msg, '已保存到编辑副本，点“应用修改”后生效', 'ok');
      refreshDirty(); renderSide(); draw();
    } catch (e) {
      setMsg(msg, '保存失败：' + e.message, 'error');
    }
  }

  return { open };
})();
