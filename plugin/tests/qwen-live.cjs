// Opt-in integration test. Submits two jobs to an idle local ComfyUI.
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const [sourcePath, referencePath, secondReferencePath] = process.argv.slice(2);
const base = "http://127.0.0.1:8188";
const pluginRoot = path.resolve(__dirname, "..");
const entry = (file) => ({ getEntry: (name) => entry(path.join(file, name)), read: () => fs.readFileSync(file, "utf8") });
const context = vm.createContext({ require: (name) => name === "uxp"
  ? { storage: { localFileSystem: { getPluginFolder: () => entry(pluginRoot) } } } : require(name) });
for (const file of ["imageSizing.js", "seed.js", "qwenWorkflowMapper.js"]) {
  vm.runInContext(fs.readFileSync(path.join(__dirname, "..", "src", file), "utf8"), context, { filename: file });
}
const mapper = context.FluxLocalEditQwenWorkflowMapper;

async function request(url, options) {
  const response = await fetch(base + url, { ...options, signal: AbortSignal.timeout(30000) });
  if (!response.ok) throw new Error(`${response.status}: ${await response.text()}`);
  return response;
}
async function upload(file, role) {
  const form = new FormData();
  form.append("image", new Blob([fs.readFileSync(file)], { type: "image/png" }), `qwen-integration-${role}-${Date.now()}.png`);
  form.append("overwrite", "false");
  const uploaded = await (await request("/upload/image", { method: "POST", body: form })).json();
  return uploaded.subfolder ? `${uploaded.subfolder}/${uploaded.name}` : uploaded.name;
}
async function render(imageName, referenceImageNames, width, height, megapixels) {
  const queue = await (await request("/queue")).json();
  assert(!(queue.queue_running.length || queue.queue_pending.length), "ComfyUI must be idle for the live test");
  const prompt = referenceImageNames.length === 2
    ? "Edit image 1: use the color of the dress in image 2 and the folds of the dress in image 3. Preserve the framing of image 1."
    : referenceImageNames.length
      ? "Change only the dancer's dress in <image1> to the dress color in <image2>; preserve the pose and framing of <image1>."
      : "Change only the dancer's dress to deep red; preserve pose and framing.";
  const patched = mapper.patchWorkflow({ imageName, referenceImageNames, megapixels, seed: 137,
    prompt: prompt.replace(/image ([123])/g, "<image$1>") });
  const target = mapper.targetSize(width, height, megapixels);
  const start = Date.now();
  const queued = await (await request("/prompt", {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ prompt: patched.prompt })
  })).json();
  while (Date.now() - start < 240000) {
    const history = await (await request(`/history/${queued.prompt_id}`)).json();
    const result = history[queued.prompt_id];
    if (!result) { await new Promise((resolve) => setTimeout(resolve, 1000)); continue; }
    assert(result.status.completed, JSON.stringify(result.status));
    const output = result.outputs[patched.outputNodeId].images[0];
    const bytes = Buffer.from(await (await request(`/view?${new URLSearchParams(output)}`)).arrayBuffer());
    const outputWidth = bytes.readUInt32BE(16), outputHeight = bytes.readUInt32BE(20);
    assert.equal(outputWidth, target.width);
    assert.equal(outputHeight, target.height);
    assert.equal(bytes[25], 2, "Output PNG must be RGB without alpha");
    console.log(JSON.stringify({ mode: "qwen", references: referenceImageNames.length, filename: output.filename,
      width: outputWidth, height: outputHeight, seconds: (Date.now() - start) / 1000 }));
    return;
  }
  throw new Error(`Timed out waiting for ${queued.prompt_id}; no job was interrupted`);
}

(async () => {
  assert(sourcePath && referencePath, "Usage: node tests/qwen-live.cjs <source.png> <reference.png>");
  mapper.validateRequirements(await (await request("/object_info")).json());
  const bytes = fs.readFileSync(sourcePath);
  const width = bytes.readUInt32BE(16), height = bytes.readUInt32BE(20);
  const source = await upload(sourcePath, "source"), reference = await upload(referencePath, "reference");
  if (secondReferencePath) {
    const second = await upload(secondReferencePath, "reference-2");
    await render(source, [reference, second], width, height, 1);
  } else {
    await render(source, [], width, height, 1);
    await render(source, [reference], width, height, 1.5);
  }
})().catch((error) => { console.error(error); process.exitCode = 1; });
