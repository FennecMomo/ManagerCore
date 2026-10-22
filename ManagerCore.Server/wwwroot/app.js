const $ = id => document.getElementById(id);
const categories = { Problem: '问题', Suggestion: '建议', Experience: '体验', Other: '其他' };
const feedbackSources = { api: '软件 ID 接入', auto: '自动建档接入' };
const statuses = { PendingReview: '待接受', Accepted: '已接受', Rejected: '已拒绝', Completed: '已完成', UserClosed: '用户已关闭' };
const views = { market: '应用市场', overview: '概览', software: '我的软件', feedback: '用户反馈', distribution: '开发者后台', account: '账号设置' };
const state = { user: null, software: [], view: 'catalog', register: false, editId: null, detail: null, rejectingId: null, renderTicket: 0, feedbackTicket: 0, detailTicket: 0, agentPromptTicket: 0, filters: { softwareId: '', category: '', status: 'all', source: '', query: '', page: 1, pageSize: 20 } };
let toastTimer, searchTimer, accountCleanup;

function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined && text !== null) node.textContent = String(text);
  return node;
}
function button(text, className, action) {
  const node = el('button', className, text);
  node.type = 'button';
  if (action) node.addEventListener('click', action);
  return node;
}
function toast(message, isError = false) {
  clearTimeout(toastTimer);
  $('toast').textContent = message;
  $('toast').className = `toast${isError ? ' error' : ''}`;
  $('toast').hidden = false;
  toastTimer = setTimeout(() => { $('toast').hidden = true; }, 5000);
}
function report(error) { if (error.status !== 401) toast(error.message || '请求失败，请稍后重试。', true); }
function showError(id, message) { $(id).textContent = message || ''; $(id).hidden = !message; }
function date(value, short = false) {
  const parsed = new Date(value);
  if (!Number.isFinite(parsed.getTime())) return '—';
  return short ? parsed.toLocaleDateString('zh-CN', { month: '2-digit', day: '2-digit' }) : parsed.toLocaleString('zh-CN', { year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' });
}
function size(value) { return value >= 1048576 ? `${(value / 1048576).toFixed(1)} MB` : value >= 1024 ? `${(value / 1024).toFixed(1)} KB` : `${value} B`; }
function badge(value, type = 'status') { return el('span', `badge ${type === 'status' ? value : type}`, type === 'status' ? (statuses[value] || value) : value); }
function loading() { const node = el('div', 'load-state'); node.append(el('span', 'loading-dot'), document.createTextNode('正在读取…')); return node; }
function empty(icon, title, description, action, compact = false) {
  const node = el('div', `empty-state${compact ? ' compact' : ''}`);
  node.append(el('div', 'empty-icon', icon), el('h3', '', title), el('p', '', description));
  if (action) node.append(action);
  return node;
}
function errorCard(error, retry) { const node = el('section', 'card error-card'); node.append(el('h3', '', '暂时无法读取数据'), el('p', '', error.message || '请检查连接后重试。')); if (retry) node.append(button('重新加载', 'button secondary compact', retry)); return node; }
function pageHeading(title, subtitle, actions = []) {
  const node = el('div', 'page-heading'), copy = el('div'); copy.append(el('h1', '', title), el('p', '', subtitle)); node.append(copy);
  if (actions.length) { const right = el('div', 'heading-actions'); right.append(...actions); node.append(right); }
  return node;
}
function facts(entries) {
  const node = el('dl', 'detail-facts');
  for (const [label, value] of entries) { const detail = el('dd'); if (value instanceof Node) detail.append(value); else detail.textContent = value || '—'; node.append(el('dt', '', label), detail); }
  return node;
}
function select(options, current, className = 'filter-control') {
  const node = el('select', className);
  for (const [value, text] of options) { const option = el('option', '', text); option.value = value; node.append(option); }
  node.value = current;
  return node;
}
function softwareOptions(all = true) { return [...(all ? [['', '全部软件']] : []), ...state.software.map(item => [item.id, `${item.name} · ${item.softwareKey || item.id.slice(0, 8)}`])]; }
function closeDialogs() { document.querySelectorAll('dialog[open]').forEach(dialog => dialog.close()); }
function cleanupAccount() { accountCleanup?.(); accountCleanup = null; }
function showAuth() {
  state.user = null; state.software = []; state.detail = null;
  state.renderTicket++; state.feedbackTicket++; state.detailTicket++;
  cleanupAccount(); closeDialogs(); closeSidebar();
  $('boot').hidden = true; $('catalog').hidden = true; $('workspace').hidden = true; $('auth').hidden = false;
  document.title = 'ManagerCore · 登录';
}
async function api(url, options = {}) {
  const method = options.method || 'GET';
  const headers = { Accept: 'application/json', ...options.headers };
  let body;
  if (options.body instanceof FormData) body = options.body;
  else if (options.body !== undefined) { headers['Content-Type'] = 'application/json'; body = JSON.stringify(options.body); }
  const response = await fetch(url, { method, headers, body, credentials: 'same-origin', cache: 'no-store' });
  const text = await response.text();
  let payload;
  try { payload = text ? JSON.parse(text) : null; } catch { payload = null; }
  if (!response.ok) {
    const error = new Error(payload?.detail || payload?.title || (response.status === 401 ? '登录已过期，请重新登录。' : text || `请求失败（${response.status}）`));
    error.status = response.status;
    if (response.status === 401 && state.user && state.view !== 'catalog') { showAuth(); toast('登录已过期，请重新登录。'); }
    throw error;
  }
  return payload;
}
async function busy(node, action, label = '处理中…') {
  const children = [...node.childNodes]; const disabled = node.disabled;
  node.disabled = true; node.textContent = label;
  try { return await action(); } finally { node.replaceChildren(...children); node.disabled = disabled; }
}
async function loadSoftware() { const result = await api('/api/v1/software'); state.software = result.items || []; $('softwareNavCount').textContent = String(state.software.length); }
function avatar(username) { return Array.from(username || 'M')[0].toUpperCase(); }
function displayName(user) { return user?.displayName || user?.nickname || user?.username || '发布者'; }
function renderAvatar(node, name, url) {
  node.replaceChildren(); node.setAttribute('role', 'img'); node.setAttribute('aria-label', `${name}的头像`);
  if (url) { const image = el('img'); image.src = url; image.alt = ''; image.addEventListener('error', () => { if (node.contains(image)) node.replaceChildren(document.createTextNode(avatar(name))); }, { once: true }); node.append(image); }
  else node.textContent = avatar(name);
}
function userAvatar(name, url, className = 'avatar') { const node = el('span', className); renderAvatar(node, name, url); return node; }
function syncUserChrome() {
  if (!state.user) return;
  const name = displayName(state.user);
  $('sidebarUsername').textContent = name; $('headerUsername').textContent = name;
  renderAvatar($('sidebarAvatar'), name, state.user.avatarUrl); renderAvatar($('headerAvatar'), name, state.user.avatarUrl);
  document.querySelectorAll('[data-user-greeting]').forEach(node => node.replaceChildren(userAvatar(name, state.user.avatarUrl, 'avatar small'), el('span', '', `你好，${name}。这里是你的软件与用户反馈。`)));
}
function showWorkspace() {
  $('boot').hidden = true; $('catalog').hidden = true; $('auth').hidden = true; $('workspace').hidden = false;
  syncUserChrome();
}
function closeSidebar() { $('sidebar').classList.remove('open'); $('sidebarBackdrop').hidden = true; $('mobileMenu').setAttribute('aria-expanded', 'false'); }
function navigate(view) { if (location.hash === `#${view}`) renderRoute(); else location.hash = view; }
function jumpFeedback(softwareId = '', id = null) {
  state.filters = { ...state.filters, softwareId, category: '', status: 'all', source: '', query: '', page: 1 };
  state.pendingDetailId = id;
  if (id) state.filters.status = 'all';
  navigate('feedback');
}
async function renderRoute() {
  const name = location.hash.slice(1).split('?')[0];
  const current = views[name] && name !== 'market' ? name : 'catalog';
  const ticket = ++state.renderTicket; state.view = current; state.detail = null; state.detailTicket++;
  cleanupAccount(); closeDialogs(); closeSidebar();
  if (current === 'catalog') {
    $('boot').hidden = true; $('auth').hidden = true; $('workspace').hidden = true; $('catalog').hidden = false;
    document.title = 'ManagerCore · 应用目录';
    $('catalogContent').replaceChildren(loading());
    try { await renderMarket(ticket, $('catalogContent')); }
    catch (failure) { if (ticket === state.renderTicket) $('catalogContent').replaceChildren(errorCard(failure, renderRoute)); }
    return;
  }
  $('catalog').hidden = true; $('auth').hidden = true; $('workspace').hidden = true; $('boot').hidden = false;
  try {
    // Only publisher routes inspect the saved session; the public directory never requires login.
    const user = await api('/api/v1/account/me');
    if (ticket !== state.renderTicket) return;
    state.user = user; await loadSoftware();
    if (ticket !== state.renderTicket) return;
    showWorkspace();
  } catch (failure) {
    if (ticket !== state.renderTicket) return;
    showAuth(); if (failure.status !== 401) showError('authError', failure.message);
    return;
  }
  $('breadcrumbTitle').textContent = views[current]; document.title = `ManagerCore · ${views[current]}`;
  document.querySelectorAll('[data-view]').forEach(link => { const active = link.dataset.view === current; link.classList.toggle('active', active); if (active) link.setAttribute('aria-current', 'page'); else link.removeAttribute('aria-current'); });
  $('content').classList.toggle('feedback-wide', current === 'feedback');
  $('content').replaceChildren(loading());
  try {
    if (current === 'overview') await renderOverview(ticket);
    else if (current === 'software') renderSoftware(ticket);
    else if (current === 'feedback') renderFeedback(ticket);
    else if (current === 'distribution') await renderDistribution(ticket);
    else renderAccount(ticket);
  } catch (failure) { if (ticket === state.renderTicket && state.user) $('content').replaceChildren(errorCard(failure, renderRoute)); }
}

async function renderOverview(ticket) {
  const [stats, recent] = await Promise.all([api('/api/v1/manage/feedback/stats'), api('/api/v1/manage/feedback?status=all&page=1&pageSize=5')]);
  if (ticket !== state.renderTicket) return;
  $('feedbackNavCount').textContent = stats.pendingReview ? String(stats.pendingReview) : '';
  const wrap = el('div');
  const heading = pageHeading('工作空间概览', '', [button('＋ 登记软件', 'button primary', () => openSoftware())]);
  const greeting = heading.querySelector('p'); greeting.classList.add('overview-greeting'); greeting.dataset.userGreeting = '';
  greeting.append(userAvatar(displayName(state.user), state.user.avatarUrl, 'avatar small'), el('span', '', `你好，${displayName(state.user)}。这里是你的软件与用户反馈。`)); wrap.append(heading);
  const banner = el('section', 'card welcome-banner'), bannerCopy = el('div');
  bannerCopy.append(el('h2', '', '让用户反馈，成为软件进步的起点'), el('p', '', '登记你的软件，接入通用反馈 API，在这里集中查看与处理每一条反馈。'));
  banner.append(el('div', 'welcome-icon', '↗'), bannerCopy, button('查看接入方式 →', 'button secondary compact', () => navigate('software'))); wrap.append(banner);
  const statGrid = el('section', 'stat-grid');
  for (const [label, value, caption, icon, color] of [['我的软件', state.software.length, '当前账号登记的软件', '▦', ''], ['待接受反馈', stats.pendingReview, '等待你确认的新反馈', '▤', 'amber'], ['正在处理', stats.accepted, '已接受，等待后续完成', '↗', 'blue'], ['已完成反馈', stats.completed, '每一次改进都有迹可循', '✓', 'green']]) {
    const card = el('div', 'card stat-card'), labelNode = el('div', 'stat-label', label); labelNode.append(el('span', `stat-icon ${color}`, icon)); card.append(labelNode, el('div', 'stat-value', value ?? 0), el('div', 'stat-caption', caption)); statGrid.append(card);
  }
  wrap.append(statGrid);
  const grid = el('div', 'overview-grid'), recentCard = el('section', 'card'), recentHead = el('div', 'card-heading'), recentCopy = el('div');
  recentCopy.append(el('h2', '', '最近的用户反馈'), el('p', '', '按最近更新时间排列')); const all = el('a', '', '查看全部 →'); all.href = '#feedback'; recentHead.append(recentCopy, all); recentCard.append(recentHead);
  if (!recent.items?.length) recentCard.append(empty('▤', '还没有收到反馈', state.software.length ? '接入反馈 API 后，用户提交的反馈会出现在这里。' : '先登记一款软件，开始收集用户的想法。', null, true));
  else for (const issue of recent.items) { const row = button('', 'recent-feedback', () => jumpFeedback(issue.softwareId, issue.id)), copy = el('div'); copy.append(el('strong', '', issue.title), el('small', '', `${issue.softwareName} · ${categories[issue.category] || issue.category} · ${date(issue.updatedUtc, true)}`)); row.append(el('span', 'recent-icon', '▤'), copy, badge(issue.status)); recentCard.append(row); }
  recentCard.append(el('div', 'section-note', `共收到 ${stats.total ?? 0} 条反馈 · ${stats.userClosed ?? 0} 条已由提交者关闭`));
  const quick = el('section', 'card'), quickHead = el('div', 'card-heading'); quickHead.append(el('h2', '', '常用操作')); quick.append(quickHead); const quickList = el('div', 'quick-list');
  for (const [icon, title, subtitle, action] of [['＋', '登记新软件', '创建专属软件空间', () => openSoftware()], ['⌘', '接入反馈 API', '配置软件反馈入口', () => navigate('feedback')], ['↥', '发布新版本', '发布安装包或访问地址', () => navigate('distribution')]]) { const row = button('', 'quick-item', action), copy = el('div'); copy.append(el('strong', '', title), el('small', '', subtitle)); row.append(el('span', 'quick-icon', icon), copy, el('span', '', '›')); quickList.append(row); }
  quick.append(quickList); grid.append(recentCard, quick); wrap.append(grid); $('content').replaceChildren(wrap);
}
function renderSoftware(ticket) {
  if (ticket !== state.renderTicket) return;
  const wrap = el('div'); wrap.append(pageHeading('我的软件', '每款软件独立管理，统一收集反馈与准备分发。', [button('＋ 登记软件', 'button primary', () => openSoftware())]));
  if (!state.software.length) { const card = el('section', 'card'); card.append(empty('▦', '为你的第一款软件创建空间', '登记软件后，你会获得唯一的软件 ID，用它将反馈准确送达这里。', button('＋ 登记软件', 'button primary', () => openSoftware()))); wrap.append(card); }
  else { const grid = el('section', 'software-grid'); for (const item of state.software) { const card = el('article', 'card software-card'), top = el('div', 'software-card-top'); top.append(el('div', 'software-symbol', avatar(item.name)), badge(item.acceptsFeedback ? '接收反馈中' : '反馈已暂停', item.acceptsFeedback ? 'enabled' : 'disabled')); const meta = el('div', 'software-meta'); meta.append(el('span', '', `登记于 ${date(item.createdUtc, true)}`), el('span', '', '独立软件空间')); const actions = el('div', 'software-card-actions'); actions.append(button('软件详情', 'button secondary compact', () => openSoftwareDetails(item.id)), button('查看反馈', 'button secondary compact', () => jumpFeedback(item.id))); const edit = button('编辑', 'text-button', () => openSoftware(item)); edit.style.fontSize = '10px'; const description = el('p', 'software-description', item.description || '尚未添加软件简介。'); card.append(top, el('h2', '', item.name), description, meta, actions); meta.lastChild.replaceWith(edit); card.append(el('p', 'market-file', item.isListed ? '市场可见' : '未上架 · 可接收反馈')); grid.append(card); } wrap.append(grid); }
  $('content').replaceChildren(wrap);
}
function openSoftware(item = null) {
  state.editId = item?.id || null; $('softwareForm').reset();
  $('softwareName').value = item?.name || ''; $('softwareDescription').value = item?.description || ''; $('softwareAccepts').checked = item ? item.acceptsFeedback : true; $('softwareWebsite').value = item?.websiteUrl || '';
  $('softwareDialogTitle').textContent = item ? '编辑软件' : '登记软件'; $('softwareSave').textContent = item ? '保存更改' : '登记软件'; showError('softwareError', '');
  $('softwareDialog').showModal(); $('softwareName').focus();
}
async function copyText(value, node) {
  let copied = false;
  try { if (navigator.clipboard?.writeText) { await navigator.clipboard.writeText(value); copied = true; } } catch { /* HTTP and permission restrictions fall back to a user-selectable field. */ }
  if (!copied) {
    const previous = document.activeElement, temporary = el('textarea');
    temporary.value = value; temporary.setAttribute('aria-label', '复制内容'); temporary.className = 'copy-fallback';
    (node.closest('dialog') || document.body).append(temporary);
    try { temporary.focus(); temporary.select(); copied = document.execCommand?.('copy') === true; } catch { copied = false; }
    finally { temporary.remove(); previous?.focus({ preventScroll: true }); }
  }
  if (copied) { const old = node.textContent; node.textContent = '已复制'; setTimeout(() => { node.textContent = old; }, 1800); }
  else toast('复制未完成。请选中完整提示词或代码后手动复制。', true);
  return copied;
}
function siteUrl(path) {
  if (typeof path !== 'string' || !path) throw new Error('授权资料缺少 Skill 或 API 地址，请重新生成。');
  const url = new URL(path, location.origin);
  if (url.origin !== location.origin || !['http:', 'https:'].includes(url.protocol)) throw new Error('授权地址不是当前站点，请重新生成。');
  return url.href;
}
function buildAgentPrompt(data) {
  if (typeof data?.token !== 'string' || !data.token || data.skillName !== 'managercore-publish' || typeof data.skillVersion !== 'string' || !data.skillVersion) throw new Error('发布连接资料不完整，请重试。');
  const skill = siteUrl(data.skillPath), download = siteUrl(data.downloadPath), apiBase = siteUrl(data.apiBase), manifest = siteUrl(data.manifestPath);
  return `请为当前 Agent 准备 ManagerCore 发布 Skill。已有安装先检查，按需更新或直接复用，不重复安装。\n\n1. 先定位当前 Agent 用户级 skills 目录中的 ${data.skillName}。遵从已有安装规则：Codex 使用 CODEX_HOME/skills，未设置时使用 ~/.codex/skills，其他工具使用各自的用户级 skills 路径。读取本地 SKILL.md 的 metadata.version；没有版本时视为旧版。\n\n2. GET 本站 Skill manifest：\n${manifest}\n在 items 中按 name=${data.skillName} 选择条目，查看 version 和 fileHashes。本次提示的参考版本为 ${data.skillVersion}，以当次 manifest 返回为准。没有本地 Skill 时安装；远端版本更高、维护文件缺失，或同版本文件 SHA-256 与 fileHashes 不一致时更新；同版本且文件一致时直接复用；本地版本较新时不降级。\n\n需要安装或更新时，GET 下载 Skill ZIP：\n${download}\n解包并阅读 SKILL.md，也可查看：\n${skill}\n只维护 SKILL.md、scripts/publish.py、references/api.md 三个文件，按 manifest 校验文件哈希；保留已有 connection.json 及其他本地文件。\n\n3. 现有连接保留。首次没有配置时，才在安装好的 Skill 目录中创建并持久保存 connection.json：\n${JSON.stringify({ server: location.origin, token: data.token }, null, 2)}\n如果已有 connection.server 与当前站点 ${location.origin} 不同，先明确本次连接目标，按我的意图处理，不要静默覆盖。此连接长期有效，代表我在本站登录的发布者身份，用于管理归属于此账号的软件。后续每次调用读取这个 connection.json，无需临时会话文件，也无需回网页反复复制提示词。本站 Agent 发布 API：\n${apiBase}\n按 Skill 使用 Authorization: Bearer <token> 调用，无需我的 Cookie 或账号密码。\n\n4. 后续使用前，先通过 helper 的 check-update 检查版本和文件，由 Agent 根据结果应用更新；helper 不自行替换正在运行的文件。完成后告诉我 Skill 已就绪，以及本次安装、更新或复用的结果。网站服务发布时，还要登记实际运行的网站地址，例如 http://192.168.1.50:8080；有安装包时同时保留下载入口。通过 Skill 的 website 命令或 publish --website-url 发布网站地址，不能只上传 ZIP 或源码包。使用已确认的访问 IP/域名与端口；不要把 0.0.0.0 当作访问地址，也不要猜测未提供的地址或端口。\n\n以后我说“上传这个项目”或“发布这个访问地址”时，直接调用已安装的 Skill，识别现有软件、版本、安装包或访问地址并完成发布；必要信息缺失时再问我。如果项目是网站或网页服务，发布时也要登记完整 HTTP/HTTPS 访问地址（支持内网 IP 加端口），使目录卡片显示“进入网站”。发布后返回软件、版本和完整访问或下载链接；安装包同时核对大小与 SHA-256 摘要。`;
}
async function copyAgentPrompt() {
  const text = $('agentPromptText').value;
  if (!text || $('agentPromptCopy').disabled) return false;
  const copied = await copyText(text, $('agentPromptCopy'));
  if ($('agentPublishDialog').open) {
    $('agentPromptStatus').classList.toggle('copy-failed', !copied);
    $('agentPromptStatus').textContent = copied ? '安装提示词已复制。Agent 会先检查已有 Skill，按需更新或直接复用，以后可直接发布。' : '自动复制未完成。请在下方选中完整安装提示词手动复制，或点击“复制安装提示词”重试。';
    if (!copied) { $('agentPromptText').focus(); $('agentPromptText').select(); }
  }
  return copied;
}
async function generateAgentPrompt() {
  const dialog = $('agentPublishDialog'), ticket = ++state.agentPromptTicket, userId = state.user?.id;
  $('agentPromptText').value = ''; $('agentPromptField').hidden = true; $('agentPromptConnection').hidden = true;
  $('agentPromptCopy').disabled = true; $('agentPromptRetry').disabled = true;
  $('agentPromptStatus').classList.remove('copy-failed'); $('agentPromptStatus').textContent = '正在获取发布连接并生成安装提示词…';
  try {
    const data = await api('/api/v1/browser/agent-publish/prompt', { method: 'POST' });
    if (ticket !== state.agentPromptTicket || !dialog.open || state.user?.id !== userId) return;
    $('agentPromptText').value = buildAgentPrompt(data); $('agentPromptField').hidden = false;
    $('agentPromptConnection').textContent = '已有 Skill 和连接会保留，仅在需要时安装或更新，可长期复用。'; $('agentPromptConnection').hidden = false;
    $('agentPromptCopy').disabled = false; $('agentPromptRetry').disabled = false;
    $('agentPromptStatus').textContent = '提示词已生成，正在尝试复制…';
    await copyAgentPrompt();
  } catch (failure) {
    if (ticket !== state.agentPromptTicket || !dialog.open) return;
    $('agentPromptStatus').classList.add('copy-failed'); $('agentPromptStatus').textContent = failure.message || '授权生成失败，请重试。';
    $('agentPromptRetry').disabled = false;
  }
}
function openAgentPublish() {
  if (!state.user) { navigate('distribution'); return; }
  $('agentPublishDialog').showModal();
  generateAgentPrompt();
}
function codeSample(title, text) { const wrap = el('div'), heading = el('div', 'code-heading'), copy = button('复制', 'button secondary compact'); copy.addEventListener('click', () => copyText(text, copy)); heading.append(el('h3', '', title), copy); wrap.append(heading, el('pre', 'code-block', text)); return wrap; }
async function openSoftwareDetails(id) {
  const dialog = $('softwareDetailsDialog'), target = $('softwareDetails'); target.replaceChildren(loading()); dialog.showModal();
  try {
    const item = await api(`/api/v1/software/${encodeURIComponent(id)}`);
    if (!dialog.open || !state.user) return;
    const heading = el('div', 'modal-heading'), copy = el('div'); copy.append(el('span', 'eyebrow', '我的软件'), el('h2', '', item.name)); heading.append(copy, button('×', 'icon-button', () => dialog.close())); heading.lastChild.setAttribute('aria-label', '关闭');
    const summary = el('div', 'integration-summary'); summary.append(el('div', 'software-symbol', avatar(item.name))); const summaryCopy = el('div'); summaryCopy.append(badge(item.acceptsFeedback ? '接收反馈中' : '反馈已暂停', item.acceptsFeedback ? 'enabled' : 'disabled'), el('p', '', item.description || '尚未添加软件简介。')); summary.append(summaryCopy);
    const identity = el('div', 'software-detail-value'); identity.append(el('code', '', item.id), button('复制软件 ID', 'button secondary compact', event => copyText(item.id, event.currentTarget)));
    const info = facts([['软件 ID', identity], ['稳定标识', item.softwareKey || '未设置'], ['市场状态', item.isListed ? '市场可见' : '未上架'], ['创建时间', date(item.createdUtc)], ['修改时间', date(item.updatedUtc)]]);
    const website = websiteAddress(item.websiteUrl);
    const websiteValue = el('div', 'software-detail-value');
    if (website) { const link = el('a', 'text-link', website); link.href = website; websiteValue.append(link, button('复制地址', 'button secondary compact', event => copyText(website, event.currentTarget))); }
    else websiteValue.append(el('span', 'muted', '尚未设置网站地址，可在编辑软件时填写。'));
    const websiteInfo = facts([['网站地址', websiteValue]]);
    const actions = el('div', 'software-detail-actions'); actions.append(button('编辑软件', 'button secondary', () => { dialog.close(); openSoftware(item); }), button('查看反馈', 'button secondary', () => { dialog.close(); jumpFeedback(item.id); }), button('发布版本', 'button primary', () => { dialog.close(); state.distributionSoftwareId = item.id; navigate('distribution'); }));
    target.replaceChildren(heading, summary, info, websiteInfo, el('p', 'muted', '需要收集用户反馈时，可在“用户反馈 → 快速接入 API”中配置接入。'), actions);
  } catch (error) { if (dialog.open && state.user) target.replaceChildren(errorCard(error, () => { dialog.close(); openSoftwareDetails(id); }), button('关闭', 'button secondary', () => dialog.close())); }
}

function openFeedbackRegistration() {
  const dialog = $('softwareDetailsDialog'), target = $('softwareDetails');
  const form = el('form'), heading = el('div', 'modal-heading'); heading.append(el('h2', '', '快速接入反馈 API'), button('×', 'icon-button', () => dialog.close()));
  const hint = el('p', 'muted', '填写一次稳定标识并保存接入资料。无需登记或发布软件，首条有效反馈自动归入你的未上架项目。相同标识后续始终复用同一软件，名称变化不会创建新项目。');
  const keyLabel = el('label', 'field', '稳定软件标识'), key = el('input'); key.required = true; key.minLength = 3; key.maxLength = 100; key.pattern = '[A-Za-z0-9][A-Za-z0-9._-]{2,99}'; key.placeholder = '例如 com.company.myapp'; keyLabel.append(key);
  const nameLabel = el('label', 'field', '软件名称'), name = el('input'); name.required = true; name.maxLength = 100; nameLabel.append(name);
  const existingLabel = el('label', 'field', '关联已有软件（可选）'), existing = select([['', '自动建立新项目'], ...state.software.map(item => [item.id, item.name])], ''); existingLabel.append(existing);
  existing.addEventListener('change', () => { const item = state.software.find(x => x.id === existing.value); if (item) { name.value = item.name; key.value = item.softwareKey || ''; } });
  const submit = el('button', 'button primary', '生成接入资料'); submit.type = 'submit'; const error = el('p', 'form-error'); error.hidden = true; error.setAttribute('role', 'alert'); const result = el('div');
  const actions = el('div', 'modal-actions'); actions.append(submit); form.append(heading, hint, keyLabel, nameLabel, existingLabel, error, actions, result);
  form.addEventListener('submit', async event => {
    event.preventDefault(); error.hidden = true; result.replaceChildren();
    try {
      const registration = await busy(submit, () => api('/api/v1/software/feedback-registration', { method: 'POST', body: { softwareKey: key.value.trim(), name: name.value.trim(), softwareId: existing.value || null } }));
      const config = { server: location.origin, ...registration };
      const metadata = { softwareId: registration.softwareId, submissionId: '<客户端生成并保存的 GUID>', category: 'Problem', title: '反馈标题', body: '反馈正文' };
      result.append(el('p', 'integration-note', '接入资料仅能向这一个软件提交反馈，不是发布者登录密码。另需为每条反馈生成独立的 X-Feedback-Token，并在重试时保持不变。'), codeSample('保存为 registration.json（C# 示例使用 --registration-file）', JSON.stringify(config, null, 2)), codeSample('请求结构（JSON / multipart metadata）', 'POST ' + location.origin + '/api/v1/feedback\nX-Software-Registration: ' + registration.registrationToken + '\nX-Feedback-Token: <客户端生成并保存的32字节Base64URL随机凭证>\nContent-Type: application/json\n\n' + JSON.stringify(metadata, null, 2)));
    } catch (failure) { error.textContent = failure.message; error.hidden = false; }
  });
  target.replaceChildren(form); dialog.showModal(); key.focus();
}

function renderFeedback(ticket) {
  if (ticket !== state.renderTicket) return;
  state.detailTicket++; state.detail = null;
  const wrap = el('div'); wrap.append(pageHeading('用户反馈', '汇总全部软件与全部状态，无需发布版本或上架即可接收反馈。', [button('快速接入 API', 'button primary', () => openFeedbackRegistration()), button('↻ 刷新', 'button secondary', async () => { try { await loadSoftware(); if (state.view === 'feedback') renderFeedback(state.renderTicket); } catch (failure) { report(failure); } })]));
  const layout = el('div', 'feedback-layout'), list = el('section', 'card feedback-list-card'), toolbar = el('div', 'feedback-toolbar');
  const software = select(softwareOptions(), state.filters.softwareId); software.setAttribute('aria-label', '按软件筛选');
  const category = select([['', '全部分类'], ...Object.entries(categories)], state.filters.category); category.setAttribute('aria-label', '按分类筛选');
  const status = select([['all', '全部状态'], ['processing', '处理中'], ...Object.entries(statuses)], state.filters.status); status.setAttribute('aria-label', '按状态筛选');
  const source = select([['', '全部来源'], ...Object.entries(feedbackSources)], state.filters.source); source.setAttribute('aria-label', '按接入来源筛选');
  const pageSize = select([['20', '每页 20 条'], ['50', '每页 50 条'], ['100', '每页 100 条']], String(state.filters.pageSize)); pageSize.setAttribute('aria-label', '每页条数');
  const searchWrap = el('div', 'search-wrap'), search = el('input', 'filter-control'); search.type = 'search'; search.placeholder = '搜索反馈标题或正文'; search.setAttribute('aria-label', '搜索反馈'); search.value = state.filters.query; search.maxLength = 200; searchWrap.append(el('span', '', '⌕'), search); toolbar.append(software, category, status, source, pageSize, button('清除筛选', 'button secondary compact', () => { state.filters = { softwareId: '', category: '', status: 'all', source: '', query: '', page: 1, pageSize: 20 }; renderFeedback(ticket); }), searchWrap);
  const body = el('div'), detail = el('section', 'card feedback-detail'); detail.setAttribute('aria-label', '反馈详情'); detail.append(empty('▤', '选择一条反馈', '点击反馈列表，查看完整正文、环境、附件与处理操作。', null, true));
  list.append(toolbar, body); layout.append(list, detail); wrap.append(layout); $('content').replaceChildren(wrap);
  state.feedbackUI = { body, detail, ticket };
  for (const [control, key] of [[software, 'softwareId'], [category, 'category'], [status, 'status'], [source, 'source'], [pageSize, 'pageSize']]) control.addEventListener('change', () => { clearTimeout(searchTimer); state.filters[key] = control.value; state.filters.query = search.value.trim(); state.filters.page = 1; loadFeedback(); });
  search.addEventListener('input', () => { clearTimeout(searchTimer); searchTimer = setTimeout(() => { state.filters.query = search.value.trim(); state.filters.page = 1; loadFeedback(); }, 320); });
  search.addEventListener('keydown', event => { if (event.key === 'Enter') { clearTimeout(searchTimer); state.filters.query = search.value.trim(); state.filters.page = 1; loadFeedback(); } });
  loadFeedback();
  if (state.pendingDetailId) { const id = state.pendingDetailId; state.pendingDetailId = null; loadDetail(id); }
}
async function loadFeedback() {
  const ui = state.feedbackUI; if (!ui || state.view !== 'feedback' || ui.ticket !== state.renderTicket) return;
  const ticket = ++state.feedbackTicket; ui.body.replaceChildren(loading());
  const params = new URLSearchParams(); for (const [key, value] of Object.entries(state.filters)) if (value !== '') params.set(key, value);
  try {
    const result = await api(`/api/v1/manage/feedback?${params}`);
    if (ticket !== state.feedbackTicket || ui.ticket !== state.renderTicket) return;
    if (result.total && !result.items?.length && state.filters.page > 1) { state.filters.page = Math.max(1, Math.ceil(result.total / state.filters.pageSize)); return loadFeedback(); }
    if (!result.items?.length) { ui.body.replaceChildren(empty('▤', '没有符合条件的反馈', state.software.length ? '尝试选择其他软件、分类或状态，或者清除搜索条件。' : '点击“快速接入 API”获取单软件接入资料，首条反馈将自动建立未上架项目。', null, true)); return; }
    const table = el('table', 'feedback-table'), head = el('thead'), header = el('tr'); for (const title of ['反馈内容', '状态', '更新']) header.append(el('th', '', title)); head.append(header); table.append(head); const tbody = el('tbody');
    for (const issue of result.items) { const row = el('tr'); row.dataset.id = issue.id; row.tabIndex = 0; row.classList.toggle('selected', state.detail?.id === issue.id); row.setAttribute('aria-label', `${issue.title}，${statuses[issue.status] || issue.status}`); const title = el('td'), meta = el('div', 'feedback-meta'); meta.append(el('span', '', issue.softwareName), el('span', '', categories[issue.category] || issue.category)); meta.append(el('span', '', feedbackSources[issue.source] || issue.source), el('span', '', issue.appVersion || '未提供版本'), el('span', '', issue.reporterName || '匿名用户'), el('span', '', `${issue.attachmentCount} 个附件`)); title.append(el('strong', 'feedback-title', issue.title), el('p', 'feedback-preview', issue.bodyPreview), meta); const status = el('td'); status.append(badge(issue.status)); const updated = el('td', 'feedback-time', date(issue.updatedUtc, true)); updated.title = date(issue.updatedUtc); row.append(title, status, updated); const choose = () => loadDetail(issue.id); row.addEventListener('click', choose); row.addEventListener('keydown', event => { if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); choose(); } }); tbody.append(row); }
    table.append(tbody); const pagination = el('div', 'pagination'), buttons = el('div', 'page-buttons'), pages = Math.max(1, Math.ceil(result.total / result.pageSize));
    const prev = button('← 上一页', 'button secondary compact', () => { state.filters.page = Math.max(1, state.filters.page - 1); loadFeedback(); }); prev.disabled = result.page <= 1;
    const next = button('下一页 →', 'button secondary compact', () => { state.filters.page++; loadFeedback(); }); next.disabled = result.page >= pages;
    buttons.append(prev, el('span', 'page-number', `${result.page} / ${pages}`), next); pagination.append(el('span', '', `共 ${result.total} 条反馈`), buttons); ui.body.replaceChildren(table, pagination);
  } catch (error) { if (ticket === state.feedbackTicket && ui.ticket === state.renderTicket && state.user) ui.body.replaceChildren(errorCard(error, loadFeedback)); }
}
async function loadDetail(id) {
  const ui = state.feedbackUI; if (!ui || state.view !== 'feedback' || ui.ticket !== state.renderTicket) return;
  const ticket = ++state.detailTicket; ui.detail.replaceChildren(loading());
  try { const item = await api(`/api/v1/manage/feedback/${encodeURIComponent(id)}`); if (ticket !== state.detailTicket || ui.ticket !== state.renderTicket) return; state.detail = item; renderDetail(item, ui.detail); ui.body.querySelectorAll('tr[data-id]').forEach(row => row.classList.toggle('selected', row.dataset.id === id)); if (matchMedia('(max-width: 1699px)').matches) ui.detail.scrollIntoView({ behavior: 'smooth', block: 'start' }); }
  catch (error) { if (ticket === state.detailTicket && ui.ticket === state.renderTicket && state.user) ui.detail.replaceChildren(errorCard(error, () => loadDetail(id))); }
}
function attachmentUrl(value) { try { const url = new URL(value, location.origin); return url.origin === location.origin && /^\/api\//.test(url.pathname) ? url.href : null; } catch { return null; } }
function renderDetail(item, target) {
  const top = el('div', 'detail-topline'); top.append(badge(item.status), badge(categories[item.category] || item.category, 'category'), badge(feedbackSources[item.source] || item.source, 'category'), button('返回列表 ↑', 'text-button', () => state.feedbackUI?.body.scrollIntoView({ behavior: 'smooth', block: 'start' })));
  const software = el('div', 'detail-software'); software.append(el('span', '', '▦'), el('span', '', `${item.softwareName} · ${item.appVersion || '未提供版本'}`));
  const body = el('div', 'detail-body', item.body), metadata = facts([['所属软件', item.softwareName], ['软件 ID', item.softwareId], ['反馈 ID', item.id], ['接入来源', feedbackSources[item.source] || item.source], ['提交者', item.reporterName || '匿名用户'], ['软件版本', item.appVersion], ['操作系统', item.osDescription], ['系统架构', [item.osArchitecture, item.processArchitecture].filter(Boolean).join(' / ')], ['创建时间', date(item.createdUtc)], ['更新时间', date(item.updatedUtc)]]);
  target.replaceChildren(top, el('h2', '', item.title), software, body);
  if (item.rejectionReason) { const note = el('div', 'rejection-note'); note.append(el('strong', '', '拒绝原因'), document.createTextNode(item.rejectionReason)); target.append(note); }
  target.append(el('div', 'detail-section-label', '反馈资料'), metadata);
  if (item.attachments?.length) { const attachments = el('div', 'attachment-list'); for (const file of item.attachments) { const url = attachmentUrl(file.url); if (!url) continue; const row = el('a', 'attachment-row'); row.href = url; row.target = '_blank'; row.rel = 'noopener'; row.title = file.isImage ? `点击打开原图预览：${file.fileName}` : `查看附件：${file.fileName}`; row.append(el('span', 'attachment-file-icon', file.isImage ? '▧' : '▤')); const copy = el('span'); copy.append(el('strong', '', file.fileName), el('small', '', `${size(file.size)}${file.isImage ? ' · 点击预览原图' : ''}`)); row.append(copy, el('span', '', file.isImage ? '↗' : '↓')); attachments.append(row); } target.append(el('div', 'detail-section-label', `附件 · ${item.attachments.length}`), attachments); }
  const actions = el('div', 'detail-actions'), closed = ['Completed', 'UserClosed'].includes(item.status);
  for (const [status, label, style] of [['Accepted', '接受反馈', 'secondary'], ['Rejected', '拒绝', 'secondary'], ['Completed', '标记完成', 'positive']]) { const action = button(label, `button ${style} compact`, async () => { if (status === 'Rejected') { state.rejectingId = item.id; $('rejectForm').reset(); showError('rejectError', ''); $('rejectDialog').showModal(); $('rejectReason').focus(); } else { try { await busy(action, () => updateStatus(item.id, status)); } catch (error) { report(error); } } }); action.disabled = closed || item.status === status; actions.append(action); }
  target.append(actions);
  if (closed) target.append(el('p', 'closed-notice', item.status === 'Completed' ? '这条反馈已经完成，处理操作已关闭。' : '提交者已关闭这条反馈，处理操作已关闭。'));
}
async function updateStatus(id, status, rejectionReason = null) {
  await api(`/api/v1/manage/feedback/${encodeURIComponent(id)}/status`, { method: 'PATCH', body: { status, rejectionReason } });
  if (state.view === 'feedback') await Promise.all([loadFeedback(), loadDetail(id)]);
  toast(status === 'Rejected' ? '反馈已拒绝，原因已保存。' : status === 'Completed' ? '反馈已标记完成。' : '反馈已接受。');
}
function websiteAddress(value) {
  if (typeof value !== 'string' || !value.trim()) return null;
  try { const url = new URL(value); return ['http:', 'https:'].includes(url.protocol) ? url.href : null; } catch { return null; }
}
let pendingSavePackage = null;
function openSavePackageDialog(release) {
  pendingSavePackage = release; $('savePackageName').value = release.fileName; $('savePackageOriginal').textContent = release.fileName;
  showError('savePackageError', ''); $('savePackageDialog').showModal(); $('savePackageName').focus(); $('savePackageName').select();
}
async function savePackageAs(release, action) {
  if (!window.isSecureContext || typeof window.showSaveFilePicker !== 'function') { openSavePackageDialog(release); return; }
  try {
    // Open the picker within the click gesture; fetch only after a destination has been chosen.
    const handle = await window.showSaveFilePicker({ suggestedName: release.fileName });
    await busy(action, async () => {
      const response = await fetch(release.downloadUrl, { credentials: 'same-origin' });
      if (!response.ok || !response.body) throw new Error('安装包下载失败，请重试。');
      const destination = await handle.createWritable();
      await response.body.pipeTo(destination);
    }, '正在保存…');
    toast('文件已保存。');
  } catch (failure) {
    if (failure.name === 'AbortError') return;
    if (failure.name === 'SecurityError' || failure.name === 'NotSupportedError') { openSavePackageDialog(release); return; }
    report(failure);
  }
}
async function renderMarket(ticket, target) {
  const result = await api('/api/v1/distribution/market');
  if (ticket !== state.renderTicket) return;
  const wrap = el('div'); wrap.append(pageHeading('应用目录', '发现团队的软件，无需登录即可访问或下载。'));
  const toolbar = el('div', 'market-toolbar'), search = el('input', 'filter-control'); search.type = 'search'; search.placeholder = '搜索应用、简介或发布者'; search.setAttribute('aria-label', '搜索应用');
  const count = el('span', 'muted'); toolbar.append(search, count); wrap.append(toolbar);
  const grid = el('section', 'market-grid'); grid.setAttribute('aria-label', '所有应用');
  const draw = () => {
    const query = search.value.trim().toLocaleLowerCase();
    const items = result.items.filter(item => `${item.name} ${item.description} ${item.publisher}`.toLocaleLowerCase().includes(query));
    count.textContent = `${items.length} 款应用`; grid.replaceChildren();
    for (const item of items) {
      const card = el('article', 'card market-card'), top = el('div', 'market-card-top'), body = el('div', 'market-card-body'), footer = el('div', 'market-card-footer');
      const pack = item.package || (item.release?.kind !== 'link' ? item.release : null);
      const website = websiteAddress(Object.hasOwn(item, 'websiteUrl') ? item.websiteUrl : (item.release?.kind === 'link' ? item.release.url || item.release.downloadUrl : null));
      top.append(el('div', 'software-symbol', avatar(item.name)), badge(website ? '网站服务' : pack ? `v${pack.version}` : '未发布', 'category'));
      const name = el('h2', '', item.name); name.title = item.name;
      const description = el('p', 'market-description', item.description || '暂无应用简介'); description.title = item.description || '';
      body.append(name, description);
      const publisher = el('div', 'market-publisher'); publisher.dataset.publisherId = item.publisherId || '';
      publisher.append(userAvatar(item.publisher || '发布者', item.publisherAvatarUrl, 'avatar publisher-avatar'), el('span', 'publisher-name', `发布者 · ${item.publisher || '—'}`)); footer.append(publisher);
      if (website && !pack) { const address = el('p', 'market-file', website); address.title = website; footer.append(address); }
      if (pack) { const info = el('p', 'market-file', website ? `${new URL(website).host} · v${pack.version} · ${size(pack.size)}` : `v${pack.version} · ${size(pack.size)} · ${pack.fileName}`); info.title = website ? `${website}\n${pack.fileName}` : pack.fileName; footer.append(info); }
      const actions = el('div', 'market-actions');
      if (website) { const enter = el('a', 'button primary full-width market-website-link', '进入网站'); enter.href = website; actions.append(enter); }
      if (pack) {
        const packageActions = el('div', 'market-package-actions'), download = el('a', `button ${website ? 'secondary' : 'primary'}`, '下载'); download.href = pack.downloadUrl; download.setAttribute('download', pack.fileName);
        const save = button('另存为', 'button secondary', event => savePackageAs(pack, event.currentTarget)); save.setAttribute('aria-label', `另存为 ${item.name}`); packageActions.append(download, save); actions.append(packageActions);
      }
      if (!website && !pack) { const unavailable = button('暂无发布内容', 'button secondary full-width'); unavailable.disabled = true; footer.append(el('p', 'market-file', '等待发布者发布')); actions.append(unavailable); }
      footer.append(actions); card.append(top, body, footer); grid.append(card);
    }
    if (!items.length) grid.append(empty('▦', query ? '没有找到匹配的应用' : '应用目录还没有软件', query ? '试试其他名称或发布者。' : '发布者可从右上角“开发者后台”进入工作台，登记并发布软件。'));
  };
  search.addEventListener('input', draw); draw(); wrap.append(grid); target.replaceChildren(wrap);
}

async function renderDistribution(ticket) {
  if (ticket !== state.renderTicket) return;
  const wrap = el('div'); wrap.append(pageHeading('开发者后台', '发布安装包或访问地址；安装包更新自动准备增量分发。', [button('安装发布 Skill / 复制安装提示词', 'button secondary agent-publish-trigger', openAgentPublish)]));
  if (!state.software.length) { const card = el('section', 'card'); card.append(empty('↥', '先登记一款软件', '登记后即可在这里发布版本。', button('登记软件', 'button primary', () => openSoftware()))); wrap.append(card); $('content').replaceChildren(wrap); return; }
  const panel = el('section', 'card release-publish'), form = el('form'), fields = el('div', 'release-fields');
  const choices = select(softwareOptions(false), state.distributionSoftwareId || state.software[0].id); if (!choices.value) choices.value = state.software[0].id;
  choices.name = 'softwareId';
  const kindLabel = el('label', 'field release-kind', '发布方式'), kind = select([['package', '安装包'], ['link', '访问地址']], 'package'); kind.name = 'publishKind'; kindLabel.append(kind);
  const softwareLabel = el('label', 'field', '软件'); softwareLabel.append(choices);
  const versionLabel = el('label', 'field', '版本号'), version = el('input'); version.name = 'version'; version.required = true; version.maxLength = 40; version.placeholder = '例如 1.0.0'; version.pattern = '[0-9]{1,9}\\.[0-9]{1,9}\\.[0-9]{1,9}(\\.[0-9]{1,9})?'; versionLabel.append(version);
  const fileLabel = el('label', 'field', '安装包'), file = el('input'); file.name = 'package'; file.type = 'file'; file.required = true; file.accept = '.exe,.msi,.msix,.msixbundle,.zip,.7z'; fileLabel.append(file);
  const urlLabel = el('label', 'field', '访问地址'), url = el('input'); url.name = 'url'; url.type = 'url'; url.maxLength = 2048; url.placeholder = 'https://example.com/app'; urlLabel.append(url);
  fields.append(softwareLabel, versionLabel); const note = el('p', 'muted');
  const error = el('p', 'form-error'); error.hidden = true; error.setAttribute('role', 'alert');
  const publish = el('button', 'button primary', '上传并发布'); publish.type = 'submit'; const progress = el('p', 'muted'); progress.setAttribute('role', 'status');
  const updateKind = () => { const isLink = kind.value === 'link'; fileLabel.hidden = isLink; file.required = !isLink; file.disabled = isLink; urlLabel.hidden = !isLink; url.required = isLink; url.disabled = !isLink; publish.textContent = isLink ? '发布访问地址' : '上传并发布'; note.textContent = isLink ? '发布 HTTP 或 HTTPS 访问地址，访客可从应用目录直接打开。请为更新使用新版本号。' : '支持 EXE、MSI、MSIX、MSIXBundle、ZIP、7Z，单个最多 1 GiB。同一版本不能覆盖，更新时请使用新版本号。'; };
  kind.addEventListener('change', updateKind); updateKind();
  form.append(kindLabel, fields, fileLabel, urlLabel, note, error, publish, progress); panel.append(el('h2', '', '发布新版本'), form); wrap.append(panel);
  const history = el('section', 'card release-history'), deltaPanel = el('section', 'card release-deltas'); deltaPanel.id = 'releaseDeltas'; wrap.append(history, deltaPanel); $('content').replaceChildren(wrap);
  let historyTicket = 0;
  const load = async () => {
    const request = ++historyTicket, softwareId = choices.value; state.distributionSoftwareId = softwareId; history.replaceChildren(loading()); deltaPanel.replaceChildren(loading());
    try {
      const [data, deltas] = await Promise.all([api(`/api/v1/distribution/software/${encodeURIComponent(softwareId)}/releases`), api(`/api/v1/distribution/software/${encodeURIComponent(softwareId)}/deltas`)]);
      if (request !== historyTicket || ticket !== state.renderTicket) return;
      history.replaceChildren(el('h2', '', '已发布版本'));
      if (!data.items.length) history.append(el('p', 'muted', '尚未发布版本，发布后会自动出现在应用目录。'));
      for (const release of data.items) {
        const row = el('div', 'release-row'), copy = el('div'), isLink = release.kind === 'link', address = release.url || release.downloadUrl;
        copy.append(el('strong', '', `v${release.version}`), el('p', 'muted', isLink ? `访问地址 · ${address} · ${date(release.publishedUtc)}` : `${release.fileName} · ${size(release.size)} · ${date(release.publishedUtc)}`));
        const link = el('a', 'button secondary compact', isLink ? '访问应用' : '下载安装包'); link.href = isLink ? address : release.downloadUrl;
        if (isLink) { link.target = '_blank'; link.rel = 'noopener noreferrer'; } else link.setAttribute('download', release.fileName);
        row.append(copy, link); history.append(row);
      }
      deltaPanel.replaceChildren(el('h2', '', '增量更新分发'), el('p', 'muted', '发布新安装包后，服务端从最近的低版本同类型包生成增量包。补丁小于完整包的 60% 且重建校验通过后提供下载；完整包始终保留。'));
      const refresh = button('刷新增量状态', 'button secondary compact', load); refresh.id = 'refreshDeltas'; deltaPanel.append(refresh);
      const sdk = el('a', 'button secondary compact', '下载客户端更新 SDK / 示例'); sdk.href = '/api/v1/browser/sdks/managercore-updates/download'; deltaPanel.append(sdk);
      if (!deltas.items.length) deltaPanel.append(el('p', 'muted', '至少需要两个安装包版本才能生成增量包；访问地址不参与差分。'));
      const labels = { pending: '等待生成', building: '正在生成', ready: '可分发', skipped: '使用完整包', failed: '生成失败，使用完整包' };
      for (const delta of deltas.items) {
        const row = el('div', 'release-row'), copy = el('div');
        copy.append(el('strong', '', `v${delta.fromVersion} → v${delta.toVersion} · ${labels[delta.status] || delta.status}`));
        if (delta.status === 'ready') copy.append(el('p', 'muted', `${size(delta.patchSize)} / 完整包 ${size(delta.toSize)} · 节省 ${Math.round((1 - delta.patchSize / delta.toSize) * 100)}%`));
        else if (delta.reason) copy.append(el('p', 'muted', delta.reason));
        row.append(copy);
        if (delta.status === 'ready') { const link = el('a', 'button secondary compact', '下载增量包'); link.href = delta.patchUrl; row.append(link); }
        if (['failed', 'skipped'].includes(delta.status)) row.append(button('重新生成', 'button secondary compact', async event => {
          try { await busy(event.currentTarget, () => api(`/api/v1/distribution/software/${encodeURIComponent(softwareId)}/deltas`, { method: 'POST', body: { fromVersion: delta.fromVersion, toVersion: delta.toVersion } })); await load(); }
          catch (failure) { toast(failure.message); }
        }));
        deltaPanel.append(row);
      }
      deltaPanel.append(el('p', 'muted', '客户端需接入更新 API，并用实际旧发行文件的 SHA-256 选择补丁。普通网页无法检测已安装版本。'));
    } catch (failure) { if (request === historyTicket && ticket === state.renderTicket) { history.replaceChildren(errorCard(failure, load)); deltaPanel.replaceChildren(); } }
  };
  choices.addEventListener('change', load);
  form.addEventListener('submit', async event => {
    event.preventDefault(); error.hidden = true;
    const isLink = kind.value === 'link';
    if (isLink) { try { const address = new URL(url.value.trim()); if (!['http:', 'https:'].includes(address.protocol)) throw new Error(); } catch { error.textContent = '请输入有效的 HTTP 或 HTTPS 访问地址。'; error.hidden = false; return; } }
    else if (!file.files[0] || file.files[0].size === 0 || file.files[0].size > 1073741824) { error.textContent = '请选择非空安装包，最多 1 GiB。'; error.hidden = false; return; }
    let data;
    if (isLink) data = { version: version.value.trim(), url: url.value.trim() };
    else { data = new FormData(); data.append('version', version.value.trim()); data.append('package', file.files[0]); }
    const id = choices.value;
    choices.disabled = kind.disabled = version.disabled = file.disabled = url.disabled = true;
    progress.textContent = isLink ? '正在发布访问地址…' : '正在上传和保存，请保持此页面打开…';
    try { await busy(publish, () => api(`/api/v1/distribution/software/${encodeURIComponent(id)}/${isLink ? 'links' : 'releases'}`, { method: 'POST', body: data }), '正在发布…'); version.value = ''; if (isLink) url.value = ''; else file.value = ''; progress.textContent = '发布成功，应用目录已更新。'; toast(isLink ? '访问地址已发布。' : '安装包已发布。'); await load(); }
    catch (failure) { progress.textContent = ''; error.textContent = failure.message; error.hidden = false; }
    finally { choices.disabled = kind.disabled = version.disabled = false; updateKind(); }
  });
  await load();
}
function renderAccount(ticket) {
  if (ticket !== state.renderTicket) return;
  const ownerId = state.user.id, wrap = el('div'); wrap.append(pageHeading('账号设置', '编辑个人资料与头像，管理登录信息。'));
  const grid = el('div', 'account-grid account-profile-layout'), profile = el('section', 'card account-profile'), settings = el('div', 'account-settings-stack');
  const preview = userAvatar(displayName(state.user), state.user.avatarUrl, 'avatar profile-avatar'), profileName = el('h2', '', displayName(state.user));
  preview.id = 'profileAvatarPreview'; profileName.id = 'profileDisplayName';
  const usernameLabel = el('label', 'field', '登录用户名'), username = el('input'); username.name = 'username'; username.value = state.user.username; username.readOnly = true; usernameLabel.append(username);
  const avatarLabel = el('label', 'field', '选择头像'), file = el('input'); file.name = 'avatar'; file.type = 'file'; file.accept = 'image/png,image/jpeg,image/gif,image/webp'; avatarLabel.append(file);
  const avatarHint = el('p', 'avatar-hint', 'PNG、JPEG、GIF、WebP，最大 5 MiB。选择后可先预览，再上传。');
  const avatarError = el('p', 'form-error'); avatarError.hidden = true; avatarError.setAttribute('role', 'alert'); avatarError.id = 'profileAvatarError';
  const avatarActions = el('div', 'avatar-actions'), upload = button('上传头像', 'button primary compact'), remove = button('移除头像', 'button secondary compact'); avatarActions.append(upload, remove);
  upload.id = 'profileAvatarUpload'; remove.id = 'profileAvatarRemove';
  profile.append(preview, profileName, el('p', 'muted', '发布者个人资料'), usernameLabel, avatarLabel, avatarHint, avatarError, avatarActions, facts([['软件数量', `${state.software.length} 款`], ['账号 ID', state.user.id]]), button('退出登录', 'button secondary', logout));
  const details = el('section', 'card profile-details-card'), detailsForm = el('form'); detailsForm.id = 'profileForm'; details.append(el('h2', '', '个人资料'), el('p', 'muted', '昵称和头像会展示在你发布的应用旁。'), detailsForm);
  const inputs = {};
  for (const [name, label, limit, placeholder] of [['nickname', '昵称', 40, '不填写时显示登录用户名'], ['bio', '个人简介', 500, '简单介绍自己或团队'], ['contactEmail', '联系邮箱', 200, '用于联系你的邮箱'], ['website', '个人网站', 500, '个人网站或团队主页']]) {
    const field = el('label', 'field', label), input = el(name === 'bio' ? 'textarea' : 'input'); input.name = name; input.maxLength = limit; input.placeholder = placeholder; input.value = state.user[name] || ''; if (name === 'bio') input.rows = 4; if (name === 'contactEmail') input.inputMode = 'email'; field.append(input); detailsForm.append(field); inputs[name] = input;
  }
  const detailsError = el('p', 'form-error'); detailsError.hidden = true; detailsError.setAttribute('role', 'alert'); detailsError.id = 'profileDetailsError';
  const save = el('button', 'button primary', '保存个人资料'); save.type = 'submit'; detailsForm.append(detailsError, save);
  let selected = null, previewUrl = '', pending = false;
  const clearPreviewUrl = () => { if (previewUrl) { URL.revokeObjectURL(previewUrl); previewUrl = ''; } };
  accountCleanup = clearPreviewUrl;
  const updateButtons = () => { file.disabled = pending; save.disabled = pending; upload.disabled = pending || !selected; remove.disabled = pending || (!selected && !state.user?.avatarUrl); };
  const refreshSummary = () => { const name = displayName(state.user); profileName.textContent = name; renderAvatar(preview, name, previewUrl || state.user.avatarUrl); syncUserChrome(); };
  const clearSelection = () => { clearPreviewUrl(); selected = null; file.value = ''; };
  const applyUser = user => { if (state.user?.id !== ownerId) return false; state.user = user; refreshSummary(); return true; };
  const mutate = async (action, operation, errorNode, afterSuccess, message) => {
    if (pending) return;
    pending = true; errorNode.hidden = true; updateButtons();
    try { const user = await busy(action, operation); if (state.user?.id !== ownerId) return; afterSuccess?.(user); if (applyUser(user)) toast(message); }
    catch (failure) { if (failure.status !== 401) { errorNode.textContent = failure.message; errorNode.hidden = false; } }
    finally { pending = false; updateButtons(); }
  };
  file.addEventListener('change', () => {
    avatarError.hidden = true; clearPreviewUrl(); selected = null;
    const candidate = file.files[0];
    if (candidate) {
      const imageType = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'].includes(candidate.type) || (!candidate.type && /\.(png|jpe?g|gif|webp)$/i.test(candidate.name));
      if (!imageType || !candidate.size || candidate.size > 5 * 1024 * 1024) { avatarError.textContent = '请选择 PNG、JPEG、GIF 或 WebP 图片，大小不超过 5 MiB。'; avatarError.hidden = false; file.value = ''; }
      else { selected = candidate; previewUrl = URL.createObjectURL(candidate); }
    }
    refreshSummary(); updateButtons();
  });
  upload.addEventListener('click', () => { if (!selected) return; const data = new FormData(); data.append('avatar', selected); mutate(upload, () => api('/api/v1/account/avatar', { method: 'POST', body: data }), avatarError, clearSelection, '头像已上传。'); });
  remove.addEventListener('click', () => {
    if (!state.user?.avatarUrl) { clearSelection(); refreshSummary(); updateButtons(); return; }
    mutate(remove, () => api('/api/v1/account/avatar', { method: 'DELETE' }), avatarError, clearSelection, '头像已移除。');
  });
  detailsForm.addEventListener('submit', event => {
    event.preventDefault(); const values = Object.fromEntries(Object.entries(inputs).map(([key, input]) => [key, input.value]));
    mutate(save, () => api('/api/v1/account/profile', { method: 'PATCH', body: values }), detailsError, user => { for (const [key, input] of Object.entries(inputs)) if (input.value === values[key]) input.value = user[key] || ''; }, '个人资料已保存。');
  });
  updateButtons();
  const password = el('section', 'card password-card'); password.append(el('h2', '', '修改登录密码'), el('p', 'muted', '新密码不能为空，最多 128 个字符。')); const form = el('form');
  const passwords = {};
  for (const [name, title, placeholder, autocomplete] of [['currentPassword', '当前密码', '输入当前密码', 'current-password'], ['newPassword', '新密码', '输入新密码', 'new-password'], ['confirmPassword', '确认新密码', '再次输入新密码', 'new-password']]) { const label = el('label', 'field', title), input = el('input'); input.type = 'password'; input.name = name; input.required = true; input.minLength = 1; input.maxLength = 128; input.autocomplete = autocomplete; input.placeholder = placeholder; label.append(input); form.append(label); passwords[name] = input; }
  const error = el('p', 'form-error'); error.hidden = true; error.setAttribute('role', 'alert'); const submit = el('button', 'button primary', '保存新密码'); submit.type = 'submit'; form.append(error, submit);
  form.addEventListener('submit', async event => { event.preventDefault(); error.hidden = true; if (passwords.newPassword.value !== passwords.confirmPassword.value) { error.textContent = '两次输入的新密码不一致。'; error.hidden = false; return; } try { await busy(submit, () => api('/api/v1/account/change-password', { method: 'POST', body: { currentPassword: passwords.currentPassword.value, newPassword: passwords.newPassword.value } })); form.reset(); toast('登录密码已更新。'); } catch (failure) { if (failure.status !== 401) { error.textContent = failure.message; error.hidden = false; } } }); password.append(form); settings.append(details, password); grid.append(profile, settings); wrap.append(grid); $('content').replaceChildren(wrap);
}
async function logout() { try { await api('/api/v1/account/logout', { method: 'POST' }); state.user = null; state.software = []; $('authPassword').value = ''; navigate('catalog'); toast('已退出登录。'); } catch (error) { report(error); } }

$('authToggle').addEventListener('click', () => { state.register = !state.register; $('authTitle').textContent = state.register ? '创建发布者账号' : '欢迎回来'; $('authSubtitle').textContent = state.register ? '创建账号，开始管理你的软件与反馈。' : '登录账号，查看你的软件和用户反馈。'; $('authSubmit').textContent = state.register ? '创建账号并登录 →' : '登录管理中心 →'; $('authSwitchText').textContent = state.register ? '已经有账号？' : '还没有账号？'; $('authToggle').textContent = state.register ? '返回登录' : '创建账号'; $('authPassword').autocomplete = state.register ? 'new-password' : 'current-password'; showError('authError', ''); });
$('authForm').addEventListener('submit', async event => {
  event.preventDefault(); showError('authError', '');
  try { await busy($('authSubmit'), async () => { await api(`/api/v1/account/${state.register ? 'register' : 'login'}`, { method: 'POST', body: { username: $('authUsername').value.trim(), password: $('authPassword').value } }); $('authPassword').value = ''; await renderRoute(); }); }
  catch (error) { showError('authError', error.message); }
});
$('softwareForm').addEventListener('submit', async event => {
  event.preventDefault(); showError('softwareError', '');
  const website = $('softwareWebsite').value.trim(); if (website && !websiteAddress(website)) { showError('softwareError', '请输入完整的 HTTP 或 HTTPS 网站地址，例如 http://192.168.1.50:8080。'); return; }
  try { await busy($('softwareSave'), async () => { const id = state.editId; await api(id ? `/api/v1/software/${encodeURIComponent(id)}` : '/api/v1/software', { method: id ? 'PATCH' : 'POST', body: { name: $('softwareName').value.trim(), description: $('softwareDescription').value.trim(), websiteUrl: website, acceptsFeedback: $('softwareAccepts').checked } }); $('softwareDialog').close(); await loadSoftware(); await renderRoute(); toast(id ? '软件资料已更新。' : '软件已登记，可发布安装包或网站。'); }); }
  catch (error) { if (error.status !== 401) showError('softwareError', error.message); }
});
$('savePackageForm').addEventListener('submit', event => {
  event.preventDefault(); showError('savePackageError', ''); const release = pendingSavePackage; if (!release) return;
  const extension = release.fileName.slice(release.fileName.lastIndexOf('.')); let name = $('savePackageName').value.trim();
  if (name && !name.includes('.')) name += extension;
  if (!name || name.length > 180 || /[\u0000-\u001f\u007f<>:"/\\|?*]/.test(name) || !name.toLowerCase().endsWith(extension.toLowerCase())) { showError('savePackageError', `文件名须为 1–180 个字符，不包含路径，并保留 ${extension} 扩展名。`); return; }
  const address = new URL(release.downloadUrl, location.origin); address.searchParams.set('fileName', name);
  const link = el('a'); link.href = address.href; link.download = name; link.hidden = true; document.body.append(link); link.click(); link.remove();
  $('savePackageDialog').close(); toast('已交给浏览器下载。保存位置由浏览器设置决定。');
});
$('savePackageDialog').addEventListener('close', () => { pendingSavePackage = null; $('savePackageName').value = ''; showError('savePackageError', ''); });
$('rejectForm').addEventListener('submit', async event => {
  event.preventDefault(); showError('rejectError', ''); const reason = $('rejectReason').value.trim(); if (!reason) { showError('rejectError', '请填写拒绝原因。'); return; }
  try { await busy($('rejectSave'), () => updateStatus(state.rejectingId, 'Rejected', reason)); $('rejectDialog').close(); }
  catch (error) { if (error.status !== 401) showError('rejectError', error.message); }
});
document.querySelectorAll('[data-close]').forEach(node => node.addEventListener('click', () => $(node.dataset.close).close()));
$('agentPromptCopy').addEventListener('click', copyAgentPrompt);
$('agentPromptRetry').addEventListener('click', generateAgentPrompt);
$('agentPublishDialog').addEventListener('close', () => { state.agentPromptTicket++; $('agentPromptText').value = ''; $('agentPromptField').hidden = true; $('agentPromptCopy').disabled = true; });
document.querySelectorAll('dialog').forEach(dialog => dialog.addEventListener('click', event => { if (event.target === dialog) { const rect = dialog.getBoundingClientRect(); if (event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) dialog.close(); } }));
$('mobileMenu').addEventListener('click', () => { const open = !$('sidebar').classList.contains('open'); $('sidebar').classList.toggle('open', open); $('sidebarBackdrop').hidden = !open; $('mobileMenu').setAttribute('aria-expanded', String(open)); });
$('sidebarBackdrop').addEventListener('click', closeSidebar);
window.addEventListener('hashchange', renderRoute);
window.addEventListener('keydown', event => { if (event.key === 'Escape') closeSidebar(); });
window.addEventListener('resize', () => { if (window.innerWidth > 760) closeSidebar(); });
window.addEventListener('pagehide', cleanupAccount);

// Every fresh visit starts at the public catalog unless a publisher link was explicitly opened.
renderRoute();
