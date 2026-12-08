const bridge = window.chrome?.webview;
const byId = id => document.getElementById(id);
const send = (action, data = {}) => bridge?.postMessage({ action, ...data });
let settings;
let noticeTimer;
let receivedSettings = false;
let domains = [];
let diagnosticsTimer;
let diagnosticSnapshot;
let diagnosticsJson;
const diagnosticLevels = { info: '信息', warning: '警告', error: '错误' };
const diagnosticTime = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium', hourCycle: 'h23' });

byId('run-self-check').onclick = () => send('self-check');
byId('check-updates').onclick = () => send('check-updates');
byId('install-update').onclick = () => send('install-update');
byId('diagnostic-search').oninput = showDiagnostics;
byId('diagnostic-level').onchange = showDiagnostics;

function showDiagnostics() {
  if (!diagnosticSnapshot) return;
  const { entries, storageUnavailable } = diagnosticSnapshot;
  const level = byId('diagnostic-level').value;
  const query = byId('diagnostic-search').value.trim().toLocaleLowerCase();
  const filtered = entries.filter(item => (!level || item.level === level) &&
    [item.category, item.message, item.detail].some(text => text.toLocaleLowerCase().includes(query)));
  const summary = entries.length === 0 ? '暂无日志' : filtered.length === 0 ? '没有匹配的日志' : `显示 ${filtered.length} / ${entries.length} 条`;
  byId('diagnostic-status').textContent = storageUnavailable ? `${summary} · 本地日志暂时无法保存` : summary;
  byId('diagnostic-entries').replaceChildren(...filtered.map(item => {
    const row = document.createElement('li');
    const time = document.createElement('time');
    time.dateTime = item.time;
    time.textContent = diagnosticTime.format(new Date(item.time));
    const badge = document.createElement('span');
    badge.className = 'diagnostic-level';
    badge.dataset.level = item.level;
    badge.textContent = diagnosticLevels[item.level];
    const body = document.createElement('div');
    const category = document.createElement('span');
    category.className = 'diagnostic-category';
    category.textContent = item.category;
    const message = document.createElement('p');
    message.textContent = item.message;
    body.append(category, message);
    if (item.detail) {
      const detail = document.createElement('p');
      detail.className = 'hint';
      detail.textContent = item.detail;
      body.append(detail);
    }
    row.append(time, badge, body);
    return row;
  }));
}

function showSelfCheck({ running, checkedAt, items }) {
  byId('run-self-check').disabled = running;
  const time = checkedAt ? new Date(checkedAt).toLocaleString() : '';
  byId('self-check-status').textContent = running ? '正在自检' : time ? '上次自检 ' + time : '等待自检';
  byId('self-check-results').replaceChildren(...items.map(item => {
    const row = document.createElement('li');
    const name = document.createElement('strong');
    const detail = document.createElement('span');
    name.textContent = item.name + (item.ok ? ' · 通过' : ' · 待检查');
    detail.textContent = item.detail;
    row.append(name, detail);
    return row;
  }));
}

function showUpdate({ version, message, checking, available, canInstall }) {
  byId('app-version').textContent = version;
  byId('update-status').textContent = message;
  byId('check-updates').disabled = checking;
  byId('install-update').hidden = !available || !canInstall;
  byId('install-update').disabled = checking;
}

function navigate(page) {
  clearInterval(diagnosticsTimer);
  for (const panel of document.querySelectorAll('.page')) panel.hidden = panel.id !== page;
  for (const link of document.querySelectorAll('nav [data-page]')) {
    if (link.dataset.page === page) link.setAttribute('aria-current', 'page');
    else link.removeAttribute('aria-current');
  }
  byId(page + '-title').setAttribute('tabindex', '-1');
  byId(page + '-title').focus();
  if (page === 'diagnostics') {
    send('diagnostics');
    diagnosticsTimer = setInterval(() => send('diagnostics'), 2500);
  }
}

