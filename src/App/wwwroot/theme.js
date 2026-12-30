/* Set before the first paint. Kept in a cookie because the app's port, and with it localStorage, changes at every start. */
const pref = (k, v) => v === undefined ? document.cookie.match(`(?:^|; )${k}=([^;]*)`)?.[1] ?? '' : void (document.cookie = `${k}=${v}; max-age=31536000; path=/; samesite=strict`);
const sysDark = matchMedia('(prefers-color-scheme: dark)'), isDark = () => (pref('theme') || (sysDark.matches ? 'dark' : 'light')) === 'dark';
function applyTheme() { const t = pref('theme'); if (t) document.documentElement.dataset.theme = t; else delete document.documentElement.dataset.theme; const color = isDark() ? '#181818' : '#f7f7f7'; document.querySelector('meta[name=theme-color]').content = color; window.appWindow?.send({ dark: isDark(), color, theme: pref('theme') }); }
applyTheme();
