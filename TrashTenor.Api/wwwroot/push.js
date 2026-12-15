"use strict";

const pushFields = ["early","late","confirmations","chats"];
const pendingPreferences = new Set();
const enablePush = byId("enable-push");
const disablePush = byId("disable-push");
const testPush = byId("test-push");
let pushConfig, pushRevision = 0;
function pushInfo(text = "") { byId("push-info").textContent = text; }

async function bounded(promise) {
  let timer;
  try {
    return await Promise.race([promise,new Promise((_,reject) => {
      timer = setTimeout(() => reject(new Error("Zeitüberschreitung beim Push-Dienst.")),10000);
    })]);
  } finally { clearTimeout(timer); }
}

async function worker() {
  await bounded(navigator.serviceWorker.register("/sw.js"));
  return bounded(navigator.serviceWorker.ready);
}
if ("serviceWorker" in navigator) void worker().catch(() => {});

function publicBytes(key) {
  return Uint8Array.from(atob(key.replace(/-/g,"+").replace(/_/g,"/")),c => c.charCodeAt(0));
}
function sameKey(sub,key) {
  const actual = sub.options?.applicationServerKey;
  return !actual || new Uint8Array(actual).join() === publicBytes(key).join();
}
async function endpointHash(endpoint) {
  const digest = await crypto.subtle.digest("SHA-256",new TextEncoder().encode(endpoint));
  return Array.from(new Uint8Array(digest),n => n.toString(16).padStart(2,"0")).join("");
}

function lockPushActions(locked) {
  for (const button of [enablePush,disablePush,testPush]) button.disabled = locked;
}

for (const field of pushFields) {
  const input = byId(field);
  input.onchange = async () => {
    const config = pushConfig;
    const enabled = input.checked;
    input.disabled = true;
    lockPushActions(true);
    byId("push-saved").textContent = "Wird gespeichert …";
    const save = api("/push/preferences","PUT",{personId:config.personId,field,enabled});
    pendingPreferences.add(save);
    try {
      await save;
      config[field] = enabled;
      if (config === pushConfig) byId("push-saved").textContent = "Auswahl auf diesem Gerät gespeichert.";
    } catch (error) {
      if (config === pushConfig) {
        input.checked = config[field];
        byId("push-saved").textContent = "Nicht gespeichert. "+error.message;
      }
    } finally {
      pendingPreferences.delete(save);
      input.disabled = false;
      if (!pendingPreferences.size) lockPushActions(false);
    }
  };
}

async function loadPush() {
  const revision = ++pushRevision;
  pushConfig = null;
  byId("push-options").hidden = true;
  enablePush.hidden = disablePush.hidden = testPush.hidden = true;
  if (!me) return pushInfo("Bitte zuerst dein Kürzel wählen.");
  pushInfo("Einstellungen werden geladen …");
  await Promise.allSettled([...pendingPreferences]);
  let config;
  try { config = await api("/push"); }
  catch { if (revision === pushRevision) pushInfo("Einstellungen nicht erreichbar. Bitte erneut laden."); return; }
  if (revision !== pushRevision) return;
  if (config.personId !== me?.id) return pushInfo("Kürzel geändert. Bitte neu laden.");
  pushConfig = config;
  pushFields.forEach(field => byId(field).checked = config[field]);
  byId("push-saved").textContent = "Änderungen werden automatisch gespeichert.";
  byId("push-options").hidden = false;
  disablePush.hidden = !config.active;
  const supported = "PushManager" in window && "Notification" in window && "serviceWorker" in navigator;
  const permission = supported ? Notification.permission : null;
  const checks = byId("push-checks");
  checks.replaceChildren();
  function check(name,value) { checks.append(node("li",name+" · "+value)); }
  check("Browser",supported ? "Web Push verfügbar" : "Web Push fehlt");
  check("Berechtigung",({granted:"erlaubt",denied:"blockiert",default:"offen"})[permission] || "unbekannt");
  check("Server",config.active ? "Abo hinterlegt" : "kein Abo");
  if (!supported) return pushInfo("Dieser Browser bietet hier kein Web Push an. Auf iPhone und iPad ab 16.4 die Seite zum Home-Bildschirm hinzufügen und vom Symbol öffnen.");
  if (!config.publicKey) return pushInfo("Web Push ist auf dem Server noch nicht eingerichtet.");
  if (permission === "denied") return pushInfo("Mitteilungen sind blockiert. Erlaube sie in den Website-Einstellungen.");
  pushInfo("Push-Verbindung wird geprüft …");
  let reg, sub, connected = false;
  try {
    reg = await worker();
    sub = await bounded(reg.pushManager.getSubscription());
    connected = !!(config.active && permission === "granted" && sub && sameKey(sub,config.publicKey) &&
      await endpointHash(sub.endpoint) === config.endpointHash);
  } catch {
    if (revision !== pushRevision) return;
    check(reg ? "Browser-Abo" : "Service Worker","Prüfung fehlgeschlagen");
    enablePush.hidden = false;
    enablePush.textContent = "Verbindung reparieren";
    return pushInfo("Browser-Abo konnte nicht geprüft werden. Deine Auswahl bleibt gespeichert.");
  }
  if (revision !== pushRevision) return;
  check("Service Worker","bereit");
  check("Browser-Abo",sub ? "vorhanden" : "fehlt");
  check("Abgleich",connected ? "verbunden" : "nicht verbunden");
  enablePush.hidden = connected;
  testPush.hidden = !connected;
  enablePush.textContent = config.active || sub ? "Verbindung reparieren" : "Push aktivieren";
  pushInfo(connected ? "Push aktiv für "+me.name+" auf diesem Gerät." : config.active ?
    "Das Browser-Abo passt nicht zum Server. Bitte repariere die Verbindung." :
    "Push ist aus. Du kannst deine Auswahl schon vor der Aktivierung speichern.");
}

enablePush.onclick = () => run(enablePush,async () => {
  const config = pushConfig;
  if (Notification.permission !== "granted" && await Notification.requestPermission() !== "granted")
    return loadPush();
  const reg = await worker();
  let sub = await bounded(reg.pushManager.getSubscription());
  if (config !== pushConfig) return;
  if (sub && !sameKey(sub,config.publicKey)) {
    await sub.unsubscribe();
    sub = null;
  }
  try {
    sub ??= await bounded(reg.pushManager.subscribe({userVisibleOnly:true,applicationServerKey:publicBytes(config.publicKey)}));
  } catch {
    return pushInfo("Browser konnte kein Push-Abo anlegen. Bei Vanadium Google Play-Dienste im selben Profil und die Website-Berechtigung prüfen.");
  }
  const data = sub.toJSON();
  await Promise.allSettled([...pendingPreferences]);
  if (config !== pushConfig) return;
  await api("/push","PUT",{endpoint:data.endpoint,...data.keys,personId:config.personId,
    ...Object.fromEntries(pushFields.map(k => [k,config[k]]))});
  await loadPush();
},pushInfo);

disablePush.onclick = () => run(disablePush,async () => {
  await api("/push","DELETE");
  try {
    if ("serviceWorker" in navigator) {
      const subscription = await bounded((await worker()).pushManager.getSubscription());
      await subscription?.unsubscribe();
    }
  } catch { /* The server has already stopped sending. */ }
  await loadPush();
},pushInfo);

testPush.onclick = () => run(testPush,async () => {
  try {
    await api("/push/test","POST");
    pushInfo("Test an den Push-Dienst übergeben. Prüfe die Mitteilungen auf diesem Gerät.");
  } catch (error) {
    await loadPush();
    pushInfo(error.message);
  }
},pushInfo);
