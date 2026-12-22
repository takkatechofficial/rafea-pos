// Mobile Camera Barcode Scanner ES Module (Section 5)
// - Native BarcodeDetector fast-path (Chrome Android)
// - zxing-wasm inside Web Worker (iOS Safari + all browsers)
// - Frame resized to width 640px, 10-15 fps
// - Auto-stop after 60s idle, torch toggle, camera switch, visibilitychange resume
// - Duplicate cooldown 1.5s, 120ms beep + 40ms vibration

let stream = null;
let videoEl = null;
let canvasEl = null;
let ctx = null;
let worker = null;
let nativeDetector = null;
let dotNetRef = null;
let timerId = null;
let idleTimerId = null;
let facingMode = 'environment';
let torchOn = false;
let muted = false;
let busy = false;
let lastCode = '';
let lastScanAt = 0;
let workerReqId = 0;
let active = false;
let audioCtx = null;

const FRAME_WIDTH = 640;
const INTERVAL_MS = 85;       // ~12 fps (within 10-15 fps spec)
const COOLDOWN_MS = 1500;     // 1.5s duplicate prevention
const IDLE_STOP_MS = 60000;   // 60s battery protection

function playBeep() {
  if (muted) return;
  try {
    audioCtx = audioCtx || new (window.AudioContext || window.webkitAudioContext)();
    const osc = audioCtx.createOscillator();
    const gain = audioCtx.createGain();
    osc.type = 'sine';
    osc.frequency.value = 1150;
    gain.gain.value = 0.08;
    osc.connect(gain);
    gain.connect(audioCtx.destination);
    osc.start();
    osc.stop(audioCtx.currentTime + 0.12); // 120ms beep
  } catch { }
  try {
    if (navigator.vibrate) navigator.vibrate(40); // 40ms vibration
  } catch { }
}

function resetIdleTimer() {
  if (idleTimerId) clearTimeout(idleTimerId);
  idleTimerId = setTimeout(async () => {
    await stop();
    if (dotNetRef) {
      dotNetRef.invokeMethodAsync('OnScannerIdleStopped');
    }
  }, IDLE_STOP_MS);
}

async function initDetectors() {
  if ('BarcodeDetector' in window && !nativeDetector) {
    try {
      const supported = await window.BarcodeDetector.getSupportedFormats();
      const desired = ['ean_13', 'ean_8', 'upc_a', 'code_128', 'code_39', 'itf', 'qr_code']
        .filter(f => supported.includes(f));
      if (desired.length > 0) {
        nativeDetector = new window.BarcodeDetector({ formats: desired });
      }
    } catch { nativeDetector = null; }
  }

  if (!worker) {
    try {
      worker = new Worker('./js/scanner.worker.js', { type: 'module' });
    } catch {
      worker = null;
    }
  }
}

async function emitDetected(raw, format) {
  const now = Date.now();
  const clean = String(raw || '').trim();
  if (!clean) return;
  if (clean === lastCode && (now - lastScanAt) < COOLDOWN_MS) return;

  lastCode = clean;
  lastScanAt = now;
  resetIdleTimer();
  playBeep();

  if (dotNetRef) {
    await dotNetRef.invokeMethodAsync('OnBarcodeDetected', clean, format || 'UNKNOWN');
  }
}

function decodeInWorker(imageData) {
  return new Promise((resolve) => {
    if (!worker) return resolve(null);
    const id = ++workerReqId;
    const onMsg = (e) => {
      if (e.data && e.data.id === id) {
        worker.removeEventListener('message', onMsg);
        resolve(e.data);
      }
    };
    worker.addEventListener('message', onMsg);
    worker.postMessage({ id, imageData }, [imageData.data.buffer]);
  });
}

