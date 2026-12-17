"use strict";

const byId = id => document.getElementById(id);
const chat = byId("chat");
const author = byId("author");
const dateLabel = new Intl.DateTimeFormat("de-DE", { dateStyle: "full", timeZone: "UTC" });
const timeLabel = new Intl.DateTimeFormat("de-DE", { dateStyle: "short", timeStyle: "short" });
const errorMessage = "Die Anfrage ist fehlgeschlagen. Bitte versuche es erneut.";
const colors = new Map([
  ["braun", "#865a43"], ["blau", "#2165d6"], ["gelb", "#ffcc00"],
  ["grau", "#71817b"], ["grün", "#558358"], ["orange", "#ca692d"],
  ["rot", "#e02834"], ["schwarz", "#252a28"], ["weiß", "#fffefa"]
]);
let currentDays = [], me = null, mineOnly = false, snapshot, readThrough = 0;
const identity = byId("identity");
const choose = byId("choose");
const isMine = day => !!me && day.person === me.name;
function filterDays(mine) {
  mineOnly = mine && !!me;
  byId("mine").setAttribute("aria-pressed",String(mineOnly));
  byId("all").setAttribute("aria-pressed",String(!mineOnly));
  if (snapshot) renderDashboard(snapshot);
}
byId("mine").onclick = () => filterDays(true);
byId("all").onclick = byId("other-chats").onclick = () => filterDays(false);

async function chooseProfile(personId) {
  if (!personId) return;
  await api("/profile","PUT",{personId:Number(personId)});
  choose.close();
  ++dashboardRevision;
  await loadDashboard();
  if (selectedView() === "verwaltung") await loadPush();
  notice("Du bist als " + me.name + " angemeldet.");
  await followNotification();
}
identity.onchange = () => run(identity,() => chooseProfile(identity.value).catch(error => {
  identity.value = me?.id ?? "";
  throw error;
}));
let authenticated = false;
let dashboardRevision = 0;
let dashboardLoad;
let dashboardSignature;
let pendingBinUpdates = 0;
let chatDate;
let chatRequest = 0;
let chatPollInFlight = false;
let lastMessageList;
let chatLoadFailed = false;

function node(tag, label, className) {
  const element = document.createElement(tag);
  if (label != null) element.textContent = label;
  if (className) element.className = className;
  return element;
}

function notice(message = "", error = false) {
  const target = byId("notice");
  target.textContent = message;
  target.classList.toggle("error", error);
  target.hidden = !message;
}

function chatStatus(message = "") {
  byId("chat-status").textContent = message;
  byId("chat-status").hidden = !message;
}

async function api(path, method = "GET", data) {
  const options = { method, cache: "no-store", keepalive: path === "/push/preferences" };
  if (data instanceof FormData) {
    options.body = data;
  } else if (data !== undefined) {
    options.headers = { "Content-Type": "application/json" };
    options.body = JSON.stringify(data);
  }
  const response = await fetch("/api" + path, options);
  const result = await response.json().catch(() => null);
  if (response.ok) return result;
  if (response.status === 401 && path !== "/session") showLogin();
  if (response.status === 429) throw new Error("Zu viele Anmeldeversuche. Bitte warte kurz und versuche es erneut.");
  const validation = Object.values(result?.errors ?? {}).flat().join(" ");
  const message = validation || result?.message || result?.error || result?.detail;
  throw new Error(typeof message === "string" && message ? message :
    response.status === 401 ? "Bitte prüfe den Zugangsschlüssel." : errorMessage);
}

async function run(button, work, showError = notice) {
  if (button.disabled) return;
  button.disabled = true;
  showError();
  try {
    await work();
  } catch (error) {
    showError(error instanceof TypeError ? "Der Server ist gerade nicht erreichbar." : error.message, true);
  } finally {
    button.disabled = false;
  }
}

function bindForm(id, work, showError) {
  const form = byId(id);
  form.addEventListener("submit", event => {
    event.preventDefault();
    const data = new FormData(form);
    void run(event.submitter ?? form.querySelector("button"), () => work(data, form), showError);
  });
}

