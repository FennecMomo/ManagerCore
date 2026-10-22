// Source-level DOM tests. No browser process, CDP, server, or real network is used.
// Setup: npm install --prefix .local/ui-tests happy-dom --no-audit --no-fund
// Run: node tools/Test-Catalog.mjs
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { Window } from '../.local/ui-tests/node_modules/happy-dom/lib/index.js';

const html = await readFile(new URL('../ManagerCore.Server/wwwroot/index.html', import.meta.url), 'utf8');
const source = await readFile(new URL('../ManagerCore.Server/wwwroot/app.js', import.meta.url), 'utf8');
const marketPath = '/api/v1/distribution/market';
const mePath = '/api/v1/account/me';
const promptPath = '/api/v1/browser/agent-publish/prompt';
const defaultUser = { id: 'publisher-test-id', username: 'publisher_test', nickname: '', displayName: 'publisher_test', bio: '', contactEmail: '', website: '', avatarUrl: null };
function promptData() {
  return {
    token: 'unit-test-agent-publish-token', expiresUtc: null,
    skillPath: '/api/v1/browser/skills/managercore-publish/SKILL.md',
    downloadPath: '/api/v1/browser/skills/managercore-publish/download',
    apiBase: '/api/v1/agent/publish', skillName: 'managercore-publish', skillVersion: '1.1.0', manifestPath: '/api/v1/browser/skills'
  };
}
const software = {
  id: 'test-software', name: '目录测试软件', description: '公开下载与发布者管理',
  softwareKey: 'catalog-test', acceptsFeedback: true, isListed: true, websiteUrl: null,
  createdUtc: '2026-10-22T00:00:00Z', updatedUtc: '2026-10-22T00:00:00Z'
};
const publicItem = {
  ...software, publisher: 'publisher_test', publisherId: defaultUser.id, publisherAvatarUrl: null,
  release: { kind: 'package', version: '1.2.3', fileName: 'catalog-test.zip', size: 1024, downloadUrl: '/api/v1/distribution/downloads/test-package' }
};
const linkRelease = { kind: 'link', version: '2.0.0', url: 'https://apps.example.test/catalog', downloadUrl: 'https://apps.example.test/catalog', publishedUtc: '2026-10-22T00:00:00Z' };

function json(data, status = 200) {
  return new Response(JSON.stringify(data), { status, headers: { 'Content-Type': 'application/json' } });
}
function deferred() {
  let resolve;
  const promise = new Promise(value => { resolve = value; });
  return { promise, resolve };
}
async function until(predicate, description) {
  for (let attempt = 0; attempt < 120; attempt++) {
    if (predicate()) return;
    await new Promise(resolve => setTimeout(resolve, 5));
  }
  throw new Error(`Timed out: ${description}`);
}
async function flush() {
  for (let attempt = 0; attempt < 6; attempt++) await new Promise(resolve => setTimeout(resolve, 5));
}
async function fixture({ hash = '', authenticated = false, clipboard = 'success', marketItems = [publicItem], releases = [], deltas = [], user = defaultUser, softwareItems = [software], secureContext = false, picker = null } = {}) {
  const window = new Window({
    url: `http://managercore.test/${hash}`,
    settings: {
      enableJavaScriptEvaluation: true,
      disableJavaScriptFileLoading: true,
      enableCSSFileLoading: false,
      enableImageFileLoading: false,
      suppressInsecureJavaScriptEnvironmentWarning: true
    }
  });
  const calls = [], copies = [], fallbackCopies = [], objectUrls = [], revokedUrls = [], downloads = [], pickerCalls = [], savedChunks = [], writableEvents = [];
  const control = { authenticated, meOverride: null, promptOverride: null, profileOverride: null, avatarOverride: null, softwareOverride: null, downloadOverride: null, pickerOverride: null, avatarRevision: 0, fallbackCopyResult: false, marketItems: structuredClone(marketItems), releases: [...releases], deltas: structuredClone(deltas), user: structuredClone(user), softwareItems: structuredClone(softwareItems), downloadBytes: Buffer.from('verified mocked package bytes') };
  const updatePublisher = () => { control.marketItems = control.marketItems.map(item => item.publisherId === control.user.id ? { ...item, publisher: control.user.displayName, publisherAvatarUrl: control.user.avatarUrl } : item); };
  Object.defineProperty(window.URL, 'createObjectURL', { configurable: true, value: file => { const url = `blob:http://managercore.test/avatar-${objectUrls.length + 1}`; objectUrls.push({ url, file }); return url; } });
  Object.defineProperty(window.URL, 'revokeObjectURL', { configurable: true, value: url => { revokedUrls.push(url); } });
  Object.defineProperty(window, 'isSecureContext', { configurable: true, value: secureContext });
  if (picker) Object.defineProperty(window, 'showSaveFilePicker', { configurable: true, value: async options => {
    pickerCalls.push(options);
    if (control.pickerOverride) return control.pickerOverride(options);
    if (picker === 'cancel') throw new window.DOMException('用户取消', 'AbortError');
    if (picker === 'security') throw new window.DOMException('保存权限不受支持', 'SecurityError');
    if (picker === 'unsupported') throw new window.DOMException('不支持保存选择器', 'NotSupportedError');
    if (picker === 'failure') throw new Error('保存对话框启动失败');
    return { async createWritable() {
      writableEvents.push('open');
      return new WritableStream({
        write(chunk) { if (picker === 'write-failure') throw new Error('磁盘写入失败'); savedChunks.push(Buffer.from(chunk)); },
        close() { writableEvents.push('close'); },
        abort() { writableEvents.push('abort'); }
      });
    } };
  } });
  Object.defineProperty(window.navigator, 'clipboard', {
    configurable: true,
    value: clipboard === 'missing' ? undefined : { async writeText(text) { if (clipboard === 'reject') throw new Error('clipboard unavailable'); copies.push(text); } }
  });
  window.document.execCommand = command => {
    assert.equal(command, 'copy');
    fallbackCopies.push(window.document.activeElement?.value);
    return control.fallbackCopyResult;
  };
  window.fetch = async (input, options = {}) => {
    const url = new URL(String(input), window.location.origin);
    assert.equal(url.origin, 'http://managercore.test', 'unexpected external network');
    const path = url.pathname;
    const method = options.method || 'GET';
    calls.push({ path, url: url.href, query: Object.fromEntries(url.searchParams), method, headers: options.headers || {}, body: options.body, credentials: options.credentials });
    if (path === marketPath) return json({ items: control.marketItems });
    if (path === mePath) {
      if (control.meOverride) return control.meOverride();
      return control.authenticated ? json(control.user) : json({ detail: '请先登录。' }, 401);
    }
    if (path === promptPath) {
      assert.equal(method, 'POST'); assert.equal(options.headers['X-CSRF-Token'], undefined);
      if (control.promptOverride) return control.promptOverride();
      return control.authenticated ? json(promptData()) : json({ detail: '请先登录。' }, 401);
    }
    if (path === '/api/v1/account/login' || path === '/api/v1/account/register') {
      assert.equal(options.headers['X-CSRF-Token'], undefined);
      control.authenticated = true;
      return json(control.user);
    }
    if (path === '/api/v1/account/logout') {
      assert.equal(options.headers['X-CSRF-Token'], undefined);
      control.authenticated = false;
      return json({ ok: true });
    }
    if (path === '/api/v1/account/profile') {
      assert.equal(method, 'PATCH'); if (control.profileOverride) return control.profileOverride();
      const input = JSON.parse(options.body); control.user = { ...control.user, ...input, displayName: input.nickname || control.user.username }; updatePublisher(); return json(control.user);
    }
    if (path === '/api/v1/account/avatar') {
      if (control.avatarOverride) return control.avatarOverride();
      if (method === 'POST') { assert.ok(options.body instanceof window.FormData); assert.ok(options.body.get('avatar')); control.user.avatarUrl = `/api/v1/developers/${control.user.id}/avatar?v=${++control.avatarRevision}`; }
      else { assert.equal(method, 'DELETE'); control.user.avatarUrl = null; }
      updatePublisher(); return json(control.user);
    }
    if (path === '/api/v1/manage/feedback/stats') return json({ total: 0, pendingReview: 0, accepted: 0, rejected: 0, completed: 0, userClosed: 0 });
    if (path === '/api/v1/manage/feedback') return json({ items: [], total: 0, page: 1, pageSize: 5 });
    if (path === '/api/v1/software') {
      if (method === 'GET') return json({ items: control.softwareItems });
      assert.equal(method, 'POST');
      if (control.softwareOverride) return control.softwareOverride(path, method, options);
      const input = JSON.parse(options.body), created = { ...software, ...input, id: `created-software-${control.softwareItems.length + 1}`, websiteUrl: input.websiteUrl?.trim() || null };
      control.softwareItems.push(created); return json(created, 201);
    }
    const softwareRoute = path.match(/^\/api\/v1\/software\/([^/]+)$/);
    if (softwareRoute) {
      if (control.softwareOverride) return control.softwareOverride(path, method, options);
      const item = control.softwareItems.find(item => item.id === softwareRoute[1]);
      if (!item) return json({ detail: '找不到软件。' }, 404);
      if (method === 'GET') return json(item);
      assert.equal(method, 'PATCH');
      const input = JSON.parse(options.body); Object.assign(item, input, { websiteUrl: input.websiteUrl?.trim() || null, updatedUtc: new Date().toISOString() });
      return json(item);
    }
    const releaseRoute = path.match(/^\/api\/v1\/distribution\/software\/([^/]+)\/releases$/);
    if (releaseRoute) {
      if (method === 'GET') return json({ items: control.releases });
      assert.equal(method, 'POST'); assert.ok(options.body instanceof window.FormData);
      const release = { kind: 'package', version: options.body.get('version'), fileName: options.body.get('package').name, size: options.body.get('package').size, downloadUrl: '/api/v1/distribution/downloads/uploaded-package', publishedUtc: new Date().toISOString() };
      control.releases.unshift(release); control.marketItems = [{ ...publicItem, release }]; return json(release);
    }
    if (/^\/api\/v1\/distribution\/software\/[^/]+\/deltas$/.test(path)) {
      if (method === 'GET') return json({ items: control.deltas });
      assert.equal(method, 'POST'); const input = JSON.parse(options.body);
      const delta = control.deltas.find(item => item.fromVersion === input.fromVersion && item.toVersion === input.toVersion);
      assert.ok(delta); delta.status = 'pending'; delta.reason = null; return json(delta, 202);
    }
    if (/^\/api\/v1\/distribution\/software\/[^/]+\/links$/.test(path)) {
      assert.equal(method, 'POST'); assert.equal(options.headers['Content-Type'], 'application/json');
      const body = JSON.parse(options.body), release = { kind: 'link', version: body.version, url: body.url, downloadUrl: body.url, publishedUtc: new Date().toISOString() };
      control.releases.unshift(release); control.marketItems = [{ ...publicItem, websiteUrl: body.url, release }]; return json(release);
    }
    if (path.startsWith('/api/v1/distribution/downloads/')) {
      if (control.downloadOverride) return control.downloadOverride(path, options);
      return new Response(control.downloadBytes, { status: 200, headers: { 'Content-Type': 'application/octet-stream' } });
    }
    throw new Error(`Unexpected mocked request: ${method} ${path}`);
  };
  window.document.write(html);
  window.document.addEventListener('click', event => {
    const anchor = event.target.closest?.('a[download]');
    if (!anchor) return;
    downloads.push({ url: anchor.href, fileName: anchor.download });
    event.preventDefault();
  });
  window.eval(source);
  const get = id => window.document.getElementById(id);
  return {
    window, calls, control, copies, fallbackCopies, objectUrls, revokedUrls, downloads, pickerCalls, savedChunks, writableEvents, get,
    count: path => calls.filter(call => call.path === path).length,
    visible: id => !get(id).hidden,
    async close() { window.dispatchEvent(new window.Event('pagehide')); await window.happyDOM.close(); }
  };
}
async function waitCatalog(f) {
  await until(() => f.visible('catalog') && f.get('catalogContent').querySelector('.market-card'), 'public catalog');
}
async function waitDistribution(f) {
  await until(() => f.visible('workspace') && f.get('content').querySelector('h1')?.textContent === '开发者后台', 'publisher distribution');
}
function clickPublish(f) { f.get('publishApp').click(); }
function clickHash(f, hash) {
  const link = [...f.window.document.querySelectorAll('a')].find(link => link.getAttribute('href') === hash && !link.closest('[hidden]'));
  assert.ok(link, `visible link ${hash}`);
  link.click();
}
async function login(f, register = false) {
  if (register) f.get('authToggle').click();
  f.get('authUsername').value = 'publisher_test';
  f.get('authPassword').value = '1';
  f.get('authForm').dispatchEvent(new f.window.Event('submit', { bubbles: true, cancelable: true }));
  await waitDistribution(f);
}

