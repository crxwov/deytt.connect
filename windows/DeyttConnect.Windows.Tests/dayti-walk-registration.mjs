import assert from 'node:assert/strict';
import fs from 'node:fs';
const fixture=fs.readFileSync(new URL('./dino-isolation.mjs',import.meta.url),'utf8');
const setup=fixture.slice(0,fixture.indexOf("  await page.evaluate(() => window.deyttSwitchStage('settings'));"));
const checks=`
  await page.waitForSelector('#dayti .dayti-sprite');
  const positions=await page.evaluate(async()=>{
    const image=new Image();image.src='dayti/sprites.png';await image.decode();
    const canvas=document.createElement('canvas');canvas.width=image.width;canvas.height=image.height;
    const ctx=canvas.getContext('2d',{willReadFrequently:true});ctx.drawImage(image,0,0);
    const cell=image.width/3, anchors=[1,2].map(col=>{
      const {data}=ctx.getImageData(col*cell+260,190,70,70);let min=70;
      for(let y=0;y<70;y++)for(let x=0;x<70;x++){const i=(y*70+x)*4;if(data[i+3]>200&&Math.min(data[i],data[i+1],data[i+2])>200)min=Math.min(min,x);}
      return min+260;
    });
    const pet=document.querySelector('#dayti'),sprite=pet.querySelector('.dayti-sprite');
    pet.dataset.pose='idle';pet.dataset.state='walking';
    const animation=sprite.getAnimations().find(a=>a.animationName==='dayti-stride');animation.pause();
    const result=[0,140].map((time,i)=>{animation.currentTime=time;const s=getComputedStyle(sprite);return anchors[i]*parseFloat(s.width)/cell+(parseFloat(s.translate)||0);});
    return result;
  });
  assert.ok(Math.abs(positions[0]-positions[1])<0.5,'head must stay anchored while walking feet change: '+positions);
  assert.deepEqual(errors,[]);
  console.log('PASS: walking frames change feet without lateral head jitter');
} finally {await browser.close();await new Promise(resolve=>server.close(resolve));}
`;
const file=new URL('./.dayti-registration-fixture.mjs',import.meta.url);
try{fs.writeFileSync(file,setup+checks);await import(file.href);}finally{fs.unlinkSync(file);}