function action(label, className, work) {
  const button = node("button", label, className);
  button.type = "button";
  button.addEventListener("click", () => void run(button, work));
  return button;
}

function displayDate(date) {
  return dateLabel.format(new Date(date + "T00:00:00Z"));
}

function binLabel(bin) {
  return bin.color ? bin.type + " (" + bin.color + ")" : bin.type;
}

function renderBin(bin) {
  const row = node("li", null, bin.done ? "bin done" : "bin");
  if (bin.type.length > 16) row.classList.add("long");
  const info = node("div", null, "bin-info");
  const dot = node("span", null, "dot");
  const color = colors.get(bin.color?.toLowerCase());
  if (color) dot.style.setProperty("--bin-color", color);
  dot.setAttribute("aria-hidden", "true");
  const description = node("div");
  if (bin.isExample) description.append(node("small", "Beispieltermin"));
  description.append(node("strong", binLabel(bin)), node("div", bin.done ? "Erledigt" : "Offen", "status"));
  info.append(dot, description);
  const toggle = action(bin.done ? "Zurücksetzen" : "✓ Bestätigen", bin.done ? "secondary" : "primary", async () => {
    if (!me) {
      await loadPeople();
      if (!choose.open) notice("Lege in der Verwaltung zuerst dein Kürzel an.");
      return;
    }
    ++pendingBinUpdates;
    ++dashboardRevision;
    try {
      await api("/bins/" + bin.id, "PUT", { done: !bin.done, personId: me?.id ?? null });
    } finally {
      --pendingBinUpdates;
      ++dashboardRevision;
    }
    if (!pendingBinUpdates) await loadDashboard();
  });
  toggle.dataset.dashboardControl = "bin-" + bin.id;
  toggle.setAttribute("aria-label", binLabel(bin) + (bin.done ? " zurücksetzen" : " als erledigt markieren"));
  row.append(info, toggle);
  return row;
}

function renderDay(day, tomorrow) {
  const card = node("article", null, "card");
  card.dataset.date = day.date;
  card.classList.toggle("personal",isMine(day));
  card.classList.toggle("urgent",isMine(day) && day.date === tomorrow && day.bins.some(b => !b.done));
  card.classList.toggle("complete",day.bins.every(b => b.done));
  const head = node("div", null, "day-head");
  const title = node("div", null, "day-title");
  const stamp = node("time", null, "stamp");
  stamp.dateTime = day.date;
  const month = new Date(day.date).toLocaleDateString("de-DE",{month:"short", timeZone:"UTC"});
  stamp.append(node("strong",day.date.slice(-2)),node("span",month));
  title.append(node("h2", day.date === tomorrow ? "Morgen" : displayDate(day.date)), node("p", isMine(day) ? "Dein Dienst" : day.person ? "Zuständig: " + day.person : "Noch nicht zugeteilt", "assignee"));
  const open = action("Terminchat", "secondary", () => openChat(day.date));
  open.dataset.dashboardControl = "chat-" + day.date;
  open.setAttribute("aria-label", "Terminchat für " + displayDate(day.date));
  if (day.unread) {
    open.append(node("span",day.unread > 99 ? "99+" : String(day.unread),"bubble"));
    open.setAttribute("aria-label",open.getAttribute("aria-label")+", "+day.unread+" ungelesen");
  }
  const actions = node("div",null,"day-actions");
  actions.append(open);
  head.append(stamp, title, actions);
  const bins = node("ul", null, "bin-list");
  bins.append(...day.bins.map(renderBin));
  card.append(head, bins);
  if (day.bins.some(b => !b.done)) actions.append(action("Dienst & Leerungen", "secondary", () => manage(day)));
  return card;
}

