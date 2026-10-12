const $ = id => document.getElementById(id);
const categories = { Problem: '问题', Suggestion: '建议', Experience: '体验', Other: '其他' };
const statuses = { PendingReview: '待接受', Accepted: '已接受', Rejected: '已拒绝', Completed: '已完成', UserClosed: '用户已关闭' };
const views = { overview: '概览', software: '我的软件', feedback: '用户反馈', distribution: '软件分发', account: '账号设置' };
const state = { user: null, software: [], csrf: null, csrfPromise: null, view: 'overview', register: false, editId: null, detail: null, rejectingId: null, renderTicket: 0, feedbackTicket: 0, detailTicket: 0, filters: { softwareId: '', category: '', status: 'processing', query: '', page: 1, pageSize: 20 } };
let toastTimer, searchTimer;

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
  for (const [label, value] of entries) node.append(el('dt', '', label), el('dd', '', value || '—'));
  return node;
}
function select(options, current, className = 'filter-control') {
  const node = el('select', className);
  for (const [value, text] of options) { const option = el('option', '', text); option.value = value; node.append(option); }
  node.value = current;
  return node;
}
function softwareOptions(all = true) { return [...(all ? [['', '全部软件']] : []), ...state.software.map(item => [item.id, item.name])]; }
function closeDialogs() { document.querySelectorAll('dialog[open]').forEach(dialog => dialog.close()); }
function showAuth() {
  state.user = null; state.software = []; state.detail = null; state.csrf = null;
  state.renderTicket++; state.feedbackTicket++; state.detailTicket++;
  closeDialogs(); closeSidebar();
  $('boot').hidden = true; $('workspace').hidden = true; $('auth').hidden = false;
  document.title = 'ManagerCore · 登录';
}
async function csrf() {
  if (state.csrf) return state.csrf;
  if (!state.csrfPromise) state.csrfPromise = (async () => {
    const response = await fetch('/api/v1/account/csrf', { credentials: 'same-origin', headers: { Accept: 'application/json' }, cache: 'no-store' });
    if (!response.ok) throw new Error('无法建立安全会话，请刷新页面后重试。');
    const result = await response.json();
    if (!result.token) throw new Error('安全会话资料无效。');
    state.csrf = result.token; return result.token;
  })().finally(() => { state.csrfPromise = null; });
  return state.csrfPromise;
}
async function api(url, options = {}) {
  const method = options.method || 'GET';
  const headers = { Accept: 'application/json', ...options.headers };
  if (method !== 'GET' && method !== 'HEAD') headers['X-CSRF-Token'] = await csrf();
  let body;
  if (options.body !== undefined) { headers['Content-Type'] = 'application/json'; body = JSON.stringify(options.body); }
  const response = await fetch(url, { method, headers, body, credentials: 'same-origin', cache: 'no-store' });
  const text = await response.text();
  let payload;
  try { payload = text ? JSON.parse(text) : null; } catch { payload = null; }
  if (!response.ok) {
    const error = new Error(payload?.detail || payload?.title || (response.status === 401 ? '登录已过期，请重新登录。' : text || `请求失败（${response.status}）`));
    error.status = response.status;
    if (response.status === 401 && state.user) { showAuth(); toast('登录已过期，请重新登录。'); }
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
function showWorkspace() {
  $('boot').hidden = true; $('auth').hidden = true; $('workspace').hidden = false;
  $('sidebarUsername').textContent = state.user.username; $('headerUsername').textContent = state.user.username;
  $('sidebarAvatar').textContent = avatar(state.user.username); $('headerAvatar').textContent = avatar(state.user.username);
  renderRoute();
}
function closeSidebar() { $('sidebar').classList.remove('open'); $('sidebarBackdrop').hidden = true; $('mobileMenu').setAttribute('aria-expanded', 'false'); }
function navigate(view) { if (location.hash === `#${view}`) renderRoute(); else location.hash = view; }
function jumpFeedback(softwareId = '', id = null) {
  state.filters = { ...state.filters, softwareId, category: '', status: 'processing', query: '', page: 1 };
  state.pendingDetailId = id;
  if (id) state.filters.status = 'all';
  navigate('feedback');
}
async function renderRoute() {
  if (!state.user) return;
  const name = location.hash.slice(1).split('?')[0]; state.view = views[name] ? name : 'overview';
  const ticket = ++state.renderTicket; state.detail = null; state.detailTicket++;
  closeSidebar();
  $('breadcrumbTitle').textContent = views[state.view]; document.title = `ManagerCore · ${views[state.view]}`;
  document.querySelectorAll('[data-view]').forEach(link => { const active = link.dataset.view === state.view; link.classList.toggle('active', active); if (active) link.setAttribute('aria-current', 'page'); else link.removeAttribute('aria-current'); });
  const current = state.view;
  $('content').replaceChildren(loading());
  try {
    if (current === 'overview') await renderOverview(ticket);
    else if (current === 'software') renderSoftware(ticket);
    else if (current === 'feedback') renderFeedback(ticket);
    else if (current === 'distribution') renderDistribution(ticket);
    else renderAccount(ticket);
  } catch (error) { if (ticket === state.renderTicket && state.user) $('content').replaceChildren(errorCard(error, renderRoute)); }
}

async function renderOverview(ticket) {
  const [stats, recent] = await Promise.all([api('/api/v1/manage/feedback/stats'), api('/api/v1/manage/feedback?status=all&page=1&pageSize=5')]);
  if (ticket !== state.renderTicket) return;
  $('feedbackNavCount').textContent = stats.pendingReview ? String(stats.pendingReview) : '';
  const wrap = el('div');
  wrap.append(pageHeading('工作空间概览', `你好，${state.user.username}。这里是你的软件与用户反馈。`, [button('＋ 登记软件', 'button primary', () => openSoftware())]));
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
  for (const [icon, title, subtitle, action] of [['＋', '登记新软件', '创建专属软件空间', () => openSoftware()], ['⌘', '接入反馈 API', '获取软件 ID 与接入示例', () => navigate('software')], ['↥', '了解软件分发', '预留版本与安装包分发入口', () => navigate('distribution')]]) { const row = button('', 'quick-item', action), copy = el('div'); copy.append(el('strong', '', title), el('small', '', subtitle)); row.append(el('span', 'quick-icon', icon), copy, el('span', '', '›')); quickList.append(row); }
  quick.append(quickList); grid.append(recentCard, quick); wrap.append(grid); $('content').replaceChildren(wrap);
}
function renderSoftware(ticket) {
  if (ticket !== state.renderTicket) return;
  const wrap = el('div'); wrap.append(pageHeading('我的软件', '每款软件独立管理，统一收集反馈与准备分发。', [button('＋ 登记软件', 'button primary', () => openSoftware())]));
  if (!state.software.length) { const card = el('section', 'card'); card.append(empty('▦', '为你的第一款软件创建空间', '登记软件后，你会获得唯一的软件 ID，用它将反馈准确送达这里。', button('＋ 登记软件', 'button primary', () => openSoftware()))); wrap.append(card); }
  else { const grid = el('section', 'software-grid'); for (const item of state.software) { const card = el('article', 'card software-card'), top = el('div', 'software-card-top'); top.append(el('div', 'software-symbol', avatar(item.name)), badge(item.acceptsFeedback ? '接收反馈中' : '反馈已暂停', item.acceptsFeedback ? 'enabled' : 'disabled')); const meta = el('div', 'software-meta'); meta.append(el('span', '', `登记于 ${date(item.createdUtc, true)}`), el('span', '', '独立软件空间')); const actions = el('div', 'software-card-actions'); actions.append(button('接入与详情', 'button secondary compact', () => openSoftwareDetails(item.id)), button('查看反馈', 'button secondary compact', () => jumpFeedback(item.id))); const edit = button('编辑', 'text-button', () => openSoftware(item)); edit.style.fontSize = '10px'; const description = el('p', 'software-description', item.description || '尚未添加软件简介。'); card.append(top, el('h2', '', item.name), description, meta, actions); meta.lastChild.replaceWith(edit); grid.append(card); } wrap.append(grid); }
  $('content').replaceChildren(wrap);
}
function openSoftware(item = null) {
  state.editId = item?.id || null; $('softwareForm').reset();
  $('softwareName').value = item?.name || ''; $('softwareDescription').value = item?.description || ''; $('softwareAccepts').checked = item ? item.acceptsFeedback : true;
  $('softwareDialogTitle').textContent = item ? '编辑软件' : '登记软件'; $('softwareSave').textContent = item ? '保存更改' : '登记软件'; showError('softwareError', '');
  $('softwareDialog').showModal(); $('softwareName').focus();
}
async function copyText(value, node) {
  try { await navigator.clipboard.writeText(value); const old = node.textContent; node.textContent = '已复制'; setTimeout(() => { node.textContent = old; }, 1800); } catch { toast('复制未完成。可以选中内容后手动复制。', true); }
}
function codeSample(title, text) { const wrap = el('div'), heading = el('div', 'code-heading'), copy = button('复制', 'button secondary compact'); copy.addEventListener('click', () => copyText(text, copy)); heading.append(el('h3', '', title), copy); wrap.append(heading, el('pre', 'code-block', text)); return wrap; }
async function openSoftwareDetails(id) {
  const dialog = $('softwareDetailsDialog'), target = $('softwareDetails'); target.replaceChildren(loading()); dialog.showModal();
  try {
    const item = await api(`/api/v1/software/${encodeURIComponent(id)}`);
    if (!dialog.open || !state.user) return;
    const heading = el('div', 'modal-heading'), copy = el('div'); copy.append(el('span', 'eyebrow', '软件详情与 API 接入'), el('h2', '', item.name)); heading.append(copy, button('×', 'icon-button', () => dialog.close())); heading.lastChild.setAttribute('aria-label', '关闭');
    const summary = el('div', 'integration-summary'); summary.append(el('div', 'software-symbol', avatar(item.name))); const summaryCopy = el('div'); summaryCopy.append(badge(item.acceptsFeedback ? '接收反馈中' : '反馈已暂停', item.acceptsFeedback ? 'enabled' : 'disabled'), el('p', '', item.description || '尚未添加软件简介。')); summary.append(summaryCopy);
    const info = el('div', 'integration-facts'); info.append(facts([['软件 ID', item.id], ['服务地址', location.origin], ['提交接口', 'POST /api/v1/feedback']]));
    const powershell = `# Windows PowerShell 5.1 / PowerShell 7\n# 首次提交生成 token 并保存；重试复用相同 token 和 submissionId。\n$tokenBytes = New-Object byte[] 32\n$tokenRandom = [Security.Cryptography.RandomNumberGenerator]::Create()\ntry { $tokenRandom.GetBytes($tokenBytes) } finally { $tokenRandom.Dispose() }\n$token = [Convert]::ToBase64String($tokenBytes).TrimEnd('=').Replace('+','-').Replace('/','_')\n$submissionId = [Guid]::NewGuid().ToString()\n$body = @{\n  softwareId = '${item.id}'\n  submissionId = $submissionId\n  category = 'Problem'\n  title = '反馈标题'\n  body = '请详细描述问题、复现步骤或改进建议。'\n  reporterName = '软件用户'\n  appVersion = '1.0.0'\n} | ConvertTo-Json\n$requestArgs = @{\n  Method = 'Post'\n  Uri = '${location.origin}/api/v1/feedback'\n  Headers = @{ 'X-Feedback-Token' = $token }\n  ContentType = 'application/json; charset=utf-8'\n  Body = [Text.Encoding]::UTF8.GetBytes($body)\n}\nInvoke-RestMethod @requestArgs`;
    const csharp = `// 首次提交前生成，并在客户端安全保存。重试复用 token 和 submissionId。\nvar token = Convert.ToBase64String(\n    System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))\n    .TrimEnd('=').Replace('+', '-').Replace('/', '_');\nvar submissionId = Guid.NewGuid().ToString();\n\nusing var http = new HttpClient();\nusing var request = new HttpRequestMessage(HttpMethod.Post,\n    "${location.origin}/api/v1/feedback");\nrequest.Headers.Add("X-Feedback-Token", token);\nrequest.Content = System.Net.Http.Json.JsonContent.Create(new {\n    softwareId = "${item.id}", submissionId,\n    category = "Problem", title = "反馈标题",\n    body = "请详细描述问题或建议。",\n    reporterName = "软件用户", appVersion = "1.0.0"\n});\nusing var response = await http.SendAsync(request);\nresponse.EnsureSuccessStatusCode();\nvar receiptJson = await response.Content.ReadAsStringAsync();`;
    const curlCommand = `# Bash：先生成并保存 token（32 字节随机 Base64URL）与 submissionId（UUID）\n# 重试同一反馈时复用这两个变量。\ncurl --request POST '${location.origin}/api/v1/feedback' \\\n  --header "X-Feedback-Token: $token" \\\n  --header 'Content-Type: application/json' \\\n  --data-binary @- <<JSON\n{\n  "softwareId": "${item.id}",\n  "submissionId": "$submissionId",\n  "category": "Problem",\n  "title": "反馈标题",\n  "body": "请详细描述问题或建议。",\n  "reporterName": "软件用户",\n  "appVersion": "1.0.0"\n}\nJSON`;
    const actions = el('div', 'modal-actions'); actions.append(button('编辑软件', 'button secondary', () => { dialog.close(); openSoftware(item); }), button('查看反馈', 'button primary', () => { dialog.close(); jumpFeedback(item.id); }));
    target.replaceChildren(heading, summary, info, el('p', 'muted', '用软件 ID 指定反馈归属。客户端无需登录发布者账号即可提交反馈。'), codeSample('PowerShell 接入示例', powershell), codeSample('curl 接口示例', curlCommand), codeSample('C# 接入示例', csharp), el('p', 'integration-note', 'X-Feedback-Token 是提交者持有的随机令牌，用于查询与关闭自己的反馈；它不是发布者的管理密钥。收到回执后保存 id。查询 GET /api/v1/feedback/{id}、关闭 POST /api/v1/feedback/{id}/close 均携带同一令牌。支持 Problem、Suggestion、Experience、Other 四种分类。有附件时使用 multipart/form-data，metadata 字段放同样的 JSON 资料。'), actions);
  } catch (error) { if (dialog.open && state.user) target.replaceChildren(errorCard(error, () => { dialog.close(); openSoftwareDetails(id); }), button('关闭', 'button secondary', () => dialog.close())); }
}

function renderFeedback(ticket) {
  if (ticket !== state.renderTicket) return;
  const wrap = el('div'); wrap.append(pageHeading('用户反馈', '把每一个声音，转化为下一次改进。', [button('↻ 刷新', 'button secondary', () => loadFeedback())]));
  const layout = el('div', 'feedback-layout'), list = el('section', 'card feedback-list-card'), toolbar = el('div', 'feedback-toolbar');
  const software = select(softwareOptions(), state.filters.softwareId); software.setAttribute('aria-label', '按软件筛选');
  const category = select([['', '全部分类'], ...Object.entries(categories)], state.filters.category); category.setAttribute('aria-label', '按分类筛选');
  const status = select([['processing', '处理中'], ['all', '全部状态'], ...Object.entries(statuses)], state.filters.status); status.setAttribute('aria-label', '按状态筛选');
  const searchWrap = el('div', 'search-wrap'), search = el('input', 'filter-control'); search.type = 'search'; search.placeholder = '搜索反馈标题或正文'; search.setAttribute('aria-label', '搜索反馈'); search.value = state.filters.query; search.maxLength = 200; searchWrap.append(el('span', '', '⌕'), search); toolbar.append(software, category, status, searchWrap);
  const body = el('div'), detail = el('section', 'card feedback-detail'); detail.setAttribute('aria-label', '反馈详情'); detail.append(empty('▤', '选择一条反馈', '点击左侧反馈，查看完整内容与处理操作。', null, true));
  list.append(toolbar, body); layout.append(list, detail); wrap.append(layout); $('content').replaceChildren(wrap);
  state.feedbackUI = { body, detail, ticket };
  for (const [control, key] of [[software, 'softwareId'], [category, 'category'], [status, 'status']]) control.addEventListener('change', () => { clearTimeout(searchTimer); state.filters[key] = control.value; state.filters.query = search.value.trim(); state.filters.page = 1; loadFeedback(); });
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
    if (!result.items?.length) { ui.body.replaceChildren(empty('▤', '没有符合条件的反馈', state.software.length ? '尝试选择其他软件、分类或状态，或者清除搜索条件。' : '先登记软件并接入反馈 API，用户反馈会显示在这里。', null, true)); return; }
    const table = el('table', 'feedback-table'), head = el('thead'), header = el('tr'); for (const title of ['反馈内容', '状态', '更新']) header.append(el('th', '', title)); head.append(header); table.append(head); const tbody = el('tbody');
    for (const issue of result.items) { const row = el('tr'); row.dataset.id = issue.id; row.tabIndex = 0; row.classList.toggle('selected', state.detail?.id === issue.id); row.setAttribute('aria-label', `${issue.title}，${statuses[issue.status] || issue.status}`); const title = el('td'), meta = el('div', 'feedback-meta'); meta.append(el('span', '', issue.softwareName), el('span', '', categories[issue.category] || issue.category)); title.append(el('strong', 'feedback-title', issue.title), meta); const status = el('td'); status.append(badge(issue.status)); const updated = el('td', 'feedback-time', date(issue.updatedUtc, true)); updated.title = date(issue.updatedUtc); row.append(title, status, updated); const choose = () => loadDetail(issue.id); row.addEventListener('click', choose); row.addEventListener('keydown', event => { if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); choose(); } }); tbody.append(row); }
    table.append(tbody); const pagination = el('div', 'pagination'), buttons = el('div', 'page-buttons'), pages = Math.max(1, Math.ceil(result.total / result.pageSize));
    const prev = button('← 上一页', 'button secondary compact', () => { state.filters.page = Math.max(1, state.filters.page - 1); loadFeedback(); }); prev.disabled = result.page <= 1;
    const next = button('下一页 →', 'button secondary compact', () => { state.filters.page++; loadFeedback(); }); next.disabled = result.page >= pages;
    buttons.append(prev, el('span', 'page-number', `${result.page} / ${pages}`), next); pagination.append(el('span', '', `共 ${result.total} 条反馈`), buttons); ui.body.replaceChildren(table, pagination);
  } catch (error) { if (ticket === state.feedbackTicket && ui.ticket === state.renderTicket && state.user) ui.body.replaceChildren(errorCard(error, loadFeedback)); }
}
async function loadDetail(id) {
  const ui = state.feedbackUI; if (!ui || state.view !== 'feedback' || ui.ticket !== state.renderTicket) return;
  const ticket = ++state.detailTicket; ui.detail.replaceChildren(loading());
  try { const item = await api(`/api/v1/manage/feedback/${encodeURIComponent(id)}`); if (ticket !== state.detailTicket || ui.ticket !== state.renderTicket) return; state.detail = item; renderDetail(item, ui.detail); ui.body.querySelectorAll('tr[data-id]').forEach(row => row.classList.toggle('selected', row.dataset.id === id)); if (matchMedia('(max-width: 1200px)').matches) ui.detail.scrollIntoView({ behavior: 'smooth', block: 'start' }); }
  catch (error) { if (ticket === state.detailTicket && ui.ticket === state.renderTicket && state.user) ui.detail.replaceChildren(errorCard(error, () => loadDetail(id))); }
}
function attachmentUrl(value) { try { const url = new URL(value, location.origin); return url.origin === location.origin && /^\/api\//.test(url.pathname) ? url.href : null; } catch { return null; } }
function renderDetail(item, target) {
  const top = el('div', 'detail-topline'); top.append(badge(item.status), badge(categories[item.category] || item.category, 'category'));
  const software = el('div', 'detail-software'); software.append(el('span', '', '▦'), el('span', '', `${item.softwareName} · ${item.appVersion || '未提供版本'}`));
  const body = el('div', 'detail-body', item.body), metadata = facts([['提交者', item.reporterName || '匿名用户'], ['软件版本', item.appVersion], ['操作系统', item.osDescription], ['系统架构', [item.osArchitecture, item.processArchitecture].filter(Boolean).join(' / ')], ['创建时间', date(item.createdUtc)], ['更新时间', date(item.updatedUtc)]]);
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
function renderDistribution(ticket) {
  if (ticket !== state.renderTicket) return;
  const wrap = el('div'); wrap.append(pageHeading('软件分发', '软件管理中心的版本与安装包分发入口。'));
  const card = el('section', 'card distribution-card'), visual = el('div', 'distribution-visual'); visual.append(el('span', '', '↥')); const copy = el('div', 'distribution-copy');
  copy.append(badge('待接入', 'category'), el('h2', '', '为下一次发布，留好位置'), el('p', '', '软件分发是管理中心的独立模块。版本登记、安装包上传与下载能力接入后，可以从这里管理每款软件的发布内容。'));
  const choices = select([['', '选择软件，查看分发空间'], ...state.software.map(item => [item.id, item.name])], ''); choices.setAttribute('aria-label', '选择分发软件'); const chosen = el('p', 'integration-note'); choices.addEventListener('change', () => { const item = state.software.find(item => item.id === choices.value); chosen.textContent = item ? `已选择 ${item.name}。该软件的分发能力尚未接入。` : ''; });
  copy.append(choices, chosen); if (!state.software.length) copy.append(button('先登记软件 →', 'text-button', () => openSoftware())); card.append(visual, copy); wrap.append(card);
  const note = el('section', 'card distribution-note'); note.append(el('span', '', '◇'), el('p', '', '反馈与分发共享软件身份，各自独立管理。当前已提供软件登记和反馈处理；分发页面暂不提供上传、发布或下载操作。')); wrap.append(note); $('content').replaceChildren(wrap);
}
function renderAccount(ticket) {
  if (ticket !== state.renderTicket) return;
  const wrap = el('div'); wrap.append(pageHeading('账号设置', '管理登录信息，保护你的软件工作空间。')); const grid = el('div', 'account-grid'), profile = el('section', 'card account-profile');
  profile.append(el('div', 'avatar', avatar(state.user.username)), el('h2', '', state.user.username), el('p', 'muted', '发布者账号 · 独立的软件与反馈空间'), facts([['软件数量', `${state.software.length} 款`], ['账号 ID', state.user.id]]), button('退出登录', 'button secondary', logout));
  const password = el('section', 'card password-card'); password.append(el('h2', '', '修改登录密码'), el('p', 'muted', '使用 8–128 位、包含字母和数字的密码。')); const form = el('form');
  const inputs = {};
  for (const [name, title, placeholder, autocomplete] of [['currentPassword', '当前密码', '输入当前密码', 'current-password'], ['newPassword', '新密码', '输入新密码，至少 8 位', 'new-password'], ['confirmPassword', '确认新密码', '再次输入新密码', 'new-password']]) { const label = el('label', 'field', title), input = el('input'); input.type = 'password'; input.name = name; input.required = true; input.maxLength = 128; if (name !== 'currentPassword') input.minLength = 8; input.autocomplete = autocomplete; input.placeholder = placeholder; label.append(input); form.append(label); inputs[name] = input; }
  const error = el('p', 'form-error'); error.hidden = true; error.setAttribute('role', 'alert'); const submit = el('button', 'button primary', '保存新密码'); submit.type = 'submit'; form.append(error, submit);
  form.addEventListener('submit', async event => { event.preventDefault(); error.hidden = true; if (inputs.newPassword.value !== inputs.confirmPassword.value) { error.textContent = '两次输入的新密码不一致。'; error.hidden = false; return; } if (!/[A-Za-z]/.test(inputs.newPassword.value) || !/[0-9]/.test(inputs.newPassword.value)) { error.textContent = '新密码须同时包含字母和数字。'; error.hidden = false; return; } try { await busy(submit, () => api('/api/v1/account/change-password', { method: 'POST', body: { currentPassword: inputs.currentPassword.value, newPassword: inputs.newPassword.value } })); form.reset(); state.csrf = null; toast('登录密码已更新。'); } catch (failure) { if (failure.status !== 401) { error.textContent = failure.message; error.hidden = false; } } }); password.append(form); grid.append(profile, password); wrap.append(grid); $('content').replaceChildren(wrap);
}
async function logout() { try { await api('/api/v1/account/logout', { method: 'POST' }); showAuth(); $('authPassword').value = ''; toast('已退出登录。'); } catch (error) { report(error); } }

$('authToggle').addEventListener('click', () => { state.register = !state.register; $('authTitle').textContent = state.register ? '创建发布者账号' : '欢迎回来'; $('authSubtitle').textContent = state.register ? '创建账号，开始管理你的软件与反馈。' : '登录账号，查看你的软件和用户反馈。'; $('authSubmit').textContent = state.register ? '创建账号并登录 →' : '登录管理中心 →'; $('authSwitchText').textContent = state.register ? '已经有账号？' : '还没有账号？'; $('authToggle').textContent = state.register ? '返回登录' : '创建账号'; $('authPassword').autocomplete = state.register ? 'new-password' : 'current-password'; showError('authError', ''); });
$('authForm').addEventListener('submit', async event => {
  event.preventDefault(); showError('authError', '');
  if (state.register && (!/[A-Za-z]/.test($('authPassword').value) || !/[0-9]/.test($('authPassword').value))) { showError('authError', '密码须同时包含字母和数字。'); return; }
  try { await busy($('authSubmit'), async () => { await api(`/api/v1/account/${state.register ? 'register' : 'login'}`, { method: 'POST', body: { username: $('authUsername').value.trim(), password: $('authPassword').value } }); state.csrf = null; state.user = await api('/api/v1/account/me'); await loadSoftware(); $('authPassword').value = ''; showWorkspace(); }); }
  catch (error) { showError('authError', error.message); }
});
$('softwareForm').addEventListener('submit', async event => {
  event.preventDefault(); showError('softwareError', '');
  try { await busy($('softwareSave'), async () => { const id = state.editId; await api(id ? `/api/v1/software/${encodeURIComponent(id)}` : '/api/v1/software', { method: id ? 'PATCH' : 'POST', body: { name: $('softwareName').value.trim(), description: $('softwareDescription').value.trim(), acceptsFeedback: $('softwareAccepts').checked } }); $('softwareDialog').close(); await loadSoftware(); await renderRoute(); toast(id ? '软件资料已更新。' : '软件已登记，可以开始接入反馈 API。'); }); }
  catch (error) { if (error.status !== 401) showError('softwareError', error.message); }
});
$('rejectForm').addEventListener('submit', async event => {
  event.preventDefault(); showError('rejectError', ''); const reason = $('rejectReason').value.trim(); if (!reason) { showError('rejectError', '请填写拒绝原因。'); return; }
  try { await busy($('rejectSave'), () => updateStatus(state.rejectingId, 'Rejected', reason)); $('rejectDialog').close(); }
  catch (error) { if (error.status !== 401) showError('rejectError', error.message); }
});
document.querySelectorAll('[data-close]').forEach(node => node.addEventListener('click', () => $(node.dataset.close).close()));
document.querySelectorAll('dialog').forEach(dialog => dialog.addEventListener('click', event => { if (event.target === dialog) { const rect = dialog.getBoundingClientRect(); if (event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) dialog.close(); } }));
$('mobileMenu').addEventListener('click', () => { const open = !$('sidebar').classList.contains('open'); $('sidebar').classList.toggle('open', open); $('sidebarBackdrop').hidden = !open; $('mobileMenu').setAttribute('aria-expanded', String(open)); });
$('sidebarBackdrop').addEventListener('click', closeSidebar);
window.addEventListener('hashchange', renderRoute);
window.addEventListener('keydown', event => { if (event.key === 'Escape') closeSidebar(); });
window.addEventListener('resize', () => { if (window.innerWidth > 760) closeSidebar(); });

async function boot() {
  try { state.user = await api('/api/v1/account/me'); await loadSoftware(); showWorkspace(); }
  catch (error) { showAuth(); if (error.status !== 401) showError('authError', error.message); }
}
boot();
