"use strict";
// No caching of household data or authenticated responses.
self.addEventListener("push", event => {
  const {body,tag,date,chat} = event.data.json();
  const hash = date ? (chat ? "#chat-" : "#day-") + date : "#verwaltung";
  event.waitUntil(self.registration.showNotification("Trash Tenor",{
    body,tag,icon:"/icon-192.png",data:hash
  }));
});

self.addEventListener("notificationclick", event => {
  event.notification.close();
  event.waitUntil((async () => {
    const url = new URL("/",self.location.origin);
    url.hash = event.notification.data;
    const windows = await self.clients.matchAll({type:"window",includeUncontrolled:true});
    const client = windows.find(w => new URL(w.url).origin === url.origin);
    if (!client) return self.clients.openWindow(url.href);
    await client.focus();
    await client.navigate(url.href);
  })());
});