function renderDashboard(dashboard) {
  currentDays = dashboard.days;
  snapshot = dashboard;
  const lostProfile = me && !dashboard.me;
  me = dashboard.me ?? null;
  if (lostProfile) {
    mineOnly = false;
    byId("all").setAttribute("aria-pressed","true");
    byId("mine").setAttribute("aria-pressed","false");
    void loadPeople().catch(e => notice(e.message,true));
  }
  identity.value = me?.id ?? "";
  byId("avatar").textContent = me?.name ?? "?";
  byId("avatar").setAttribute("aria-label",me ? "Mein Profil: "+me.name : "Kürzel wählen");
  byId("mine").disabled = !me;
  byId("mine").title = me ? "" : "Wähle zuerst dein Kürzel in der Verwaltung.";
  const signature = JSON.stringify([dashboard,mineOnly]);
  if (signature === dashboardSignature) return;
  const container = byId("days");
  const focused = document.activeElement;
  const focusedControl = container.contains(focused) ? focused.dataset.dashboardControl : null;
  const anchor = Array.from(container.children).find(card => {
    if (!card.dataset.date) return false;
    const rect = card.getBoundingClientRect();
    return rect.bottom > 0 && rect.top < window.innerHeight;
  });
  const anchorTop = anchor?.getBoundingClientRect().top;
  const visible = mineOnly ? currentDays.filter(isMine) : currentDays;
  const tomorrow = visible.find(day => day.date === dashboard.tomorrow);
  const pending = tomorrow?.bins.filter(bin => !bin.done) ?? [];
  byId("today-label").textContent = displayDate(dashboard.today);
  const next = pending.length ? tomorrow : visible.find(d => d.bins.some(b => !b.done));
  const empty = !currentDays.length;
  const none = mineOnly && !visible.length;
  byId("tomorrow").classList.toggle("urgent",!!pending.length && isMine(tomorrow));
  byId("tomorrow").hidden = false;
  byId("next-label").textContent = pending.length ? "Morgen ist Abholung" :
    next ? "Nächste Abholung · " + displayDate(next.date) : "Euer Kalender";
  byId("tomorrow-title").textContent = pending.length ?
    (isMine(next) ? me.name + ", heute rausstellen!" : next.person ? next.person + " ist dran" : "Heute rausstellen!") :
    next ? (isMine(next) ? "Dein nächster Dienst" : next.person ? next.person + " ist dran" : "Dienst noch offen") :
    empty ? "Los geht’s!" : none ? "Du hast frei!" : "Alles erledigt!";
  byId("next-link").hidden = !empty;
  const reminders = byId("reminders");
  reminders.replaceChildren();
  if (next) {
    for (const bin of next.bins.filter(b => !b.done))
      reminders.append(node("li",binLabel(bin) + (bin.isExample ? " · Beispiel" : "")));
    if (pending.length && !next.person) reminders.append(node("li","Noch nicht zugeteilt"));
  } else reminders.append(node("li",empty ? "Legt eure Kürzel an und importiert den Abfallkalender." : none ? "Dir ist aktuell kein Dienst zugeteilt." : mineOnly ? "Deine Tonnen stehen draußen." : "Alle geplanten Tonnen stehen draußen."));
  const hiddenUnread = mineOnly && currentDays.filter(d => !isMine(d)).reduce((n,d) => n+d.unread,0);
  byId("other-chats").hidden = !hiddenUnread;
  byId("other-chats").textContent = hiddenUnread+" ungelesen bei anderen Diensten · Alle anzeigen";
  const children = visible.map(day => renderDay(day, dashboard.tomorrow));

  container.replaceChildren(...children);
  dashboardSignature = signature;
  if (focusedControl) {
    Array.from(container.querySelectorAll("[data-dashboard-control]"))
      .find(button => button.dataset.dashboardControl === focusedControl)?.focus({ preventScroll: true });
  }
  if (anchor) {
    const replacement = children.find(card => card.dataset.date === anchor.dataset.date);
    if (replacement) window.scrollBy(0, replacement.getBoundingClientRect().top - anchorTop);
  }
}

