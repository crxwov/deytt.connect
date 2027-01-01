const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

test('Material borders follow visible route endpoints and disappear without a route', () => {
  const source = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/network-atlas.js'), 'utf8');
  const dataset = { atlasPalette: 'android', atlasMaterialPalette: 'true', theme: 'dark' };
  const window = {};
  vm.runInNewContext(source.replace('window.DeyttAtlas =', 'window.Atlas = NetworkAtlas; window.DeyttAtlas ='),
    { window, document: { documentElement: { dataset } } });
  const atlas = Object.create(window.Atlas.prototype);
  const origin = { x: 108, y: 208, z: 1 };
  const exit = { x: 192, y: 230, z: 1 };
  const stops = [];
  Object.assign(atlas, { radius: 184, zoom: 1, userLocation: origin, routeLinks: () => [['user', 'de']],
    projectLocation: point => point === origin ? origin : exit,
    context: { createRadialGradient: (...args) => ({ args, addColorStop: (...stop) => stops.push(stop) }) } });
  const dark = atlas.colors();
  const checkTraffic = (colors, glow) => {
    const streams = Array.from(atlas.trafficStreams());
    assert.deepEqual(streams.map(s => s.color), colors);
    assert.deepEqual(streams.map(s => [s.id, s.lane, s.duration]), [
      ['upload', -1, 3400], ['download', 0, 3000], ['control', 1, 3800]
    ]);
    for (const stream of streams) {
      assert.equal(stream.particle, '#FFFFFF');
      assert.equal(stream.glow, glow ? stream.color + '1F' : 'transparent');
    }
  };
  checkTraffic(['#F1EBFF', '#B5C4FF', '#D5A9F5'], true);
  const borderPasses = colors => {
    const passes = [];
    const sample = Object.create(atlas);
    Object.assign(sample, { drawLand() {}, routeBorderGradient: () => 'focus', countryBorders: [[]],
      context: { save() {}, restore() {}, translate() {}, beginPath() {}, fillRect() {},
        createRadialGradient: () => ({ addColorStop() {} }),
        stroke() { passes.push([this.lineWidth, this.globalAlpha, this.shadowBlur]); } } });
    sample.drawBorders(colors);
    return passes;
  };
  assert.deepEqual(borderPasses(dark), [[.42, .35, 0], [.595, .16, 0]]);
  assert.equal(dark.landShadow, '#110A2097');
  const surface = c => [c.sphereMid, c.land, c.border, c.node, c.nodeHalo];
  assert.deepEqual(surface(dark), ['#49415C', '#817196', '#423752', '#E4D5FF', '#B5A2E8']);
  assert.deepEqual(atlas.routeBorderGradient(dark).args, [150, 219, 0, 150, 219, 105]);
  assert.equal(stops.at(-1)[0], 1);
  assert.equal(stops.at(-1)[1], 'transparent');
  origin.x += 20;
  assert.equal(atlas.routeBorderGradient(dark).args[0], 160);
  origin.z = exit.z = -1;
  assert.equal(atlas.routeBorderGradient(dark), null);
  atlas.routeLinks = () => [];
  assert.equal(atlas.routeBorderGradient(dark), null);
  dataset.theme = 'light';
  const light = atlas.colors();
  assert.deepEqual(borderPasses(light), [[.55, .50, 0], [.60, .70, 0], [.85, .32, 0]]);
  assert.equal(light.landShadow, '#67398680');
  assert.deepEqual(surface(light), ['#D1AFE9', '#D7B9EF', '#AB85C8', '#624695', '#9B82D0']);
  for (const palette of [dark, light]) {
    assert.notEqual(palette.sphereMid, palette.sphereShade);
    assert.ok(palette.landHighlight && palette.landShadow && palette.rimLight);
  }
  checkTraffic(['#51426F', '#4358AC', '#873BAA'], false);
  const flows = atlas.trafficStreams();
  assert.equal(new Set(flows.map(flow => flow.color)).size, 3);
  for (const flow of flows) {
    const luminance = (hex, edge = 0) => hex.slice(1).match(/../g).reduce((sum, pair, i) => {
      const channel = parseInt(pair, 16) / 255 * (1 - edge) + edge;
      return sum + [0.2126, 0.7152, 0.0722][i] * (channel <= .04045 ? channel / 12.92 : ((channel + .055) / 1.055) ** 2.4);
    }, 0);
    for (const background of [light.land, light.landDim, light.landLow, light.sphereLight, light.sphereShade]) {
      assert.ok((luminance(background, light.lineEdgeAlpha) + .05) / (luminance(flow.color) + .05) >= 3, flow.id);
    }
    assert.ok(flow.particle && flow.particle !== flow.color, flow.id);
  }
  delete dataset.atlasMaterialPalette;
  assert.ok(!atlas.colors().routeFocus);
  assert.ok(atlas.trafficStreams().every(s => !s.particle && !s.glow));
});

