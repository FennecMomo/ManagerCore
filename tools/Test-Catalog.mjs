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
function promptData() {
  return {
    token: 'unit-test-agent-publish-token', expiresUtc: new Date(Date.now() + 30 * 60_000).toISOString(),
    skillPath: '/api/v1/browser/skills/managercore-publish/SKILL.md',
    downloadPath: '/api/v1/browser/skills/managercore-publish/download',
    apiBase: '/api/v1/agent/publish', skillName: 'managercore-publish'
  };
}
const software = {
  id: 'test-software', name: '目录测试软件', description: '公开下载与发布者管理',
  softwareKey: 'catalog-test', acceptsFeedback: true, isListed: true,
  createdUtc: '2026-10-22T00:00:00Z', updatedUtc: '2026-10-22T00:00:00Z'
};
const publicItem = {
  ...software, publisher: 'publisher_test',
  release: { version: '1.2.3', fileName: 'catalog-test.zip', size: 1024, downloadUrl: '/api/v1/distribution/downloads/test-package' }
};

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
async function fixture({ hash = '', authenticated = false, clipboard = 'success' } = {}) {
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
  const calls = [], copies = [], fallbackCopies = [];
  const control = { authenticated, meOverride: null, promptOverride: null, fallbackCopyResult: false };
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
    calls.push({ path, method, headers: options.headers || {}, body: options.body });
    if (path === marketPath) return json({ items: [publicItem] });
    if (path === mePath) {
      if (control.meOverride) return control.meOverride();
      return control.authenticated ? json({ id: 'publisher-test-id', username: 'publisher_test' }) : json({ detail: '请先登录。' }, 401);
    }
    if (path === '/api/v1/account/csrf') return json({ token: 'unit-test-csrf' });
    if (path === promptPath) {
      assert.equal(method, 'POST'); assert.equal(options.headers['X-CSRF-Token'], 'unit-test-csrf');
      if (control.promptOverride) return control.promptOverride();
      return control.authenticated ? json(promptData()) : json({ detail: '请先登录。' }, 401);
    }
    if (path === '/api/v1/account/login' || path === '/api/v1/account/register') {
      assert.equal(options.headers['X-CSRF-Token'], 'unit-test-csrf');
      control.authenticated = true;
      return json({ id: 'publisher-test-id', username: 'publisher_test' });
    }
    if (path === '/api/v1/account/logout') {
      assert.equal(options.headers['X-CSRF-Token'], 'unit-test-csrf');
      control.authenticated = false;
      return json({ ok: true });
    }
    if (path === '/api/v1/software') return json({ items: [software] });
    if (path === '/api/v1/distribution/software/test-software/releases') return json({ items: [] });
    throw new Error(`Unexpected mocked request: ${method} ${path}`);
  };
  window.document.write(html);
  window.eval(source);
  const get = id => window.document.getElementById(id);
  return {
    window, calls, control, copies, fallbackCopies, get,
    count: path => calls.filter(call => call.path === path).length,
    visible: id => !get(id).hidden,
    async close() { await window.happyDOM.close(); }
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

test('登录成功返回发布分发页，保留原目标且发送 CSRF', async () => {
  const f = await fixture({ hash: '#distribution' });
  try {
    await until(() => f.visible('auth'), 'login'); await login(f);
    assert.equal(f.window.location.hash, '#distribution'); assert.equal(f.visible('auth'), false);
    assert.equal(f.count('/api/v1/account/login'), 1); assert.equal(f.count(mePath), 2);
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

test('AI 上传即时打开加载窗口，CSRF授权后生成完整本站提示词并复制', async () => {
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
    for (const path of [data.skillPath, data.downloadPath, data.apiBase]) assert.ok(text.includes(`http://managercore.test${path}`));
    assert.ok(text.includes(JSON.stringify({ server: 'http://managercore.test', token: data.token, expiresUtc: data.expiresUtc }, null, 2)));
    assert.match(text, /先 GET 下载/); assert.match(text, /解包并阅读/); assert.match(text, /脚本禁止直接执行/);
    assert.match(text, /Authorization: Bearer/); assert.match(text, /缺少安装包.*先向我询问/);
    assert.match(text, /版本号.*大小.*SHA-256.*下载 URL/); assert.match(text, /30 分钟/);
    assert.doesNotMatch(text, /must-not-be-copied|private-password|publisher_test|[CE]:\\/);
    assert.equal(f.copies[0], text); assert.match(f.get('agentPromptStatus').textContent, /已复制/);
    assert.equal(f.window.localStorage.length, 0); assert.equal(f.window.sessionStorage.length, 0);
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

test('全部复制渠道失败明确手动复制，点击复制可以重试', async () => {
  const f = await fixture({ hash: '#distribution', authenticated: true, clipboard: 'reject' });
  try {
    await waitDistribution(f); clickAgentPrompt(f); await waitPrompt(f);
    await until(() => f.get('agentPromptStatus').textContent.includes('手动复制'), 'manual copy guidance');
    assert.equal(f.get('agentPromptCopy').textContent, '复制提示词'); assert.doesNotMatch(f.get('agentPromptStatus').textContent, /已复制/);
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

let failed = 0;
console.log(`DOM source test SHA256: ${createHash('sha256').update(source).digest('hex')}`);
for (const { name, run } of tests) {
  try { await run(); console.log(`PASS ${name}`); }
  catch (error) { failed++; console.error(`FAIL ${name}\n${error.stack}`); }
}
console.log(`${tests.length - failed}/${tests.length} catalog DOM scenarios passed.`);
if (failed) process.exitCode = 1;
