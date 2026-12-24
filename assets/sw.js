/* Aetherin offline shell: caches the prototype + assets so the PWA opens
   without a network. Chat/API requests are always live (never cached). */
const CACHE = "aetherin-shell-v2";
const CORE = [
  "./prototype/index.html",
  "./assets/css/aetherin.css",
  "./assets/brand/favicon.svg",
  "./assets/brand/aetherin-crest.svg",
  "./assets/brand/aetherin-full.png",
  "./assets/brand/icon-192.png",
  "./assets/brand/icon-512.png",
  "./assets/brand/icon-maskable-512.png",
  "./assets/manifest.webmanifest",
  "./assets/fonts/archivo-500.woff2",
  "./assets/fonts/darkerGrotesque-500.woff2",
  "./assets/fonts/berkeleyMono-Regular.woff2",
  "./assets/fonts/berkeleyMono-700.woff2",
];

self.addEventListener("install", (e) => {
  e.waitUntil(
    caches.open(CACHE).then((c) => c.addAll(CORE)).then(() => self.skipWaiting())
  );
});
self.addEventListener("activate", (e) => {
  e.waitUntil(
    caches.keys().then((keys) =>
      Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k)))
    ).then(() => self.clients.claim())
  );
});
self.addEventListener("fetch", (e) => {
  const url = new URL(e.request.url);
  if (url.pathname.includes("/api/")) return; // always live
  if (e.request.method !== "GET") return;
  e.respondWith(
    caches.match(e.request).then(
      (hit) =>
        hit ||
        fetch(e.request)
          .then((res) => {
            if (res.ok) caches.open(CACHE).then((c) => c.put(e.request, res.clone()));
            return res;
          })
          .catch(() => caches.match("./prototype/index.html"))
    )
  );
});