async function loadDashboard({ quiet = false } = {}) {
  if (pendingBinUpdates) return;
  if (dashboardLoad) {
    if (dashboardLoad.revision === dashboardRevision) return dashboardLoad.result;
    await dashboardLoad.result.catch(() => {});
    return loadDashboard({ quiet });
  }
  const revision = dashboardRevision;
  const container = byId("days");
  if (!quiet) container.setAttribute("aria-busy", "true");
  const result = api("/dashboard").then(dashboard => {
    if (revision === dashboardRevision && (!quiet || dashboardVisible())) renderDashboard(dashboard);
  }).finally(() => {
    dashboardLoad = undefined;
    if (!quiet) container.setAttribute("aria-busy", "false");
  });
  dashboardLoad = { revision, result };
  return result;
}

function dashboardVisible() {
  return authenticated && !document.hidden && selectedView() === "termine" && !chat.open;
}

function pollDashboard() {
  if (dashboardVisible() && !dashboardLoad && !pendingBinUpdates) {
    void loadDashboard({ quiet: true }).catch(() => {});
  }
}

function renderPeople(people) {
  const rows = people.map(person => {
    const line = node("li", null, "person");
    const remove = action("Entfernen", "secondary", async () => {
      await api("/people/" + person.id, "DELETE");
      await loadDashboard();
      await Promise.all([loadPeople(),loadPush()]);
      notice("Kürzel entfernt.");
    });
    remove.setAttribute("aria-label", "Kürzel " + person.name + " entfernen");
    line.append(node("strong", person.name), remove);
    return line;
  });
  if (!rows.length) rows.push(node("li", "Noch keine Kürzel angelegt.", "empty"));
  byId("people-list").replaceChildren(...rows);
}

async function loadPeople() {
  const people = await api("/people");
  renderPeople(people);
  const options = () => people.map(p => new Option(p.name,p.id));
  identity.replaceChildren(new Option("Kürzel auswählen",""),...options());
  identity.options[0].disabled = true;
  identity.value = me?.id ?? "";
  identity.disabled = !people.length;
  if (!me && authenticated && people.length && selectedView() === "termine" && !choose.open) {
    byId("choices").replaceChildren(...people.map(person => {
      const button = node("button",person.name,"secondary");
      button.onclick = () => run(button,() => chooseProfile(person.id),msg => byId("choice-error").textContent=msg || "");
      return button;
    }));
    choose.showModal();
  }
  byId("away-person").replaceChildren(...options());
  const away = await api("/absences");
  byId("away-list").replaceChildren(...away.map(a => action(
    (people.find(p => p.id === a.personId)?.name ?? "Inaktiv") + " · " + a.start + " – " + a.end + " entfernen",
    "secondary", async () => {await api("/absences/"+a.id,"DELETE"); await loadPeople();})));
}

async function loadSettings() {
  const settings = await api("/settings");
  byId("address").value = settings.address ?? "";
  byId("postal").value = settings.postalCode ?? "";
}

function selectedView() {
  return window.location.hash === "#verwaltung" ? "verwaltung" : "termine";
}

function showLogin() {
  authenticated = false;
  choose.close();
  if (chat.open) chat.close();
  if (byId("plan").open) byId("plan").close();
  for (const id of ["navigation", "termine", "verwaltung"]) byId(id).hidden = true;
  byId("login").hidden = false;
  byId("key").focus();
}

function showView() {
  const view = selectedView();
  byId("navigation").hidden = false;
  byId("login").hidden = true;
  for (const id of ["termine", "verwaltung"]) byId(id).hidden = id !== view;
  for (const link of byId("navigation").querySelectorAll("a")) {
    if (link.dataset.view === view) link.setAttribute("aria-current", "page");
    else link.removeAttribute("aria-current");
  }
  return view;
}

async function navigate(dashboardAlreadyLoaded = false) {
  const view = showView();
  if (!dashboardAlreadyLoaded) await loadDashboard();
  await loadPeople();
  if (view === "verwaltung") await Promise.all([loadSettings(),loadPush()]);
  else if (!choose.open) await followNotification();
}

