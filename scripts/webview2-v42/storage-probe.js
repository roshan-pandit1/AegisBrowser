/*
 * Packaged for the explicitly selected synthetic qualification host. The
 * V4.1 candidate does not enable its controlled resources. Never paste this
 * into a personal profile. Runtime behavior remains subject to qualification.
 * The caller supplies a fresh synthetic GUID and runs write/read separately in
 * controlled profiles and sessions. HttpOnly is observed through synthetic
 * requests, never read directly from JavaScript.
 */
(() => {
  "use strict";
  const key = "aegis-v42-synthetic-marker";
  const database = "aegis-v42-qualification";
  const cacheName = "aegis-v42-qualification";
  const cacheUrl = "/__aegis-v42-synthetic-marker__";
  const httpOnlyCookie = "aegis-v42-http-only";
  const workerScript = "/__aegis-v42/sw.js";
  const workerScope = "/__aegis-v42/";
  function validate(marker) {
    if (typeof marker !== "string" || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(marker) || marker === "00000000-0000-0000-0000-000000000000")
      throw new TypeError("A nonempty synthetic GUID marker is required");
  }
  async function db() {
    return await new Promise((resolve, reject) => {
      const request = indexedDB.open(database, 1);
      request.onupgradeneeded = () => request.result.createObjectStore("markers");
      request.onerror = () => reject(request.error);
      request.onsuccess = () => resolve(request.result);
      request.onblocked = () => reject(new Error("IndexedDB upgrade blocked"));
    });
  }
  async function idbWrite(marker) {
    const connection = await db();
    try {
      await new Promise((resolve, reject) => {
        const tx = connection.transaction("markers", "readwrite");
        tx.objectStore("markers").put(marker, key);
        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error);
        tx.onabort = () => reject(tx.error || new Error("IndexedDB aborted"));
      });
    } finally { connection.close(); }
  }
  async function idbRead() {
    const connection = await db();
    try {
      return await new Promise((resolve, reject) => {
        const tx = connection.transaction("markers", "readonly");
        const request = tx.objectStore("markers").get(key);
        let value;
        request.onsuccess = () => { value = request.result; };
        tx.oncomplete = () => resolve(value);
        tx.onerror = () => reject(tx.error);
        tx.onabort = () => reject(tx.error || new Error("IndexedDB aborted"));
      });
    } finally { connection.close(); }
  }
  function cookieValue() {
    const prefix = key + "=";
    const item = document.cookie.split(";").map(x => x.trim()).find(x => x.startsWith(prefix));
    return item ? item.slice(prefix.length) : undefined;
  }
  // Fixed stage labels only: exception text and browser-provided data are
  // deliberately discarded. These observations do not diagnose past runs.
  class WorkerStageError extends Error {
    constructor(stage) { super('Synthetic worker operation failed'); this.stage = stage; }
  }
  async function runEach(callback) {
    const output = {};
    for (const mechanism of ["cookie", "httpOnlyCookie", "localStorage", "sessionStorage", "indexedDB", "cacheStorage", "serviceWorker"]) {
      try { output[mechanism] = await callback(mechanism); }
      catch (error) {
        output[mechanism] = mechanism === 'serviceWorker' && error instanceof WorkerStageError
          ? { status: 'ERROR', failureStage: error.stage } : { status: 'ERROR' };
      }
    }
    return output;
  }
  async function httpOnlyRead() {
    // Prove the host sees a Cookie header before interpreting absence of the
    // HttpOnly cookie. Some runtimes may not expose that header to the app.
    document.cookie = 'aegis-v42-http-sentinel=1; Path=/; Max-Age=86400; SameSite=Strict; Secure';
    const response = await fetch('/__aegis-v42/httponly/read', { credentials: 'same-origin', cache: 'no-store' });
    if (!response.ok) throw new Error('HttpOnly observation failed');
    const result = await response.json();
    if (typeof result.exists !== 'boolean' || typeof result.matches !== 'boolean' || (result.matches && !result.exists)) throw new Error('Invalid observation');
    const visible = document.cookie.split(';').some(x => x.trim().startsWith(httpOnlyCookie + '='));
    if (visible) throw new Error('HttpOnly cookie was script-visible');
    return result;
  }
  function withStageTimeout(promise, stage) {
    const ms = typeof globalThis.__aegisWorkerStageTimeoutMs === 'number' && globalThis.__aegisWorkerStageTimeoutMs > 0
      ? globalThis.__aegisWorkerStageTimeoutMs : 8000;
    if (typeof setTimeout !== 'function' || typeof clearTimeout !== 'function') return promise;
    let timer;
    const deadline = new Promise((_, reject) => {
      timer = setTimeout(() => reject(new WorkerStageError(stage)), ms);
    });
    return Promise.race([promise, deadline]).finally(() => clearTimeout(timer));
  }
  async function activeWorker(registration) {
    if (registration.active && (!registration.active.state || registration.active.state === 'activated'))
      return registration.active;
    const worker = registration.active || registration.waiting || registration.installing;
    if (!worker) throw new Error('Worker not available');
    if (worker.state === 'activated') return worker;
    await withStageTimeout(new Promise((resolve, reject) => {
      function changed() {
        if (worker.state === 'activated') { worker.removeEventListener('statechange', changed); resolve(); }
        else if (worker.state === 'redundant') { worker.removeEventListener('statechange', changed); reject(new Error('Worker redundant')); }
      }
      worker.addEventListener('statechange', changed); changed();
    }), 'activation');
    return registration.active || worker;
  }
  async function workerOperation(action, marker) {
    if (!('serviceWorker' in navigator) || typeof MessageChannel === 'undefined') return { unsupported: true };
    let registration;
    try {
      registration = action === 'write'
        ? await navigator.serviceWorker.register(workerScript, { scope: workerScope })
        : await navigator.serviceWorker.getRegistration(workerScope);
    } catch (err) {
      if (err && typeof err === 'object' && err.name === 'SecurityError') return { unsupported: true };
      throw new WorkerStageError(action === 'write' ? 'registration' : 'lookup');
    }
    if (!registration) return { exists: false, matches: false };
    let worker;
    try { worker = await activeWorker(registration); }
    catch (_) { throw new WorkerStageError('activation'); }
    const channel = new MessageChannel();
    try {
      return await withStageTimeout(new Promise((resolve, reject) => {
        channel.port1.onmessage = event => {
          const result = event.data;
          if (result && result.error) reject(new WorkerStageError('worker_execution'));
          else if (!result || typeof result.exists !== 'boolean' || typeof result.matches !== 'boolean' || (result.matches && !result.exists)) reject(new WorkerStageError('messaging'));
          else resolve(result);
        };
        channel.port1.onmessageerror = () => reject(new WorkerStageError('messaging'));
        try { worker.postMessage({ action, marker }, [channel.port2]); }
        catch (_) { reject(new WorkerStageError('messaging')); }
      }), 'messaging');
    } finally { channel.port1.close(); channel.port2.close(); }
  }
  async function read(mechanism) {
    switch (mechanism) {
      case "cookie": return cookieValue();
      case "localStorage": return localStorage.getItem(key);
      case "sessionStorage": return sessionStorage.getItem(key);
      case "indexedDB": return await idbRead();
      case "cacheStorage": {
        const response = await (await caches.open(cacheName)).match(cacheUrl);
        return response ? await response.text() : undefined;
      }
      default: throw new Error("Unknown mechanism");
    }
  }
  async function write(mechanism, marker) {
    switch (mechanism) {
      case "cookie": document.cookie = `${key}=${marker}; Path=/; Max-Age=86400; SameSite=Strict; Secure`; break;
      case "localStorage": localStorage.setItem(key, marker); break;
      case "sessionStorage": sessionStorage.setItem(key, marker); break;
      case "indexedDB": await idbWrite(marker); break;
      case "cacheStorage": await (await caches.open(cacheName)).put(cacheUrl, new Response(marker)); break;
      default: throw new Error("Unknown mechanism");
    }
  }
  globalThis.AegisStorageProbe = Object.freeze({
    async writeWithPositiveControls(marker) {
      validate(marker);
      return await runEach(async mechanism => {
        if (mechanism === 'httpOnlyCookie') {
          const response = await fetch('/__aegis-v42/httponly/write', { credentials: 'same-origin', cache: 'no-store' });
          if (!response.ok) throw new Error('HttpOnly write failed');
          const result = await httpOnlyRead();
          return { status: result.matches ? 'POSITIVE_CONTROL_PASS' : 'POSITIVE_CONTROL_FAIL' };
        }
        if (mechanism === 'serviceWorker') {
          const result = await workerOperation('write', marker);
          return { status: result.unsupported ? 'UNSUPPORTED' : result.matches ? 'POSITIVE_CONTROL_PASS' : 'POSITIVE_CONTROL_FAIL' };
        }
        await write(mechanism, marker);
        return { status: (await read(mechanism)) === marker ? "POSITIVE_CONTROL_PASS" : "POSITIVE_CONTROL_FAIL" };
      });
    },
    async inspectForMarker(marker) {
      validate(marker);
      return await runEach(async mechanism => {
        if (mechanism === 'httpOnlyCookie') {
          const result = await httpOnlyRead();
          return { status: 'OBSERVED', exists: result.exists, matches: result.matches };
        }
        if (mechanism === 'serviceWorker') {
          const result = await workerOperation('inspect', marker);
          return result.unsupported ? { status: 'UNSUPPORTED' } : { status: 'OBSERVED', exists: result.exists, matches: result.matches };
        }
        const value = await read(mechanism);
        return { status: "OBSERVED", exists: value !== null && value !== undefined, matches: value === marker };
      });
    }
  });
})();
