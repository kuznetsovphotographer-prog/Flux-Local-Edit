(function () {
  async function run(context) {
    const { settings, prepared, logger, cancelToken: token } = context;
    if (!prepared?.file || !prepared.session) {
      throw new Error("FLUX 3 requires a prepared Photoshop region.");
    }
    const check = () => context.throwIfCancelled(token);
    const stage = context.setStage || (() => {});
    const mapper = globalThis.FluxLocalEditFlux3WorkflowMapper;
    const references = globalThis.LocalEditReferences;
    const referenceFiles = references.list(context.referenceFiles ?? context.referenceFile);
    const client = new globalThis.Flux2ComfyClient.ComfyClient(settings.comfyUrl, logger);
    const cache = context.referenceCache || {};
    context.setClient(client);
    check();
    context.updateSelectionHint(prepared.session, settings, "flux3");

    if (!cache.flux3Validated) {
      stage("Check FLUX 3 nodes and weights");
      const info = await client.getObjectInfo();
      check();
      mapper.validateRequirements(info, referenceFiles.length > 0);
      cache.flux3Validated = true;
    }

    stage("Upload FLUX 3 region");
    const { imageName } = await client.uploadImage(prepared.file, "flux3-context");
    check();
    if (referenceFiles.length) stage("Upload FLUX 3 references");
    const referenceImageNames = await references.upload(context, client, referenceFiles, "flux3-reference");
    const patched = mapper.patchWorkflow({
      imageName, referenceImageNames, prompt: settings.prompt, megapixels: settings.megapixels,
      width: prepared.session.width, height: prepared.session.height, seed: settings.seed, steps: settings.steps
    });
    if (context.shouldRecordAction) {
      await context.recordAction(settings, patched.seed, "flux3");
      if (referenceFiles.length) logger.warn("References are session-only and are not stored in Photoshop Actions.");
    }
    check();
    stage(`Generate FLUX 3 result (${patched.steps} steps)`);
    logger.info(`FLUX 3: ${patched.width} × ${patched.height}, ${patched.steps} steps.`);
    let result;
    try {
      result = await client.runPrompt(patched.prompt, patched.outputNodeId, context.onProgress, {
        cancelToken: token, onPromptQueued: context.setPromptId
      });
    } catch (error) {
      if (/out.of.memory|not enough (?:gpu |cuda |video )?memory|\bOutOfMemoryError\b/i.test(error?.message || "")) {
        const failure = new Error(`FLUX 3 ran out of memory at ${patched.width} × ${patched.height}. Try fewer MP, fewer references, or Free VRAM. ${error.message}`);
        failure.cause = error;
        throw failure;
      }
      throw error;
    }
    check();
    stage("Download FLUX 3 result");
    const downloaded = await client.downloadImage(result.image);
    let placed = false;
    try {
      check();
      stage("Place and group FLUX 3 result");
      await globalThis.FluxLocalEditFillPhotoshop.placeFlux3Result(downloaded.file, prepared.session, logger, check);
      placed = true;
      try { context.setPreview(downloaded); }
      catch (error) { logger.warn(`Layer placed; preview unavailable: ${error.message}`); }
      return { mode: "flux3", seed: patched.seed };
    } finally {
      if (!placed && downloaded.objectUrl) URL.revokeObjectURL(downloaded.objectUrl);
      const file = downloaded.file;
      if (file && typeof file.delete === "function") {
        await Promise.resolve().then(() => file.delete()).catch((error) => logger.warn(error.message));
      }
    }
  }

  globalThis.FluxLocalEditFlux3Adapter = { run };
})();
