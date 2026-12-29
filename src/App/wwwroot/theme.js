/* Set before the first paint. Kept in a cookie because the app's port, and with it localStorage, changes at every start. */
const pref = (k, v) => v === undefined ? document.cookie.match(`(?:^|; )${k}=([^;]*)`)?.[1] ?? '' : void (document.cookie = `${k}=${v}; max-age=31536000; path=/; samesite=strict`);
const sysDark = matchMedia('(prefers-color-scheme: dark)'), isDark = () => (pref('theme') || (sysDark.matches ? 'dark' : 'light')) === 'dark';
function applyTheme() { const t = pref('theme'); if (t) document.documentElement.dataset.theme = t; else delete document.documentElement.dataset.theme; document.querySelector('meta[name=theme-color]').content = isDark() ? '#181818' : '#f7f7f7'; }
applyTheme();
