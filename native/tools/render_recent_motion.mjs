// Offline asset renderer: pinned local Three.js + bundled OFL font, no network content.
import fs from 'node:fs/promises';
import path from 'node:path';
import {spawn} from 'node:child_process';
import {pathToFileURL} from 'node:url';
const root=process.cwd(),out=path.join(root,'native/build/recent-motion-render'),assets=path.join(root,'dotnet/RetroHub.App/Resources/Raw/recent-media');
await fs.mkdir(out,{recursive:true});
const engine=await fs.readFile(path.join(assets,'three.min.js'),'utf8');
let scene=await fs.readFile(path.join(assets,'scene.js'),'utf8');
scene=scene.replace("location.href='retrohub-scene://'+action+'/'+n;","window.lastSignal=action;").replace('window.retroMedia={','window.sceneDebug={meshes,camera,motion:()=>({position:visual,velocity,target:selected}),textures:()=>renderer.info.memory.textures};window.retroMedia={');
const html=`<!doctype html><html><head><style>html,body{margin:0;width:100%;height:100%;overflow:hidden;background:#242930}canvas{display:block}</style></head><body><script>${engine}</script><script>${scene}</script></body></html>`;
await fs.writeFile(path.join(out,'scene.html'),html);
const profile=path.join(out,'chrome-profile');
await fs.unlink(path.join(profile,'DevToolsActivePort')).catch(error=>{if(error.code!=='ENOENT')throw error;});
const chrome=spawn('C:/Program Files/Google/Chrome/Application/chrome.exe',['--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0',`--user-data-dir=${profile}`,'--use-angle=swiftshader','--enable-unsafe-swiftshader','about:blank'],{windowsHide:true,stdio:'ignore'});
let socket;
try {
 let port;
 for(let n=0;n<100;n++){try{port=+(await fs.readFile(path.join(profile,'DevToolsActivePort'),'utf8')).split('\n')[0];break;}catch{await new Promise(r=>setTimeout(r,100));}}
 if(!port)throw Error('Headless renderer did not start.');
 const tabs=await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
 socket=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);await new Promise((resolve,reject)=>{socket.onopen=resolve;socket.onerror=reject;});
 let id=0;const pending=new Map();socket.onmessage=e=>{const r=JSON.parse(e.data);if(r.id){const p=pending.get(r.id);pending.delete(r.id);r.error?p.reject(Error(JSON.stringify(r.error))):p.resolve(r.result);}};
 function call(method,params={}){return new Promise((resolve,reject)=>{const number=++id;pending.set(number,{resolve,reject});socket.send(JSON.stringify({id:number,method,params}));});}
 await call('Emulation.setDeviceMetricsOverride',{width:1280,height:620,deviceScaleFactor:1,mobile:false});
 await call('Page.navigate',{url:pathToFileURL(path.join(out,'scene.html')).href});
 let ready=false;
 for(let n=0;n<150;n++){const r=await call('Runtime.evaluate',{expression:'Boolean(window.retroMedia?.setItems)',returnByValue:true});if(r.result.value){ready=true;break;}await new Promise(r=>setTimeout(r,100));}
 if(!ready)throw Error('Three.js scene failed to initialize.');
 const names=['062bb25b4b3150ff20c74ac484135cc8dc96cc32426e195cb1f2084b5623e866','cbdf823b8aa0f42918066514152ee23020141b4904274e57734231dc1a194c5f','d89bcaec09cffbd48a5dd0c23fa1cd009ec234d5a2541d4428e9b6aa67855cf0'];
 const data=[];for(const name of [...names,names[0]])data.push({key:String(data.length),image:'data:image/png;base64,'+(await fs.readFile(path.join(root,'native/build/genre-cover-preview/genre-covers',name+'.png'))).toString('base64')});
 await call('Runtime.evaluate',{expression:'window.retroMedia.setItems('+JSON.stringify(data)+',1)'});
 await new Promise(r=>setTimeout(r,700));
 const painted=await call('Runtime.evaluate',{expression:"window.lastSignal==='painted'",returnByValue:true});
 if(!painted.result.value)throw Error('Cover Flow did not report its first textured frame.');
 const snapshot=async()=>{const r=await call('Runtime.evaluate',{expression:"window.sceneDebug.meshes.map(m=>{const p=m.position.clone().project(window.sceneDebug.camera);return {x:(p.x+1)/2,y:(1-p.y)/2,z:m.position.z,scale:m.scale.x,ry:m.rotation.y,reflection:!!m.userData.reflection?.material.map};})",returnByValue:true});return r.result.value;};
 const before=await snapshot();
 if(Math.abs(before[1].y-.4)>.015)throw Error('Native scroll anchor no longer matches projected cover center');
 if(!(Math.abs(before[1].x-.5)<.02&&before[0].x<.5&&before[2].x>.5&&before[1].scale>before[0].scale&&before[0].ry>0&&before[2].ry<0&&before.every(m=>m.reflection)))throw Error('Centered Cover Flow wings/reflections failed');
 let png=await call('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});await fs.writeFile(path.join(out,'before.png'),Buffer.from(png.data,'base64'));
 await call('Runtime.evaluate',{expression:'window.retroMedia.select(2)'});await new Promise(r=>setTimeout(r,160));
 const during=await snapshot();
 if(!(during[2].x<before[2].x&&during[2].scale>before[2].scale))throw Error('Cover did not move left and grow');
 await new Promise(r=>setTimeout(r,900));const after=await snapshot();
 if(!(Math.abs(after[2].x-.5)<.02&&after[1].x<.5&&Math.abs(after[2].ry)<.02))throw Error('Cover did not arrive face-on at center');
 png=await call('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});await fs.writeFile(path.join(out,'after.png'),Buffer.from(png.data,'base64'));
 await call('Runtime.evaluate',{expression:'window.retroMedia.select(1)'});await new Promise(r=>setTimeout(r,1000));const reversed=await snapshot();
 if(Math.abs(reversed[1].x-before[1].x)>.02)throw Error('Reverse navigation failed');
 await call('Runtime.evaluate',{expression:'window.retainedCover=window.sceneDebug.meshes[2];window.retroMedia.setItems('+JSON.stringify(data.slice(1))+',1)'});
 const reuse=await call('Runtime.evaluate',{expression:'window.sceneDebug.meshes.length===3&&window.sceneDebug.meshes[1]===window.retainedCover',returnByValue:true});
 if(!reuse.result.value)throw Error('Window update leaked covers or recreated a retained cover');
 await new Promise(r=>setTimeout(r,700));
 const shifted=await snapshot();if(Math.abs(shifted[1].x-.5)>.02)throw Error('Window shift lost selection');
 const longData=Array.from({length:30},(_,i)=>({...data[i%data.length],key:'held-'+i}));
 await call('Runtime.evaluate',{expression:'window.retroMedia.setItems('+JSON.stringify(longData.slice(0,13))+',6)'});
 await new Promise(r=>setTimeout(r,900));
 for(let start=1;start<=12;start++){
  const windowData=longData.slice(start,start+13).map((item,i)=>({...item,image:i<12?null:item.image}));
  const result=await call('Runtime.evaluate',{expression:`(()=>{
   window.retroMedia.select(7);const before=window.sceneDebug.motion();
   window.retroMedia.setItems(${JSON.stringify(windowData)},6);const after=window.sceneDebug.motion();
   return {before,after,count:window.sceneDebug.meshes.length};
  })()`,returnByValue:true});
  const v=result.result.value;
  if(Math.abs(v.after.position-(v.before.position-1))>.00001||Math.abs(v.after.velocity-v.before.velocity)>.00001||v.count!==13)
   throw Error('Held input/window rebase reset position, momentum or bounded cover count');
  await new Promise(r=>setTimeout(r,150));
 }
 const reverse=await call('Runtime.evaluate',{expression:'(()=>{const a=window.sceneDebug.motion();window.retroMedia.select(5);return {a,b:window.sceneDebug.motion()};})()',returnByValue:true});
 if(reverse.result.value.a.velocity!==reverse.result.value.b.velocity)throw Error('Direction reversal reset momentum');
 await new Promise(r=>setTimeout(r,1100));
 const settled=await snapshot();if(Math.abs(settled[5].x-.5)>.02)throw Error('Held release/reversal did not settle at selected cover');
 const textureCount=await call('Runtime.evaluate',{expression:'window.sceneDebug.textures()',returnByValue:true});
 if(textureCount.result.value>42)throw Error('Texture count grew while holding navigation');
 console.log('PASS: 12 held repeats, image-delta windows, momentum continuity, reversal, settling and bounded GPU textures.');
 console.log(JSON.stringify({before,during,after,reversed},null,2));
 console.log('PASS: centered Cover Flow, angled wings, reflections, forward movement, reversal and bounded window reuse.');
 await call('Browser.close');
} finally {socket?.close();if(chrome.exitCode===null)chrome.kill();}
