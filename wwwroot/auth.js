function showAuth(initialError = '') {
  const screen = document.querySelector('#auth');
  const find = selector => screen.querySelector(selector);
  const form = find('#auth-form'), name = find('#auth-name'), password = find('#auth-password');
  const repeat = find('#auth-repeat'), remember = find('#auth-remember'), caps = find('#auth-caps');
  const error = find('#auth-error'), submit = find('#auth-submit'), change = find('#auth-switch');
  const theme = find('#auth-theme');
  let registering = false;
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
  find('#auth-help').onclick = () => find('#auth-guide').showModal();

  function showPassword(button, visible) {
    const input = button.previousElementSibling;
    input.type = visible ? 'text' : 'password';
    button.setAttribute('aria-pressed', String(visible));
    button.title = (visible ? 'Ẩn' : 'Hiện') + (input === repeat ? ' mật khẩu xác nhận' : ' mật khẩu');
  }
  const toggles = screen.querySelectorAll('.auth-reveal');
  for (const button of toggles) {
    showPassword(button, false);
    button.onclick = () => showPassword(button, button.previousElementSibling.type === 'password');
  }
  for (const field of [password, repeat]) {
    field.onkeyup = field.onkeydown = event => { caps.hidden = !event.getModifierState('CapsLock'); };
    field.onblur = () => { caps.hidden = true; };
  }
  function clearError() {
    error.textContent = '';
    for (const field of [name, password, repeat]) {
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
  const action = () => registering ? 'Tạo tài khoản' : 'Đăng nhập';
  change.onclick = () => {
    registering = !registering;
    clearError();
    find('#auth-title').textContent = submit.firstChild.textContent = action();
    find('#auth-intro').textContent = registering ? 'Đăng ký tài khoản FileGuard trên máy này.' : 'Chào mừng bạn trở lại FileGuard.';
    find('.auth-switch span').textContent = registering ? 'Đã có tài khoản?' : 'Chưa có tài khoản?';
    change.textContent = registering ? 'Đăng nhập' : 'Đăng ký';
    find('#auth-options').hidden = registering;
    find('#auth-repeat-field').hidden = repeat.disabled = !registering;
    repeat.required = registering;
    name.placeholder = registering ? 'Từ 3 đến 32 ký tự' : 'Nhập tên đăng nhập';
    password.placeholder = registering ? 'Từ 8 đến 128 ký tự' : 'Nhập mật khẩu';
    password.autocomplete = registering ? 'new-password' : 'current-password';
    password.value = repeat.value = '';
    toggles.forEach(button => showPassword(button, false));
    name.focus();
    name.select();
  };
  form.onsubmit = async event => {
    event.preventDefault();
    if (submit.disabled) return;
    clearError();
    const username = name.value.trim();
    if (!username) return invalid(name, 'Hãy nhập tên đăng nhập.');
    if (registering && (username.length < 3 || username.length > 32))
      return invalid(name, 'Tên đăng nhập cần từ 3 đến 32 ký tự.');
    if (!password.value) return invalid(password, 'Hãy nhập mật khẩu.');
    if (registering && (password.value.length < 8 || password.value.length > 128))
      return invalid(password, 'Mật khẩu cần từ 8 đến 128 ký tự.');
    if (registering && repeat.value !== password.value)
      return invalid(repeat, 'Mật khẩu xác nhận chưa khớp.');

    submit.disabled = change.disabled = name.readOnly = password.readOnly = repeat.readOnly = true;
    submit.firstChild.textContent = registering ? 'Đang tạo tài khoản…' : 'Đang đăng nhập…';
    try {
      await api(registering ? '/api/auth/register' : '/api/auth/login', {
        method: 'POST', body: JSON.stringify({ name: username, password: password.value })
      });
      if (!registering && remember.checked) {
        try { localStorage.setItem(savedNameKey, username); } catch {}
      }
      location.reload();
    } catch (err) {
      submit.disabled = change.disabled = name.readOnly = password.readOnly = repeat.readOnly = false;
      submit.firstChild.textContent = action();
      error.textContent = err instanceof TypeError ? 'Không kết nối được với FileGuard. Hãy thử lại.' : err.message;
      if (!registering) { password.focus(); password.select(); }
    }
  };
  screen.hidden = false;
  error.textContent = initialError;
  const art = document.createElement('script');
  art.src = '/landscape.js?v=1';
  document.head.append(art);
}