document.addEventListener('click', event => {
  const page = event.target.closest('[data-page]');
  if (page) {
    navigate(page.dataset.page);
    if (page.dataset.page === 'oopz') requestDirectory();
  }
  const login = event.target.closest('[data-login]');
  if (login) send('login', { site: login.dataset.login });
});

byId('refresh').onclick = () => send('refresh');
byId('open-client').onclick = () => send('open-client');
byId('login-oopz').onclick = () => send('login-oopz');
byId('identify-b').onclick = () => send('identify-b');
byId('discover-rooms').onclick = requestDirectory;
byId('domain').onchange = () => updateChannels(byId('domain').value);
byId('choose-client').onclick = () => send('choose-client');
byId('stop').onclick = () => send('stop');
for (const action of ['minimize-client', 'close-client', 'quit-client']) byId(action).onclick = () => send(action);
byId('request-form').onsubmit = event => {
  event.preventDefault();
  send('play', { request: byId('request').value, site: byId('request-site').value, mode: event.submitter?.value || 'broadcast' });
};
byId('settings-form').onsubmit = event => {
  event.preventDefault();
  const form = Object.fromEntries(new FormData(event.target));
  const domainLabel = domains.find(domain => domain.id === form.domain)?.name || (form.domain === settings.domain ? settings.domainLabel : '');
  send('save', { settings: { ...settings, ...form, domainLabel, autoStart: byId('autoStart').checked } });
};
byId('source-form').onsubmit = event => {
  event.preventDefault();
  send('save-source', { site: byId('default-site').value });
};
byId('app-settings-form').onsubmit = event => {
  event.preventDefault();
  send('save-app', { startWithWindows: byId('start-with-windows').checked, startInTray: byId('start-in-tray').checked, continueBilibili: byId('end-continue').checked });
};

function updateSettings({ settings: values, configured, startupEnabled }) {
  settings = values;
  for (const field of ['broadcastAccount', 'broadcastAccountId', 'clientPath']) byId(field).value = values[field] || '';
  updateDirectory(values.domain);
  byId('autoStart').checked = values.autoStart;
  byId('default-site').value = byId('request-site').value = values.site;
  byId('text-value').textContent = values.textChannel || '未配置';
  byId('voice-value').textContent = values.voiceChannel || '未配置';
  byId('site-value').textContent = values.site === 'tencent' ? '腾讯视频' : 'B 站';
  byId('setup-note').hidden = configured;
  byId('start-with-windows').checked = startupEnabled;
  byId('start-in-tray').checked = values.startInTray;
  byId(values.continueBilibili ? 'end-continue' : 'end-stop').checked = true;
  if (!receivedSettings && !configured) {
    navigate('oopz');
    byId('domain').focus();
  }
  if (!receivedSettings) requestDirectory();
  receivedSettings = true;
}

function requestDirectory() {
  byId('directory-status').textContent = '正在识别域和频道…';
  send('discover-rooms');
}

function setOptions(id, placeholder, entries, value) {
  const select = byId(id);
  select.replaceChildren(new Option(placeholder, ''));
  const unique = new Set();
  for (const [entry, label] of entries) {
    if (!entry || unique.has(entry)) continue;
    unique.add(entry);
    select.add(new Option(label, entry));
  }
  select.value = unique.has(value) ? value : '';
}

function updateDirectory(keepDomain = byId('domain').value, keepChannels = false) {
  const entries = domains.map(domain => [domain.id, domain.name === domain.id ? domain.id : domain.name + '（' + domain.id + '）']);
  if (settings?.domain && !domains.some(domain => domain.id === settings.domain)) {
    entries.push([settings.domain, (settings.domainLabel || settings.domain) + '（已保存）']);
  }
  setOptions('domain', '选择已识别的域', entries, keepDomain);
  updateChannels(byId('domain').value, keepChannels);
}

