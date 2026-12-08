(() => {
    'use strict';
    const form = document.getElementById('reportFilters'), range = document.getElementById('range');
    const start = document.getElementById('startDate'), end = document.getElementById('endDate');
    [start, end].forEach(input => input?.addEventListener('change', () => { range.value = 'custom'; end.setCustomValidity(''); }));
    range?.addEventListener('change', () => end.setCustomValidity(''));
    form?.addEventListener('submit', event => {
        if (range.value === 'custom' && (!start.value || !end.value || start.value > end.value)) {
            event.preventDefault(); end.setCustomValidity('Chọn đủ ngày và bảo đảm từ ngày không sau đến ngày.'); end.reportValidity(); return;
        }
        end.setCustomValidity('');
        if (event.submitter?.formAction.includes('/Export')) return;
        form.setAttribute('aria-busy', 'true'); document.getElementById('reportLoading')?.classList.remove('d-none');
    });
    [start, end].forEach(input => input?.addEventListener('input', () => end.setCustomValidity('')));
    window.addEventListener('pageshow', () => { form?.removeAttribute('aria-busy'); document.getElementById('reportLoading')?.classList.add('d-none'); });
    const json = document.getElementById('businessChartData');
    if (!json) return;
    if (typeof Chart === 'undefined') { document.querySelectorAll('.statistics-chart').forEach(el => { el.textContent = 'Không tải được biểu đồ. Số liệu vẫn có tại bảng chi tiết.'; }); return; }
    const data = JSON.parse(json.textContent);
    const money = value => value === null || value === undefined ? 'Chưa đủ dữ liệu' : new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND' }).format(value);
    const options = { responsive: true, maintainAspectRatio: false, interaction: { mode: 'index', intersect: false },
        plugins: { legend: { position: 'bottom', labels: { usePointStyle: true, boxWidth: 8 } }, tooltip: { callbacks: { label: c => `${c.dataset.label}: ${money(c.raw)}` } } },
        scales: { y: { ticks: { callback: value => new Intl.NumberFormat('vi-VN', { notation: 'compact' }).format(value) + ' ₫' }, grid: { color: '#edf0f4' } }, x: { grid: { display: false }, ticks: { maxTicksLimit: 12 } } } };
    const series = (label, key, color) => ({ label, data: data.Timeline.map(p => p[key]), borderColor: color, backgroundColor: color, borderWidth: 2, pointRadius: 1, tension: .15, spanGaps: false });
    new Chart(document.getElementById('businessRevenue'), { type: 'line', data: { labels: data.Timeline.map(p => p.Label), datasets: [series('Doanh thu thuần', 'Revenue', '#3e6687'), series('Giá vốn', 'Cogs', '#a17b43'), series('Lợi nhuận gộp', 'GrossProfit', '#3e8066')] }, options });
    const bars = (id, rows, label) => new Chart(document.getElementById(id), { type: 'bar', data: { labels: rows.map(r => r.Label), datasets: [{ label, data: rows.map(r => r.Amount), backgroundColor: '#6b859c', borderRadius: 4, maxBarThickness: 36 }] }, options });
    bars('branchRevenue', data.Branches, 'Doanh thu chi nhánh'); bars('paymentRevenue', data.Methods, 'Doanh thu theo phương thức');
})();
