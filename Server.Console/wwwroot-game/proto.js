// Crystal network protocol for the browser.
// Framing (Shared/Packet.cs): ushort total length (incl. 4-byte header), short packet id, payload.
// Payload uses .NET BinaryWriter encoding: little-endian numbers, strings as 7-bit length + UTF-8.
'use strict';

const enc = new TextEncoder();
const dec = new TextDecoder();

class Writer {
  constructor() { this.buf = new Uint8Array(256); this.len = 0; }
  ensure(n) {
    if (this.len + n <= this.buf.length) return;
    const b = new Uint8Array(Math.max(this.buf.length * 2, this.len + n));
    b.set(this.buf.subarray(0, this.len)); this.buf = b;
  }
  u8(v) { this.ensure(1); this.buf[this.len++] = v & 0xff; return this; }
  bool(v) { return this.u8(v ? 1 : 0); }
  i16(v) { this.ensure(2); new DataView(this.buf.buffer).setInt16(this.len, v, true); this.len += 2; return this; }
  i32(v) { this.ensure(4); new DataView(this.buf.buffer).setInt32(this.len, v, true); this.len += 4; return this; }
  i64(v) { this.ensure(8); new DataView(this.buf.buffer).setBigInt64(this.len, BigInt(v), true); this.len += 8; return this; }
  bytes(a) { this.ensure(a.length); this.buf.set(a, this.len); this.len += a.length; return this; }
  str(s) {
    const data = enc.encode(s ?? '');
    let n = data.length;
    do { let b = n & 0x7f; n >>>= 7; this.u8(n ? b | 0x80 : b); } while (n);
    return this.bytes(data);
  }
  done() { return this.buf.subarray(0, this.len); }
}

class Reader {
  constructor(bytes) { this.b = bytes; this.v = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength); this.p = 0; }
  u8() { return this.b[this.p++]; }
  bool() { return this.u8() !== 0; }
  i16() { const r = this.v.getInt16(this.p, true); this.p += 2; return r; }
  u16() { const r = this.v.getUint16(this.p, true); this.p += 2; return r; }
  i32() { const r = this.v.getInt32(this.p, true); this.p += 4; return r; }
  u32() { const r = this.v.getUint32(this.p, true); this.p += 4; return r; }
  i64() { const r = this.v.getBigInt64(this.p, true); this.p += 8; return r; }
  num64() { return Number(this.i64()); }
  str() {
    let n = 0, shift = 0, b;
    do { b = this.u8(); n |= (b & 0x7f) << shift; shift += 7; } while (b & 0x80);
    const s = dec.decode(this.b.subarray(this.p, this.p + n)); this.p += n; return s;
  }
  point() { return { x: this.i32(), y: this.i32() }; }
  /** .NET DateTime.ToBinary() -> JS Date (ticks since 0001-01-01, low 62 bits). */
  date() {
    const raw = this.i64() & 0x3FFFFFFFFFFFFFFFn;
    return new Date(Number(raw / 10000n) - 62135596800000);
  }
  color() { const argb = this.u32(); return `rgb(${(argb >> 16) & 255},${(argb >> 8) & 255},${argb & 255})`; }
}

/** Encoders for the client packets the web client sends. Keys are ClientPacketIds names. */
const ClientPackets = {
  ClientVersion: () => new Writer().i32(0),
  KeepAlive: () => new Writer().i64(Date.now()),
  NewAccount: p => new Writer().str(p.account).str(p.password).i64(0).str(p.userName || '').str(p.question || '').str(p.answer || '').str(p.email || ''),
  Login: p => new Writer().str(p.account).str(p.password),
  NewCharacter: p => new Writer().str(p.name).u8(p.gender).u8(p.cls),
  DeleteCharacter: p => new Writer().i32(p.index),
  StartGame: p => new Writer().i32(p.index),
  LogOut: () => new Writer(),
  Turn: p => new Writer().u8(p.dir),
  Walk: p => new Writer().u8(p.dir),
  Run: p => new Writer().u8(p.dir),
  Attack: p => new Writer().u8(p.dir).u8(0),
  PickUp: () => new Writer(),
  Chat: p => new Writer().str(p.message).i32(0),
};

const readSelectInfo = r => ({ index: r.i32(), name: r.str(), level: r.u16(), cls: r.u8(), gender: r.u8(), lastAccess: r.date() });

