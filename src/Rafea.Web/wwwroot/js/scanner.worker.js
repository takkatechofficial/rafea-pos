// Web Worker for barcode decoding using zxing-wasm (Section 5)
// Loads zxing-wasm reader once and reuses it across frames so UI never freezes.
let readerReady = false;
let readBarcodes = null;
let loadingPromise = null;

async function ensureZXing() {
  if (readerReady) return true;
  if (!loadingPromise) {
    loadingPromise = (async () => {
      try {
        const mod = await import('https://cdn.jsdelivr.net/npm/zxing-wasm@2.1.2/dist/es/reader/index.js');
        readBarcodes = mod.readBarcodesFromImageData || mod.readBarcodes;
        readerReady = typeof readBarcodes === 'function';
      } catch (err) {
        readerReady = false;
      }
      return readerReady;
    })();
  }
  return loadingPromise;
}

self.onmessage = async (event) => {
  const { id, imageData } = event.data || {};
  if (!imageData) {
    self.postMessage({ id, ok: false, value: null });
    return;
  }

  const ready = await ensureZXing();
  if (!ready) {
    self.postMessage({ id, ok: false, unavailable: true, value: null });
    return;
  }

  try {
    // Explicit formats per Section 5 (no tryHarder on all formats)
    const results = await readBarcodes(imageData, {
      formats: ['EAN-13', 'EAN-8', 'UPC-A', 'Code128', 'Code39', 'ITF', 'QRCode'],
      maxNumberOfSymbols: 1,
      tryHarder: false
    });
    if (results && results.length > 0 && results[0].text) {
      self.postMessage({
        id,
        ok: true,
        value: results[0].text,
        format: results[0].format || 'UNKNOWN'
      });
    } else {
      self.postMessage({ id, ok: true, value: null });
    }
  } catch (e) {
    self.postMessage({ id, ok: false, value: null });
  }
};
