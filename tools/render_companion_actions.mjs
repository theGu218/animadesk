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

// 双眼分别追随视线。眼睑沿原画的睫毛弧线滑下，眼角不动。
function expression(src,computer,look,blink){
  const p=Buffer.from(src.pixels), {w}=src;
  const lids=computer?[[413,570,520,541,590,515],[653,763,540,504,578,696]]
    :[[385,515,523,537,585,470],[605,738,530,516,580,655]];
  for(const [x1,x2,y1,y2,bottom,cx] of lids)for(let x=x1;x<x2;x++){
    const u=(x-x1)/(x2-x1), edge=sin(PI*u);
    const upper=lerp(y1,y2,u)-5*edge, lower=bottom-19*(1-edge);
    const lid=lerp(upper,lower-10,blink*ease(edge,0,.53));
    for(let y=floor(upper-9);y<bottom+8;y++){
      const i=4*(y*w+x), iw=ease(edge,0,.55)*ease(y,bottom+7,lower-2);
      const shift=round(look*9*ease(Math.abs(x-cx),53,25)*ease(y,upper+12,upper+24)*iw);
      for(let c=0;c<3;c++){
        const val=src.pixels[i+c-4*shift];
        if(blink<=0){p[i+c]=val;continue;}
        const face=[253,241,236][c];
        const line=lerp(7,3.5,blink)*edge;
        const old=lerp(val,face,blink*ease(y,upper-8,upper+1)*iw);
        const faded=lerp(old,face,ease(y,lid+4,lid-2)*ease(y,upper-8,upper-1)*iw);
        const ink=ease(Math.abs(y-lid),line+2,max(.1,line-1))*ease(edge,.05,.38);
        p[i+c]=round(lerp(faded,[56,47,63][c],ink));
      }
    }
  }
  return {...src,pixels:p};
}

// 用轮廓拆开道具及被遮挡的衣袖。升降和转动时露出的部分取自同一坐姿的空手底图。
function separate(source,back,outline){
  const {w,h}=source;
  const plate={w,h,pixels:Buffer.from(source.pixels)};
  const prop={w,h,pixels:Buffer.alloc(source.pixels.length)};
  for(let y=0;y<h;y++){
    const edges=[];
    let a=outline.at(-1);
    for(const b of outline){
      if((a[1]>y)!==(b[1]>y))edges.push(round(lerp(a[0],b[0],(y-a[1])/(b[1]-a[1]))));
      a=b;
    }
    edges.sort((a,b)=>a-b);
    for(let k=0;k<edges.length;k+=2){
      const i=4*(y*w+edges[k]),j=4*(y*w+edges[k+1]+1);
      source.pixels.copy(prop.pixels,i,i,j);
      back.pixels.copy(plate.pixels,i,i,j);
    }
  }
  return [plate,prop];
}
const bookEdge=[[357,712],[381,705],[399,685],[459,686],[510,697],[543,710],[561,729],
  [587,705],[634,690],[671,683],[725,685],[752,706],[775,712],[751,800],[771,813],
  [767,850],[752,860],[719,857],[634,882],[581,905],[546,905],[398,861],[367,849],[362,824],[381,797]];
const lidEdge=[[635,952],[670,859],[693,806],[708,792],[740,787],[853,769],[878,768],
  [891,777],[890,792],[850,902],[839,915],[813,921],[651,955]];