function updateChannels(domainId, keep = false) {
  const active = domains.find(domain => domain.id === domainId);
  const saved = settings?.domain === domainId ? settings : null;
  const texts = [...(active?.textChannels || []), saved?.textChannel].filter(Boolean);
  const voices = [...(active?.voiceChannels || []), saved?.voiceChannel].filter(Boolean);
  setOptions('textChannel', '请选择文字频道', texts.map(item => [item, item]), keep ? byId('textChannel').value : saved?.textChannel);
  setOptions('voiceChannel', '请选择语音频道', voices.map(item => [item, item]), keep ? byId('voiceChannel').value : saved?.voiceChannel);
}

function updateStatus(values) {
  byId('rail-state').textContent = values.commandConnected ? '指令监听中' : '指令未连接';
  byId('rail-dot').classList.toggle('is-on', values.commandConnected);
  const label = byId('client-status');
  label.lastElementChild.textContent = values.broadcast ? '已进入放映房间并共享' : values.client ? '客户端已运行 · 放映账号登录及入房状态待放映时检查' : '客户端未运行 · 放映时自动启动';
  label.firstElementChild.classList.toggle('is-on', values.broadcast);
  byId('command-status').lastElementChild.textContent = values.commandConnected ? '正在监听文字频道' : '尚未连接文字频道';
  byId('command-status').firstElementChild.classList.toggle('is-on', values.commandConnected);
  byId('command-account').textContent = values.commandAccountId || '尚未登录';
  byId('embedded-status').textContent = values.commandStatus || '请登录指令账号';
  byId('minimize-client').disabled = !values.window;
  byId('close-client').disabled = !values.window;
  byId('quit-client').disabled = !values.client;
  byId('identify-b').disabled = values.busy || values.broadcast;
  byId('clientPath').placeholder = values.path || '自动查找 Oopz 安装目录';
  byId('service').textContent = values.service;
  byId('now-title').textContent = values.nowPlaying || '等待点播';
  byId('live-state').textContent = values.paused ? '已暂停' : values.broadcast ? '共享中' : values.busy ? '正在准备' : '待命';
  byId('live-state').classList.toggle('is-on', values.broadcast);
  byId('queued').textContent = values.queued;
  byId('stop').disabled = !values.broadcast && !values.nowPlaying && !values.busy && !values.queued;
}

function notify(text, error) {
  const notice = byId('notice');
  notice.textContent = text;
  notice.hidden = false;
  notice.classList.toggle('error', error);
  clearTimeout(noticeTimer);
  noticeTimer = setTimeout(() => { notice.hidden = true; }, error ? 8200 : 3900);
}

bridge?.addEventListener('message', ({ data }) => {
  if (data.type === 'settings') updateSettings(data.value);
  if (data.type === 'status') updateStatus(data.value);
  if (data.type === 'self-check') showSelfCheck(data.value);
  if (data.type === 'diagnostics') {
    const snapshot = JSON.stringify(data.value);
    if (snapshot === diagnosticsJson) return;
    diagnosticsJson = snapshot;
    diagnosticSnapshot = data.value;
    showDiagnostics();
  }
  if (data.type === 'update') showUpdate(data.value);
  if (data.type === 'path') byId('clientPath').value = data.value;
  if (data.type === 'directory') {
    if (data.value.ok && Array.isArray(data.value.domains)) domains = [];
    for (const found of data.value.domains || []) {
      const old = domains.findIndex(domain => domain.id === found.id);
      if (old < 0) domains.push(found);
      else {
        found.textChannels = [...new Set([...domains[old].textChannels, ...found.textChannels])];
        found.voiceChannels = [...new Set([...domains[old].voiceChannels, ...found.voiceChannels])];
        domains[old] = found;
      }
    }
    byId('directory-status').textContent = data.value.message;
    updateDirectory(byId('domain').value, true);
  }
  if (data.type === 'error' || data.type === 'notice') notify(data.value, data.type === 'error');
});
send('init');
