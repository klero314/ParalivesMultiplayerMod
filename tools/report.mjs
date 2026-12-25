// Summary of a beta session, worst first: node tools/report.mjs [folder]   (default: the latest one on this PC)
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
const base = path.join(os.homedir(), 'AppData/LocalLow/Paralives/Paralives/ParalivesOnline reports');
const dir = process.argv[2] ?? path.join(base, fs.readdirSync(base).sort().at(-1));
const files = fs.readdirSync(dir), logs = files.filter(f => f.endsWith('.log')).sort();
const all = {};
for (const f of logs) {
  let offset = 0, broken = 0;
  all[f] = fs.readFileSync(path.join(dir, f), 'utf8').split('\n').filter(l => l.trim()).flatMap(l => {
    let e; try { e = JSON.parse(l); } catch { broken++; return []; }      // a crash can cut the last line
    if (e.k === 'clock') { offset = e.d; return []; }
    return [{ ...e, t: e.t + offset }];
  });
  if (broken) console.log(`${f}: ${broken} unreadable lines`);
}
const events = Object.entries(all).flatMap(([f, l]) => l.map(e => ({ ...e, f: f.replace('.log', '') }))).sort((a, b) => a.t - b.t);
if (!events.length) { console.log('empty report', dir); process.exit(1); }
const start = events[0].t, at = t => { const s = Math.round((t - start) / 1000); return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`; };
const of = k => events.filter(e => e.k === k), title = s => console.log(`\n== ${s}`);
const q = (a, p) => a.length ? [...a].sort((x, y) => x - y)[Math.min(a.length - 1, Math.floor(a.length * p))] : '-';

console.log(`${dir}\nduration ${at(events.at(-1).t)}, pictures: ${files.filter(f => f.endsWith('.jpg')).join(', ') || 'none'}`);
for (const e of of('begin')) console.log(`${e.f}: mod ${e.d.mod}, ${e.d.cpu}, ${e.d.gpu}, ${e.d.ramMb} MB, ${e.d.screen}, ${e.d.language}`);
for (const [f, l] of Object.entries(all)) if (!l.some(e => e.k === 'end')) console.log(`${f}: no closing line (guests: normal, their last 3 s are not sent; host: still open, or the game died)`);
if (new Set(of('begin').map(e => e.d.build)).size > 1) console.log('!! different game versions');

title(`Crashes of an earlier session: ${of('crash').length}`);
for (const e of of('crash')) console.log(`[${e.f}] ${e.d}`);

title(`What players reported: ${of('note').length}`);
for (const e of of('note')) console.log(`${at(e.t)} [${e.f} note ${e.d.n}] "${e.d.text}"  character ${e.d.character}, doing: ${(e.d.doing ?? []).join(', ') || 'nothing'}`);

for (const kind of ['error', 'warning']) {
  const count = e => Math.max(1, ...events.filter(r => r.k === 'repeat' && r.f === e.f && r.d.id === e.d.id).map(r => r.d.count));
  const list = of(kind).map(e => ({ ...e, n: count(e) })).sort((a, b) => b.n - a.n);
  title(`${kind}s: ${list.length} different`);
  for (const e of list.slice(0, kind === 'error' ? 40 : 15)) console.log(`${e.n}x from ${at(e.t)} [${e.f}]${e.d.text.includes('ParalivesOnline') ? ' (mod in the stack)' : ''} ${kind === 'error' ? e.d.text.split('\n').slice(0, 14).join('\n    ') : e.d.text.slice(0, 200)}`);
}

const back = new Set(of('resync').map(e => e.f + e.d.key)), groups = {};
for (const e of of('desync')) (groups[`${e.d.kind} ${e.d.field}`] ??= []).push(e);
title(`Guest saw other data than the host: ${of('desync').length} (${of('desync').filter(e => !back.has(e.f + e.d.key)).length} never corrected)`);
for (const [k, l] of Object.entries(groups).sort((a, b) => b[1].length - a[1].length).slice(0, 40)) {
  const e = l[0];
  console.log(`${l.length}x ${k}  from ${at(e.t)} [${e.f}] ${e.d.key}\n    host : ${e.d.host}\n    guest: ${e.d.guest}`);
}

title(`Times the picture stopped for over 0.1 s: ${of('hitch').length}`);
const causes = {};
for (const e of of('hitch')) for (const c of new Set(e.d.after ? e.d.after.split(', ').map(x => x.replace(/\d+ ms$/, '').replace(/\d{6,}/g, '').trim()) : ['nothing from the mod'])) { const s = causes[`${e.f}: ${c}`] ??= { times: 0, worstMs: 0 }; s.times++; s.worstMs = Math.max(s.worstMs, e.d.ms); }
console.table(Object.fromEntries(Object.entries(causes).sort((a, b) => b[1].times - a[1].times).slice(0, 15)));

title(`Characters drawn wrong for over 4 s: ${of('look').length}`);
for (const e of of('look').slice(0, 30)) {
  const end = events.find(x => x.k === 'looked' && x.f === e.f && x.d.character === e.d.character && x.t >= e.t);
  console.log(`${at(e.t)} [${e.f}] ${e.d.character} ${e.d.wrong}, ${end ? `for ${end.d.seconds} s` : 'until the end'}`);
}

title('Orders');
const orders = {};
for (const { t, d } of of('order')) (orders[`${d.who} ${d.name}`] ??= []).push({ t, ...d });
console.table(Object.entries(orders).map(([name, l]) => ({ name, times: l.length, neverStarted: l.filter(o => !o.started && !o.cancelled && !name.includes('(instant)') && !/^(session ended|guest left)$/.test(o.last)).length,
  under2s: l.filter(o => o.started && o.ran < 2 && !o.cancelled).length, medianRunS: q(l.filter(o => o.started).map(o => o.ran), .5), maxWaitS: Math.max(...l.map(o => o.waited)), last: [...new Set(l.map(o => o.last))].join(' '), why: l.find(o => !o.started && o.why)?.why.slice(0, 90) ?? '',
  first: at(l[0].t) })).sort((a, b) => b.neverStarted - a.neverStarted || b.under2s - a.under2s));

title('Performance (10 s samples)');
const perf = {};
for (const e of of('perf')) (perf[e.f] ??= []).push(e);
console.table(Object.entries(perf).map(([f, l]) => { const v = k => l.map(e => e.d[k]); const s = (l.at(-1).t - l[0].t) / 1000 || 1;
  return { who: f, samples: l.length, fpsMedian: q(v('fps'), .5), fpsWorst10: q(v('fps'), .1), worstFrameMs: Math.max(...v('worstMs')), hitches: v('hitches').reduce((a, b) => a + b, 0), heapMb: `${l[0].d.heapMb} -> ${l.at(-1).d.heapMb}`,
    items: `${l[0].d.items} -> ${l.at(-1).d.items}`, longestGapMs: Math.max(...v('gapMs')), maxBacklog: Math.max(...v('backlog')), sentKBs: Math.round((l.at(-1).d.sentKb - l[0].d.sentKb) / s) }; }));

title('Comings and goings');
for (const e of of('log').filter(e => /playing|left|joined|hosting|world (sent|received)|closed|lost|rejected/i.test(e.d) && !/^(edit|TEST)/.test(e.d))) console.log(`${at(e.t)} [${e.f}] ${e.d.slice(0, 200)}`);
