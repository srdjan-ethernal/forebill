"""Runs the real program on the samples and keeps what it prints: python capture.py <work folder>
The question scenes need the local model on port 8080. Without it, ask.* keeps the error, and films.py stops."""
import sys,os,shutil,subprocess,json
W=os.path.abspath(sys.argv[1]); R=os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)),'../../..')); D=W+'/demo'; EXE=R+'/src/Forebill.Cli/bin/Debug/net10.0/forebill.exe'
if os.path.exists(D): shutil.rmtree(D,onexc=lambda f,p,e:(os.chmod(p,0o700),f(p)))
shutil.copytree(R+'/samples',D); env={**os.environ,'NO_COLOR':'1'}; OUT={}
def put(p,s): os.makedirs(os.path.dirname(D+'/'+p),exist_ok=True); open(D+'/'+p,'w',encoding='utf-8',newline='\n').write(s)
def get(p): return open(D+'/'+p,encoding='utf-8').read()
def run(k,*a,cwd='',inp=None):
    p=subprocess.run([EXE,*a],cwd=D+'/'+cwd,capture_output=True,input=inp,env=env); t=(p.stdout+p.stderr).decode('utf-8').replace('\r',''); OUT[k]=dict(cmd='forebill '+' '.join(f'"{x}"' if ' ' in x else x for x in a),out=t.rstrip('\n').split('\n'),code=p.returncode); return t
def git(*a,date='2026-12-01T10:00:00'): subprocess.run(['git','-c','user.name=Demo','-c','user.email=demo@example.com','-c','core.autocrlf=false',*a],cwd=D+'/repo',check=True,capture_output=True,env={**env,'GIT_AUTHOR_DATE':date,'GIT_COMMITTER_DATE':date})
S='shop'
run('estimate','estimate',S); run('details','estimate',S,'--details'); run('service','estimate',S,'--by','service'); run('tag','estimate',S,'--by','tag:Environment'); run('top','top',S)
run('diff','diff','shop-before',S); run('fix','fix',S,'--risk','check'); run('fit','fit',S,'--budget','1000'); run('commit','commit',S); run('regions','regions',S); run('grow','grow',S,'--users','10000')
run('limits','limits',S); run('forecast','forecast',S,'--growth','5'); run('try','try',S,'--set','aws_db_instance.orders.instance_class=db.m7g.large,db.t4g.large,db.m5.xlarge')
run('calendar','calendar','cloudformation'); run('cf','estimate','cloudformation'); run('azure','estimate','azure'); run('google','estimate','google'); run('kube','estimate','kubernetes'); run('terragrunt','estimate','terragrunt/live')
run('eur','estimate',S,'--currency','EUR'); run('md','estimate',S,'--format','md'); run('mddiff','diff','shop-before',S,'--format','md'); run('find','prices','find','m7g.large','--region','eu-central-1'); run('doctor','doctor'); run('checks','checks'); run('supported','supported'); run('junit','estimate',S,'--format','junit'); run('csv','estimate',S,'--format','csv'); run('json','estimate',S,'--format','json')
run('html','estimate',S,'--format','html','--out','report.html')
# fix --apply, on a copy
shutil.copytree(D+'/shop',D+'/fixed/shop'); run('apply','fix',S,'--apply',cwd='fixed'); OUT['applydiff']=dict(cmd='git diff',out=subprocess.run(['git','diff','--no-index','-U0','shop/main.tf','fixed/shop/main.tf'],cwd=D,capture_output=True).stdout.decode().split('\n'),code=0); run('applied','estimate',S,cwd='fixed')
# rules, on copies
shutil.copytree(D+'/shop',D+'/rules/shop'); shutil.copytree(D+'/shop-before',D+'/rules/shop-before'); put('rules/shop/forebill.hcl',get('shop/forebill.hcl').replace('increase = 1500','increase = 500')); run('budget','diff','shop-before',S,cwd='rules')
put('gpu/shop/forebill.hcl',get('shop/forebill.hcl')); put('gpu/shop/main.tf',get('shop/main.tf').replace('instance_type = "m5.large"','instance_type = "g5.xlarge"')); run('gpu','estimate',S,cwd='gpu')
put('new/shop/main.tf',get('shop/main.tf')); run('init','init',S,cwd='new'); OUT['inithcl']=dict(cmd='',out=get('new/shop/forebill.hcl').split('\n'),code=0)
# not priced
put('gap/shop/main.tf','provider "aws" {\n  region = "eu-central-1"\n}\n\nresource "aws_nat_gateway" "main" {\n  subnet_id = "subnet-a"\n}\n\nresource "aws_mskconnect_connector" "events" {\n  name = "events"\n}\n\nresource "aws_db_instance" "orders" {\n  engine            = "postgres"\n  instance_class    = var.size\n  allocated_storage = 100\n}\n\nvariable "size" {}\n'); run('gap','estimate',S,cwd='gap')
# the bill: an invented example with real product codes
put('learn/shop/main.tf',get('shop/main.tf')); rows=[('AKVNMYU8AXRDW7H6','Amazon VPC','nat-1',1300,.052),('F62Y6TKR8NC6Q2ZB','AWS Data Transfer','lb-web',640,.09),('XAE7GPNAZR6AWCQK','Amazon CloudWatch','app',45,.63),('EXAMPLE0SKU00001','Amazon Route 53','zone',12,.5)]
put('learn/bill.csv','SkuId,ServiceName,ResourceId,ConsumedQuantity,EffectiveCost,ListCost,ChargePeriodStart,ChargeCategory\n'+''.join(f'{s},{n},{r},{q/2},{q/2*p*.9:.4f},{q/2*p:.4f},2026-11-{d}T00:00:00Z,Usage\n' for s,n,r,q,p in rows for d in('01','30'))); run('learnbefore','estimate',S,cwd='learn'); run('learn','learn',S,'--bill','bill.csv',cwd='learn')
# history
put('repo/shop/main.tf',get('shop-before/main.tf')); git('init','-b','main'); git('add','.'); git('commit','-m','First version of the shop',date='2026-09-02T10:00:00'); now=get('shop/main.tf'); before=get('shop-before/main.tf')
steps=[('2026-10-06T10:00:00','Standby copy for the database','multi_az          = true'),]
cur=before
def change(date,msg,f):
    global cur
    cur=f(cur); put('repo/shop/main.tf',cur); git('commit','-am',msg,date=date)
