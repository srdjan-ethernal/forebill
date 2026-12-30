"""Pictures for social pages: python images.py"""
import os
from playwright.sync_api import sync_playwright
H=os.path.dirname(os.path.abspath(__file__)).replace('\\','/'); W=f'file:///{H}/../../src/Forebill.Web/wwwroot'
LOGO='<svg viewBox="4 1 24 30"><path d="M5 2h22v28l-3.7-2.6L19.7 30 16 27.4 12.3 30l-3.6-2.6L5 30z" fill="#fff"/><path d="M10 10h12M10 15h12" stroke="#1d5a3f" stroke-width="2.6"/><path d="M10 20h6" stroke="#c3311b" stroke-width="2.6"/></svg>'
CSS=f"@font-face{{font-family:C;src:url({W}/fonts/ibm-plex-sans-condensed-600.woff2)}}@font-face{{font-family:M;src:url({W}/fonts/ibm-plex-mono-400.woff2)}}*{{margin:0;box-sizing:border-box}}body{{background:#1d5a3f;color:#fff;overflow:hidden;position:relative}}"
P={'logo-400':(400,400,f'<div style="width:200px;margin:75px auto">{LOGO}</div>'),
   'cover-1128x191':(1128,191,'<h1 style="position:absolute;right:56px;top:48px;font:44px C">Know the cloud bill before you apply</h1><p style="position:absolute;right:56px;top:114px;font:22px M;color:#d5eadf">AWS, Azure, Google Cloud, Kubernetes</p>'),
   'banner-2560x1440':(1280,720,f'<div style="position:absolute;left:276px;top:298px;width:100px">{LOGO}</div><h1 style="position:absolute;left:404px;top:308px;font:38px C">Know the cloud bill before you apply</h1><p style="position:absolute;left:404px;top:368px;font:20px M;color:#d5eadf">AWS, Azure, Google Cloud, Kubernetes</p>')}
with sync_playwright() as pw:
    b=pw.chromium.launch(channel='msedge',args=['--allow-file-access-from-files'])
    for n,(w,h,x) in P.items():
        g=b.new_page(viewport=dict(width=w,height=h),device_scale_factor=2 if w>400 else 1); g.goto(f'file:///{H}/film.html'); g.set_content(f'<style>{CSS}</style>{x}'); g.evaluate('document.fonts.ready'); g.wait_for_timeout(400); g.screenshot(path=f'{H}/out/{n}.png')
    b.close()
