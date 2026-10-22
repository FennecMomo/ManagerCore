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
async function fixture({ hash = '', authenticated = false } = {}) {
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
  const calls = [];
  const control = { authenticated, meOverride: null };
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
    window, calls, control, get,
    count: path => calls.filter(call => call.path === path).length,
    visible: id => !get(id).hidden,
    async close() { await window.happyDOM.close(); }
  };
}
async function waitCatalog(f) {
  await until(() => f.visible('catalog') && f.get('catalogContent').querySelector('.market-card'), 'public catalog');
}
async function waitDistribution(f) {
  await until(() => f.visible('workspace') && f.get('content').querySelector('h1')?.textContent === '软件分发', 'publisher distribution');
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

test('点击发布应用进入 distribution；匿名 me 401 后显示登录', async () => {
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

let failed = 0;
console.log(`DOM source test SHA256: ${createHash('sha256').update(source).digest('hex')}`);
for (const { name, run } of tests) {
  try { await run(); console.log(`PASS ${name}`); }
  catch (error) { failed++; console.error(`FAIL ${name}\n${error.stack}`); }
}
console.log(`${tests.length - failed}/${tests.length} catalog DOM scenarios passed.`);
if (failed) process.exitCode = 1;
