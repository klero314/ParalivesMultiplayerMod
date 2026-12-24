// A third player without a third copy of the game: speaks the protocol, takes a household, spends money, tries to cheat,
// drops the connection and comes back.   node tools/player3.mjs [host]
import net from 'node:net';
import fs from 'node:fs';
import zlib from 'node:zlib';
const src = fs.readFileSync(new URL('../src/Net.cs', import.meta.url), 'utf8');
const M = Object.fromEntries(src.match(/enum Msg[^{]*\{([^}]*)\}/)[1].split(',').map((n, i) => [n.trim(), i]));
const protocol = +fs.readFileSync(new URL('../src/Session.cs', import.meta.url), 'utf8').match(/Protocol = (\d+)/)[1];
const kinds = ['Character', 'Visual', 'Household', 'World', 'Lot'];
const report = (name, ok, detail = '') => console.log(`TEST ${name} ${ok ? 'PASS' : 'FAIL'} ${detail}`);
const wait = ms => new Promise(r => setTimeout(r, ms));
const i32 = v => { const b = Buffer.alloc(4); b.writeInt32LE(v); return b; };
const u64 = v => { const b = Buffer.alloc(8); b.writeBigUInt64LE(BigInt(v)); return b; };
const str = s => { const b = Buffer.from(s), n = []; let l = b.length; while (l >= 128) { n.push(l & 127 | 128); l >>= 7; } n.push(l); return Buffer.concat([Buffer.from(n), b]); };
const text = s => { const b = zlib.deflateRawSync(Buffer.from(s)); return Buffer.concat([i32(b.length), b]); };

async function connect(build) {
  const p = { counts: {}, data: {}, closed: false, world: null, bytes: 0, size: {}, seen: {} };
  let buf = [], size = 0;
  p.socket = net.connect(7890, process.argv[2] ?? '127.0.0.1');
  p.send = (type, ...parts) => { const b = Buffer.concat(parts); p.socket.write(Buffer.concat([i32(b.length), Buffer.from([M[type]]), b])); };
  p.socket.on('error', () => {}).on('close', () => p.closed = true).on('data', d => {
    buf.push(d); size += d.length; p.bytes += d.length;
    while (size >= 5) {
      if (buf[0].length < 5) buf = [Buffer.concat(buf)];
      const len = buf[0].readInt32LE(0);
      if (size < len + 5) return;
      const all = Buffer.concat(buf), type = all[4], body = all.subarray(5, 5 + len);
      buf = [all.subarray(5 + len)]; size = buf[0].length;
      const name = Object.keys(M)[type];
      p.counts[name] = (p.counts[name] ?? 0) + 1;
      const k = type === M.Data ? 'Data.' + kinds[body[0]] : name;
      p.size[k] = (p.size[k] ?? 0) + len;
      const what = type === M.Item ? (j => 'Item ' + j.InstanceID)(JSON.parse(zlib.inflateRawSync(body.subarray(21)))) : type === M.Data ? k + body.readBigUInt64LE(1) : null;
      if (what) (p.seen[what] ??= []).push(type === M.Item ? zlib.inflateRawSync(body.subarray(21)).toString() : Object.keys(JSON.parse(zlib.inflateRawSync(body.subarray(13)).toString().replace(/:(-?\d{16,})/g, ':"$1"').replace(/:-?Infinity/g, ':0'))).join());
      if (type === M.World) p.world = body;
      if (type === M.Data) {
        const key = kinds[body[0]] + body.readBigUInt64LE(1);
        const json = zlib.inflateRawSync(body.subarray(13, 13 + body.readInt32LE(9))).toString();
        const money = json.match(/"Money":(-?\d+)/);
        if (money) p.data[key] = +money[1];
      }
    }
  });
  p.send('Hello', i32(protocol), str(build));
  for (let i = 0; i < 400 && !p.world && !p.closed; i++) await wait(100);
  return p;
}
// what differs between two consecutive versions of the same thing
const changes = v => {
  if (v.length < 2 || v[0][0] !== '{') return v.slice(0, 2).join(' || ').slice(0, 200);
  const [a, b] = v.slice(-2).map(s => JSON.parse(s.replace(/:(-?\d{16,})/g, ':"$1"').replace(/:-?Infinity/g, ':0')));
  return Object.keys(b).filter(k => JSON.stringify(a[k]) !== JSON.stringify(b[k])).map(k => `${k}: ${JSON.stringify(a[k])} -> ${JSON.stringify(b[k])}`.slice(0, 250)).join('; ') || 'nothing';
};
const edit = (household, money, fields) => [Buffer.from([2]), u64(household), i32(money), text(fields)];

const bad = await connect('another game version');
report('p3-wrong-version-rejected', bad.closed && !bad.world);

const log = fs.readFileSync(new URL('../testenv/host/BepInEx/LogOutput.log', import.meta.url), 'utf8');
const build = process.env.GAME_BUILD ?? log.match(/game build ([0-9a-f-]+)/)[1];
const p = await connect(build);
report('p3-world', !!p.world, `${((p.world?.length ?? 0) / 1048576).toFixed(1)} MB`);
const homes = [...new Set([...p.world.toString('latin1').matchAll(/(\d{10,20})\.household/g)].map(m => m[1]))];
const taken = [...log.matchAll(/playing household (\d+)/g)].map(m => m[1]);
const mine = homes.find(h => !taken.includes(h)), other = homes.find(h => h !== mine);
p.send('Ready', u64(mine));
await wait(4000);
report('p3-playing', p.counts.Welcome === 1 && p.counts.Snapshot > 20, JSON.stringify(p.counts));
const before = p.data['Household' + mine];
p.send('Edit', ...edit(mine, -7, '{"Money":0}'));
p.send('Edit', ...edit(other, 5000, '{"Money":0}'));          // somebody else's money
p.send('Edit', ...edit(mine, 0, '{"OwnedLots":[1,2,3]}'));     // a field no player may write
await wait(3000);
report('p3-money', p.data['Household' + mine] === before - 7, `${before} -> ${p.data['Household' + mine]}`);
const after = fs.readFileSync(new URL('../testenv/host/BepInEx/LogOutput.log', import.meta.url), 'utf8');
report('p3-cannot-edit-others', after.includes(`edit rejected: Household ${other} Money`) && after.includes(`edit rejected: Household ${mine} OwnedLots`));
await wait(10000);   // the first round describes every character once
const b0 = p.bytes; p.size = {}; p.seen = {}; await wait(10000);
report('p3-bandwidth', (p.bytes - b0) / 10240 < 150, `${((p.bytes - b0) / 10240).toFixed(0)} KB/s: ` + Object.entries(p.size).map(([k, v]) => `${k} ${(v / 10240).toFixed(1)}`).join(', '));
const often = Object.entries(p.seen).sort((a, b) => b[1].length - a[1].length);
console.log('distinct things sent in 10 s:', often.length, ' most repeated:', often.slice(0, 6).map(([k, v]) => `${k} x${v.length} ${changes(v)}`).join('\n'));
p.send('Package', Buffer.from('not a zip'));
await wait(1500);
report('p3-garbage-disconnects', p.closed);
const again = await connect(build);
again.send('Ready', u64(mine));
await wait(3000);
report('p3-reconnect', again.counts.Welcome === 1 && again.data['Household' + mine] === before - 7, `money ${again.data['Household' + mine]}`);
again.socket.destroy();
