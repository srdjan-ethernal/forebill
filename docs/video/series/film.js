// Draws one film. window.load(film) gets the scenes with their times, window.frame(t) returns a JPEG, or '' when nothing moved since the last frame.
const cv=document.getElementById('c'),X=cv.getContext('2d');
const DESK='#1d5a3f',DEEP='#164731',INK='#14201a',SOFT='#5b6b62',PALE='#d5eadf',STRIPE='#cfe8d8',RULE='#bcd6c6',GREEN='#17694a',MINT='#9fd0b5',RED='#c3311b',HOT='#ffb3a1';
const cl=x=>Math.max(0,Math.min(1,x)),ease=x=>{x=cl(x);return x*x*(3-2*x)},mix=(a,b,p)=>a+(b-a)*p;
let F,t=0,sig=[],last='';const pr=x=>{const v=Math.round(ease(x)*500)/500;sig.push(v);return v};
const font=(s,f='Sans',w=400)=>`${w} ${s}px ${f}`,wide=(s,f)=>{X.font=f;return X.measureText(s).width};
const txt=(s,x,y,f,c=INK,a='left')=>{X.font=f;X.fillStyle=c;X.textAlign=a;X.fillText(s,x,y)};
const box=(x,y,w,h,c)=>{X.fillStyle=c;X.fillRect(x,y,w,h)},alpha=(a,f)=>{if(a<=.003)return;const p=X.globalAlpha;X.globalAlpha=p*a;f();X.globalAlpha=p};
const logo=(x,y,k,hole=DESK)=>{X.save();X.translate(x,y);X.scale(k,k);X.fillStyle='#fff';X.fill(new Path2D('M5 2h22v28l-3.7-2.6L19.7 30 16 27.4 12.3 30l-3.6-2.6L5 30z'));box(10,8.7,12,2.6,hole);box(10,13.7,12,2.6,hole);box(10,18.7,6,2.6,RED);X.restore()};
const wrap=(s,f,w)=>{const o=[''];for(const q of s.split(' ')){const n=(o.at(-1)+' '+q).trim();if(o.at(-1)&&wide(n,f)>w)o.push(q);else o[o.length-1]=n}return o};
const TOP=150,LOW=895,L=110,WD=1700;
function strip(cmd,p){box(L,TOP,WD,72,DEEP);const d=/^(forebill|claude) /.test(cmd)?'$ ':'';const n=Math.round(cl(p)*cmd.length);sig.push(n);let s=36;while(wide(d+cmd,font(s,'Mono',600))>WD-70)s--;txt(d+cmd.slice(0,n)+(cl(p)<1?'▌':''),L+34,TOP+49,font(s,'Mono',600),'#fff')}
function holes(y,h){X.fillStyle=DESK;for(let i=y+22;i<y+h-8;i+=44)for(const a of[L+22,L+WD-22]){X.beginPath();X.arc(a,i,7.5,0,7);X.fill()}}
/** A table or a piece of code. s.rows = [text, highlighted, kind]; the size of the letters follows the longest line. */
function rows(s,first){
  const y0=TOP+(s.cmd?72:0),room=LOW-y0-56,code=s.v=='code',long=Math.max(...s.rows.map(r=>r[0].length));let z=Math.min(46,(WD-150)/long/.6,room/s.rows.length/1.38);const lh=Math.min(room/s.rows.length,z*1.75),h=s.rows.length*lh+56,any=s.rows.some(r=>r[1]);F.min=Math.min(F.min??99,z);
  const start=s.cmd?.75:.15,shown=first?pr((t-s.s-start)/Math.min(1.6,.35+s.rows.length*.09)):1,hp=any?pr((t-s.s-(first?start+1:.05))/.35):0;
  X.save();X.beginPath();X.rect(0,y0,1920,h*shown+1);X.clip();box(L,y0,WD,h,code?DEEP:'#fff');if(!code)holes(y0,h);
  s.rows.forEach(([l,on,kind],i)=>{const y=y0+28+i*lh;const lens=l[0]=='§',str=lens?l.slice(1):l;
    if(on)alpha(hp,()=>box(L+48,y,WD-96,lh,code?'#2b7553':STRIPE));
    let c=code?PALE:INK;if(kind=='add')c='#fff';if(kind=='del')c=HOT;if(lens)c=MINT;if(kind=='bad')c=RED;
    alpha(any&&!on?1-.5*hp:1,()=>txt(str,L+72,y+lh/2+z*.33,font(lens?z*.86:z,'Mono',(on&&hp>.5)||kind=='add'||kind=='bad'?600:400),c))});
  X.restore();
}
const pics={};
function picture(s,first,prev){const im=pics[s.img],y0=TOP+(s.cmd?72:0),h=LOW-y0,p=first?pr((t-s.s-.5)/.5):1,m=prev?pr((t-s.s)/.9):1,a=prev?s.at.map((v,i)=>mix(prev.at[i],v,m)):s.at,sw=im.width*a[2],sh=Math.min(sw*h/WD,im.height),sy=Math.min(a[1]*im.height,im.height-sh);
  alpha(p,()=>{box(L,y0,WD,h,'#fff');X.drawImage(im,a[0]*im.width,sy,sw,sh,L,y0,WD,sh*WD/sw)})}
