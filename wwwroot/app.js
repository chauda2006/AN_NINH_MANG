const $ = (selector, root = document) => root.querySelector(selector);
const $$ = (selector, root = document) => [...root.querySelectorAll(selector)];
const state = { folders: [], files: [], alerts: [], events: [], settings: null, view: 'overview', latestEventId: 0, hasInitialData: false, refreshError: '' };
let quickSearchTimer;

const eventMeta = {
  locked: { label: 'Đã khóa tệp', icon: '🔒' }, unlocked: { label: 'Đã mở khóa', icon: '🔓' },
  added: { label: 'Tập tin mới', icon: '+' }, modified: { label: 'Đã chỉnh sửa', icon: '↻' },
  deleted: { label: 'Không tìm thấy ở vị trí cũ', icon: '−' }, renamed: { label: 'Tệp đã đổi tên', icon: '⇄' },
  moved: { label: 'Tệp đã di chuyển', icon: '↗' },
  baseline: { label: 'Tạo mốc đối chiếu', icon: '✓' }, restored: { label: 'Đã khôi phục', icon: '✓' },
  scan: { label: 'Hoàn tất quét', icon: '⌕' },
  scan_error: { label: 'Lỗi quét', icon: '!' }, folder_added: { label: 'Thêm thư mục', icon: '+' },
  folder_removed: { label: 'Gỡ thư mục', icon: '−' }, folder_paused: { label: 'Tạm dừng thư mục', icon: 'Ⅱ' },
  folder_resumed: { label: 'Tiếp tục thư mục', icon: '▶' }, manual_scan: { label: 'Quét thủ công', icon: '⌕' },
  automatic_scan: { label: 'Quét tự động', icon: '↻' }, startup_scan: { label: 'Quét khi khởi động', icon: '↻' },
  realtime_scan: { label: 'Quét theo sự kiện', icon: '⌁' }, settings_scan: { label: 'Quét sau khi đổi ngoại lệ', icon: '⌕' }, baseline_scan: { label: 'Quét baseline', icon: '✓' },
  acknowledged: { label: 'Chấp nhận thay đổi', icon: '✓' }, alert_dismissed: { label: 'Đóng cảnh báo', icon: '−' },
  settings_saved: { label: 'Lưu cài đặt', icon: '⚙' }, database_backup: { label: 'Sao lưu database', icon: '↓' },
  history_cleared: { label: 'Xóa nhật ký cũ', icon: '−' }
};
const statusMeta = {
  empty: { label: 'Tệp Word rỗng', className: 'status-empty' },
  intact: { label: 'Nguyên vẹn', className: 'status-intact' }, modified: { label: 'Đã chỉnh sửa', className: 'status-modified' },
  deleted: { label: 'Không tìm thấy', className: 'status-deleted' }, added: { label: 'Mới thêm', className: 'status-added' },
  renamed: { label: 'Đã đổi tên', className: 'status-relocated' }, moved: { label: 'Đã di chuyển', className: 'status-relocated' },
  pending: { label: 'Chưa quét', className: 'status-pending' }
};
const viewTitles = { overview: 'Tổng quan', folders: 'Vị trí giám sát', files: 'Tập tin', alerts: 'Cảnh báo', history: 'Lịch sử hoạt động', settings: 'Cài đặt' };

function make(tag, className, text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined) element.textContent = text;
  return element;
}
function pathName(path = '') { return path.split(/[\\/]/).filter(Boolean).pop() || path; }
function relocationTitle(kind, previous, current) {
  if (kind === 'moved' && pathName(previous) !== pathName(current)) return 'Tệp đã di chuyển và đổi tên';
  return eventMeta[kind]?.label || kind;
}
function formatDate(value, year = false) {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return 'Chưa quét';
  return new Intl.DateTimeFormat('vi-VN', { day: '2-digit', month: '2-digit', ...(year ? { year: 'numeric' } : {}), hour: '2-digit', minute: '2-digit' }).format(date);
}
function formatSize(value) {
  if (value < 1024) return `${value} B`;
  const units = ['KB', 'MB', 'GB', 'TB']; let size = value / 1024; let index = 0;
  while (size >= 1024 && index < units.length - 1) { size /= 1024; index++; }
  return `${new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 1 }).format(size)} ${units[index]}`;
}

function showToast(message, type = 'success') {
  const toast = make('div', 'toast'); toast.dataset.type = type;
  toast.append(make('span', 'toast-mark', type === 'success' ? '✓' : '!'), make('span', '', message));
  $('#toast-region').append(toast);
  requestAnimationFrame(() => toast.classList.add('show'));
  setTimeout(() => { toast.classList.remove('show'); setTimeout(() => toast.remove(), 230); }, 3600);
}
function showRequestError(error) {
  const message = error instanceof TypeError ? 'Không thể kết nối FileGuard. Hãy kiểm tra ứng dụng đang chạy.' : error?.message || 'Yêu cầu không hoàn tất.';
  showToast(message, 'error');
}
async function api(url, options = {}) {
  let response;
  try {
    response = await fetch(url, { ...options, headers: { ...(options.body ? { 'Content-Type': 'application/json' } : {}), ...options.headers } });
  } catch (error) { throw error; }
  if (!response.ok) {
    let message = `Yêu cầu thất bại (${response.status}).`;
    try { const body = await response.json(); message = body.error || body.detail || body.title || message; } catch { /* Empty framework response. */ }
    throw new Error(message);
  }
  if (response.status === 204) return null;
  const type = response.headers.get('content-type') || '';
  return type.includes('application/json') ? response.json() : response.blob();
}
async function withLoading(button, label, action) {
  if (!button) return action();
  const html = button.innerHTML; button.disabled = true; button.classList.add('is-loading');
  button.innerHTML = `<span class="loading-spinner" aria-hidden="true"></span><span>${label}</span>`;
  try { return await action(); } finally { button.disabled = false; button.classList.remove('is-loading'); button.innerHTML = html; }
}