test('atlas-init exposes deyttSetMapTheme for live palette switching', () => {
  const initSource = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/atlas-init.js'), 'utf8');
  assert.ok(initSource.includes('window.deyttSetMapTheme = function (material, dark)'));
  assert.ok(initSource.includes('atlas.trafficSprites.clear()'));
});

test('Material short lanes meet markers, align in reverse and stay still offline', () => {
  const source = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/network-atlas.js'), 'utf8');
  const dataset = { atlasPalette: 'android', atlasMaterialPalette: 'true', theme: 'dark' };
  const window = {};
  vm.runInNewContext(source.replace('window.DeyttAtlas =', 'window.Atlas = NetworkAtlas; window.DeyttAtlas ='),
    { window, document: { documentElement: { dataset } } });
  const atlas = Object.create(window.Atlas.prototype);
  Object.assign(atlas, { radius: 165, centerX: 180, centerY: 190, centerLat: 57, centerLon: 34,
    idleMotionOffset: 0, trafficActive: true, connected: false, connectionPhase: 'IDLE' });
  atlas.currentBasis = atlas.basis();
  const distance = (a,b) => Math.hypot(a.x-b.x, a.y-b.y);
  for (const zoom of [.82, 1, 4]) {
    atlas.zoom = zoom;
    const start = atlas.projectLocation({lat:55.7558, lon:37.6176}, 1.008);
    const end = atlas.projectLocation({lat:59.9343, lon:30.3351}, 1.008);
    for (const t of [0, .25, .5, .75, 1]) {
      const points = [-1,0,1].map(lane => atlas.projectLanePoint('moscow','spb',t,lane));
      assert.ok(distance(points[1], atlas.projectLanePoint('spb','moscow',1-t,0)) < .001);
      if (t === 0 || t === 1) {
        for (const point of points) assert.ok(distance(point, t ? end : start) < .001);
      } else {
        assert.ok(points[0].y < points[1].y && points[1].y < points[2].y);
        assert.ok(distance(points[0], points[2]) < distance(start, end) * .55);
        assert.ok(points[2].y <= start.y * (1-t) + end.y * t + .01);
      }
    }
  }
  const strokes = [];
  const packets = [];
  Object.assign(atlas, {
    zoom: 1, routeSegments: [], routeLinks: () => [['moscow', 'spb']],
    reducedMotion: { matches: false }, trafficStartedAt: 1,
    drawTrafficDot(x, y, stream) { packets.push({x, y, id: stream.id}); }, drawTrafficTrail() {},
    context: {
      save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {},
      stroke() { strokes.push([this.lineWidth, this.shadowBlur]); }
    }
  });
  atlas.drawRoutes(atlas.colors(), 500);
  assert.deepEqual(strokes, [[1.8, 0], [1.8, 0], [1.8, 0]]);
  assert.equal(packets.length, 0);
  atlas.connected = true;
  assert.equal(atlas.canAnimateTraffic(), false);
  atlas.connectionPhase = 'CONNECTED';
  atlas.drawRoutes(atlas.colors(), 900);
  assert.equal(packets.length, 15);
  for (const [i, stream] of atlas.trafficStreams().entries()) {
    const t = (899 / stream.duration + stream.phase) % 1;
    const expected = atlas.projectLanePoint('moscow', 'spb', i === 1 ? 1 - t : t, stream.lane);
    assert.ok(distance(packets[5 * i], expected) < .001);
  }
  atlas.connected = false;
  delete dataset.atlasMaterialPalette;
  assert.equal(atlas.canAnimateTraffic(), true);
});

test('Android Material geography matches route resolution and restores the classic cap', () => {
  const source = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/network-atlas.js'), 'utf8');
  const dataset = { atlasPalette: 'android', atlasMaterialPalette: 'true' };
  const window = { DeyttAtlasBridge: {}, devicePixelRatio: 2.625 };
  vm.runInNewContext(source.replace('window.DeyttAtlas =', 'window.Atlas = NetworkAtlas; window.DeyttAtlas ='),
    { window, navigator: {}, document: { documentElement: { dataset } } });
  const atlas = Object.create(window.Atlas.prototype);
  const context = { setTransform() {} };
  Object.assign(atlas, { options: {}, start() {}, labelPlacements: new Map(),
    canvas: { getBoundingClientRect: () => ({width:1080 / 2.625, height:500}) },
    staticCanvas: {}, routeOverlayCanvas: {}, foregroundOverlayCanvas: {},
    context, staticContext: context, routeOverlayContext: context, foregroundOverlayContext: context });
  atlas.resize();
  assert.equal(atlas.staticCanvas.width, 1080);
  assert.equal(atlas.routeOverlayCanvas.width, atlas.staticCanvas.width);
  assert.equal(atlas.foregroundOverlayCanvas.height, atlas.staticCanvas.height);
  delete dataset.atlasMaterialPalette;
  atlas.resize();
  assert.equal(atlas.staticCanvas.width, Math.round(atlas.width * 1.5));
});

