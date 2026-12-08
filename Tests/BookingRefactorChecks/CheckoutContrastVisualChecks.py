"""Targeted CSS contrast regression using actual Checkout labels/styles in isolated Edge."""
import asyncio, json, pathlib, re, tempfile

async def check_checkout_contrast(command, evaluate):
    source=pathlib.Path('Views/Cart/Checkout.cshtml').read_text(encoding='utf-8-sig')
    style='\n'.join(re.findall(r'<style[^>]*>(.*?)</style>',source,re.S)).replace('@@media','@media')
    labels=[]
    for method in ['IN_STORE','BANK_TRANSFER']:
        label=next(m for m in re.findall(r'<label class="payment-card">.*?</label>',source,re.S) if f'value="{method}"' in m)
        labels.append(label.replace('disabled="@frozenPoints"',''))
    shared_selection=source[source.index("        const cards = document.querySelectorAll('.payment-card');"):source.index('        const pointsInput =')]
    await command('DOM.enable');await command('CSS.enable')
    await evaluate('''(()=>{const style=document.createElement('style');style.textContent='''+json.dumps(style)+''';document.head.append(style);
        const panel=document.createElement('section');panel.id='checkout-contrast-probe';panel.className='checkout-shell';panel.innerHTML='<form id="paymentForm"><fieldset>'''+''.join(labels).replace("'","\\'").replace('\n',' ')+'''</fieldset></form>';
        document.querySelector('main').append(panel);panel.scrollIntoView();document.querySelector('#scroll-top').classList.add('active');return true;})()''')
    await evaluate('(()=>{'+shared_selection+'return true;})()')
    await evaluate('''(()=>{window.__contrastNetwork=0;const original=window.fetch;window.fetch=(...args)=>{window.__contrastNetwork++;return original(...args)};window.__contrastSnapshot=JSON.stringify({...sessionStorage});return true})()''')
    doc=(await command('DOM.getDocument',{}))['root']['nodeId']
    async def node(selector):return (await command('DOM.querySelector',{'nodeId':doc,'selector':selector}))['nodeId']
    async def pseudo(selector,states):
        await command('CSS.forcePseudoState',{'nodeId':await node(selector),'forcedPseudoClasses':states})
    results=[]
    for theme in ['light','dark']:
        await evaluate("document.documentElement.dataset.theme!=="+json.dumps(theme)+"&&document.querySelector('[data-kd-theme-toggle]').click()")
        for method in ['IN_STORE','BANK_TRANSFER']:
            radio=f'#checkout-contrast-probe input[value="{method}"]'
            label=f'#checkout-contrast-probe .payment-card:has(input[value="{method}"])'
            for state in ['normal','selected','hover','focus','disabled','fieldset-disabled']:
                await pseudo(label,[]);await pseudo(radio,[])
                await evaluate('''(()=>{const area=document.querySelector('#checkout-contrast-probe');area.querySelector('fieldset').disabled=false;area.querySelectorAll('input').forEach(i=>{i.disabled=false;i.checked=false});area.querySelectorAll('.payment-card').forEach(c=>c.classList.remove('active'));return true})()''')
                if state=='selected':await evaluate('document.querySelector('+json.dumps(radio)+').click()')
                if state=='hover':await pseudo(label,['hover'])
                if state=='focus':await pseudo(radio,['focus','focus-visible'])
                if state=='disabled':await evaluate('document.querySelector('+json.dumps(radio)+').disabled=true')
                if state=='fieldset-disabled':await evaluate("document.querySelector('#checkout-contrast-probe fieldset').disabled=true")
                await asyncio.sleep(.05)
                reading=await evaluate('''(()=>{const label=document.querySelector('''+json.dumps(label)+''');
                    const rgb=s=>(s.match(/[\d.]+/g)||[]).slice(0,3).map(Number),lum=s=>rgb(s).map(v=>{v/=255;return v<=.04045?v/12.92:((v+.055)/1.055)**2.4}).reduce((n,v,i)=>n+v*[.2126,.7152,.0722][i],0);
                    const bg=el=>{for(let p=el;p;p=p.parentElement){const c=getComputedStyle(p).backgroundColor;if(c!=='rgba(0, 0, 0, 0)'&&c!=='transparent')return c}return getComputedStyle(document.body).backgroundColor};
                    return {items:[...label.querySelectorAll('h6,p,.payment-icon')].map(el=>{const s=getComputedStyle(el),background=bg(el),a=lum(s.color),b=lum(background);return{kind:el.className||el.tagName,color:s.color,background,ratio:(Math.max(a,b)+.05)/(Math.min(a,b)+.05),opacity:s.opacity}}),outline:getComputedStyle(label).outlineWidth,checked:label.querySelector('input').checked};})()''')
                assert all(item['ratio']>=4.5 and item['opacity']=='1' for item in reading['items']),(theme,method,state,reading)
                if state=='focus':assert reading['outline']=='2px',(theme,method,state,reading)
                if state=='selected':
                    assert reading['checked'],(theme,method,'click did not select')
                    await evaluate("document.querySelector('[data-kd-theme-toggle]').click()")
                    assert await evaluate('document.querySelector('+json.dumps(radio)+').checked'), 'theme reset selected payment method'
                    await evaluate("document.querySelector('[data-kd-theme-toggle]').click()")
                results.append({'theme':theme,'method':method,'state':state,'ratios':[round(i['ratio'],2) for i in reading['items']]})
        for state in ['normal','hover','focus']:
            await pseudo('#scroll-top',[])
            if state=='hover':await pseudo('#scroll-top',['hover'])
            if state=='focus':await pseudo('#scroll-top',['focus-visible'])
            await asyncio.sleep(.05)
            ratio=await evaluate('''(()=>{const el=document.querySelector('#scroll-top'),s=getComputedStyle(el),icon=getComputedStyle(el.querySelector('i'));
                const lum=c=>(c.match(/[\d.]+/g)||[]).slice(0,3).map(Number).map(v=>{v/=255;return v<=.04045?v/12.92:((v+.055)/1.055)**2.4}).reduce((n,v,i)=>n+v*[.2126,.7152,.0722][i],0);
                const a=lum(icon.color),b=lum(s.backgroundColor);return(Math.max(a,b)+.05)/(Math.min(a,b)+.05)})()''')
            assert ratio>=4.5,(theme,'Back to Top',state,ratio)
            results.append({'theme':theme,'control':'Back to Top','state':state,'ratio':round(ratio,2)})
    assert await evaluate('window.__contrastNetwork===0&&window.__contrastSnapshot===JSON.stringify({...sessionStorage})'), 'contrast/theme probe modified business state or called backend'
    path=pathlib.Path(tempfile.gettempdir())/'KD_CheckoutContrast_Results.json'
    path.write_text(json.dumps(results,indent=2),encoding='utf-8')
    minimum=min(min(r['ratios']) if 'ratios'in r else r['ratio'] for r in results)
    print(f'PASS: {len(results)} real Edge POS/IB/Back-to-Top theme/state cases; minimum measured contrast {minimum:.2f}:1; selected radio survives theme changes. Actual View CSS/labels, no real SQL/provider.')
