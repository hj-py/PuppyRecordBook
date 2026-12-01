const cacheName = "puppy-record-book-v115";
const appShell = ["./", "./index.html", "./styles.css", "./sync-core.js", "./record-editing.js", "./profile-photo.js", "./app.js", "./quick-widget.html", "./quick-widget.js", "./quick-widget.css", "./manifest.json", "./icon.svg", "./apple-touch-icon-v34.png", "./firebase-client.js", "./google-account-ui.js", "./google-g.png"];

self.addEventListener("install", (event) => {
  event.waitUntil(caches.open(cacheName).then((cache) => cache.addAll(appShell)));
  self.skipWaiting();
});

self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches.keys().then((keys) =>
      Promise.all(keys.filter((key) => key !== cacheName).map((key) => caches.delete(key)))
    )
  );
  self.clients.claim();
});

self.addEventListener("fetch", (event) => {
  if (event.request.method !== "GET") {
    return;
  }

  const url = new URL(event.request.url);
  // Firebase owns these authentication/configuration endpoints, not the offline shell.
  if (url.origin !== self.location.origin || url.pathname.startsWith("/__/")) {
    return;
  }

  event.respondWith(
    fetch(event.request)
      .then((response) => {
        if (response.ok) {
          const copy = response.clone();
          caches.open(cacheName).then((cache) => cache.put(event.request, copy));
        }
        return response;
      })
      .catch(() =>
        caches.match(event.request).then((cached) => {
          if (cached) {
            return cached;
          }
          return event.request.mode === "navigate" ? caches.match("./index.html") : Response.error();
        })
      )
  );
});
