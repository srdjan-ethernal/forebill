// All amounts come from samples/shop, priced by Forebill with AWS list prices of 25 December 2026.
const X=document.getElementById('c').getContext('2d');
const DESK='#1d5a3f',DEEP='#164731',INK='#14201a',SOFT='#4a5a51',PALE='#d5eadf',STRIPE='#e0f1e5',RULE='#bcd6c6',GREEN='#17694a',MAYBE='#9fd0b5',RED='#c3311b',HOT='#ff9d86';
const cl=(x,a=0,b=1)=>Math.max(a,Math.min(b,x)),ease=x=>{x=cl(x);return x*x*(3-2*x)},mix=(a,b,p)=>a+(b-a)*p;
let t=0;const on=(k,o=0,d=.5)=>ease((t-T[k].s-o)/d),len=k=>T[k].e-T[k].s;
const alpha=(a,f)=>{if(a<=.003)return;const p=X.globalAlpha;X.globalAlpha=p*a;f();X.globalAlpha=p};
const font=(size,o)=>`${o.w||400} ${size}px ${o.f||'Sans'}`;
function txt(s,x,y,size,o={}){X.font=font(size,o);X.fillStyle=o.c||INK;X.textAlign=o.a||'left';X.fillText(s,x,y);return X.measureText(s).width}
const wide=(s,size,o={})=>{X.font=font(size,o);return X.measureText(s).width};
const box=(x,y,w,h,c)=>{X.fillStyle=c;X.fillRect(x,y,w,h)};
const M={f:'Mono'},MB={f:'Mono',w:600},C={f:'Cond',w:600};
const scene=(a,b,f)=>{const A=T[a].s-.35,B=b?T[b].s-.4:1e9;if(t>A&&t<B+.45)alpha(ease((t-A)/.45)*(1-ease((t-B)/.4)),f)};
const show=(k,o,f)=>alpha(on(k,o),()=>{X.save();X.translate(0,(1-on(k,o))*18);f();X.restore()});
/** Continuous paper with the holes for the printer. */
function paper(x,y,w,h){box(x,y,w,h,'#fff');X.fillStyle=DESK;for(let i=y+22;i<y+h-10;i+=44)for(const a of[x+24,x+w-24]){X.beginPath();X.arc(a,i,8,0,7);X.fill()}X.strokeStyle=RULE;X.lineWidth=2;X.setLineDash([6,6]);X.beginPath();for(const a of[x+48,x+w-48]){X.moveTo(a,y);X.lineTo(a,y+h)}X.stroke();X.setLineDash([])}
function head(lines,k,o=0,c='#fff'){lines.forEach((s,i)=>show(k,o+i*.25,()=>txt(s,110,300+i*92,84,{...C,c})))}
const code=(x,y,rows,size=40)=>rows.forEach(([s,c],i)=>{if(s)txt(s,x,y+i*size*1.6,size,{...M,c:c||PALE})});

