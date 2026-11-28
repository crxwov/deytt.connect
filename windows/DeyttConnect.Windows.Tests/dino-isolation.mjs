// Node 22+, Edge, Playwright. DEYTT_PLAYWRIGHT may point to an existing installation.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import http from 'node:http';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
const { chromium } = createRequire(import.meta.url)(process.env.DEYTT_PLAYWRIGHT || 'playwright');
const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const assets = path.join(repo, 'windows/DeyttConnect.Windows/Assets');
const output = path.resolve(process.argv[2] || 'artifacts/dino-qa');
fs.mkdirSync(output, { recursive: true });
const types = { '.html':'text/html', '.js':'text/javascript', '.css':'text/css', '.png':'image/png', '.json':'application/json', '.svg':'image/svg+xml', '.ttf':'font/ttf' };
const server = http.createServer((request, response) => {
  const name = decodeURIComponent(new URL(request.url, 'http://localhost').pathname).slice(1) || 'index.html';
  let file = path.resolve(assets, 'route-map', name);
  if (name.startsWith('fonts/')) file = path.resolve(assets, 'Fonts', name.slice(6));
  if (name.startsWith('protocol-marks/')) file = path.resolve(assets, 'ProtocolMarks', name.slice(15));
  if (name === 'world-land.json') file = path.join(repo, 'app/src/main/assets/world-land.json');
  if ((!file.startsWith(assets + path.sep) && file !== path.join(repo, 'app/src/main/assets/world-land.json')) || !fs.existsSync(file)) { response.writeHead(404); response.end(); return; }
  response.writeHead(200, { 'Content-Type': types[path.extname(file)] || 'text/plain' });
  fs.createReadStream(file).pipe(response);
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const browser = await chromium.launch({ channel: 'msedge', headless: true, args: ['--use-gl=angle','--use-angle=swiftshader','--enable-unsafe-swiftshader'] });
try {
  const page = await browser.newPage({ viewport: { width: 1280, height: 850 } });
  const errors = [], gameRequests = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('request', request => { if (request.frame().parentFrame()) gameRequests.push(request.url()); });
  await page.addInitScript(() => { window.hostMessages = []; window.chrome = { webview: { postMessage: message => window.hostMessages.push(message) } }; });
  await page.goto(`http://127.0.0.1:${server.address().port}/?profile=windows`);
  await page.evaluate(() => window.deyttSwitchStage('settings'));
  assert.equal(await page.locator('#experiment-dino').count(), 1, 'experimental game entry exists');
  assert.equal(await page.locator('#experiment-dino').isVisible(), false, 'game stays in locked experimental settings');
  for (let i = 0; i < 7; i++) await page.locator('#settings-app-version').click();
  await page.locator('#experiment-dino').click();
  await page.waitForSelector('#dino-dialog[open] iframe');
  const frame = await page.locator('#dino-frame-host iframe').elementHandle().then(handle => handle.contentFrame());
  await frame.waitForFunction(() => window.Runner?.instance_?.tRex);
  assert.equal(await frame.evaluate(() => { try { return !!parent.document; } catch { return false; } }), false, 'game cannot access the app document');
  assert.equal(await page.locator('#dino-frame-host iframe').getAttribute('sandbox'), 'allow-scripts');
  const before = await page.evaluate(() => window.hostMessages.length);
  await frame.locator('canvas').click();
  await page.keyboard.press('Space');
  await frame.waitForFunction(() => Runner.instance_.distanceRan > 60 && !Runner.instance_.playingIntro);
  const gameState = await frame.evaluate(() => ({ playing: Runner.instance_.playing, distance: Runner.instance_.distanceRan }));
  assert.ok(gameState.playing && gameState.distance > 0, 'original game runs');
  await frame.waitForFunction(() => !Runner.instance_.tRex.jumping);
  await page.keyboard.down('Space');
  await frame.waitForFunction(() => Runner.instance_.tRex.jumping);
  await page.keyboard.up('Space');
  await frame.waitForFunction(() => !Runner.instance_.tRex.jumping);
  await page.keyboard.down('ArrowDown');
  assert.equal(await frame.evaluate(() => Runner.instance_.tRex.ducking), true);
  await page.keyboard.up('ArrowDown');
  await page.screenshot({ path: path.join(output, 'dino.png') });
  assert.equal(await page.evaluate(() => window.hostMessages.length), before, 'playing sends no native commands');
  assert.ok(gameRequests.every(url => url.startsWith(`http://127.0.0.1:${server.address().port}/dino/`)), 'game is fully local');
  await page.locator('#dino-dialog button').click();
  await page.waitForFunction(() => !document.querySelector('#dino-frame-host iframe'));
  assert.equal(await page.locator('#dino-dialog').evaluate(dialog => dialog.open), false);
  assert.equal(await page.locator('#experiment-dino').evaluate(button => button === document.activeElement), true, 'native dialog restores focus');
  for (let i = 0; i < 3; i++) {
    await page.locator('#experiment-dino').click();
    await page.waitForSelector('#dino-dialog iframe');
    await page.locator('#dino-dialog button').focus();
    await page.keyboard.press('Escape');
    await page.waitForFunction(() => !document.querySelector('#dino-frame-host iframe'));
  }
  await page.evaluate(() => window.deyttSwitchStage('home'));
  assert.equal(await page.locator('#stage-home').isVisible(), true, 'home navigation survives game teardown');
  assert.deepEqual(errors, [], 'no JavaScript failures in app or game');
  console.log('PASS: unlock, original gameplay, sandbox, no native commands, local assets, teardown, reopen/Escape, focus and home navigation');
} finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
