const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const sources = path.join(__dirname, "..", "src");
const plain = (object) => JSON.parse(JSON.stringify(object));
let saved = null;
const context = vm.createContext({
  console,
  require(name) { assert.equal(name, "uxp"); return { storage: { localFileSystem: {} } }; },
  localStorage: { getItem: () => saved, setItem: (_key, value) => { saved = value; } }
});
function load(sandbox, file, exposeForTest = "") {
  let code = fs.readFileSync(path.join(sources, file), "utf8");
  if (exposeForTest) code = code.replace(/\}\)\(\);\s*$/, `${exposeForTest}\n})();`);
  vm.runInContext(code, sandbox, { filename: file });
}
for (const file of ["settings.js", "imageSizing.js", "references.js", "seed.js", "flux3WorkflowMapper.js"]) load(context, file);
const mapper = context.FluxLocalEditFlux3WorkflowMapper;
const settings = context.FluxLocalEditSettings;

function workflowTests() {
  const common = { imageName: "crop.png", width: 1200, height: 500, megapixels: 4, seed: 41, prompt: " use <ref_image_1>\n" };
  const normal = mapper.patchWorkflow(common);
  assert.equal(normal.prompt["9"].inputs.steps, 8);
  const slow = plain(mapper.patchWorkflow({ ...common, steps: 16 }));
  assert.equal(slow.prompt["9"].inputs.steps, 16);
  slow.steps = slow.prompt["9"].inputs.steps = 8;
  assert.deepEqual(slow, plain(normal), "Changing steps must only affect the sampler");
  assert.equal(mapper.patchWorkflow({ ...common, steps: 25 }).steps, 8);
  assert.equal(normal.prompt["6"].inputs.text, common.prompt);
  assert.equal(mapper.patchWorkflow({ ...common, prompt: "" }).prompt["6"].inputs.text, "");
  assert.equal(mapper.patchWorkflow({ ...common, prompt: "  " }).prompt["6"].inputs.text, "  ");
  assert.equal(mapper.patchWorkflow({ ...common, prompt: undefined }).prompt["6"].inputs.text, "");
  assert.equal(normal.prompt["9"].inputs.seed, 41);
  assert.equal(normal.prompt["9"].inputs.denoise, 1);
  assert.equal(normal.prompt["2"].inputs.type, "flux3");
  assert.equal(normal.prompt["3"].inputs.vae_name, "flux3-klein-bfl-vae.safetensors");
  assert.equal(normal.prompt[normal.outputNodeId].inputs["format.channels"], "RGB (3 channels)");
  assert(!Object.values(normal.prompt).some((node) => /TextGenerate|PromptUpsampl/i.test(node.class_type)));
  assert.equal(normal.steps, 8);
  assert.equal(normal.width % 16 + normal.height % 16, 0);
  assert(normal.width * normal.height <= 4e6);
  const tall = mapper.targetSize(common.height, common.width, 1);
  assert(tall.height > tall.width && tall.height % 16 === 0);
  assert(!normal.prompt["8"].inputs["images.image1"]);
  const pair = mapper.patchWorkflow({ ...common, referenceImageNames: ["a.png", "b.png", "extra.png"] });
  assert.deepEqual(plain(pair.prompt["8"].inputs["images.image0"]), ["5", 0]);
  assert.deepEqual(plain(pair.prompt["8"].inputs["images.image1"]), ["13", 0]);
  assert.deepEqual(plain(pair.prompt["8"].inputs["images.image2"]), ["15", 0]);
  assert.deepEqual(plain(pair.prompt["9"].inputs.latent_image), ["8", 2]);
  assert.equal(pair.prompt["12"].inputs.image, "a.png");
  assert.equal(pair.prompt["14"].inputs.image, "b.png");
  assert(!pair.prompt["8"].inputs["images.image3"]);
  const info = Object.fromEntries(Object.values(pair.prompt).map(({ class_type }) => [class_type, { input: { required: {} } }]));
  for (const [id, key] of [["1", "unet_name"], ["2", "clip_name"], ["2", "type"], ["3", "vae_name"]]) {
    const node = pair.prompt[id];
    info[node.class_type].input.required[key] = [[node.inputs[key]]];
  }
  assert.doesNotThrow(() => mapper.validateRequirements(info, true));
  info.VAELoader.input.required.vae_name = [["flux2-vae.safetensors"]];
  assert.throws(() => mapper.validateRequirements(info), /flux3-klein-bfl-vae/);
  delete info.ReferenceMultiLatent;
  assert.throws(() => mapper.validateRequirements(info), /ReferenceMultiLatent/);
  settings.saveSettings({ activeMode: "flux3", flux3Steps: 16, fillSteps: "8", flux3Prompt: "distinct", qwenPrompt: "unchanged" });
  const restored = settings.loadSettings();
  assert.equal(restored.activeMode, "flux3");
  assert.equal(restored.flux3Steps, 16);
  assert.equal(restored.fillSteps, 8);
  assert.equal(restored.flux3Prompt, "distinct");
  assert.equal(restored.qwenPrompt, "unchanged");
  console.log("PASS FLUX 3 8/16 steps, separate preferences, verbatim/empty prompts, RGB, 1–4 MP, references and preflight");
}

