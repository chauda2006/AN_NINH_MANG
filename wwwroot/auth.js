function showAuth(initialError = '') {
  const screen = document.querySelector('#auth');
  const find = selector => screen.querySelector(selector);
  const form = find('#auth-form'), name = find('#auth-name'), password = find('#auth-password');
  const repeat = find('#auth-repeat'), remember = find('#auth-remember'), caps = find('#auth-caps');
  const error = find('#auth-error'), submit = find('#auth-submit'), change = find('#auth-switch');
  const theme = find('#auth-theme');
  const email = find('#auth-email'), code = find('#auth-code'), resend = find('#auth-resend');
  const recover = find('#auth-recover'), status = find('#auth-status');
  const current = find('#auth-current'), direct = find('#auth-change');
  let mode = 'login', busy = false, cooldown = 0, timer;
  const savedNameKey = 'fg-remembered-name';
  try {
    name.value = localStorage.getItem(savedNameKey) || '';
    remember.checked = Boolean(name.value);
  } catch { remember.disabled = true; }
  remember.onchange = () => {
    if (!remember.checked) {
      try { localStorage.removeItem(savedNameKey); } catch {}
    }
  };

  function updateThemeLabel() {
    theme.title = document.documentElement.dataset.theme === 'dark' ? 'Dùng giao diện sáng' : 'Dùng giao diện tối';
    theme.setAttribute('aria-label', theme.title);
  }
  theme.onclick = () => {
    window.setFileGuardTheme(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark');
    updateThemeLabel();
  };
  updateThemeLabel();


  function showPassword(button, visible) {
    const input = button.previousElementSibling;
    input.type = visible ? 'text' : 'password';
    button.setAttribute('aria-pressed', String(visible));
    button.title = (visible ? 'Ẩn' : 'Hiện') + (input === repeat ? ' mật khẩu xác nhận' : input === current ? ' mật khẩu hiện tại' : ' mật khẩu');
  }
  const toggles = screen.querySelectorAll('.auth-reveal');
  for (const button of toggles) {
    showPassword(button, false);
    button.onclick = () => showPassword(button, button.previousElementSibling.type === 'password');
  }
  for (const field of [current, password, repeat]) {
    field.onkeyup = field.onkeydown = event => { caps.hidden = !event.getModifierState('CapsLock'); };
    field.onblur = () => { caps.hidden = true; };
  }
  function clearError() {
    error.textContent = '';
    for (const field of [name, email, code, current, password, repeat]) {
      field.removeAttribute('aria-invalid');
      field.removeAttribute('aria-describedby');
    }
  }
  function invalid(field, message) {
    error.textContent = message;
    field.setAttribute('aria-invalid', 'true');
    field.setAttribute('aria-describedby', 'auth-error');
    field.focus();
  }
  form.addEventListener('input', clearError);
  const labels = {
    login: ['Đăng nhập', 'Chào mừng bạn trở lại FileGuard.', 'Đăng nhập'],
    register: ['Tạo tài khoản', 'Dùng Gmail của bạn để nhận mã khi cần đổi mật khẩu.', 'Tạo tài khoản'],
    request: ['Quên mật khẩu?', 'Nhập tên đăng nhập để nhận mã qua Gmail đã liên kết với tài khoản này.', 'Gửi mã qua Gmail'],
    change: ['Đổi mật khẩu', 'Dùng mật khẩu hiện tại để đổi trực tiếp.', 'Đổi mật khẩu'],
    reset: ['Đặt lại mật khẩu', 'Nếu tài khoản đã liên kết Gmail, hãy kiểm tra hộp thư và thư rác. Mã có hiệu lực trong 5 phút.', 'Đặt lại mật khẩu']
  };

  function setMode(next) {
    mode = next;
    clearError();
    status.textContent = '';
    const login = mode === 'login', request = mode === 'request', reset = mode === 'reset';
    const [title, intro, action] = labels[mode];
    find('#auth-title').textContent = title;
    find('#auth-intro').textContent = intro;
    submit.firstChild.textContent = action;
    find('.auth-switch span').textContent = login ? 'Chưa có tài khoản?' : mode === 'register' ? 'Đã có tài khoản?' : '';
    change.textContent = login ? 'Đăng ký' : mode === 'register' ? 'Đăng nhập' : 'Quay lại đăng nhập';
    find('#auth-options').hidden = !login;
    find('#auth-alternative').hidden = !request && !reset;
    find('#auth-name').closest('.auth-field').hidden = reset;
    find('label[for="auth-password"]').textContent = reset || mode === 'change' ? 'Mật khẩu mới' : 'Mật khẩu';
    for (const [field, show] of [[email, mode === 'register'], [code, reset], [current, mode === 'change'], [password, !request], [repeat, !login && !request]]) {
      field.closest('.auth-field').hidden = field.disabled = !show;
      field.required = show;
    }
    password.autocomplete = login ? 'current-password' : 'new-password';
    password.placeholder = login ? 'Nhập mật khẩu' : 'Từ 8 đến 128 ký tự';
    name.placeholder = mode === 'register' ? 'Từ 3 đến 32 ký tự' : 'Nhập tên đăng nhập';
    current.value = password.value = repeat.value = code.value = '';
    if (login) email.value = '';
    caps.hidden = true;
    toggles.forEach(button => showPassword(button, false));
    (reset ? code : name).focus();
    if (!reset) name.select();
  }
  change.onclick = () => setMode(mode === 'login' ? 'register' : 'login');
  recover.onclick = () => {
    setMode('request');
    if (name.value.trim().length >= 3 && name.value.trim().length <= 32) sendCode();
  };
  direct.onclick = () => setMode('change');

  function updateResend() {
    const left = Math.ceil((cooldown - Date.now()) / 1000);
    resend.disabled = busy || left > 0;
    resend.textContent = left > 0 ? 'Gửi lại sau ' + left + 's' : 'Gửi lại mã';
    if (left <= 0) clearInterval(timer);
  }
  function loading(value) {
    busy = value;
    submit.disabled = change.disabled = direct.disabled = recover.disabled = value;
    for (const field of [name, email, password, repeat, code]) field.readOnly = value;
    submit.firstChild.textContent = value ? 'Đang xử lý…' : labels[mode][2];
    updateResend();
  }
  const post = (path, body) => api('/api/auth/' + path, { method: 'POST', body: JSON.stringify(body) });
  function fail(err) {
    error.textContent = err instanceof TypeError ? 'Không kết nối được với FileGuard. Hãy thử lại.' : err.message;
  }
  async function sendCode() {
    clearError();
    status.textContent = '';
    loading(true);
    try {
      await post('request-code', { name: name.value.trim() });
      const again = mode === 'reset';
      cooldown = Date.now() + 60000;
      clearInterval(timer);
      timer = setInterval(updateResend, 1000);
      setMode('reset');
      if (again) status.textContent = 'Đã yêu cầu gửi lại. Hãy dùng mã mới nhất.';
    } catch (err) { fail(err); }
    finally { loading(false); }
  }
  resend.onclick = sendCode;

  form.onsubmit = async event => {
    event.preventDefault();
    if (busy) return;
    clearError();
    status.textContent = '';
    const username = name.value.trim();
    if (!username) return invalid(name, 'Hãy nhập tên đăng nhập.');
    if (mode === 'register' && (username.length < 3 || username.length > 32))
      return invalid(name, 'Tên đăng nhập cần từ 3 đến 32 ký tự.');
    if (!email.disabled && (!email.validity.valid || !/^[^@\s]+@gmail\.com$/i.test(email.value.trim())))
      return invalid(email, 'Hãy nhập địa chỉ @gmail.com hợp lệ.');
    if (mode === 'request') return sendCode();
    if (mode === 'reset' && !/^[0-9]{6}$/.test(code.value.trim()))
      return invalid(code, 'Nhập đủ 6 chữ số trong thư xác nhận.');
    if (mode === 'change' && !current.value) return invalid(current, 'Hãy nhập mật khẩu hiện tại.');
    if (!password.value) return invalid(password, 'Hãy nhập mật khẩu.');
    if (mode !== 'login' && (password.value.length < 8 || password.value.length > 128))
      return invalid(password, 'Mật khẩu cần từ 8 đến 128 ký tự.');
    if (mode !== 'login' && repeat.value !== password.value)
      return invalid(repeat, 'Mật khẩu xác nhận chưa khớp.');

    loading(true);
    try {
      const data = { name: username, password: password.value };
      if (mode === 'change') data.currentPassword = current.value;
      if (mode === 'register') data.email = email.value.trim();
      if (mode === 'reset') data.code = code.value.trim();
      await post(mode, data);
      if (mode === 'reset' || mode === 'change') {
        setMode('login');
        status.textContent = 'Đã đổi mật khẩu. Hãy đăng nhập bằng mật khẩu mới.';
        password.focus();
        return;
      }
      if (mode === 'login' && remember.checked) {
        try { localStorage.setItem(savedNameKey, username); } catch {}
      }
      location.reload();
    } catch (err) {
      fail(err);
      if (mode === 'login') { password.focus(); password.select(); }
    } finally { loading(false); }
  };
  screen.hidden = false;
  error.textContent = initialError;
  try {
    if (sessionStorage.getItem('fg-password-changed')) {
      sessionStorage.removeItem('fg-password-changed');
      status.textContent = 'Đã đổi mật khẩu. Hãy đăng nhập bằng mật khẩu mới.';
    }
  } catch {}
  const art = document.createElement('script');
  art.src = '/landscape.js?v=1';
  document.head.append(art);
}

function setupGmail(me) {
  const section = $('#gmail-settings'), form = $('#gmail-link');
  const message = $('[role=status]', section);
  const update = () => {
    form.hidden = me.hasEmail;
    if (me.hasEmail) $('p', section).textContent = 'Đã liên kết Gmail. Khi quên mật khẩu, bạn có thể yêu cầu mã từ màn hình đăng nhập.';
  };
  section.hidden = false;
  update();
  const passwordForm = $('#account-change');
  passwordForm.onsubmit = async event => {
    event.preventDefault();
    const [current, password, repeat] = $$('input', passwordForm);
    const feedback = $('#account-password [role=alert]'), submit = $('button', passwordForm);
    if (submit.disabled) return;
    if (password.value !== repeat.value) { feedback.textContent = 'Mật khẩu xác nhận chưa khớp.'; repeat.focus(); return; }
    feedback.textContent = '';
    submit.disabled = true;
    try {
      await api('/api/auth/change', { method: 'POST', body: JSON.stringify({
        name: me.name, currentPassword: current.value, password: password.value
      }) });
      passwordForm.reset();
      try { sessionStorage.setItem('fg-password-changed', '1'); } catch {}
      location.reload();
    } catch (err) { feedback.textContent = err.message; }
    finally { submit.disabled = false; }
  };
  form.onsubmit = async event => {
    event.preventDefault();
    const email = $('input[type=email]', form), password = $('input[type=password]', form);
    const submit = $('button', form);
    if (submit.disabled) return;
    submit.disabled = true;
    try {
      await api('/api/account/link-gmail', { method: 'POST', body: JSON.stringify({ email: email.value, password: password.value }) });
      me.hasEmail = true;
      update();
      message.textContent = '';
    } catch (err) { message.textContent = err.message; }
    finally { password.value = ''; submit.disabled = false; }
  };
}