const ROWS=[['aws_db_instance.orders','$364.32',364,364,375],['aws_autoscaling_group.web','$273.27',182,273,729],['aws_elasticache…sessions','$271.56',272,272,272],['aws_nat_gateway.main × 2','$117.52',97,118,170],['aws_ebs_volume.search','$59.50',60,60,60],['aws_lb.web','$41.85',28,42,146],['5 more resources','$21.13',9,21,204]];
function receipt(){
    const x=830,w=980,p=ease((t-T.c1.s-.7)/(len('c1')-.6)),h=130+ROWS.length*74+120,y0=90;
    X.save();X.beginPath();X.rect(0,y0,1920,h*p+2);X.clip();X.translate(0,-(1-p)*h);
    paper(x,y0,w,h);txt('Resource',x+76,y0+70,28,{w:600,c:SOFT});txt('A month',x+w-76,y0+70,28,{w:600,c:SOFT,a:'right'});
    ROWS.forEach(([n,a,l,e,H],i)=>{const y=y0+96+i*74;if(i%2==0)box(x+50,y,w-100,74,STRIPE);txt(n,x+76,y+48,30,M);txt(a,x+w-76,y+48,32,{...MB,a:'right'});
        const b=x+562,k=150/729;alpha(on('c2',.2+i*.05),()=>{box(b,y+25,l*k,24,GREEN)});alpha(on('c2',1.7+i*.05),()=>{box(b+l*k,y+25,(H-l)*k,24,MAYBE);box(b+e*k-2,y+19,4,36,RED)})});
    const y=y0+96+ROWS.length*74;txt('Expected',x+76,y+76,34,{w:600});txt('$1,149',x+w-76,y+80,56,{...MB,a:'right'});X.restore();
    box(x-30,y0-16,w+60,18,DEEP);
}
function scenes(){
    // One word in the code
    scene('a1','b1',()=>{
        const p=(t-T.a1.s-.9)/.9,old='m5.large',neu='m5.2xlarge',s=p<0?old:p<.45?old.slice(0,Math.max(3,8-Math.floor(p/.45*6))):neu.slice(0,3+Math.floor(cl((p-.45)/.55)*7));
        code(200,300,[['resource "aws_launch_template" "web" {'],[''],['}']],58);
        let x=200+wide('  ',58,M);txt('instance_type = ',x,393,58,{...M,c:PALE});x+=wide('instance_type = ',58,M);const word='"'+s+'"';box(x-8,340,wide(word,58,MB)+16,74,p>0?'#fff':DEEP);txt(word,x,393,58,{...MB,c:p>0?RED:'#fff'});
        show('a2',.1,()=>{txt('+$756',190,800,250,{...C,c:'#fff'});txt('a month',190+wide('+$756',250,C)+40,800,90,{...C,c:PALE})});
    });
    // Weeks later
    scene('b1','c1',()=>{
        const p=ease((t-T.b1.s-.3)/2.4),x=mix(240,1640,p);box(240,560,1400,8,DEEP);box(240,560,x-240,8,'#fff');
        for(let i=0;i<=4;i++)box(238+i*350,545,4,38,p>=i/4-.01?'#fff':DEEP);
        txt('Code merged',240,500,50,{...C,c:'#fff'});for(let i=1;i<4;i++)txt('Week '+i,240+i*350,640,36,{c:PALE,a:'center'});
        alpha(ease((p-.9)/.1),()=>{txt('The bill arrives',1640,500,50,{...C,c:HOT,a:'right'});txt('Week 4',1640,640,36,{c:PALE,a:'center'})});X.fillStyle='#fff';X.beginPath();X.arc(x,564,20,0,7);X.fill();
    });
    // The bill, printed
    scene('c1','d1',()=>{
        receipt();
        alpha(1-on('c2',-.3,.3),()=>head(['The bill comes','before the cloud'],'c1',.2));
        alpha(on('c2',-.1)*(1-on('c3',-.3,.3)),()=>{head(['A range,','not one number'],'c2');const L=[[GREEN,'Certain, from the code',.6],[MAYBE,'Depends on traffic',1.9],[RED,'Expected',3.4]];L.forEach(([c,s,o],i)=>show('c2',o,()=>{if(c==GREEN)box(106,490+i*76,52,48,'#fff');box(110,494+i*76,c==RED?8:44,40,c);txt(s,180,526+i*76,40,{c:'#fff'})}));show('c2',4,()=>txt('$1,011 to $1,955',110,790,64,{...MB,c:'#fff'}))});
        alpha(on('c3',-.05),()=>{head(['Every price','can be checked'],'c3');show('c3',.7,()=>{X.save();X.shadowColor='#0006';X.shadowBlur=40;box(110,500,1120,240,'#fff');X.restore();txt('aws_nat_gateway.main, gateway',150,560,32,{...M,c:SOFT});txt('730 hours × $0.052 = $37.96',150,630,46,MB);txt('SKU FY5BA3Q38RMNEMJS',150,700,38,{...M,c:GREEN})})});
    });
    // Cheaper settings
    scene('d1','d2',()=>{
        txt('Cheaper settings, in your code',110,190,76,{...C,c:'#fff'});
        const R=[['type = "gp2"','type = "gp3"','−$5.95'],['engine = "redis"','engine = "valkey"','−$54.31'],['db.m5.large','db.m7g.large','−$16.79']];
        paper(110,270,1700,590);R.forEach(([a,b,s],i)=>show('d1',.3+i*.8,()=>{const y=310+i*180;if(i%2==0)box(160,y-20,1600,180,STRIPE);
            txt('− '+a,200,y+50,42,{...M,c:RED});alpha(on('d1',.7+i*.8),()=>{txt('+ '+b,200,y+118,42,{...MB,c:GREEN});txt(s,1700,y+94,72,{...MB,a:'right'})})}));
    });
    // Budget in the pull request
    scene('d2','e1',()=>{
        txt('Stopped before it costs you',110,190,76,{...C,c:'#fff'});box(110,270,1700,560,'#fff');txt('Forebill',160,350,44,{w:600});txt('commented on this pull request',345,350,38,{c:SOFT});box(110,385,1700,2,RULE);
        txt('aws_autoscaling_group.web',160,465,42,M);txt('+$755.55 a month',1760,465,48,{...MB,a:'right'});txt('Budget for one change',160,555,42);txt('$500.00',1760,555,48,{...MB,a:'right'});
        show('d2',1.5,()=>{box(160,625,1600,140,RED);txt('Blocked: $255.55 over the budget',200,714,56,{...C,c:'#fff'})});
    });
    // Ten times the traffic
    scene('e1','e2',()=>{
        txt('The same code, more traffic',110,190,76,{...C,c:'#fff'});
        [['Today',1149],['× 2',1493],['× 5',1886],['× 10',2237]].forEach(([n,v],i)=>{const h=v/2237*500*on('e1',.5+i*.55,.7),x=210+i*400;box(x,830-h,250,h,i==3?'#fff':MAYBE);txt(n,x+125,885,44,{c:PALE,a:'center'});alpha(on('e1',.9+i*.55),()=>txt('$'+v.toLocaleString('en-US'),x+125,808-h,54,{...MB,c:'#fff',a:'center'}))});
        box(110,830,1700,4,PALE);
    });
    // A question in plain words
    scene('e2','f1',()=>{
        txt('Ask in plain words',110,190,76,{...C,c:'#fff'});box(110,270,1700,560,'#fff');txt('Is Ireland cheaper?',160,365,60,{w:600});
        show('e2',1.7,()=>{box(160,410,1600,84,STRIPE);txt('> forebill regions shop',190,467,42,MB)});
        [['Frankfurt, now','$1,149'],['Ireland','$1,068'],['Difference','−$81.20']].forEach(([n,v],i)=>show('e2',4.2+i*.4,()=>{const y=590+i*88;txt(n,190,y,46,i==2?{w:600}:{});txt(v,1730,y,50,{...(i==2?MB:M),a:'right',c:i==2?GREEN:INK})}));
    });
    // What it reads
    scene('f1','g1',()=>{
        ['AWS','Azure','Google Cloud','Kubernetes'].forEach((s,i)=>show('f1',.8+i*.55,()=>txt(s,110,250+i*125,110,{...C,c:'#fff'})));
        const at=len('f1')*.6;show('f1',at,()=>{paper(1010,150,800,420);txt('Not in this total',1090,250,48,{w:600});txt('aws_mskconnect_connector.events',1090,340,36,M);txt('No price for this type yet',1090,405,36,{c:SOFT})});
        show('f1',at+.4,()=>txt('Nothing is left out in silence',1010,665,52,{...C,c:PALE}));
    });
    // The name
    scene('g1',null,()=>{
        X.save();X.translate(110,250);X.scale(8,8);X.fillStyle='#fff';X.fill(new Path2D('M5 2h22v28l-3.7-2.6L19.7 30 16 27.4 12.3 30l-3.6-2.6L5 30z'));box(10,8.7,12,2.6,DESK);box(10,13.7,12,2.6,DESK);box(10,18.7,6,2.6,RED);X.restore();
        txt('Forebill',400,440,200,{...C,c:'#fff'});show('g1',.9,()=>txt('Know the cloud bill before you apply',150,640,68,{...C,c:'#fff'}));show('g1',1.6,()=>txt('srdjan-ethernal.github.io/forebill',150,750,50,{...M,c:PALE}));
    });
}
function caption(){const k=Object.keys(T).find(k=>t>=T[k].s-.1&&t<T[k].e+.25);if(!k)return;let lines=[''];for(const w of CAP[k].split(' ')){const n=(lines.at(-1)+' '+w).trim();if(wide(n,42,{w:600})>1640)lines.push(w);else lines[lines.length-1]=n}
    const h=lines.length*56+28,y=1050-h;box(0,y-14,1920,1080-y+14,DEEP);lines.forEach((s,i)=>txt(s,960,y+44+i*56,42,{w:600,c:'#fff',a:'center'}))}
window.draw=x=>{t=x;X.globalAlpha=1;X.textBaseline='alphabetic';box(0,0,1920,1080,DESK);scenes();caption();const a=Math.max(1-ease(t/.4),ease((t-TOTAL+.6)/.6));alpha(a,()=>box(0,0,1920,1080,DESK))};
document.fonts.ready.then(()=>Promise.all(['400 9px Sans','600 9px Sans','600 9px Cond','400 9px Mono','600 9px Mono'].map(f=>document.fonts.load(f)))).then(()=>{window.ready=1});