/** Decoders for the server packets the web client understands. Unknown packets are skipped by length. */
const ServerPackets = {
  Connected: () => ({}),
  ClientVersion: r => ({ result: r.u8() }),
  KeepAlive: r => ({ time: r.num64() }),
  Disconnect: r => ({ reason: r.u8() }),
  NewAccount: r => ({ result: r.u8() }),
  Login: r => ({ result: r.u8() }),
  LoginBanned: r => ({ reason: r.str(), expiry: r.date() }),
  LoginSuccess: r => { const n = r.i32(); const list = []; for (let i = 0; i < n; i++) list.push(readSelectInfo(r)); return { characters: list }; },
  NewCharacter: r => ({ result: r.u8() }),
  NewCharacterSuccess: r => ({ character: readSelectInfo(r) }),
  DeleteCharacter: r => ({ result: r.u8() }),
  DeleteCharacterSuccess: r => ({ index: r.i32() }),
  StartGame: r => ({ result: r.u8(), resolution: r.i32() }),
  StartGameBanned: r => ({ reason: r.str(), expiry: r.date() }),
  StartGameDelay: r => ({ ms: r.num64() }),
  MapInformation: r => ({ mapIndex: r.i32(), fileName: r.str(), title: r.str() }),
  MapChanged: r => { const o = { mapIndex: r.i32(), fileName: r.str(), title: r.str() }; r.u16(); r.u16(); r.u8(); o.location = r.point(); o.dir = r.u8(); return o; },
  UserInformation: r => {
    const o = { objectId: r.u32(), realId: r.u32(), name: r.str(), guildName: r.str(), guildRank: r.str(), nameColour: r.color(),
      cls: r.u8(), gender: r.u8(), level: r.u16(), location: r.point(), dir: r.u8(), hair: r.u8(), hp: r.i32(), mp: r.i32(),
      exp: r.num64(), maxExp: r.num64() };
    return o;
  },
  UserLocation: r => ({ location: r.point(), dir: r.u8() }),
  HealthChanged: r => ({ hp: r.i32(), mp: r.i32() }),
  LevelChanged: r => ({ level: r.u16(), exp: r.num64(), maxExp: r.num64() }),
  ObjectPlayer: r => ({ id: r.u32(), name: r.str(), guild: r.str(), rank: r.str(), nameColour: r.color(), cls: r.u8(), gender: r.u8(), level: r.u16(), location: r.point(), dir: r.u8(), kind: 'player' }),
  ObjectMonster: r => { const o = { id: r.u32(), name: r.str(), nameColour: r.color(), location: r.point(), image: r.u16(), dir: r.u8(), kind: 'monster' }; r.u8(); r.u8(); r.u8(); o.dead = r.bool(); return o; },
  ObjectNPC: r => { const o = { id: r.u32(), name: r.str(), nameColour: r.color(), image: r.u16() }; r.u32(); o.location = r.point(); o.dir = r.u8(); o.kind = 'npc'; return o; },
  ObjectRemove: r => ({ id: r.u32() }),
  ObjectWalk: r => ({ id: r.u32(), location: r.point(), dir: r.u8() }),
  ObjectRun: r => ({ id: r.u32(), location: r.point(), dir: r.u8() }),
  ObjectTurn: r => ({ id: r.u32(), location: r.point(), dir: r.u8() }),
  ObjectDied: r => ({ id: r.u32(), location: r.point(), dir: r.u8() }),
  ObjectRevived: r => ({ id: r.u32() }),
  ObjectHealth: r => ({ id: r.u32(), percent: r.u8() }),
  Chat: r => ({ message: r.str(), type: r.u8() }),
  ObjectChat: r => ({ id: r.u32(), text: r.str(), type: r.u8() }),
  Revived: () => ({}),
};

/** WebSocket connection that speaks the Crystal protocol. */
class Connection {
  constructor(ids, onPacket, onClose) {
    this.ids = ids; this.onPacket = onPacket; this.onClose = onClose;
    this.serverNames = Object.fromEntries(Object.entries(ids.server).map(([k, v]) => [v, k]));
    this.pending = new Uint8Array(0);
  }

  open() {
    const url = (location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws';
    return new Promise((resolve, reject) => {
      this.ws = new WebSocket(url);
      this.ws.binaryType = 'arraybuffer';
      this.ws.onopen = () => resolve();
      this.ws.onerror = () => reject(new Error('无法连接服务器'));
      this.ws.onclose = () => this.onClose?.();
      this.ws.onmessage = e => this.receive(new Uint8Array(e.data));
    });
  }

  send(name, args) {
    if (this.ws?.readyState !== WebSocket.OPEN) return;
    const payload = ClientPackets[name](args || {}).done();
    const frame = new Uint8Array(4 + payload.length);
    const v = new DataView(frame.buffer);
    v.setUint16(0, frame.length, true);
    v.setInt16(2, this.ids.client[name], true);
    frame.set(payload, 4);
    this.ws.send(frame);
  }

  receive(chunk) {
    // TCP stream semantics: frames may be split across or combined within WebSocket messages.
    const data = new Uint8Array(this.pending.length + chunk.length);
    data.set(this.pending); data.set(chunk, this.pending.length);
    let p = 0;
    while (data.length - p >= 4) {
      const v = new DataView(data.buffer, p);
      const len = v.getUint16(0, true), id = v.getInt16(2, true);
      if (len < 4) { p = data.length; break; }
      if (data.length - p < len) break;
      const name = this.serverNames[id];
      const decoder = ServerPackets[name];
      if (decoder) {
        try { this.onPacket(name, decoder(new Reader(data.subarray(p + 4, p + len)))); }
        catch (e) { console.warn('解析失败', name, e); }
      }
      p += len;
    }
    this.pending = data.slice(p);
  }

  close() { this.ws?.close(); }
}

window.Proto = { Connection };
