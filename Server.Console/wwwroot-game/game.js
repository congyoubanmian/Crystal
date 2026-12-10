// Browser game client, phase 1: account, characters, entering the world, movement, attacking, chat.
// Graphics are placeholders (map grid + coloured markers) until the client's .lib assets are converted.
'use strict';
(() => {
  const $ = id => document.getElementById(id);
  const el = (tag, text, cls) => { const e = document.createElement(tag); if (text != null) e.textContent = text; if (cls) e.className = cls; return e; };
  const CLASS = ['战士', '法师', '道士', '刺客', '弓箭手'];
  const GENDER = ['男', '女'];
  const MOVE_MS = 600;               // HumanObject.MoveDelay
  const DIRS = [[0, -1], [1, -1], [1, 0], [1, 1], [0, 1], [-1, 1], [-1, 0], [-1, -1]]; // MirDirection order

  const MSG = {
    login: ['服务器暂不允许登录', '账号格式不正确', '密码格式不正确', '账号不存在', '密码错误', '需要修改密码，请用桌面客户端修改'],
    newAccount: ['服务器暂不允许注册（或本 IP 注册太多）', '账号格式不正确（3-15 位字母或数字）', '密码格式不正确（5-15 位）', '邮箱格式不正确', '昵称太长', '密保问题太长', '密保答案太长', '账号已存在', null],
    newCharacter: ['服务器暂不允许创建角色', '角色名不可用（3-15 个中文、字母或数字）', '性别无效', '职业不可用', '角色数量已达上限', '角色名已存在'],
    startGame: ['服务器暂不允许进入游戏', '账号无效，请重新登录', '角色不存在', '角色被封禁'],
    disconnect: { 0: '连接已断开', 1: '服务器已关闭', 2: '账号在其他地方登录', 3: '服务器错误', 4: '你被管理员踢下线', 5: '连接超时', 6: '账号被封禁' },
  };

  let conn = null, ids = null;
  let characters = [], selectedChar = null;
  const world = { me: null, map: null, grid: null, objects: new Map(), nextMove: 0, target: null, keys: new Set() };

  function show(screen) {
    document.querySelectorAll('.screen').forEach(s => s.classList.toggle('hidden', s.id !== 'scr-' + screen));
    if (screen === 'game') resize();
  }
  function msg(id, text, kind) { const m = $(id); m.textContent = text || ''; m.className = 'msg' + (kind ? ' ' + kind : ''); }
  function toast(text) { const t = $('toast'); t.textContent = text; t.classList.remove('hidden'); clearTimeout(toast.t); toast.t = setTimeout(() => t.classList.add('hidden'), 3000); }

  // ------------------------------------------------------------ connection
  async function connect() {
    if (conn) return;
    ids ??= await (await fetch('/protocol')).json();
    conn = new Proto.Connection(ids, onPacket, () => {
      conn = null;
      clearInterval(connect.keepAlive);
      if (!$('scr-login').classList.contains('hidden')) return;
      show('login'); msg('loginMsg', '与服务器的连接已断开', 'error');
    });
    await conn.open();
    conn.send('ClientVersion');
    connect.keepAlive = setInterval(() => conn?.send('KeepAlive'), 5000);
  }

  function onPacket(name, p) {
    const h = handlers[name];
    if (h) h(p);
  }

  const handlers = {
    ClientVersion: p => { if (p.result !== 1) msg('loginMsg', '客户端版本不匹配', 'error'); },
    Disconnect: p => { show('login'); msg('loginMsg', MSG.disconnect[p.reason] || '连接已断开', 'error'); conn?.close(); },
    NewAccount: p => {
      if (p.result === 8) { msg('regMsg', '注册成功，请登录', 'ok'); $('loginId').value = $('regId').value; setTimeout(() => show('login'), 800); }
      else msg('regMsg', MSG.newAccount[p.result] || '注册失败', 'error');
    },
    Login: p => msg('loginMsg', MSG.login[p.result] || '登录失败', 'error'),
    LoginBanned: p => msg('loginMsg', `账号被封禁：${p.reason}，到期 ${p.expiry.toLocaleString()}`, 'error'),
    LoginSuccess: p => { characters = p.characters; selectedChar = characters[0]?.index ?? null; renderChars(); show('select'); msg('selectMsg', ''); },
    NewCharacter: p => msg('selectMsg', MSG.newCharacter[p.result] || '创建失败', 'error'),
    NewCharacterSuccess: p => { characters.push(p.character); selectedChar = p.character.index; renderChars(); $('newName').value = ''; msg('selectMsg', '角色已创建', 'ok'); },
    DeleteCharacter: () => msg('selectMsg', '删除失败', 'error'),
    DeleteCharacterSuccess: p => { characters = characters.filter(c => c.index !== p.index); selectedChar = characters[0]?.index ?? null; renderChars(); msg('selectMsg', '角色已删除', 'ok'); },
    StartGame: p => { if (p.result === 4) { show('game'); addChat('已进入游戏', 2); } else msg('selectMsg', MSG.startGame[p.result] || '无法进入游戏', 'error'); },
    StartGameBanned: p => msg('selectMsg', `角色被封禁：${p.reason}`, 'error'),
    StartGameDelay: p => msg('selectMsg', `请等待 ${Math.ceil(p.ms / 1000)} 秒后再进入`, 'error'),

    MapInformation: p => setMap(p),
    MapChanged: p => { world.objects.clear(); setMap(p); if (world.me) { world.me.location = p.location; world.me.dir = p.dir; } },
    UserInformation: p => { world.me = { ...p, maxHp: p.hp || 1, maxMp: p.mp || 1 }; updateHud(); },
    UserLocation: p => { if (world.me) { world.me.location = p.location; world.me.dir = p.dir; world.target = null; } },
    HealthChanged: p => { if (!world.me) return; world.me.hp = p.hp; world.me.mp = p.mp; world.me.maxHp = Math.max(world.me.maxHp, p.hp); world.me.maxMp = Math.max(world.me.maxMp, p.mp); updateHud(); },
    LevelChanged: p => { if (!world.me) return; Object.assign(world.me, { level: p.level, exp: p.exp, maxExp: p.maxExp }); updateHud(); addChat(`升级到 ${p.level} 级`, 10); },
    ObjectPlayer: addObject, ObjectMonster: addObject, ObjectNPC: addObject,
    ObjectRemove: p => world.objects.delete(p.id),
    ObjectWalk: moveObject, ObjectRun: moveObject, ObjectTurn: moveObject,
    ObjectDied: p => { const o = world.objects.get(p.id); if (o) { o.dead = true; o.location = p.location; } },
    ObjectRevived: p => { const o = world.objects.get(p.id); if (o) o.dead = false; },
    ObjectHealth: p => { const o = world.objects.get(p.id); if (o) o.hpPercent = p.percent; },
    Chat: p => addChat(p.message, p.type),
    ObjectChat: p => addChat(p.text, p.type),
    Revived: () => addChat('你复活了', 2),
  };

  function addObject(p) { world.objects.set(p.id, { ...world.objects.get(p.id), ...p }); }
  function moveObject(p) { const o = world.objects.get(p.id); if (o) { o.location = p.location; o.dir = p.dir; } }

  async function setMap(p) {
    world.map = p;
    world.grid = null;
    $('hudMap').textContent = `${p.title}（${p.fileName}）`;
    try {
      const g = await (await fetch(`/maps/${encodeURIComponent(p.fileName)}`)).json();
      const bytes = Uint8Array.from(atob(g.cells), c => c.charCodeAt(0));
      world.grid = { w: g.width, h: g.height, at: (x, y) => (x < 0 || y < 0 || x >= g.width || y >= g.height) ? 1 : (bytes[(y * g.width + x) >> 2] >> (((y * g.width + x) & 3) * 2)) & 3 };
    } catch { toast('地图格子加载失败'); }
  }

  // ------------------------------------------------------------ screens
  $('loginBtn').onclick = async () => {
    const account = $('loginId').value.trim(), password = $('loginPw').value;
    if (!account || !password) { msg('loginMsg', '请输入账号和密码', 'error'); return; }
    try { await connect(); conn.send('Login', { account, password }); msg('loginMsg', '登录中…'); }
    catch (e) { msg('loginMsg', e.message, 'error'); }
  };
  $('loginPw').onkeydown = e => { if (e.key === 'Enter') $('loginBtn').click(); };
  $('toRegisterBtn').onclick = () => show('register');
  $('backToLoginBtn').onclick = () => show('login');
  $('registerBtn').onclick = async () => {
    if ($('regPw').value !== $('regPw2').value) { msg('regMsg', '两次输入的密码不一致', 'error'); return; }
    try {
      await connect();
      conn.send('NewAccount', { account: $('regId').value.trim(), password: $('regPw').value, userName: $('regName').value.trim(), email: $('regEmail').value.trim() });
    } catch (e) { msg('regMsg', e.message, 'error'); }
  };

  function renderChars() {
    const list = $('charList');
    list.replaceChildren(...(characters.length ? characters.map(c => {
      const d = el('div', null, 'char' + (c.index === selectedChar ? ' selected' : ''));
      d.append(el('span', `${c.name}`), el('span', `${c.level} 级 ${CLASS[c.cls] ?? ''} ${GENDER[c.gender] ?? ''}`, 'muted'));
      d.onclick = () => { selectedChar = c.index; renderChars(); };
      d.ondblclick = () => $('startBtn').click();
      return d;
    }) : [el('div', '还没有角色，请在下方创建', 'muted')]));
  }
  $('startBtn').onclick = () => { if (selectedChar != null) conn?.send('StartGame', { index: selectedChar }); };
  $('deleteBtn').onclick = () => {
    const c = characters.find(x => x.index === selectedChar);
    if (c && confirm(`确定删除角色 ${c.name}？`)) conn?.send('DeleteCharacter', { index: c.index });
  };
  $('createBtn').onclick = () => conn?.send('NewCharacter', { name: $('newName').value.trim(), cls: Number($('newClass').value), gender: Number($('newGender').value) });
  $('logoutBtn').onclick = () => { conn?.close(); show('login'); };

  // ------------------------------------------------------------ HUD & chat
  function updateHud() {
    const m = world.me; if (!m) return;
    $('hudName').textContent = `${m.name}  ${m.level} 级 ${CLASS[m.cls] ?? ''}${m.guildName ? '  ' + m.guildName : ''}`;
    const bar = (id, v, max, text) => { $(id).style.width = `${Math.max(0, Math.min(100, max ? v / max * 100 : 0))}%`; $(id.replace('Bar', 'Text')).textContent = text; };
    bar('hpBar', m.hp, m.maxHp, `HP ${m.hp}/${m.maxHp}`);
    bar('mpBar', m.mp, m.maxMp, `MP ${m.mp}/${m.maxMp}`);
    bar('expBar', m.exp, m.maxExp, `经验 ${m.maxExp ? (m.exp / m.maxExp * 100).toFixed(1) : 0}%`);
  }
  const CHAT_CLASS = { 1: 'c-shout', 2: 'c-system', 3: 'c-hint', 4: 'c-announce', 5: 'c-group', 6: 'c-whisper', 7: 'c-whisper', 8: 'c-guild', 10: 'c-system', 11: 'c-system', 14: 'c-shout', 15: 'c-shout', 16: 'c-announce' };
  function addChat(text, type) {
    const log = $('chatLog');
    log.append(el('div', text, CHAT_CLASS[type] || ''));
    while (log.children.length > 200) log.firstChild.remove();
    log.scrollTop = log.scrollHeight;
  }
  $('chatInput').onkeydown = e => {
    if (e.key === 'Enter') {
      const text = $('chatInput').value.trim();
      if (text) conn?.send('Chat', { message: text });
      $('chatInput').value = ''; $('chatInput').blur();
      e.stopPropagation();
    } else if (e.key === 'Escape') { $('chatInput').blur(); }
  };

  // ------------------------------------------------------------ movement & combat
  const canvas = $('view');
  const ctx = canvas.getContext('2d');
  const CELL_W = 24, CELL_H = 16;
  function resize() { canvas.width = innerWidth; canvas.height = innerHeight; }
  addEventListener('resize', resize);

  const occupied = (x, y) => [...world.objects.values()].some(o => !o.dead && o.location.x === x && o.location.y === y);
  const walkable = (x, y) => world.grid && world.grid.at(x, y) === 0 && !occupied(x, y);

  function step(dir, run) {
    const m = world.me; if (!m || performance.now() < world.nextMove) return;
    const [dx, dy] = DIRS[dir];
    const one = { x: m.location.x + dx, y: m.location.y + dy };
    if (!walkable(one.x, one.y)) {
      if (m.dir !== dir) { conn.send('Turn', { dir }); m.dir = dir; world.nextMove = performance.now() + MOVE_MS; }
      return;
    }
    const two = { x: one.x + dx, y: one.y + dy };
    if (run && walkable(two.x, two.y)) { conn.send('Run', { dir }); m.location = two; }
    else { conn.send('Walk', { dir }); m.location = one; }
    m.dir = dir;
    world.nextMove = performance.now() + MOVE_MS;
  }

  function directionTo(from, to) {
    const dx = Math.sign(to.x - from.x), dy = Math.sign(to.y - from.y);
    return DIRS.findIndex(([x, y]) => x === dx && y === dy);
  }

  function attack(dir) {
    const m = world.me; if (!m || performance.now() < world.nextMove) return;
    conn.send('Attack', { dir }); m.dir = dir;
    world.nextMove = performance.now() + MOVE_MS;
  }

  const KEY_DIRS = { ArrowUp: 0, KeyW: 0, KeyE: 1, ArrowRight: 2, KeyD: 2, KeyC: 3, ArrowDown: 4, KeyS: 4, KeyZ: 5, ArrowLeft: 6, KeyA: 6, KeyQ: 7 };
  addEventListener('keydown', e => {
    if ($('scr-game').classList.contains('hidden')) return;
    if (document.activeElement === $('chatInput')) return;
    if (e.key === 'Enter') { $('chatInput').focus(); e.preventDefault(); return; }
    if (e.code === 'Space') { if (world.me) attack(world.me.dir); e.preventDefault(); return; }
    if (e.code === 'KeyG') { conn?.send('PickUp'); return; }
    if (e.code in KEY_DIRS || e.key.startsWith('Arrow')) { world.keys.add(e.code); world.target = null; e.preventDefault(); }
  });
  addEventListener('keyup', e => world.keys.delete(e.code));

  function keyDirection() {
    let dx = 0, dy = 0;
    for (const k of world.keys) { const d = KEY_DIRS[k]; if (d == null) continue; dx += DIRS[d][0]; dy += DIRS[d][1]; }
    if (!dx && !dy) return -1;
    return DIRS.findIndex(([x, y]) => x === Math.sign(dx) && y === Math.sign(dy));
  }

  canvas.addEventListener('mousedown', e => {
    const m = world.me; if (!m) return;
    const cell = screenToCell(e.clientX, e.clientY);
    const target = [...world.objects.values()].find(o => !o.dead && o.location.x === cell.x && o.location.y === cell.y);
    const near = Math.max(Math.abs(cell.x - m.location.x), Math.abs(cell.y - m.location.y)) === 1;
    if (target?.kind === 'monster' && near) { attack(directionTo(m.location, cell)); return; }
    world.target = cell;
  });

  function tick() {
    const m = world.me;
    if (m && conn) {
      const kd = keyDirection();
      if (kd >= 0) step(kd, world.keys.has('ShiftLeft') || world.keys.has('ShiftRight') || keysShift);
      else if (world.target) {
        if (world.target.x === m.location.x && world.target.y === m.location.y) world.target = null;
        else step(directionTo(m.location, world.target), Math.max(Math.abs(world.target.x - m.location.x), Math.abs(world.target.y - m.location.y)) > 2);
      }
    }
    draw();
    requestAnimationFrame(tick);
  }
  let keysShift = false;
  addEventListener('keydown', e => { if (e.key === 'Shift') keysShift = true; });
  addEventListener('keyup', e => { if (e.key === 'Shift') keysShift = false; });

  // ------------------------------------------------------------ rendering (placeholder graphics)
  function origin() {
    const m = world.me;
    return { ox: canvas.width / 2 - (m.location.x + 0.5) * CELL_W, oy: canvas.height / 2 - (m.location.y + 0.5) * CELL_H };
  }
  function screenToCell(sx, sy) { const { ox, oy } = origin(); return { x: Math.floor((sx - ox) / CELL_W), y: Math.floor((sy - oy) / CELL_H) }; }

  function draw() {
    if ($('scr-game').classList.contains('hidden')) return;
    ctx.fillStyle = '#08090b'; ctx.fillRect(0, 0, canvas.width, canvas.height);
    const m = world.me; if (!m) return;
    const { ox, oy } = origin();
    const x0 = Math.floor(-ox / CELL_W) - 1, y0 = Math.floor(-oy / CELL_H) - 1;
    const x1 = x0 + Math.ceil(canvas.width / CELL_W) + 2, y1 = y0 + Math.ceil(canvas.height / CELL_H) + 2;
    if (world.grid) {
      const colors = ['#3a3e46', '#141518', '#5c4630', '#141518'];
      for (let y = y0; y <= y1; y++)
        for (let x = x0; x <= x1; x++) {
          ctx.fillStyle = colors[world.grid.at(x, y)];
          ctx.fillRect(ox + x * CELL_W, oy + y * CELL_H, CELL_W - 1, CELL_H - 1);
        }
    }
    if (world.target) { ctx.strokeStyle = '#d4a24c'; ctx.strokeRect(ox + world.target.x * CELL_W, oy + world.target.y * CELL_H, CELL_W - 1, CELL_H - 1); }

    ctx.font = '12px system-ui, "Noto Sans CJK SC", sans-serif';
    ctx.textAlign = 'center';
    const drawUnit = (o, fill, isMe) => {
      const cx = ox + (o.location.x + 0.5) * CELL_W, cy = oy + (o.location.y + 0.5) * CELL_H;
      ctx.globalAlpha = o.dead ? 0.35 : 1;
      ctx.fillStyle = fill;
      ctx.beginPath(); ctx.ellipse(cx, cy, CELL_W * 0.38, CELL_H * 0.55, 0, 0, Math.PI * 2); ctx.fill();
      const [dx, dy] = DIRS[o.dir ?? 4];
      ctx.strokeStyle = '#fff'; ctx.lineWidth = 2; ctx.beginPath(); ctx.moveTo(cx, cy); ctx.lineTo(cx + dx * CELL_W * 0.45, cy + dy * CELL_H * 0.6); ctx.stroke();
      ctx.fillStyle = isMe ? '#fff' : (o.nameColour || '#fff');
      ctx.fillText(o.name, cx, cy - CELL_H * 0.9);
      if (o.hpPercent != null && !o.dead) {
        ctx.fillStyle = '#300'; ctx.fillRect(cx - 14, cy - CELL_H * 0.8, 28, 3);
        ctx.fillStyle = '#e33'; ctx.fillRect(cx - 14, cy - CELL_H * 0.8, 28 * o.hpPercent / 100, 3);
      }
      ctx.globalAlpha = 1;
    };
    for (const o of world.objects.values()) {
      if (o.location.x < x0 || o.location.x > x1 || o.location.y < y0 || o.location.y > y1) continue;
      drawUnit(o, o.kind === 'monster' ? '#c0504d' : o.kind === 'npc' ? '#9b7fd6' : '#4f8fd6');
    }
    drawUnit(m, '#d4a24c', true);
    ctx.textAlign = 'left';
    ctx.fillStyle = '#8d939c';
    ctx.fillText(`${world.map?.title ?? ''}  ${m.location.x}, ${m.location.y}`, canvas.width - 180, canvas.height - 12);
  }

  requestAnimationFrame(tick);
})();
