(async () => {
  const el = (tag, cls, text) => { const n = document.createElement(tag); if (cls) n.className = cls; if (text != null) n.textContent = text; return n; };
  const style = el('style', '', `
    .gx-login{position:fixed;inset:0;z-index:9999;overflow:auto;display:grid;place-items:center;padding:24px;background:var(--canvas);color:var(--ink)}
    .gx-card{width:100%;max-width:420px;background:var(--surface);border:1px solid var(--line);border-radius:12px;overflow:hidden;box-shadow:var(--shadow-hover)}
    .gx-head{background:var(--forest);color:#fff;padding:28px 32px;display:grid;justify-items:center;gap:8px;text-align:center}
    .gx-head h1{margin:0;color:#fff;font:700 30px/1.2 var(--font-heading)}.gx-head p{margin:0;color:var(--emerald-soft)}
    .gx-body{display:grid;gap:14px;padding:28px 32px}
    .gx-body input,.gx-body button{width:100%;min-height:48px;padding:10px 14px;font:16px var(--font-ui);border-radius:9px;border:1px solid var(--line);background:var(--surface);color:var(--ink)}
    .gx-body button{cursor:pointer;font-weight:600}
    .gx-body .gx-main{background:var(--forest);border-color:var(--forest-deep);color:#fff}
    .gx-body input:focus-visible,.gx-body button:focus-visible{outline:3px solid var(--emerald);outline-offset:2px}
    .gx-note{margin:0;min-height:24px;text-align:center;color:#a3383a}
    #overview-add-folder,#show-add-folder,[data-trigger-add]{display:none!important}
    .brand-mark{display:none!important}
    .brand{justify-content:center}.brand-copy{text-align:center}
    .brand-copy>:first-child,.gx-head h1.gx-word{font:800 34px/1.1 var(--font-heading);letter-spacing:-1.5px;text-shadow:0 2px 0 rgb(0 0 0 / 22%)}
    .gx-head h1.gx-word{font-size:44px}.gx-word span{color:#dcd66b}
    .gx-bar{display:flex;gap:8px}
    .topbar .system-status,.topbar .user-avatar{display:none}
    @media(max-width:1000px){.topbar .quick-search-wrap,.breadcrumbs{display:none}}
    .gx-bar button{white-space:nowrap;min-height:38px;background:var(--surface);color:var(--ink);border:1px solid var(--line);border-radius:9px;padding:8px 14px;font:600 14px var(--font-ui);cursor:pointer}
    .gx-bar button:first-child{background:var(--forest);border-color:var(--forest-deep);color:#fff}
    .gx-pop{position:fixed;right:16px;top:66px;z-index:901;width:min(380px,calc(100vw - 32px));max-height:65vh;overflow:auto;background:var(--surface);color:var(--ink);border:1px solid var(--line);border-radius:12px;box-shadow:var(--shadow-hover);padding:8px 0;font:14px var(--font-ui)}
    .gx-pop>button{display:block;width:100%;text-align:left;border:0;background:none;color:inherit;padding:11px 20px;font:inherit;cursor:pointer}
    .gx-pop>button:hover{background:var(--canvas)}
    .gx-doc{padding:8px 16px;overflow-wrap:anywhere}.gx-doc p{margin:4px 0;padding:4px 8px;white-space:pre-wrap}
    [data-open-folder]{cursor:pointer}
    .gx-view{position:fixed;inset:5vh 0 auto;margin:auto;z-index:950;width:min(760px,calc(100vw - 32px));max-height:90vh;overflow:auto;background:var(--surface);color:var(--ink);border:1px solid var(--line);border-radius:12px;box-shadow:0 0 0 100vmax #0006;padding:20px;font:14px var(--font-ui);overflow-wrap:anywhere}
    .gx-view button{display:block;width:100%;text-align:left;background:var(--surface);border:1px solid var(--line);border-radius:8px;padding:10px 14px;margin:6px 0;cursor:pointer;font:inherit;color:inherit}
    .gx-view p{margin:4px 0;padding:4px 8px;white-space:pre-wrap}
    .gx-pop .gx-title{padding:8px 20px 4px;font-size:11px;font-weight:700;letter-spacing:1px;text-transform:uppercase;color:var(--muted)}
    .gx-pop hr{border:0;border-top:1px solid var(--line);margin:6px 0}
    .gx-view .gx-tools{display:flex;justify-content:flex-end;gap:8px}
    .gx-view .gx-tools button:first-child:not(:last-child){margin-right:auto}
    .gx-view .gx-tools button{width:auto;margin:0;padding:8px 16px;border:1px solid var(--line);border-radius:6px;background:var(--surface);color:var(--ink);font:600 13px var(--font-ui);cursor:pointer;text-align:center}
    .gx-view .gx-kind{margin:16px 0 4px;font-size:13px;text-transform:uppercase;letter-spacing:1px;color:var(--muted)}
    .gx-group{padding:10px 22px;font:700 12px var(--font-ui);letter-spacing:1px;text-transform:uppercase;background:var(--canvas);color:var(--muted);border-bottom:1px solid var(--line)}
    .gx-old{background:#fce8e6;color:#1a261b}.gx-new{background:#e6f4ea;color:#1a261b}`);
  document.head.append(style);

  const send = async (url, options) => {
    const r = await fetch(url, options);
    if (!r.ok) throw new Error((await r.json().catch(() => ({}))).error || (r.status === 404 ? 'Server đang chạy bản cũ. Tắt app rồi chạy lại.' : `Lỗi ${r.status}`));
    return r;
  };
  const json = body => ({ method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  const me = await (await fetch('/api/auth/me')).json();

  if (!me.name) {
    const screen = el('div', 'gx-login'), name = el('input'), password = el('input'), note = el('p');
    name.placeholder = 'Tên đăng nhập'; name.autocomplete = 'username';
    password.placeholder = 'Mật khẩu (từ 8 ký tự)'; password.type = 'password'; password.autocomplete = 'current-password';
    const submit = async action => {
      try { await send(`/api/auth/${action}`, json({ name: name.value, password: password.value })); location.reload(); }
      catch (error) { note.textContent = error.message; }
    };
    const login = el('button', '', 'Đăng nhập'), register = el('button', '', 'Đăng ký');
    login.onclick = () => submit('login'); register.onclick = () => submit('register');
    password.onkeydown = e => { if (e.key === 'Enter') submit('login'); };
    const card = el('div', 'gx-card'), head = el('div', 'gx-head'), body = el('div', 'gx-body');
    const word = el('h1', 'gx-word', 'File'); word.append(el('span', '', 'Guard'));
    head.append(word, el('p', '', 'Giám sát toàn vẹn tập tin'));
    login.className = 'gx-main'; note.className = 'gx-note'; note.setAttribute('role', 'alert');
    body.append(name, password, login, register, note);
    card.append(head, body); screen.append(card);
    document.body.append(screen);
    return;
  }

  let pop = null, open = '';
  const close = () => { pop?.remove(); pop = null; open = ''; };
  const show = name => { const same = open === name; close(); if (same) return null; open = name; pop = el('div', 'gx-pop'); document.body.append(pop); return pop; };
  const item = (parent, label, action) => { const b = el('button', '', label); b.onclick = action; parent.append(b); };

  const fail = error => showRequestError(error);
  const label = { intact: 'Nguyên vẹn', modified: 'ĐÃ BỊ SỬA', added: 'Mới thêm', deleted: 'Không tìm thấy ở vị trí cũ', pending: 'Chưa quét', empty: 'Tệp Word rỗng (0 byte)', renamed: 'Tệp đã đổi tên', moved: 'Tệp đã di chuyển' };
  let view = null, viewRequest = 0;
  const closeView = () => { viewRequest++; view?.remove(); view = null; };
  const openView = title => {
    view?.remove(); view = el('div', 'gx-view'); view.setAttribute('role', 'dialog');
    const tools = el('div', 'gx-tools'); item(tools, 'Đóng', closeView); view.append(tools, el('h2', '', title)); document.body.append(view); return view;
  };
  const showFile = async (folderId, path, previous = null) => {
    const request = ++viewRequest;
    const d = await (await send(`/api/inspect?folderId=${folderId}&path=${encodeURIComponent(path)}`)).json();
    path = d.path;
    const signature = [path, d.previousPath, d.status, d.hash, d.baselineHash, d.modifiedAt].join('|');
    if (request !== viewRequest || previous?.dataset.signature === signature) return;
    const box = openView(path.split(/[\\/]/).pop());
    box.dataset.signature = signature;
    box.refresh = () => showFile(folderId, path, box);
    const tools = box.querySelector('.gx-tools'); item(tools, 'Danh sách tập tin', () => showFolder(folderId)); tools.prepend(tools.lastChild);
    if (d.status === 'empty') box.append(el('p', 'gx-old', 'Tệp này có 0 byte. Không có nội dung Word để đối chiếu.'));
    if (d.previousPath) {
      box.append(el('p', 'gx-old', 'Vị trí cũ · ' + d.previousPath), el('p', 'gx-new', 'Vị trí mới · ' + path));
      const alert = state.alerts.find(a => a.folderId === Number(folderId) && a.path === path && a.previousPath === d.previousPath);
      if (alert) item(tools, 'Chấp nhận đường dẫn mới', async event => {
        if (await handleAlert(alert.id, 'accept', event.currentTarget)) closeView();
      });
    } else box.append(el('p', '', `Đường dẫn đang giám sát: ${path}`));
    box.append(el('p', '', `Trạng thái: ${d.previousPath ? relocationTitle(d.status, d.previousPath, path) : label[d.status] || d.status}`),
      el('p', '', `Người lưu cuối: ${d.savedBy || 'Không xác định được (file không ghi tên)'}`),
      el('p', '', `Sửa lúc: ${d.modifiedAt ? new Date(d.modifiedAt).toLocaleString('vi-VN') : 'Không rõ'}`));
    if (d.changes) {
      box.append(el('h3', '', 'Chỗ bị sửa'));
      if (!d.changes.length) box.append(el('p', '', 'Chữ không đổi, khác ở định dạng, ảnh hoặc dữ liệu trong file.'));
      for (const c of d.changes) {
        box.append(el('h4', '', c.where));
        if (c.before != null) box.append(el('p', 'gx-old', `Trước: ${c.before}`));
        if (c.after != null) box.append(el('p', 'gx-new', `Sau: ${c.after}`));
      }
    }
    if (d.status !== 'deleted' && d.status !== 'empty') {
      const url = `/api/preview?folderId=${folderId}&path=${encodeURIComponent(path)}`;
      const p = await (await send(url)).json();
      box.append(el('h3', '', 'Nội dung file'));
      if (p.media) {
        const media = el(p.media === 'application/pdf' ? 'iframe' : 'img');
        media.src = url + '&raw=true'; media.style.cssText = 'max-width:100%;width:100%;' + (p.media === 'application/pdf' ? 'height:60vh' : 'object-fit:contain');
        box.append(media);
      } else if (p.text == null) box.append(el('p', '', 'Đây là file nhị phân (dữ liệu máy), không có chữ để đọc.'));
      else {
        const content = el('pre', '', p.text || '(file trống)');
        content.style.cssText = 'max-height:45vh;overflow:auto;white-space:pre-wrap;background:var(--canvas);padding:12px;border-radius:8px';
        box.append(content);
      }
    }
    if (d.lines && d.changes) {
      box.append(el('h3', '', 'Theo từng đoạn (chỗ sửa tô xanh)'));
      const changed = new Set((d.changes || []).filter(c => c.after != null).map(c => c.where));
      for (const line of d.lines) if (line.text) box.append(el('p', changed.has(line.where) ? 'gx-new' : '', `${line.where}: ${line.text}`));
    }
    box.append(el('p', '', `SHA-256 gốc: ${d.baselineHash || '(chưa có)'}`), el('p', '', `SHA-256 hiện tại: ${d.status === 'deleted' ? '(không tìm thấy)' : d.hash}`));
  };
  const kinds = [['Word', /\.docx?$/i], ['Excel', /\.(xlsx?|csv)$/i], ['PowerPoint', /\.pptx?$/i], ['PDF', /\.pdf$/i],
    ['Hình ảnh', /\.(png|jpe?g|gif|webp|bmp)$/i], ['File nén', /\.(zip|rar|7z)$/i], ['Văn bản và mã nguồn', /\.(txt|md|json|xml|cs|js|html|css|py|sql)$/i]];
  const kindOf = path => { const i = kinds.findIndex(k => k[1].test(path)); return i < 0 ? kinds.length : i; };
  const kindName = i => kinds[i]?.[0] || 'Khác';
  const showFolder = async folderId => {
    const request = ++viewRequest;
    const files = await (await send(`/api/files?folderId=${folderId}`)).json();
    if (request !== viewRequest) return;
    const scroll = view?.scrollTop || 0;
    const box = openView('Tập tin trong thư mục');
    box.refresh = () => showFolder(folderId);
    if (!files.length) box.append(el('p', '', 'Thư mục chưa có tập tin.'));
    files.sort((x, y) => kindOf(x.path) - kindOf(y.path));
    let last = -1;
    for (const f of files) {
      const kind = kindOf(f.path);
      if (kind !== last) box.append(el('h3', 'gx-kind', `${kindName(kind)} (${files.filter(x => kindOf(x.path) === kind).length})`));
      last = kind;
      const name = f.path.startsWith(f.folderPath) ? f.path.slice(f.folderPath.length + 1) : '';
      item(box, `${name || pathName(f.path)}  (${label[f.status] || f.status})`, () => showFile(folderId, f.path).catch(fail));
    }
    box.scrollTop = scroll;
  };
  document.addEventListener('fileguard-updated', () => {
    if (view?.isConnected) view.refresh?.().catch(fail);
  });
  // Trang "Tập tin": nhóm theo loại mỗi khi danh sách được vẽ lại.
  const fileList = document.querySelector('#files-list');
  const decorate = () => {
    const rows = [...fileList.querySelectorAll('.file-row')];
    if (!rows.length || fileList.querySelector('.gx-kind')) return;
    observer.disconnect();
    rows.sort((x, y) => kindOf(x.dataset.openFile) - kindOf(y.dataset.openFile));
    let last = -1;
    for (const row of rows) {
      const kind = kindOf(row.dataset.openFile);
      if (kind !== last) fileList.append(el('div', 'gx-kind gx-group', kindName(kind)));
      last = kind; fileList.append(row);
    }
    observer.observe(fileList, { childList: true });
  };
  const observer = new MutationObserver(decorate);
  observer.observe(fileList, { childList: true });
  decorate();
  document.addEventListener('click', event => {
    const row = event.target.closest('[data-open-folder]');
    if (!row || event.target.closest('button, a, input, select')) return;
    const { openFolder, openFile } = row.dataset;
    (openFile ? showFile(openFolder, openFile) : showFolder(openFolder)).catch(fail);
  });

  const bar = el('div', 'gx-bar');
  item(bar, '+ Giám sát', () => {
    const menu = show('new'); if (!menu) return;

    menu.append(el('div', 'gx-title', 'Chọn vị trí gốc'));
    item(menu, 'Giám sát tệp gốc', () => { close(); openAddFolder('file'); });
    item(menu, 'Giám sát thư mục có sẵn', () => { close(); openAddFolder('folder'); });
  });
  let wordRequest = 0;
  const loadWordChanges = async panel => {
    const request = ++wordRequest;
    const docs = await (await send('/api/word-changes')).json();
    if (panel !== pop || request !== wordRequest) return;
    panel.replaceChildren();
    if (!docs.length) panel.append(el('div', 'gx-doc', 'Chưa có cảnh báo sửa tệp .docx. Hãy chọn Giám sát tệp gốc trước khi sửa và lưu tài liệu.'));
    for (const doc of docs) {
      const box = el('div', 'gx-doc'); box.append(el('strong', '', doc.path));
      if (!doc.changes) box.append(el('p', '', 'Không có bản chữ để so sánh.'));
      else if (!doc.changes.length) box.append(el('p', '', 'Chữ không đổi, khác ở định dạng, ảnh hoặc dữ liệu trong file.'));
      for (const c of doc.changes || []) {
        box.append(el('h4', '', c.where));
        if (c.before != null) box.append(el('p', 'gx-old', `Trước: ${c.before}`));
        if (c.after != null) box.append(el('p', 'gx-new', `Sau: ${c.after}`));
      }
      panel.append(box);
    }
  };
  item(bar, 'Thay đổi Word', () => {
    const panel = show('word');
    if (panel) loadWordChanges(panel).catch(fail);
  });
  document.addEventListener('word-alerts-changed', () => {
    if (open === 'word') loadWordChanges(pop).catch(fail);
  });
  item(bar, 'Đăng xuất', async () => { await fetch('/api/auth/logout', { method: 'POST' }); location.reload(); });
  bar.lastChild.title = me.name;
  (document.querySelector('.topbar-actions') || document.body).append(bar);
})();
