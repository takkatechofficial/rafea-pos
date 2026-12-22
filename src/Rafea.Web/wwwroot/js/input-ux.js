(function () {
  const arabicDigits = '٠١٢٣٤٥٦٧٨٩';
  const toAsciiDigits = (s) => String(s || '').replace(/[٠-٩]/g, (d) => String(arabicDigits.indexOf(d)));
  const isNumericField = (el) => {
    if (!(el instanceof HTMLInputElement)) return false;
    return el.type === 'number' || el.type === 'tel' ||
      el.inputMode === 'numeric' || el.inputMode === 'decimal' ||
      el.dataset.numeric === 'true' || el.classList.contains('num');
  };

  // Numeric UX: focus selects the whole existing number, so typing replaces it.
  // If the user erases a value and leaves the field empty, restore the original
  // value unless the field explicitly opts into an empty value.
  document.addEventListener('focusin', (e) => {
    const el = e.target;
    if (!isNumericField(el)) return;
    const value = (el.value || '').trim();
    el.dataset.prevVal = value;
    if (value !== '') {
      // Clearing is more reliable than select() on mobile type=number controls.
      // The previous value is restored on blur only when the user leaves it empty.
      if (!el.placeholder) el.placeholder = value;
      // Change only the DOM value on focus. Do not dispatch input here:
      // Blazor @bind must keep the previous model value until the user types.
      el.value = '';
    }
  });

  document.addEventListener('blur', (e) => {
    const el = e.target;
    if (!isNumericField(el)) return;
    if (el.dataset.allowEmpty === 'true') {
      delete el.dataset.prevVal;
      return;
    }
    const current = (el.value || '').trim();
    const previous = el.dataset.prevVal;
    if (current === '' && previous !== undefined && previous !== '') {
      el.value = previous;
      el.dispatchEvent(new Event('input', { bubbles: true }));
      el.dispatchEvent(new Event('change', { bubbles: true }));
    }
    delete el.dataset.prevVal;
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
    } else if (el.type === 'number' || el.inputMode === 'decimal' || el.dataset.numeric === 'true' || el.classList.contains('num')) {
      let cleaned = toAsciiDigits(el.value).replace(/[٫,]/g, '.').replace(/[^0-9.]/g, '');
      const dot = cleaned.indexOf('.');
      if (dot >= 0) cleaned = cleaned.slice(0, dot + 1) + cleaned.slice(dot + 1).replace(/\./g, '');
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
