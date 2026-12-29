// Run before rendering any user content. Only the initial static markup is translated here.
const { code: uiLocale, languages, messages: translations } = window.localeData;
function L(key, ...values) {
  const translated = Object.hasOwn(translations, key) ? translations[key] : null;
  // UI messages are plain text. Never accept markup or attribute delimiters from a pack.
  const text = translated?.trim() && !/[<"]/.test(translated) ? translated : key;
  return text.replace(/\{(\d+)\}/g, (match, i) => values[i] ?? match);
}
function localizeMarkup(doc) {
  doc.documentElement.lang = uiLocale;
  doc.documentElement.dir = /^(ar|fa|he|ur)(-|$)/i.test(uiLocale) ? 'rtl' : 'ltr';
  doc.title = L(doc.title);
  const nodes = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT);
  while (nodes.nextNode()) {
    const node = nodes.currentNode;
    if (node.data.trim() && !node.parentElement.matches('script,style')) node.data = L(node.data.trim());
  }
  for (const attr of ['aria-label', 'title', 'data-tip', 'placeholder', 'alt'])
    for (const el of doc.querySelectorAll('[' + attr + ']')) el.setAttribute(attr, L(el.getAttribute(attr)));
}
localizeMarkup(document);
