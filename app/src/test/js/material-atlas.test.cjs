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
  assert.equal(dark.routeHot, '#8BF2CC');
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
  assert.equal(light.routeHot, '#007364');
  const flows = atlas.trafficStreams();
  assert.equal(new Set(flows.map(flow => flow.color)).size, 3);
  for (const flow of flows) {
    const luminance = hex => hex.slice(1).match(/../g).reduce((sum, pair, i) => {
      const channel = parseInt(pair, 16) / 255;
      return sum + [0.2126, 0.7152, 0.0722][i] * (channel <= .04045 ? channel / 12.92 : ((channel + .055) / 1.055) ** 2.4);
    }, 0);
    for (const background of [light.land, light.landDim, light.sphereLight, light.sphereShade]) {
      assert.ok((luminance(background) + .05) / (luminance(flow.color) + .05) >= 3, flow.id);
    }
    assert.ok(flow.particle && flow.particle !== flow.color, flow.id);
  }
  delete dataset.atlasMaterialPalette;
  assert.ok(!atlas.colors().routeFocus);
});

test('atlas-init exposes deyttSetMapTheme for live palette switching', () => {
  const initSource = fs.readFileSync(path.join(__dirname, '../../main/assets/route-map/atlas-init.js'), 'utf8');
  assert.ok(initSource.includes('window.deyttSetMapTheme = function (material, dark)'));
  assert.ok(initSource.includes('atlas.trafficSprites.clear()'));
});
