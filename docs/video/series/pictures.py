"""Pictures of the real pages: python pictures.py <work folder>. The website must run on port 5420."""
import sys,os,json,html,re
from playwright.sync_api import sync_playwright
W=os.path.abspath(sys.argv[1]).replace('\\','/'); O=json.load(open(W+'/out.json',encoding='utf-8')); os.makedirs(W+'/img',exist_ok=True)
def md(t):
    t=[l for l in t if not l.startswith('<!--')]; out=[]; row=0; inl=lambda s:re.sub(r'\*\*(.+?)\*\*',r'<b>\1</b>',re.sub(r'`(.+?)`',r'<code>\1</code>',html.escape(s)))
    for l in t:
        if l.startswith('|--'): continue
        if l.startswith('|'):
            c=[x.strip() for x in l.strip('|').split('|')]; out.append(('<table>' if not row else '')+'<tr>'+''.join(f"<{'th' if not row else 'td'}>{inl(x)}</{'th' if not row else 'td'}>" for x in c)+'</tr>'); row+=1; continue
        if row: out.append('</table>'); row=0
        if l.startswith('### '): out.append(f'<h3>{inl(l[4:])}</h3>')
        elif l.startswith('- '): out.append(f'<p class=li>• {inl(l[2:])}</p>')
        elif l: out.append(f"<p>{l if l.startswith('<sub>') else inl(l)}</p>")
    return ''.join(out)
page='<meta charset=utf-8><style>body{margin:0;font:16px "Segoe UI",sans-serif;color:#1f2328;background:#fff}div.h{background:#eef3f0;padding:12px 20px;border-bottom:1px solid #ccd6d0}div.b{padding:6px 22px 14px}h3{font-size:24px;margin:14px 0 4px}table{border-collapse:collapse;margin:14px 0}td,th{border:1px solid #ccd6d0;padding:7px 14px;text-align:left}td:nth-child(n+3),th:nth-child(n+3){text-align:right}code{font:14px "IBM Plex Mono",Consolas,monospace;background:#eef3f0;padding:2px 5px}p{margin:8px 0}</style><div class=h><b>Forebill</b> &nbsp;comment on the pull request</div><div class=b>'+md(O['mddiff']['out'])+'</div>'
open(W+'/comment.html','w',encoding='utf-8').write(page)
with sync_playwright() as p:
    b=p.chromium.launch(channel='msedge')
    def shot(k,url,w,h,act=None,full=False):
        g=b.new_page(viewport=dict(width=w,height=h),device_scale_factor=2); g.goto(url); g.wait_for_timeout(600)
        if act: act(g)
        g.screenshot(path=f'{W}/img/{k}.png',full_page=full); print(k,g.evaluate('[document.documentElement.scrollWidth,document.documentElement.scrollHeight]')); g.close()
    shot('comment','file:///'+W+'/comment.html',1000,440,None,True); shot('dashboard','file:///'+W+'/demo/dashboard.html',1240,560); shot('report','file:///'+W+'/demo/report.html',1240,560)
    def ready(g): g.wait_for_function("document.body.innerText.includes('$')",timeout=60000); g.wait_for_timeout(2500)
    shot('web1','http://localhost:5420/estimate',1500,680,ready)
    def own(g): ready(g); s=open(W+'/demo/gap/shop/main.tf',encoding='utf-8').read().replace('  instance_class    = var.size','  instance_class    = "db.t4g.medium"'); s=re.sub(r'resource "aws_msk.*?\n}\n\n|\nvariable "size" {}\n','',s,flags=re.S); g.fill('#editor',s); g.wait_for_timeout(2500)
    shot('web2','http://localhost:5420/estimate',1500,680,own); b.close()