OUT['samplediff']=dict(cmd='',out=subprocess.run(['git','diff','--no-index','-U0','shop-before/main.tf','shop/main.tf'],cwd=D,capture_output=True).stdout.decode().split('\n'),code=0)
import re
if 'multi_az' in now: change('2026-10-06T10:00:00','Standby copy for the database',lambda c:re.sub(r'multi_az(\s*)= false',r'multi_az\1= true',c) if 'multi_az' in c else c.replace('storage_type      = "gp3"\n','storage_type      = "gp3"\n  multi_az          = true\n'))
change('2026-10-28T10:00:00','Third web server',lambda c:c.replace('desired_capacity = 2','desired_capacity = 3'))
change('2026-11-19T10:00:00','Bigger web servers',lambda c:c.replace('instance_type = "m5.large"','instance_type = "m5.xlarge"'))
put('repo/shop/main.tf',now); git('commit','-am','Shared sessions, smaller web servers',date='2026-12-15T10:00:00'); run('history','history',S,cwd='repo'); run('since','diff',S,'--since','HEAD~1',cwd='repo')
# all projects
for p in('shop','azure','google'): shutil.copytree(D+'/'+p,D+'/all/'+p)
run('dashboard','dashboard','all','--out','dashboard.html')
# questions to the local model
for k,q in dict(a1='is Ireland cheaper',a2='what if the database was db.m7g.large',a3='how do I get under 1000 dollars a month',a4='what does a t4g.medium cost in Ireland',a5='what is the weather today').items(): run('ask.'+k,'ask',S,q)
# MCP and the editor
msgs=[dict(jsonrpc='2.0',id=1,method='initialize',params={}),dict(jsonrpc='2.0',id=2,method='tools/list'),dict(jsonrpc='2.0',id=3,method='tools/call',params=dict(name='try_values',arguments=dict(path=(D+'/shop').replace('\\','/'),set='aws_db_instance.orders.instance_class=db.m7g.large')))]
p=subprocess.run([EXE,'mcp'],input=('\n'.join(json.dumps(m) for m in msgs)+'\n').encode(),capture_output=True,timeout=60); A=[json.loads(l) for l in p.stdout.decode().splitlines() if l.strip()]; OUT['mcp']=dict(cmd='forebill mcp',out=[t['name'] for t in A[1]['result']['tools']],code=0); OUT['mcpcall']=dict(cmd='try_values',out=A[2]['result']['content'][0]['text'].split('\n'),code=0)
from pathlib import Path
u=Path(D+'/shop/main.tf').as_uri(); td=dict(uri=u); src=get('shop/main.tf'); ln=[i for i,l in enumerate(src.split('\n')) if 'db.m5.large' in l][0]
msgs=[dict(jsonrpc='2.0',id=1,method='initialize',params={}),dict(jsonrpc='2.0',method='textDocument/didOpen',params=dict(textDocument=dict(uri=u,text=src,languageId='terraform',version=1))),dict(jsonrpc='2.0',id=2,method='textDocument/codeLens',params=dict(textDocument=td)),dict(jsonrpc='2.0',id=3,method='textDocument/hover',params=dict(textDocument=td,position=dict(line=[i for i,l in enumerate(src.split('\n')) if '"aws_db_instance" "orders"' in l][0],character=6))),dict(jsonrpc='2.0',id=4,method='textDocument/codeAction',params=dict(textDocument=td,range=dict(start=dict(line=ln,character=0),end=dict(line=ln,character=9)),context=dict(diagnostics=[]))),dict(jsonrpc='2.0',id=5,method='shutdown'),dict(jsonrpc='2.0',method='exit')]
b=b''.join(b'Content-Length: %d\r\n\r\n'%len(j)+j for j in(json.dumps(m).encode() for m in msgs)); p=subprocess.run([EXE,'lsp'],input=b,capture_output=True,timeout=60); s=p.stdout; ans=[]
while s: h,_,s=s.partition(b'\r\n\r\n'); n=int(h.split(b':')[1].split()[0]); ans.append(json.loads(s[:n])); s=s[n:]
OUT['lsp']=dict(cmd='forebill lsp',out=[json.dumps(a) for a in ans],code=0)
lens={x['range']['start']['line']:x['command']['title'] for x in next(a for a in ans if a.get('id')==2)['result']}; hover=next(a for a in ans if a.get('id')==3)['result']; act=next(a for a in ans if a.get('id')==4)['result']
OUT['lens']=dict(cmd='',out=[y for i,l in enumerate(src.split('\n')) for y in (['§'+lens[i]] if i in lens else [])+[l]],code=0); OUT['hover']=dict(cmd='',out=json.dumps(hover) and hover['contents']['value'].split('\n'),code=0); OUT['action']=dict(cmd='',out=[a['title'] for a in act],code=0)
OUT['main.tf']=dict(cmd='',out=src.split('\n'),code=0)
json.dump(OUT,open(W+'/out.json','w',encoding='utf-8'),indent=0); print(len(OUT),'results')
