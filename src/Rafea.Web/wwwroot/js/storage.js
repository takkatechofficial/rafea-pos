// Durable IndexedDB + localStorage helper for catalog cache, offline outbox (v2), and recent phones
const DB_NAME = 'rafea_pos_db';
const DB_VER = 2;

function openDb() {
  return new Promise((resolve, reject) => {
    if (typeof indexedDB === 'undefined') {
      reject(new Error('IndexedDB غير مدعوم في هذا المتصفح'));
      return;
    }
    const req = indexedDB.open(DB_NAME, DB_VER);
    req.onupgradeneeded = (event) => {
      const db = req.result;
      if (!db.objectStoreNames.contains('kv')) {
        db.createObjectStore('kv');
      }
      if (!db.objectStoreNames.contains('outbox')) {
        const store = db.createObjectStore('outbox', { keyPath: 'idempotencyKey' });
        store.createIndex('status', 'status', { unique: false });
      } else if (event.oldVersion < 2) {
        // Non-destructive upgrade from v1 -> v2: keep all existing records
        const tx = req.transaction;
        const store = tx.objectStore('outbox');
        if (!store.indexNames.contains('status')) {
          store.createIndex('status', 'status', { unique: false });
        }
      }
    };
    req.onsuccess = () => resolve(req.result);
    req.onerror = () => reject(req.error || new Error('تعذر فتح قاعدة البيانات المحلية'));
    req.onblocked = () => reject(new Error('قاعدة البيانات المحلية محجوزة — أغلق التبويبات الأخرى'));
  });
}

export async function saveKv(key, valueJson) {
  const db = await openDb();
  await new Promise((res, rej) => {
    const tx = db.transaction('kv', 'readwrite');
    tx.objectStore('kv').put(valueJson, key);
    tx.oncomplete = () => res();
    tx.onerror = () => rej(tx.error || new Error('فشل الحفظ المحلي'));
    tx.onabort = () => rej(tx.error || new Error('تم إلغاء عملية الحفظ المحلي'));
  });
}

export async function loadKv(key) {
  try {
    const db = await openDb();
    return await new Promise((res) => {
      const tx = db.transaction('kv', 'readonly');
      const r = tx.objectStore('kv').get(key);
      r.onsuccess = () => res(r.result ?? null);
      r.onerror = () => res(null);
    });
  } catch { return null; }
}

export async function enqueueOutbox(idempotencyKey, payloadJson, status = 'Pending') {
  const db = await openDb();
  const record = {
    idempotencyKey,
    payloadJson,
    status,
    errorCode: null,
    errorMessage: null,
    attempts: 0,
    createdAt: Date.now(),
    lastAttemptAt: null,
    serverSaleId: null,
    invoiceNumber: null
  };
  await new Promise((res, rej) => {
    const tx = db.transaction('outbox', 'readwrite');
    tx.objectStore('outbox').put(record);
    tx.oncomplete = () => res();
    tx.onerror = () => rej(tx.error || new Error('فشل حفظ الفاتورة في طابور المزامنة المحلي'));
    tx.onabort = () => rej(tx.error || new Error('تم إلغاء حفظ الفاتورة محليًا'));
  });
  return record;
}

export async function updateOutbox(idempotencyKey, patch) {
  const db = await openDb();
  await new Promise((res, rej) => {
    const tx = db.transaction('outbox', 'readwrite');
    const store = tx.objectStore('outbox');
    const getReq = store.get(idempotencyKey);
    getReq.onsuccess = () => {
      const existing = getReq.result;
      if (!existing) { res(); return; }
      const updated = { ...existing, ...patch };
      store.put(updated);
    };
    getReq.onerror = () => rej(getReq.error);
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
      r.onsuccess = () => {
        const list = (r.result || []).map(x => ({
          ...x,
          status: x.status || 'Pending',
          attempts: x.attempts || 0
        }));
        list.sort((a, b) => (b.createdAt || 0) - (a.createdAt || 0));
        res(list);
      };
      r.onerror = () => res([]);
    });
  } catch { return []; }
}

export async function removeOutbox(idempotencyKey) {
  const db = await openDb();
  await new Promise((res, rej) => {
    const tx = db.transaction('outbox', 'readwrite');
    tx.objectStore('outbox').delete(idempotencyKey);
    tx.oncomplete = () => res();
    tx.onerror = () => rej(tx.error);
  });
}

export function isOnline() {
  return navigator.onLine !== false;
}

let _connDotNetRef = null;
export function registerConnectivityListeners(dotNetRef) {
  _connDotNetRef = dotNetRef;
  window.addEventListener('online', () => {
    if (_connDotNetRef) _connDotNetRef.invokeMethodAsync('OnBrowserConnectivityChanged', true).catch(() => {});
  });
  window.addEventListener('offline', () => {
    if (_connDotNetRef) _connDotNetRef.invokeMethodAsync('OnBrowserConnectivityChanged', false).catch(() => {});
  });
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


export function getUserTheme(userId) {
  const id = (userId || 'guest').toString().replace(/[^a-zA-Z0-9_-]/g, '');
  try {
    const userTheme = localStorage.getItem(`rafea_theme_user_${id}`);
    const next = userTheme || localStorage.getItem('rafea_theme') || 'light';
    document.documentElement.setAttribute('data-theme', next === 'dark' ? 'dark' : 'light');
    return next === 'dark' ? 'dark' : 'light';
  } catch {
    return 'light';
  }
}

export function setUserTheme(userId, theme) {
  const id = (userId || 'guest').toString().replace(/[^a-zA-Z0-9_-]/g, '');
  const next = theme === 'dark' ? 'dark' : 'light';
  try {
    localStorage.setItem(`rafea_theme_user_${id}`, next);
    document.documentElement.setAttribute('data-theme', next);
  } catch { }
  return next;
}

export function getBrandPrimary() {
  try {
    return localStorage.getItem('rafea_brand_primary') || '';
  } catch {
    return '';
  }
}

export function setBrandPrimary(hex) {
  const clean = (hex || '').trim();
  // Accept only a complete CSS hex color. Never pass a settings value to eval
  // or interpolate arbitrary text into CSS declarations.
  if (!/^#[0-9a-fA-F]{6}$/.test(clean)) return false;
  try {
    localStorage.setItem('rafea_brand_primary', clean);
    document.documentElement.style.setProperty('--rf-accent', clean);
    document.documentElement.style.setProperty('--rf-accent-ink', clean);
    return true;
  } catch {
    return false;
  }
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
