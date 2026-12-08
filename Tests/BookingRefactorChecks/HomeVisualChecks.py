"""Short, isolated Edge check of rendered fixture HTML; no application/SQL/provider calls."""
import asyncio, base64, functools, http.server, json, os, pathlib, socket, subprocess, tempfile, threading, urllib.request
import websockets

ROOT = pathlib.Path.cwd()
TEMP = pathlib.Path(tempfile.gettempdir())
HTML = (TEMP / 'KD_HomeFive_Rendered.html').read_bytes().replace(b'>Later</h1>', '>Chào mừng đến với KD Restaurant</h1>'.encode('utf-8'))

class Handler(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *_):
        pass
    def do_GET(self):
        if self.path.startswith('/fixture'):
            self.send_response(200); self.send_header('Content-Type', 'text/html; charset=utf-8'); self.end_headers(); self.wfile.write((TEMP / 'KD_HomeEnglish_Rendered.html').read_bytes() if self.path.startswith('/fixture-en') else HTML)
        else:
            super().do_GET()

async def main():
    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), functools.partial(Handler, directory=str(ROOT / 'wwwroot')))
    threading.Thread(target=server.serve_forever, daemon=True).start()
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0)); debug_port = sock.getsockname()[1]
    edge = pathlib.Path(os.environ['PROGRAMFILES(X86)']) / 'Microsoft/Edge/Application/msedge.exe'
    profile = tempfile.mkdtemp(prefix='KD_HomeFive_Edge_')
    process = subprocess.Popen([str(edge), '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check',
        '--user-data-dir=' + profile, '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=' + str(debug_port), 'about:blank'],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        target = None
        for _ in range(100):
            try:
                request = urllib.request.Request(f'http://127.0.0.1:{debug_port}/json/new?about:blank', method='PUT')
                target = json.load(urllib.request.urlopen(request, timeout=1)); break
            except (OSError, ValueError):
                await asyncio.sleep(.1)
        if not target:
            raise RuntimeError('Owned Edge diagnostic instance did not start')
        async with websockets.connect(target['webSocketDebuggerUrl'], max_size=12000000) as ws:
            seq = 0
            async def command(method, params=None):
                nonlocal seq
                seq += 1; current = seq
                await ws.send(json.dumps({'id': current, 'method': method, 'params': params or {}}))
                while True:
                    item = json.loads(await asyncio.wait_for(ws.recv(), 20))
                    if item.get('id') == current:
                        if 'error' in item: raise RuntimeError(item['error'])
                        return item.get('result', {})
            async def evaluate(code):
                data = await command('Runtime.evaluate', {'expression': code, 'returnByValue': True, 'awaitPromise': True})
                if 'exceptionDetails' in data: raise RuntimeError(data['exceptionDetails'])
                return data['result'].get('value')
            await command('Page.enable'); await command('Network.enable')
            # No remote images/fonts/API: this fixture uses only local source assets.
            await command('Network.setBlockedURLs', {'urls': ['https://*']})
            await command('Emulation.setDeviceMetricsOverride', {'width': 360, 'height': 1000, 'deviceScaleFactor': 1, 'mobile': False})
            await command('Page.navigate', {'url': f'http://127.0.0.1:{server.server_port}/fixture'})
            for _ in range(100):
                if await evaluate("document.readyState === 'complete' && !!document.querySelector('.kd-hero-image')"): break
                await asyncio.sleep(.1)
            fonts = await evaluate('''(async()=>{const text='Thưởng thức ẩm thực Việt Nam — KD Restaurant';
                const spec=[...['400','500','600','700'].map(w=>w+' 20px "Be Vietnam Pro"'),...['500','600','700'].map(w=>w+' 32px "Cormorant Garamond"')];
                await Promise.all(spec.map(s=>document.fonts.load(s,text))); await document.fonts.ready;
                return {loaded:spec.every(s=>document.fonts.check(s,text)),faces:[...document.fonts].filter(f=>f.status==='loaded').length,
                    heading:getComputedStyle(document.querySelector('.kd-home h2')).fontFamily};})()''')
            assert fonts['loaded'] and fonts['faces'] >= 14 and 'Cormorant Garamond' in fonts['heading'], fonts
            if os.environ.get('KD_LOCALIZATION_CHECK') == '1':
                rows = []
                for language in ['vi', 'en']:
                    await command('Page.navigate', {'url': f'http://127.0.0.1:{server.server_port}/fixture-{language}'})
                    await asyncio.sleep(.6)
                    for theme in ['light', 'dark']:
                        await evaluate("document.documentElement.getAttribute('data-theme') !== '" + theme + "' && document.querySelector('[data-kd-theme-toggle]').click()")
                        for width in [375, 1440]:
                            await command('Emulation.setDeviceMetricsOverride', {'width': width, 'height': 900, 'deviceScaleFactor': 1, 'mobile': False})
                            await asyncio.sleep(.15)
                            result = await evaluate("""(()=>{
                                const b=[...document.querySelectorAll('[data-kd-language] button')].map(x=>{const r=x.getBoundingClientRect();return {left:r.left,right:r.right,top:r.top,bottom:r.bottom,width:r.width,height:r.height}});
                                return {lang:document.documentElement.lang,theme:document.documentElement.dataset.theme,width:innerWidth,scroll:document.documentElement.scrollWidth,client:document.documentElement.clientWidth,buttons:b,locale:window.kdL.language,hero:document.querySelector('#hero').getBoundingClientRect().width,csrf:!!document.querySelector('[data-kd-language] [name=__RequestVerificationToken]')};})()""")
                            assert result['lang']==language and result['theme']==theme and result['scroll']<=width+1 and result['csrf'], result
                            assert all(b['left']>=0 and b['right']<=width+1 and b['top']>=0 and b['bottom']<=900 and b['width']>0 and b['height']>0 for b in result['buttons']),result
                            assert len(result['buttons'])==2 and abs(result['hero']-result['client'])<=1,result
                            rows.append(result)
                print('PASS: 8 VI/EN × light/dark × desktop/mobile rendered fixture checks; visible switch, scoped theme, full-width hero, no horizontal overflow. No live application or providers.')
                await command('Browser.close'); return
            if os.environ.get('KD_CHECKOUT_CONTRAST') == '1':
                from CheckoutContrastVisualChecks import check_checkout_contrast
                await check_checkout_contrast(command, evaluate)
                await command('Browser.close')
                return
            if os.environ.get('KD_THEME_CHECK') == '1':
                from CustomerThemeVisualChecks import check_theme
                await check_theme(command, evaluate, server.server_port, debug_port)
            rows = []
            for width in [360, 390, 768, 1024, 1056, 1280, 1440, 1920]:
                await command('Emulation.setDeviceMetricsOverride', {'width': width, 'height': 1000, 'deviceScaleFactor': 1, 'mobile': False})
                await asyncio.sleep(.1)
                result = await evaluate('''(()=>{const img=document.querySelector('.kd-hero-image'),copy=document.querySelector('.kd-hero-content'),hero=document.querySelector('#hero');
                    const r=img.getBoundingClientRect(),c=copy.querySelector('h1,h2').getBoundingClientRect(),h=hero.getBoundingClientRect();
                    return {width:innerWidth,scroll:document.documentElement.scrollWidth,imageLoaded:img.naturalWidth>0,
                        fit:getComputedStyle(img).objectFit,inside:c.top>=h.top&&c.bottom<=h.bottom,fullWidth:Math.abs(h.width-document.documentElement.clientWidth)<=1,
                        safe:innerWidth<1200?c.top>=r.bottom-1:c.right<=r.left+1,height:h.height,
                        ctas:[...copy.querySelectorAll('a')].every(a=>{const b=a.getBoundingClientRect();return b.left>=0&&b.right<=innerWidth+1&&b.height>0&&b.bottom<=h.bottom})};})()''')
                assert result['scroll'] <= width + 1 and result['imageLoaded'] and result['fit'] == 'contain' and result['inside'] and result['fullWidth'] and result['safe'] and result['ctas'], result
                if width >= 1200: assert 750 <= result['height'] <= 850, result
                rows.append(result)
                if width == 1440:
                    shot = await command('Page.captureScreenshot', {'format': 'png'})
                    (TEMP / 'KD_HomeFive_1440.png').write_bytes(base64.b64decode(shot['data']))
            # Exercise the actual Bootstrap timer with two isolated fixture slides.
            await evaluate('''(async()=>{const slider=document.querySelector('[data-kd-slider]');
                const item=slider.querySelector('.carousel-item').cloneNode(true);item.classList.remove('active');
                slider.querySelector('.carousel-inner').append(item);bootstrap.Carousel.getInstance(slider).dispose();
                window.__heroTransitions=0;slider.addEventListener('slid.bs.carousel',()=>window.__heroTransitions++);
                (0,eval)(await (await fetch('/assets/js/home-luxury.js')).text());return true;})()''')
            await asyncio.sleep(15.5)
            transitions = await evaluate('window.__heroTransitions')
            assert transitions >= 2, 'Actual Bootstrap autoplay did not continuously advance/wrap every 7 seconds'
            print('PASS: actual Edge WOFF2/font loading, 8 responsive hero widths and real 7-second Bootstrap autoplay. ' + json.dumps(fonts))
            (TEMP / 'KD_HomeFive_Visual.json').write_text(json.dumps({'fonts': fonts, 'widths': rows}, indent=2), encoding='utf-8')
            await command('Browser.close')
    finally:
        server.shutdown(); server.server_close()
        try: process.wait(timeout=8)
        except subprocess.TimeoutExpired: process.terminate(); process.wait(timeout=5)

asyncio.run(main())