// 翻页时纸张绕书脊转动。远侧纸边先抬起，随后弯曲落回封面内侧。
function leaf(tex,t) {
  if(!(t>0&&t<1))return;
  const a=PI*ease(t,0,1), {pixels:p,w}=tex;
  const top=x=>757-69*(1-(1-Math.abs(x-562)/168)**3);
  for(let x=368;x<765;x++){
    const side=x<562?-1:1;
    const offset=(x-562)/165;
    const bend=sin(a)*(.13-.21*Math.abs(offset));
    const span=cos(a)+bend;
    if(side*span<=0||Math.abs(offset)>Math.abs(span))continue;
    const u=clamp(offset/span), arc=sin(a)*u;
    const y0=top(562+165*u)-50*arc-11*sin(PI*u)*sin(a);
    const y1=top(x)+7;
    for(let y=round(y0);y<y1;y++){
      const i=4*(y*w+x);
      const border=y-y0<3||u>.98,shade=12*arc+15*ease(y,y0,y1);
      p[i+3]=255;
      mix(p,i,border?[165,140,143]:[255-shade,248-shade,233-shade]);
    }
  }
}
function studyFrames(){
  const seat=read('seat-source',1205,1306);
  const reader=read('设计稿-捧书阅读',1205,1306);
  const coder=read('设计稿-敲代码',1205,1306);
  const [beforeBook,book]=separate(reader,seat,bookEdge);
  const [beforeLid,lid]=separate(coder,seat,lidEdge);
  const atRest=(x,y)=>[25+x*.282,42+y*.282];
  const base=skin(empty(),seat,atRest);
  function render(computer, {opening=1,look=0,blink=0,turn=0,kick=0,tilt=0,tap=0,nod=0}={}){
    const closed=1-opening;
    const art=computer?beforeLid:beforeBook;
    const body=expression(art,computer,look,blink);
    const lift=sin(PI*turn),delay=sin(PI*2*turn);
    const scene=skin(empty(),body,(x,y)=>{
      const head=ease(y,774,597);
      const [u,v]=swivel(x,y,565,649,.056*tilt*head);
      const ankle=ease(y,1120,1260)*ease(Math.abs(x-579),120,85);
      const side=x<573?-1:1;
      const swing=kick*ankle;
      const sleeve=zone(x,y,x<561?375:748,824,93,124);
      const left=zone(x,y,592,872,85,69),right=zone(x,y,662,864,42,68);
      const strike=computer?max(tap,0)*left+max(-tap,0)*right:0;
      const shoulder=computer?0:closed*sleeve;
      const dy=8*nod*head-7*closed*head-18*max(0,side*swing)+15*strike+74*shoulder;
      return atRest(u+16*swing+5*strike-28*side*shoulder,v+dy);
    },7);
    if(computer){
      // 盖板以最下方的斜轴为铰链，沿深度方向旋转。底座在膝盖上保持固定。
      const angle=closed*1.55;
      skin(scene,lid,(x,y)=>{
        const h=953-.198*(x-640)-y;
        const depth=h*sin(angle);
        return atRest(x-1.28*depth,y+h*(1-cos(angle))-.425*depth);
      },6);
    }else{
      const held=turn?{...book,pixels:Buffer.from(book.pixels)}:book;
      leaf(held,turn);
      // 两手各握一侧封面。书签的自由端稍晚于书页回摆。
      skin(scene,held,(x,y)=>{
        const mark=ease(y,760,831)*ease(Math.abs(x-595),20,9);
        const side=x<560?-1:1;
        const grip=zone(x,y,x<560?396:732,827,61,55);
        const fore=zone(x,y,742,810,126,122)*lift;
        const fold=side*closed*66*ease(Math.abs(x-561),0,147);
        return atRest(x-fold+13*delay*mark-10*fore+grip*3*side*closed,
          900+(y-900)*(1-.19*closed)+48*closed-10*fore-7*lift*mark);
      },5);
    }
    return scene;
  }
  // 从裙边收回双手，纸页和合起的电脑先以侧边朝向观众，再转到膝盖上。
  // 收尾沿相同的关节轨迹反向播放，书和电脑各自保持不同的厚度和握持位置。
  const reach=(computer,i)=>{
    const t=ease(i,0,8), gather=ease(i,0,6), lift=ease(i,3,9);
    const surface=skin(empty(),seat,(x,y)=>{
      const wrist=zone(x,y,x<565?348:808,936,232,235);
      const head=ease(y,757,609);
      const sign=x<565?1:-1;
      // 手指随道具上抬，伸到封面和盖板后面，避免和握持姿势的指尖重叠。
      const follow=ease(i,4,8);
      const inward=computer?109+(sign>0?63:0)*follow:92+35*follow;
      return atRest(x+sign*inward*gather*wrist,
        y-(9+55*follow)*gather*wrist+5*t*head);
    },7);
    if(i<3)return surface;
    const plate=computer?lid:book;
    const rise=computer?56:54;
    const bend=1-lift;
    skin(surface,plate,(x,y)=>{
      if(computer){
        const h=953-.198*(x-640)-y;
        const u=x-1.28*h, v=y+h-.425*h;
        return atRest(u-104*bend,913+(v-913)*(.24+.76*lift)+rise*bend);
      }
      const side=x<560?-1:1;
      const u=x-side*66*ease(Math.abs(x-561),0,147);
      return atRest(u,948+(y-900)*(.12+.69*lift)+rise*bend);
    },5);
    return surface;
  };
  const enter=computer=>[base,...sequence(8,i=>reach(computer,i+1)),
    ...sequence(11,i=>render(computer,{opening:ease(i,0,10),look:.3*i/10,blink:clamp(1-Math.abs(i-2)/2)}))];
  const reading=[...enter(false),
    ...sequence(15,i=>render(false,{look:i/7-1,kick:.86*sin(2*PI*i/14),nod:.65*sin(PI*i/14)})),
    ...[.32,.76,1,.64,.18].map(blink=>render(false,{blink})),
    ...sequence(16,i=>render(false,{turn:(i+1)/17,look:cos(PI*(i+1)/17),nod:-.85*sin(PI*i/15)}))];
  sheet('reading',8,reading);
  const typing=[...enter(true),
    ...sequence(20,i=>render(true,{tap:sin(i*PI/2),look:.6*sin(i*.32),nod:.32*sin(i*.62)})),
    ...sequence(12,i=>render(true,{tilt:sin(PI*i/11),look:-.65*sin(PI*i/11),
      blink:clamp(1-Math.abs(i-6)/2)})),
    ...sequence(8,i=>render(true,{nod:1.45*sin(PI*i/7),tap:clamp(1-Math.abs(i-2)/2)})),
    ...[.32,.73,1,.5].map(blink=>render(true,{blink}))];
  sheet('coding',8,typing);
}

const target=process.argv[2];
if(!target||target==='sleep')sleepFrames();
if(!target||target==='study')studyFrames();
