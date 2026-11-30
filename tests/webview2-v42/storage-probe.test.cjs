const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');

// These mocks test probe bookkeeping only. They do not model WebView2 storage.
const source = fs.readFileSync('scripts/webview2-v42/storage-probe.js', 'utf8');
function profile() { return { local: new Map(), cookies: new Map(), databases: new Map(), caches: new Map() }; }
function openPage(p, session = new Map()) {
  const store = m => ({ getItem: k => m.has(k) ? m.get(k) : null, setItem: (k,v) => m.set(k,v) });
  const document = {};
  Object.defineProperty(document, 'cookie', {
    get: () => [...p.cookies].map(([k,v]) => `${k}=${v}`).join('; '),
    set: v => { const [pair] = v.split(';'); const i = pair.indexOf('='); p.cookies.set(pair.slice(0,i), pair.slice(i+1)); }
  });
  const indexedDB = { open(name) {
    const r = {}; queueMicrotask(() => {
      const fresh = !p.databases.has(name); if (fresh) p.databases.set(name,new Map());
      const data = p.databases.get(name);
      r.result = { createObjectStore() {}, close() {}, transaction(_, mode) {
        const tx = {};
        tx.objectStore = () => ({
          put(v,k) { data.set(k,v); queueMicrotask(() => tx.oncomplete()); },
          get(k) { const req = {}; queueMicrotask(() => { req.result=data.get(k); req.onsuccess(); tx.oncomplete(); }); return req; }
        });
        return tx;
      }};
      if (fresh) r.onupgradeneeded(); r.onsuccess();
    }); return r;
  }};
  const caches = { async open(name) {
    if (!p.caches.has(name)) p.caches.set(name,new Map());
    const map = p.caches.get(name);
    return { async put(k,v) { map.set(k,await v.text()); }, async match(k) { return map.has(k) ? new Response(map.get(k)) : undefined; } };
  }};
  const context = { document, indexedDB, caches, Response, localStorage: store(p.local), sessionStorage: store(session) };
  vm.runInNewContext(source, context); return context.AegisStorageProbe;
}
(async () => {
  const a = profile(), b = profile();
  const a1 = openPage(a), b1 = openPage(b);
  const markerA='11111111-1111-1111-1111-111111111111', markerB='22222222-2222-2222-2222-222222222222';
  const positiveA=await a1.writeWithPositiveControls(markerA);
  assert.equal(Object.keys(positiveA).length,5);
  for (const x of Object.values(positiveA)) assert.equal(x.status,'POSITIVE_CONTROL_PASS');
  for (const x of Object.values(await b1.inspectForMarker(markerA))) assert.equal(x.matches,false);
  for (const x of Object.values(await b1.writeWithPositiveControls(markerB))) assert.equal(x.status,'POSITIVE_CONTROL_PASS');
  for (const x of Object.values(await a1.inspectForMarker(markerA))) assert.equal(x.matches,true);
  const freshTab=await openPage(a).inspectForMarker(markerA);
  assert.equal(freshTab.sessionStorage.matches,false);
  for (const mechanism of ['cookie','localStorage','indexedDB','cacheStorage']) assert.equal(freshTab[mechanism].matches,true);
  await assert.rejects(a1.writeWithPositiveControls('invalid'));
  console.log('PASS: storage probe mock bookkeeping; not browser storage evidence.');
})().catch(err => { console.error(err); process.exitCode=1; });
