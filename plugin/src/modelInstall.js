(function () {
  const WEIGHTS = {
    qwen: [
      ["UNETLoader", "unet_name", "qwen_image_2.1_turbo_int8_convrot.safetensors"],
      ["CLIPLoader", "clip_name", "qwen3vl_8b_int8_convrot.safetensors"],
      ["VAELoader", "vae_name", "qwen_image_2.1_vae_bf16.safetensors"]
    ],
    fill: [
      ["UNETLoader", "unet_name", "flux1-fill-dev-fp8.safetensors"],
      ["CLIPLoader", "clip_name", "t5xxl_fp8_e4m3fn.safetensors"],
      ["CLIPLoader", "clip_name", "clip_l.safetensors"],
      ["VAELoader", "vae_name", "ae.safetensors"]
    ],
    flux3: [
      ["UNETLoader", "unet_name", "flux3-image-klein-int8-convrot.safetensors"],
      ["CLIPLoader", "clip_name", "qwen3vl_4b_int8_convrot.safetensors"],
      ["VAELoader", "vae_name", "flux3-klein-bfl-vae.safetensors"]
    ]
  };
  const LAUNCHERS = {
    qwen: "install-model-qwen.exe",
    fill: "install-model-fill.exe",
    flux3: "install-model-flux3.exe"
  };

  function lookup(info, node, field) {
    const spec = info?.[node]?.input?.required?.[field];
    const list = Array.isArray(spec?.[0]) ? spec[0] : spec?.[1]?.options;
    return Array.isArray(list) && list.every((entry) => typeof entry === "string") ? list : null;
  }

  function inspect(info, mode) {
    if (!Object.prototype.hasOwnProperty.call(WEIGHTS, mode)) return { state: "unknown", missing: [] };
    const missing = [];
    for (const [node, field, name] of WEIGHTS[mode]) {
      const list = lookup(info, node, field);
      if (list === null) return { state: "unknown", missing: [] };
      if (!list.includes(name)) missing.push(name);
    }
    return { state: missing.length ? "missing" : "available", missing };
  }

  function createMonitor(request, baseUrl, timeoutMs = 2800) {
    let inFlight;
    let info = null;
    const lastKnown = {};
    async function fetchLoaders() {
      let timer;
      try {
        const nodes = ["UNETLoader", "CLIPLoader", "VAELoader"];
        const result = await Promise.race([
          Promise.all(nodes.map(async (node) => {
            const res = await request(`${baseUrl}/object_info/${node}`);
            if (!res?.ok) throw new Error("ComfyUI loader list unavailable.");
            const data = await res.json();
            if (!data?.[node]) throw new Error("Unexpected ComfyUI loader response.");
            return data[node];
          })),
          new Promise((_, reject) => { timer = setTimeout(() => reject(new Error("ComfyUI not ready.")), timeoutMs); })
        ]);
        info = Object.fromEntries(nodes.map((node, index) => [node, result[index]]));
        for (const mode of Object.keys(WEIGHTS)) {
          const state = inspect(info, mode);
          if (state.state !== "unknown") lastKnown[mode] = state;
        }
      } catch (_) {
        info = null;
      } finally {
        clearTimeout(timer);
      }
    }
    return {
      status: (mode) => inspect(info, mode),
      lastKnown: (mode) => lastKnown[mode] || { state: "unknown", missing: [] },
      refresh() {
        if (!inFlight) inFlight = fetchLoaders().finally(() => { inFlight = null; });
        return inFlight;
      }
    };
  }

  async function openSelected(mode, { shell, storage }) {
    if (!Object.prototype.hasOwnProperty.call(LAUNCHERS, mode)) throw new Error("Unknown Local Edit model.");
    if (!shell || typeof shell.openPath !== "function") throw new Error("Open LocalEditSetup.exe manually.");
    let entry;
    try {
      const root = await storage.localFileSystem.getPluginFolder();
      const scripts = await root.getEntry("scripts");
      entry = await scripts.getEntry(LAUNCHERS[mode]);
    } catch (_) {
      throw new Error("Model launcher not found. Open the updated LocalEditSetup.exe manually.");
    }
    if (!entry?.nativePath) throw new Error("Model launcher does not have a Windows file path.");
    const result = await shell.openPath(entry.nativePath, "Open Local Edit Setup to download only the selected model. No panels or ComfyUI copies will be installed.");
    if (result) throw new Error(result);
  }
  globalThis.LocalEditModelInstall = { WEIGHTS, inspect, createMonitor, openSelected };
})();
