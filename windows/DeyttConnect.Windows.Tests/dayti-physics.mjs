import assert from 'node:assert/strict';
import { advance, jumpTo, constrain, FOOT, WIDTH, HEIGHT } from '../DeyttConnect.Windows/Assets/route-map/dayti/physics.js';
const platform={id:'button',left:200,right:600,top:300};
const floor={id:'floor',left:8,right:992,top:800-(HEIGHT-FOOT)-8};
const body={x:400,y:600,vx:0,vy:0,support:null};
jumpTo(body,{x:450,y:platform.top-FOOT});
assert.ok(body.vx>0 && body.vy<0,'jump starts diagonally');
let landing;
for(let i=0;i<150 && !landing;i++) landing=advance(body,1/120,[platform,floor],1000,800);
assert.equal(landing.surface.id,'button');
assert.equal(body.y+FOOT,platform.top);
body.vx=130;
for(let i=0;i<200 && body.support;i++) advance(body,1/120,[platform,floor],1000,800);
assert.equal(body.support,null,'walking off the edge releases support');
assert.ok(body.vy>0,'pet falls from the button');
let grounded;
for(let i=0;i<300 && !grounded;i++) grounded=advance(body,1/120,[platform,floor],1000,800);
assert.equal(grounded.surface.id,'floor');
const upward={x:350,y:330,vx:0,vy:-700,support:null};
assert.equal(advance(upward,1/30,[platform,floor],1000,800),null,'no landing from below');
const thrown={x:900,y:50,vx:1500,vy:1200,support:null};
for(let i=0;i<500;i++) {
  advance(thrown,1/60,[platform,floor],1000,800);
  assert.ok(thrown.x>=8 && thrown.x+WIDTH<=992);
  assert.ok(thrown.y>=8 && thrown.y+HEIGHT<=792);
}
thrown.x=-100;thrown.y=1000;constrain(thrown,800,600);
assert.ok(thrown.x>=8 && thrown.y+HEIGHT<=592,'resize keeps pet reachable');
console.log('PASS: diagonal trajectory, landing, edge fall, floor, upward crossing, throw bounds, resize');
