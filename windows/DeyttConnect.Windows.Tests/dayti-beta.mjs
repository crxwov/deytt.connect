// Node 22+, installed Edge and Playwright; uses the same fixture as Dino QA.
import assert from 'node:assert/strict';
import fs from 'node:fs';
const fixture = fs.readFileSync(new URL('./dino-isolation.mjs', import.meta.url), 'utf8');
const setup = fixture.slice(0, fixture.indexOf("  await page.evaluate(() => window.deyttSwitchStage('settings'));"));
const checks = `
  assert.equal(await page.locator('#dayti').count(), 1, 'Dayti exists');
  await page.waitForFunction(() => !document.querySelector('#dayti').hidden);
  for(let i=0;i<5;i++) await page.locator('#dayti-button').click({force:true});
  await page.waitForFunction(() => document.querySelector('#dayti-speech').textContent.includes('помедленнее'));
  await page.evaluate(() => window.deyttSwitchStage('settings'));
  await page.waitForFunction(() => document.querySelector('#dayti').hidden);
  await page.evaluate(() => window.deyttSwitchStage('home'));
  await page.waitForFunction(() => !document.querySelector('#dayti').hidden);
  await page.evaluate(() => {
    const rect=document.querySelector('#home-action').getBoundingClientRect();
    document.querySelector('#dayti').style.transform='translate('+rect.x+'px,'+rect.y+'px)';
    window.hostMessages.length=0;
  });
  await page.locator('#dayti-button').click({force:true});
  assert.equal(await page.evaluate(() => window.hostMessages.length),0,'no click-through to VPN');
  await page.evaluate(() => window.dispatchEvent(new Event('resize')));
  await page.locator('#home-measure').click();
  await page.waitForFunction(() => ['walking','jumping','falling'].includes(document.querySelector('#dayti').dataset.state));
  assert.equal(await page.evaluate(() => window.hostMessages.filter(x=>x==='home-measure').length),1);
  await page.evaluate(() => window.deyttSetHomePresentation({status:'подключено',statusTone:'good',countryCode:'NL',country:'нидерланды',city:'амстердам',protocol:'vless+xhttp',actionLabel:'отключить',action:'home-disconnect',actionEnabled:true,actionTone:'connected',measuring:false,latency:'42',speed:'186',measurementEnabled:true}));
  await page.waitForFunction(() => document.querySelector('#dayti-speech').textContent.includes('замер готов'));
  await page.screenshot({path:path.join(output,'dayti.png')});
  assert.equal(await page.evaluate(() => window.hostMessages.filter(x=>x==='home-measure').length),1,'gesture never issues a second probe');
  await page.waitForFunction(() => ['idle','sleeping'].includes(document.querySelector('#dayti').dataset.state));
  await page.screenshot({path:path.join(output,'dayti-idle.png')});
  await page.emulateMedia({reducedMotion:'reduce'});
  await page.locator('#dayti-button').click({force:true});
  const animations=await page.locator('#dayti').evaluate(el=>el.getAnimations({subtree:true}).map(a=>({type:a.constructor.name,frames:a.effect.getKeyframes()})));
  assert.deepEqual(animations,[]);
  await page.setViewportSize({width:800,height:600});
  await page.waitForFunction(() => { const r=document.querySelector('#dayti').getBoundingClientRect(); return r.x>=0 && r.y>=0 && r.right<=innerWidth && r.bottom<=innerHeight; });
  const bounds=await page.locator('#dayti').boundingBox();
  assert.ok(bounds.x>=0 && bounds.y>=0 && bounds.x+bounds.width<=800 && bounds.y+bounds.height<=600);
  await page.evaluate(() => window.deyttSwitchStage('settings'));
  for(let i=0;i<7;i++) await page.locator('#settings-app-version').click();
  await page.locator('#dayti-enabled').uncheck();
  await page.evaluate(() => window.deyttSwitchStage('home'));
  assert.equal(await page.locator('#dayti').isVisible(),false);
  await page.reload();
  assert.equal(await page.locator('#dayti').isVisible(),false,'toggle persists');
  assert.deepEqual(errors,[]);
  console.log('PASS: taps/cooldown, lifecycle, no VPN click-through, one probe, result, reduced motion, resize, toggle');
} finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
`;
// Keep the existing server/browser fixture so asset loading is identical.
const file = new URL('./.dayti-fixture.mjs', import.meta.url);
try { fs.writeFileSync(file, setup + checks); await import(file.href); }
finally { fs.unlinkSync(file); }
