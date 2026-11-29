import assert from 'node:assert/strict';
import fs from 'node:fs';
const fixture = fs.readFileSync(new URL('./dino-isolation.mjs', import.meta.url), 'utf8');
let setup = fixture.slice(0, fixture.indexOf("  await page.evaluate(() => window.deyttSwitchStage('settings'));"));
setup = setup.replace('  await page.goto(', '  await page.addInitScript(() => { Math.random = () => 0.8; });\n  await page.goto(');
const checks = `
  const pet = page.locator('#dayti');
  await page.waitForFunction(() => document.querySelector('#dayti') && !document.querySelector('#dayti').hidden);
  await page.waitForFunction(() => document.querySelector('#dayti').dataset.pose === 'happy', {}, {timeout:10000});
  await page.screenshot({path:path.join(output,'deytty-wave.png')});
  await page.waitForFunction(() => document.querySelector('#dayti').dataset.state === 'jumping', {}, {timeout:2000});
  const initial = await pet.boundingBox();
  await page.waitForFunction(p => { const r=document.querySelector('#dayti').getBoundingClientRect(); return Math.abs(r.x-p.x)>8 && Math.abs(r.y-p.y)>8; },initial);
  await page.evaluate(() => window.deyttSwitchStage('settings'));
  assert.equal(await pet.isVisible(), false);
  assert.equal(await page.evaluate(() => window.hostMessages.filter(x=>/home-(connect|disconnect|measure)/.test(x)).length), 0);
  assert.deepEqual(errors,[]);
  console.log('PASS: first short reaction within ten seconds, diagonal movement, hide cancellation, no commands');
} finally {await browser.close();await new Promise(resolve=>server.close(resolve));}
`;
const file = new URL('./.dayti-activity-fixture.mjs',import.meta.url);
try {fs.writeFileSync(file,setup+checks);await import(file.href);} finally {fs.unlinkSync(file);}
