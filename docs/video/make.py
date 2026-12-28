"""The explainer film: python make.py say | sheet | film
Needs Windows for the voice, plus: pip install playwright imageio-ffmpeg. Results go to out/."""
import wave,json,sys,subprocess,base64,os
from concurrent.futures import ProcessPoolExecutor
import imageio_ffmpeg
FF=imageio_ffmpeg.get_ffmpeg_exe(); H=os.path.dirname(os.path.abspath(__file__)).replace('\\','/'); O=H+'/out'; FPS=30; K=4
L=[l.strip().split('|',1) for l in open(H+'/lines.txt',encoding='utf-8') if '|' in l]
def say():
    os.makedirs(O,exist_ok=True); fix=lambda s:s.replace('Forebill','Fourbill').replace('AWS','A W S')
    json.dump([dict(f=f'{O}/{k}.wav',s=fix(s)) for k,s in L],open(O+'/say.json','w',encoding='utf-8'))
    subprocess.run(['powershell','-NoProfile','-Command',"Add-Type -AssemblyName System.Speech;$v=New-Object System.Speech.Synthesis.SpeechSynthesizer;$v.SelectVoice('Microsoft Zira Desktop');foreach($j in (Get-Content -Raw -Encoding UTF8 '"+O+"/say.json'|ConvertFrom-Json)){$v.SetOutputToWaveFile($j.f);$v.Speak($j.s)};$v.Dispose()"],check=True)
def timing():
    t=.6; T={}; prev=''; srt=''; f=lambda s:'%02d:%02d:%02d,%03d'%(s//3600,s//60%60,s%60,s%1*1000)
    for i,(k,s) in enumerate(L):
        w=wave.open(f'{O}/{k}.wav'); d=w.getnframes()/w.getframerate(); t+=0 if not prev else .8 if k[0]!=prev[0] else .4
        T[k]=dict(s=round(t,3),e=round(t+d,3)); srt+=f'{i+1}\n{f(t)} --> {f(t+d)}\n{s}\n\n'; t+=d; prev=k
    total=round(t+2.5,3); open(O+'/time.js','w',encoding='utf-8').write(f'const T={json.dumps(T)},TOTAL={total},CAP={json.dumps(dict(L))};'); open(O+'/forebill.srt','w',encoding='utf-8').write(srt); return T,total
def page(pw):
    b=pw.chromium.launch(channel='msedge',args=['--allow-file-access-from-files']); g=b.new_page(); g.on('pageerror',lambda e:print('ERROR',e)); g.goto(f'file:///{H}/film.html'); g.wait_for_function('window.ready==1'); return b,g
def sheet(T):
    from playwright.sync_api import sync_playwright
    with sync_playwright() as pw:
        b,g=page(pw); ts=[v['e']-.1 for v in T.values()]+[T['a1']['s']+1.2]
        u=g.evaluate("ts=>{const c=document.getElementById('c'),o=document.createElement('canvas');o.width=1920;o.height=540*Math.ceil(ts.length/2);const x=o.getContext('2d');ts.forEach((s,i)=>{draw(s);x.drawImage(c,960*(i%2),540*(i>>1),954,536)});return o.toDataURL('image/jpeg',.9).slice(23)}",ts); open(O+'/sheet.jpg','wb').write(base64.b64decode(u))
        g.evaluate('t=>draw(t)',T['c2']['e']-.1); open(O+'/poster.jpg','wb').write(base64.b64decode(g.evaluate("document.getElementById('c').toDataURL('image/jpeg',.9).slice(23)"))); b.close()
def work(a):
    i,f0,f1=a
    from playwright.sync_api import sync_playwright
    p=subprocess.Popen([FF,'-y','-loglevel','error','-f','image2pipe','-framerate',str(FPS),'-c:v','mjpeg','-i','-','-c:v','libx264','-preset','veryfast','-crf','14','-pix_fmt','yuv420p','-threads','2',f'{O}/part{i}.mp4'],stdin=subprocess.PIPE)
    with sync_playwright() as pw:
        b,g=page(pw)
        for q in range(f0,f1,10):
            for s in g.evaluate("([a,b,f])=>{const o=[];for(let n=a;n<b;n++){draw(n/f);o.push(document.getElementById('c').toDataURL('image/jpeg',.95).slice(23))}return o}",[q,min(f1,q+10),FPS]): p.stdin.write(base64.b64decode(s))
        b.close()
    p.stdin.close(); return p.wait()
def film(T,total):
    N=round(total*FPS); c=[N*i//K for i in range(K+1)]
    with ProcessPoolExecutor(K) as x: assert not any(x.map(work,[(i,c[i],c[i+1]) for i in range(K)]))
    open(O+'/parts.txt','w').write(''.join(f"file 'part{i}.mp4'\n" for i in range(K))); ks=list(T)
    fl=';'.join(f"[{i+1}]adelay={int(T[q]['s']*1000)}:all=1[a{i}]" for i,q in enumerate(ks))+';'+''.join(f'[a{i}]' for i in range(len(ks)))+f'amix={len(ks)}:normalize=0,loudnorm=I=-16:TP=-1.5,aresample=44100,apad[a]'
    subprocess.run([FF,'-y','-loglevel','error','-f','concat','-i',O+'/parts.txt',*sum([['-i',f'{O}/{q}.wav'] for q in ks],[]),'-filter_complex',fl,'-map','0:v','-map','[a]','-t',str(total),'-c:v','libx264','-preset','medium','-crf','22','-pix_fmt','yuv420p','-c:a','aac','-b:a','112k','-movflags','+faststart',O+'/forebill.mp4'],check=True)
    for i in range(K): os.remove(f'{O}/part{i}.mp4')
if __name__=='__main__':
    if sys.argv[1]=='say': say()
    T,total=timing(); print(total,'s')
    if sys.argv[1]=='sheet': sheet(T)
    if sys.argv[1]=='film': film(T,total)