const tests = [];
function test(name, run) { tests.push({ name, run }); }

test('首次访问仅请求公开目录，显示目录并隐藏登录与工作台', async () => {
  const f = await fixture();
  try {
    await waitCatalog(f);
    assert.deepEqual(f.calls.map(call => call.path), [marketPath]);
    assert.equal(f.visible('auth'), false); assert.equal(f.visible('workspace'), false); assert.equal(f.visible('boot'), false);
    assert.match(f.get('catalogContent').textContent, /目录测试软件/);
    const download = f.get('catalogContent').querySelector('a[download]');
    assert.equal(download.getAttribute('href'), publicItem.release.downloadUrl);
  } finally { await f.close(); }
});

test('点击开发者后台进入 distribution；匿名 me 401 后显示登录', async () => {
  const f = await fixture();
  try {
    await waitCatalog(f); clickPublish(f);
    await until(() => f.visible('auth'), 'anonymous publisher login');
    assert.equal(f.window.location.hash, '#distribution'); assert.equal(f.count(mePath), 1);
    assert.equal(f.visible('catalog'), false); assert.equal(f.visible('workspace'), false);
    assert.equal(f.get('authError').hidden, true, 'expected anonymous 401 must not show a form error');
  } finally { await f.close(); }
});

test('登录成功返回发布分发页，保留原目标且无需额外CSRF请求', async () => {
  const f = await fixture({ hash: '#distribution' });
  try {
    await until(() => f.visible('auth'), 'login'); await login(f);
    assert.equal(f.window.location.hash, '#distribution'); assert.equal(f.visible('auth'), false);
    assert.equal(f.count('/api/v1/account/login'), 1); assert.equal(f.count(mePath), 2);
    assert.equal(f.count('/api/v1/account/csrf'), 0);
    assert.equal(f.get('headerUsername').textContent, 'publisher_test');
  } finally { await f.close(); }
});

test('注册自动登录后也返回 distribution', async () => {
  const f = await fixture({ hash: '#distribution' });
  try {
    await until(() => f.visible('auth'), 'register'); await login(f, true);
    assert.equal(f.window.location.hash, '#distribution'); assert.equal(f.count('/api/v1/account/register'), 1);
    assert.equal(f.visible('auth'), false);
  } finally { await f.close(); }
});

test('有效会话 me 200 直接进入发布页，无登录请求', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f);
    assert.equal(f.count(mePath), 1); assert.equal(f.count('/api/v1/account/login'), 0); assert.equal(f.visible('auth'), false);
  } finally { await f.close(); }
});

test('发布者返回目录不额外查询 me，再点发布可复用有效会话', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); const before = f.count(mePath); clickHash(f, '#catalog'); await waitCatalog(f);
    assert.equal(f.count(mePath), before); assert.equal(f.visible('workspace'), false); assert.equal(f.visible('auth'), false);
    clickPublish(f); await waitDistribution(f); assert.equal(f.count(mePath), before + 1);
  } finally { await f.close(); }
});

test('退出登录返回公开目录，之后发布需要重新登录', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); clickHash(f, '#account');
    await until(() => f.get('content').querySelector('.account-profile'), 'account page');
    [...f.get('content').querySelectorAll('button')].find(button => button.textContent === '退出登录').click();
    await waitCatalog(f); assert.equal(f.count('/api/v1/account/logout'), 1); assert.equal(f.visible('auth'), false);
    clickPublish(f); await until(() => f.visible('auth'), 'login after logout');
  } finally { await f.close(); }
});

