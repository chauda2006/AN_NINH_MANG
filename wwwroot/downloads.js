function startDownloadReview() {
  const notice = $('#download-notice'), dialog = $('#download-dialog');
  const prev = $('#download-prev'), next = $('#download-next');
  const replace = $('#download-replace'), ignore = $('#download-ignore'), cancel = $('#download-cancel');
  const confirm = $('#download-confirm'), error = $('#download-error'), result = $('#download-result');
  const post = (action, body) => api('/api/downloads/' + action, { method: 'POST', body: JSON.stringify(body) });
  let matches = [], index = 0, comparison = null, request = 0;
  let polling = false, busy = false, failed = false;

  async function poll() {
    if (polling || dialog.open) return;
    polling = true;
    try {
      const records = await api('/api/downloads');
      failed = false;
      if (dialog.open) return;
      const changed = records.length !== matches.length || records.some((m,i) => m.id !== matches[i]?.id);
      if (!changed) return;
      const fresh = records.find(m => !matches.some(old => old.id === m.id));
      matches = records;
      notice.hidden = matches.length === 0;
      if (notice.hidden) return;
      $('strong', notice).textContent = matches.length === 1 ? 'Phát hiện tệp tải xuống trùng tên' : matches.length + ' cặp tệp trùng tên cần xem';
      $('span', notice).textContent = pathName(matches[0].download) + '  →  ' + pathName(matches[0].original);
      if (fresh) showToast('Tệp trùng tên · ' + pathName(fresh.download) + ' — Chọn So sánh nội dung để xem.', 'warning');
    } catch (err) {
      if (!failed) showRequestError(err);
      failed = true;
    } finally { polling = false; }
  }

  function fileCard(label, path, size, modified, hash) {
    const box = make('section', 'download-card');
    box.append(make('strong', '', label), make('b', '', pathName(path)), make('p', '', path));
    if (hash) box.append(make('small', '', formatSize(size) + ' · ' + formatDate(modified)),
      make('code', '', 'SHA-256  ' + hash));
    return box;
  }

  function confirming(on) {
    confirm.hidden = cancel.hidden = !on;
    ignore.hidden = on;
    replace.textContent = on ? 'Xác nhận ghi đè' : 'Thay thế tệp gốc';
    if (on) cancel.focus();
  }

  async function review(i) {
    const match = matches[i];
    if (!match || busy) return;
    const current = ++request;
    index = i;
    comparison = null;
    confirming(false);
    replace.disabled = true;
    error.textContent = '';
    $('#download-nav').hidden = matches.length === 1;
    $('#download-nav span').textContent = (i + 1) + ' / ' + matches.length;
    prev.disabled = i === 0;
    next.disabled = i === matches.length - 1;
    const pair = $('#download-pair'), diff = $('#download-diff');
    diff.replaceChildren();
    pair.replaceChildren(fileCard('Tệp gốc', match.original), fileCard('Bản tải xuống', match.download));
    result.textContent = 'Đang so sánh hai tệp…';
    if (!dialog.open) dialog.showModal();
    $('.download-body').scrollTop = 0;
    try {
      const data = await post('compare', { id: match.id });
      if (request !== current) return;
      comparison = data;
      pair.replaceChildren(fileCard('Tệp gốc', match.original, data.originalSize, data.originalModified, data.originalHash),
        fileCard('Bản tải xuống', match.download, match.size, match.modified, data.downloadHash));
      const same = data.originalHash === data.downloadHash;
      replace.disabled = same;
      result.textContent = same ? 'Hai tệp có cùng mã SHA-256. Bạn có thể bỏ qua bản này.'
        : data.changes?.length ? 'Các đoạn và ô bảng đã thay đổi'
        : data.changes ? 'Mã SHA-256 khác nhau. Phần chữ được đối chiếu không đổi.'
        : 'Mã SHA-256 khác nhau. Không có bản so sánh chi tiết cho hai tệp này.';
      for (const change of (data.changes || []).slice(0, 100)) {
        const part = make('section', 'download-change');
        part.append(make('strong', '', change.where));
        if (change.before !== null) part.append(make('p', 'download-before', 'Gốc · ' + change.before));
        if (change.after !== null) part.append(make('p', 'download-after', 'Mới · ' + change.after));
        diff.append(part);
      }
      if (data.changes?.length > 100) diff.append(make('p', '', 'Đang hiển thị 100 thay đổi đầu tiên.'));
    } catch (err) {
      if (request === current) { result.textContent = ''; error.textContent = err.message; }
    }
  }

  async function finish(overwrite) {
    if (busy || (overwrite && (!comparison || confirm.hidden))) return;
    busy = true;
    const buttons = $$('button:not(:disabled)', dialog);
    buttons.forEach(button => { button.disabled = true; });
    const body = { id: matches[index].id };
    if (overwrite) Object.assign(body, { originalHash: comparison.originalHash, downloadHash: comparison.downloadHash });
    try {
      await post(overwrite ? 'replace' : 'ignore', body);
      dialog.close();
      showToast(overwrite ? 'Đã thay tệp gốc. Mốc đối chiếu cũ vẫn được giữ.' : 'Đã bỏ qua đề xuất. Cả hai tệp được giữ nguyên.');
      if (overwrite) await refresh({ announce: false });
    } catch (err) {
      confirming(false);
      error.textContent = err.message;
    } finally {
      busy = false;
      buttons.forEach(button => { button.disabled = false; });
    }
  }

  $('#download-review').onclick = () => review(0);
  $('#download-close').onclick = () => dialog.close();
  dialog.oncancel = event => { if (busy) event.preventDefault(); };
  dialog.onclose = () => { request++; poll(); };
  prev.onclick = () => review(index - 1);
  next.onclick = () => review(index + 1);
  ignore.onclick = () => finish(false);
  cancel.onclick = () => confirming(false);
  replace.onclick = () => confirm.hidden ? confirming(true) : finish(true);
  poll();
  setInterval(poll, 5000);
}
