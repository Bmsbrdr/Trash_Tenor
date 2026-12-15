const test = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const fs = require("node:fs");
const path = require("node:path");
const source = fs.readFileSync(path.join(__dirname,"../TrashTenor.Api/wwwroot/push.js"),"utf8");

function browser(permission, subscription, supported=true) {
  const elements = {}, requests = [];
  const byId = id => elements[id] ??= {append(){},replaceChildren(){}};
  const config = {active:true,personId:1,publicKey:"AQ",early:false,late:true,chats:true,confirmations:false};
  const context = {
    byId,me:{id:1,name:"T"},setTimeout,clearTimeout,atob,TextEncoder,
    crypto:require("node:crypto").webcrypto,node(){},
    window:supported ? {Notification:{},PushManager:{}} : {},
    Notification:{permission},
    navigator:{serviceWorker:{register:async()=>{},ready:Promise.resolve({pushManager:{getSubscription:subscription}})}},
    api:async (url,method="GET",input) => {
      requests.push(method);
      if (url === "/push/preferences") config[input.field]=input.enabled;
      return {...config};
    },
  };
  vm.runInNewContext(source,vm.createContext(context));
  return {context,byId,requests,config};
}

for (const [label,permission,sub,supported] of [
  ["missing","granted",async()=>null,true],
  ["denied","denied",async()=>null,true],
  ["permission reset","default",async()=>null,true],
  ["unsupported","default",async()=>null,false],
  ["transient error","granted",async()=>{throw Error("offline")},true],
  ["different endpoint","granted",async()=>({endpoint:"https://example.org/1"}),true]
]) {
  test("Reload preserves preferences and server subscription: "+label,async()=>{
    const {context,byId,requests}=browser(permission,sub,supported);
    await context.loadPush();
    assert.deepEqual(requests,["GET"]);
    assert.equal(byId("push-options").hidden,false);
    assert.equal(byId("early").checked,false);
    assert.equal(byId("chats").checked,true);
    assert.equal(byId("test-push").hidden,true);
    byId("late").checked=false;
    await byId("late").onchange();
    await context.loadPush();
    assert.equal(byId("late").checked,false);
    assert.deepEqual(requests,["GET","PUT","GET"]);
  });
}

test("Matching subscriptions enable test push",async()=>{
  const endpoint="https://example.org/push";
  const {context,byId,config}=browser("granted",async()=>({endpoint}));
  config.endpointHash=require("node:crypto").createHash("sha256").update(endpoint).digest("hex");
  await context.loadPush();
  assert.equal(byId("test-push").hidden,false);
  assert.equal(byId("enable-push").hidden,true);
});