test('已有会话过期后访问发布路由需要重新登录', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); clickHash(f, '#catalog'); await waitCatalog(f);
    f.control.authenticated = false; clickPublish(f);
    await until(() => f.visible('auth'), 'expired session login');
    assert.equal(f.visible('workspace'), false); assert.equal(f.window.location.hash, '#distribution');
  } finally { await f.close(); }
});

for (const status of [200, 401]) test(`返回目录时迟到的 me ${status} 不覆盖公开目录`, async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); clickHash(f, '#catalog'); await waitCatalog(f);
    const pending = deferred(); f.control.meOverride = () => pending.promise; const before = f.count(mePath);
    clickPublish(f); await until(() => f.count(mePath) > before, 'pending session inspection');
    f.window.location.hash = '#catalog'; await waitCatalog(f);
    pending.resolve(status === 200 ? json({ id: 'publisher-test-id', username: 'publisher_test' }) : json({ detail: '会话过期' }, 401));
    await flush();
    assert.equal(f.visible('catalog'), true); assert.equal(f.visible('auth'), false); assert.equal(f.visible('workspace'), false);
    assert.equal(f.window.location.hash, '#catalog'); assert.match(f.get('catalogContent').textContent, /目录测试软件/);
  } finally { await f.close(); }
});

function clickAgentPrompt(f) {
  const trigger = f.get('content').querySelector('.agent-publish-trigger');
  assert.ok(trigger, 'AI upload action in developer dashboard'); trigger.click();
}
async function waitPrompt(f) {
  await until(() => f.get('agentPublishDialog').open && f.get('agentPromptText').value && !f.get('agentPromptCopy').disabled, 'generated agent prompt');
}

test('开发者后台入口已改名，实际上传并发布动作保持', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f);
    assert.equal(f.get('publishApp').textContent, '开发者后台');
    assert.ok([...f.get('content').querySelectorAll('button')].some(button => button.textContent === '上传并发布'));
    assert.match(f.get('navigation').textContent, /开发者后台/);
  } finally { await f.close(); }
});

test('安装Skill即时打开窗口，生成长期连接的完整安装提示词并复制', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f);
    f.window.document.cookie = 'publisher_session=must-not-be-copied'; f.get('authPassword').value = 'private-password';
    const pending = deferred(), data = promptData(); f.control.promptOverride = () => pending.promise;
    clickAgentPrompt(f);
    assert.equal(f.get('agentPublishDialog').open, true, 'dialog must open before network returns');
    assert.match(f.get('agentPromptStatus').textContent, /正在获取/);
    assert.equal(f.get('agentPromptCopy').disabled, true); assert.equal(f.get('agentPromptText').value, '');
    await until(() => f.count(promptPath) === 1, 'prompt POST'); pending.resolve(json(data)); await waitPrompt(f);
    await until(() => f.copies.length === 1, 'automatic clipboard copy');
    const text = f.get('agentPromptText').value;
    for (const path of [data.skillPath, data.downloadPath, data.apiBase, data.manifestPath]) assert.ok(text.includes(`http://managercore.test${path}`));
    assert.ok(text.includes(JSON.stringify({ server: 'http://managercore.test', token: data.token }, null, 2)));
    assert.match(text, /GET 下载 Skill ZIP/); assert.match(text, /解包并阅读/); assert.match(text, /用户级 skills 目录/);
    assert.match(text, /CODEX_HOME\/skills/); assert.match(text, /~\/\.codex\/skills/); assert.match(text, /持久保存 connection\.json/);
    assert.match(text, /Authorization: Bearer/); assert.match(text, /长期有效/); assert.match(text, /登录的发布者身份/);
    assert.match(text, /上传这个项目/); assert.match(text, /发布这个访问地址/); assert.match(text, /无需回网页反复复制/);
    assert.match(text, /大小与 SHA-256/); assert.doesNotMatch(text, /expiresUtc|30 分钟|禁止直接执行|授权到期/);
    assert.doesNotMatch(text, /must-not-be-copied|private-password|publisher_test|[CE]:\\/);
    assert.equal(f.copies[0], text); assert.match(f.get('agentPromptStatus').textContent, /已复制/);
    assert.equal(f.window.localStorage.length, 0); assert.equal(f.window.sessionStorage.length, 0);
    assert.equal(f.count('/api/v1/account/csrf'), 0); assert.match(f.get('agentPublishTitle').textContent, /安装发布 Skill/);
  } finally { await f.close(); }
});

test('HTTP无Clipboard API时尝试execCommand兼容复制', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true, clipboard: 'missing' });
  try {
    await waitDistribution(f); f.control.fallbackCopyResult = true; clickAgentPrompt(f); await waitPrompt(f);
    await until(() => f.fallbackCopies.length === 1, 'fallback copy');
    assert.equal(f.fallbackCopies[0], f.get('agentPromptText').value);
    assert.match(f.get('agentPromptStatus').textContent, /已复制/);
    assert.equal(f.get('agentPublishDialog').querySelector('.copy-fallback'), null, 'temporary copying field is removed');
  } finally { await f.close(); }
});

test('安装提示比较本地与manifest，按需更新复用并保留已有连接', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); clickAgentPrompt(f); await waitPrompt(f);
    const text = f.get('agentPromptText').value;
    assert.match(text, /先定位当前 Agent 用户级 skills 目录/); assert.match(text, /metadata\.version/); assert.match(text, /没有版本时视为旧版/);
    assert.match(text, /http:\/\/managercore\.test\/api\/v1\/browser\/skills/); assert.match(text, /name=managercore-publish/); assert.match(text, /参考版本为 1\.1\.0/); assert.match(text, /version 和 fileHashes/);
    assert.match(text, /没有本地 Skill 时安装/); assert.match(text, /远端版本更高、维护文件缺失/); assert.match(text, /同版本文件 SHA-256 与 fileHashes 不一致时更新/);
    assert.match(text, /同版本且文件一致时直接复用/); assert.match(text, /本地版本较新时不降级/); assert.match(text, /不重复安装/);
    assert.match(text, /只维护 SKILL\.md、scripts\/publish\.py、references\/api\.md 三个文件/); assert.match(text, /保留已有 connection\.json 及其他本地文件/);
    assert.match(text, /现有连接保留。首次没有配置时/); assert.match(text, /已有 connection\.server.*不同，先明确本次连接目标/); assert.match(text, /不要静默覆盖/);
    assert.match(text, /helper 的 check-update/); assert.match(text, /由 Agent 根据结果应用更新/); assert.match(text, /helper 不自行替换正在运行的文件/);
    assert.ok(text.indexOf('先定位') < text.indexOf('GET 下载 Skill ZIP'), 'local installation is checked before downloading');
  } finally { await f.close(); }
});

test('全部复制渠道失败明确手动复制，点击复制可以重试', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true, clipboard: 'reject' });
  try {
    await waitDistribution(f); clickAgentPrompt(f); await waitPrompt(f);
    await until(() => f.get('agentPromptStatus').textContent.includes('手动复制'), 'manual copy guidance');
    assert.equal(f.get('agentPromptCopy').textContent, '复制安装提示词'); assert.doesNotMatch(f.get('agentPromptStatus').textContent, /已复制/);
    assert.equal(f.get('agentPromptText').readOnly, true); assert.ok(f.get('agentPromptText').value);
    f.control.fallbackCopyResult = true; f.get('agentPromptCopy').click();
    await until(() => f.get('agentPromptStatus').textContent.includes('已复制'), 'retry copy succeeds');
    assert.equal(f.fallbackCopies.length, 2); assert.equal(f.count(promptPath), 1, 'copy retry does not mint an unnecessary new token');
  } finally { await f.close(); }
});

test('授权接口401返回登录，无令牌或复制成功假象', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); f.control.authenticated = false; clickAgentPrompt(f);
    await until(() => f.visible('auth'), 'prompt authorization expired');
    assert.equal(f.get('agentPublishDialog').open, false); assert.equal(f.get('agentPromptText').value, '');
    assert.equal(f.copies.length, 0); assert.equal(f.fallbackCopies.length, 0);
  } finally { await f.close(); }
});

