// Offline asset renderer: pinned local Three.js + bundled OFL font, no network content.
import fs from 'node:fs/promises';
import path from 'node:path';
import {spawn} from 'node:child_process';
import {pathToFileURL} from 'node:url';
const width=Number(process.argv[3]??1280),height=Number(process.argv[4]??720);
if(!Number.isInteger(width)||!Number.isInteger(height)||width<1280||height<720||width*9!==height*16)throw Error('Use a 16:9 render size of at least 1280x720.');
const renderScale=Math.max(1,Math.round(width/1280));
const root=process.cwd(),out=path.join(root,width===1280?'native/build/boot-render':`native/build/boot-render-${width}x${height}`),assets=path.join(root,'dotnet/RetroHub.App/Resources/Raw/recent-media');
await fs.mkdir(out,{recursive:true});
// Optional argument: path to the user's Helvetica Neue Light OTF/TTF. Only the
// resulting video is distributed; an external font is never added to the app.
const fontPath=process.argv[2]?path.resolve(process.argv[2]):path.join(assets,'Arimo.ttf');
const [engine,scene,font]=await Promise.all([fs.readFile(path.join(assets,'three.min.js'),'utf8'),fs.readFile(path.join(assets,'boot.js'),'utf8'),fs.readFile(fontPath)]);
const html=`<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"><style>@font-face{font-family:RetroSubtitle;src:url(data:font/ttf;base64,${font.toString('base64')}) format('truetype');font-weight:100 900}html,body{margin:0;width:100%;height:100%;overflow:hidden;background:#000000}canvas{display:block}</style></head><body><script>window.RETRO_RENDER=true;window.RETRO_RENDER_SCALE=${renderScale};</script><script>${engine}</script><script>${scene}</script></body></html>`;
await fs.writeFile(path.join(out,'boot.html'),html);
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
 await call('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});
 await call('Page.navigate',{url:pathToFileURL(path.join(out,'boot.html')).href});
 let ready=false;
 for(let n=0;n<150;n++){const r=await call('Runtime.evaluate',{expression:'Boolean(window.retroBoot?.renderAt)',returnByValue:true});if(r.result.value){ready=true;break;}await new Promise(r=>setTimeout(r,100));}
 if(!ready)throw Error('Three.js scene failed to initialize.');
 for(let i=0;i<150;i++){
  await call('Runtime.evaluate',{expression:`window.retroBoot.renderAt(${i/30})`});
  const png=await call('Page.captureScreenshot',{format:'png',captureBeyondViewport:false});
  await fs.writeFile(path.join(out,`frame${String(i).padStart(3,'0')}.png`),Buffer.from(png.data,'base64'));
 }
 const physics=await call('Runtime.evaluate',{expression:'window.retroBoot.physicsStats()',returnByValue:true});
 if(!physics.result.value?.finite||physics.result.value.maxError>.04)throw Error('Particles failed to settle into their letter targets: '+JSON.stringify(physics.result.value));
 console.log('PASS: particle forces remain finite and settle into glyph targets. '+JSON.stringify(physics.result.value));
 console.log(`Rendered 150 frames at ${width}×${height} using bundled Three.js and ${path.basename(fontPath)}.`);
 await call('Browser.close');
} finally {socket?.close();if(chrome.exitCode===null)chrome.kill();}