function big(s){const n=s.lines.length,z=Math.min(n>3?104:130,...s.lines.map(l=>1660/wide(l,font(1,'Cond',600)))),lh=z*1.32,y=525-(n*lh)/2;s.lines.forEach((l,i)=>{const p=pr((t-s.s-.1-i*.28)/.45);alpha(p,()=>txt(l,L,y+lh*(i+.78)+(1-p)*16,font(z,'Cond',600),i&&n==2?PALE:'#fff'))})}
function open(s){const p=pr((t-.15)/.5);logo(L,150,3.2);txt('Forebill',L+118,222,font(70,'Cond',600),PALE);const f=font(F.title.length>26?132:150,'Cond',600);alpha(p,()=>wrap(F.title,f,1660).forEach((l,i)=>txt(l,L,470+i*160+(1-p)*18,f,'#fff')))}
function end(s){logo(L,235,8,DESK);txt('Forebill',400,425,font(200,'Cond',600),'#fff');const p=pr((t-s.s-.6)/.5),q=pr((t-s.s-1.1)/.5),f=font(68,'Cond',600);alpha(p,()=>wrap(F.end,f,1640).forEach((l,i)=>txt(l,L,630+i*84,f,'#fff')));alpha(q,()=>txt(F.url,L,790,font(48,'Mono'),PALE))}
function caption(s){if(t>s.e+.3)return;sig.push('c'+s.k);const f=font(42,'Sans',600),l=wrap(s.say,f,1660),h=l.length*56+28,y=1056-h;box(0,y-8,1920,1080,DEEP);l.forEach((q,i)=>txt(q,960,y+46+i*56,f,'#fff','center'))}
const same=(a,b)=>a&&b&&a.v==b.v&&a.v!='big'&&(a.v=='img'?a.img==b.img:a.src==b.src);
function scene(i){const s=F.scenes[i],b=F.scenes[i-1],go=same(b,s);if(s.v=='open')return open(s);if(s.v=='end')return end(s);
  logo(L,52,1.7);txt(F.title,L+70,98,font(48,'Cond',600),PALE);
  if(s.v=='big')return big(s);if(s.cmd)strip(s.cmd,go?1:(t-s.s-.1)/.55);s.v=='img'?picture(s,!go,go?b:null):rows(s,!go)}
function draw(x){t=x;sig=[];X.globalAlpha=1;X.textBaseline='alphabetic';box(0,0,1920,1080,DESK);let i=F.scenes.findLastIndex(s=>t>=s.s-.2);if(i<0)i=0;sig.push(i);const s=F.scenes[i],n=F.scenes[i+1];
  const out=n&&!same(s,n)?pr((n.s-.2-t)/.22):1,into=i&&!same(F.scenes[i-1],s)?pr((t-s.s+.2)/.22):1;alpha(Math.min(out,into),()=>scene(i));caption(s);const a=Math.max(1-pr(t/.35),pr((t-F.total+.5)/.5));alpha(a,()=>box(0,0,1920,1080,DESK))}
window.load=async f=>{F=f;last='';for(const s of f.scenes)if(s.v=='img'&&!pics[s.img]){const m=new Image();m.src=f.img+'/'+s.img+'.png';await m.decode();pics[s.img]=m}};
window.frame=(x,q=.95)=>{draw(x);const k=sig.join();if(k==last)return '';last=k;return cv.toDataURL('image/jpeg',q).slice(23)};window.least=()=>F.min;
document.fonts.ready.then(()=>Promise.all(['400 9px Sans','600 9px Sans','600 9px Cond','400 9px Mono','600 9px Mono'].map(f=>document.fonts.load(f)))).then(()=>{window.ready=1});
