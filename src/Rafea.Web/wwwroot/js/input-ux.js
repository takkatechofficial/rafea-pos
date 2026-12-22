(function () {
  const arabicDigits = '٠١٢٣٤٥٦٧٨٩';
  const toAsciiDigits = (s) => String(s || '').replace(/[٠-٩]/g, (d) => String(arabicDigits.indexOf(d)));

  // 1) Auto-select zero values on focus so typing "10" never becomes "010"
  document.addEventListener('focusin', (e) => {
    const el = e.target;
    if (!(el instanceof HTMLInputElement)) return;
    const isNum = el.type === 'number' || el.inputMode === 'numeric' || el.inputMode === 'decimal';
    if (!isNum) return;
    const v = (el.value || '').trim();
    if (v === '0' || v === '0.0' || v === '0.00') {
      requestAnimationFrame(() => {
        try { el.select(); } catch (_) {}
      });
    }
  });

  // 2) Normalize Arabic digits & strip non-digits on strict numeric/phone fields
  document.addEventListener('input', (e) => {
    const el = e.target;
    if (!(el instanceof HTMLInputElement)) return;
    if (el.type === 'tel' || el.inputMode === 'numeric') {
      const cleaned = toAsciiDigits(el.value).replace(/[^0-9]/g, '');
      if (cleaned !== el.value) {
        const pos = el.selectionStart;
        el.value = cleaned;
        try { if (pos !== null) el.setSelectionRange(cleaned.length, cleaned.length); } catch (_) {}
      }
    } else if (el.inputMode === 'decimal') {
      const cleaned = toAsciiDigits(el.value).replace(/[^0-9.]/g, '');
      if (cleaned !== el.value) el.value = cleaned;
    }
  });

  // 3) Global feedback: haptic vibration + soft Web Audio beep
  let audioCtx = null;
  function playTone(kind) {
    try {
      const Ctx = window.AudioContext || window.webkitAudioContext;
      if (!Ctx) return;
      if (!audioCtx) audioCtx = new Ctx();
      if (audioCtx.state === 'suspended') audioCtx.resume().catch(() => {});
      const osc = audioCtx.createOscillator();
      const gain = audioCtx.createGain();
      osc.connect(gain);
      gain.connect(audioCtx.destination);
      const now = audioCtx.currentTime;
      if (kind === 'danger') {
        osc.type = 'triangle';
        osc.frequency.setValueAtTime(240, now);
        osc.frequency.linearRampToValueAtTime(170, now + 0.16);
        gain.gain.setValueAtTime(0.12, now);
        gain.gain.exponentialRampToValueAtTime(0.001, now + 0.18);
        osc.start(now); osc.stop(now + 0.19);
      } else if (kind === 'warning') {
        osc.type = 'sine';
        osc.frequency.setValueAtTime(420, now);
        gain.gain.setValueAtTime(0.09, now);
        gain.gain.exponentialRampToValueAtTime(0.001, now + 0.14);
        osc.start(now); osc.stop(now + 0.15);
      } else if (kind === 'success') {
        osc.type = 'sine';
        osc.frequency.setValueAtTime(520, now);
        osc.frequency.exponentialRampToValueAtTime(760, now + 0.09);
        gain.gain.setValueAtTime(0.07, now);
        gain.gain.exponentialRampToValueAtTime(0.001, now + 0.12);
        osc.start(now); osc.stop(now + 0.13);
      }
    } catch (_) {}
  }

  window.rafeaFeedback = {
    notify(kind) {
      try {
        if (navigator.vibrate) {
          if (kind === 'danger') navigator.vibrate([70, 35, 70]);
          else if (kind === 'warning') navigator.vibrate([45, 30, 45]);
          else if (kind === 'success') navigator.vibrate(25);
        }
      } catch (_) {}
      playTone(kind);
    }
  };
})();
