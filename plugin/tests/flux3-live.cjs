// Opt-in GPU smoke test for the actual Local Edit graph. Only submits to idle localhost.
const assert = require("node:assert/strict");
const crypto = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const { setTimeout: delay } = require("node:timers/promises");

const [widePath, tallPath, reference1, reference2, outputPath] = process.argv.slice(2);
const base = "http://127.0.0.1:8188";
const clientId = `local-edit-flux3-check-${crypto.randomUUID()}`;
const context = vm.createContext({ require(name) {
  assert.equal(name, "uxp");
  return { storage: { localFileSystem: {} } };
} });
for (const file of ["settings.js", "references.js", "imageSizing.js", "seed.js", "flux3WorkflowMapper.js"]) {
  vm.runInContext(fs.readFileSync(path.join(__dirname, "..", "src", file), "utf8"), context, { filename: file });
}
const mapper = context.FluxLocalEditFlux3WorkflowMapper;

async function api(url, options = {}) {
  const response = await fetch(base + url, { ...options, signal: AbortSignal.timeout(30000) });
  if (!response.ok) throw Error(`${response.status} ${await response.text()}`);
  return response;
}

async function idle() {
  const q = await (await api("/queue")).json();
  assert(!q.queue_running.length && !q.queue_pending.length, "ComfyUI is busy; no job submitted.");
}

function pngInfo(bytes) {
  assert(bytes.subarray(0, 8).equals(Buffer.from([137, 80, 78, 71, 13, 10, 26, 10])));
  return { width: bytes.readUInt32BE(16), height: bytes.readUInt32BE(20) };
}

function pixelStreamHash(bytes) {
  const hash = crypto.createHash("sha256");
  for (let offset = 8; offset + 12 <= bytes.length;) {
    const size = bytes.readUInt32BE(offset);
    if (bytes.toString("ascii", offset + 4, offset + 8) === "IDAT") hash.update(bytes.subarray(offset + 8, offset + 8 + size));
    offset += size + 12;
  }
  return hash.digest("hex");
}

async function upload(file, role) {
  const bytes = fs.readFileSync(file);
  const dimensions = pngInfo(bytes);
  const form = new FormData();
  form.append("image", new Blob([bytes], { type: "image/png" }), `flux3-smoke-${role}-${clientId.slice(-12)}.png`);
  const saved = await (await api("/upload/image", { method: "POST", body: form })).json();
  return { ...dimensions, imageName: saved.subfolder ? `${saved.subfolder}/${saved.name}` : saved.name };
}

const progress = new Map();
async function render(name, image, seed, megapixels, references = [], previewOnly = false, promptOverride, expectedSteps = 8) {
  await idle();
  const prompt = promptOverride ?? (references.length
    ? "Change the main subject in <ref_image_0> to wear the color from <ref_image_1> and the fabric texture from <ref_image_2>. Keep the framing, lighting, and background."
    : "Change the main subject's clothing to deep blue. Keep the framing, lighting, and background unchanged.");
  const { prompt: graph, outputNodeId, width, height, steps } = mapper.patchWorkflow({
    ...image, seed, megapixels, prompt, steps: expectedSteps, referenceImageNames: references.map((ref) => ref.imageName)
  });
  assert.equal(steps, expectedSteps);
  if (previewOnly) graph[outputNodeId] = { class_type: "PreviewImage", inputs: { images: graph[outputNodeId].inputs.images } };
  else graph[outputNodeId].inputs.filename_prefix = `Local_Edit_FLUX3_smoke/${name}`;
  const queued = await (await api("/prompt", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ prompt: graph, client_id: clientId })
  })).json();
  assert(queued.prompt_id, "ComfyUI did not return a prompt ID.");
  const start = Date.now();
  console.log(`Queued ${name}: ${width}×${height}, ${steps} steps; ${queued.prompt_id}`);
  while (Date.now() - start < 20 * 60 * 1000) {
    const response = await (await api(`/history/${queued.prompt_id}`)).json();
    const result = response[queued.prompt_id];
    if (!result) { await delay(1000); continue; }
    if (!result.status.completed) throw Error(`${name}: ${JSON.stringify(result.status.messages?.find(([type]) => type === "execution_error")?.[1]?.exception_message || result.status.status_str)}`);
    assert.equal(result.prompt[2]["9"].inputs.steps, expectedSteps, "ComfyUI used the selected step count");
    assert.equal(result.prompt[2]["6"].inputs.text, prompt, "Only the supplied prompt is sent to ComfyUI");
    if (previewOnly) return null;
    const saved = result.outputs[outputNodeId].images[0];
    const bytes = Buffer.from(await (await api(`/view?${new URLSearchParams(saved)}`)).arrayBuffer());
    assert.deepEqual(pngInfo(bytes), { width, height }, "Output dimensions must match the Photoshop crop, not the references");
    assert.equal(bytes[25], 2, "The placed PNG must be RGB without alpha");
    fs.writeFileSync(path.join(outputPath, `${name}.png`), bytes, { flag: "wx" });
    const startEvent = result.status.messages?.find(([type]) => type === "execution_start")?.[1]?.timestamp;
    const successEvent = result.status.messages?.find(([type]) => type === "execution_success")?.[1]?.timestamp;
    const seconds = Number.isFinite(startEvent) && Number.isFinite(successEvent) ? (successEvent - startEvent) / 1000 : (Date.now() - start) / 1000;
    const sampled = progress.get(queued.prompt_id);
    if (sampled) assert.equal(sampled.max, steps);
    const entry = { name, width, height, steps, megapixels, seconds, samplesReported: sampled?.max ?? null, seed, references: references.length, pixelHash: pixelStreamHash(bytes) };
    console.log(JSON.stringify(entry));
    return entry;
  }
  throw Error(`Timeout: ${queued.prompt_id}; no job was interrupted.`);
}

async function main() {
  assert(widePath && tallPath && reference1 && reference2 && outputPath,
    "Usage: node tests/flux3-live.cjs <wide.png> <portrait.png> <reference1.png> <reference2.png> <empty-report-folder>");
  await idle();
  const info = await (await api("/object_info")).json();
  mapper.validateRequirements(info, true);
  fs.mkdirSync(outputPath, { recursive: true });
  const ws = new WebSocket(`ws://127.0.0.1:8188/ws?clientId=${clientId}`);
  ws.addEventListener("error", () => {});
  ws.addEventListener("message", ({ data }) => {
    if (typeof data !== "string") return;
    const event = JSON.parse(data);
    if (event.type === "progress" && String(event.data.node) === "9") progress.set(event.data.prompt_id, event.data);
  });
  try {
    const wide = await upload(widePath, "wide"), tall = await upload(tallPath, "portrait");
    assert(wide.width > wide.height && tall.height > tall.width, "Fixtures must exercise landscape and portrait layouts.");
    const refs = [await upload(reference1, "ref1"), await upload(reference2, "ref2")];
    await render("preheat", wide, 136, 1, [], true);
    const report = [];
    const saveReport = () => fs.writeFileSync(path.join(outputPath, "timings.json"), JSON.stringify(report, null, 2) + "\n");
    report.push(await render("steps-8", wide, 137, 1));
    report.push(await render("steps-16", wide, 137, 1, [], false, undefined, 16));
    assert.notEqual(report[0].pixelHash, report[1].pixelHash);
    saveReport();
    report.push(await render("empty-prompt", wide, 138, 1, [], false, ""));
    saveReport();
    report.push(await render("portrait-4mp-two-references", tall, 137, 4, refs));
    saveReport();
  } finally {
    ws.close();
  }
}
main().catch((error) => { console.error(error); process.exitCode = 1; });