function setView(view) {
  if (!viewTitles[view]) return;
  state.view = view;
  $$('.nav-item').forEach(button => {
    const active = button.dataset.view === view; button.classList.toggle('active', active);
    if (active) button.setAttribute('aria-current', 'page'); else button.removeAttribute('aria-current');
  });
  $$('.view-pane').forEach(pane => { pane.hidden = pane.id !== `view-${view}`; });
  $('#current-page-title').textContent = viewTitles[view];
  if (view === 'files') loadFiles();
  if (view === 'alerts') loadAlerts();
  if (view === 'settings') loadSettings();
  if (view === 'history') renderHistory();
}

function updateCounts(dashboard) {
  const empty = $('#empty-documents');
  empty.hidden = !dashboard.emptyWordFiles;
  empty.textContent = `Có ${dashboard.emptyWordFiles || 0} tệp Word 0 byte, không có nội dung để đối chiếu. Xem tệp →`;
  $('#stat-files').textContent = dashboard.files ?? 0;
  $('#stat-safe').textContent = dashboard.safe ?? 0;
  $('#stat-alerts').textContent = dashboard.alerts ?? 0;
  $('#stat-folders').textContent = state.folders.length;
  $('#nav-folder-count').textContent = state.folders.length;
  const count = dashboard.unreadAlerts ?? dashboard.alerts ?? 0;
  $('#nav-alert-count').textContent = count;
  $('#nav-alert-count').hidden = count === 0;
  $('#notification-count').textContent = count > 99 ? '99+' : count;
  $('#notification-count').hidden = count === 0;
  $('#folder-subtitle').textContent = `${state.folders.length} vị trí · ${dashboard.files ?? 0} tập tin đang được theo dõi`;
}

function makeFolderRow(folder, manager = false) {
  const row = make('div', 'folder-row'); row.dataset.openFolder = folder.id;
  if (folder.isPaused) row.classList.add('is-paused');
  row.append(make('span', 'folder-icon', folder.isFile ? '▤' : '▣'));
  const details = make('div', 'folder-details');
  details.append(make('div', 'folder-name', pathName(folder.path)));
  const path = make('div', 'folder-path', folder.path); path.title = folder.path;
  details.append(path);
  const scanned = make('div', 'folder-scanned', `${folder.isPaused ? 'Đang tạm dừng · ' : ''}Quét gần nhất: ${folder.lastScannedAt ? formatDate(folder.lastScannedAt, true) : 'Chưa quét'}`);
  details.append(scanned); row.append(details);
  row.append(make('span', 'folder-count', folder.isFile ? 'Tệp gốc' : `${folder.fileCount} tập tin`));
  const actions = make('div', 'folder-actions');
  const scan = make('button', '', '↻'); scan.type = 'button'; scan.title = folder.isFile ? 'Quét tệp gốc' : 'Quét thư mục'; scan.setAttribute('aria-label', `Quét ${pathName(folder.path)}`); scan.dataset.action = 'scan'; scan.dataset.id = folder.id; scan.disabled = folder.isPaused;
  actions.append(scan);
  if (manager) {
    const pause = make('button', '', folder.isPaused ? '▶' : 'Ⅱ'); pause.type = 'button'; pause.title = folder.isPaused ? 'Tiếp tục giám sát' : 'Tạm dừng giám sát'; pause.setAttribute('aria-label', pause.title); pause.dataset.action = 'pause'; pause.dataset.id = folder.id; pause.dataset.paused = String(!folder.isPaused);
    const baseline = make('button', '', '⌁'); baseline.type = 'button'; baseline.title = 'Tạo lại mốc đối chiếu'; baseline.setAttribute('aria-label', `Tạo lại mốc cho ${pathName(folder.path)}`); baseline.dataset.action = 'baseline'; baseline.dataset.id = folder.id; baseline.disabled = folder.isPaused;
    const remove = make('button', '', '×'); remove.type = 'button'; remove.title = 'Ngừng giám sát'; remove.setAttribute('aria-label', `Ngừng giám sát ${pathName(folder.path)}`); remove.dataset.action = 'remove'; remove.dataset.id = folder.id;
    actions.append(pause, baseline, remove);
  }
  row.append(actions);
  if (folder.scanError) { const error = make('div', 'folder-scan-error', folder.scanError); error.title = folder.scanError; row.append(error); }
  return row;
}
function renderFolders() {
  const overview = $('#overview-folder-list'); const manager = $('#managed-folder-list');
  overview.replaceChildren(...state.folders.slice(0, 4).map(folder => makeFolderRow(folder)));
  manager.replaceChildren(...state.folders.map(folder => makeFolderRow(folder, true)));
  $('#overview-folder-empty').hidden = state.folders.length > 0;
  $('#folder-empty-manager').hidden = state.folders.length > 0;
  manager.hidden = state.folders.length === 0;
}

function activityItem(event, detailed = false) {
  const meta = eventMeta[event.kind] || { label: event.kind || 'Hoạt động', icon: '•' };
  if (detailed) {
    const row = make('div', 'history-row'); row.dataset.kind = event.kind;
    const type = make('div', 'history-type'); type.append(make('span', `event-symbol kind-${event.kind}`, meta.icon), make('span', '', meta.label));
    const file = make('div', 'history-file', pathName(event.path)); file.title = event.path;
    const folder = make('div', 'history-folder', event.folderPath || '—'); folder.title = event.folderPath || '';
    row.append(type, file, folder, make('time', 'history-time', formatDate(event.occurredAt, true)));
    return row;
  }
  const row = make('div', 'event-row'); row.append(make('span', `event-symbol kind-${event.kind}`, meta.icon));
  const body = make('div', 'event-content'); body.append(make('div', 'event-title', `${meta.label} · ${pathName(event.path)}`), make('div', 'event-detail', event.detail || event.folderPath || ''));
  row.append(body, make('time', 'event-time', formatDate(event.occurredAt))); return row;
}

