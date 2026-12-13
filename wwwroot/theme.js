// Chế độ sáng / tối, ghi nhớ trên trình duyệt này.
(() => {
  const apply = theme => { document.documentElement.dataset.theme = theme; };
  let saved = 'light';
  try { saved = localStorage.getItem('fg-theme') || 'light'; } catch {}
  apply(saved);
  document.addEventListener('DOMContentLoaded', () => {
    const card = document.querySelector('.setting-extensions');
    if (!card) return;
    const row = document.createElement('div'); row.className = 'setting-row';
    row.innerHTML = '<div><strong>Giao diện</strong><span>Chọn chế độ sáng hoặc tối.</span></div><select aria-label="Giao diện"><option value="light">Sáng</option><option value="dark">Tối</option></select>';
    const select = row.querySelector('select'); select.value = saved;
    select.onchange = () => { apply(select.value); try { localStorage.setItem('fg-theme', select.value); } catch {} };
    document.querySelector('.setting-extensions').before(row);
  });
})();
