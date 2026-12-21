self.importScripts('./service-worker-assets.js');
self.addEventListener('install', event => event.waitUntil(onInstall(event)));
self.addEventListener('activate', event => event.waitUntil(onActivate(event)));
self.addEventListener('fetch', event => event.respondWith(onFetch(event)));

const cacheNamePrefix = 'rafea-cache-';
const cacheName = `${cacheNamePrefix}${self.assetsManifest.version}`;
const apiCacheName = 'rafea-api-cache-v1';
const offlineAssetsInclude = [/\.dll$/, /\.wasm/, /\.html/, /\.js$/, /\.json$/, /\.css$/, /\.woff/, /\.png$/, /\.jpe?g$/, /\.svg$/, /\.webmanifest$/];
const offlineAssetsExclude = [/^service-worker\.js$/, /\/images\/items\//];

async function onInstall() {
  self.skipWaiting();
  const assetsRequests = self.assetsManifest.assets
    .filter(asset => offlineAssetsInclude.some(p => p.test(asset.url)))
    .filter(asset => !offlineAssetsExclude.some(p => p.test(asset.url)))
    .map(asset => new Request(asset.url, { integrity: asset.hash, cache: 'no-cache' }));
  const cache = await caches.open(cacheName);
  await cache.addAll(assetsRequests);
}

async function onActivate() {
  const cacheKeys = await caches.keys();
  await Promise.all(cacheKeys
    .filter(key => key.startsWith(cacheNamePrefix) && key !== cacheName)
    .map(key => caches.delete(key)));
  await self.clients.claim();
}

async function onFetch(event) {
  const req = event.request;
  if (req.method !== 'GET') return fetch(req);

  const url = new URL(req.url);

  // Network-first with offline cache fallback for catalog & store GET APIs
  if (url.pathname.startsWith('/api/v1/public/store') ||
      url.pathname.startsWith('/api/v1/sync/catalog') ||
      url.pathname.startsWith('/api/v1/items') ||
      url.pathname.startsWith('/api/v1/categories') ||
      url.pathname.startsWith('/api/v1/price-lists')) {
    const apiCache = await caches.open(apiCacheName);
    try {
      const fresh = await fetch(req);
      if (fresh && fresh.ok) apiCache.put(req, fresh.clone());
      return fresh;
    } catch {
      const cached = await apiCache.match(req);
      if (cached) return cached;
      return new Response(JSON.stringify({ title: 'مفيش نت حاليًا', code: 'OFFLINE' }), {
        status: 503,
        headers: { 'Content-Type': 'application/json; charset=utf-8' }
      });
    }
  }

  // Runtime cache-first for product images
  if (url.pathname.startsWith('/images/items/')) {
    const cache = await caches.open(apiCacheName);
    const hit = await cache.match(req);
    if (hit) return hit;
    try {
      const fresh = await fetch(req);
      if (fresh && fresh.ok) cache.put(req, fresh.clone());
      return fresh;
    } catch {
      return new Response('', { status: 404 });
    }
  }

  // Cache-first for app shell & Blazor WASM assets (instant offline load)
  if (!url.pathname.startsWith('/api/') && !url.pathname.startsWith('/swagger')) {
    const shouldServeIndexHtml = req.mode === 'navigate';
    const lookup = shouldServeIndexHtml ? 'index.html' : req;
    const cache = await caches.open(cacheName);
    const cachedResponse = await cache.match(lookup);
    if (cachedResponse) return cachedResponse;
  }

  return fetch(req);
}