test('授权接口失败显示实际错误并可重新生成', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); f.control.promptOverride = () => json({ detail: '暂时无法创建授权' }, 503); clickAgentPrompt(f);
    await until(() => f.get('agentPromptStatus').textContent.includes('暂时无法创建授权'), 'prompt API error');
    assert.equal(f.get('agentPromptText').value, ''); assert.equal(f.get('agentPromptCopy').disabled, true); assert.equal(f.copies.length, 0);
    f.control.promptOverride = null; f.get('agentPromptRetry').click(); await waitPrompt(f);
    await until(() => f.copies.length === 1, 'retry generation succeeds'); assert.equal(f.count(promptPath), 2);
  } finally { await f.close(); }
});

for (const invalid of ['missing-token', 'offsite-url']) test(`授权资料${invalid}不生成或复制提示词`, async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); const data = promptData(); if (invalid === 'missing-token') delete data.token; else data.downloadPath = 'https://outside.invalid/skill.zip';
    f.control.promptOverride = () => json(data); clickAgentPrompt(f);
    await until(() => !f.get('agentPromptRetry').disabled, 'invalid authorization rejected');
    assert.equal(f.get('agentPromptText').value, ''); assert.equal(f.get('agentPromptCopy').disabled, true); assert.equal(f.get('agentPromptField').hidden, true);
    assert.equal(f.copies.length, 0); assert.doesNotMatch(f.get('agentPromptStatus').textContent, /已复制/);
  } finally { await f.close(); }
});

test('关闭窗口立即清除提示词，迟到授权响应不恢复令牌', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); clickAgentPrompt(f); await waitPrompt(f);
    f.get('agentPublishDialog').querySelector('[data-close]').click(); await flush(); assert.equal(f.get('agentPromptText').value, '');
    const pending = deferred(); f.control.promptOverride = () => pending.promise; clickAgentPrompt(f);
    await until(() => f.count(promptPath) === 2, 'second pending authorization');
    f.window.location.hash = '#catalog'; await waitCatalog(f);
    pending.resolve(json(promptData())); await flush();
    assert.equal(f.get('agentPublishDialog').open, false); assert.equal(f.get('agentPromptText').value, '');
    assert.equal(f.copies.length, 1); assert.equal(f.visible('catalog'), true);
  } finally { await f.close(); }
});

test('旧市场响应缺少websiteUrl时兼容link入口并在当前标签访问，安装包仍是下载', async () => {
  const legacyLink = { ...publicItem, id: 'link-app', name: '网页应用', release: linkRelease }; delete legacyLink.websiteUrl;
  const f = await fixture({ marketItems: [publicItem, legacyLink] });
  try {
    await waitCatalog(f);
    const cards = f.get('catalogContent').querySelectorAll('.market-card');
    const packageAction = cards[0].querySelector('a'), linkAction = cards[1].querySelector('a');
    assert.equal(packageAction.getAttribute('download'), publicItem.release.fileName);
    assert.equal(linkAction.textContent, '进入网站'); assert.equal(linkAction.getAttribute('href'), linkRelease.url);
    assert.equal(linkAction.getAttribute('target'), null); assert.equal(linkAction.hasAttribute('download'), false);
    assert.match(cards[1].textContent, /https:\/\/apps\.example\.test\/catalog/); assert.doesNotMatch(cards[1].textContent, /undefined|NaN/);
  } finally { await f.close(); }
});

test('访问地址模式无需安装包，JSON发布后历史和目录可直接访问', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f);
    const form = f.get('content').querySelector('.release-publish form'), kind = form.elements.namedItem('publishKind');
    kind.value = 'link'; kind.dispatchEvent(new f.window.Event('change'));
    const url = form.elements.namedItem('url'), file = form.elements.namedItem('package');
    assert.equal(url.required, true); assert.equal(url.disabled, false); assert.equal(file.required, false); assert.equal(file.disabled, true);
    form.elements.namedItem('version').value = '2.0.0'; url.value = linkRelease.url;
    assert.equal(form.querySelector('button[type=submit]').textContent, '发布访问地址');
    form.dispatchEvent(new f.window.Event('submit', { bubbles: true, cancelable: true }));
    await until(() => f.get('content').querySelector('.release-row a')?.textContent === '访问应用', 'published link history');
    const call = f.calls.find(call => call.path.endsWith('/links'));
    assert.deepEqual(JSON.parse(call.body), { version: '2.0.0', url: linkRelease.url }); assert.equal(call.credentials, 'same-origin');
    assert.equal(call.headers['X-CSRF-Token'], undefined); assert.equal(f.calls.filter(call => call.method === 'POST' && call.path.endsWith('/releases')).length, 0);
    const historyLink = f.get('content').querySelector('.release-row a'); assert.equal(historyLink.target, '_blank'); assert.equal(historyLink.hasAttribute('download'), false);
    clickHash(f, '#catalog'); await waitCatalog(f); assert.equal(f.get('catalogContent').querySelector('.market-card a').textContent, '进入网站');
  } finally { await f.close(); }
});

test('安装包模式切换与multipart上传保持正常', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f);
    const form = f.get('content').querySelector('.release-publish form'), kind = form.elements.namedItem('publishKind');
    kind.value = 'link'; kind.dispatchEvent(new f.window.Event('change')); kind.value = 'package'; kind.dispatchEvent(new f.window.Event('change'));
    const url = form.elements.namedItem('url'), file = form.elements.namedItem('package');
    assert.equal(url.required, false); assert.equal(url.disabled, true); assert.equal(file.required, true); assert.equal(file.disabled, false);
    assert.equal(form.querySelector('button[type=submit]').textContent, '上传并发布');
    form.elements.namedItem('version').value = '3.0.0';
    const transfer = new f.window.DataTransfer(); transfer.items.add(new f.window.File(['package-data'], 'desktop.zip', { type: 'application/zip' })); file.files = transfer.files;
    form.dispatchEvent(new f.window.Event('submit', { bubbles: true, cancelable: true }));
    await until(() => f.get('content').querySelector('.release-row a')?.textContent === '下载安装包', 'published package history');
    const call = f.calls.find(call => call.path.endsWith('/releases') && call.method === 'POST');
    assert.equal(call.body.get('version'), '3.0.0'); assert.equal(call.body.get('package').name, 'desktop.zip'); assert.equal(call.headers['Content-Type'], undefined);
    assert.equal(f.get('content').querySelector('.release-row a').getAttribute('download'), 'desktop.zip');
  } finally { await f.close(); }
});

test('访问地址拒绝非HTTP地址，不发送发布请求', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f);
    const form = f.get('content').querySelector('.release-publish form'), kind = form.elements.namedItem('publishKind'); kind.value = 'link'; kind.dispatchEvent(new f.window.Event('change'));
    form.elements.namedItem('version').value = '2.0.0'; form.elements.namedItem('url').value = 'javascript:alert(1)';
    form.dispatchEvent(new f.window.Event('submit', { bubbles: true, cancelable: true })); await flush();
    assert.equal(f.calls.filter(call => call.path.endsWith('/links')).length, 0); assert.match(form.querySelector('.form-error').textContent, /HTTP 或 HTTPS/);
  } finally { await f.close(); }
});

test('混合版本历史按访问地址和安装包显示对应操作', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true, releases: [linkRelease, { ...publicItem.release, publishedUtc: '2026-10-22T00:00:00Z' }] });
  try {
    await waitDistribution(f); await until(() => f.get('content').querySelectorAll('.release-row').length === 2, 'mixed release history');
    const rows = f.get('content').querySelectorAll('.release-row');
    assert.match(rows[0].textContent, /访问地址/); assert.equal(rows[0].querySelector('a').textContent, '访问应用');
    assert.match(rows[1].textContent, /catalog-test.zip/); assert.equal(rows[1].querySelector('a').textContent, '下载安装包');
    assert.doesNotMatch(f.get('content').querySelector('.release-history').textContent, /undefined|NaN/);
  } finally { await f.close(); }
});

async function waitAccount(f) { await until(() => f.visible('workspace') && f.get('profileForm'), 'account profile editor'); }
function submitProfile(f, values) {
  const form = f.get('profileForm'); for (const [name, value] of Object.entries(values)) form.elements.namedItem(name).value = value;
  form.dispatchEvent(new f.window.Event('submit', { bubbles: true, cancelable: true }));
}
function chooseAvatar(f, name = 'avatar.png', content = 'mock-image', type = 'image/png') {
  const file = new f.window.File([content], name, { type }), transfer = new f.window.DataTransfer(); transfer.items.add(file);
  const input = f.get('content').querySelector('input[name=avatar]'); input.files = transfer.files; input.dispatchEvent(new f.window.Event('change')); return file;
}

