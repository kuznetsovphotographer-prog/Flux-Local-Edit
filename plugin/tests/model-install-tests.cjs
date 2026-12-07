const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const catalog = require("../../setup/windows/catalog.json");

const runtime = path.join(__dirname, "../src");
const ui = { modelInstallWrap: { hidden: true, classList: { toggle() {} } }, modelInstallBtn: {} };
const document = { getElementById: (id) => ui[id], addEventListener() {} };
const opened = [];
const pluginFolder = { getEntry: async (entry) => {
  assert.equal(entry, "scripts");
  return { getEntry: async (launcher) => ({ nativePath: `C:/LocalEdit/plugin/scripts/${launcher}` }) };
} };
const storage = { localFileSystem: { getPluginFolder: async () => pluginFolder } };
const shell = { openPath: async (file, description) => { opened.push([file, description]); return ""; } };
const sandbox = vm.createContext({ document, setTimeout, clearTimeout, require: () => ({ storage, shell }) });
for (const name of ["settings", "modelInstall"]) {
  vm.runInContext(fs.readFileSync(path.join(runtime, name + ".js"), "utf8"), sandbox);
}
const main = fs.readFileSync(path.join(runtime, "main.js"), "utf8");
vm.runInContext(main.replace(/\}\)\(\);\s*$/, `
  globalThis.testPanel = {
    configure(monitor) { modelInstallMonitor = monitor; },
    activate(mode) { activeMode = mode; updateModelInstallUi(); },
    busy(value) { isGenerating = value; updateModelInstallUi(); },
    refreshModelInstall,
    handleModelInstall
  };
})();`), sandbox);

async function test() {
  const feature = sandbox.LocalEditModelInstall;
  assert.deepEqual(Object.keys(feature.WEIGHTS), ["qwen", "fill", "flux3"]);
  const lists = { UNETLoader: [], CLIPLoader: [], VAELoader: [] };
  const fields = { UNETLoader: "unet_name", CLIPLoader: "clip_name", VAELoader: "vae_name" };
  for (const model of catalog.models.filter((m) => m.panel === "Local Edit")) {
    assert.equal(JSON.stringify(feature.WEIGHTS[model.id].map((item) => item[2]).sort()),
      JSON.stringify(model.files.map((file) => file.name).sort()));
    for (const [loader, , name] of feature.WEIGHTS[model.id]) lists[loader].push(name);
  }
  const fillModel = "flux1-fill-dev-fp8.safetensors";
  const flux3Vae = "flux3-klein-bfl-vae.safetensors";
  const panel = sandbox.testPanel;
  let connected = false;
  let malformedCLIP = false;
  let missing = new Set([fillModel, flux3Vae]);
  let calls = 0;
  const monitor = feature.createMonitor(async (url) => {
    calls++;
    assert.match(url, /^http:\/\/127\.0\.0\.1:8188\/object_info\//);
    if (!connected) throw new Error("ComfyUI offline");
    const node = url.split("/").pop();
    const files = lists[node].filter((name) => !missing.has(name));
    const spec = node === "CLIPLoader" ? malformedCLIP ? ["COMBO"] : ["COMBO", { options: files }] : [files];
    return { ok: true, json: async () => ({ [node]: { input: { required: { [fields[node]]: spec } } } }) };
  }, "http://127.0.0.1:8188");
  panel.configure(monitor);
  panel.activate("fill");
  assert(ui.modelInstallWrap.hidden);
  await panel.refreshModelInstall();
  assert(ui.modelInstallWrap.hidden, "An offline engine doesn't prove missing weights");
  connected = true;
  calls = 0;
  await Promise.all([panel.refreshModelInstall(), panel.refreshModelInstall()]);
  assert.equal(calls, 3, "Overlapping checks must reuse the same three requests");
  assert(!ui.modelInstallWrap.hidden);
  assert(ui.modelInstallBtn.title.includes(fillModel));
  panel.activate("qwen");
  assert(ui.modelInstallWrap.hidden);
  assert.equal(monitor.lastKnown("qwen").state, "available");
  panel.activate("flux3");
  panel.busy(true);
  assert(ui.modelInstallBtn.disabled);
  await panel.handleModelInstall();
  assert.equal(opened.length, 0);
  panel.busy(false);
  await panel.handleModelInstall();
  assert.match(opened[0][0], /scripts\/install-model-flux3\.exe$/);
  assert.match(opened[0][1], /only the selected model/);
  missing.delete(flux3Vae);
  await panel.handleModelInstall();
  assert.equal(opened.length, 1, "Recheck before opening the installer");
  assert(ui.modelInstallWrap.hidden);
  panel.activate("fill");
  malformedCLIP = true;
  await panel.refreshModelInstall();
  assert(ui.modelInstallWrap.hidden, "Incomplete loader metadata isn't evidence of missing files");
  malformedCLIP = false;
  await panel.refreshModelInstall();
  assert(!ui.modelInstallWrap.hidden);
  await panel.handleModelInstall();
  assert.match(opened[1][0], /scripts\/install-model-fill\.exe$/);
  connected = false;
  await panel.refreshModelInstall();
  assert(ui.modelInstallWrap.hidden);
  assert.equal(monitor.lastKnown("flux3").state, "available");
  await assert.rejects(feature.openSelected("flux2", { storage, shell }), /Unknown/);
  await assert.rejects(feature.openSelected("qwen", { storage, shell: { openPath: async () => "Not allowed" } }), /Not allowed/);
  console.log("PASS missing-only button, connected and offline/default states, poll recovery, guarded launch, supported models, catalog consistency.");
}
test().catch((error) => { console.error(error); process.exitCode = 1; });
