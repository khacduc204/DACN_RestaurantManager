(() => {
    'use strict';
    const kdText = source => typeof window !== 'undefined' && window.kdL ? window.kdL.message(source) : source;

    const root = document.querySelector('.kd-ai-chat'); if (!root) return;
    const $ = q => root.querySelector(q), panel = $('.kd-ai-chat-panel'), toggle = $('.kd-ai-chat-toggle');
    const list = $('[data-ai-history]'), messages = $('.kd-ai-chat-messages'), form = $('.kd-ai-chat-form'), text = $('textarea');
    let id = '', busy = false, loaded = false, initializing = false, requestId = null, requestText = null;
    const renderedActions = new Map(), turnAnchors = new Map();
    let uiRestore = null;
    try { uiRestore = JSON.parse(sessionStorage.getItem('kd-ai-language-state') || 'null'); sessionStorage.removeItem('kd-ai-language-state'); } catch (_) { /* Storage can be unavailable. */ }
    document.addEventListener('kd-language-changing', event => {
        if (busy || initializing) { event.preventDefault(); return; }
        try { sessionStorage.setItem('kd-ai-language-state', JSON.stringify({ id, text: text.value.slice(0, 2000), open: !panel.hidden })); } catch (_) { /* Switching language does not change server-side actions. */ }
    });
    let renderedConversation = '', historyLoad = 0;
    const status = message => { $('.kd-ai-chat-status').textContent = message; };
    const token = () => form.querySelector('[name="__RequestVerificationToken"]').value;
    async function readResponse(response, path) {
        if (response.redirected || response.status === 401 || response.status === 403) throw new Error(kdText('Vui lòng đăng nhập lại tài khoản khách hàng.'));
        if (response.status === 404) throw new Error(kdText('Máy chủ chưa có chức năng AI hoặc hội thoại không thuộc tài khoản này. Nếu vừa cập nhật source, hãy chạy bản build mới.'));
        if (!(response.headers.get('content-type') || '').toLowerCase().includes('json')) throw new Error(kdText('Máy chủ trả dữ liệu không hợp lệ (HTTP ') + response.status + ') khi ' + (path === 'Send' ? kdText('gửi tư vấn') : kdText('tải lịch sử/khởi tạo AI')) + kdText('. Vui lòng kiểm tra phiên bản ứng dụng.'));
        let data; try { data = await response.json(); } catch { throw new Error(kdText('Phản hồi JSON của trợ lý chưa hợp lệ. Vui lòng tải lại.')); }
        if (!response.ok) { const error = new Error(data.message || kdText('Không thể xử lý tư vấn.')); error.code = data.code || 'HTTP_ERROR'; throw error; } return data;
    }
    async function api(path, body, json = false) {
        let response;
        try { response = await fetch('/AiChat/' + path, { method: body ? 'POST' : 'GET', credentials: 'same-origin', headers: body ? { 'Content-Type': json ? 'application/json' : 'application/x-www-form-urlencoded', 'RequestVerificationToken': token() } : {}, body: body ? (json ? JSON.stringify(body) : new URLSearchParams(body)) : undefined }); }
        catch { throw new Error(kdText('Không kết nối được ứng dụng. Kiểm tra website đang chạy và kết nối mạng; chưa có thao tác đặt đơn nào được thực hiện.')); }
        return readResponse(response, path);
    }
    function computePlacement(width, height, headerBottom, obstacles) {
        const gap = 12, top = Math.max(gap, headerBottom + 8);
        const visible = obstacles.filter(o => o.left < width && o.right > 0 && o.top < height && o.bottom > 0);
        const side = visible.length ? Math.max(...visible.map(o => width - o.left)) + gap : gap;
        const launcherRight = Math.min(Math.max(16, side), Math.max(16, width - 142));
        if (width - side - gap >= 320) return { launcherRight, right: side, bottom: 16, width: Math.min(400, width - side - gap), height: Math.max(120, Math.min(620, height - top - 16)) };
        const bottom = visible.length ? Math.max(16, height - Math.min(...visible.map(o => o.top)) + gap) : 16;
        return { launcherRight, right: gap, bottom, width: width - gap * 2, height: Math.max(100, Math.min(620, height - top - bottom)) };
    }
    function placeWidget() {
        const width = document.documentElement.clientWidth, height = window.visualViewport?.height || window.innerHeight;
        const keyboardInset = Math.max(0, window.innerHeight - height - (window.visualViewport?.offsetTop || 0));
        const obstacles = [...document.querySelectorAll('.floating-contact, .scroll-top, .back-to-top')].filter(el => { const css = getComputedStyle(el); return css.display !== 'none' && css.visibility !== 'hidden' && Number(css.opacity) !== 0; }).map(el => el.getBoundingClientRect());
        const header = document.querySelector('#header, body > header');
        const p = computePlacement(width, height, header ? Math.max(0, header.getBoundingClientRect().bottom) : 0, obstacles);
        root.style.right = p.launcherRight + 'px';
        root.style.bottom = (18 + keyboardInset) + 'px';
        for (const key of ['right', 'bottom', 'width', 'height']) root.style.setProperty('--ai-panel-' + key, (p[key] + (key === 'bottom' ? keyboardInset : 0)) + 'px');
    }
    let placementPending = false;
    function schedulePlacement() { if (placementPending) return; placementPending = true; requestAnimationFrame(() => { placementPending = false; placeWidget(); }); }
    window.addEventListener('resize', schedulePlacement, { passive: true }); window.addEventListener('scroll', schedulePlacement, { passive: true });
    window.visualViewport?.addEventListener('resize', schedulePlacement, { passive: true });
    window.visualViewport?.addEventListener('scroll', schedulePlacement, { passive: true });
    if (window.ResizeObserver) { const observer = new ResizeObserver(schedulePlacement); document.querySelectorAll('.floating-contact, #header').forEach(el => observer.observe(el)); }
    schedulePlacement();
    function empty() { renderedActions.clear(); turnAnchors.clear(); renderedConversation = ''; const el = document.createElement('div'); el.className = 'kd-ai-chat-empty'; el.textContent = kdText('Chọn hội thoại hoặc tạo mới. Bạn có thể hỏi về món, Combo, khuyến mãi, giờ mở cửa và phí giao.'); messages.replaceChildren(el); }
    // Build a small Markdown subset with DOM text nodes only. Never parse AI HTML.
    function markdown(el, content) {
        let list = null;
        for (const line of content.split(/\r?\n/)) {
            const item = line.match(/^\s*(?:[-*]|\d+\.)\s+(.+)$/), heading = line.match(/^#{1,6}\s+(.+)$/);
            let block;
            if (item) { if (!list) { list = document.createElement('ul'); el.append(list); } block = document.createElement('li'); list.append(block); }
            else { list = null; block = document.createElement(heading ? 'h4' : 'p'); el.append(block); }
            const value = item ? item[1] : heading ? heading[1] : line;
            for (const part of value.split(/(\*\*[^*]+\*\*)/g)) { const node = document.createElement(part.startsWith('**') && part.endsWith('**') ? 'strong' : 'span'); node.textContent = node.tagName.toLowerCase() === 'strong' ? part.slice(2, -2) : part; block.append(node); }
        }
    }
    function applyContext(c) {
        for (const [field, key] of [['budget','budget'],['people','people'],['branch','branchId'],['type','orderType'],['date','bookingDate'],['slot','timeSlot']]) $('[data-ai-' + field + ']').value = c?.[key] ?? '';
    }
    function message(role, content) { messages.querySelector('.kd-ai-chat-empty')?.remove(); const el = document.createElement('div'); el.className = 'kd-ai-chat-message'; el.dataset.role = String(role); if (Number(role) === 2) markdown(el, content); else el.textContent = content; messages.append(el); messages.scrollTop = messages.scrollHeight; return el; }
    async function loadHistory(selected, keepPending = false) {
        const load = ++historyLoad;
        const data = await api('History?id=' + encodeURIComponent(selected));
        const rows = Array.isArray(data) ? data : data.messages;
        if (!Array.isArray(rows)) throw new Error(kdText('Dữ liệu lịch sử hội thoại chưa hợp lệ.'));
        if (id !== selected || load !== historyLoad) return rows;
        if (renderedConversation !== selected) renderedActions.clear();
        renderedConversation = selected; turnAnchors.clear();
        applyContext(data.context);
        if (rows.length) { messages.replaceChildren(); for (const m of rows) { const el = message(m.role, m.content); const turn = m.turnRequestId || m.requestId; if (turn) { el.dataset.turnRequestId = turn; turnAnchors.set(turn, el); } } }
        else if (!keepPending) { empty(); messages.querySelector('.kd-ai-chat-empty').textContent = kdText('Hội thoại này chưa có tin nhắn đã lưu. Nhập câu hỏi để bắt đầu; lỗi Gemini trước đây không tạo ra phản hồi thành công.'); }
        renderedConversation = selected;
        actionCards(data.actions || []);
        return rows;
    }
    function actionCards(actions) {
        const money = value => new Intl.NumberFormat('vi-VN').format(value) + ' ₫';
        const unique = new Map(actions.map(a => [a.id, a]));
        for (const [key, node] of renderedActions) if (!unique.has(key)) { node.remove(); renderedActions.delete(key); }
        const positions = new Map(turnAnchors);
        for (const action of unique.values()) {
            let card = renderedActions.get(action.id);
            if (!card) { card = document.createElement('div'); card.className = 'kd-ai-chat-action'; card.dataset.aiActionId = action.id; renderedActions.set(action.id, card); }
            card.replaceChildren();
            card.dataset.turnRequestId = action.turnRequestId || '';
            const expired = new Date(action.expiresAtUtc + (/Z$|[+]\d\d:\d\d$/.test(action.expiresAtUtc) ? '' : 'Z')) <= new Date();
            const pending = action.status === 0 && !expired && action.canConfirm !== false;
            const deltas = (action.quantityChanges || []).map(c => c.name + ': ' + c.before + ' → ' + c.after).join(' · ');
            const place = () => { const anchor = positions.get(action.turnRequestId); if (anchor && anchor.parentNode === messages) anchor.after(card); else messages.append(card); positions.set(action.turnRequestId, card); };
            if (!pending) {
                const state = document.createElement('p'); state.setAttribute('role', 'status');
                state.textContent = action.status === 1 ? action.bookingId ? kdText('Đặt bàn thành công · Booking #') + action.bookingId : kdText('Đã xác nhận') : action.status === 2 ? kdText('Đã hủy đề xuất') : action.outcome === 'AI_SUPERSEDED' ? kdText('Đề xuất đã được thay thế') : action.outcome === 'AI_STALE' ? kdText('Đề xuất không còn phù hợp giỏ hàng') : kdText('Đề xuất đã hết hạn');
                card.append(state);
                if (action.status === 1) { const summary = document.createElement('p'); summary.textContent = (deltas ? deltas + ' · ' : '') + kdText('Tổng giỏ sau thay đổi: ') + money(action.goods); card.append(summary); }
                if (action.status === 1 && /^\/(Cart(?:\/BookingCheckout)?|Delivery\/Checkout|Reservations\/Details\/\d+)$/.test(action.nextUrl || '')) { const link = document.createElement('a'); link.href = action.nextUrl; link.textContent = action.bookingId ? kdText('Xem chi tiết Booking') : kdText('Tiếp tục đến checkout'); card.append(link); }
                place(); continue;
            }
            const title = document.createElement('strong'); title.textContent = action.directBooking ? kdText('Xác nhận đặt bàn · thanh toán tại nhà hàng') : ({ 1: kdText('Đề xuất giỏ hàng'), 2: kdText('Chuẩn bị đặt bàn'), 3: kdText('Chuẩn bị giao hàng') })[action.type] || kdText('Đề xuất'); card.append(title);
            const detail = document.createElement('p'), c = action.context || {};
            const branchName = [...$('[data-ai-branch]').children].find(o => String(o.value) === String(c.branchId))?.textContent;
            detail.textContent = [c.branchId ? kdText('Chi nhánh: ') + (branchName || '#' + c.branchId) : '', c.orderType === 1 ? kdText('Ăn tại nhà hàng') : c.orderType === 2 ? kdText('Giao hàng') : '', c.people ? c.people + kdText(' người') : '', c.bookingDate ? c.bookingDate.slice(0, 10) : '', c.timeSlot || '', action.promotionCode ? kdText('Mã: ') + action.promotionCode : ''].filter(Boolean).join(' · '); card.append(detail);
            for (const item of action.items || []) {
                const row = document.createElement('div'); row.className = 'kd-ai-chat-product';
                const imagePath = (item.image || '').replace(/^~\//, '/');
                if (/^\/(?!\/)/.test(imagePath) && !/[\\?#]/.test(imagePath)) { const image = document.createElement('img'); image.src = imagePath; image.alt = ''; image.loading = 'lazy'; row.append(image); }
                const line = document.createElement('span'); line.textContent = item.title + ' × ' + item.quantity + ' · ' + money(item.price * item.quantity); row.append(line); card.append(row);
            }
            if (deltas) { const changes = document.createElement('p'); changes.textContent = deltas; card.append(changes); }
            const summary = document.createElement('p'); summary.textContent = kdText('Tiền món: ') + money(action.goods) + kdText(' · Giảm: ') + money(action.discount) + kdText(' · Phí giao: ') + money(action.fee) + kdText(' · Tổng dự kiến: ') + money(action.payable); card.append(summary);
            const state = document.createElement('p'); state.setAttribute('role', 'status'); card.append(state);
            state.textContent = action.status === 1 ? kdText('Đã xác nhận') : action.status === 2 ? kdText('Đã hủy đề xuất') : action.status === 3 || expired ? kdText('Đề xuất đã hết hạn') : kdText('Chờ xác nhận · hết hạn ') + new Date(action.expiresAtUtc + (action.expiresAtUtc.endsWith('Z') ? '' : 'Z')).toLocaleTimeString(window.kdL?.language || 'vi-VN');
            const note = document.createElement('small'); note.textContent = action.notice; card.append(note);
            if (action.status === 1 && /^\/(Cart(?:\/BookingCheckout)?|Delivery\/Checkout)$/.test(action.nextUrl || '')) { const link = document.createElement('a'); link.href = action.nextUrl; link.textContent = kdText('Tiếp tục đến checkout'); card.append(link); }
            if (pending) {
                for (const [path, label] of [['ConfirmAction', kdText('Xác nhận')], ['CancelAction', kdText('Hủy đề xuất')]]) {
                    const button = document.createElement('button'); button.type = 'button'; button.textContent = path === 'ConfirmAction' && action.directBooking ? kdText('Xác nhận đặt bàn') : label; card.append(button);
                    button.addEventListener('click', async () => {
                        if (busy || id !== renderedConversation) return; const selected = id; setBusy(true); state.textContent = kdText('Đang xử lý…');
                        try {
                            const result = await api(path, { id: action.id, version: action.version, requestId: action.requestId }, true);
                            const badge = document.querySelector('#cart-count'); if (badge && Number.isSafeInteger(result.cartCount)) badge.textContent = String(result.cartCount);
                            if (id !== selected) return;
                            await loadHistory(selected); status(result.action.bookingId ? kdText('Đặt bàn thành công · Booking #') + result.action.bookingId + kdText('. Chưa thu tiền; chờ nhà hàng xác nhận/xếp bàn.') : result.action.status === 1 ? kdText('Đã cập nhật giỏ/bản nháp. Chưa tạo đơn hoặc thanh toán.') : kdText('Đã cập nhật trạng thái đề xuất.'));
                        } catch (e) { state.textContent = e.message; status(e.message); }
                        finally { setBusy(false); }
                    });
                }
            }
            place();
        }
        messages.scrollTop = messages.scrollHeight;
    }
    function cards(products) {
        for (const p of products || []) {
            const card = document.createElement('div'); card.className = 'kd-ai-chat-product';
            const imagePath = (p.image || '').replace(/^~\//, '/');
            const fallback = document.createElement('i'); fallback.className = 'bi bi-basket'; fallback.setAttribute('aria-hidden', 'true'); card.append(fallback);
            if (/^\/(?!\/)/.test(imagePath) && !/[\\?#]/.test(imagePath) && new URL(imagePath, location.origin).origin === location.origin) {
                const img = document.createElement('img'); img.src = imagePath; img.alt = p.name; img.loading = 'lazy'; fallback.hidden = true;
                img.addEventListener('error', () => { img.hidden = true; fallback.hidden = false; }, { once: true }); card.prepend(img);
            }
            const info = document.createElement('div'), name = document.createElement('strong'); name.textContent = p.name; info.append(name);
            const price = document.createElement('small'); price.textContent = new Intl.NumberFormat('vi-VN').format(p.price) + ' ₫ · ' + (p.combo ? 'Combo' : kdText('Món lẻ')); info.append(price);
            const scope = document.createElement('small'); scope.textContent = kdText(p.scope) + (p.eligible ? '' : kdText(' · Không phù hợp hình thức đã chọn')); info.append(scope);
            const link = document.createElement('a'); link.textContent = kdText('Xem trên thực đơn'); link.href = /^\/(Menu|Combo)(\/|\?|$)/.test(p.url) ? p.url : '/Menu'; info.append(link); card.append(info); messages.append(card);
        } messages.scrollTop = messages.scrollHeight;
    }
    function offers(promotions) {
        for (const p of promotions || []) {
            const card = document.createElement('div'); card.className = 'kd-ai-chat-message';
            card.textContent = kdText('Ưu đãi tham khảo: ') + p.code + ' · ' + p.name + kdText(' · giảm dự kiến ') + new Intl.NumberFormat('vi-VN').format(p.discountAmount) + kdText(' ₫. Checkout kiểm tra lại điều kiện và lượt sử dụng.');
            messages.append(card);
        }
        messages.scrollTop = messages.scrollHeight;
    }
    function setBusy(value) { root.setAttribute('aria-busy', String(value)); busy = value; form.setAttribute('aria-busy', String(value)); $('.kd-ai-chat-status').dataset.loading = String(value); root.querySelectorAll('button:not([data-ai-close]),select,input,textarea').forEach(b => b.disabled = value); }
    async function conversations() { const rows = await api('Conversations'); list.replaceChildren(new Option(kdText('Chọn hội thoại'), '')); for (const c of rows) list.add(new Option(c.title + ' · ' + new Date(c.updatedAtUtc + (c.updatedAtUtc.endsWith('Z') ? '' : 'Z')).toLocaleString(window.kdL?.language || 'vi-VN'), c.id)); if (uiRestore?.id && rows.some(c => c.id === uiRestore.id)) { id = uiRestore.id; uiRestore.id = null; uiRestore.loadHistory = true; } list.value = id; }
    async function create(preserveFilters = false) { const data = await api('New', {}); id = data.id; if (!preserveFilters) applyContext(null); empty(); requestId = null; requestText = null; await conversations(); status(kdText('Hội thoại mới. Câu hỏi được lưu sau khi che thông tin nhạy cảm.')); }
    toggle.addEventListener('click', async () => {
        panel.hidden = !panel.hidden; root.classList.toggle('is-open', !panel.hidden); toggle.setAttribute('aria-expanded', String(!panel.hidden)); if (panel.hidden) return;
        placeWidget(); text.focus(); if (loaded || initializing) return;
        initializing = true; status(kdText('Đang tải lịch sử và tùy chọn…'));
        const results = await Promise.allSettled([api('Catalog'), conversations()]);
        try {
            if (results[0].status === 'fulfilled') {
                const c = results[0].value;
                if (!Array.isArray(c.branches) || !Array.isArray(c.slots)) throw new Error(kdText('Dữ liệu tùy chọn AI chưa hợp lệ. Lịch sử vẫn được tải riêng.'));
                $('[data-ai-branch]').replaceChildren(new Option(kdText('Chưa chọn'), '')); $('[data-ai-slot]').replaceChildren(new Option(kdText('Chưa chọn'), ''));
                for (const b of c.branches) $('[data-ai-branch]').add(new Option(b.branchName, b.idBranch)); for (const s of c.slots) $('[data-ai-slot]').add(new Option(s, s));
                status(c.ready ? kdText('Chọn hội thoại hoặc tạo mới để bắt đầu.') : kdText('Gemini chưa cấu hình; lịch sử vẫn xem được.'));
            } else status(results[0].reason.message);
            if (results[1].status === 'rejected') status(kdText('Không tải được lịch sử: ') + results[1].reason.message);
            loaded = results.every(r => r.status === 'fulfilled');
            if (uiRestore?.loadHistory && id) { uiRestore.loadHistory = false; await loadHistory(id); }
        } catch (e) { status(e.message); } finally { initializing = false; }
    });
    $('[data-ai-close]').addEventListener('click', () => { panel.hidden = true; root.classList.remove('is-open'); toggle.setAttribute('aria-expanded', 'false'); toggle.focus(); });
    root.addEventListener('keydown', e => { if (e.key === 'Escape' && !panel.hidden) $('[data-ai-close]').click(); });
    $('[data-ai-new]').addEventListener('click', async () => { if (busy) return; setBusy(true); try { await create(); } catch (e) { status(e.message); } finally { setBusy(false); } });
    list.addEventListener('change', async () => { id = list.value; const selected = id; requestId = null; requestText = null; empty(); if (!selected) return; status(kdText('Đang tải hội thoại…')); try { const rows = await loadHistory(selected); if (id !== selected) return; status(rows.some(m => m.role === 2) ? kdText('Đã tải lịch sử tư vấn.') : kdText('Chưa có phản hồi AI đã lưu. Bạn có thể nhập hoặc gửi lại câu hỏi.')); } catch (e) { if (id === selected) status(e.message); } });
    $('[data-ai-archive]').addEventListener('click', async () => { if (!id || busy || !confirm(kdText('Lưu trữ hội thoại này?'))) return; setBusy(true); try { await api('Archive', { id }); id = ''; empty(); await conversations(); status(kdText('Đã lưu trữ hội thoại.')); } catch (e) { status(e.message); } finally { setBusy(false); } });
    root.querySelectorAll('[data-ai-prompt]').forEach(b => b.addEventListener('click', () => { text.value = b.dataset.aiPrompt; text.focus(); }));
    text.addEventListener('keydown', e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); form.requestSubmit(); } });
    form.addEventListener('submit', async e => {
        e.preventDefault(); if (busy || !form.reportValidity()) return;
        const input = text.value.trim(); if (!input) return;
        setBusy(true);
        try {
            if (!id) await create(true);
            const intent = { conversationId: id, text: input, budget: Number($('[data-ai-budget]').value) || null, people: Number($('[data-ai-people]').value) || null, branchId: Number($('[data-ai-branch]').value) || null, orderType: Number($('[data-ai-type]').value) || null, bookingDate: $('[data-ai-date]').value || null, timeSlot: $('[data-ai-slot]').value || null };
            const fingerprint = JSON.stringify(intent);
            if (requestText !== fingerprint || !requestId) { requestId = crypto.randomUUID(); requestText = fingerprint; }
            const payload = { ...intent, requestId };
            if (!messages.querySelector('[data-ai-request="' + requestId + '"]')) message(1, input).dataset.aiRequest = requestId;
            setBusy(true); status(kdText('AI đang tư vấn…'));
            const result = await api('Send', payload, true);
            if (result.conversationId !== id || result.requestId !== requestId || typeof result.text !== 'string' || !result.text.trim()) throw new Error(kdText('Phản hồi chưa khớp hội thoại/yêu cầu đang gửi. Câu hỏi vẫn được giữ để tải lại lịch sử.'));
            await loadHistory(id, true); cards(result.products); offers(result.promotions); text.value = ''; requestId = null; requestText = null; status(result.replay ? kdText('Đã tải câu trả lời đã lưu; không xử lý lặp.') : kdText('Đề xuất chỉ áp dụng sau khi bạn bấm Xác nhận; chưa tạo đơn hoặc thanh toán.')); await conversations();
        } catch (e) {
            let detail = e.message;
            if (id) try { await loadHistory(id, true); } catch { detail += kdText(' Chưa tải lại được lịch sử; câu hỏi vẫn ở ô nhập.'); }
            status(detail);
        } finally { setBusy(false); text.focus(); }
    });

    if (uiRestore) {
        text.value = typeof uiRestore.text === 'string' ? uiRestore.text.slice(0, 2000) : '';
        if (uiRestore.open) toggle.click();
    }
})();
