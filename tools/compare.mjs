// Compares what host and client recorded: node tools/compare.mjs
import fs from 'fs';
const load = r => {
  const by = new Map();
  for (const l of fs.readFileSync(new URL(`../testenv/${r}/data/state.csv`, import.meta.url), 'utf8').trim().split('\n').slice(1)) {
    const f = l.trim().split(',');
    if (f.length < 9) continue;
    if (!by.has(f[1])) by.set(f[1], []);
    by.get(f[1]).push({ ms: +f[0], vis: f[2] === '1', p: [+f[3], +f[4], +f[5]], act: f[6], leaf: f[7], min: +f[8] });
  }
  return by;
};
const host = load('host'), client = load('client');
const q = (a, p) => a.length ? a.sort((x, y) => x - y)[Math.min(a.length - 1, Math.floor(a.length * p))].toFixed(2) : '-';
const at = (rows, ms) => rows.reduce((b, r) => Math.abs(r.ms - ms) < Math.abs(b.ms - ms) ? r : b);
const err = [], rows = [];
let n = 0, act = 0, animN = 0, anim = 0; const clock = [];
for (const [guid, cr] of client) {
  const hr = host.get(guid);
  if (!hr) { console.log('only on client:', guid); continue; }
  const e = []; let moved = 0, a = 0, m = 0, ln = 0, lm = 0;
  for (const c of cr.slice(8)) {          // the first two seconds are the initial placement
    if (!c.vis) continue;
    const near = hr.filter(h => Math.abs(h.ms - c.ms) < 700);
    if (!near.length) continue;
    const h = at(near, c.ms - 200);
    e.push(Math.hypot(...c.p.map((v, i) => v - h.p[i])));
    clock.push(Math.abs(c.min - at(near, c.ms).min));
    m++; if (near.some(x => x.act === c.act)) a++;
    if (c.act !== '0') { ln++; if (near.some(x => x.leaf === c.leaf)) lm++; }
  }
  for (let i = 1; i < cr.length; i++) moved += Math.hypot(...cr[i].p.map((v, k) => v - cr[i - 1].p[k]));
  if (!m) continue;
  err.push(...e); n += m; act += a; animN += ln; anim += lm;
  rows.push({ guid, samples: m, movedM: +moved.toFixed(1), p50: q(e, .5), p95: q(e, .95), sameAction: (100 * a / m).toFixed(0) + '%', sameClip: ln ? (100 * lm / ln).toFixed(0) + '%' : '-' });
}
console.table(rows.sort((a, b) => b.movedM - a.movedM).slice(0, 12));
console.log(`visible characters ${rows.length}, samples ${n}`);
console.log(`position error m: p50 ${q(err, .5)}  p95 ${q(err, .95)}  max ${q(err, 1)}`);
console.log(`same action ${(100 * act / n).toFixed(1)}%   same animation clip ${(100 * anim / animN).toFixed(1)}%   clock error min p95 ${q(clock, .95)}`);

// Household data, items and walls: every value the client had must have been the host's within 6 s.
const dump = r => fs.readFileSync(new URL(`../testenv/${r}/data/dump.csv`, import.meta.url), 'utf8').trim().split('\n').map(l => l.trim().split(','));
const nums = /-?\d+\.\d+(?:E-?\d+)?/gi;
const same = (a, b) => {
  if (a === b) return true;
  if (a.includes('/on (') && b.includes('/on (')) {   // item: a shift under 5 cm is fine, any other difference is not
    const [p, q] = [a, b].map(v => v.match(/-?\d+\.\d+/g).map(Number));
    return a.slice(a.indexOf('/')) !== b.slice(b.indexOf('/')) && p.every((v, i) => Math.abs(v - q[i]) < 0.05);
  }
  if (a.replace(nums, '~') !== b.replace(nums, '~')) return false;
  const x = a.match(nums) ?? [], y = b.match(nums) ?? [];
  return x.every((v, i) => Math.abs(v - y[i]) <= Math.max(1, Math.abs(v) * 0.05));
};
const byKey = new Map();
for (const [ms, kind, id, field, value] of dump('host')) { const k = kind + id + (kind === 'Item' ? '' : field); if (!byKey.has(k)) byKey.set(k, []); byKey.get(k).push([+ms, value]); }
const c = dump('client'), ends = c.filter(l => l[1] === 'End').map(l => +l[0]);
const last = ends.at(-1), bad = {}, seen = {};
for (const [ms, kind, id, field, value] of c) {
  if (+ms <= ends[1] || kind === 'End') continue;    // first two dumps: still catching up
  const h = byKey.get(kind + id + (kind === 'Item' ? '' : field));
  const near = h?.filter(x => Math.abs(x[0] - ms) < 6000) ?? [];
  seen[kind] = (seen[kind] ?? 0) + 1;
  if (!near.some(x => same(x[1], value))) { const k = kind === 'Item' ? 'Item ' + (h ? field : 'only on client') : kind + '.' + field; (bad[k] ??= { count: 0 }).count++; bad[k].example = `${id} client=${value.slice(0, 160)} host=${near.at(-1)?.[1].slice(0, 160)}`; if (+ms === last) bad[k].stillAtEnd = (bad[k].stillAtEnd ?? 0) + 1; }
}
const cIds = new Set(c.filter(l => l[1] === 'Item' && +l[0] === last).map(l => l[2])), hEnd = dump('host').filter(l => l[1] === 'Item' && Math.abs(+l[0] - last) < 2600);
const missing = new Set(hEnd.filter(l => !cIds.has(l[2])).map(l => l[3] + ' ' + l[2]));
console.log('compared', seen, 'items only on host at the end:', missing.size, [...missing].slice(0, 5));
console.table(bad);
