// Safe Service Worker - Chỉ cache static icon/vendor an toàn, không giữ cache cũ cho CSS/JS hay trang HTML động
const CACHE_NAME = 'xball-football-v16';
const STATIC_ASSETS = [
  '/manifest.json',
  '/favicon.svg',
  '/favicon.ico',
  '/icon-192.png',
  '/lib/bootstrap/dist/css/bootstrap.min.css',
  '/lib/bootstrap/dist/js/bootstrap.bundle.min.js'
];

self.addEventListener('install', event => {
  event.waitUntil(
    caches.open(CACHE_NAME).then(cache => {
      return cache.addAll(STATIC_ASSETS);
    })
  );
  self.skipWaiting();
});

self.addEventListener('activate', event => {
  event.waitUntil(
    caches.keys().then(keys => {
      return Promise.all(
        keys.filter(key => key !== CACHE_NAME).map(key => caches.delete(key))
      );
    })
  );
  self.clients.claim();
});

self.addEventListener('fetch', event => {
  if (event.request.method !== 'GET') return;
  const url = new URL(event.request.url);

  // Bỏ qua cross-origin (Google Fonts, CDN...) và bỏ qua CSS/JS ứng dụng để luôn nhận bản mới ngay khi F5
  if (url.origin !== self.location.origin ||
      url.pathname.startsWith('/css/') ||
      url.pathname.startsWith('/js/') ||
      url.pathname.startsWith('/Account') ||
      url.pathname.startsWith('/api') ||
      url.pathname.startsWith('/Sheets') ||
      event.request.mode === 'navigate' ||
      event.request.destination === 'document') {
    return;
  }

  event.respondWith(
    caches.match(event.request).then(response => {
      return response || fetch(event.request);
    })
  );
});
