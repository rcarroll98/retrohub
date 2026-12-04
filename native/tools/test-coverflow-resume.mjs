import fs from 'node:fs/promises';
import path from 'node:path';
import {spawn} from 'node:child_process';
import {pathToFileURL} from 'node:url';
import assert from 'node:assert/strict';

// Exercise the real Three.js scene through a navigation hide and reload.
const root=process.cwd(),out=path.join(root,'native/build/coverflow-resume-test');
const assets=path.join(root,'dotnet/RetroHub.App/Resources/Raw/recent-media');
await fs.mkdir(out,{recursive:true});
const engine=await fs.readFile(path.join(assets,'three.min.js'),'utf8');
const source=await fs.readFile(path.join(assets,'scene.js'),'utf8');
const scene=source.replace("location.href='retrohub-scene://'+action+'/'+n;","window.signals.push(action);");
assert.notEqual(scene,source,'Capture the native bridge signals in the test');
const html=path.join(out,'scene.html');
await fs.writeFile(html,`<html><body style="margin:0"><script>window.signals=[];</script><script>${engine}</script><script>${scene}</script></body></html>`);
const profile=path.join(out,'chrome-profile');
await fs.rm(path.join(profile,'DevToolsActivePort'),{force:true});
const chrome=spawn('C:/Program Files/Google/Chrome/Application/chrome.exe',[
 '--headless=new','--no-first-run','--no-default-browser-check','--remote-debugging-port=0',
 `--user-data-dir=${profile}`,'--use-angle=swiftshader','--enable-unsafe-swiftshader','about:blank'
],{windowsHide:true,stdio:'ignore'});
let socket;
try {
 let port;
 for(let n=0;n<100;n++){
  try{port=+(await fs.readFile(path.join(profile,'DevToolsActivePort'),'utf8')).split('\n')[0];break;}catch{}
  await new Promise(r=>setTimeout(r,100));
 }
 assert.ok(port,'Headless Chrome started');
 const tabs=await(await fetch(`http://127.0.0.1:${port}/json/list`)).json();
 socket=new WebSocket(tabs.find(t=>t.type==='page').webSocketDebuggerUrl);
 await new Promise((resolve,reject)=>{socket.onopen=resolve;socket.onerror=reject;});
 let id=0;const pending=new Map();
 socket.onmessage=e=>{const r=JSON.parse(e.data);if(!r.id)return;const p=pending.get(r.id);pending.delete(r.id);r.error?p.reject(Error(JSON.stringify(r.error))):p.resolve(r.result);};
 const call=(method,params={})=>new Promise((resolve,reject)=>{const number=++id;pending.set(number,{resolve,reject});socket.send(JSON.stringify({id:number,method,params}));});
 const evaluate=async expression=>{
  const r=await call('Runtime.evaluate',{expression,returnByValue:true});
  assert.equal(r.exceptionDetails,undefined,JSON.stringify(r.exceptionDetails));return r.result.value;
 };
 const until=async expression=>{
  for(let n=0;n<100;n++){if(await evaluate(expression))return;await new Promise(r=>setTimeout(r,50));}
  assert.fail('Scene timed out: '+expression);
 };
 await call('Emulation.setDeviceMetricsOverride',{width:1280,height:720,deviceScaleFactor:1,mobile:false});
 await call('Page.navigate',{url:pathToFileURL(html).href});
 await until('!!window.retroMedia');
 const image='data:image/svg+xml;base64,'+Buffer.from('<svg xmlns="http://www.w3.org/2000/svg" width="100" height="150"><rect width="100" height="150" fill="purple"/></svg>').toString('base64');
 const populate=`window.retroMedia.setItems(${JSON.stringify([{key:'cover',title:'Test',image}])},0)`;
 await evaluate(populate);await until("signals.includes('painted')");
 await evaluate(`window.retroMedia.backdrop({width:1280,height:720,x:18,y:200,image:${JSON.stringify(image)},background:'#242930'});window.retroMedia.preview(.5)`);
 assert.equal(await evaluate('document.body.style.backgroundImage.includes("data:image/")'),true,'Backdrop uses the shared image rather than a second gradient');
 assert.equal(await evaluate('document.body.style.backgroundPosition'),'-18px -200px','Backdrop remains aligned with the page viewport');
 assert.equal(await evaluate('getComputedStyle(document.body).backgroundColor'),'rgb(36, 41, 48)','Backdrop matches the native page base');
 assert.equal(await evaluate('document.querySelector("canvas").style.opacity'),'0.5','Preview fades covers without fading the backdrop');
 await evaluate("signals.length=0;document.dispatchEvent(new Event('visibilitychange'))");
 assert.equal(await evaluate('window.retroMedia.resume()'),true,'A retained scene resumes');
 await until("signals.includes('painted')");
 await evaluate("window.dispatchEvent(new Event('pagehide'))");
 assert.equal(await evaluate('window.retroMedia.resume()'),false,'A disposed scene requests a reload');
 await call('Page.reload');await until('!!window.retroMedia && !signals.includes("unsupported")');
 await evaluate(populate);await until("signals.includes('painted')");
 assert.equal(await evaluate('window.retroMedia.resume()'),true,'A reloaded scene renders again');
 console.log('PASS: retained scene resumes; disposed scene requests reload; reloaded covers paint.');
 await call('Browser.close');
} finally {socket?.close();if(chrome.exitCode===null)chrome.kill();}