function renderHistory() {
  const recent = state.events.filter(event =>
    ['locked', 'unlocked', 'added', 'modified', 'deleted', 'renamed', 'moved', 'restored', 'acknowledged', 'alert_dismissed', 'scan_error'].includes(event.kind)
  ).slice(0, 5);
  $('#overview-event-list').replaceChildren(...recent.map(event => activityItem(event)));
  $('#overview-event-empty').hidden = recent.length > 0;
  if (!$('#history-list')) return;
  const query = $('#history-search').value.trim().toLocaleLowerCase('vi'); const kind = $('#history-filter').value;
  const rows = state.events.filter(event => {
    const meta = eventMeta[event.kind] || { label: event.kind || '' };
    const text = `${event.path} ${event.folderPath || ''} ${event.detail || ''} ${meta.label}`.toLocaleLowerCase('vi');
    return (kind === 'all' || event.kind === kind) && (!query || text.includes(query));
  });
  $('#history-count').textContent = `${rows.length} sự kiện`;
  $('#history-list').replaceChildren(...rows.map(event => activityItem(event, true)));
  $('#history-empty').hidden = rows.length > 0;
}

function statusBadge(status) {
  const meta = statusMeta[status] || statusMeta.pending;
  return make('span', `file-status ${meta.className}`, meta.label);
}
const desktopProtection = location.hostname === 'fileguard.invalid';
let prompting = false;
async function promptProtection(file) {
  if (prompting) return;
  prompting = true;
  try {
    const body = file ? { folderId: Number(file.folderId), path: file.path, hash: file.hash } : {};
    const result = await api('/api/protection/prompt', { method: 'POST', body: JSON.stringify(body) });
    if (result.changed) {
      document.dispatchEvent(new Event('protection-changed'));
      await refresh({ announce: false });
      showToast(file && !file.isLocked ? 'Đã khóa. Hãy mở tệp .fguard bằng FileGuard để nhập mật khẩu.' : 'Đã mở khóa. Tệp đã giải mã nằm ở cùng thư mục.');
    }
  } catch (error) { showRequestError(error); }
  finally { prompting = false; }
}
function protectionButton(file) {
  if (!desktopProtection || ['deleted', 'pending'].includes(file.status) || file.previousPath) return null;
  const button = make('button', 'file-protection', file.isLocked ? '🔒 Mở khóa' : '🔓 Khóa');
  button.type = 'button';
  button.title = (file.isLocked ? 'Mở khóa ' : 'Khóa bằng mật khẩu ') + pathName(file.path);
  button.setAttribute('aria-label', button.title);
  button.onclick = event => { event.stopPropagation(); promptProtection(file); };
  return button;
}
function openHashComparison(file) {
  const dialog = $('#hash-dialog'), result = $('#hash-result'), input = $('#hash-input');
  const choose = $('#hash-choose'), form = $('#hash-form'), submit = $('button', form);
  $('#hash-name').textContent = pathName(file.path);
  $('#hash-path').textContent = file.path;
  $('#hash-tip').textContent = file.isLocked
    ? 'Đang khóa · So sánh với đúng bản .fguard đã gửi. Tệp đã giải mã hoặc khóa lại sẽ có mã khác.'
    : 'FileGuard tính lại SHA-256 của tệp trên máy. Tệp nhận được có thể mang tên khác.';
  input.value = '';
  input.oninput = () => { result.hidden = true; };
  result.hidden = true;
  const close = $('#hash-close');
  close.onclick = () => dialog.close();
  dialog.oncancel = event => { if (submit.disabled) event.preventDefault(); };
  function show(kind, title) {
    result.dataset.kind = kind;
    result.replaceChildren(make('strong', '', title));
    result.hidden = false;
  }
  async function compare(expectedHash) {
    if (submit.disabled) return;
    if (expectedHash !== null && !/^[0-9a-f]{64}$/i.test(expectedHash)) {
      show('error', 'Nhập đủ 64 ký tự SHA-256 gồm 0–9 và A–F.');
      input.focus();
      return;
    }
    if (expectedHash === null) input.value = '';
    choose.disabled = close.disabled = submit.disabled = input.disabled = true;
    show('working', 'Đang chờ chọn tệp hoặc tính mã SHA-256…');
    try {
      const data = await api('/api/files/compare-hash', {
        method: 'POST', body: JSON.stringify({ folderId: file.folderId, path: file.path, expectedHash })
      });
      if (!data) { result.hidden = true; return; }
      show(data.matches ? 'match' : 'error', data.matches
        ? 'Toàn vẹn · Hai mã SHA-256 trùng khớp.'
        : 'Không trùng khớp · Hai mã SHA-256 khác nhau.');
      if (data.matchesBaseline === false) result.append(make('p', 'hash-warning',
        'Tệp trên máy khác mốc đã lưu. Kết quả này chỉ đối chiếu với bản hiện tại.'));
      result.append(make('p', '', 'Tệp đang giám sát'), make('code', '', data.currentHash),
        make('p', '', data.otherPath || 'Mã bên gửi'), make('code', '', data.expectedHash));
    } catch (err) { show('error', err.message); }
    finally {
      choose.disabled = close.disabled = submit.disabled = input.disabled = false;
      if (!result.hidden) result.scrollIntoView({ block: 'nearest' });
    }
  }
  choose.onclick = () => compare(null);
  form.onsubmit = event => { event.preventDefault(); compare(input.value.trim()); };
  dialog.showModal();
  dialog.scrollTop = 0;
}