async function followNotification() {
  const match = location.hash.match(/^#(chat|day)-(\d{4}-\d{2}-\d{2})$/);
  if (!match) return;
  filterDays(false);
  history.replaceState(null,"","#termine");
  const card = document.querySelector('[data-date="'+match[2]+'"]');
  if (!card) return notice("Dieser Termin ist nicht mehr verfügbar.");
  card.scrollIntoView({block:"center"});
  if (match[1] === "chat") await openChat(match[2]);
}

function chatPath(date) {
  return "/days/" + encodeURIComponent(date) + "/messages";
}

function renderMessages(messages) {
  const signature = JSON.stringify(messages);
  if (signature === lastMessageList) return;
  lastMessageList = signature;
  const list = byId("messages");
  const nearBottom = list.firstElementChild?.classList.contains("empty") || list.scrollHeight - list.scrollTop - list.clientHeight < 32;
  const items = messages.map(message => {
    const line = node("li", null, "message-item");
    const created = new Date(message.createdAt);
    const time = node("time", timeLabel.format(created));
    time.dateTime = created.toISOString();
    line.append(node("strong", message.author), time, node("p", message.text));
    return line;
  });
  if (!items.length) items.push(node("li", "Noch keine Nachrichten.", "empty"));
  list.replaceChildren(...items);
  if (nearBottom) list.scrollTop = list.scrollHeight;
}

async function updateChat(date) {
  const request = ++chatRequest;
  try {
    const messages = await api(chatPath(date));
    if (chatDate === date && request === chatRequest && chat.open) {
      renderMessages(messages);
      const last = messages.at(-1)?.id;
      const list = byId("messages");
      const atEnd = list.scrollHeight - list.scrollTop - list.clientHeight < 32;
      if (me && !document.hidden && atEnd && last > readThrough) {
        await api("/days/"+date+"/read","PUT",{personId:me.id,through:last});
        if (chatDate === date && request === chatRequest) readThrough = last;
      }
      if (chatLoadFailed) {
        chatLoadFailed = false;
        if (byId("chat-status").textContent === "Nachrichten konnten nicht geladen werden.") chatStatus();
      }
    }
  } catch (error) {
    if (chatDate === date && request === chatRequest && chat.open) {
      chatLoadFailed = true;
      chatStatus("Nachrichten konnten nicht geladen werden.");
    }
  }
}

async function openChat(date) {
  if (!authenticated || selectedView() !== "termine" || chat.open) return;
  readThrough = 0;
  chatDate = date;
  chatLoadFailed = false;
  lastMessageList = undefined;
  byId("chat-date").textContent = displayDate(date);
  byId("message").value = "";
  byId("messages").replaceChildren(node("li", "Nachrichten werden geladen …", "empty"));
  author.textContent = me ? "Du schreibst als "+me.name : "";
  byId("chat-form").hidden = !me;
  chatStatus(me ? "" : "Wähle in der Verwaltung dein Kürzel, um zu schreiben.");
  chat.showModal();
  await pollChat();
}

async function pollChat() {
  if (document.hidden || !chat.open || !chatDate || chatPollInFlight) return;
  chatPollInFlight = true;
  try {
    await updateChat(chatDate);
  } finally {
    chatPollInFlight = false;
  }
}

chat.addEventListener("close", () => {
  chatDate = undefined;
  ++chatRequest;
  pollDashboard();
});


bindForm("chat-form", async () => {
  const date = chatDate;
  const input = byId("message");
  const submitted = input.value;
  const text = submitted.trim();
  if (!text) {
    chatStatus("Gib eine Nachricht ein.");
    return;
  }
  await api(chatPath(date), "POST", { personId: me.id, text });
  if (!chat.open || chatDate !== date) return;

  if (input.value === submitted) input.value = "";
  await updateChat(date);
}, chatStatus);

bindForm("people-form", async (data, form) => {
  const name = data.get("name").trim();
  if (!name) throw new Error("Gib ein Kürzel ein.");
  await api("/people", "POST", { name });
  form.reset();
  await loadPeople();
  notice("Kürzel hinzugefügt.");
});

bindForm("settings-form", async data => {
  const address = data.get("address").trim();
  const postalCode = data.get("postalCode").trim();
  if (!address || !postalCode) throw new Error("Gib eine Adresse und Postleitzahl ein.");
  await api("/settings", "PUT", { address, postalCode });
  notice("Adresse gespeichert.");
});

bindForm("import-form", async (data, form) => {
  const result = await api("/import", "POST", data);
  form.reset();
  notice(result.added === 1 ? "Ein neuer Termin importiert." : result.added + " neue Termine importiert.");
});

byId("provider-refresh").addEventListener("click", event => void run(event.currentTarget, async () => {
  const result = await api("/provider/refresh", "POST");
  notice(typeof result?.added === "number" ?
    (result.added === 1 ? "Ein neuer Beispieltermin übernommen." : result.added + " neue Beispieltermine übernommen.") :
    "Beispieltermine abgerufen.");
}));
byId("refresh").addEventListener("click", event => void run(event.currentTarget, () => loadDashboard()));

const loginForm = byId("login").querySelector("form");
loginForm.addEventListener("submit", event => {
  event.preventDefault();
  void run(loginForm.querySelector("button"), async () => {
    await api("/session", "POST", { key: byId("key").value });
    loginForm.reset();
    authenticated = true;
    await navigate();
  });
});

window.addEventListener("hashchange", () => {
  if (!authenticated) return;
  choose.close();
  if (chat.open) chat.close();
  if (byId("plan").open) byId("plan").close();
  notice();
  void navigate().catch(error => notice(error.message, true));
});

function refreshVisibleView() {
  pollDashboard();
  void pollChat();
}

document.addEventListener("visibilitychange", refreshVisibleView);
window.addEventListener("focus", refreshVisibleView);
window.setInterval(pollDashboard, 15000);
window.setInterval(() => void pollChat(), 5000);

async function initialize() {
  byId("retry").hidden = true;
  notice("Kalender wird geladen …");
  try {
    await loadDashboard();
    authenticated = true;
    notice();
    await navigate(true);
  } catch (error) {
    if (byId("login").hidden) {
      notice("Der Kalender konnte nicht geladen werden.", true);
      byId("retry").hidden = false;
    } else {
      notice();
    }
  }
}

byId("retry").addEventListener("click", () => void initialize());
window.addEventListener("DOMContentLoaded",initialize);
const plan = byId("plan");
function panel(title) {
  byId("plan-title").textContent = title;
  byId("plan-error").textContent = "";
  const body = byId("plan-body");
  body.replaceChildren();
  if (!plan.open) plan.showModal();
  return body;
}

function control(label, input) {
  const wrapper = node("label",label);
  wrapper.append(input);
  return wrapper;
}

function submitPlan(label, work) {
  const button = node("button",label,"primary");
  button.onclick = () => run(button,async () => {
    await work();
    plan.close();
    dashboardRevision++;
    await loadDashboard();
  }, message => byId("plan-error").textContent = message || "");
  return button;
}

function editEntry(bin) {
  const body = panel(bin ? "Leerung ändern" : "Neue Leerung");
  const date = node("input"), type = node("input"), color = node("input");
  date.type = "date";
  date.value = bin?.date ?? "";
  type.value = bin?.type ?? "";
  color.value = bin?.color ?? "";
  body.append(control("Abholtag",date),control("Tonnenart",type),control("Farbe (optional)",color),
    node("small","Restmüll ist immer rot, Wertstoff gelb und Papier blau. Die Farbeingabe gilt für andere Tonnen."),
    submitPlan("Speichern", () => api(bin ? "/entries/"+bin.id : "/entries",bin ? "PUT" : "POST",
      {date:date.value,type:type.value,color:color.value || null})));
  if (bin) body.append(submitPlan("Leerung löschen", async () => {
    if (!confirm("Leerung wirklich löschen?")) throw new Error("Löschen abgebrochen.");
    await api("/entries/"+bin.id,"DELETE");
  }));
}
byId("new-entry").onclick = () => editEntry();

async function manage(day) {
  const people = await api("/people");
  const body = panel(displayDate(day.date));
  if (day.bins.every(b => !b.done)) {
    const choices = node("select");
    for (const p of people) choices.add(new Option("Übernahme durch "+p.name,p.id));
    if (identity.value) choices.value = identity.value;
    for (const d of currentDays.filter(d => d.date !== day.date && d.person && d.person !== day.person && d.bins.every(b => !b.done)))
      choices.add(new Option("Tausch mit "+d.person+" · "+d.date,d.date));
    if (choices.length) body.append(control("Dienst ändern",choices),submitPlan("Dienst bestätigen",() =>
      api("/days/"+day.date+"/assignment","PUT",choices.value.includes("-") ? {swap:choices.value} : {personId:Number(choices.value)})));
  }
  for (const bin of day.bins.filter(b => !b.done))
    body.append(action(binLabel(bin)+" bearbeiten","secondary",() => editEntry({...bin,date:day.date})));
}

bindForm("absence",async (data,form) => {
  await api("/absences","POST",{personId:Number(byId("away-person").value),start:data.get("start"),end:data.get("end")});
  form.reset();
  await loadPeople();
});

bindForm("lookup",async data => {
  const area = byId("matches");
  area.replaceChildren(node("p","Orte werden gesucht …"));
  const q = data.get("q").trim();
  const {towns,unavailable} = await api("/navi/towns?q="+encodeURIComponent(q)).catch(e => {area.replaceChildren(); throw e;});
  area.replaceChildren();
  if (unavailable) area.append(node("small",unavailable+" Regionen gerade nicht erreichbar."));
  if (!towns.length) return area.append(node("p","Kein Treffer. Versuche den Stadtnamen oder importiere eine Kalenderdatei."));
  function step(label,items,describe,next) {
    const select = node("select");
    items.forEach((v,i) => select.add(new Option(describe(v),i)));
    if (!items.length) return [node("p","Keine Auswahl verfügbar.")];
    const more = node("div",null,"stack");
    const go = action("Weiter","secondary",async () => {
      more.replaceChildren();
      select.disabled = true;
      try { await next(items[select.value],more); } finally { select.disabled = false; }
    });
    select.onchange = () => more.replaceChildren();
    return [control(label,select),go,more];
  }
  area.append(...step("Ort",towns,t => t.name+" ("+t.region+")",async (town,box) => {
    const base = "/navi/"+town.region;
    async function preview(id,house,target) {
      const dates = await api(base+"/dates/"+id+"?house="+house);
      if (!dates.length) return target.append(node("p","Keine zukünftigen Termine verfügbar."));
      const list = node("ol");
      dates.forEach(d => list.append(node("li",d.date+" · "+d.type)));
      target.append(list,action(dates.length+" Leerungen importieren","primary",async () => {
        const result = await api("/navi/import","POST",dates);
        target.replaceChildren(node("p",result.added+" neue Leerungen übernommen."));
      }));
    }
    const streets = await api(base+"/streets/"+town.id);
    if (!streets.length) return box.append(node("p","Keine Straßen gefunden."));
    box.append(...step("Straße",streets,s => s.name+(s.ortsteilName && s.ortsteilName !== "default" ? " · "+s.ortsteilName : ""),async (street,sub) => {
      const houses = await api(base+"/houses/"+street.id);
      if (!houses.length) return preview(street.id,false,sub);
      sub.append(...step("Hausnummer",houses,h => h.nr+" "+(h.plz || ""),(h,target) => preview(h.id,true,target)));
    }));
  }));
});

bindForm("android-test", async (data, form) => {
  await api("/android-test/send", "POST", {code: data.get("code")});
  form.reset();
  byId("android-result").textContent = "Test gesendet. Prüfe die Benachrichtigungen auf dem Zielhandy.";
}, (message = "") => { byId("android-result").textContent = message; });
