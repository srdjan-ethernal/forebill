"""Makes the films: python make.py <work folder> sheet|film [part parts] [ids]. Run capture.py, pictures.py and say.py first. Films go to <work folder>/films."""
import sys,os,json,re,wave,base64,subprocess
import imageio_ffmpeg
from playwright.sync_api import sync_playwright
from films import F,EXTRA,END,lines
FF=imageio_ffmpeg.get_ffmpeg_exe(); W=os.path.abspath(sys.argv[1]).replace('\\','/'); H=os.path.dirname(os.path.abspath(__file__)).replace('\\','/'); FPS=30
O=json.load(open(W+'/out.json',encoding='utf-8')); O.update({k:dict(cmd='',out=v) for k,v in EXTRA.items()}); O['cloudformation']=dict(cmd='',out=open(H+'/../../../samples/cloudformation/template.yaml',encoding='utf-8').read().split('\n')); O['hover']['out']=[l.replace('**','') for l in O['hover']['out'] if l]
def fold(l,n=104):
    r=[]; pad='    '
    while len(l)>n: i=l.rfind(' ',0,n); r.append(l[:i]); l=pad+l[i+1:]
    return r+[l]
def rows(v):
    o=O[v['key']]['out']; p=v['pick']; o=[l for l in o] if p is None else o[p[0]:p[1]] if isinstance(p,tuple) else [l for l in o if re.search(p,l)]; r=[]
    while o and not o[-1].strip(): o.pop()
    for l in o:
        on=bool(v['hl'] and re.search(v['hl'],l)); kind='bad' if 'BLOCK' in l else 'add' if v['v']=='code' and l[:1]=='+' else 'del' if v['v']=='code' and l[:1]=='-' else ''
        l=l.rstrip() if not v.get('cut') else l[:v['cut']].rstrip()+(' …' if v['key']=='csv' else ''); r+=[(q,on,kind) for q in fold(l,78 if len(o)<8 and v['key'] in('details','limits','cf','azure','lens','hover') else 104)]
    return r
def plan(f):
    t=.5; S=[]; L=lines(f)
    for i,(k,say,v) in enumerate(L):
        w=wave.open(f'{W}/audio/{f[0]}-{k}.wav'); d=w.getnframes()/w.getframerate(); s=dict(k=k,say=say,s=round(t,3),e=round(t+d,3),v='open' if k=='0' else 'end' if k=='z' else v['v'])
        if s['v'] in('term','code'): s.update(rows=rows(v),src=v['key']+str(v['pick']),cmd=v['cmd'] or O[v['key']]['cmd'])
        if s['v']=='img': s.update(img=v['img'],at=v['at'],cmd=v['cmd'])
        if s['v']=='big': s['lines']=v['lines']
        S.append(s); t+=d+(.75 if k!='z' else 0)
    return dict(id=f[0],title=f[1],end=f[4],url=END,scenes=S,total=round(t+1.8,3),img='file:///'+W+'/img')
def subs(p,o):
    c=lambda s,q:'%02d:%02d:%02d%s%03d'%(s//3600,s//60%60,s%60,q,round(s%1*1000)%1000); srt='';vtt='WEBVTT\n\n'
    for i,s in enumerate(p['scenes']): srt+=f"{i+1}\n{c(s['s'],',')} --> {c(s['e'],',')}\n{s['say']}\n\n"; vtt+=f"{c(s['s'],'.')} --> {c(s['e'],'.')}\n{s['say']}\n\n"
    open(o+'.srt','w',encoding='utf-8').write(srt); open(o+'.vtt','w',encoding='utf-8').write(vtt)
def film(g,p):
    o=f"{W}/films/{p['id']}"; g.evaluate('p=>load(p)',p); N=round(p['total']*FPS); ks=p['scenes']
    fl=';'.join(f"[{i+1}]adelay={int(s['s']*1000)}:all=1[a{i}]" for i,s in enumerate(ks))+';'+''.join(f'[a{i}]' for i in range(len(ks)))+f'amix={len(ks)}:normalize=0,loudnorm=I=-16:TP=-1.5,aresample=44100,apad[a]'
    x=subprocess.Popen([FF,'-y','-loglevel','error','-f','image2pipe','-framerate',str(FPS),'-c:v','mjpeg','-i','-',*sum([['-i',f"{W}/audio/{p['id']}-{s['k']}.wav"] for s in ks],[]),'-filter_complex',fl,'-map','0:v','-map','[a]','-t',str(p['total']),'-c:v','libx264','-preset','medium','-crf','20','-pix_fmt','yuv420p','-threads','4','-c:a','aac','-b:a','128k','-movflags','+faststart',o+'.mp4'],stdin=subprocess.PIPE); b=b''
    for q in range(0,N,30):
        for s in g.evaluate('([a,b,f])=>{const o=[];for(let n=a;n<b;n++)o.push(frame(n/f));return o}',[q,min(N,q+30),FPS]): b=base64.b64decode(s) if s else b; x.stdin.write(b)
    x.stdin.close(); assert x.wait()==0; subs(p,o); g.evaluate('p=>load(p)',p); open(o+'.jpg','wb').write(base64.b64decode(g.evaluate('frame(1.6)'))); print(p['id'],p['total'],'s',flush=True)
if __name__=='__main__':
    a=sys.argv[3:]; part,parts=(int(a[0]),int(a[1])) if len(a)>1 and a[0].isdigit() else (0,1); ids=a[2:] if len(a)>1 and a[0].isdigit() else a
    P=[plan(f) for f in F if not ids or f[0] in ids][part::parts]; os.makedirs(W+'/films',exist_ok=True)
    with sync_playwright() as pw:
        b=pw.chromium.launch(channel='msedge',args=['--allow-file-access-from-files']); g=b.new_page(); g.on('pageerror',lambda e:print('ERROR',e)); g.goto(f'file:///{H}/film.html'); g.wait_for_function('window.ready==1')
        for p in P:
            if sys.argv[2]=='film': film(g,p); continue
            g.evaluate('p=>load(p)',p); ts=[s['e'] for s in p['scenes']]; u=g.evaluate("ts=>{const c=document.getElementById('c'),o=document.createElement('canvas');o.width=1920;o.height=360*Math.ceil(ts.length/3);const x=o.getContext('2d');ts.forEach((s,i)=>{frame(s);x.drawImage(c,640*(i%3),360*Math.floor(i/3),636,357)});return o.toDataURL('image/jpeg',.9).slice(23)}",ts)
            os.makedirs(W+'/sheets',exist_ok=True); open(f"{W}/sheets/{p['id']}.jpg",'wb').write(base64.b64decode(u)); print(p['id'],p['total'],'s, smallest letters',round(g.evaluate('least()')or 0,1))
        b.close()
