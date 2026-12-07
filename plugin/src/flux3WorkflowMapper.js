(function () {
  const MODEL = "flux3-image-klein-int8-convrot.safetensors";
  const ENCODER = "qwen3vl_4b_int8_convrot.safetensors";
  const VAE = "flux3-klein-bfl-vae.safetensors";
  const OUTPUT = "11";
  const REQUIRED_NODES = [
    "UNETLoader", "CLIPLoader", "VAELoader", "LoadImage", "ImageScale", "CLIPTextEncode",
    "ConditioningZeroOut", "ReferenceMultiLatent", "KSampler", "VAEDecode", "SaveImageAdvanced"
  ];

  function options(info, node, field) {
    const spec = info[node]?.input?.required?.[field];
    return spec && (Array.isArray(spec[0]) ? spec[0] : spec[1]?.options);
  }

  function validateRequirements(info, hasReferences = false, warmup = false) {
    const nodes = [...REQUIRED_NODES];
    if (hasReferences) nodes.push("ImageScaleToTotalPixels");
    if (warmup) nodes.push("EmptyImage", "PreviewImage");
    const missing = nodes.filter((name) => !info?.[name]);
    if (missing.length || !(options(info, "CLIPLoader", "type") || []).includes("flux3")) {
      throw new Error(`FLUX 3 requires ComfyUI with FLUX 3 support. Missing: ${missing.join(", ") || "CLIPLoader type flux3"}.`);
    }
    const paths = [
      ["UNETLoader", "unet_name", MODEL, "diffusion_models"],
      ["CLIPLoader", "clip_name", ENCODER, "text_encoders"],
      ["VAELoader", "vae_name", VAE, "vae"]
    ].filter(([node, field, file]) => !(options(info, node, field) || []).includes(file));
    if (paths.length) {
      throw new Error(`FLUX 3 weights not found: ${paths.map(([, , file, folder]) => `models/${folder}/${file}`).join(", ")}.`);
    }
  }

  function targetSize(width, height, megapixels) {
    if (![width, height].every((side) => Number.isFinite(side) && side > 0)) {
      throw new Error("FLUX 3 requires non-empty crop dimensions.");
    }
    const size = globalThis.Flux2ImageSizing.computeCappedTargetSize(width, height, megapixels, 16);
    return { width: size.targetWidth, height: size.targetHeight };
  }

  function patchWorkflow({ imageName, referenceImageNames, prompt, megapixels, width, height, seed, steps: requestedSteps, warmup }) {
    if (!imageName) throw new Error("No Photoshop region was uploaded for FLUX 3.");
    const target = warmup ? { width: 256, height: 256 } : targetSize(width, height, megapixels);
    const noiseSeed = globalThis.LocalEditSeed.normalizeSeed(seed);
    const steps = globalThis.FluxLocalEditSettings.normalizeSteps("flux3", requestedSteps);
    const node = (class_type, inputs) => ({ class_type, inputs });
    const graph = {
      "1": node("UNETLoader", { unet_name: MODEL, weight_dtype: "default" }),
      "2": node("CLIPLoader", { clip_name: ENCODER, type: "flux3", device: "default" }),
      "3": node("VAELoader", { vae_name: VAE }),
      "4": node("LoadImage", { image: imageName }),
      "5": node("ImageScale", { image: ["4", 0], upscale_method: "lanczos", ...target, crop: "disabled" }),
      "6": node("CLIPTextEncode", { clip: ["2", 0], text: String(prompt ?? "") }),
      "7": node("ConditioningZeroOut", { conditioning: ["6", 0] }),
      "8": node("ReferenceMultiLatent", {
        positive: ["6", 0], negative: ["7", 0], vae: ["3", 0],
        resolution: "keep resolution", "images.image0": ["5", 0]
      }),
      "9": node("KSampler", {
        model: ["1", 0], positive: ["8", 0], negative: ["8", 1], latent_image: ["8", 2],
        seed: noiseSeed, steps, cfg: 1, sampler_name: "euler", scheduler: "simple", denoise: 1
      }),
      "10": node("VAEDecode", { samples: ["9", 0], vae: ["3", 0] }),
      [OUTPUT]: node("SaveImageAdvanced", {
        images: ["10", 0], filename_prefix: "Local_Edit_FLUX3", format: "png",
        "format.bit_depth": "8-bit", "format.input_color_space": "sRGB", "format.channels": "RGB (3 channels)"
      })
    };
    // Ref 0 sets the output latent dimensions; extra references only guide appearance.
    globalThis.LocalEditReferences.list(referenceImageNames).forEach((name, index) => {
      const input = String(12 + index * 2);
      const scaled = String(13 + index * 2);
      graph[input] = node("LoadImage", { image: name });
      graph[scaled] = node("ImageScaleToTotalPixels", {
        image: [input, 0], upscale_method: "lanczos", megapixels: 1, resolution_steps: 1
      });
      graph["8"].inputs[`images.image${index + 1}`] = [scaled, 0];
    });
    return { prompt: graph, outputNodeId: OUTPUT, seed: noiseSeed, steps, ...target };
  }

  globalThis.FluxLocalEditFlux3WorkflowMapper = { patchWorkflow, targetSize, validateRequirements };
})();