function renderFiles() {
  const query = $('#file-search').value.trim().toLocaleLowerCase('vi');
  const folder = $('#file-folder-filter').value;
  const status = $('#file-status-filter').value;
  const rows = state.files.filter(file => (folder === 'all' || file.folderId === Number(folder)) && (status === 'all' || file.status === status) && (!query || `${file.path} ${file.folderPath}`.toLocaleLowerCase('vi').includes(query)));
  $('#files-count').textContent = `${rows.length} tập tin`;
  const list = $('#files-list'); list.replaceChildren(...rows.map(file => {
    const row = make('div', 'file-row'); row.dataset.openFolder = file.folderId; row.dataset.openFile = file.path;
    const identity = make('div', 'file-identity'); identity.append(make('strong', '', pathName(file.path)));
    const path = make('span', 'file-path', file.path);
    path.title = file.path; identity.append(path);
    const checked = make('span', 'file-checked', file.lastCheckedAt ? formatDate(file.lastCheckedAt, true) : 'Chưa quét');
    const hashCell = make('div', 'file-hash-cell'); const hashValue = file.hash || file.baselineHash || '';
    const hash = make('code', 'file-hash', hashValue || '—'); hash.title = hashValue || 'Chưa có mã băm'; hashCell.append(hash);
    if (hashValue) { const copy = make('button', 'copy-hash', 'Sao chép'); copy.type = 'button'; copy.dataset.copyHash = hashValue; copy.title = 'Sao chép mã SHA-256'; hashCell.append(copy); }
    const lock = protectionButton(file);
    if (lock) hashCell.append(lock);
    if (file.status !== 'deleted' && file.status !== 'pending') {
      const compare = make('button', 'file-protection compare-hash', 'So sánh mã hash');
      compare.type = 'button';
      compare.title = 'So sánh SHA-256 của ' + pathName(file.path);
      compare.onclick = event => { event.stopPropagation(); openHashComparison(file); };
      hashCell.append(compare);
    }
    const size = make('span', 'file-size', formatSize(file.size));
    row.append(identity, hashCell, statusBadge(file.status), size, checked.cloneNode(true));
    return row;
  }));
  $('#files-empty').hidden = rows.length > 0;
  syncFolderFilter();
}
function syncFolderFilter() {
  const select = $('#file-folder-filter'); const selected = select.value;
  const options = [new Option('Tất cả thư mục', 'all'), ...state.folders.map(folder => new Option(pathName(folder.path), String(folder.id)))];
  select.replaceChildren(...options);
  if ([...select.options].some(option => option.value === selected)) select.value = selected;
}

function renderAlerts() {
  const query = $('#alert-search').value.trim().toLocaleLowerCase('vi'); const kind = $('#alert-filter').value;
  const rows = state.alerts.filter(alert => (kind === 'all' || alert.kind === kind) && `${alert.path} ${alert.previousPath || ''} ${alert.folderPath}`.toLocaleLowerCase('vi').includes(query));
  $('#alert-summary').textContent = `${state.alerts.length} cảnh báo đang mở`;
  const list = $('#alerts-list'); list.replaceChildren(...rows.map(alert => {
    const meta = eventMeta[alert.kind] || { label: alert.kind, icon: '!' };
    const row = make('article', 'alert-row'); row.dataset.openFolder = alert.folderId; row.dataset.openFile = alert.path;
    row.append(make('span', `event-symbol kind-${alert.kind}`, meta.icon));
    const body = make('div', 'alert-body');
    body.append(make('strong', '', `${relocationTitle(alert.kind, alert.previousPath, alert.path)} · ${pathName(alert.path)}`));
    if (alert.previousPath) {
      body.append(make('code', 'alert-path old-location', 'Vị trí cũ · ' + alert.previousPath),
        make('code', 'alert-path new-location', 'Vị trí mới · ' + alert.path));
    } else {
      const path = make('code', 'alert-path', alert.path); path.title = alert.path; body.append(path);
    }
    const severity = make('span', `alert-severity severity-${alert.severity || 'medium'}`, alert.severity === 'high' ? 'Mức độ cao' : 'Mức độ trung bình'); body.append(severity);
    const detail = alert.previousPath
      ? (alert.oldHash === alert.currentHash ? 'Nội dung không đổi' : 'Nội dung cũng đã thay đổi. Xác nhận đường dẫn sẽ giữ nguyên mốc nội dung cũ.')
      : alert.detail;
    body.append(make('span', 'alert-detail', `${detail} · ${formatDate(alert.occurredAt, true)}`));
    const hashes = make('div', 'alert-hashes');
    if (alert.oldHash) hashes.append(make('span', '', 'Baseline: '), make('code', '', alert.oldHash));
    if (alert.currentHash) hashes.append(make('span', '', 'Hiện tại: '), make('code', '', alert.currentHash));
    if (alert.oldHash || alert.currentHash) body.append(hashes);
    const actions = make('div', 'alert-actions');
    const accept = make('button', 'button button-primary alert-action-button', 'Chấp nhận thay đổi'); accept.type = 'button'; accept.dataset.alertId = alert.id; accept.dataset.alertAction = 'accept';
    const dismiss = make('button', 'button button-secondary alert-action-button', 'Đánh dấu đã xử lý'); dismiss.type = 'button'; dismiss.dataset.alertId = alert.id; dismiss.dataset.alertAction = 'resolve';
    if (alert.previousPath) accept.textContent = 'Chấp nhận đường dẫn mới';
    if (alert.kind === 'deleted' && state.folders.some(f => f.id === alert.folderId && f.isFile)) {
      const locate = make('button', 'button button-primary alert-action-button', 'Chọn vị trí mới');
      locate.type = 'button'; locate.dataset.alertId = alert.id; locate.dataset.alertAction = 'locate';
      actions.append(locate);
      accept.textContent = 'Xác nhận đã xóa';
      accept.classList.replace('button-primary', 'button-secondary');
    }
    actions.append(accept, dismiss); row.append(body, actions); return row;
  }));
  $('#alerts-empty').hidden = rows.length > 0;
}

function renderNotifications() {
  const list = $('#notification-items'); if (!list) return;
  list.replaceChildren();
  const latest = state.alerts.slice(0, 5);
  if (!latest.length) list.append(make('div', 'notification-empty', 'Chưa có cảnh báo đang mở.'));
  latest.forEach(alert => {
    const item = make('button', 'notification-item'); item.type = 'button'; item.dataset.alertId = alert.id;
    item.append(make('span', `notification-mark severity-${alert.severity || 'medium'}`, alert.severity === 'high' ? '!' : '•'));
    const copy = make('span', 'notification-copy'); copy.append(make('strong', '', pathName(alert.path)), make('small', '', `${eventMeta[alert.kind]?.label || alert.kind} · ${formatDate(alert.occurredAt)}`));
    item.append(copy); list.append(item);
  });
}

