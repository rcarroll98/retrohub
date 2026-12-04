/* Offline intro: the user-provided Helvetica Neue Light is used only during rendering. */
(async()=>{'use strict';
 const signal=action=>{location.href='retrohub-boot://'+action;};
 let renderer,frame=0,dead=false;
 try {
  renderer=new THREE.WebGLRenderer({alpha:false,antialias:false,powerPreference:'low-power'});
  renderer.setClearColor(0x000000);renderer.setPixelRatio(Math.min(devicePixelRatio||1,1.5));document.body.appendChild(renderer.domElement);
  const scene=new THREE.Scene(),camera=new THREE.PerspectiveCamera(38,1,.1,50);camera.position.z=11;
  const quality=window.RETRO_RENDER_SCALE||1,w=1440*quality,h=240*quality;
  const canvas=document.createElement('canvas');canvas.width=w;canvas.height=h;const ctx=canvas.getContext('2d');
  await document.fonts.load(`${200*quality}px RetroSubtitle`);
  ctx.fillStyle='white';ctx.font=`400 ${200*quality}px RetroSubtitle`;ctx.textAlign='center';ctx.textBaseline='middle';ctx.fillText('RetroHub',720*quality,128*quality);
  // A one-pixel inset gives the supplied Light face the finer PSP-like finish.
  // The solid finish and the particle targets share this exact glyph mask.
  const original=ctx.getImageData(0,0,w,h),thin=ctx.createImageData(w,h);
  for(let y=quality;y<h-quality;y++)for(let x=quality;x<w-quality;x++){
   const i=(y*w+x)*4;
   thin.data[i]=thin.data[i+1]=thin.data[i+2]=255;
   thin.data[i+3]=Math.min(original.data[i+3],original.data[i-quality*4+3],original.data[i+quality*4+3],original.data[i-w*quality*4+3],original.data[i+w*quality*4+3]);
  }
  ctx.putImageData(thin,0,0);
  const pixels=ctx.getImageData(0,0,w,h).data,targets=[],tints=[],whites=[];
  const randomCanvas=document.createElement('canvas');randomCanvas.width=w;randomCanvas.height=h;
  const randomCtx=randomCanvas.getContext('2d'),randomPixels=randomCtx.createImageData(w,h);
  function cellSeed(x,y){let n=Math.imul(x+1,374761393)^Math.imul(y+1,668265263);n=Math.imul(n^(n>>>13),1274126177);return (n^(n>>>16))>>>0;}
  for(let y=0;y<h;y++)for(let x=0;x<w;x++){
   const i=(y*w+x)*4,n=cellSeed(Math.floor(x/quality),Math.floor(y/quality));
   randomPixels.data[i]=n&255;randomPixels.data[i+1]=(n>>>8)&255;randomPixels.data[i+2]=(n>>>16)&255;randomPixels.data[i+3]=255;
   if(y%quality===0&&x%quality===0&&pixels[i+3]>128){targets.push((x-w/2)/(125*quality),(h/2-y)/(125*quality),0);tints.push((n&255)/255);whites.push(((n>>>16)&255)/255);}
  }
  randomCtx.putImageData(randomPixels,0,0);
  const count=targets.length/3,starts=new Float32Array(count*3),delays=new Float32Array(count),seeds=new Float32Array(count);
  // Independent scattered starting points avoid a shared ring or shell.
  // A loose velocity field supplies circulation without a radial boundary.
  const scattered=()=>Math.sqrt(-2*Math.log(Math.max(1e-8,Math.random())))*Math.cos(Math.random()*Math.PI*2);
  for(let i=0;i<count;i++){
   const x=scattered()*2.7,y=scattered()*1.8;
   starts[i*3]=x+.45*Math.sin(y*.8);starts[i*3+1]=y+.3*Math.sin(x*.7);
   starts[i*3+2]=(Math.random()-.5)*.5;
   delays[i]=Math.random()*.7;seeds[i]=Math.random();
  }
  const positions=new Float32Array(starts.length),velocities=new Float32Array(starts.length);
  let simulated=0;
  function resetPhysics(){positions.set(starts);velocities.fill(0);simulated=0;}
  resetPhysics();
  const smooth=(a,b,t)=>{const p=Math.max(0,Math.min(1,(t-a)/(b-a)));return p*p*(3-2*p);};
  function stepPhysics(t,dt){
   for(let i=0;i<count;i++){
    const j=i*3,age=t-delays[i]*.8;if(age<0)continue;
    const x=positions[j],y=positions[j+1],z=positions[j+2];
    const cx=Math.sin(t*.35)*.3,cy=Math.cos(t*.28)*.2,r=Math.hypot(x-cx,y-cy);
    const pull=smooth(.75+delays[i]*.45,1.6+delays[i]*.45,t),free=1-pull;
    const dx=targets[j]-x,dy=targets[j+1]-y;
    const spring=(18+72*pull)*pull,drag=1.2+17.8*pull,curl=28*pull*free;
    const omega=.45/(1+r*.12),flowX=-(y-cy)*omega,flowY=(x-cx)*omega;
    // Independent force vectors: drifting circulation, glyph attraction,
    // local curl and drag. No shared radius pushes particles into a circle.
    let ax=free*1.8*(flowX-velocities[j])+spring*dx-curl*dy-drag*velocities[j];
    let ay=free*1.8*(flowY-velocities[j+1])+spring*dy+curl*dx-drag*velocities[j+1];
    ax+=Math.sin(t*.9+seeds[i]*13)*.18*free;ay+=Math.cos(t*.7+seeds[i]*17)*.18*free;
    velocities[j]+=ax*dt;velocities[j+1]+=ay*dt;
    velocities[j+2]+=(-z*(4+86*pull)-drag*velocities[j+2])*dt;
    positions[j]+=velocities[j]*dt;positions[j+1]+=velocities[j+1]*dt;positions[j+2]+=velocities[j+2]*dt;
   }
  }
  const geometry=new THREE.BufferGeometry();geometry.setAttribute('position',new THREE.BufferAttribute(positions,3).setUsage(THREE.DynamicDrawUsage));geometry.setAttribute('delay',new THREE.Float32BufferAttribute(delays,1));geometry.setAttribute('seed',new THREE.Float32BufferAttribute(seeds,1));geometry.setAttribute('tintSeed',new THREE.Float32BufferAttribute(tints,1));geometry.setAttribute('whiteSeed',new THREE.Float32BufferAttribute(whites,1));
  const material=new THREE.ShaderMaterial({transparent:true,depthWrite:false,uniforms:{time:{value:0},pixelRatio:{value:Math.min(devicePixelRatio||1,1.5)*quality}},
   vertexShader:`attribute float delay;attribute float seed;attribute float tintSeed;attribute float whiteSeed;uniform float time;uniform float pixelRatio;varying float opacity;varying vec3 tint;void main(){vec4 mv=modelViewMatrix*vec4(position,1.);gl_Position=projectionMatrix*mv;gl_PointSize=(1.4+seed*.8)*pixelRatio;vec2 ndc=gl_Position.xy/gl_Position.w;float safe=(1.-smoothstep(.65,.82,abs(ndc.x)))*(1.-smoothstep(.55,.75,abs(ndc.y)));opacity=smoothstep(delay*1.4+.04,delay*1.4+.7+seed*.3,time)*(.5+seed*.5)*safe*(1.-smoothstep(3.35,3.95,time));vec3 rgb=tintSeed<.333?vec3(1.,.23,.28):tintSeed<.666?vec3(.2,1.,.36):vec3(.26,.42,1.);tint=mix(rgb,vec3(1.),smoothstep(3.4+whiteSeed*.7,3.65+whiteSeed*.7,time));}`,
   fragmentShader:`varying float opacity;varying vec3 tint;void main(){gl_FragColor=vec4(tint,opacity);}`});
  const cloud=new THREE.Points(geometry,material);scene.add(cloud);
  // The same glyph mask becomes solid as the swarm settles, filling every
  // stroke without changing the silhouette or leaving a dotted interior.
  const textTexture=new THREE.CanvasTexture(canvas);textTexture.colorSpace=THREE.SRGBColorSpace;
  const randomTexture=new THREE.CanvasTexture(randomCanvas);randomTexture.minFilter=THREE.NearestFilter;randomTexture.magFilter=THREE.NearestFilter;
  const textMaterial=new THREE.ShaderMaterial({transparent:true,depthWrite:false,uniforms:{mask:{value:textTexture},randomMap:{value:randomTexture},time:{value:0},fill:{value:0}},
   vertexShader:`varying vec2 tex;void main(){tex=uv;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}`,
   fragmentShader:`uniform sampler2D mask;uniform sampler2D randomMap;uniform float time;uniform float fill;varying vec2 tex;void main(){vec4 glyph=texture2D(mask,tex);vec3 seed=texture2D(randomMap,tex).rgb;vec3 rgb=seed.r<.333?vec3(1.,.23,.28):seed.r<.666?vec3(.2,1.,.36):vec3(.26,.42,1.);float white=smoothstep(3.4+seed.b*.7,3.65+seed.b*.7,time);gl_FragColor=vec4(mix(rgb,vec3(1.),white),glyph.a*fill);}`});
  const textGeometry=new THREE.PlaneGeometry(1440/125,240/125);
  const lettering=new THREE.Mesh(textGeometry,textMaterial);lettering.position.z=.01;scene.add(lettering);let start=0;
  function resize(){renderer.setSize(innerWidth,innerHeight);camera.aspect=innerWidth/innerHeight;camera.position.z=camera.aspect<1.8?12.8:10.7;camera.updateProjectionMatrix();}resize();window.addEventListener('resize',resize);
  function renderAt(t){const motion=t*.7;if(motion<simulated)resetPhysics();while(simulated+1/240<=motion+1e-8){simulated+=1/240;stepPhysics(simulated,1/240);}geometry.attributes.position.needsUpdate=true;textMaterial.uniforms.fill.value=THREE.MathUtils.smoothstep(t,3.35,3.9);textMaterial.uniforms.time.value=t;material.uniforms.time.value=t;const pulse=t<4.45?0:t<4.7?THREE.MathUtils.smoothstep(t,4.45,4.7):1-THREE.MathUtils.smoothstep(t,4.7,4.98);lettering.scale.setScalar(1+.04*pulse);renderer.render(scene,camera);}
  function draw(now){if(dead)return;if(!start)start=now;const t=(now-start)/1000;renderAt(t);if(t<5)frame=requestAnimationFrame(draw);else signal('done');}
  if(!window.RETRO_RENDER){frame=requestAnimationFrame(draw);signal('ready');}
  window.retroBoot={renderAt,physicsStats(){let maxError=0;for(let i=0;i<count;i++){const j=i*3;maxError=Math.max(maxError,Math.hypot(positions[j]-targets[j],positions[j+1]-targets[j+1],positions[j+2]-targets[j+2]));}return {count,maxError,finite:positions.every(Number.isFinite)};},dispose(){dead=true;cancelAnimationFrame(frame);geometry.dispose();material.dispose();textGeometry.dispose();textMaterial.dispose();textTexture.dispose();randomTexture.dispose();renderer.dispose();}};
  renderer.domElement.addEventListener('pointerup',()=>signal('skip'));
  renderer.domElement.addEventListener('webglcontextlost',()=>signal('done'));
 }catch(e){signal('done');}
})();
