// Shows Yug's notifications. Nothing is cached: the app always loads from your own PC.
self.addEventListener('install',()=>self.skipWaiting());
self.addEventListener('activate',e=>e.waitUntil(self.clients.claim()));
self.addEventListener('push',e=>{
 let d={};try{d=e.data.json()}catch{}
 e.waitUntil(Promise.all([
  self.registration.showNotification(d.title||'Yug',{body:d.body||'Open Yug to see more.',tag:d.tag||'yug',renotify:true,requireInteraction:!!d.speak,vibrate:d.speak?[400,150,400,150,400]:[200],icon:'/icon-192.png'}),
  self.clients.matchAll({type:'window',includeUncontrolled:true}).then(open=>{for(const c of open)c.postMessage({speak:d.speak?d.body:''})})
 ]));
});
self.addEventListener('notificationclick',e=>{
 e.notification.close();
 e.waitUntil(self.clients.matchAll({type:'window',includeUncontrolled:true}).then(open=>open.length?open[0].focus():self.clients.openWindow('/')));
});
