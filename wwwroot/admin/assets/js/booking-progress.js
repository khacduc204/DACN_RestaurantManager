const bookingProgressConfig = document.getElementById("bookingProgressConfig").dataset;

        (() => {
            const tablesApi = bookingProgressConfig.tablesApi;
            const updateItemUrl = bookingProgressConfig.updateUrl;
            const assignModal = document.getElementById('assignTableModal');
            const assignForm = document.getElementById('assignTableForm');
            const assignTableSelect = document.getElementById('assignTableSelect');
            const menuModal = document.getElementById('bookingMenuModal');
            const menuForm = document.getElementById('bookingMenuForm');
            const assignTrigger = document.querySelector('[data-action="assign-table"]');
            const menuTrigger = document.querySelector('[data-action="add-menu"]');
            const bookingId = bookingProgressConfig.bookingId;
            const bookingDate = bookingProgressConfig.date;
            const timeSlot = bookingProgressConfig.timeSlot;
            const branchId = bookingProgressConfig.branchId;
            const minSeats = bookingProgressConfig.guests;
            const orderTableWrapper = document.querySelector('[data-order-table-wrapper]');
            const orderTableBody = document.querySelector('[data-order-items]');
            const emptyState = document.querySelector('[data-empty-state]');
            const orderTotalTargets = document.querySelectorAll('[data-order-total-target]');
            const tableNameTargets = document.querySelectorAll('[data-table-name]');
            const antiForgerySelector = '#assignTableForm input[name="__RequestVerificationToken"], #bookingMenuForm input[name="__RequestVerificationToken"]';
            const currencyFormatter = new Intl.NumberFormat('vi-VN');
            const formatCurrency = value => `${currencyFormatter.format(Number(value) || 0)} ₫`;
            let currentPromotionDiscount = Number(bookingProgressConfig.discount);

            const getAntiForgeryToken = () => document.querySelector(antiForgerySelector)?.value ?? '';

            const buildTableOptions = data => {
                if (!assignTableSelect) return;
                assignTableSelect.innerHTML = '';
                if (!data || !data.length) {
                    assignTableSelect.innerHTML = '<option value="">Không còn bàn trống</option>';
                    return;
                }
                assignTableSelect.innerHTML = '<option value="">-- Chọn bàn --</option>';
                data.forEach(item => {
                    const option = document.createElement('option');
                    option.value = item.id;
                    option.textContent = `${item.name} • ${item.area || 'Khu vực ?'} • ${item.seats || '?'} ghế`;
                    assignTableSelect.appendChild(option);
                });
            };

            const loadTables = async () => {
                if (!assignTableSelect) return;
                assignTableSelect.innerHTML = '<option value="">Đang tải...</option>';
                const query = new URLSearchParams({
                    date: bookingDate,
                    timeSlot,
                    branchId,
                    bookingId,
                    minSeats
                });
                try {
                    const response = await fetch(`${tablesApi}?${query.toString()}`);
                    const data = await response.json();
                    buildTableOptions(data);
                } catch (error) {
                    console.error(error);
                    assignTableSelect.innerHTML = '<option value="">Không tải được danh sách</option>';
                }
            };

            const updateTotalsDisplay = (amount, original, payable, promotionDiscount, promotionCode, redeem) => {
                const previousDiscount = currentPromotionDiscount;
                orderTotalTargets.forEach(el => {
                    el.textContent = formatCurrency(amount ?? 0);
                });
                currentPromotionDiscount = promotionDiscount ?? 0;
                if (previousDiscount !== currentPromotionDiscount) {
                    const notice = document.querySelector('[data-promotion-requote]');
                    if (notice) { notice.textContent = promotionCode ? 'Khuyến mãi đã được tính lại theo món mới. Vui lòng kiểm tra số tiền.' : 'Đơn không còn đủ điều kiện; khuyến mãi đã được gỡ. Vui lòng kiểm tra số tiền.'; notice.classList.remove('d-none'); }
                }
                document.querySelectorAll('[data-promotion-discount]').forEach(el => el.textContent = formatCurrency(currentPromotionDiscount));
                document.querySelectorAll('[data-promotion-code]').forEach(el => el.textContent = promotionCode ?? '');
                if (redeem != null) document.querySelectorAll('[data-preview-redeem]').forEach(el => el.textContent = formatCurrency(redeem));
                if (original != null) document.querySelectorAll('[data-original-total]').forEach(el => el.textContent = formatCurrency(original));
                if (payable != null) document.querySelectorAll('[data-payable-total]').forEach(el => el.textContent = formatCurrency(payable));
            };

            const toggleOrderState = () => {
                if (!orderTableWrapper || !orderTableBody || !emptyState) {
                    return;
                }
                const hasRows = orderTableBody.querySelectorAll('[data-order-row]').length > 0;
                orderTableWrapper.classList.toggle('d-none', !hasRows);
                emptyState.classList.toggle('d-none', hasRows);
            };

            const updateTableName = table => {
                const displayName = table?.name ?? table?.Name ?? 'Chưa xếp';
                tableNameTargets.forEach(el => {
                    el.textContent = displayName;
                });
            };

            const submitQuantity = async (row, forcedQty = null) => {
                if (!row) return;
                const detailId = row.getAttribute('data-detail-id');
                if (!detailId) return;
                const qtyInput = row.querySelector('[data-qty-input]');
                const remove = forcedQty === 0;
                const quantity = remove ? 1 : parseInt(qtyInput?.value ?? '0', 10);
                const token = getAntiForgeryToken();
                const formData = new FormData();
                formData.append('DetailId', detailId);
                formData.append('OrderId', bookingProgressConfig.orderId);
                formData.append('BookingId', bookingProgressConfig.bookingId);
                formData.append('Quantity', quantity);
                formData.append('Remove', remove);
                if (token) {
                    formData.append('__RequestVerificationToken', token);
                }
                try {
                    const response = await fetch(updateItemUrl, {
                        method: 'POST',
                        body: formData
                    });
                    const result = await response.json();
                    if (!result.success) {
                        alert(result.message ?? 'Không thể cập nhật món.');
                        return;
                    }
                    if (result.removed) {
                        row.remove();
                    } else if (result.item) {
                        const itemName = row.querySelector('td .fw-semibold');
                        if (itemName && result.item.name != null) itemName.textContent = result.item.name;
                        if (qtyInput) {
                            qtyInput.value = result.item.quantity;
                        }
                        const lineTotalEl = row.querySelector('[data-line-total]');
                        if (lineTotalEl) {
                            lineTotalEl.textContent = formatCurrency(result.item.lineTotal ?? 0);
                        }
                    }
                    if (result.totals) {
                        updateTotalsDisplay(result.totals.orderTotal ?? 0, result.totals.originalAmount, result.totals.payableAmount, result.totals.promotionDiscountAmount, result.totals.promotionCode, result.totals.redeemAmount);
                    }
                    toggleOrderState();
                } catch (error) {
                    console.error(error);
                    alert('Không thể cập nhật món.');
                }
            };

            const attachRowEvents = row => {
                if (!row) return;
                const qtyInput = row.querySelector('[data-qty-input]');
                row.querySelector('[data-action="qty-minus"]')?.addEventListener('click', () => {
                    if (!qtyInput) return;
                    const current = Math.max(0, (parseInt(qtyInput.value, 10) || 0) - 1);
                    qtyInput.value = current;
                });
                row.querySelector('[data-action="qty-plus"]')?.addEventListener('click', () => {
                    if (!qtyInput) return;
                    const current = Math.max(0, (parseInt(qtyInput.value, 10) || 0) + 1);
                    qtyInput.value = current;
                });
                row.querySelector('[data-action="save-item"]')?.addEventListener('click', () => submitQuantity(row));
                row.querySelector('[data-action="remove-item"]')?.addEventListener('click', () => submitQuantity(row, 0));
            };

            const buildRowElement = item => {
                if (!item) return null;
                const row = document.createElement('tr');
                row.setAttribute('data-order-row', 'true');
                row.setAttribute('data-detail-id', item.id);
                row.setAttribute('data-unit-price', item.unitPrice ?? 0);
                row.innerHTML = `
                    <td>
                        <div class="fw-semibold"></div>
                    </td>
                    <td class="text-end">${formatCurrency(item.unitPrice ?? 0)}</td>
                    <td>
                        <div class="quantity-control">
                            <button type="button" class="btn btn-light btn-sm" data-action="qty-minus"><i class="bi bi-dash"></i></button>
                            <input type="number" class="form-control form-control-sm" value="${item.quantity}" min="0" data-qty-input />
                            <button type="button" class="btn btn-light btn-sm" data-action="qty-plus"><i class="bi bi-plus"></i></button>
                        </div>
                    </td>
                    <td class="text-end"><span data-line-total>${formatCurrency(item.lineTotal ?? 0)}</span></td>
                    <td class="text-end">
                        <div class="btn-group btn-group-sm" role="group">
                            <button type="button" class="btn btn-outline-primary" data-action="save-item">Lưu</button>
                            <button type="button" class="btn btn-outline-danger" data-action="remove-item">Xoá</button>
                        </div>
                    </td>`;
                row.querySelector('td .fw-semibold').textContent = item.name ?? '';
                attachRowEvents(row);
                return row;
            };

            const upsertOrderRow = item => {
                if (!orderTableBody || !item) return;
                const existing = orderTableBody.querySelector(`[data-order-row][data-detail-id="${item.id}"]`);
                if (existing) {
                    const itemName = existing.querySelector('td .fw-semibold');
                    if (itemName && item.name != null) itemName.textContent = item.name;
                    existing.setAttribute('data-unit-price', item.unitPrice ?? existing.getAttribute('data-unit-price') ?? 0);
                    const qtyInput = existing.querySelector('[data-qty-input]');
                    if (qtyInput) {
                        qtyInput.value = item.quantity;
                    }
                    const lineTotalEl = existing.querySelector('[data-line-total]');
                    if (lineTotalEl) {
                        lineTotalEl.textContent = formatCurrency(item.lineTotal ?? 0);
                    }
                    return;
                }
                const row = buildRowElement(item);
                if (row) {
                    orderTableBody.appendChild(row);
                }
            };

            const submitAjaxForm = (form, options = {}) => {
                if (!form) return;
                const { onSuccess, onBeforeSubmit } = options;
                form.addEventListener('submit', async evt => {
                    evt.preventDefault();
                    if (onBeforeSubmit && onBeforeSubmit(form) === false) {
                        return;
                    }
                    const formData = new FormData(form);
                    try {
                        const response = await fetch(form.action, {
                            method: form.method || 'POST',
                            body: formData
                        });
                        const result = await response.json();
                        if (!result.success) {
                            alert(result.message ?? 'Có lỗi xảy ra.');
                            return;
                        }
                        if (onSuccess) {
                            onSuccess(result, form);
                            return;
                        }
                        if (result.redirectUrl) {
                            window.location.href = result.redirectUrl;
                        } else {
                            window.location.reload();
                        }
                    } catch (error) {
                        console.error(error);
                        alert('Không thể thực hiện thao tác.');
                    }
                });
            };

            submitAjaxForm(document.getElementById('checkInForm'), {
                onSuccess: result => { if (result.currentOrderUrl) window.location.href = result.currentOrderUrl; }
            });

            submitAjaxForm(assignForm, result => {
                if (result.table) {
                    updateTableName(result.table);
                }
                bootstrap.Modal.getInstance(assignModal)?.hide();
            });

            submitAjaxForm(menuForm, result => {
                if (!bookingProgressConfig.orderId && result.orderId) {
                    window.location.href = bookingProgressConfig.currentUrl + '&orderId=' + encodeURIComponent(result.orderId);
                    return;
                }
                if (result.item) {
                    upsertOrderRow(result.item);
                }
                if (result.totals) {
                    updateTotalsDisplay(result.totals.orderTotal ?? 0, result.totals.originalAmount, result.totals.payableAmount, result.totals.promotionDiscountAmount, result.totals.promotionCode, result.totals.redeemAmount);
                }
                toggleOrderState();
                bootstrap.Modal.getInstance(menuModal)?.hide();
                menuForm.reset();
                const qtyInput = menuForm.querySelector('input[name="Quantity"]');
                if (qtyInput) {
                    qtyInput.value = 1;
                }
            });

            submitAjaxForm(document.getElementById('additionalOrderForm'), {
                onSuccess: result => { window.location.href = result.redirectUrl; }
            });

            submitAjaxForm(document.getElementById('finishBookingForm'), {
                onSuccess: result => { window.location.href = result.redirectUrl; }
            });

            submitAjaxForm(document.getElementById('voidOrderForm'), {
                onBeforeSubmit: () => window.confirm('Xác nhận huỷ đơn nháp này?'),
                onSuccess: result => { window.location.href = result.redirectUrl; }
            });

            assignTrigger?.addEventListener('click', () => {
                loadTables();
                bootstrap.Modal.getOrCreateInstance(assignModal).show();
            });

            document.querySelectorAll('[data-action="add-menu"]').forEach(btn => {
                btn.addEventListener('click', () => {
                    bootstrap.Modal.getOrCreateInstance(menuModal).show();
                });
            });

            orderTableBody?.querySelectorAll('[data-order-row]').forEach(row => attachRowEvents(row));
            toggleOrderState();
        })();

