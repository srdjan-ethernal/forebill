"""Checks every finished film: python check.py <work folder>. Length, sound, size, and that the picture decodes to the end."""
import sys,os,re,json,subprocess,imageio_ffmpeg
from concurrent.futures import ThreadPoolExecutor
from films import F
W=sys.argv[1]; FF=imageio_ffmpeg.get_ffmpeg_exe()
def one(n):
    p=f'{W}/films/{n}.mp4'
    if not os.path.exists(p): return n,'missing'
    e=subprocess.run([FF,'-hide_banner','-i',p,'-af','volumedetect','-f','null','-'],capture_output=True,text=True,encoding='utf-8',errors='replace').stderr
    h,m,s=re.search(r'Duration: (\d+):(\d+):([\d.]+)',e).groups(); d=int(h)*3600+int(m)*60+float(s); fr=int(re.findall(r'frame=\s*(\d+)',e)[-1]); v=float(re.search(r'mean_volume: (-?[\d.]+)',e)[1]); mb=os.path.getsize(p)/1e6
    ok=d<180 and abs(fr/30-d)<.2 and -30<v<-12 and mb<10 and all(os.path.exists(f'{W}/films/{n}.{x}') for x in('srt','vtt','jpg')) and '1920x1080' in e; return n,('ok ' if ok else 'BAD')+f' {d:.1f}s {fr}f {v}dB {mb:.1f}MB'
with ThreadPoolExecutor(4) as x: R=list(x.map(one,[f[0] for f in F]+(['explainer'] if len(sys.argv)<3 else [])))
print('\n'.join(f'{a:11}{b}' for a,b in R)); sys.exit(any(not b.startswith('ok') for _,b in R))
