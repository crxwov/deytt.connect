const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

test('country anchors stay inside their land polygons, including Canada', () => {
  const source = fs.readFileSync(path.join(__dirname, '../DeyttConnect.Windows/Assets/route-map/network-atlas.js'), 'utf8');
  const topology = JSON.parse(fs.readFileSync(path.join(__dirname, '../../app/src/main/assets/world-land.json'), 'utf8'));
  const window = {};
  vm.runInNewContext(source.replace('window.DeyttAtlas =', 'window.decode = decodeTopology; window.DeyttAtlas =')
    .replace('for (const country of countries) {', 'window.countries = countries; for (const country of countries) {'), { window });
  window.decode(topology);
  const locations = window.DeyttAtlas.locations;
  assert.ok(locations.ca);
  for (const { code, lat, lon, countryId } of Object.values(locations)) {
    const country = window.countries.find(item => item.id === countryId);
    assert.ok(country.polygons.some(({ rings }) => [lon, lon - 360, lon + 360].some(x => {
      let inside = false;
      for (const ring of rings) {
        for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
          const [u, v] = ring[i], [s, t] = ring[j];
          if ((v > lat) !== (t > lat) && x < (s - u) * (lat - v) / (t - v) + u) inside = !inside;
        }
      }
      return inside;
    })), code);
  }
});
