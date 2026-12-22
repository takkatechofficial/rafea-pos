(function () {
  const arabicDigits = '٠١٢٣٤٥٦٧٨٩';
  const toAsciiDigits = (s) => String(s || '').replace(/[٠-٩]/g, (d) => String(arabicDigits.indexOf(d)));

  // Scientific numeric input behavior:
  // - Save previous value on focus.
  // - Clear zero ("0", "0.00") so typing "10" produces "10" (never "010").
  // - Select non-zero values so typing replaces them immediately.
  // - On blur, restore previous value if left empty (unless data-allow-empty="true").
  document.addEventListener('focusin', (e) => {
    const el = e.target;
    if (!(el instanceof HTMLInputElement)) return;
    const isNum = el.type === 'number' || el.inputMode === 'numeric' || el.inputMode === 'decimal';
    if (!isNum) return;
    const v = (el.value || '').trim();
    el.dataset.prevVal = v;
    if (v === '0' || v === '0.0' || v === '0.00') {
      if (!el.placeholder) el.placeholder = v;
      el.value = '';
    } else if (v !== '') {
      requestAnimationFrame(() => {
        try { el.select(); } catch (_) {}
      });
    }
  });

  document.addEventListener('blur', (e) => {
    const el = e.target;
    if (!(el instanceof HTMLInputElement)) return;
    const isNum = el.type === 'number' || el.inputMode === 'numeric' || el.inputMode === 'decimal';
    if (!isNum || el.dataset.allowEmpty === 'true') return;
    if ((el.value || '').trim() === '' && el.dataset.prevVal !== undefined && el.dataset.prevVal !== '') {
      el.value = el.dataset.prevVal;
      el.dispatchEvent(new Event('input', { bubbles: true }));
    }
  }, true);

  document.addEventListener('input', (e) => {
    const el = e.target;
    if (!(el instanceof HTMLInputElement)) return;
    if (el.type === 'tel' || el.inputMode === 'numeric') {
      const cleaned = toAsciiDigits(el.value).replace(/[^0-9]/g, '');
      if (cleaned !== el.value) {
        el.value = cleaned;
        try { el.setSelectionRange(cleaned.length, cleaned.length); } catch (_) {}
      }
    } else if (el.inputMode === 'decimal') {
      const cleaned = toAsciiDigits(el.value).replace(/[^0-9.]/g, '');
      if (cleaned !== el.value) el.value = cleaned;
    }
  });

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
