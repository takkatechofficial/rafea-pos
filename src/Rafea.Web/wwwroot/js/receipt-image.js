window.rafeaReceipt = {
  async shareImage(data) {
    try {
      const width = 520;
      const lines = Array.isArray(data.lines) ? data.lines : [];
      const rowH = 34;
      const height = 270 + lines.length * rowH + 110;

      const canvas = document.createElement('canvas');
      canvas.width = width;
      canvas.height = height;
      const ctx = canvas.getContext('2d');

      // White thermal paper background
      ctx.fillStyle = '#FFFFFF';
      ctx.fillRect(0, 0, width, height);

      // Header accent bar
      ctx.fillStyle = '#4B52C9';
      ctx.fillRect(0, 0, width, 10);

      ctx.direction = 'rtl';
      ctx.textAlign = 'center';
      ctx.fillStyle = '#0E101A';
      ctx.font = 'bold 24px "IBM Plex Sans Arabic", "Segoe UI", Tahoma, Arial, sans-serif';
      ctx.fillText(data.storeName || 'سوبر ماركت الرافع', width / 2, 54);

      ctx.fillStyle = '#5A5E6B';
      ctx.font = '15px "IBM Plex Sans Arabic", "Segoe UI", Tahoma, Arial, sans-serif';
      ctx.fillText('فاتورة رقم: #' + (data.invoiceNumber || ''), width / 2, 84);
      ctx.fillText(data.dateText || '', width / 2, 108);

      // Divider
      ctx.strokeStyle = '#C8CAD4';
      ctx.setLineDash([6, 4]);
      ctx.beginPath();
      ctx.moveTo(28, 128);
      ctx.lineTo(width - 28, 128);
      ctx.stroke();
      ctx.setLineDash([]);

      // Table header
      ctx.font = 'bold 15px "IBM Plex Sans Arabic", "Segoe UI", Tahoma, Arial, sans-serif';
      ctx.fillStyle = '#0E101A';
      ctx.textAlign = 'right';
      ctx.fillText('الصنف', width - 28, 158);
      ctx.textAlign = 'center';
      ctx.fillText('الكمية', 165, 158);
      ctx.textAlign = 'left';
      ctx.fillText('الإجمالي', 28, 158);

      ctx.strokeStyle = '#E6E7EE';
      ctx.beginPath();
      ctx.moveTo(28, 170);
      ctx.lineTo(width - 28, 170);
      ctx.stroke();

      // Lines
      let y = 198;
      ctx.font = '15px "IBM Plex Sans Arabic", "Segoe UI", Tahoma, Arial, sans-serif';
      for (const ln of lines) {
        ctx.fillStyle = '#0E101A';
        ctx.textAlign = 'right';
        const nm = String(ln.name || '').slice(0, 26);
        ctx.fillText(nm, width - 28, y);

        ctx.fillStyle = '#5A5E6B';
        ctx.textAlign = 'center';
        ctx.fillText(String(ln.qty || '1'), 165, y);

        ctx.fillStyle = '#0E101A';
        ctx.textAlign = 'left';
        ctx.fillText(String(ln.total || '0.00') + ' ج', 28, y);
        y += rowH;
      }

      // Bottom divider
      y += 8;
      ctx.strokeStyle = '#C8CAD4';
      ctx.setLineDash([6, 4]);
      ctx.beginPath();
      ctx.moveTo(28, y);
      ctx.lineTo(width - 28, y);
      ctx.stroke();
      ctx.setLineDash([]);

      // Grand Total box
      y += 22;
      ctx.fillStyle = '#EEF0FE';
      ctx.fillRect(28, y, width - 56, 52);
      ctx.fillStyle = '#4B52C9';
      ctx.font = 'bold 21px "IBM Plex Sans Arabic", "Segoe UI", Tahoma, Arial, sans-serif';
      ctx.textAlign = 'right';
      ctx.fillText('الإجمالي (شامل الضريبة)', width - 42, y + 34);
      ctx.textAlign = 'left';
      ctx.fillText((data.totalText || '0.00') + ' ج.م', 42, y + 34);

      y += 74;
      ctx.fillStyle = '#5A5E6B';
      ctx.font = '14px "IBM Plex Sans Arabic", "Segoe UI", Tahoma, Arial, sans-serif';
      ctx.textAlign = 'center';
      ctx.fillText('ضريبة القيمة المضافة 14% مضمّنة: ' + (data.taxText || '0.00') + ' ج.م', width / 2, y);
      y += 28;
      ctx.fillStyle = '#0E101A';
      ctx.font = 'bold 15px "IBM Plex Sans Arabic", "Segoe UI", Tahoma, Arial, sans-serif';
      ctx.fillText('شكرًا لزيارتكم — ننتظركم قريبًا', width / 2, y);

      const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/png'));
      if (!blob) return { shared: false, downloaded: false };

      const filename = 'rafea-receipt-' + (data.invoiceNumber || 'sale') + '.png';
      const file = new File([blob], filename, { type: 'image/png' });

      // Mobile native share sheet (sends actual PNG image directly to WhatsApp!)
      if (navigator.canShare && navigator.canShare({ files: [file] })) {
        await navigator.share({
          files: [file],
          title: 'فاتورة ' + (data.storeName || 'الرافع'),
          text: 'فاتورة رقم #' + (data.invoiceNumber || '')
        });
        return { shared: true, downloaded: false };
      }

      // Try copying PNG image to clipboard (so on desktop user just hits Ctrl+V in WhatsApp chat)
      let copied = false;
      try {
        if (navigator.clipboard && window.ClipboardItem) {
          await navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })]);
          copied = true;
        }
      } catch (clipErr) {
        console.warn('clipboard image copy skipped', clipErr);
      }

      // Download PNG image as backup
      const objUrl = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = objUrl;
      a.download = filename;
      document.body.appendChild(a);
      a.click();
      a.remove();
      setTimeout(() => URL.revokeObjectURL(objUrl), 4000);

      if (data.waPhoneIntl) {
        const msg = encodeURIComponent('فاتورة ' + (data.storeName || 'سوبر ماركت الرافع') + ' #' + (data.invoiceNumber || '') + ' — الإجمالي: ' + (data.totalText || '') + ' ج.م');
        window.open('https://wa.me/' + data.waPhoneIntl + '?text=' + msg, '_blank', 'noopener');
      }
      return { shared: false, copied: copied, downloaded: true };
    } catch (e) {
      console.warn('shareReceiptImage error', e);
      return { shared: false, downloaded: false, error: String(e) };
    }
  }
};