async function scanTick() {
  if (!active || busy || !videoEl || videoEl.readyState < 2) return;
  busy = true;
  try {
    const vw = videoEl.videoWidth;
    const vh = videoEl.videoHeight;
    if (!vw || !vh) return;

    const scale = Math.min(1, FRAME_WIDTH / vw);
    const cw = Math.round(vw * scale);
    const ch = Math.round(vh * scale);
    if (canvasEl.width !== cw || canvasEl.height !== ch) {
      canvasEl.width = cw;
      canvasEl.height = ch;
    }
    ctx.drawImage(videoEl, 0, 0, cw, ch);

    // 1. Native fast-path when available
    if (nativeDetector) {
      const results = await nativeDetector.detect(canvasEl);
      if (results && results.length > 0 && results[0].rawValue) {
        await emitDetected(results[0].rawValue, results[0].format);
        return;
      }
    }

    // 2. Web Worker zxing-wasm path (iOS Safari + fallback)
    if (worker) {
      const imgData = ctx.getImageData(0, 0, cw, ch);
      const res = await decodeInWorker(imgData);
      if (res && res.ok && res.value) {
        await emitDetected(res.value, res.format);
      }
    }
  } catch { }
  finally {
    busy = false;
  }
}

async function openCamera() {
  if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
    return { ok: false, error: 'NO_CAMERA_API', message: 'المتصفح لا يدعم الكاميرا — تأكد من فتح الموقع بـ HTTPS أو استخدم البحث اليدوي.' };
  }
  try {
    stream = await navigator.mediaDevices.getUserMedia({
      video: {
        facingMode: { ideal: facingMode },
        width: { ideal: 1280 },
        height: { ideal: 720 },
        focusMode: 'continuous'
      },
      audio: false
    });
    if (videoEl) {
      videoEl.srcObject = stream;
      await videoEl.play();
    }
    return { ok: true };
  } catch (err) {
    const name = err?.name || '';
    if (name === 'NotAllowedError' || name === 'PermissionDeniedError') {
      return { ok: false, error: 'PERMISSION_DENIED', message: 'تم رفض إذن الكاميرا. افتح إعدادات المتصفح ← الأذونات ← الكاميرا واختر سماح، ثم اضغط حاول تاني.' };
    }
    if (name === 'NotReadableError' || name === 'TrackStartError') {
      return { ok: false, error: 'CAMERA_BUSY', message: 'الكاميرا مستخدمة في تطبيق تاني.' };
    }
    return { ok: false, error: 'CAMERA_ERROR', message: 'مفيش كاميرا متاحة على الجهاز ده — يمكنك كتابة الباركود يدويًا.' };
  }
}

function handleVisibility() {
  if (!active) return;
  if (document.visibilityState === 'visible') {
    const track = stream?.getVideoTracks?.()[0];
    if (!track || track.readyState !== 'live') {
      openCamera();
    }
  }
}

export async function start(videoId, ref) {
  dotNetRef = ref;
  videoEl = document.getElementById(videoId);
  canvasEl = document.createElement('canvas');
  ctx = canvasEl.getContext('2d', { willReadFrequently: true });
  lastCode = '';
  lastScanAt = 0;

  await initDetectors();
  const res = await openCamera();
  if (!res.ok) return res;

  active = true;
  document.addEventListener('visibilitychange', handleVisibility);
  resetIdleTimer();
  timerId = setInterval(scanTick, INTERVAL_MS);
  return { ok: true };
}

export async function stop() {
  active = false;
  torchOn = false;
  if (timerId) { clearInterval(timerId); timerId = null; }
  if (idleTimerId) { clearTimeout(idleTimerId); idleTimerId = null; }
  document.removeEventListener('visibilitychange', handleVisibility);

  if (stream) {
    stream.getTracks().forEach(t => {
      try { t.stop(); } catch { }
    });
    stream = null;
  }
  if (videoEl) {
    try { videoEl.srcObject = null; } catch { }
  }
}

export async function toggleTorch() {
  if (!stream) return false;
  const track = stream.getVideoTracks()[0];
  if (!track) return false;
  torchOn = !torchOn;
  try {
    await track.applyConstraints({ advanced: [{ torch: torchOn }] });
    return torchOn;
  } catch {
    torchOn = false;
    return false;
  }
}

export async function switchCamera() {
  facingMode = facingMode === 'environment' ? 'user' : 'environment';
  if (stream) {
    stream.getTracks().forEach(t => t.stop());
    stream = null;
  }
  return await openCamera();
}

export function setMuted(isMuted) {
  muted = !!isMuted;
}

export function beep() {
  playBeep();
}