test('个人资料显示昵称头像，登录用户名只读，概览同步使用昵称头像', async () => {
  const user = { ...defaultUser, nickname: '小林', displayName: '小林', bio: '开发实用软件', contactEmail: 'lin@example.test', website: 'https://lin.example.test', avatarUrl: '/api/v1/developers/publisher-test-id/avatar?v=3' };
  const f = await fixture({ hash: '#account', authenticated: true, user });
  try {
    await waitAccount(f); assert.equal(f.get('headerUsername').textContent, '小林'); assert.equal(f.get('sidebarUsername').textContent, '小林');
    assert.equal(f.get('headerAvatar').querySelector('img').getAttribute('src'), user.avatarUrl);
    const username = f.get('content').querySelector('input[name=username]'); assert.equal(username.value, defaultUser.username); assert.equal(username.readOnly, true);
    for (const [name, max] of [['nickname', 40], ['bio', 500], ['contactEmail', 200], ['website', 500]]) { assert.equal(f.get('profileForm').elements.namedItem(name).value, user[name]); assert.equal(f.get('profileForm').elements.namedItem(name).maxLength, max); }
    clickHash(f, '#overview'); await until(() => f.get('content').querySelector('[data-user-greeting]'), 'profile greeting');
    assert.match(f.get('content').querySelector('[data-user-greeting]').textContent, /你好，小林/);
    assert.equal(f.get('content').querySelector('[data-user-greeting] img').getAttribute('src'), user.avatarUrl);
  } finally { await f.close(); }
});

test('市场作者行显示发布者昵称头像，未上传时使用昵称字母', async () => {
  const image = '/api/v1/developers/publisher-test-id/avatar?v=2';
  const f = await fixture({ marketItems: [{ ...publicItem, publisher: '林开发者', publisherAvatarUrl: image }, { ...publicItem, id: 'second-app', publisher: 'Beta开发者', publisherAvatarUrl: null }] });
  try {
    await waitCatalog(f); const rows = f.get('catalogContent').querySelectorAll('.market-publisher');
    assert.match(rows[0].textContent, /林开发者/); assert.equal(rows[0].querySelector('img').getAttribute('src'), image);
    assert.equal(rows[0].dataset.publisherId, defaultUser.id); assert.equal(rows[1].querySelector('img'), null); assert.equal(rows[1].querySelector('.avatar').textContent, 'B');
  } finally { await f.close(); }
});

test('保存资料PATCH完整字段并即时同步，刷新接口与市场保留新昵称', async () => {
  let f = await fixture({ hash: '#account', authenticated: true });
  try {
    await waitAccount(f);
    const values = { nickname: '新昵称', bio: '发布一些好用的工具', contactEmail: 'hello@example.test', website: 'https://profile.example.test' };
    submitProfile(f, values); await until(() => f.get('headerUsername').textContent === values.nickname, 'profile saved');
    const call = f.calls.find(call => call.path === '/api/v1/account/profile'); assert.equal(call.method, 'PATCH'); assert.deepEqual(JSON.parse(call.body), values); assert.equal(call.credentials, 'same-origin');
    assert.equal(f.get('sidebarUsername').textContent, values.nickname); assert.equal(f.get('profileDisplayName').textContent, values.nickname);
    assert.equal(f.get('content').querySelector('input[name=username]').value, defaultUser.username); assert.equal(f.count('/api/v1/account/login'), 0);
    clickHash(f, '#catalog'); await waitCatalog(f); assert.match(f.get('catalogContent').querySelector('.market-publisher').textContent, /新昵称/);
    const saved = structuredClone(f.control.user); await f.close(); f = await fixture({ hash: '#account', authenticated: true, user: saved }); await waitAccount(f);
    for (const [name, value] of Object.entries(values)) assert.equal(f.get('profileForm').elements.namedItem(name).value, value);
    assert.equal(f.get('headerUsername').textContent, values.nickname);
  } finally { await f.close(); }
});

test('资料保存失败保留所有输入和原显示，可直接重试', async () => {
  const f = await fixture({ hash: '#account', authenticated: true });
  try {
    await waitAccount(f); f.control.profileOverride = () => json({ detail: '资料暂时无法保存' }, 503);
    const values = { nickname: '未保存昵称', bio: '保留输入的简介', contactEmail: 'draft@example.test', website: 'https://draft.example.test' }; submitProfile(f, values);
    await until(() => !f.get('profileDetailsError').hidden, 'profile save failure'); assert.match(f.get('profileDetailsError').textContent, /资料暂时无法保存/);
    for (const [name, value] of Object.entries(values)) assert.equal(f.get('profileForm').elements.namedItem(name).value, value);
    assert.equal(f.get('headerUsername').textContent, defaultUser.username); assert.doesNotMatch(f.get('toast').textContent, /已保存/);
    f.control.profileOverride = null; submitProfile(f, {}); await until(() => f.get('headerUsername').textContent === values.nickname, 'profile retry');
  } finally { await f.close(); }
});

test('清空昵称恢复用户名显示，保持真实登录字段不变', async () => {
  const f = await fixture({ hash: '#account', authenticated: true, user: { ...defaultUser, nickname: '旧昵称', displayName: '旧昵称' } });
  try {
    await waitAccount(f); submitProfile(f, { nickname: '' }); await until(() => f.get('headerUsername').textContent === defaultUser.username, 'nickname fallback');
    assert.equal(f.get('profileDisplayName').textContent, defaultUser.username); assert.equal(f.get('content').querySelector('input[name=username]').value, defaultUser.username);
    assert.equal(f.get('headerAvatar').textContent, 'P');
  } finally { await f.close(); }
});

test('头像本地预览后multipart上传，即时同步并清理ObjectURL，刷新保持头像', async () => {
  let f = await fixture({ hash: '#account', authenticated: true });
  try {
    await waitAccount(f); f.get('profileForm').elements.namedItem('bio').value = '尚未保存的简介';
    const file = chooseAvatar(f); const objectUrl = f.objectUrls[0].url;
    assert.equal(f.get('profileAvatarPreview').querySelector('img').getAttribute('src'), objectUrl); assert.equal(f.get('headerAvatar').querySelector('img'), null);
    f.get('profileAvatarUpload').click(); await until(() => f.get('headerAvatar').querySelector('img'), 'avatar upload');
    const call = f.calls.find(call => call.path === '/api/v1/account/avatar'); assert.equal(call.method, 'POST'); assert.ok(call.body instanceof f.window.FormData); assert.equal(call.body.get('avatar').name, file.name); assert.equal(call.headers['Content-Type'], undefined);
    assert.equal(f.get('sidebarAvatar').querySelector('img').getAttribute('src'), f.control.user.avatarUrl); assert.ok(f.revokedUrls.includes(objectUrl));
    assert.equal(f.get('profileForm').elements.namedItem('bio').value, '尚未保存的简介'); assert.equal(f.count('/api/v1/account/login'), 0);
    const saved = structuredClone(f.control.user); await f.close(); f = await fixture({ hash: '#account', authenticated: true, user: saved }); await waitAccount(f);
    assert.equal(f.get('profileAvatarPreview').querySelector('img').getAttribute('src'), saved.avatarUrl);
  } finally { await f.close(); }
});

test('头像上传失败保留预览与选择，修复接口后可重试', async () => {
  const f = await fixture({ hash: '#account', authenticated: true });
  try {
    await waitAccount(f); f.control.avatarOverride = () => json({ detail: '头像上传失败' }, 503); chooseAvatar(f); const objectUrl = f.objectUrls[0].url;
    f.get('profileAvatarUpload').click(); await until(() => !f.get('profileAvatarError').hidden, 'avatar upload failure');
    assert.match(f.get('profileAvatarError').textContent, /头像上传失败/); assert.equal(f.get('profileAvatarPreview').querySelector('img').getAttribute('src'), objectUrl);
    assert.equal(f.revokedUrls.includes(objectUrl), false); assert.equal(f.get('headerAvatar').querySelector('img'), null); assert.doesNotMatch(f.get('toast').textContent, /已上传/);
    f.control.avatarOverride = null; f.get('profileAvatarUpload').click(); await until(() => f.get('headerAvatar').querySelector('img'), 'avatar upload retry'); assert.ok(f.revokedUrls.includes(objectUrl));
  } finally { await f.close(); }
});

