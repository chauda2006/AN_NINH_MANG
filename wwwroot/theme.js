// Chế độ sáng / tối, ghi nhớ trên trình duyệt này.
(() => {
  let select;
  function apply(theme) {
    document.documentElement.dataset.theme = theme;
    if (select) select.value = theme;
  }
  window.setFileGuardTheme = theme => {
    apply(theme);
    try { localStorage.setItem('fg-theme', theme); } catch {}
  };
  let saved = 'light';
  try { saved = localStorage.getItem('fg-theme') || 'light'; } catch {}
  apply(saved);
  document.addEventListener('DOMContentLoaded', () => {
    const card = document.querySelector('.setting-extensions');
    if (!card) return;
    const row = document.createElement('div'); row.className = 'setting-row';
    row.innerHTML = '<div><strong>Giao diện</strong><span>Chọn chế độ sáng hoặc tối.</span></div><select aria-label="Giao diện"><option value="light">Sáng</option><option value="dark">Tối</option></select>';
    select = row.querySelector('select'); select.value = document.documentElement.dataset.theme;
    select.onchange = () => window.setFileGuardTheme(select.value);
    document.querySelector('.setting-extensions').before(row);
  });
})();