async function actions() {
  const recorded = [], calls = [], storage = {};
  const adapter = { run() {} };
  const log = { clear() {}, info() {}, warn() {}, error() {} };
  const sandbox = vm.createContext({
    console, document: { addEventListener() {}, getElementById: () => null },
    require(name) {
      if (name === "uxp") return { storage };
      if (name === "photoshop") return { action: { recordAction: (...args) => { recorded.push(args); } } };
      throw Error(name);
    },
    Flux2Logger: { createLogger: () => log },
    LocalEditComfyEngine: { ensureReady: async () => {} },
    FluxLocalEditFlux3Adapter: adapter,
    FluxLocalEditFillAdapter: { run() {} },
    FluxLocalEditQwenAdapter: { run() {} },
    FluxLocalEditBatchRunner: { async run(ctx, received, mode) {
      calls.push({ settings: plain(ctx.settings), received, mode });
      if (ctx.shouldRecordAction) await ctx.recordAction(ctx.settings, 71, mode);
      return { completed: 1, total: 1 };
    } }
  });
  load(sandbox, "settings.js");
  load(sandbox, "main.js", "globalThis.testGenerate = runGenerate;");
  await sandbox.testGenerate({ mode: "flux3", recordAction: true, settings: { prompt: "keep", flux3Steps: 16 } });
  assert.equal(recorded.length, 1);
  assert.equal(recorded[0][0].methodName, "fluxLocalEditGenerateFlux3ActionHandler");
  assert.equal(recorded[0][1].flux3Steps, 16);
  assert.equal(recorded[0][1].seed, 71);
  const played = await sandbox.fluxLocalEditGenerateFlux3ActionHandler(null, { ...recorded[0][1], flux3Steps: 16 });
  assert.equal(played.flux3Steps, 16);
  assert.equal(calls[1].settings.steps, 16);
  assert.equal(calls[1].settings.prompt, "keep");
  assert.equal(calls[1].settings.seed, 71);
  assert.equal(calls[1].received, adapter);
  assert.equal(calls[1].mode, "flux3");
  assert.equal(recorded.length, 1, "Playback must not recursively record");
  assert.equal((await sandbox.fluxLocalEditGenerateFlux3ActionHandler(null, { prompt: "" })).flux3Steps, 8);
  assert.equal((await sandbox.fluxLocalEditGenerateFillActionHandler(null, {})).fillSteps, 16);
  await sandbox.testGenerate({ mode: "fill", recordAction: true, settings: { prompt: "fill", fillSteps: 8 } });
  assert.equal(recorded[1][1].fillSteps, 8);
  assert.equal((await sandbox.fluxLocalEditGenerateFillActionHandler(null, recorded[1][1])).fillSteps, 8);
  assert.equal(calls.at(-1).settings.steps, 8);
  const qwen = await sandbox.fluxLocalEditGenerateQwenActionHandler(null, { flux3Steps: 8 });
  assert(!Object.hasOwn(qwen, "flux3Steps"));
  assert(!Object.hasOwn(calls.at(-1).settings, "flux3Steps"));
  assert(!Object.hasOwn(calls.at(-1).settings, "steps"));
  const callsBeforeRemovedAction = calls.length;
  await assert.rejects(() => sandbox.fluxLocalEditGenerateEditActionHandler(), /FLUX\.2 Klein was removed/);
  assert.equal(calls.length, callsBeforeRemovedAction, "Removed FLUX.2 Action must not run another model");
  console.log("PASS Photoshop Action record/playback and old Action compatibility (mock host)");
}

function stepsMenu() {
  const element = (right) => ({
    hidden: true, attributes: {}, style: {}, textContent: "",
    classList: { toggle() {}, remove() {} },
    setAttribute(key, value) { this.attributes[key] = value; },
    getBoundingClientRect: () => ({ right, top: 10, bottom: 75 })
  });
  const ui = Object.fromEntries(["stepsControl", "stepsMenu", "mpMenu", "modeMenu", "stepsReadoutValue",
    "promptMenuBackdrop", "modeMenuButton"].map((id) => [id, element(0)]));
  ui.stepsReadout = element(210);
  ui.targetReadout = element(285);
  ui.promptInput = { ...element(0), hidden: false, value: "Only this text" };
  const document = {
    getElementById: (id) => ui[id],
    querySelector: () => element(320),
    querySelectorAll: () => [],
    addEventListener() {}
  };
  const sandbox = vm.createContext({ document, require: () => ({ storage: {} }),
    localStorage: { setItem() {} } });
  load(sandbox, "settings.js");
  load(sandbox, "main.js", `globalThis.testing = { toggleNumberMenu, chooseSteps,
    mode(next) { activeMode = next; updateStepsUi(); } };`);
  const test = sandbox.testing;
  test.mode("qwen");
  assert(ui.stepsControl.hidden);
  test.toggleNumberMenu("steps");
  assert(ui.stepsMenu.hidden);
  test.mode("fill");
  assert(!ui.stepsControl.hidden);
  assert.equal(ui.stepsReadoutValue.textContent, "16");
  test.toggleNumberMenu("steps");
  assert(!ui.stepsMenu.hidden);
  assert.equal(ui.stepsMenu.style.right, "110px");
  assert.equal(ui.promptMenuBackdrop.textContent, "Only this text");
  test.toggleNumberMenu("mp");
  assert(ui.stepsMenu.hidden && !ui.mpMenu.hidden);
  test.toggleNumberMenu("steps");
  assert(ui.mpMenu.hidden && !ui.stepsMenu.hidden);
  test.chooseSteps("8");
  assert(ui.stepsMenu.hidden);
  assert.equal(ui.promptMenuBackdrop.textContent, "");
  assert.equal(ui.stepsReadoutValue.textContent, "8");
  test.mode("flux3");
  test.chooseSteps("16");
  test.mode("fill");
  assert.equal(ui.stepsReadoutValue.textContent, "8");
  test.mode("flux3");
  assert.equal(ui.stepsReadoutValue.textContent, "16");
  test.mode("qwen");
  assert(ui.stepsControl.hidden);
  console.log("PASS Steps visibility, positioning, menu switching and independent choices (mock panel)");
}

(async () => { workflowTests(); await actions(); stepsMenu(); })().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
