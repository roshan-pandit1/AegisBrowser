/*
 * Preparation for a future, explicitly authorized integrated qualification host.
 * The V4.1 candidate does not enable this script: its CSP blocks scripts and
 * it has no probe injection endpoint. Never paste this into a personal profile.
 * The caller supplies a fresh synthetic GUID and runs write/read separately in
 * controlled profiles and sessions. No HTTP-only cookie access is attempted.
 */
(() => {
  "use strict";
  const key = "aegis-v42-synthetic-marker";
  const database = "aegis-v42-qualification";
  const cacheName = "aegis-v42-qualification";
  const cacheUrl = "/__aegis-v42-synthetic-marker__";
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
  async function runEach(callback) {
    const output = {};
    for (const mechanism of ["cookie", "localStorage", "sessionStorage", "indexedDB", "cacheStorage"]) {
      try { output[mechanism] = await callback(mechanism); }
      catch (_) { output[mechanism] = { status: "ERROR" }; }
    }
    return output;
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
        await write(mechanism, marker);
        return { status: (await read(mechanism)) === marker ? "POSITIVE_CONTROL_PASS" : "POSITIVE_CONTROL_FAIL" };
      });
    },
    async inspectForMarker(marker) {
      validate(marker);
      return await runEach(async mechanism => {
        const value = await read(mechanism);
        return { status: "OBSERVED", exists: value !== null && value !== undefined, matches: value === marker };
      });
    }
  });
})();