test('Material route labels stay on opposite sides while dragging and never cross', () => {
  const source = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/network-atlas.js'), 'utf8');
  const window = { DeyttAtlasBridge: {} };
  const dataset = { atlasPalette: 'android', atlasMaterialPalette: 'true', theme: 'dark' };
  vm.runInNewContext(source.replace('window.DeyttAtlas =', 'window.Atlas = NetworkAtlas; window.DeyttAtlas ='),
    { window, document: { documentElement: { dataset } } });
  const atlas = Object.create(window.Atlas.prototype);
  const leaders = [];
  Object.assign(atlas, {
    width: 400, height: 410, connected: true, dragging: true, options: {}, routeSegments: [],
    labelPlacements: new Map(), activeRouteNodeKeys: () => ['moscow', 'spb'],
    isLocationAvailable: () => true, copy: text => text,
    context: {
      save() {}, restore() {}, measureText: () => ({width: 46}), beginPath() {}, stroke() {},
      roundRect() {}, fillText() {}, fill() {}, moveTo(x,y) { leaders.push([x,y]); },
      lineTo(x,y) { leaders.at(-1).push(x,y); }
    }
  });
  for (const gap of [18, 12, 9, -9, -12, -18]) {
    atlas.projectedNodes = { moscow: {x: 200-gap, y: 205, z: 1}, spb: {x: 200+gap, y: 204, z: 1} };
    leaders.length = 0;
    atlas.drawLabels(atlas.colors());
    assert.equal(leaders.length, 2);
    for (const [x,,endX] of leaders) assert.ok(x < 200 ? endX < x : endX > x);
  }
});

test('A synchronous palette render cannot fork the scheduled atlas loop', () => {
  const source = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/network-atlas.js'), 'utf8');
  const window = {};
  const frames = [];
  vm.runInNewContext(source.replace('window.DeyttAtlas =', 'window.Atlas = NetworkAtlas; window.DeyttAtlas ='),
    { window, document: {}, requestAnimationFrame: callback => frames.push(callback) });
  const atlas = Object.assign(Object.create(window.Atlas.prototype), { visible: true, width: 0 });
  atlas.start();
  atlas.render(1);
  atlas.start();
  assert.equal(frames.length, 1);
  frames.shift()(16);
  atlas.start();
  assert.equal(frames.length, 1);
});

test('Hidden MD3 theme changes repaint once without advancing the camera', () => {
  const source = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/network-atlas.js'), 'utf8');
  const window = { DeyttAtlasBridge: {} };
  const dataset = { atlasPalette: 'android', atlasMaterialPalette: 'true', theme: 'light' };
  vm.runInNewContext(source.replace('window.DeyttAtlas =', 'window.Atlas = NetworkAtlas; window.DeyttAtlas ='),
    { window, document: { hidden: true, documentElement: { dataset } } });
  const paints = [];
  const atlas = Object.assign(Object.create(window.Atlas.prototype), {
    nativeMap: true, visible: false, width: 400, viewportAnchor: {}, currentBasis: {},
    root: { classList: { contains: () => true } },
    paintFrame() { paints.push(this.colors().land); }
  });
  atlas.render(0);
  atlas.render(1, true);
  dataset.theme = 'dark';
  atlas.render(2, true);
  atlas.render(3);
  assert.deepEqual(paints, ['#D7B9EF', '#817196']);
});

test('Android accepts the projected globe disk only and stays still when released', () => {
  const source = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/network-atlas.js'), 'utf8');
  const window = { DeyttAtlasBridge: {}, setTimeout: () => assert.fail('idle rotation scheduled') };
  vm.runInNewContext(source.replace('window.DeyttAtlas =', 'window.Atlas = NetworkAtlas; window.DeyttAtlas ='),
    { window, document: {} });
  const atlas = Object.assign(Object.create(window.Atlas.prototype), {
    centerX: 160, centerY: 250, radius: 100, zoom: 1.2, variant: 'home', visible: true,
    root: { classList: { contains: () => false } }, reducedMotion: { matches: false },
    canvas: { getBoundingClientRect: () => ({ left: 10, top: 5, width: 320, height: 800 }) }
  });
  assert.equal(atlas.isInsideVisibleGlobe(170, 255), true);
  assert.equal(atlas.isInsideVisibleGlobe(65, 150), false);
  assert.equal(atlas.isInsideVisibleGlobe(275, 255), true);
  atlas.zoom = .8;
  assert.equal(atlas.isInsideVisibleGlobe(275, 255), false);
  atlas.resetIdleMotion();
});