test('移除头像使用DELETE并立即回退昵称字母，刷新保持移除结果', async () => {
  let f = await fixture({ hash: '#account', authenticated: true, user: { ...defaultUser, nickname: '林开发者', displayName: '林开发者', avatarUrl: '/api/v1/developers/publisher-test-id/avatar?v=2' } });
  try {
    await waitAccount(f); f.get('profileForm').elements.namedItem('bio').value = '尚未保存的输入'; f.get('profileAvatarRemove').click();
    await until(() => !f.get('headerAvatar').querySelector('img'), 'avatar deletion');
    const call = f.calls.find(call => call.path === '/api/v1/account/avatar'); assert.equal(call.method, 'DELETE'); assert.equal(call.body, undefined);
    assert.equal(f.get('profileAvatarPreview').textContent, '林'); assert.equal(f.get('profileForm').elements.namedItem('bio').value, '尚未保存的输入');
    const saved = structuredClone(f.control.user); await f.close(); f = await fixture({ hash: '#account', authenticated: true, user: saved }); await waitAccount(f);
    assert.equal(f.get('profileAvatarPreview').querySelector('img'), null); assert.equal(f.get('headerUsername').textContent, '林开发者');
  } finally { await f.close(); }
});

test('移除头像失败不清空已保存头像或假报成功', async () => {
  const image = '/api/v1/developers/publisher-test-id/avatar?v=2', f = await fixture({ hash: '#account', authenticated: true, user: { ...defaultUser, avatarUrl: image } });
  try {
    await waitAccount(f); f.control.avatarOverride = () => json({ detail: '移除失败，请重试' }, 503); f.get('profileAvatarRemove').click();
    await until(() => !f.get('profileAvatarError').hidden, 'avatar removal failure'); assert.equal(f.get('headerAvatar').querySelector('img').getAttribute('src'), image);
    assert.equal(f.get('profileAvatarPreview').querySelector('img').getAttribute('src'), image); assert.doesNotMatch(f.get('toast').textContent, /已移除/);
  } finally { await f.close(); }
});

test('切换头像选择和离开账号页会释放本地预览URL', async () => {
  const f = await fixture({ hash: '#account', authenticated: true });
  try {
    await waitAccount(f); chooseAvatar(f, 'first.png'); const first = f.objectUrls[0].url;
    chooseAvatar(f, 'second.webp', 'second-mock', 'image/webp'); const second = f.objectUrls[1].url;
    assert.ok(f.revokedUrls.includes(first)); assert.equal(f.revokedUrls.includes(second), false);
    clickHash(f, '#catalog'); await waitCatalog(f); assert.ok(f.revokedUrls.includes(second)); assert.equal(f.count('/api/v1/account/avatar'), 0);
  } finally { await f.close(); }
});

test('增量分发区分生成中、可用和完整包回退，刷新后展示新状态', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true, deltas: [{ fromVersion: '1.0.0', toVersion: '1.1.0', status: 'building' }] });
  try {
    await until(() => f.get('releaseDeltas')?.textContent.includes('正在生成'), 'delta building');
    assert.equal(f.get('releaseDeltas').querySelector('a').getAttribute('href'), '/api/v1/browser/sdks/managercore-updates/download');
    assert.doesNotMatch(f.get('releaseDeltas').textContent, /节省/);
    f.control.deltas[0] = { ...f.control.deltas[0], status: 'ready', patchSize: 100, toSize: 1000, patchUrl: '/api/v1/distribution/deltas/patch/download' };
    f.get('refreshDeltas').click(); await until(() => f.get('releaseDeltas')?.textContent.includes('节省 90%'), 'delta ready');
    assert.ok([...f.get('releaseDeltas').querySelectorAll('a')].some(node => node.href.endsWith('/deltas/patch/download')));
    f.control.deltas[0] = { ...f.control.deltas[0], status: 'failed', reason: '<b>原始文件校验失败</b>' };
    f.get('refreshDeltas').click(); await until(() => f.get('releaseDeltas')?.textContent.includes('生成失败，使用完整包'), 'delta failed');
    assert.equal(f.get('releaseDeltas').querySelector('b'), null);
    const retry = [...f.get('releaseDeltas').querySelectorAll('button')].find(node => node.textContent === '重新生成'); retry.click();
    await until(() => f.get('releaseDeltas')?.textContent.includes('等待生成'), 'delta retry queued');
    assert.equal(f.calls.filter(call => call.method === 'POST' && call.path.endsWith('/deltas')).length, 1);
  } finally { await f.close(); }
});

function submit(f, form) { form.dispatchEvent(new f.window.Event('submit', { bubbles: true, cancelable: true })); }
async function waitSoftware(f) { await until(() => f.get('content').querySelector('.software-card'), 'software list'); }
async function openDetails(f, index = 0) {
  const card = f.get('content').querySelectorAll('.software-card')[index]; assert.ok(card);
  [...card.querySelectorAll('button')].find(node => node.textContent === '软件详情').click();
  await until(() => f.get('softwareDetailsDialog').open && f.get('softwareDetails').querySelector('.software-detail-actions'), 'software details');
  return f.get('softwareDetails');
}
function findButton(container, text) { const node = [...container.querySelectorAll('button')].find(node => node.textContent === text); assert.ok(node, `button ${text}`); return node; }
function saveButton(f, index = 0) { return findButton(f.get('catalogContent').querySelectorAll('.market-card')[index], '另存为'); }
const siteUrl = 'http://192.168.1.50:8080/app';

test('混合应用卡片同时显示网站和安装包的三个操作，保留完整标题提示', async () => {
  const item = { ...publicItem, websiteUrl: siteUrl, package: { ...publicItem.release }, release: linkRelease, name: '较长的软件名称与网站入口', description: '较长的简介用于确认预览仍保留完整原文提示。' };
  const f = await fixture({ marketItems: [item] });
  try {
    await waitCatalog(f); const card = f.get('catalogContent').querySelector('.market-card');
    assert.deepEqual([...card.children].map(node => node.className), ['market-card-top', 'market-card-body', 'market-card-footer']);
    assert.deepEqual([...card.querySelectorAll('.market-actions .button')].map(node => node.textContent), ['进入网站', '下载', '另存为']);
    assert.equal(card.querySelector('.market-website-link').getAttribute('href'), siteUrl); assert.equal(card.querySelector('.market-website-link').getAttribute('target'), null);
    assert.equal(card.querySelector('a[download]').getAttribute('href'), item.package.downloadUrl);
    assert.equal(card.querySelector('a[download]').download, item.package.fileName);
    assert.equal(card.querySelector('h2').title, item.name); assert.equal(card.querySelector('.market-description').title, item.description);
    assert.match(card.textContent, /网站服务/); assert.match(card.querySelector('.market-file').title, /catalog-test\.zip/); assert.match(card.textContent, /192\.168\.1\.50:8080/);
    assert.doesNotMatch(card.textContent, /undefined|NaN|暂无发布内容/);
  } finally { await f.close(); }
});

test('只有独立网站地址而无release的应用可直接进入网站，不显示下载占位', async () => {
  const f = await fixture({ marketItems: [{ ...publicItem, websiteUrl: siteUrl, release: null, package: null }] });
  try {
    await waitCatalog(f); const card = f.get('catalogContent').querySelector('.market-card'), actions = card.querySelectorAll('.market-actions .button');
    assert.equal(actions.length, 1); assert.equal(actions[0].textContent, '进入网站'); assert.equal(actions[0].href, siteUrl);
    assert.equal(actions[0].hasAttribute('download'), false); assert.equal(actions[0].getAttribute('target'), null);
    assert.equal(card.querySelector('.market-package-actions'), null); assert.doesNotMatch(card.textContent, /等待发布|暂无发布|undefined|NaN/);
  } finally { await f.close(); }
});

