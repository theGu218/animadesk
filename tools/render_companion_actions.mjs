// 在仓库根目录运行 node tools/render_companion_actions.mjs [sleep|study]。
// 输入和输出均为角色私有 PNG。仅制作图集时需要 FFmpeg，WPF 运行时只读图集。
import { execFileSync } from 'node:child_process';
const root = 'characters/gpt-dragon/animations/';
const ff = process.env.FFMPEG || 'ffmpeg';
const { PI, sin, cos, floor, round, min, max } = Math;
const W = 384, H = 416, stride = 2 * W;
function media(args, input) {
  return execFileSync(ff, ['-v', 'error', ...args], {input, maxBuffer: 150 * 1024 * 1024});
}
function read(file, w, h, filter = 'null') {
  const pixels = media(['-i', root + file + '.png', '-vf', filter, '-pix_fmt', 'rgba', '-f', 'rawvideo', '-']);
  if (pixels.length !== w*h*4) throw Error(file + ' 母版尺寸改变，需要重新绑定关节');
  return {pixels, w, h};
}
const clamp = x => max(0, min(x, 1));
const ease = (v,a,b) => { const u = clamp((v-a)/(b-a)); return u*u*(3-2*u); };
const lerp = (a,b,t) => a+(b-a)*t;
const zone = (x,y,cx,cy,w,h) => ease(((x-cx)/w)**2 + ((y-cy)/h)**2, 1,.08);
const empty = () => Buffer.alloc(4*stride*H*2);
function sheet(name, columns, frames) {
  const rows = frames.length / columns;
  if (!Number.isInteger(rows)) throw Error(name + ' 行列不匹配');
  const input = Buffer.concat(frames);
  if (input.length !== 16*W*H*frames.length) throw Error('帧尺寸异常');
  media(['-y','-f','rawvideo','-pix_fmt','rgba','-video_size','768x832','-i','-',
    '-vf','scale=384:416:flags=lanczos,format=rgba,tile='+columns+'x'+rows,
    '-frames:v','1',root+name+'.png'],input);
  console.log(name, frames.length, '帧');
}

// 关节带动局部网格，按预乘透明度采样原画。所有姿势共用同一个底部锚点。
function triangle(dst, src, a,b,c) {
  const {pixels:p,w}=src;
  const ax=a[0],ay=a[1],bx=b[0]-ax,by=b[1]-ay,cx=c[0]-ax,cy=c[1]-ay;
  const d=bx*cy-by*cx;
  if (Math.abs(d)<.0001) return;
  const x0=max(0,Math.ceil(min(ax,b[0],c[0]))),x1=min(stride-1,floor(max(ax,b[0],c[0])));
  const y0=max(0,Math.ceil(min(ay,b[1],c[1]))),y1=min(H*2-1,floor(max(ay,b[1],c[1])));
  for(let y=y0;y<=y1;y++) for(let x=x0;x<=x1;x++){
    const u=((x-ax)*cy-(y-ay)*cx)/d, v=(bx*(y-ay)-by*(x-ax))/d;
    if(u< -1e-7||v< -1e-7||u+v>1.0000001)continue;
    const s=a[2]+u*(b[2]-a[2])+v*(c[2]-a[2]), t=a[3]+u*(b[3]-a[3])+v*(c[3]-a[3]);
    const ix=floor(s),iy=floor(t),fx=s-ix,fy=t-iy;
    if(ix<0||ix>=w-1||iy<0||iy>=src.h-1)continue;
    const i=4*(iy*w+ix),j=i+4*w,r=4*(y*stride+x);
    const l=p[i+3]*(1-fx)*(1-fy),m=p[i+7]*fx*(1-fy),n=p[j+3]*(1-fx)*fy,o=p[j+7]*fx*fy;
    const alpha=l+m+n+o;
    if(alpha<3) continue;
    for(let k=0;k<3;k++)dst[r+k]=round((l*p[i+k]+m*p[i+4+k]+n*p[j+k]+o*p[j+4+k])/alpha);
    dst[r+3]=round(alpha);
  }
}
function skin(dst,tex,pose,step=10) {
  let last=[];
  for(let y=0;y<tex.h+step;y+=step){
    const row=[];
    for(let x=0;x<tex.w+step;x+=step){
      const [dx,dy]=pose(x,y);
      const vertex=[dx*2,dy*2,x,y], i=row.length;
      if(i&&last.length){
        triangle(dst,tex,last[i-1],last[i],vertex);
        triangle(dst,tex,last[i-1],vertex,row[i-1]);
      }
      row.push(vertex);
    }
    last=row;
  }
  return dst;
}
function mix(p,i,c,opacity=1){
  for(let j=0;j<3;j++)p[i+j]=round(lerp(p[i+j],c[j],opacity));
}
function swivel(x,y,cx,cy,angle) {
  return [cx+(x-cx)*cos(angle)-(y-cy)*sin(angle),cy+(y-cy)*cos(angle)+(x-cx)*sin(angle)];
}
const sequence=(count,render)=>Array.from({length:count},(_,i)=>render(i));