async function loadFiles() {
  try { state.files = await api('/api/files'); syncFolderFilter(); renderFiles(); }
  catch (error) { showRequestError(error); }
}
async function loadAlerts() {
  try { state.alerts = await api('/api/alerts'); renderAlerts(); renderNotifications(); }
  catch (error) { showRequestError(error); }
}
async function loadSettings() {
  try {
    const settings = await api('/api/settings'); state.settings = settings;
    $('#setting-interval').value = String(settings.scanIntervalMinutes);
    $('#setting-recursive').checked = settings.includeSubdirectories;
    $('#setting-startup').checked = settings.scanOnStartup;
    $('#setting-watcher').checked = settings.realTimeMonitoring;
    $('#setting-ignored-extensions').value = settings.ignoredExtensions;
    $('#settings-status').textContent = '';
  } catch (error) { showRequestError(error); }
}

async function refresh({ announce = true, notifyError = true } = {}) {
  try {
    const [dashboard, folders, events, settings, alerts] = await Promise.all([api('/api/dashboard'), api('/api/folders'), api('/api/events?limit=10000'), api('/api/settings'), api('/api/alerts')]);
    state.folders = folders; state.events = events; state.settings = settings; state.alerts = alerts;
    updateCounts(dashboard); renderFolders(); renderHistory();
    renderNotifications();
    const newestId = events[0]?.id || 0;
    if (newestId > state.latestEventId) document.dispatchEvent(new Event('fileguard-updated'));
    if (state.hasInitialData && announce && newestId > state.latestEventId) {
      const alert = events.find(event => event.id > state.latestEventId && ['added', 'modified', 'deleted', 'renamed', 'moved'].includes(event.kind));
      if (alert) showToast(`${eventMeta[alert.kind].label} · ${pathName(alert.path)}`, 'warning');
    }
    state.latestEventId = Math.max(state.latestEventId, newestId); state.hasInitialData = true; state.refreshError = '';
    if (state.view === 'files') await loadFiles();
    if (state.view === 'alerts') await loadAlerts();
  } catch (error) {
    if (!notifyError) return;
    const message = error instanceof TypeError ? 'Không thể kết nối FileGuard. Hãy kiểm tra ứng dụng đang chạy.' : error.message;
    if (message !== state.refreshError) showRequestError(error);
    state.refreshError = message;
  }
}

function openAddFolder(mode) {
  const isFile = mode === 'file';
  const panel = $('#folder-add-panel');
  if (panel.dataset.mode !== (isFile ? 'file' : 'folder')) $('#folder-path').value = '';
  panel.dataset.mode = isFile ? 'file' : 'folder';
  $('.add-panel-title strong', panel).textContent = isFile ? 'Giám sát tệp gốc' : 'Giám sát thư mục có sẵn';
  $('.add-panel-title span', panel).textContent = isFile ? 'Chọn tệp bạn sẽ sửa. FileGuard chỉ theo dõi tệp này tại đường dẫn đã chọn.' : 'FileGuard sẽ quét tập tin và tạo mã băm SHA-256 ban đầu.';
  $('.folder-options', panel).hidden = isFile;
  $('.sr-only', panel).textContent = isFile ? 'Đường dẫn tệp gốc' : 'Đường dẫn thư mục';
  $('#folder-path').placeholder = isFile ? 'Dán đường dẫn đầy đủ của tệp gốc' : 'Nhập đường dẫn thư mục';
  $('#browse-folder').textContent = isFile ? 'Chọn tệp…' : 'Chọn thư mục…';
  $('.form-hint', panel).textContent = isFile ? 'Bản hiện tại sẽ làm mốc. Sau khi bắt đầu giám sát, hãy sửa và lưu tệp ở cùng vị trí.' : 'Tập tin được xử lý cục bộ, không tải lên mạng.';
  setView('folders'); $('#folder-add-panel').hidden = false;
  $('#folder-include-subdirectories').checked = state.settings?.includeSubdirectories ?? true;
  $('#folder-ignore-temporary').checked = true;
  $('#folder-add-panel').scrollIntoView({ behavior: 'smooth', block: 'nearest' });
  setTimeout(() => $('#folder-path').focus({ preventScroll: true }), 180);
}
function confirmAction(message, title, acceptLabel) {
  const modal = $('#confirm-modal'); $('#confirm-title').textContent = title; $('#confirm-message').textContent = message;
  const accept = $('#confirm-accept'); accept.textContent = acceptLabel; modal.hidden = false;
  return new Promise(resolve => {
    const finish = result => {
      modal.hidden = true; accept.removeEventListener('click', yes); $('#confirm-cancel').removeEventListener('click', no);
      modal.removeEventListener('click', outside); document.removeEventListener('keydown', escape); resolve(result);
    };
    const yes = () => finish(true); const no = () => finish(false);
    const outside = event => { if (event.target === modal) finish(false); };
    const escape = event => { if (event.key === 'Escape') finish(false); };
    accept.addEventListener('click', yes, { once: true }); $('#confirm-cancel').addEventListener('click', no, { once: true });
    modal.addEventListener('click', outside); document.addEventListener('keydown', escape); accept.focus();
  });
}

