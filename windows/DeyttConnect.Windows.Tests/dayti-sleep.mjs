import assert from 'node:assert/strict';
import fs from 'node:fs';
const fixture = fs.readFileSync(new URL('./dino-isolation.mjs', import.meta.url), 'utf8');
let setup = fixture.slice(0, fixture.indexOf("  await page.evaluate(() => window.deyttSwitchStage('settings'));"));
setup = setup.replace('  await page.goto(', '  await page.addInitScript(() => { Math.random = () => 0.2; });\n  await page.goto(');
const checks = `
  const pet = page.locator('#dayti');
  await page.waitForFunction(() => document.querySelector('#dayti') && !document.querySelector('#dayti').hidden);
  await page.waitForTimeout(2500);
  assert.equal(await pet.getAttribute('data-state'), 'idle', 'mascot should rest, not roam immediately');
  const measure = await page.locator('#home-measure').boundingBox();
  const start = await pet.boundingBox();
  await page.mouse.move(start.x + 48, start.y + 55); await page.mouse.down();
  await page.mouse.move(measure.x + measure.width / 2, measure.y - 98 - 65 + 55, {steps: 15});
  await page.waitForTimeout(120); await page.mouse.up();
  await page.waitForFunction(() => document.querySelector('#dayti').dataset.state === 'sleeping');
  assert.equal(await pet.getAttribute('data-surface'), 'home-measure');
  await page.waitForFunction(() => document.querySelector('#dayti').dataset.sleepFrame === '2');
  const asleep = await pet.boundingBox();
  await page.waitForTimeout(1800);
  assert.deepEqual(await pet.boundingBox(), asleep, 'napping body remains on the button');
  const sleepingStyle = await page.locator('.dayti-sprite').evaluate(el => ({image:getComputedStyle(el).backgroundImage, animations:el.getAnimations().length}));
  assert.ok(sleepingStyle.image.includes('sleep.png'), 'lying-down sprite is displayed');
  assert.ok(sleepingStyle.animations > 0, 'sleep has gentle breathing');
  await page.screenshot({path:path.join(output,'dayti-sleeping.png')});
  await page.locator('#dayti-button').click({force:true});
  assert.notEqual(await pet.getAttribute('data-state'), 'sleeping', 'touch wakes the pet');
  assert.equal(await page.evaluate(() => window.hostMessages.filter(x => /home-(connect|disconnect|measure)/.test(x)).length), 0);
  await page.emulateMedia({reducedMotion:'reduce'});
  assert.equal(await pet.evaluate(el => el.getAnimations({subtree:true}).length), 0);
  await page.evaluate(() => window.deyttSwitchStage('settings'));
  assert.equal(await pet.isVisible(), false);
  assert.deepEqual(errors, []);
  console.log('PASS: quieter roaming, actual lying sleep, button support, breathing, wake, reduced motion, lifecycle, no commands');
} finally {await browser.close();await new Promise(resolve => server.close(resolve));}
`;
const file = new URL('./.dayti-sleep-fixture.mjs', import.meta.url);
try {fs.writeFileSync(file, setup + checks); await import(file.href);} finally {fs.unlinkSync(file);}
