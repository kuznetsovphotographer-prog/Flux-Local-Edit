(function () {
  function normalizeSeed(value) {
    const raw = String(value == null ? "" : value).trim().toLowerCase();
    if (!raw || raw === "random") {
      return Math.floor(Math.random() * Number.MAX_SAFE_INTEGER);
    }
    const parsed = Number(raw);
    if (!Number.isFinite(parsed) || parsed < 0) {
      throw new Error("Seed must be a positive number or the word random.");
    }
    return Math.floor(Math.min(parsed, Number.MAX_SAFE_INTEGER));
  }

  globalThis.LocalEditSeed = { normalizeSeed };
})();
