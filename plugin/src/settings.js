(function () {
  const STORAGE_KEY = "fluxLocalEditSettings.v1";
  const LEGACY_EDIT_PROMPT = "Smooth the neck skin, remove folds and wrinkles, keep realistic texture, keep lighting and identity unchanged.";
  const STEP_PREFS = Object.freeze({ fill: "fillSteps", flux3: "flux3Steps" });

  const DEFAULTS = {
    activeMode: "qwen",
    comfyUrl: "http://127.0.0.1:8188",
    megapixels: 1,
    roundingMultiple: 16,
    editPrompt: "",
    fillPrompt: "",
    qwenPrompt: "",
    flux3Prompt: "",
    fillSteps: 16,
    flux3Steps: 8
  };

  function normalizeMode(value) {
    if (value === "edit") return "flux3";
    return value === "fill" || value === "qwen" || value === "flux3" ? value : DEFAULTS.activeMode;
  }

  function normalizeSteps(mode, value) {
    if (!Object.prototype.hasOwnProperty.call(STEP_PREFS, mode)) return undefined;
    if (value === 8 || value === "8") return 8;
    if (value === 16 || value === "16") return 16;
    return DEFAULTS[STEP_PREFS[mode]];
  }

  function normalize(settings) {
    const merged = { ...DEFAULTS, ...(settings || {}) };
    return {
      activeMode: normalizeMode(merged.activeMode),
      comfyUrl: DEFAULTS.comfyUrl,
      megapixels: merged.megapixels,
      roundingMultiple: DEFAULTS.roundingMultiple,
      editPrompt: String(merged.editPrompt ?? ""),
      fillPrompt: String(merged.fillPrompt == null ? "" : merged.fillPrompt),
      qwenPrompt: String(merged.qwenPrompt == null ? "" : merged.qwenPrompt),
      flux3Prompt: String(merged.flux3Prompt ?? ""),
      fillSteps: normalizeSteps("fill", merged.fillSteps),
      flux3Steps: normalizeSteps("flux3", merged.flux3Steps)
    };
  }

  function loadSettings() {
    try {
      const raw = localStorage.getItem(STORAGE_KEY);
      if (!raw) {
        return normalize(DEFAULTS);
      }
      const stored = JSON.parse(raw);
      // Old panels could save their built-in example as if it were user input.
      if (stored?.promptDefaultsRemoved !== true && stored?.editPrompt === LEGACY_EDIT_PROMPT) stored.editPrompt = "";
      return normalize(stored);
    } catch (error) {
      return normalize(DEFAULTS);
    }
  }

  function saveSettings(settings) {
    // Retain the old editPrompt for rollback, without using it in another model.
    const next = normalize({ ...loadSettings(), ...settings });
    localStorage.setItem(STORAGE_KEY, JSON.stringify({ ...next, promptDefaultsRemoved: true }));
    return next;
  }

  globalThis.FluxLocalEditSettings = {
    DEFAULTS,
    STORAGE_KEY,
    STEP_PREFS,
    loadSettings,
    normalize,
    normalizeMode,
    normalizeSteps,
    saveSettings
  };
})();
