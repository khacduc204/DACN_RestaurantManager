"""Executed by HomeVisualChecks using an isolated Edge profile and rendered Razor fixture."""
import asyncio, base64, json, pathlib, re, tempfile, urllib.request
import websockets

async def check_theme(command, evaluate, port, debug_port):
    root = pathlib.Path.cwd()
    # Inspect real View styles as well as the new theme: no style mock hides a legacy conflict.
    styles = []
    for folder in ['Account', 'Cart', 'Menu', 'Home', 'About', 'Contact']:
        for path in (root / 'Views' / folder).glob('*.cshtml'):
            source = path.read_text(encoding='utf-8-sig')
            for css in re.findall(r'<style[^>]*>(.*?)</style>', source, re.S):
                css = re.sub(r'@@?import[^;]+;', '', css).replace('@@media', '@media').replace('@@keyframes', '@keyframes')
                styles.append(css)
    for name in ['combo.css', 'booking-domain.css', 'booking-customer-pages.css', 'ai-chat.css']:
        styles.append((root / 'wwwroot/assets/css' / name).read_text(encoding='utf-8-sig'))
    snippets = []
    samples = [
        ('menu', 'featured-dish-card', 'dish-body', 'dish-title', 'dish-desc'),
        ('combo', 'combo-card', 'dish-body', 'dish-title', 'dish-desc'),
        ('cart', 'cart-page cart-card', 'cart-card__header', 'summary-card__value', 'summary-card__label'),
        ('checkout', 'checkout-shell', 'info-card', 'value', 'label'),
        ('booking', 'booking-domain kd-booking-page booking-panel', 'booking-panel', 'booking-eyebrow', 'text-muted'),
        ('delivery', 'booking-domain kd-booking-page kd-delivery', 'booking-panel', 'booking-eyebrow', 'text-muted'),
        ('account', 'auth-wrapper auth-card', 'auth-form', 'auth-form-header', 'text-muted'),
        ('profile', 'profile-wrapper profile-card', 'loyalty-section', 'loyalty-card', 'text-muted'),
        ('dish', 'menu-detail-page', 'card-panel', 'price-current', 'price-old'),
        ('about', 'about-values', 'about-value-card', 'section-eyebrow', 'text-muted'),
        ('branch', 'store-page', 'store-branch-list branch-card', 'h2', 'text-muted'),
        ('payment', 'booking-domain kd-booking-page', 'booking-panel kd-result-card', 'booking-eyebrow', 'text-muted'),
        ('contact', 'contact-card card', 'card-body', 'h4', 'text-muted'),
    ]
    for name, outer, surface, heading, muted in samples:
        snippets.append(f'<section class="{outer}" data-theme-probe="{name}"><div class="{surface}"><p class="{heading}" data-contrast>Giá và thông tin {name}</p><p class="{muted}" data-contrast>Thông tin phụ</p><input class="form-control" value="Giữ nguyên nội dung" data-preserve="{name}"/><select class="form-select"><option>Chi nhánh</option></select><textarea>Ghi chú đang nhập</textarea><button class="btn btn-primary" data-contrast>Tiếp tục</button><div class="alert alert-danger" data-contrast>Lỗi xác thực</div><div class="alert alert-success" data-contrast>Đã xác minh</div><div class="alert alert-warning" data-contrast>Đang chờ</div><div class="alert alert-info" data-contrast>Thông tin</div><table class="table"><thead><tr><th data-contrast>Món ăn</th></tr></thead><tbody><tr><td data-contrast>Combo đã chọn</td></tr></tbody></table></div></section>')
    ai = (root / 'Views/Shared/_AiChat.cshtml').read_text(encoding='utf-8-sig')
    ai = ai[ai.index('<aside'):ai.index('</aside>')+8].replace('@Html.AntiForgeryToken()', '<input type="hidden" name="__RequestVerificationToken" value="fixture" />')
    ai = ai.replace('id="kd-ai-panel" class="kd-ai-chat-panel" hidden', 'id="kd-ai-panel" class="kd-ai-chat-panel"')
    ai = ai.replace('<div class="kd-ai-chat-messages"', '<div data-theme-ai="preserve" class="kd-ai-chat-messages"')
    await evaluate('''(()=>{const style=document.createElement('style');style.textContent='''+json.dumps('\n'.join(styles))+''';document.head.append(style);
        const section=document.createElement('div');section.id='theme-probes';section.innerHTML='''+json.dumps(''.join(snippets)+ai)+''';document.querySelector('main').append(section);
        const messages=section.querySelector('.kd-ai-chat-messages');messages.replaceChildren();messages.insertAdjacentHTML('beforeend','<div class="kd-ai-chat-message" data-role="1" data-contrast>Câu hỏi đang có</div><div class="kd-ai-chat-message" data-role="2" data-contrast><strong>Gợi ý món</strong><p>Giá từ dữ liệu backend</p><a href="/Menu">Xem thực đơn</a></div><div class="kd-ai-chat-action" data-action-id="fixture-1"><p data-contrast>Đề xuất đang chờ</p><button type="button" data-contrast>Xác nhận</button></div><div class="kd-ai-chat-product"><div data-contrast>Combo / 200.000đ</div></div>');
        section.querySelector('#kd-ai-text').value='Câu hỏi đang nhập';window.__themeAction=messages.querySelector('[data-action-id]');
        window.__themeConversation=messages.innerHTML;window.__businessState=JSON.stringify({cart:sessionStorage.getItem('Cart'),draft:sessionStorage.getItem('BookingCheckoutDraft')});
        return true;})()''')
    # Initialize once (head script is already loaded); watch outgoing calls while clicking theme.
    await evaluate('''(()=>{window.__themeNetwork=0;const old=window.fetch;window.fetch=(...a)=>{window.__themeNetwork++;return old(...a)};return true})()''')
    results = []
    await command('Emulation.setDeviceMetricsOverride', {'width':1440,'height':1000,'deviceScaleFactor':1,'mobile':False})
    for theme in ['light', 'dark']:
        await evaluate(f'''(()=>{{if(document.documentElement.dataset.theme!=={json.dumps(theme)})document.querySelector('[data-kd-theme-toggle]').click();return true}})()''')
        await asyncio.sleep(.4)
        colors = await evaluate('''(()=>{
            const rgb=s=>(s.match(/[\d.]+/g)||[]).slice(0,3).map(Number);
            const lum=s=>{const a=rgb(s).map(x=>{x/=255;return x<=.04045?x/12.92:((x+.055)/1.055)**2.4});return .2126*a[0]+.7152*a[1]+.0722*a[2]};
            const background=el=>{for(let p=el;p;p=p.parentElement){const c=getComputedStyle(p).backgroundColor;if(c!=='rgba(0, 0, 0, 0)'&&c!=='transparent')return c}return getComputedStyle(document.body).backgroundColor};
            const failures=[];document.querySelectorAll('#theme-probes [data-contrast]').forEach(el=>{const s=getComputedStyle(el),bg=background(el),a=lum(s.color),b=lum(bg),ratio=(Math.max(a,b)+.05)/(Math.min(a,b)+.05);if(ratio<4.5)failures.push({page:el.closest('[data-theme-probe]')?.dataset.themeProbe||'ai',class:el.className,text:el.textContent.slice(0,40),color:s.color,bg,ratio})});
            return {theme:document.documentElement.dataset.theme,bg:getComputedStyle(document.body).backgroundColor,failures,
                preserve:document.querySelector('#kd-ai-text').value==='Câu hỏi đang nhập'&&window.__themeAction===document.querySelector('[data-action-id="fixture-1"]')&&window.__themeConversation===document.querySelector('[data-theme-ai]').innerHTML,
                inputs:[...document.querySelectorAll('[data-preserve]')].every(i=>i.value==='Giữ nguyên nội dung'),network:window.__themeNetwork};})()''')
        assert not colors['failures'], colors
        assert colors['preserve'] and colors['inputs'] and colors['network']==0, colors
        hero_readable=await evaluate('''(()=>{const rgb=s=>(s.match(/[\d.]+/g)||[]).slice(0,3).map(Number);
            return [...document.querySelectorAll('.kd-hero .kd-button-outline,.kd-hero .kd-eyebrow,.floating-contact__heading')].every(e=>rgb(getComputedStyle(e).color).every(n=>n>=140));})()''')
        assert hero_readable, ('dark-backed hero CTA/eyebrow/contact contrast',theme)
        point=await evaluate("(()=>{const r=document.querySelector('.kd-site-header .btn-outline-light').getBoundingClientRect();return{x:r.x+r.width/2,y:r.y+r.height/2}})()")
        await command('Input.dispatchMouseEvent',{'type':'mouseMoved',**point})
        hover=await evaluate("(()=>{const e=document.querySelector('.kd-site-header .btn-outline-light');return{color:getComputedStyle(e).color,bg:getComputedStyle(e).backgroundColor}})()")
        assert hover['color']!=hover['bg'],('header hover readability',theme,hover)
        await command('Input.dispatchMouseEvent',{'type':'mouseMoved','x':0,'y':0})
        results.append(colors)
        screenshot = await command('Page.captureScreenshot', {'format':'png'})
        (pathlib.Path(tempfile.gettempdir())/f'KD_CustomerTheme_{theme}.png').write_bytes(base64.b64decode(screenshot['data']))
    # Reload the same origin: persisted dark is restored by the blocking head script.
    await command('Page.addScriptToEvaluateOnNewDocument', {'source': "window.__themeAtBody=null;new MutationObserver(()=>{if(document.body&&window.__themeAtBody===null)window.__themeAtBody=document.documentElement.dataset.theme}).observe(document,{childList:true,subtree:true});"})
    await command('Page.reload')
    for _ in range(100):
        if await evaluate("document.readyState==='complete'&&!!document.querySelector('[data-kd-theme-toggle]')"): break
        await asyncio.sleep(.05)
    assert await evaluate("document.documentElement.dataset.theme==='dark'&&window.__themeAtBody==='dark'"), 'dark preference not set before body paint'
    await command('Emulation.setEmulatedMedia', {'media': 'print'})
    print_state=await evaluate("({bg:getComputedStyle(document.body).backgroundColor,text:getComputedStyle(document.body).color,button:getComputedStyle(document.querySelector('[data-kd-theme-toggle]')).display})")
    assert print_state=={'bg':'rgb(255, 255, 255)','text':'rgb(17, 17, 17)','button':'none'}, print_state
    await command('Emulation.setEmulatedMedia', {'media': ''})
    request=urllib.request.Request(f'http://127.0.0.1:{debug_port}/json/new?about:blank',method='PUT')
    target=json.load(urllib.request.urlopen(request,timeout=3))
    async with websockets.connect(target['webSocketDebuggerUrl']) as tab:
        sequence=0
        async def second(method,params):
            nonlocal sequence
            sequence+=1
            await tab.send(json.dumps({'id':sequence,'method':method,'params':params}))
            while True:
                event=json.loads(await asyncio.wait_for(tab.recv(),10))
                if event.get('id')==sequence:return event.get('result',{})
        await second('Page.navigate',{'url':f'http://127.0.0.1:{port}/fixture'})
        for _ in range(100):
            state=await second('Runtime.evaluate',{'expression':"document.readyState==='complete'&&!!document.querySelector('[data-kd-theme-toggle]')",'returnByValue':True})
            if state.get('result',{}).get('value'):break
            await asyncio.sleep(.05)
        await second('Runtime.evaluate',{'expression':"if(document.documentElement.dataset.theme!=='light')document.querySelector('[data-kd-theme-toggle]').click()"})
        for _ in range(50):
            if await evaluate("document.documentElement.dataset.theme==='light'"):break
            await asyncio.sleep(.05)
        assert await evaluate("document.documentElement.dataset.theme==='light'"), 'real same-origin second tab did not synchronize theme'
    await command('Target.closeTarget',{'targetId':target['id']})
    for theme in ['light','dark']:
        await evaluate(f"document.documentElement.dataset.theme!=={json.dumps(theme)}&&document.querySelector('[data-kd-theme-toggle]').click()")
        for width in [360,390,768,1024,1440]:
            await command('Emulation.setDeviceMetricsOverride', {'width':width,'height':1000,'deviceScaleFactor':1,'mobile':False})
            ok=await evaluate("(()=>{const b=document.querySelector('[data-kd-theme-toggle]').getBoundingClientRect();return document.documentElement.scrollWidth<=innerWidth+1&&b.left>=0&&b.right<=innerWidth&&b.height>=28})()")
            assert ok, ('topbar theme responsive',theme,width)
    (pathlib.Path(tempfile.gettempdir())/'KD_CustomerTheme_Visual.json').write_text(json.dumps({'colors':results,'print':print_state},indent=2),encoding='utf-8')
    print('PASS: real Edge light/dark component contrast (13 page families + AI), state preservation, early reload initialization, same-origin tab synchronization, print and theme topbar responsive. Isolated source fixture only.')