async function browseFolder() {
  const button = $('#browse-folder');
  try {
    await withLoading(button, 'Đang mở…', async () => {
      const isFile = $('#folder-add-panel').dataset.mode === 'file';
      const result = await api('/api/browse-folder' + (isFile ? '?file=true' : ''), { method: 'POST' });
      if (result?.path) $('#folder-path').value = result.path;
      if (!result?.path && !result?.cancelled) showToast('Hãy dán đường dẫn vào ô nhập.', 'warning');
      $('#folder-path').focus();
    });
  } catch (error) { showRequestError(error); }
}
async function addFolder() {
  const path = $('#folder-path').value.trim();
  const isFile = $('#folder-add-panel').dataset.mode === 'file';
  if (!path) { showToast('Chọn hoặc nhập đường dẫn cần giám sát.', 'error'); $('#folder-path').focus(); return; }
  try {
    await withLoading($('#add-folder'), 'Đang tạo baseline…', async () => {
      await api('/api/folders', { method: 'POST', body: JSON.stringify({ path, isFile, includeSubdirectories: $('#folder-include-subdirectories').checked, ignoreTemporary: isFile || $('#folder-ignore-temporary').checked }) });
      $('#folder-path').value = ''; $('#folder-add-panel').hidden = true; $('#common-folders').hidden = true;
      await refresh({ announce: false, notifyError: false });
      if (!state.settings?.realTimeMonitoring) showToast('Đã lưu mốc. Hãy bật giám sát thời gian thực trong Cài đặt hoặc quét thủ công.', 'warning');
      else showToast(isFile ? 'Đã lưu mốc. FileGuard đang theo dõi tệp gốc.' : 'Đã quét và lưu mốc SHA-256 vào SQLite.');
    });
  } catch (error) { showRequestError(error); }
}
async function scanAll(button) {
  const previousId = state.latestEventId;
  try {
    await withLoading(button, 'Đang quét…', async () => {
      const result = await api('/api/scan', { method: 'POST' });
      await refresh({ announce: false, notifyError: false });
      if (state.view === 'files') await loadFiles(); if (state.view === 'alerts') await loadAlerts();
      const changed = state.events.some(event => event.id > previousId && ['added', 'modified', 'deleted', 'renamed', 'moved'].includes(event.kind));
      const failed = result.failedFolders > 0;
      showToast(failed ? `Đã quét ${result.scannedFolders} thư mục; ${result.failedFolders} thư mục gặp lỗi.` : changed ? 'Đã quét xong và phát hiện thay đổi tập tin.' : 'Đã quét xong tất cả thư mục.', failed ? 'error' : changed ? 'warning' : 'success');
    });
  } catch (error) { showRequestError(error); }
}
async function scanFolder(id, button) {
  const previousId = state.latestEventId;
  try {
    await withLoading(button, 'Đang quét…', async () => {
      await api(`/api/folders/${id}/scan`, { method: 'POST' });
      await refresh({ announce: false, notifyError: false });
      const changed = state.events.some(event => event.id > previousId && event.folderId === Number(id) && ['added', 'modified', 'deleted', 'renamed', 'moved'].includes(event.kind));
      showToast(changed ? 'Đã quét xong và phát hiện thay đổi.' : 'Đã quét xong.', changed ? 'warning' : 'success');
    });
  } catch (error) { showRequestError(error); }
}
async function toggleFolderMonitoring(id, paused, button) {
  try {
    await withLoading(button, paused ? 'Đang dừng…' : 'Đang tiếp tục…', async () => {
      await api(`/api/folders/${id}/pause`, { method: 'POST', body: JSON.stringify({ paused }) });
      await refresh({ announce: false, notifyError: false });
      showToast(paused ? 'Đã tạm dừng giám sát thư mục.' : 'Đã tiếp tục giám sát và đối chiếu thư mục.');
    });
  } catch (error) { showRequestError(error); }
}
async function handleAlert(id, action, button) {
  try {
    const alert = state.alerts.find(item => item.id === Number(id));
    if (action === 'locate') {
      const selected = await api('/api/browse-folder?file=true', { method: 'POST' });
      if (!selected?.path) return;
      await api(`/api/alerts/${id}/locate`, { method: 'POST', body: JSON.stringify({ path: selected.path }) });
      $('#alert-filter').value = 'all';
      await refresh({ announce: false });
      showToast('Đã đối chiếu mã SHA-256. Hãy kiểm tra và chấp nhận đường dẫn mới.');
      return;
    }
    await withLoading(button, action === 'accept' ? 'Đang cập nhật…' : 'Đang đóng…', async () => {
      await api(`/api/alerts/${id}/${action}`, { method: 'POST' });
      await refresh({ announce: false, notifyError: false }); await loadAlerts();
      if (action === 'accept' && alert?.previousPath)
        showToast('Đã cập nhật đường dẫn và giữ nguyên mốc SHA-256.');
      else showToast(action === 'accept' ? 'Đã chấp nhận trạng thái hiện tại.' : 'Đã đóng cảnh báo, giữ nguyên mốc SHA-256.');
    });
    return true;
  } catch (error) { showRequestError(error); }
}
async function resetBaseline(id, button) {
  const ok = await confirmAction('Nội dung hiện tại của thư mục sẽ trở thành mốc SHA-256 chuẩn mới.', 'Tạo lại mốc đối chiếu', 'Tạo baseline mới');
  if (!ok) return;
  try {
    await withLoading(button, 'Đang tạo…', async () => {
      await api(`/api/folders/${id}/baseline`, { method: 'POST' }); await refresh({ announce: false, notifyError: false }); showToast('Đã tạo lại baseline cho thư mục.');
    });
  } catch (error) { showRequestError(error); }
}
async function removeFolder(id) {
  const folder = state.folders.find(item => item.id === Number(id));
  const ok = await confirmAction(`Ngừng giám sát “${pathName(folder?.path || 'thư mục này')}”? Lịch sử và mốc đối chiếu riêng của thư mục sẽ bị xóa.`, 'Ngừng giám sát thư mục', 'Ngừng giám sát');
  if (!ok) return;
  try { await api(`/api/folders/${id}`, { method: 'DELETE' }); await refresh({ announce: false, notifyError: false }); showToast('Đã ngừng giám sát thư mục.'); }
  catch (error) { showRequestError(error); }
}
async function saveSettings() {
  const request = { scanIntervalMinutes: Number($('#setting-interval').value), includeSubdirectories: $('#setting-recursive').checked, scanOnStartup: $('#setting-startup').checked, realTimeMonitoring: $('#setting-watcher').checked, ignoredExtensions: $('#setting-ignored-extensions').value };
  try {
    await withLoading($('#save-settings'), 'Đang lưu…', async () => {
      state.settings = await api('/api/settings', { method: 'PUT', body: JSON.stringify(request) });
      $('#settings-status').textContent = 'Đã lưu'; showToast('Cài đặt đã được lưu và áp dụng.'); await refresh({ announce: false, notifyError: false });
      setTimeout(() => { if ($('#settings-status')) $('#settings-status').textContent = ''; }, 3000);
    });
  } catch (error) { showRequestError(error); }
}
async function baselineAll() {
  if (!state.folders.length) { showToast('Chưa có thư mục để tạo baseline.', 'warning'); return; }
  const ok = await confirmAction(`Tạo lại mốc SHA-256 cho toàn bộ ${state.folders.length} thư mục? Thay đổi hiện tại sẽ được chấp nhận.`, 'Tạo lại baseline toàn bộ', 'Tạo lại tất cả');
  if (!ok) return;
  try {
    await withLoading($('#baseline-all'), 'Đang cập nhật…', async () => {
      for (const folder of state.folders) await api(`/api/folders/${folder.id}/baseline`, { method: 'POST' });
      await refresh({ announce: false, notifyError: false }); if (state.view === 'alerts') await loadAlerts(); showToast('Đã tạo lại baseline cho tất cả thư mục.');
    });
  } catch (error) { showRequestError(error); }
}

