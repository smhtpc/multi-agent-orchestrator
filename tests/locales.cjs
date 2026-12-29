const vm = require('node:vm'), fs = require('node:fs'), assert = require('node:assert/strict');
const packs = Object.fromEntries(fs.readdirSync('src/App/locales').map(file => [file.slice(0, -5), JSON.parse(fs.readFileSync('src/App/locales/' + file, 'utf8'))]));
const languages = Object.fromEntries(Object.entries(packs).map(([k, v]) => [k, v.name]));
for (const [code, {messages}] of Object.entries(packs)) {
  const empty = () => {};
  const elements = {};
  const document = {
    createElement: () => ({ setAttribute: empty }),
    documentElement: {dataset: {}}, body: {}, title: '', cookie: '',
    getElementById: id => elements[id] ??= { value: '', dataset: {}, setAttribute: empty, append: empty, addEventListener: empty, showModal: empty },
    addEventListener: empty, querySelector: () => ({append: empty}), querySelectorAll: () => [], createTreeWalker: () => ({ nextNode: () => false })
  };
  const ctx = vm.createContext({
    innerWidth: 1400, window: { localeData: { languages, messages, code } }, document, NodeFilter: {SHOW_TEXT: 4},
    matchMedia: () => ({addEventListener: empty}), setInterval: empty, EventSource: class { addEventListener() {} }
  });
  for (const file of ['theme', 'i18n', 'app', 'panel']) vm.runInContext(fs.readFileSync('src/App/wwwroot/' + file + '.js','utf8'),ctx,{filename:file+'.js'});
  assert.equal(document.documentElement.lang, code);
  assert.equal(document.documentElement.dir, code === 'ar' ? 'rtl' : 'ltr');
  assert(elements.settingsBtn.innerHTML.includes(messages.Ayarlar));
  if (['zh', 'hi', 'ar'].includes(code)) {
    const script = {zh: /\p{Script=Han}/u, hi: /\p{Script=Devanagari}/u, ar: /\p{Script=Arabic}/u}[code];
    for (const [key, value] of Object.entries(messages)) assert(script.test(value), code + ' ' + key);
  }
  for (const tab of ['general', 'connections', 'models', 'team']) {
    vm.runInContext("S.settings.language = uiLocale",ctx);
    ctx.settingsDialog(tab);
    assert(!elements.dlg.innerHTML.includes('undefined'));
    if (tab === 'general') assert(elements.dlg.innerHTML.includes('value="' + code + '" selected'));
  }
  assert.equal(ctx.L('fallback {0}', '$&'), 'fallback $&');
  const evaluate = source => vm.runInContext(source, ctx);
  evaluate(`S.accounts = [{provider:'claude',active:true,status:'ready'}];
    S.providers = [{id:'claude',name:'Claude'}];
    S.settings.leadModel = {claude:'claude-sonnet'};
    S.settings.leadEffort = {claude:'high'};
    S.models.claude = {models:[{id:'claude-sonnet',label:'Sonnet',efforts:['low','medium','high']}]};`);
  elements.effortBtn.onclick();
  for (const level of ['Low','Medium','High']) assert(elements.dlg.innerHTML.includes('>' + level + '</option>'));
  assert.equal(evaluate("modelInfo({provider:'claude',model:'claude-sonnet',effort:'high'})"),'Sonnet · High');
  assert.equal(evaluate("S.tabs.includes('office')"), false);
  evaluate(`S.office = true;
    S.agents.set('test', {agentId:'test', name:'Claude', provider:'claude', state:'coding', model:'claude-sonnet', effort:'high', text:'searching <index>'});
    S.focusAgent = 'test';
    S.conv = {messages:[{agentId:'test', question:{state:'open'}, text:'Which database?'}]};
    showAgent();`);
  assert(elements.agentSummary.innerHTML.includes(messages['Yanıtınızı bekliyor']));
  assert(elements.agentSummary.innerHTML.includes('searching &lt;index&gt;'));
  assert(elements.agentSummary.innerHTML.includes('Which database?'));
  assert(elements.agentSummary.innerHTML.includes('Sonnet · High'));
  if (code === 'tr') {
    assert.match(evaluate("quotaLine({id:'daily',usedPercent:87,resetsAt:new Date(Date.now()+37*60000).toISOString()})"), /^Günlük %13 – 37 dk sonra sıfırlanır$/);
  }
  console.log(code, 'OK');
}


