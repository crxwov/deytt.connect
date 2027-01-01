// Run with Node 22+ and installed Edge. Exercises rendered UI contracts without account/service access.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import http from 'node:http';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
const repo = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const assets = path.join(repo, 'windows/DeyttConnect.Windows/Assets');
const output = path.resolve(process.argv[2] || 'D:/DeyttConnectBuild/windows-release-0.11.45/qa/web');
fs.mkdirSync(output, { recursive: true });
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const types = { '.html':'text/html', '.css':'text/css', '.js':'text/javascript', '.json':'application/json', '.svg':'image/svg+xml', '.ttf':'font/ttf' };
const server = http.createServer((request, response) => {
  const relative = decodeURIComponent(new URL(request.url, 'http://localhost').pathname).replace(/^\//, '');
  let target = path.resolve(assets, 'route-map', relative || 'index.html');
  if (relative.startsWith('fonts/')) target = path.resolve(assets, 'Fonts', relative.slice(6));
  if (relative.startsWith('protocol-marks/')) target = path.resolve(assets, 'ProtocolMarks', relative.slice(15));
  if (relative === 'world-land.json') target = path.join(repo, 'app/src/main/assets/world-land.json');
  if ((!target.startsWith(assets + path.sep) && target !== path.join(repo, 'app/src/main/assets/world-land.json')) || !fs.existsSync(target) || !fs.statSync(target).isFile()) {
    response.writeHead(404); response.end(); return;
  }
  response.writeHead(200, { 'Content-Type': types[path.extname(target)] || 'application/octet-stream', 'Cache-Control':'no-store' });
  fs.createReadStream(target).pipe(response);
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const profile = path.join(output, 'edge-profile-' + Date.now());
const edge = spawn('C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', [
  '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'
], { windowsHide: true, stdio:'ignore' });
let socket;
const checks = [];
try {
  const portFile = path.join(profile, 'DevToolsActivePort');
  for (let i=0; i<100 && !fs.existsSync(portFile); i++) await delay(100);
  assert.ok(fs.existsSync(portFile), 'Edge DevTools did not start');
  const port = fs.readFileSync(portFile, 'utf8').split(/\r?\n/)[0];
  const tabs = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
  const tab = tabs.find(item => item.type === 'page');
  socket = new WebSocket(tab.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once:true }); socket.addEventListener('error', reject, { once:true }); });
  let sequence=0;
  const pending = new Map();
  const exceptions=[];
  socket.addEventListener('message', event => {
    const message=JSON.parse(event.data);
    if (message.method === 'Runtime.exceptionThrown') exceptions.push(message.params.exceptionDetails);
    if (!message.id) return;
    const waiter=pending.get(message.id); if (!waiter) return;
    pending.delete(message.id); clearTimeout(waiter.timeout);
    message.error ? waiter.reject(Error(JSON.stringify(message.error))) : waiter.resolve(message.result);
  });
  const cdp = (method, params={}) => new Promise((resolve, reject) => {
    const id=++sequence;
    const timeout=setTimeout(()=>{pending.delete(id);reject(Error('CDP timeout: '+method));},20000);
    pending.set(id,{resolve,reject,timeout}); socket.send(JSON.stringify({id,method,params}));
  });
  const evaluate = async expression => {
    const result=await cdp('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true});
    if(result.exceptionDetails) throw Error(JSON.stringify(result.exceptionDetails));
    return result.result?.value;
  };
  const screenshot = async name => {
    await evaluate('document.fonts.ready.then(()=>true)');
    const shot=await cdp('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});
    fs.writeFileSync(path.join(output,name+'.png'),Buffer.from(shot.data,'base64'));
  };
  const waitFor = async expression => {
    for(let i=0;i<75;i++){if(await evaluate(expression))return;await delay(100);}
    throw Error('Timed out: '+expression);
  };
  const pressEnter = async () => {
    const key = {key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13};
    await cdp('Input.dispatchKeyEvent', {...key, type: 'rawKeyDown'});
    await cdp('Input.dispatchKeyEvent', {...key, type: 'char', text: '\r', unmodifiedText: '\r'});
    await cdp('Input.dispatchKeyEvent', {...key, type: 'keyUp'});
  };
  await cdp('Runtime.enable'); await cdp('Page.enable');
  await cdp('Emulation.setDeviceMetricsOverride',{width:1280,height:820,deviceScaleFactor:1,mobile:false});
  await cdp('Page.navigate',{url:`http://127.0.0.1:${server.address().port}/?profile=windows`});
  await waitFor('Boolean(window.deyttMapAtlas && window.deyttSetProfileData)');
  await waitFor('Boolean(window.deyttOpenLocalStrategiesModal)');
  await evaluate("window.qaMessages=[];window.invokeCSharpAction=value=>window.qaMessages.push(value);");
  const materialIconsSource = fs.readFileSync(path.join(assets, 'route-map/material-icons.js'), 'utf8');
  assert.ok(materialIconsSource.includes('"0 -960 960 960"'), 'material-icons.js must use negative-Y Material Symbols viewBox');
  assert.ok(!materialIconsSource.includes('"0 0 960 960"'), 'material-icons.js must not use 0 0 960 960 viewBox');
  for (const theme of ['dark', 'light']) {
    await evaluate(`window.deyttSetMapTheme('${theme}', true)`);
    assert.equal(await evaluate('document.documentElement.hasAttribute("data-material")'), true);
    assert.equal(await evaluate('window.deyttMapAtlas.colors().sphereLight'), theme === 'dark' ? '#655B79' : '#E8D4F8');
    assert.equal(await evaluate('document.querySelector("#interface-style").value'), 'material');
    assert.equal(await evaluate('document.querySelector("#interface-theme").value'), theme);
    await delay(400);
    await screenshot('expressive-' + theme);
    assert.ok(await evaluate(`(() => {
      const css = selector => getComputedStyle(document.querySelector(selector));
      return css('#stars-canvas').display === 'none' && window.deyttMapAtlas.colors().routeFocus &&
        document.documentElement.dataset.atlasMaterialPalette === 'true' &&
        (!CSS.supports('appearance: base-select') || css('#interface-style').appearance === 'base-select');
    })()`));
    const header = () => evaluate(`(() => {
      const style = getComputedStyle(document.querySelector('.desktop-header'));
      return [style.backgroundColor, style.borderBottomWidth];
    })()`);
    const homeHeader = await header();
    await evaluate("document.querySelector('#tab-routes').click()");
    await delay(450);
    assert.deepEqual(await header(), homeHeader);
    assert.ok(await evaluate(`Math.abs(document.querySelector('.md-nav-indicator').getBoundingClientRect().left -
      document.querySelector('#tab-routes').getBoundingClientRect().left) < 1`));
    assert.ok(await evaluate(`(() => {
      const country = document.querySelector('.country-accordion:not([hidden])');
      const body = country.querySelector('.country-accordion-body');
      const indicator = document.createElement('span');
      window.showMetricSpinner(indicator, 16);
      return body.getBoundingClientRect().height === 0 &&
        !!indicator.querySelector('progress.route-probe-indicator:indeterminate');
    })()`));
    await evaluate("document.querySelector('#tab-home').click()");
    await delay(450);
  }
  await evaluate("window.deyttSetMapTheme('dark', false)");
  assert.equal(await evaluate('document.documentElement.hasAttribute("data-material")'), false);
  await evaluate("window.deyttSetMapTheme('dark', true);window.deyttOnboarding()");
  for (let step=0;step<4;step++) {
    assert.equal(await evaluate('document.querySelector("#welcome-flow").dataset.step'), String(step));
    await delay(450);
    await screenshot('onboarding-' + step);
    if(step < 3) await evaluate('document.querySelector("#welcome-next").click()');
  }
  await evaluate('document.querySelector("#welcome-close").click()');
  assert.equal(await evaluate('document.querySelector("#welcome-flow").open'),false);
  for (const width of [550, 980, 1240]) {
    await cdp('Emulation.setDeviceMetricsOverride',{width,height:720,deviceScaleFactor:1,mobile:false});
    for (const layout of ['horizon','classic']) for (const material of [true,false]) {
      await evaluate(`window.deyttSetMapTheme('dark',${material},'${layout}')`);
      await waitFor('Math.abs(window.deyttMapAtlas.centerX-window.deyttMapAtlas.targetCenterX)<1 && Math.abs(window.deyttMapAtlas.centerY-window.deyttMapAtlas.targetCenterY)<1');
      assert.equal(await evaluate('document.querySelector("#interface-layout").value'),layout);
      if (width < 780) continue;
      assert.ok(await evaluate(`(() => {
        const panel = document.querySelector('.home-panel-shell').getBoundingClientRect();
        const atlas = window.deyttMapAtlas;
        const button = document.querySelector('#home-action').getBoundingClientRect();
        const city = document.querySelector('#home-city').getBoundingClientRect();
        if (document.documentElement.matches('[data-material][data-layout="classic"]') &&
            (Math.abs(button.width - panel.width) > 4 || button.height > 60 ||
             city.height > 50 || document.querySelector('#home-measure').getBoundingClientRect().top <
             document.querySelector('.home-metrics').getBoundingClientRect().bottom - 1)) return false;
        return panel.left >= 12 && panel.right <= innerWidth - 12 && button.width > 0 &&
          (document.documentElement.dataset.layout === 'horizon'
            ? Math.abs(atlas.centerX - innerWidth/2) < 3 && city.right < button.left &&
              button.bottom < atlas.centerY - atlas.radius * atlas.zoom
            : panel.left > atlas.centerX + atlas.radius * atlas.zoom);
      })()`), 'Layout geometry at ' + [width,layout,material]);
    }
  }
  await cdp('Emulation.setDeviceMetricsOverride',{width:1280,height:820,deviceScaleFactor:1,mobile:false});
  for (const layout of ['classic', 'horizon']) {
    await evaluate(`window.deyttSetMapTheme('dark', true, '${layout}')`);
    await delay(450);
    const sizes = await evaluate(`(async () => {
      const button = document.querySelector('#home-action');
      const sizes = [];
      for (const tone of ['idle','connecting','connected','error']) {
        window.deyttSetHomePresentation({country:'germany',city:'frankfurt',countryCode:'DE',protocol:'hysteria2',
          actionLabel:tone,actionTone:tone,actionEnabled:true,statusTone:tone==='connected'?'good':'normal'});
        for (const ms of [0,70,120,240]) {
          await new Promise(resolve=>setTimeout(resolve,ms));
          const {width,height}=button.getBoundingClientRect();
          sizes.push([width,height]);
        }
      }
      return sizes;
    })()`);
    assert.ok(sizes[0][0]>0 && sizes.every(([w,h]) => Math.abs(w-sizes[0][0])<1 && Math.abs(h-sizes[0][1])<1),
      'Stable action dimensions ' + layout + JSON.stringify(sizes));
  }
  await evaluate("window.deyttSetMapLocations(['de']);window.deyttSetMapUserLocation(54.74,55.97,{city:'ufa',country:'RU'});window.deyttSetMapRoute('de')");
  await waitFor('Boolean(window.deyttMapAtlas.projectedNodes.de)');
  await cdp('Input.dispatchMouseEvent',{type:'mouseWheel', x:600,y:620,deltaX:0,deltaY:-960});
  await waitFor('window.deyttMapAtlas.zoom > 1.1');
  for(let n=0;n<3;n++) await cdp('Input.dispatchMouseEvent',{type:'mouseWheel',x:600,y:620,deltaX:0,deltaY:-240});
  await waitFor('window.deyttMapAtlas.zoom > 3 && Math.abs(window.deyttMapAtlas.zoom-window.deyttMapAtlas.targetZoom)<.01');
  assert.ok(await evaluate(`['de','user'].every(key => {
    const p=window.deyttMapAtlas.projectedNodes[key];
    return p.y>65 && p.y<innerHeight-90;
  })`), 'Horizon wheel zoom keeps the route above the compact controls');
  await evaluate("window.deyttResetMapView()");
  await waitFor("!document.querySelector('#stage-home').classList.contains('is-zoomed')");
  await cdp('Emulation.setDeviceMetricsOverride',{width:780,height:460,deviceScaleFactor:1,mobile:false});
  await evaluate("window.deyttSetHomePresentation({...window.deyttHomePresentation,message:'Subscription profile error: Subscription SOCKS outbound must target an approved local port.'})");
  await delay(500);
  assert.ok(await evaluate(`document.querySelector('.home-panel-shell').getBoundingClientRect().bottom+8 <=
    window.deyttMapAtlas.centerY-window.deyttMapAtlas.radius*window.deyttMapAtlas.zoom`),'Horizon reserves space for errors');
  await cdp('Emulation.setDeviceMetricsOverride',{width:1280,height:820,deviceScaleFactor:1,mobile:false});
  await evaluate("window.deyttSetMapTheme('dark', false);window.qaMessages=[]");
  const strategyIds = Array.from({length: 22}, (_, index) => 'ALT' + (index + 1));
  const idleFinder = {
    language: 'ru', activeStrategy: 'ALT1', selectedStrategy: 'ALT1', totalCount: strategyIds.length,
    checkedCount: 0, canApply: true, message: 'запустите подбор',
    strategies: strategyIds.map(id => ({id, state: 'pending', active: id === 'ALT1', resources: []})),
  };
  const idleRows = idleFinder.strategies;
  const runningFinder = {
    ...idleFinder, measuring: true, canApply: false, checkedCount: 1, message: 'проверяем ALT2',
    strategies: [
      {...idleRows[0], state: 'complete', resources: [
        {name: 'youtube', http: 'ok', tls12: 'ok', tls13: 'ssl', ms: 12},
        {name: 'discord', http: 'error', ms: 42},
        {name: 'cloudflare', http: 'unsupported', tls12: 'unsupported', tls13: 'unsupported', ms: null},
      ]},
      {...idleRows[1], state: 'running', resources: [{name: 'youtube', http: 'ok', ms: null}]},
      ...idleRows.slice(2),
    ],
  };
  const updateFinder = state => evaluate('window.deyttSetLocalStrategiesState(' + JSON.stringify(state) + ')');
  const finderActions = () => evaluate("window.qaMessages.filter(message => message.startsWith('local:strategies:'))");
  await evaluate('window.deyttOpenLocalStrategiesModal(' + JSON.stringify(idleFinder) + ')');
  assert.deepEqual(await evaluate("[...document.querySelectorAll('#ls-list > table thead th')].map(cell => [cell.textContent, cell.scope])"),
    ['стратегия', 'youtube', 'discord', 'cloudflare', 'ping'].map(label => [label, 'col']));
  assert.equal(await evaluate('document.querySelectorAll("#ls-list thead th svg[aria-hidden=true]").length'), 3, 'service headings use monochrome marks');
  assert.equal(await evaluate('document.querySelector("#ls-btn-stop").disabled'), true, 'Stop is disabled while idle');
  assert.deepEqual(await evaluate("(() => { const p = document.querySelector('#ls-progress-track'); return [p.hidden, p.value, p.max, document.querySelector('#ls-status-percent').textContent]; })()"),
    [false, 0, strategyIds.length, '0%'], 'idle state shows a real zero progress');
  assert.equal(await evaluate('document.activeElement.id'), 'ls-btn-measure');
  await evaluate('document.querySelector("#ls-btn-measure").click()');
  await updateFinder(runningFinder);
  assert.deepEqual(await evaluate("(() => { const p = document.querySelector('#ls-progress-track'); return [p.hidden, p.value, p.max, document.querySelector('#ls-btn-apply').disabled, document.querySelector('#ls-btn-stop').disabled, document.querySelector('#ls-btn-measure').disabled]; })()"),
    [false, 1, strategyIds.length, true, false, true]);
  assert.deepEqual(await evaluate("[...document.querySelector('tr[data-strategy=\"ALT1\"]').cells].slice(1).map(cell => cell.textContent)"), ['✓ ok', '× нет', 'н/п', '27 мс']);
  assert.deepEqual(await evaluate("(() => { const c = document.querySelector('tr[data-strategy=\"ALT1\"]').cells[3]; return [c.textContent, c.dataset.state]; })()"),
    ['н/п', 'unsupported'], 'unsupported service probes remain distinct');
  assert.deepEqual(await evaluate("[...document.querySelector('tr[data-strategy=\"ALT3\"]').cells].slice(1).map(cell => cell.textContent)"),
    ['—', '—', '—', '—'], 'pending probes use neutral dashes');
  assert.deepEqual(await evaluate("[...document.querySelector('tr[data-strategy=\"ALT2\"]').cells].slice(1).map(cell => cell.dataset.state || 'pending')"),
    ['ok', 'checking', 'checking', 'checking']);
  assert.equal(await evaluate("document.querySelectorAll('tr[data-strategy=\"ALT2\"] .ls-status-spinner').length"), 3, 'running checks use animated indicators');
  const detailsButton = "document.querySelector('tr[data-strategy=\"ALT1\"] button[aria-controls]')";
  await cdp('Page.bringToFront');
  await cdp('Emulation.setFocusEmulationEnabled', {enabled: true});
  await evaluate(detailsButton + '.focus()');
  await pressEnter();
  await waitFor(detailsButton + ".getAttribute('aria-expanded') === 'true'");
  const detailTable = 'document.getElementById(' + detailsButton + ".getAttribute('aria-controls')).querySelector('table')";
  assert.deepEqual(await evaluate('Array.from(' + detailTable + '.tBodies[0].rows[0].cells, cell => cell.textContent)'),
    ['youtube', '✓ ok', '✓ ok', '× нет', '12 мс']);
  assert.deepEqual(await evaluate("(() => { const r = Array.from(" + detailTable + ".tBodies[0].rows).find(row => row.cells[0].textContent === 'cloudflare'); return Array.from(r.cells, cell => cell.textContent); })()"),
    ['cloudflare', 'н/п', 'н/п', 'н/п', '× нет']);
  await updateFinder({...runningFinder, message: 'идёт замер'});
  assert.equal(await evaluate('document.activeElement === ' + detailsButton), true, 'progress updates retain keyboard focus');
  assert.equal(await evaluate(detailsButton + ".getAttribute('aria-expanded')"), 'true', 'progress updates retain expanded details');
  await evaluate('document.querySelector("#ls-btn-measure").click()');
  await evaluate('document.querySelector("#ls-btn-stop").click()');
  const stoppedFinder = {
    ...runningFinder, measuring: false, canApply: true, message: 'замер остановлен',
    strategies: [runningFinder.strategies[0], ...idleRows.slice(1)],
  };
  await updateFinder(stoppedFinder);
  assert.deepEqual(await evaluate("[document.querySelector('#ls-btn-stop').disabled, document.querySelector('#ls-btn-measure').disabled]"),
    [true, false], 'stopped state re-enables Find best');

  await cdp('Emulation.setDeviceMetricsOverride', {width:390,height:360,deviceScaleFactor:1,mobile:false});
  const finderLayout = () => evaluate("(() => { const d = document.querySelector('#local-strategies-dialog'), list = document.querySelector('#ls-list'); return [d.querySelector('header').getBoundingClientRect().top, d.querySelector('footer').getBoundingClientRect().bottom, list.querySelector('thead').getBoundingClientRect().top, list.scrollTop, d.scrollTop, list.clientHeight < list.scrollHeight, list.clientWidth >= list.scrollWidth]; })()");
  const beforeScroll = await finderLayout();
  await evaluate('document.querySelector("#ls-list").scrollTop = 500');
  const afterScroll = await finderLayout();
  assert.deepEqual(afterScroll.slice(0, 3), beforeScroll.slice(0, 3), 'dialog header, table headings and footer stay in view');
  assert.deepEqual(afterScroll.slice(3), [500, 0, true, true], 'only the results list scrolls in the compact viewport');
  for (const theme of ['dark', 'light', 'legacy']) {
    await evaluate("window.deyttSetMapTheme('" + theme + "')");
    const palette = await evaluate(`(() => {
      const dialog = getComputedStyle(document.querySelector('#local-strategies-dialog'));
      const heading = getComputedStyle(document.querySelector('#ls-list thead th'));
      return [dialog.backgroundColor, dialog.color, heading.backgroundColor, heading.color];
    })()`);
    const grays = palette.map(color => color.match(/\d+/g).map(Number));
    assert.ok(grays.every(rgb => rgb.every(channel => channel === rgb[0])), theme + ' finder uses neutral colors');
    const [surface, text, headingSurface, headingText] = grays.map(([channel]) => {
      const value = channel / 255;
      return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
    });
    for (const [background, foreground] of [[surface, text], [headingSurface, headingText]]) {
      assert.ok((Math.max(background, foreground) + 0.05) / (Math.min(background, foreground) + 0.05) >= 4.5,
        theme + ' finder text meets 4.5:1 contrast');
    }
  }
  await evaluate("window.deyttSetMapTheme('dark')");
  await evaluate("document.querySelector('tr[data-strategy=\"ALT3\"] button').click()");
  assert.deepEqual(await finderActions(), ['local:strategies:start', 'local:strategies:cancel', 'local:strategies:select:ALT3']);
  await updateFinder({...stoppedFinder, selectedStrategy: 'ALT3'});
  assert.equal((await finderLayout())[3], 500, 'a state update preserves the scroll position');
  assert.equal(await evaluate('document.querySelector("#ls-btn-apply").textContent'), 'применить alt3');
  await evaluate('document.querySelector("#ls-btn-apply").click()');
  await waitFor("window.qaMessages.includes('local:strategies:close')");
  assert.deepEqual(await finderActions().then(actions => actions.slice(3)), ['local:strategies:apply:ALT3', 'local:strategies:close']);
  assert.equal(await evaluate('document.querySelector("#local-strategies-dialog").open'), false);
  await evaluate('window.deyttOpenLocalStrategiesModal(' + JSON.stringify({...idleFinder, language: 'en'}) + ')');
  assert.equal(await evaluate('document.querySelector("#ls-strategy-heading").textContent'), 'strategy');
  await evaluate('document.querySelector("#ls-close-x").click()');
  await waitFor("window.qaMessages.filter(message => message === 'local:strategies:close').length === 2");
  assert.equal(await evaluate('document.querySelector("#local-strategies-dialog").open'), false);
  await cdp('Emulation.setDeviceMetricsOverride', {width:1280,height:820,deviceScaleFactor:1,mobile:false});
  checks.push('local strategy finder: table, true progress and ping, keyboard disclosure, scroll and host actions');
  await evaluate(`window.qaMessages=[];window.invokeCSharpAction=value=>window.qaMessages.push(value);window.deyttSetMapReducedMotion(true);window.deyttSetMapLocations(['nl','de','fi','ru','it']);window.deyttSetMapUserLocation(54.7388,55.9721,{city:'уфа',country:'RU'});`);
  await evaluate(`const flags=document.createElement('div');flags.id='qa-flags';flags.innerHTML=['NL','DE','RU','FI','IT','NL','DE'].map(code=>window.getFlagSvg(code)).join('');document.body.append(flags);`);
  assert.equal(await evaluate(`(()=>{const ids=[...document.querySelectorAll('clipPath[id]')].map(element=>element.id);return ids.length-new Set(ids).size;})()`),0,'flag SVG IDs must be unique');
  await evaluate(`document.getElementById('qa-flags').remove();window.deyttSelectRouteFromAtlas('nl-vless');`);
  assert.equal(await evaluate(`document.querySelector('#home-flag svg.svg-flag g rect').getAttribute('fill')`),'#C93D4B','NL route uses the red-white-blue vector flag');
  assert.equal(await evaluate(`document.querySelector('#compact-flag svg.svg-flag g rect').getAttribute('fill')`),'#C93D4B','compact NL flag is a single vector flag');
  assert.equal(await evaluate(`document.querySelectorAll('#home-flag svg.svg-flag, #compact-flag svg.svg-flag').length`),2,'each route flag instance has one SVG, without a second flag background');
  assert.equal(await evaluate(`getComputedStyle(document.querySelector('#compact-flag')).backgroundImage.includes('174, 28, 40')`),false,'country flag stripes are not duplicated behind the SVG');
  assert.equal(await evaluate(`document.querySelector('#compact-city').textContent`),'nl./vless+ws','compact protocol route uses the short tag');
  assert.equal(await evaluate(`document.querySelector('#compact-country').hidden`),true,'compact protocol route hides the long country name');
  assert.equal(await evaluate(`document.querySelector('#compact-protocol').hidden`),true,'compact tag is shown once');
  await evaluate(`window.deyttSetHomePresentation({status:'подключено',statusTone:'good',countryCode:'NL',country:'нидерланды',city:'амстердам',protocol:'vless+ws',actionLabel:'отключить',action:'home-disconnect',actionEnabled:true,actionTone:'connected',latency:'498',latencyTone:'good',speed:'70,5',speedTone:'good',measurementEnabled:true});window.deyttSwitchStage('home');window.deyttSetMapRoute('nl');window.deyttSetMapActiveAutoRoute('nl');window.deyttSetMapEgressCountry('NL');window.deyttSetMapTrafficActive(true);window.deyttSetMapImmersive(true);const toast=document.getElementById('toast');toast?.classList.remove('is-visible');if(toast)toast.textContent='';`);
  assert.equal(await evaluate(`document.querySelector('#compact-city').textContent`),'nl./vless+ws','native profile presentation preserves compact route tag');
  assert.equal(await evaluate(`document.querySelector('#compact-action').dataset.action`),'home-disconnect','connected compact card exposes the disconnect action');
  assert.equal(await evaluate(`document.querySelector('#compact-action').querySelector('[data-action-label]').textContent`),'отключить','disconnect action has its visible primary label');
  assert.equal(await evaluate(`document.querySelector('#compact-action').disabled`),false,'disconnect action remains enabled');
  assert.deepEqual(await evaluate(`window.deyttMapAtlas.routeLinks().map(link=>link.join('→'))`),['user→nl'],'connected compact fixture renders only the confirmed NL path');
  assert.ok(await evaluate(`getComputedStyle(document.querySelector('.home-compact')).backdropFilter.includes('blur')`),'immersive compact panel uses glass blur');
  assert.ok(await evaluate(`Number(getComputedStyle(document.querySelector('.home-compact')).backgroundColor.split(',').at(-1).replace(')',''))<1`),'immersive compact panel background is translucent');
  await evaluate(`const qaBackdrop=document.createElement('div');qaBackdrop.className='glass-modal-backdrop';document.body.append(qaBackdrop);`);
  assert.equal(await evaluate(`getComputedStyle(document.querySelector('.glass-modal-backdrop')).backgroundColor`),'rgba(0, 0, 0, 0)','modal backdrop leaves the page transparent');
  await evaluate(`document.querySelector('.glass-modal-backdrop').remove()`);
  await delay(350);
  assert.equal(await evaluate(`document.getElementById('toast')?.classList.contains('is-visible')`),false,'compact representative screenshot has no route-picker toast');
  await screenshot('compact-glass-nl');
  await evaluate(`window.deyttSetMapImmersive(false);`); checks.push('flags: unique SVG IDs and NL route; compact protocol tag; immersive glass and transparent modal scrim');
  const visibleLabels = () => evaluate(`[...window.deyttMapAtlas.domLabels.entries()].filter(([key,element])=>element.style.display!=='none').map(([key])=>key).sort()`);
  for(const [route,active,expected] of [['nl',null,['nl','user']],['ru-de',null,['ru','de','user']],['auto','fi',['fi','user']],['de',null,['de','user']],['it','nl',['nl','user']]]){
    await evaluate(`window.deyttSwitchStage('home');window.deyttSetMapRoute(${JSON.stringify(route)});window.deyttSetMapActiveAutoRoute(${JSON.stringify(active || route)});window.deyttSetMapTrafficActive(true);window.deyttMapAtlas.setHovered('it');`);
    await delay(500);
    const labels=await visibleLabels();
    assert.ok(labels.length>0,route+' has visible path labels');
    assert.ok(labels.every(key=>expected.includes(key)),`${route}: unexpected label ${labels}`);
    checks.push(`connected ${route}/${active||''}: ${labels.join(',')}`);
  }
  await evaluate(`window.deyttSetMapRoute('auto');window.deyttSetMapActiveAutoRoute(null);window.deyttSetMapEgressCountry(null);`);
  await delay(300);
  assert.ok((await visibleLabels()).every(key=>key==='user'),'unconfirmed automatic exit must not show candidate labels');
  await evaluate(`window.deyttSetMapTrafficActive(false);window.deyttSetMapRoute('nl');window.deyttMapAtlas.targetZoom=1;window.deyttMapAtlas.targetLon=30;window.deyttMapAtlas.targetLat=54;window.deyttMapAtlas.markMapDirty();window.deyttMapAtlas.start();`);
  await delay(500);
  const all=await visibleLabels();
  assert.ok(all.includes('nl') && all.includes('fi') && all.includes('ru'), 'disconnection restores other labels');
  const placement=await evaluate(`(()=>{const boxes=window.deyttMapAtlas.labelBoxes;return {ru:boxes.find(box=>box.key==='ru'),user:boxes.find(box=>box.key==='user')};})()`);
  assert.ok(placement.ru && placement.user, 'Saint Petersburg and Ufa labels are visible together');
  assert.ok(placement.ru.top+placement.ru.height<=placement.user.top, 'Saint Petersburg must be above Ufa');
  await screenshot('map-disconnected-order'); checks.push('disconnected labels restored; Saint Petersburg above Ufa');
  const GiB=1024**3;
  const fixture={isSignedIn:true,username:'qa',displayName:'проверка интерфейса',telegramId:1,subscriptionActive:true,tariffName:'deytt./ultra',subscriptionKey:'https://example.invalid/qa',
    devices:[{id:'device-1',name:'a001',detail:'android 16 · проверка',isActive:true}],sessions:[{id:'Session-AbC',label:'Windows',detail:'тестовый сеанс',current:false}],
    mainQuota:{state:'ready',usedBytes:25*GiB,limitBytes:100*GiB,expiresAt:new Date(Date.now()+20*86400000).toISOString()},
    awgQuota:{state:'ready',usedBytes:75*GiB,limitBytes:100*GiB,expiresAt:new Date(Date.now()+7*86400000).toISOString()}};
  const send = data => evaluate(`window.deyttSetProfileData(${JSON.stringify(data)});`);
  await send(fixture);await evaluate(`window.deyttSwitchStage('profile')`);
  await delay(350);
  assert.deepEqual(await evaluate(`[...document.querySelectorAll('[data-quota-fill]')].map(element=>element.style.width)`),['25%','75%']);
  const dates=await evaluate(`[...document.querySelectorAll('[data-quota-expiry]')].map(element=>element.textContent)`);
  assert.notEqual(dates[0],dates[1],'plans must have independent expiry');
  assert.equal(await evaluate(`document.querySelectorAll('.device-group').length`),2);
  assert.equal(await evaluate(`document.querySelectorAll('.device-group[open]').length`),0);
  await evaluate(`document.querySelector('.device-group summary').focus()`);
  assert.equal(await evaluate(`document.activeElement.tagName`),'SUMMARY','accordion receives keyboard focus');
  await pressEnter();
  await waitFor(`document.querySelector('.device-group').open`);
  assert.deepEqual(await evaluate(`[...document.querySelectorAll('.device-group')].map(element=>element.open)`),[true,false]);
  await send(fixture);
  assert.deepEqual(await evaluate(`[...document.querySelectorAll('.device-group')].map(element=>element.open)`),[true,false],'refresh preserves expansion');
  await evaluate(`document.querySelector('[data-profile-action="device"]').click();document.querySelectorAll('.device-group')[1].open=true;document.querySelector('[data-profile-action="session"]').click()`);
  assert.ok((await evaluate('window.qaMessages')).some(value=>value.includes('Session-AbC')),'session action keeps exact ID');
  await evaluate(`window.deyttSwitchStage('settings');window.deyttSwitchStage('profile')`);
  assert.equal(await evaluate(`document.querySelectorAll('.device-group[open]').length`),0,'profile re-entry starts collapsed');
  checks.push('independent quotas/dates; keyboard accordion; refresh/re-entry; device/session action');
  await send({...fixture,mainQuota:{state:'ready',usedBytes:5*GiB,limitBytes:0,unlimitedTraffic:true,unlimitedTime:true},awgQuota:{...fixture.awgQuota,usedBytes:120*GiB,expiresAt:'2020-01-01T00:00:00Z'}});
  assert.equal(await evaluate(`document.querySelector('#profile-main-quota [data-quota-track]').getAttribute('role')`),null,'unlimited quota has no fake percentage');
  assert.equal(await evaluate(`document.querySelector('#profile-awg-quota [data-quota-fill]').style.width`),'100%');
  assert.ok(await evaluate(`document.querySelector('#profile-awg-quota').classList.contains('is-exhausted')`));
  for(const state of ['absent','loading','error']){
    await send({...fixture,awgQuota:{state}});
    assert.ok(await evaluate(`document.querySelector('#profile-awg-quota [data-quota-track]').hidden`));
    assert.equal(await evaluate(`document.querySelector('#profile-awg-quota').dataset.state`),state);
  }
  await send({...fixture,mainQuota:{state:'ready',usedBytes:null,limitBytes:null},awgQuota:{state:'error'}});
  assert.ok(await evaluate(`document.querySelector('#profile-main-quota [data-quota-amount]').textContent.includes('недоступен')`),'unknown usage is not zero');
  await send({isSignedIn:false});
  assert.equal(await evaluate(`document.querySelectorAll('.device-group').length`),0,'sign-out removes account devices');
  checks.push('unlimited/exhausted/expired/missing/loading/error/sign-out states');
  for(const language of ['ru','en']) for(const theme of ['dark','light']) for(const [width,height,scale] of [[1280,820,1],[760,720,1.5],[520,720,2]]){
    await cdp('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:scale,mobile:false});
    await evaluate(`window.deyttSetMapLanguage(${JSON.stringify(language)});window.deyttSetMapTheme(${JSON.stringify(theme)});`);
    const globeTheme=await evaluate(`({theme:document.documentElement.dataset.theme,sphereLight:window.deyttMapAtlas.colors().sphereLight})`);
    assert.equal(globeTheme.theme,theme,'globe palette does not change the UI theme');
    assert.equal(globeTheme.sphereLight,'#34465B',`Windows globe stays dark in ${theme} theme`);
    await send(fixture);await evaluate(`window.deyttSwitchStage('profile')`);await delay(350);
    assert.equal(await evaluate(`document.getElementById('profile-main-quota').querySelector('[data-quota-title]').textContent`), language==='en'?'main subscription':'основная подписка');
    assert.notEqual(await evaluate(`getComputedStyle(document.getElementById('btn-renew-tg')).display`),'none','renew action remains visible');
    const overflow=await evaluate(`(()=>{const card=document.getElementById('profile-main-quota');const r=card.getBoundingClientRect();return r.right>innerWidth+1 || r.left<0 || document.body.scrollWidth>innerWidth+1 || document.getElementById('stage-profile').scrollWidth>document.getElementById('stage-profile').clientWidth+1;})()`);
    if (overflow) {
      await screenshot(`overflow-${language}-${theme}-${width}`);
      fs.writeFileSync(path.join(output,'overflow.json'),JSON.stringify(await evaluate(`({width:innerWidth,body:document.body.scrollWidth,card:document.getElementById('profile-main-quota').getBoundingClientRect().toJSON(),grid:document.querySelector('.profile-grid-2').getBoundingClientRect().toJSON()})`),null,2));
    }
    assert.equal(overflow,false,`profile overflow ${language}/${theme}/${width}`);
    await screenshot(`profile-${language}-${theme}-${width}-${scale}`);
  }
  await cdp('Emulation.setDeviceMetricsOverride',{width:1280,height:820,deviceScaleFactor:1.25,mobile:false});
  await evaluate(`window.deyttSwitchStage('routes')`);await delay(100);await screenshot('routes-flags-125');
  await cdp('Emulation.setDeviceMetricsOverride',{width:1280,height:820,deviceScaleFactor:2,mobile:false});
  for(const theme of ['dark','light']){
    await evaluate(`window.deyttSwitchStage('home');window.deyttSetMapRoute('ru-de');window.deyttSetMapActiveAutoRoute('ru-de');window.deyttSetMapTrafficActive(true);window.deyttSetMapTheme(${JSON.stringify(theme)})`);await delay(300);
    await screenshot(`map-connected-${theme}-200`);
  }
  assert.equal(exceptions.length,0,'no browser runtime exceptions: '+JSON.stringify(exceptions));
  fs.writeFileSync(path.join(output,'results.json'),JSON.stringify({checks,exceptions,passed:true},null,2));
  console.log(JSON.stringify({passed:true,checks,output},null,2));
} finally {
  socket?.close(); edge.kill(); server.close();
}