for (const pack of [null, publicItem.release]) test(`明确清除websiteUrl后历史link不恢复网站入口${pack ? '且保留安装包下载' : ''}`, async () => {
  const f = await fixture({ marketItems: [{ ...publicItem, websiteUrl: null, package: pack, release: linkRelease }] });
  try {
    await waitCatalog(f); const card = f.get('catalogContent').querySelector('.market-card');
    assert.equal(card.querySelector('.market-website-link'), null);
    assert.equal([...card.querySelectorAll('a')].some(link => link.href === linkRelease.url), false);
    assert.doesNotMatch(card.textContent, /进入网站|apps\.example\.test/);
    if (pack) {
      assert.deepEqual([...card.querySelectorAll('.market-actions .button')].map(node => node.textContent), ['下载', '另存为']);
      assert.equal(card.querySelector('a[download]').getAttribute('href'), pack.downloadUrl);
      assert.equal(card.querySelector('a[download]').download, pack.fileName);
    } else {
      assert.equal(card.querySelector('a[download]'), null);
      assert.equal(findButton(card, '暂无发布内容').disabled, true);
    }
  } finally { await f.close(); }
});

test('非法网站协议不会生成进入链接，已有安装包仍可下载', async () => {
  const f = await fixture({ marketItems: [{ ...publicItem, websiteUrl: 'javascript:alert(1)', package: publicItem.release }] });
  try {
    await waitCatalog(f); const card = f.get('catalogContent').querySelector('.market-card');
    assert.equal(card.querySelector('.market-website-link'), null); assert.equal(card.querySelector('a[download]').download, publicItem.release.fileName);
    assert.equal(card.querySelectorAll('.market-actions .button').length, 2);
  } finally { await f.close(); }
});

test('HTTP另存为可改文件名并自动保留扩展名，仅修改本次下载URL', async () => {
  const release = { ...publicItem.release, downloadUrl: publicItem.release.downloadUrl + '?existing=keep' };
  const f = await fixture({ marketItems: [{ ...publicItem, package: release }] });
  try {
    await waitCatalog(f); saveButton(f).click(); assert.equal(f.get('savePackageDialog').open, true);
    assert.equal(f.get('savePackageName').value, release.fileName); assert.equal(f.get('savePackageOriginal').textContent, release.fileName);
    assert.match(f.get('savePackageDialog').textContent, /保存位置由浏览器/);
    f.get('savePackageName').value = '我的安装包'; submit(f, f.get('savePackageForm')); await flush();
    assert.equal(f.downloads.length, 1); const address = new URL(f.downloads[0].url);
    assert.equal(address.pathname, publicItem.release.downloadUrl); assert.equal(address.searchParams.get('existing'), 'keep');
    assert.equal(address.searchParams.get('fileName'), '我的安装包.zip'); assert.equal(f.downloads[0].fileName, '我的安装包.zip');
    assert.equal(f.get('savePackageDialog').open, false); assert.match(f.get('toast').textContent, /保存位置由浏览器/);
    assert.equal(f.control.marketItems[0].package.fileName, release.fileName);
    assert.equal(f.calls.filter(call => call.method !== 'GET').length, 0); assert.equal(f.count(publicItem.release.downloadUrl), 0, 'fallback leaves transfer to the browser');
  } finally { await f.close(); }
});

for (const name of ['', '../escape.zip', 'bad:name.zip', 'wrong.exe', 'x'.repeat(181) + '.zip']) test(`另存为拒绝非法文件名${JSON.stringify(name.slice(0, 24))}`, async () => {
  const f = await fixture();
  try {
    await waitCatalog(f); saveButton(f).click(); f.get('savePackageName').value = name; submit(f, f.get('savePackageForm'));
    assert.equal(f.get('savePackageDialog').open, true); assert.equal(f.get('savePackageError').hidden, false); assert.match(f.get('savePackageError').textContent, /文件名须/);
    assert.equal(f.downloads.length, 0); assert.equal(f.count(publicItem.release.downloadUrl), 0);
  } finally { await f.close(); }
});

test('取消另存为清除待下载包，再次打开使用新的软件包', async () => {
  const second = { ...publicItem, id: 'second-package', name: '第二安装包', package: { ...publicItem.release, fileName: 'second.zip', downloadUrl: '/api/v1/distribution/downloads/second-package' } };
  const f = await fixture({ marketItems: [publicItem, second] });
  try {
    await waitCatalog(f); saveButton(f).click(); f.get('savePackageName').value = '未保存.zip'; findButton(f.get('savePackageDialog'), '取消').click(); await flush();
    assert.equal(f.get('savePackageDialog').open, false); assert.equal(f.get('savePackageName').value, '');
    f.get('savePackageName').value = '过期输入.zip'; submit(f, f.get('savePackageForm')); assert.equal(f.downloads.length, 0);
    saveButton(f, 1).click(); assert.equal(f.get('savePackageName').value, 'second.zip'); submit(f, f.get('savePackageForm')); await flush();
    assert.equal(f.downloads.length, 1); assert.equal(new URL(f.downloads[0].url).pathname, second.package.downloadUrl);
  } finally { await f.close(); }
});

for (const options of [{ secureContext: false, picker: 'success' }, { secureContext: true, picker: null }]) test(`原生另存为能力不足时使用可改名弹窗(${JSON.stringify(options)})`, async () => {
  const f = await fixture(options);
  try {
    await waitCatalog(f); saveButton(f).click(); await flush();
    assert.equal(f.get('savePackageDialog').open, true); assert.equal(f.pickerCalls.length, 0); assert.equal(f.count(publicItem.release.downloadUrl), 0);
  } finally { await f.close(); }
});

test('原生另存为在用户点击时先选位置，再fetch流式写入全部字节', async () => {
  const f = await fixture({ secureContext: true, picker: 'success' });
  try {
    await waitCatalog(f); const action = saveButton(f); action.click();
    assert.equal(f.pickerCalls.length, 1); assert.equal(f.pickerCalls[0].suggestedName, publicItem.release.fileName);
    assert.equal(f.count(publicItem.release.downloadUrl), 0, 'no fetch before picker resolves');
    await until(() => f.get('toast').textContent === '文件已保存。', 'native save completed');
    assert.deepEqual(Buffer.concat(f.savedChunks), f.control.downloadBytes); assert.deepEqual(f.writableEvents, ['open', 'close']);
    assert.equal(f.calls.find(call => call.path === publicItem.release.downloadUrl).credentials, 'same-origin');
    assert.equal(action.disabled, false); assert.equal(action.textContent, '另存为'); assert.equal(f.get('savePackageDialog').open, false); assert.equal(f.downloads.length, 0);
  } finally { await f.close(); }
});

test('用户取消原生选择器时不下载、不打开降级弹窗、不假报保存成功', async () => {
  const f = await fixture({ secureContext: true, picker: 'cancel' });
  try {
    await waitCatalog(f); saveButton(f).click(); await flush();
    assert.equal(f.pickerCalls.length, 1); assert.equal(f.count(publicItem.release.downloadUrl), 0); assert.equal(f.get('savePackageDialog').open, false);
    assert.equal(f.savedChunks.length, 0); assert.doesNotMatch(f.get('toast').textContent, /已保存|下载失败/); assert.equal(saveButton(f).disabled, false);
  } finally { await f.close(); }
});

for (const picker of ['security', 'unsupported']) test(`原生选择器${picker}时降级到改名下载且未提前fetch`, async () => {
  const f = await fixture({ secureContext: true, picker });
  try {
    await waitCatalog(f); saveButton(f).click(); await until(() => f.get('savePackageDialog').open, 'native API fallback');
    assert.equal(f.count(publicItem.release.downloadUrl), 0); assert.equal(f.get('savePackageName').value, publicItem.release.fileName); assert.equal(f.downloads.length, 0);
  } finally { await f.close(); }
});

test('原生选择器非取消错误展示失败，不假报保存或触发第二次下载', async () => {
  const f = await fixture({ secureContext: true, picker: 'failure' });
  try {
    await waitCatalog(f); saveButton(f).click(); await until(() => f.get('toast').textContent.includes('保存对话框启动失败'), 'picker error');
    assert.equal(f.get('toast').classList.contains('error'), true); assert.equal(f.count(publicItem.release.downloadUrl), 0); assert.equal(f.get('savePackageDialog').open, false);
  } finally { await f.close(); }
});