// 抬眼时，沿睡姿原有的睫毛方向张开一条月牙形眼缝，保留原画外眼角。
function openEyes(tex,amount) {
  if(!amount)return tex;
  const p=Buffer.from(tex.pixels);
  for(const [cx,cy,slant] of [[455,655,-.31],[656,587,-.34]]){
    for(let x=cx-48;x<=cx+48;x++){
      const u=(x-cx)/48, curve=1-u*u;
      const y0=cy+(x-cx)*slant;
      const upper=y0-amount*34*curve, lower=y0+7*curve;
      for(let y=floor(upper)-5;y<lower;y++){
        const i=4*(y*tex.w+x);
        const depth=clamp((y-upper)/32);
        const col=Math.abs(u)<.76 ? [128+57*depth,120+57*depth,168+50*depth] : [249,242,245];
        if(Math.hypot(u*48+14,y-upper-12)<3.5)col.fill(252);
        mix(p,i,y<upper+5 ? [64,53,68] : col,ease(amount,0,.28)*ease(curve,0,.33)*ease(y,upper-5,upper-1));
      }
    }
  }
  return {...tex,pixels:p};
}
function sleepFrames(){
  const rest=read('设计稿-蜷尾睡觉',1536,1024);
  const poses=sequence(4,i=>read('蜷尾过渡原画',627,627,'crop=627:627:'+627*(i%2)+':'+627*floor(i/2)));
  const seat=read('seat-source',1205,1306);
  // 高度、头颈中心和铰接角度按每个手绘关键姿势单独标定。
  const pivots=[[609,321,332, .08],[605,303,341,.15],[559,290,394,.11],[553,242,429,.06]];
  function curl(k,u) {
    const [foot,cx,cy,arc]=pivots[k], s=[.566,.57,.581,.592][k];
    return skin(empty(),poses[k],(x,y)=>{
      const upper=ease(y,foot,cy-25);
      const [X,Y]=swivel(x,y,cx,cy, -arc*(u-.5)*upper);
      const follow=zone(x,y,cx,cy+122,225,115);
      return [192+(X-314-(u-.5)*(upper*27+follow*21))*s,
              403+(Y-foot+(u-.5)*(upper*30+follow*9))*s];
    },7);
  }
  function nap(breath,ear=0,lift=0,eyes=0) {
    return skin(empty(),openEyes(rest,eyes),(x,y)=>{
      const shoulder=zone(x,y,716,690,505,291);
      const cheek=zone(x,y,457,731,330,174);
      const hair=zone(x,y,150,669,240,316);
      const head=ease(y,767,562)*ease(x,1022,746);
      const wing=zone(x,y,1102,482,252,223);
      const [u,v]=swivel(x,y,825,500,-.16*ear*zone(x,y,829,471,98,93));
      const [xx,yy]=swivel(u,v,735,735,.088*lift*head);
      const pulse=(8*head+15*shoulder+21*wing)*(1-.87*cheek);
      return [192+(xx-768+(hair*10+wing*9)*breath-8*head*lift)*.245,
        403+(yy-1000-pulse*breath-56*lift*head-23*lift*shoulder)*.245];
    });
  }
  // 24 个基础呼吸帧，耳尖轻动只替换第三轮的局部帧。
  const inhale=i=>.5-.5*cos(2*PI*i/24);
  sheet('nap',6,[...sequence(24,i=>nap(inhale(i))),
    ...[.42,1,.35,-.28,.32,.09].map((e,i)=>nap(inhale(i+9),e))]);
  const sit=sequence(4,i=>skin(empty(),seat,(x,y)=>[25+x*.282,403+(y-1288)*(.28-.007*i)]));
  const down=sequence(16,i=>curl(floor(i/4),i%4/3));
  const up=sequence(10,i=>nap(0,0,ease(i,2,9),ease(i,0,4)*ease(i,10,6)));
  sheet('curl',6,[...sit,...down,...up]);
}

const target=process.argv[2];
if(!target||target==='sleep')sleepFrames();
