// Shows notifications and opens the product when one is pressed. It keeps no copies of the site, so nobody is left on an old version.
self.addEventListener('install', () => self.skipWaiting());

self.addEventListener('push', event => {
    const { title, text, link } = event.data.json();
    event.waitUntil(self.registration.showNotification(title, { body: text, icon: '/icon-192.png', data: link }));
});

self.addEventListener('notificationclick', event => {
    event.notification.close();
    const link = new URL(event.notification.data ?? '/', self.location.origin);
    // Only ever opens Pounce itself.
    event.waitUntil(self.clients.openWindow(link.origin === self.location.origin ? link.href : '/'));
});