test('原生文件写入失败显示错误并恢复按钮，不假报保存成功', async () => {
  const f = await fixture({ secureContext: true, picker: 'write-failure' });
  try {
    await waitCatalog(f); const action = saveButton(f); action.click();
    await until(() => f.get('toast').textContent.includes('磁盘写入失败'), 'native write failure');
    assert.equal(f.get('toast').classList.contains('error'), true); assert.equal(action.disabled, false); assert.equal(action.textContent, '另存为');
    assert.equal(f.writableEvents.includes('close'), false); assert.equal(f.get('savePackageDialog').open, false); assert.equal(f.downloads.length, 0);
  } finally { await f.close(); }
});

test('原生另存为下载失败不打开目标文件写入、不假报保存', async () => {
  const f = await fixture({ secureContext: true, picker: 'success' });
  try {
    await waitCatalog(f); f.control.downloadOverride = () => new Response('暂不可用', { status: 503 }); saveButton(f).click();
    await until(() => f.get('toast').textContent.includes('安装包下载失败'), 'download failure');
    assert.deepEqual(f.writableEvents, []); assert.equal(f.get('toast').classList.contains('error'), true); assert.equal(f.downloads.length, 0);
  } finally { await f.close(); }
});

test('软件详情仅展示资料、ID和网站复制，不生成三种API案例或登记请求', async () => {
  const item = { ...software, websiteUrl: siteUrl, requiresRegistrationTicket: true };
  const f = await fixture({ hash: '#software', authenticated: true, softwareItems: [item] });
  try {
    await waitSoftware(f); const details = await openDetails(f);
    for (const text of [item.name, item.id, item.softwareKey, '市场可见', '创建时间', '修改时间', siteUrl]) assert.ok(details.textContent.includes(text));
    assert.equal(details.querySelector('pre'), null); assert.doesNotMatch(details.textContent, /PowerShell|curl|C#|X-Feedback-Token|提交接口/);
    assert.equal(f.count('/api/v1/software/feedback-registration'), 0); assert.equal(f.count('/api/v1/software/' + item.id), 1);
    findButton(details, '复制软件 ID').click(); await until(() => f.copies.includes(item.id), 'copied software ID');
    findButton(details, '复制地址').click(); await until(() => f.copies.includes(siteUrl), 'copied website');
    assert.equal(details.querySelector('a.text-link').href, siteUrl);
    assert.deepEqual([...details.querySelectorAll('.software-detail-actions button')].map(node => node.textContent), ['编辑软件', '查看反馈', '发布版本']);
  } finally { await f.close(); }
});

test('软件详情发布版本保持所选软件上下文', async () => {
  const selected = { ...software, id: 'selected-software', name: '所选软件', softwareKey: 'selected-key' };
  const f = await fixture({ hash: '#software', authenticated: true, softwareItems: [software, selected] });
  try {
    await waitSoftware(f); const details = await openDetails(f, 1); findButton(details, '发布版本').click(); await waitDistribution(f);
    assert.equal(f.get('softwareDetailsDialog').open, false); assert.equal(f.get('content').querySelector('[name=softwareId]').value, selected.id);
    await until(() => f.count(`/api/v1/distribution/software/${selected.id}/releases`) > 0, 'selected release history');
  } finally { await f.close(); }
});

test('软件详情查看反馈携带当前软件筛选，不跳到全部软件', async () => {
  const selected = { ...software, id: 'feedback-selected', name: '反馈所选软件' };
  const f = await fixture({ hash: '#software', authenticated: true, softwareItems: [software, selected] });
  try {
    await waitSoftware(f); const details = await openDetails(f, 1); findButton(details, '查看反馈').click();
    await until(() => f.calls.some(call => call.path === '/api/v1/manage/feedback' && call.query.softwareId === selected.id), 'selected feedback query');
    assert.equal(f.window.location.hash, '#feedback'); assert.equal(f.get('softwareDetailsDialog').open, false);
    assert.equal(f.count('/api/v1/software/feedback-registration'), 0);
  } finally { await f.close(); }
});

test('软件详情编辑填回已有网站地址，清空后PATCH明确发送空串', async () => {
  const item = { ...software, websiteUrl: siteUrl };
  const f = await fixture({ hash: '#software', authenticated: true, softwareItems: [item] });
  try {
    await waitSoftware(f); const details = await openDetails(f); findButton(details, '编辑软件').click();
    assert.equal(f.get('softwareDialog').open, true); assert.equal(f.get('softwareDetailsDialog').open, false);
    assert.equal(f.get('softwareWebsite').value, siteUrl); assert.equal(f.get('softwareWebsite').type, 'url');
    f.get('softwareWebsite').value = ''; submit(f, f.get('softwareForm'));
    await until(() => !f.get('softwareDialog').open && f.calls.some(call => call.method === 'PATCH'), 'website cleared');
    const call = f.calls.find(call => call.method === 'PATCH'); assert.equal(call.path, '/api/v1/software/' + item.id);
    assert.deepEqual(JSON.parse(call.body), { name: item.name, description: item.description, websiteUrl: '', acceptsFeedback: true });
    assert.equal(f.control.softwareItems[0].websiteUrl, null);
  } finally { await f.close(); }
});

for (const website of [siteUrl, '']) test(`登记软件携带网站字段${website ? '内网IP端口' : '空串'}`, async () => {
  const f = await fixture({ hash: '#software', authenticated: true });
  try {
    await waitSoftware(f); findButton(f.get('content'), '＋ 登记软件').click();
    f.get('softwareName').value = ' 新软件 '; f.get('softwareDescription').value = ' 介绍 '; f.get('softwareWebsite').value = website;
    submit(f, f.get('softwareForm')); await until(() => f.calls.some(call => call.path === '/api/v1/software' && call.method === 'POST') && !f.get('softwareDialog').open, 'software created');
    const call = f.calls.find(call => call.path === '/api/v1/software' && call.method === 'POST');
    assert.deepEqual(JSON.parse(call.body), { name: '新软件', description: '介绍', websiteUrl: website, acceptsFeedback: true });
    assert.equal(call.credentials, 'same-origin'); assert.equal(f.control.softwareItems.at(-1).websiteUrl, website || null);
  } finally { await f.close(); }
});

for (const website of ['javascript:alert(1)', 'ftp://server/app', 'http://', '192.168.1.50:8080']) test(`软件表单拒绝无效网站${website}`, async () => {
  const f = await fixture({ hash: '#software', authenticated: true });
  try {
    await waitSoftware(f); findButton(f.get('content'), '＋ 登记软件').click();
    f.get('softwareName').value = '待登记'; f.get('softwareWebsite').value = website; submit(f, f.get('softwareForm')); await flush();
    assert.equal(f.get('softwareDialog').open, true); assert.equal(f.get('softwareError').hidden, false); assert.match(f.get('softwareError').textContent, /HTTP 或 HTTPS/);
    assert.equal(f.calls.filter(call => call.path.startsWith('/api/v1/software') && call.method !== 'GET').length, 0);
  } finally { await f.close(); }
});

test('安装提示明确要求网站登记真实IP端口并使用website或publish网站参数', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true });
  try {
    await waitDistribution(f); clickAgentPrompt(f); await waitPrompt(f); const text = f.get('agentPromptText').value;
    assert.match(text, /http:\/\/192\.168\.1\.50:8080/); assert.match(text, /website 命令/); assert.match(text, /publish --website-url/);
    assert.match(text, /不能只上传 ZIP 或源码包/); assert.match(text, /不要把 0\.0\.0\.0 当作访问地址/); assert.match(text, /不要猜测未提供的地址或端口/);
    assert.match(text, /有安装包时同时保留下载入口/); assert.match(text, /进入网站/);
  } finally { await f.close(); }
});

let failed = 0;
console.log(`DOM source test SHA256: ${createHash('sha256').update(source).digest('hex')}`);
for (const { name, run } of tests) {
  try { await run(); console.log(`PASS ${name}`); }
  catch (error) { failed++; console.error(`FAIL ${name}\n${error.stack}`); }
}
console.log(`${tests.length - failed}/${tests.length} catalog DOM scenarios passed.`);
if (failed) process.exitCode = 1;
