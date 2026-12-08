(() => {
    for (const form of document.querySelectorAll('#booking-form, #bookingCreateForm')) {
        const date = form.querySelector('[name="BookingDate"]');
        const clock = form.querySelector('[name="TimeSlot"]');
        if (!date || !clock) continue;
        const validate = () => {
            clock.setCustomValidity('');
            if (!date.value || !clock.value) return;
            if (!/^(?:(?:09|1[0-9]|2[0-2]):(?:00|30)|23:00)$/.test(clock.value)) {
                clock.setCustomValidity(kdText('Chọn giờ từ 09:00 đến 23:00, phút 00 hoặc 30.')); return;
            }
            const parts = Object.fromEntries(new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Ho_Chi_Minh',
                year:'numeric', month:'2-digit', day:'2-digit', hour:'2-digit', minute:'2-digit', second:'2-digit', hourCycle:'h23' })
                .formatToParts(new Date()).map(part => [part.type, part.value]));
            const [y,m,d] = date.value.split('-').map(Number), [h,min] = clock.value.split(':').map(Number);
            if (Date.UTC(y,m-1,d,h,min) < Date.UTC(+parts.year,+parts.month-1,+parts.day,+parts.hour,+parts.minute,+parts.second))
                clock.setCustomValidity(kdText('Không thể đặt bàn trong quá khứ (giờ Việt Nam).'));
        };
        date.addEventListener('change', validate); clock.addEventListener('input', validate);
        form.addEventListener('submit', event => { validate(); if(!form.checkValidity()) { event.preventDefault(); event.stopImmediatePropagation(); form.reportValidity(); } }, true);
    }
})();
