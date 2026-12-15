"use strict";

const registration = "serviceWorker" in navigator ?
  navigator.serviceWorker.register("/sw.js").then(() => navigator.serviceWorker.ready).catch(() => null) : Promise.resolve(null);
const pushFields = ["early","late","confirmations","chats"];
let pushConfig;
function pushInfo(text = "") { byId("push-info").textContent = text; }

async function loadPush() {
  byId("push-options").hidden = true;
  if (!me) return pushInfo("Bitte zuerst dein Kürzel wählen.");
  if (!("PushManager" in window) || !("Notification" in window) || !("serviceWorker" in navigator))
    return pushInfo("Öffne Trash Tenor im Browser. Auf iPhone und iPad ab 16.4 über Teilen → Zum Home-Bildschirm hinzufügen und vom Symbol aus öffnen.");
  const config = await api("/push");
  if (config.personId !== me?.id) return pushInfo("Kürzel geändert. Bitte neu laden.");
  if (!config.publicKey) return pushInfo("Web Push ist auf dem Server noch nicht eingerichtet.");
  const reg = await registration;
  if (!reg) return pushInfo("Push ist in diesem Browser nicht verfügbar.");
  const sub = await reg.pushManager.getSubscription();
  if (config.active && (!sub || Notification.permission !== "granted")) {
    await api("/push","DELETE");
    config.active = false;
  }
  if (Notification.permission === "denied") return pushInfo("Mitteilungen sind blockiert. Erlaube sie in den Website-Einstellungen.");
  pushConfig = config;
  pushFields.forEach(field => byId(field).checked = config[field]);
  byId("push-options").hidden = false;
  byId("enable-push").textContent = config.active ? "Einstellungen speichern" : "Push aktivieren";
  byId("test-push").hidden = byId("disable-push").hidden = !config.active;
  pushInfo(config.active ? "Auf diesem Gerät aktiv für "+me.name+"." : "Erinnerungen für deine offenen Dienste und Meldungen auf diesem Gerät.");
}

byId("enable-push").onclick = e => run(e.currentTarget,async () => {
  if (Notification.permission !== "granted" && await Notification.requestPermission() !== "granted")
    return pushInfo("Keine Berechtigung. Du kannst sie in den Website-Einstellungen ändern.");
  const reg = await registration;
  const bytes = Uint8Array.from(atob(pushConfig.publicKey.replace(/-/g,"+").replace(/_/g,"/")),c => c.charCodeAt(0));
  let sub = await reg.pushManager.getSubscription();
  if (sub && (new Uint8Array(sub.options.applicationServerKey).join() !== bytes.join() || !pushConfig.active)) {
    await sub.unsubscribe();
    sub = null;
  }
  sub ??= await reg.pushManager.subscribe({userVisibleOnly:true,applicationServerKey:bytes});
  const data = sub.toJSON();
  await api("/push","PUT",{endpoint:data.endpoint,...data.keys,personId:me.id,
    ...Object.fromEntries(pushFields.map(k => [k,byId(k).checked]))});
  await loadPush();
},pushInfo);

byId("disable-push").onclick = e => run(e.currentTarget,async () => {
  await api("/push","DELETE");
  const subscription = await (await registration).pushManager.getSubscription();
  await subscription?.unsubscribe();
  await loadPush();
},pushInfo);

byId("test-push").onclick = e => run(e.currentTarget,async () => {
  await api("/push/test","POST");
  pushInfo("Test an den Push-Dienst übergeben. Prüfe die Mitteilungen auf diesem Gerät.");
},pushInfo);
