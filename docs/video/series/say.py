"""Speaks every line with Kokoro (voice af_heart): D:/Kokoro/env python say.py <work folder> [part] [parts]. Prints the sounds, so wrong words can be found."""
import sys,os,wave,json,numpy as np,onnxruntime as ort
from kokoro_onnx import Kokoro
sys.path.insert(0,os.path.dirname(os.path.abspath(__file__))); from films import F,lines
W=sys.argv[1]; part,parts=(int(sys.argv[2]),int(sys.argv[3])) if len(sys.argv)>3 else (0,1); H=os.environ.get('KOKORO','D:/Kokoro')
SAY={'AWS':'A W S','CDK':'C D K','MCP':'M C P','PostgreSQL':'Postgres','CloudFormation':'Cloud Formation','OpenTofu':'Open Tofu','DevOps':'Dev Ops','GitLab':'Git Lab','Terragrunt':'Terra grunt','42.4':'42 point 4','8.6':'8 point 6'}
FIX={'jˈuːsᵻz':'jˈuːzᵻz','jˈuːs ðə':'jˈuːz ðə','ɐ dˈʌbəljˌuː ˈɛs':'ˌeɪ dˈʌbəljˌuː ˈɛs','pˈoʊstɡɚz':'pˈoʊstɡɹɛs'}   # words that the voice says wrong
main=[('main',*l.strip().split('|',1)) for l in open(os.path.join(os.path.dirname(os.path.abspath(__file__)),'../lines.txt'),encoding='utf-8') if '|' in l]
J=[(f[0],k,t) for f in F for k,t,_ in lines(f)]+main; so=ort.SessionOptions(); so.intra_op_num_threads=6; so.add_session_config_entry('session.intra_op.allow_spinning','0')   # two parts at once are the fastest
k=Kokoro.from_session(ort.InferenceSession(f'{H}/kokoro-v1.0.onnx',so,providers=['CPUExecutionProvider']),f'{H}/voices-v1.0.bin'); os.makedirs(W+'/audio',exist_ok=True)
for n,i,t in J[part::parts]:
    p=f'{W}/audio/{n}-{i}'; old=json.load(open(p+'.json',encoding='utf-8'))['ph'] if os.path.exists(p+'.json') else None; s=t
    for a,b in SAY.items(): s=s.replace(a,b)
    ph=k.tokenizer.phonemize(s,'en-us')
    for a,b in FIX.items(): ph=ph.replace(a,b)
    if old==ph: continue
    x,r=k.create(ph,voice='af_heart',speed=1.0,lang='en-us',is_phonemes=True); x=np.asarray(x,dtype=np.float32).flatten(); q=np.flatnonzero(np.abs(x)>.006); x=x[max(0,q[0]-int(.03*r)):q[-1]+int(.12*r)]; f=int(.01*r); x[:f]*=np.linspace(0,1,f); x[-f:]*=np.linspace(1,0,f)
    with wave.open(p+'.wav','wb') as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(r); w.writeframes((np.clip(x,-1,1)*32767).astype('<i2').tobytes())
    json.dump(dict(t=s,ph=ph),open(p+'.json','w',encoding='utf-8'),ensure_ascii=False)
