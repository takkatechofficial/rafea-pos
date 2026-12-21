// Lightweight IndexedDB + localStorage helper for catalog cache, offline outbox, and recent phones
const DB_NAME = 'rafea_pos_db';
const DB_VER = 1;

function openDb() {
  return new Promise((resolve, reject) => {
    const req = indexedDB.open(DB_NAME, DB_VER);
    req.onupgradeneeded = () => {
      const db = req.result;
      if (!db.objectStoreNames.contains('kv')) db.createObjectStore('kv');
      if (!db.objectStoreNames.contains('outbox')) db.createObjectStore('outbox', { keyPath: 'idempotencyKey' });
    };
    req.onsuccess = () => resolve(req.result);
    req.onerror = () => reject(req.error);
  });
}

export async function saveKv(key, valueJson) {
  try {
    const db = await openDb();
    await new Promise((res, rej) => {
      const tx = db.transaction('kv', 'readwrite');
      tx.objectStore('kv').put(valueJson, key);
      tx.oncomplete = () => res();
      tx.onerror = () => rej(tx.error);
    });
  } catch { }
}

export async function loadKv(key) {
  try {
    const db = await openDb();
    return await new Promise((res) => {
      const tx = db.transaction('kv', 'readonly');
      const r = tx.objectStore('kv').get(key);
      r.onsuccess = () => res(r.result || null);
      r.onerror = () => res(null);
    });
  } catch { return null; }
}

export async function enqueueOutbox(idempotencyKey, payloadJson) {
  const db = await openDb();
  await new Promise((res, rej) => {
    const tx = db.transaction('outbox', 'readwrite');
    tx.objectStore('outbox').put({ idempotencyKey, payloadJson, createdAt: Date.now() });
    tx.oncomplete = () => res();
    tx.onerror = () => rej(tx.error);
  });
}

export async function getOutboxAll() {
  try {
    const db = await openDb();
    return await new Promise((res) => {
      const tx = db.transaction('outbox', 'readonly');
      const r = tx.objectStore('outbox').getAll();
      r.onsuccess = () => res(r.result || []);
      r.onerror = () => res([]);
    });
  } catch { return []; }
}

export async function removeOutbox(idempotencyKey) {
  try {
    const db = await openDb();
    await new Promise((res) => {
      const tx = db.transaction('outbox', 'readwrite');
      tx.objectStore('outbox').delete(idempotencyKey);
      tx.oncomplete = () => res();
      tx.onerror = () => res();
    });
  } catch { }
}

export function isOnline() {
  return navigator.onLine !== false;
}

export function getTheme() {
  try {
    return document.documentElement.getAttribute('data-theme') || localStorage.getItem('rafea_theme') || 'light';
  } catch {
    return 'light';
  }
}

export function setTheme(theme) {
  const next = theme === 'dark' ? 'dark' : 'light';
  try {
    localStorage.setItem('rafea_theme', next);
    document.documentElement.setAttribute('data-theme', next);
  } catch { }
  return next;
}

export function getConsent() {
  try {
    return localStorage.getItem('rafea_consent') || '';
  } catch {
    return '';
  }
}

export function setConsent(choice) {
  try {
    localStorage.setItem('rafea_consent', choice);
  } catch { }
}
