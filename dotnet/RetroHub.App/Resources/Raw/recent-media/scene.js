/* Local Three.js r160 scene. MIT engine license ships alongside this file. */
(()=>{
 'use strict';
 let renderer,scene,camera,items=[],selected=0,frame=0,last=0,focused=false,dead=false,visual=0,velocity=0;
 const meshes=[], ray=new THREE.Raycaster(), pointer=new THREE.Vector2(), bufferSize=new THREE.Vector2();
 const reflectionFadeHeight={value:1};
 let texturesPending=0,paintReported=false;
 const signal=(action,n='')=>{location.href='retrohub-scene://'+action+'/'+n;};
 try {
  renderer=new THREE.WebGLRenderer({antialias:true,alpha:true,powerPreference:'low-power'});
  renderer.setPixelRatio(Math.min(devicePixelRatio||1,1.5));
  renderer.setClearColor(0x080a0e,0);renderer.outputColorSpace=THREE.SRGBColorSpace;
  document.body.appendChild(renderer.domElement);
  scene=new THREE.Scene();
  camera=new THREE.PerspectiveCamera(35,1,.1,50);camera.position.set(0,.35,8.6);camera.lookAt(0,-.15,0);
  scene.add(new THREE.HemisphereLight(0xe9efff,0x11151c,2.2));
  const key=new THREE.DirectionalLight(0xffffff,2.5);key.position.set(-3,5,6);scene.add(key);
  const rim=new THREE.DirectionalLight(0x9eaec8,1.4);rim.position.set(4,1,-2);scene.add(rim);
  // The baked backdrop supplies a continuous black stage with no floor horizon.
 } catch(e) { signal('unsupported');return; }
 // One continuous spring coordinates every cover, including while a held
 // direction repeatedly retargets the row. Window rebasing preserves momentum.
 function curve(a,start,end,initialSlope,finalSlope){
  const a2=a*a,a3=a2*a;
  return (2*a3-3*a2+1)*start+(a3-2*a2+a)*initialSlope+(-2*a3+3*a2)*end+(a3-a2)*finalSlope;
 }
 function target(i){
  const d=i-visual,a=Math.abs(d),side=Math.sign(d),blend=Math.min(1,a);
  return {x:side*(a<=1?curve(a,0,1.95,2.4,.58):1.95+(a-1)*.58),
   z:a<=1?curve(a,1.1,-.3,0,-.38):-.3-(a-1)*.38,y:.40,
   ry:-side*1.02*blend*blend*(3-2*blend),
   s:a<=1?curve(a,1.1,.96,0,-.035):Math.max(.72,.96-(a-1)*.035)};
 }
 function wake(){if(!frame&&!dead&&!document.hidden){last=performance.now();frame=requestAnimationFrame(draw);}}
 function draw(now){
  frame=0;if(dead||document.hidden)return;
  const dt=Math.min(.05,Math.max(0,(now-last)/1000));last=now;
  const offset=visual-selected,c=velocity+18*offset,decay=Math.exp(-18*dt);
  visual=selected+(offset+c*dt)*decay;velocity=(velocity-18*c*dt)*decay;
  const moving=Math.abs(visual-selected)>.0005||Math.abs(velocity)>.005;
  if(!moving){visual=selected;velocity=0;}
  meshes.forEach((m,i)=>{
   const t=target(i);m.visible=Math.abs(i-visual)<=4.75;
   m.position.set(t.x,t.y,t.z);m.rotation.y=t.ry;m.scale.setScalar(t.s);
   m.userData.outline.visible=focused&&i===selected;
  });
  renderer.render(scene,camera);
  if(items.length&&texturesPending===0&&!paintReported){
   paintReported=true;
   const baked=meshes.filter(m=>m.userData.baked);
   signal('painted',baked.length+'/'+baked.filter(m=>m.userData.wrapped).length);
  }
  if(moving)frame=requestAnimationFrame(draw);
 }
 function resize(){
  const w=innerWidth,h=innerHeight;if(!w||!h)return;
  renderer.setSize(w,h);camera.aspect=w/h;camera.updateProjectionMatrix();
  reflectionFadeHeight.value=Math.max(1,renderer.getDrawingBufferSize(bufferSize).y*.24);
  wake();
 }
 function makeCover(item){
  const loader=new THREE.TextureLoader();
  let reflection,sourceImage,useBaked=!!item.reflection;
  function setReflection(map){
   map.colorSpace=THREE.SRGBColorSpace;
   reflection.material.map=map;reflection.material.needsUpdate=true;
  }
  function mirrorCover(image){
   const canvas=document.createElement('canvas');canvas.width=256;canvas.height=384;
   const ctx=canvas.getContext('2d');ctx.translate(0,384);ctx.scale(1,-1);ctx.drawImage(image,0,0,256,384);
   ctx.setTransform(1,0,0,1,0,0);ctx.globalCompositeOperation='destination-in';
   const fade=ctx.createLinearGradient(0,0,0,384);fade.addColorStop(0,'rgba(255,255,255,.23)');fade.addColorStop(.48,'rgba(255,255,255,0)');fade.addColorStop(1,'rgba(255,255,255,0)');
   ctx.fillStyle=fade;ctx.fillRect(0,0,256,384);
   setReflection(new THREE.CanvasTexture(canvas));
  }
  texturesPending++;
  const texture=loader.load(item.image,loaded=>{
   if(!mesh.userData.disposed){sourceImage=loaded.image;if(!useBaked)mirrorCover(sourceImage);}
   texturesPending--;wake();
  },undefined,()=>{texturesPending--;signal('textureerror');wake();});
  texture.colorSpace=THREE.SRGBColorSpace;texture.anisotropy=Math.min(4,renderer.capabilities.getMaxAnisotropy());
  const face=new THREE.MeshStandardMaterial({map:texture,roughness:.58,metalness:.04});
  const edge=new THREE.MeshStandardMaterial({color:0x292d32,roughness:.42,metalness:.18});
  const mesh=new THREE.Mesh(new THREE.BoxGeometry(2,3,.12),[edge,edge,edge,edge,face,edge]);
  const outline=new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.BoxGeometry(2.025,3.025,.135)),new THREE.LineBasicMaterial({color:0xe5f5ff,transparent:true,opacity:.95}));
  mesh.add(outline);
  const reflectedMaterial=new THREE.MeshBasicMaterial({transparent:true,opacity:1,depthWrite:false,toneMapped:false});
  if(useBaked)reflectedMaterial.onBeforeCompile=shader=>{
   // The floor reflection can extend past the Recent viewport. Fade it in
   // screen space so the bottom edge stays soft at every cover angle and size.
   shader.uniforms.reflectionFadeHeight=reflectionFadeHeight;
   shader.fragmentShader='uniform float reflectionFadeHeight;\n'+shader.fragmentShader.replace(
    '#include <alphatest_fragment>',
    'diffuseColor.a *= smoothstep(0.025, 1.0, gl_FragCoord.y / reflectionFadeHeight);\n#include <alphatest_fragment>');
  };
  reflection=new THREE.Mesh(new THREE.PlaneGeometry(useBaked?2.12:2,3),reflectedMaterial);
  reflection.position.set(0,useBaked?-3.01:-3.05,.065);mesh.add(reflection);
  mesh.userData={outline,texture,reflection,wrapped:!!item.wrapped};mesh.rotation.x=0;
  if(useBaked){
   texturesPending++;
   loader.load(item.reflection,loaded=>{
    if(mesh.userData.disposed)loaded.dispose();
    else{setReflection(loaded);mesh.userData.baked=true;}
    texturesPending--;wake();
   },undefined,()=>{
    useBaked=false;
    if(!mesh.userData.disposed&&sourceImage)mirrorCover(sourceImage);
    texturesPending--;wake();
   });
  }
  // A narrow glossy case lip catches light without painting over the artwork.
  const lip=new THREE.Mesh(new THREE.BoxGeometry(.035,3,.14),new THREE.MeshStandardMaterial({color:0x858d99,roughness:.25,metalness:.4}));lip.position.x=-.985;mesh.add(lip);
  const shadowCanvas=document.createElement('canvas');shadowCanvas.width=128;shadowCanvas.height=64;
  const ctx=shadowCanvas.getContext('2d'),g=ctx.createRadialGradient(64,32,2,64,32,60);g.addColorStop(0,'rgba(0,0,0,.8)');g.addColorStop(1,'rgba(0,0,0,0)');ctx.fillStyle=g;ctx.fillRect(0,0,128,64);
  const shadow=new THREE.Mesh(new THREE.PlaneGeometry(2.9,1.3),new THREE.MeshBasicMaterial({map:new THREE.CanvasTexture(shadowCanvas),transparent:true,depthWrite:false}));
  shadow.rotation.x=-Math.PI/2;shadow.position.y=-1.59;mesh.add(shadow);
  return mesh;
 }
 function disposeCover(m){m.userData.disposed=true;m.traverse(o=>{o.geometry?.dispose();const mats=Array.isArray(o.material)?o.material:[o.material];mats.forEach(x=>{x?.map?.dispose();x?.dispose();});});}
 window.retroMedia={
  preview(opacity){renderer.domElement.style.opacity=opacity;},
  backdrop(data){
   // WinUI punches out the XAML behind WebView2. Paint the same viewport-
   // aligned glow here so the external surface has no rectangular boundary.
   const {width,height,x,y,image,background}=data;
   Object.assign(document.body.style,{backgroundColor:background,
    backgroundImage:`url("${image}")`,
    backgroundSize:`${width}px ${height}px`,backgroundPosition:`${-x}px ${-y}px`,backgroundRepeat:'no-repeat'});
  },
  resume(){
   if(dead||renderer.getContext().isContextLost())return false;
   paintReported=false;resize();wake();return true;
  },
  setItems(data,index){
   const priorIndex=new Map(items.map((item,i)=>[item.key??item.image,i]));
   const old=new Map(meshes.map((m,i)=>[items[i].key??items[i].image,m]));
   const next=Math.max(0,Math.min(index,data.length-1));
   const anchor=data[next]?.key??data[next]?.image;
   let anchorBefore=priorIndex.get(anchor);
   if(anchorBefore!==undefined)visual+=next-anchorBefore;
   else {visual=next;velocity=0;}
   items=data;selected=next;meshes.length=0;
   data.forEach((item,i)=>{
    const id=item.key??item.image;let m=old.get(id);
    if(m)old.delete(id);
    else {m=makeCover(item);const t=target(i);m.position.set(t.x,t.y,t.z);m.rotation.y=t.ry;m.scale.setScalar(t.s);scene.add(m);}
    meshes.push(m);
   });
   old.forEach(m=>{scene.remove(m);disposeCover(m);});resize();
  },
  select(index){selected=Math.max(0,Math.min(index,items.length-1));wake();},
  focus(value){focused=value;wake();},
  dispose(){dead=true;cancelAnimationFrame(frame);meshes.forEach(disposeCover);renderer.dispose();}
 };
 function choose(n){if(n<0||n>=items.length)return;selected=n;wake();signal('select',n);}
 let downX=0,downY=0;
 renderer.domElement.addEventListener('pointerdown',e=>{downX=e.clientX;downY=e.clientY;});
 renderer.domElement.addEventListener('pointerup',e=>{
  const dx=e.clientX-downX,dy=e.clientY-downY;if(Math.abs(dy)>Math.abs(dx)&&Math.abs(dy)>15)return;
  if(Math.abs(dx)>35){choose(selected+(dx<0?1:-1));return;}
  pointer.set(e.clientX/innerWidth*2-1,-e.clientY/innerHeight*2+1);ray.setFromCamera(pointer,camera);
  const hit=ray.intersectObjects(meshes,false)[0];if(!hit)return;const n=meshes.indexOf(hit.object);
  if(n===selected)signal('open',n);else choose(n);
 });
 document.addEventListener('keydown',e=>{if(e.key==='ArrowRight')choose(selected+1);if(e.key==='ArrowLeft')choose(selected-1);if(e.key==='Enter')signal('open',selected);});
 renderer.domElement.addEventListener('webglcontextlost',e=>{e.preventDefault();signal('unsupported');});
 document.addEventListener('visibilitychange',()=>{if(document.hidden){cancelAnimationFrame(frame);frame=0;}else wake();});
  window.addEventListener('pagehide',()=>window.retroMedia.dispose());
 window.addEventListener('resize',resize);resize();signal('ready');
})();
