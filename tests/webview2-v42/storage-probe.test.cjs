const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { MessageChannel } = require('node:worker_threads');

// These mocks test probe bookkeeping only. They do not model WebView2 storage.
const source = fs.readFileSync(path.join(__dirname, '../../scripts/webview2-v42/storage-probe.js'), 'utf8');
function profile() { return { local: new Map(), cookies: new Map(), databases: new Map(), caches: new Map(), httpOnly: null, workerValue: null, workerRegistered: false }; }
function openPage(p, session = new Map(), workerSupported = true, workerFailure = null) {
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
  const fetch = async url => {
    if (url === '/__aegis-v42/httponly/write') { p.httpOnly = p.activeMarker; return {ok:true}; }
    if (url === '/__aegis-v42/httponly/read' && p.cookies.get('aegis-v42-http-sentinel') === '1')
      return {ok:true, async json() { return {exists:p.httpOnly !== null,matches:p.httpOnly === p.activeMarker}; }};
    throw new Error('Unexpected synthetic request');
  };
  const worker = { postMessage(message, ports) {
    if (workerFailure === 'messaging') throw new Error('sensitive exception text must not escape');
    if (workerFailure === 'messaging_stall') return;
    if (workerFailure === 'worker_execution') { ports[0].postMessage({error:true}); return; }
    if (message.action === 'write') p.workerValue = message.marker;
    ports[0].postMessage({exists:p.workerValue !== null,matches:p.workerValue === message.marker});
  }};
  const navigator = workerSupported ? {serviceWorker: {
    async register() {
      if (workerFailure === 'registration') throw new Error('sensitive registration detail');
      if (workerFailure === 'inprivate_security_error') { const err = new Error('disabled in InPrivate'); err.name = 'SecurityError'; throw err; }
      p.workerRegistered=true;
      if (workerFailure === 'activation') return {};
      if (workerFailure === 'activating_transition') {
        const listeners = new Set();
        const transitioning = {
          state: 'activating',
          addEventListener(type, fn) { if (type === 'statechange') listeners.add(fn); },
          removeEventListener(type, fn) { if (type === 'statechange') listeners.delete(fn); },
          postMessage(message, ports) {
            assert.equal(transitioning.state, 'activated', 'must wait for activated before posting message');
            worker.postMessage(message, ports);
          }
        };
        queueMicrotask(() => { transitioning.state = 'activated'; for (const fn of [...listeners]) fn(); });
        return { active: transitioning };
      }
      if (workerFailure === 'activation_stall') {
        return { installing: { state: 'installing', addEventListener() {}, removeEventListener() {} } };
      }
      return {active:worker};
    },
    async getRegistration() {
      if (workerFailure === 'lookup') throw new Error('sensitive lookup detail');
      if (workerFailure === 'inprivate_security_error') { const err = new Error('disabled in InPrivate'); err.name = 'SecurityError'; throw err; }
      return p.workerRegistered ? {active:worker} : undefined;
    }
  }} : {};
  const context = { document, indexedDB, caches, Response, fetch, navigator, MessageChannel, setTimeout, clearTimeout, __aegisWorkerStageTimeoutMs: 25, localStorage: store(p.local), sessionStorage: store(session) };
  vm.runInNewContext(source, context);
  return {
    async writeWithPositiveControls(marker) { p.activeMarker=marker; return await context.AegisStorageProbe.writeWithPositiveControls(marker); },
    async inspectForMarker(marker) { p.activeMarker=marker; return await context.AegisStorageProbe.inspectForMarker(marker); }
  };
}
(async () => {
  const a = profile(), b = profile();
  const a1 = openPage(a), b1 = openPage(b);
  const markerA='11111111-1111-1111-1111-111111111111', markerB='22222222-2222-2222-2222-222222222222';
  const positiveA=await a1.writeWithPositiveControls(markerA);
  assert.equal(Object.keys(positiveA).length,7);
  for (const x of Object.values(positiveA)) assert.equal(x.status,'POSITIVE_CONTROL_PASS');
  for (const x of Object.values(await b1.inspectForMarker(markerA))) assert.equal(x.matches,false);
  for (const x of Object.values(await b1.writeWithPositiveControls(markerB))) assert.equal(x.status,'POSITIVE_CONTROL_PASS');
  for (const x of Object.values(await a1.inspectForMarker(markerA))) assert.equal(x.matches,true);
  const freshTab=await openPage(a).inspectForMarker(markerA);
  assert.equal(freshTab.sessionStorage.matches,false);
  for (const mechanism of ['cookie','httpOnlyCookie','localStorage','indexedDB','cacheStorage','serviceWorker']) assert.equal(freshTab[mechanism].matches,true);
  const unsupported = await openPage(profile(),new Map(),false).writeWithPositiveControls(markerA);
  assert.equal(unsupported.serviceWorker.status,'UNSUPPORTED');
  for (const stage of ['registration','activation','messaging','worker_execution']) {
    const failed = (await openPage(profile(),new Map(),true,stage).writeWithPositiveControls(markerA)).serviceWorker;
    assert.equal(failed.status,'ERROR');
    assert.equal(failed.failureStage,stage);
    assert.equal(Object.keys(failed).length,2);
    assert.equal(JSON.stringify(failed).includes('sensitive'),false);
  }
  const lookup = (await openPage(profile(),new Map(),true,'lookup').inspectForMarker(markerA)).serviceWorker;
  assert.equal(lookup.status,'ERROR');
  assert.equal(lookup.failureStage,'lookup');
  const activatingTransition = (await openPage(profile(),new Map(),true,'activating_transition').writeWithPositiveControls(markerA)).serviceWorker;
  assert.equal(activatingTransition.status,'POSITIVE_CONTROL_PASS');
  const activationStall = (await openPage(profile(),new Map(),true,'activation_stall').writeWithPositiveControls(markerA)).serviceWorker;
  assert.equal(activationStall.status,'ERROR');
  assert.equal(activationStall.failureStage,'activation');
  const messagingStall = (await openPage(profile(),new Map(),true,'messaging_stall').writeWithPositiveControls(markerA)).serviceWorker;
  assert.equal(messagingStall.status,'ERROR');
  assert.equal(messagingStall.failureStage,'messaging');
  const inPrivateWrite = (await openPage(profile(),new Map(),true,'inprivate_security_error').writeWithPositiveControls(markerA)).serviceWorker;
  assert.equal(inPrivateWrite.status,'UNSUPPORTED');
  const inPrivateInspect = (await openPage(profile(),new Map(),true,'inprivate_security_error').inspectForMarker(markerA)).serviceWorker;
  assert.equal(inPrivateInspect.status,'UNSUPPORTED');
  await assert.rejects(a1.writeWithPositiveControls('invalid'));
  console.log('PASS: storage probe mock bookkeeping; not browser storage evidence.');
})().catch(err => { console.error(err); process.exitCode=1; });
