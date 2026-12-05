// Light / dark mode, as in Fuel Intake. The choice ("light", "dark" or "system") is kept in this computer's browser
// storage (WebView2 keeps it in %LOCALAPPDATA%, so new versions remember it). Loaded in <head>, so it's applied
// before anything is drawn.
(function () {
  const key = 'nekcaCrm.theme';
  const media = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;
  const read = () => { try { return localStorage.getItem(key) || 'system'; } catch { return 'system'; } };
  const apply = () => {
    const mode = read();
    const dark = mode === 'dark' || (mode === 'system' && media && media.matches);
    document.documentElement.dataset.theme = dark ? 'dark' : 'light';
  };
  apply();
  if (media && media.addEventListener) media.addEventListener('change', apply);
  window.nekcaCrmTheme = {
    get: read,
    set(mode) { try { localStorage.setItem(key, mode); } catch { } apply(); return document.documentElement.dataset.theme; },
  };
})();
