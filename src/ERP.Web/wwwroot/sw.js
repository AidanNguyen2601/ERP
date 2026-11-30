/* Service worker cho màn hình xưởng: lưu đệm trang /Shop và tệp tĩnh để mở lại được khi mất mạng.
   Không đụng tới dữ liệu động (State, Sync, các trang khác) – dữ liệu offline do shop.js lưu trong localStorage. */
const CACHE = 'erp-shop-v1';
const SHELL = ['/Shop'];

self.addEventListener('install', (e) => { e.waitUntil(caches.open(CACHE).then((c) => c.addAll(SHELL).catch(() => { })).then(() => self.skipWaiting())); });
self.addEventListener('activate', (e) => { e.waitUntil(caches.keys().then((ks) => Promise.all(ks.filter((k) => k !== CACHE).map((k) => caches.delete(k)))).then(() => self.clients.claim())); });

self.addEventListener('fetch', (e) => {
    const req = e.request;
    if (req.method !== 'GET') return;
    const url = new URL(req.url);
    if (url.origin !== location.origin) return;
    const isStatic = /^\/(css|js|lib)\//.test(url.pathname) || url.pathname === '/favicon.ico';
    const isShopPage = req.mode === 'navigate' && /^\/Shop\/?$/i.test(url.pathname);
    if (isShopPage) {
        // mạng trước, lỗi mạng thì dùng bản đã lưu
        e.respondWith(fetch(req).then((r) => { if (r.ok && !r.redirected) { const copy = r.clone(); caches.open(CACHE).then((c) => c.put('/Shop', copy)); } return r; }).catch(() => caches.match('/Shop')));
    } else if (isStatic) {
        // tệp tĩnh: bản lưu trước, đồng thời cập nhật ngầm
        e.respondWith(caches.match(req).then((hit) => {
            const net = fetch(req).then((r) => { if (r.ok) { const copy = r.clone(); caches.open(CACHE).then((c) => c.put(req, copy)); } return r; }).catch(() => hit);
            return hit || net;
        }));
    }
});