async function exportDownload(url, fallbackName) {
  const response = await fetch(url, { method: url.includes('/backup') ? 'POST' : 'GET' });
  if (!response.ok) {
    let message = `Tải dữ liệu thất bại (${response.status}).`;
    try { const body = await response.json(); message = body.error || body.detail || message; } catch { /* Binary error body. */ }
    throw new Error(message);
  }
  const blob = await response.blob();
  const disposition = response.headers.get('content-disposition') || '';
  const filename = disposition.match(/filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i);
  const name = filename ? decodeURIComponent(filename[1] || filename[2]) : fallbackName;
  const link = document.createElement('a'); link.href = URL.createObjectURL(blob); link.download = name;
  document.body.append(link); link.click(); link.remove(); setTimeout(() => URL.revokeObjectURL(link.href), 1500);
}
async function exportHistory(button) {
  try { await withLoading(button, 'Đang xuất…', async () => { await exportDownload('/api/events/export.csv', 'fileguard-history.csv'); showToast('Đã tải lịch sử hoạt động dạng CSV.'); }); }
  catch (error) { showRequestError(error); }
}
async function clearHistory() {
  if (!state.events.length) { showToast('Lịch sử hoạt động hiện đang trống.', 'warning'); return; }
  const accepted = await confirmAction('Nhật ký lịch sử sẽ bị xóa khỏi database SQLite. Các mốc SHA-256 và cảnh báo đang mở vẫn được giữ.', 'Xóa lịch sử hoạt động', 'Xóa lịch sử');
  if (!accepted) return;
  try {
    await api('/api/events', { method: 'DELETE' });
    state.latestEventId = 0;
    await refresh({ announce: false, notifyError: false });
    showToast('Đã xóa lịch sử hoạt động.');
  } catch (error) { showRequestError(error); }
}
async function backupDatabase(button) {
  try { await withLoading(button, 'Đang sao lưu…', async () => { await exportDownload('/api/database/backup', 'fileguard-backup.db'); showToast('Đã tạo và tải bản sao lưu SQLite.'); }); }
  catch (error) { showRequestError(error); }
}

async function runQuickSearch(query) {
  const results = $('#quick-search-results');
  if (!query.trim()) { results.hidden = true; results.replaceChildren(); return; }
  try {
    const data = await api(`/api/search?q=${encodeURIComponent(query.trim())}`); results.replaceChildren();
    const entries = [
      ...data.folders.map(folder => ({ type: 'folder', label: pathName(folder.path), path: folder.path, id: folder.id })),
      ...data.files.map(file => ({ type: 'file', label: pathName(file.path), path: file.path, id: file.folderId }))
    ];
    if (!entries.length) results.append(make('div', 'quick-search-empty', 'Không tìm thấy tập tin hoặc thư mục.'));
    entries.slice(0, 10).forEach(entry => {
      const button = make('button', 'quick-result'); button.type = 'button';
      button.append(make('span', 'quick-result-icon', entry.type === 'folder' ? '▣' : '▤'));
      const body = make('span', 'quick-result-copy'); body.append(make('strong', '', entry.label), make('small', '', entry.path));
      button.append(body, make('span', 'quick-result-kind', entry.type === 'folder' ? 'Thư mục' : 'Tập tin'));
      button.addEventListener('click', async () => {
        results.hidden = true;
        if (entry.type === 'folder') { setView('folders'); return; }
        setView('files'); await loadFiles(); $('#file-search').value = entry.label; $('#file-folder-filter').value = String(entry.id); renderFiles();
      });
      results.append(button);
    });
    results.hidden = false;
  } catch (error) { results.hidden = true; showRequestError(error); }
}

function bindEvents() {
  $('#watch-original').addEventListener('click', () => openAddFolder('file'));
  $('#file-status-filter').add(new Option('Tệp Word rỗng', 'empty'));
  $('#empty-documents').addEventListener('click', () => {
    $('#file-folder-filter').value = 'all'; $('#file-search').value = '';
    $('#file-status-filter').value = 'empty'; setView('files');
  });
  $('.brand').addEventListener('click', event => { event.preventDefault(); setView('overview'); });
  $$('.nav-item').forEach(button => button.addEventListener('click', () => setView(button.dataset.view)));
  $$('[data-open-view]').forEach(button => button.addEventListener('click', () => setView(button.dataset.openView)));
  $('#show-add-folder').addEventListener('click', openAddFolder); $('#overview-add-folder').addEventListener('click', openAddFolder);
  $$('[data-trigger-add]').forEach(button => button.addEventListener('click', openAddFolder));
  $('#cancel-add-folder').addEventListener('click', () => { $('#folder-add-panel').hidden = true; $('#common-folders').hidden = true; });
  $('#browse-folder').addEventListener('click', browseFolder); $('#add-folder').addEventListener('click', addFolder);
  $('#folder-path').addEventListener('keydown', event => { if (event.key === 'Enter') addFolder(); });
  $('#scan-all').addEventListener('click', () => scanAll($('#scan-all'))); $('#scan-all-secondary').addEventListener('click', () => scanAll($('#scan-all-secondary')));
  $('#managed-folder-list').addEventListener('click', event => {
    const button = event.target.closest('button[data-action]'); if (!button) return;
    const { action, id } = button.dataset;
    if (action === 'scan') scanFolder(id, button); if (action === 'pause') toggleFolderMonitoring(id, button.dataset.paused === 'true', button); if (action === 'baseline') resetBaseline(id, button); if (action === 'remove') removeFolder(id);
  });
  $('#overview-folder-list').addEventListener('click', event => { const button = event.target.closest('button[data-action="scan"]'); if (button) scanFolder(button.dataset.id, button); });
  $('#refresh-files').addEventListener('click', loadFiles);
  $('#file-search').addEventListener('input', renderFiles); $('#file-status-filter').addEventListener('change', renderFiles); $('#file-folder-filter').addEventListener('change', renderFiles);
  $('#alerts-list').addEventListener('click', event => { const button = event.target.closest('button[data-alert-id]'); if (button) handleAlert(button.dataset.alertId, button.dataset.alertAction, button); });
  $('#files-list').addEventListener('click', async event => {
    const button = event.target.closest('button[data-copy-hash]'); if (!button) return;
    try { await navigator.clipboard.writeText(button.dataset.copyHash); showToast('Đã sao chép mã SHA-256.'); }
    catch { showToast('Không thể truy cập clipboard của trình duyệt.', 'error'); }
  });
  $('#alert-search').addEventListener('input', renderAlerts); $('#alert-filter').addEventListener('change', renderAlerts);
  $('#history-search').addEventListener('input', renderHistory); $('#history-filter').addEventListener('change', renderHistory);
  $('#clear-history').addEventListener('click', clearHistory);
  $('#export-history').addEventListener('click', () => exportHistory($('#export-history')));
  $('#save-settings').addEventListener('click', saveSettings); $('#backup-database').addEventListener('click', () => backupDatabase($('#backup-database'))); $('#baseline-all').addEventListener('click', baselineAll);
  $('#notification-button').addEventListener('click', () => { const dropdown = $('#notification-dropdown'); dropdown.hidden = !dropdown.hidden; if (!dropdown.hidden) renderNotifications(); });
  $('#notification-view-all').addEventListener('click', () => { $('#notification-dropdown').hidden = true; setView('alerts'); });
  $('#notification-items').addEventListener('click', event => { if (event.target.closest('[data-alert-id]')) { $('#notification-dropdown').hidden = true; setView('alerts'); } });
  const search = $('#quick-search');
  search.addEventListener('input', () => { clearTimeout(quickSearchTimer); quickSearchTimer = setTimeout(() => runQuickSearch(search.value), 250); });
  search.addEventListener('focus', () => { if (search.value.trim()) runQuickSearch(search.value); });
  search.addEventListener('keydown', event => { if (event.key === 'Escape') { $('#quick-search-results').hidden = true; search.blur(); } if (event.key === 'Enter') $('.quick-result')?.click(); });
  $('#quick-search-results').addEventListener('click', event => { if (event.target.closest('.quick-result')) $('#quick-search-results').hidden = true; });
  document.addEventListener('click', event => { if (!event.target.closest('.quick-search-wrap')) $('#quick-search-results').hidden = true; if (!event.target.closest('#notification-button') && !event.target.closest('#notification-dropdown')) $('#notification-dropdown').hidden = true; });
  document.addEventListener('keydown', event => { if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') { event.preventDefault(); search.focus(); } });
}

function initializeDate() {
  $('#today').textContent = new Intl.DateTimeFormat('vi-VN', { weekday: 'long', day: '2-digit', month: 'long', year: 'numeric' }).format(new Date()).toLocaleUpperCase('vi-VN');
  const fileHead = $('#view-files .files-table-head');
  fileHead.replaceChildren(...['TẬP TIN / ĐƯỜNG DẪN GỐC', 'SHA-256', 'TRẠNG THÁI', 'DUNG LƯỢNG', 'KIỂM TRA GẦN NHẤT'].map(label => make('span', '', label)));
  const historyFilter = $('#history-filter');
  historyFilter.add(new Option('Đã khóa tệp', 'locked'));
  historyFilter.add(new Option('Đã mở khóa', 'unlocked'));
  for (const filter of [$('#alert-filter'), $('#file-status-filter')]) {
    filter.add(new Option('Đổi tên', 'renamed'));
    filter.add(new Option('Di chuyển', 'moved'));
  }
  historyFilter.add(new Option('Tệp di chuyển', 'moved'));
  for (const [value, label] of [['manual_scan', 'Quét thủ công'], ['automatic_scan', 'Quét tự động'], ['startup_scan', 'Quét khi khởi động'], ['realtime_scan', 'Quét theo sự kiện'], ['settings_scan', 'Quét sau khi đổi ngoại lệ'], ['folder_added', 'Thêm thư mục'], ['folder_removed', 'Gỡ thư mục'], ['folder_paused', 'Tạm dừng thư mục'], ['folder_resumed', 'Tiếp tục thư mục'], ['acknowledged', 'Chấp nhận thay đổi'], ['alert_dismissed', 'Đóng cảnh báo'], ['settings_saved', 'Lưu cài đặt'], ['database_backup', 'Sao lưu database'], ['scan_error', 'Lỗi quét']]) historyFilter.add(new Option(label, value));
}
function startDashboard() {
  initializeDate();
  bindEvents();
  startDownloadReview();
  refresh({ announce: false });
  setInterval(() => refresh({ announce: true }), 5000);
}
