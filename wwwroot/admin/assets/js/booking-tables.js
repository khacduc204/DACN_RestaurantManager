
        (() => {
            const tableGrid = document.getElementById('table-grid');
            const counters = document.querySelectorAll('[data-status-counter]');
            const statusModalEl = document.getElementById('tableStatusModal');
            const statusModal = statusModalEl ? new bootstrap.Modal(statusModalEl) : null;
            const statusForm = document.getElementById('tableStatusForm');
            const statusSelect = document.getElementById('statusIdField');
            const tableIdField = document.getElementById('tableIdField');
            const tableNameField = document.getElementById('tableNameField');
            const lastSyncTarget = document.getElementById('table-last-sync');
            const branchFilter = document.getElementById('branchFilter');
            const branchBlocks = document.querySelectorAll('[data-branch-block]');

            const createModalEl = document.getElementById('tableCreateModal');
            const createModal = createModalEl ? new bootstrap.Modal(createModalEl) : null;
            const createForm = document.getElementById('tableCreateForm');
            const branchSelect = document.getElementById('createBranchSelect');
            const areaSelect = document.getElementById('createAreaSelect');
            const areaOptionsElements = areaSelect ? Array.from(areaSelect.options) : [];
            const areaModalEl = document.getElementById('areaCreateModal');
            const areaModal = areaModalEl ? new bootstrap.Modal(areaModalEl) : null;
            const areaForm = document.getElementById('areaCreateForm');
            const areaBranchSelect = document.getElementById('areaBranchSelect');
            const areaTriggers = document.querySelectorAll('.js-open-area-modal');
            const editModalEl = document.getElementById('tableEditModal');
            const editModal = editModalEl ? new bootstrap.Modal(editModalEl) : null;
            const editForm = document.getElementById('tableEditForm');
            const editBranchSelect = document.getElementById('editBranchSelect');
            const editAreaSelect = document.getElementById('editAreaSelect');
            const editAreaOptions = editAreaSelect ? Array.from(editAreaSelect.options) : [];
            const editNameInput = document.getElementById('editTableName');
            const editDescriptionInput = document.getElementById('editDescription');
            const editTypeSelect = document.getElementById('editTypeSelect');
            const editStatusSelect = document.getElementById('editStatusSelect');
            const editIsActiveInput = document.getElementById('editIsActive');
            const editIdField = document.getElementById('editTableId');
            const branchFilterSelected = branchFilter?.getAttribute('data-selected') || '';

            const setLastSync = () => {
                if (!lastSyncTarget) return;
                const now = new Date();
                lastSyncTarget.textContent = now.toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' });
            };
            setLastSync();

            const applyBranchFilter = value => {
                if (!branchBlocks.length) return;
                branchBlocks.forEach(block => {
                    if (!value) {
                        block.classList.remove('d-none');
                        return;
                    }
                    const blockBranchId = block.getAttribute('data-branch-id') || '';
                    block.classList.toggle('d-none', blockBranchId !== value);
                });
                applyStatusFilter();
                recomputeCounters();
            };

            if (branchFilter) {
                if (branchFilterSelected) {
                    branchFilter.value = branchFilterSelected;
                }
                applyBranchFilter(branchFilter.value);
                branchFilter.addEventListener('change', () => {
                    const value = branchFilter.value;
                    applyBranchFilter(value);
                    const url = new URL(window.location.href);
                    if (!value) {
                        url.searchParams.delete('branchId');
                    } else {
                        url.searchParams.set('branchId', value);
                    }
                    window.history.replaceState({}, '', url);
                });
            }

            function recomputeCounters() {
                if (!tableGrid) return;
                const scopedTables = new Map();
                tableGrid.querySelectorAll('.table-card-wrapper').forEach(wrapper => {
                    const branch = wrapper.closest('[data-branch-block]');
                    if (branch?.classList.contains('d-none')) return;
                    const id = wrapper.querySelector('.table-card')?.getAttribute('data-table-id');
                    if (id) scopedTables.set(id, wrapper.getAttribute('data-status'));
                });
                counters.forEach(counter => {
                    const key = counter.getAttribute('data-status-counter');
                    if (!key) return;
                    if (key === 'all') {
                        counter.textContent = scopedTables.size;
                        return;
                    }
                    const count = Array.from(scopedTables.values()).filter(status => status === key).length;
                    counter.textContent = count;
                });
            }

            function applyStatusFilter(target) {
                target = target || document.querySelector('.filter-btn.active')?.getAttribute('data-filter') || 'all';
                tableGrid?.querySelectorAll('.table-card-wrapper').forEach(card => {
                    card.classList.toggle('d-none', target !== 'all' && card.getAttribute('data-status') !== target);
                });
            }

            const filterAreaOptions = (selectEl, optionList, branchId, preferredAreaId) => {
                if (!selectEl || !optionList.length) return;
                let firstVisible = null;
                optionList.forEach(option => {
                    if (!option.value) {
                        option.hidden = false;
                        return;
                    }
                    const optionBranch = option.getAttribute('data-branch-id') || '';
                    const visible = !branchId || !optionBranch || optionBranch === branchId;
                    option.hidden = !visible;
                    if (visible && !firstVisible) {
                        firstVisible = option;
                    }
                });
                if (preferredAreaId) {
                    selectEl.value = preferredAreaId;
                } else if (firstVisible) {
                    selectEl.value = firstVisible.value;
                } else {
                    selectEl.value = '';
                }
            };

            document.querySelectorAll('.js-open-create').forEach(trigger => {
                trigger.addEventListener('click', () => {
                    if (!createModal || !createForm) return;
                    createForm.reset();
                    const branchId = trigger.getAttribute('data-branch-id') || branchFilter?.value || '';
                    const areaId = trigger.getAttribute('data-area-id') || '';
                    if (branchSelect) {
                        branchSelect.value = branchId;
                    }
                    filterAreaOptions(areaSelect, areaOptionsElements, branchId, areaId);
                    createModal.show();
                });
            });

            branchSelect?.addEventListener('change', () => {
                filterAreaOptions(areaSelect, areaOptionsElements, branchSelect.value);
            });
            filterAreaOptions(areaSelect, areaOptionsElements, branchSelect?.value || '', areaSelect?.value || '');

            editBranchSelect?.addEventListener('change', () => {
                filterAreaOptions(editAreaSelect, editAreaOptions, editBranchSelect.value);
            });
            filterAreaOptions(editAreaSelect, editAreaOptions, editBranchSelect?.value || '', editAreaSelect?.value || '');

            areaTriggers.forEach(trigger => {
                trigger.addEventListener('click', () => {
                    if (!areaModal || !areaForm) return;
                    areaForm.reset();
                    const branchId = trigger.getAttribute('data-branch-id') || branchFilter?.value || branchSelect?.value || '';
                    if (branchId && areaBranchSelect) {
                        areaBranchSelect.value = branchId;
                    }
                    areaModal.show();
                });
            });

            tableGrid?.addEventListener('click', event => {
                const statusTrigger = event.target.closest('.js-update-status');
                if (statusTrigger && statusModal) {
                    tableIdField.value = statusTrigger.getAttribute('data-table-id');
                    tableNameField.value = statusTrigger.getAttribute('data-table-name');
                    const currentStatus = statusTrigger.getAttribute('data-current-status');
                    if (currentStatus) {
                        statusSelect.value = currentStatus;
                    }
                    statusModal.show();
                    return;
                }

                const editTrigger = event.target.closest('.js-edit-table');
                if (!editTrigger || !editModal || !editForm) return;

                editForm.reset();
                const tableId = editTrigger.getAttribute('data-table-id') || '';
                const tableName = editTrigger.getAttribute('data-table-name') || '';
                const branchId = editTrigger.getAttribute('data-branch-id') || branchFilter?.value || '';
                const areaId = editTrigger.getAttribute('data-area-id') || '';
                const typeId = editTrigger.getAttribute('data-type-id') || '';
                const statusId = editTrigger.getAttribute('data-status-id') || '';
                const description = editTrigger.getAttribute('data-description') || '';
                const isActive = editTrigger.getAttribute('data-active') !== 'false';

                if (editIdField) {
                    editIdField.value = tableId;
                }
                if (editNameInput) {
                    editNameInput.value = tableName;
                }
                if (editBranchSelect) {
                    editBranchSelect.value = branchId;
                }
                filterAreaOptions(editAreaSelect, editAreaOptions, branchId, areaId);
                if (editTypeSelect) {
                    editTypeSelect.value = typeId;
                }
                if (editStatusSelect) {
                    editStatusSelect.value = statusId;
                }
                if (editDescriptionInput) {
                    editDescriptionInput.value = description;
                }
                if (editIsActiveInput) {
                    editIsActiveInput.checked = isActive;
                }

                editModal.show();
            });

            const filters = document.querySelectorAll('.filter-btn');
            filters.forEach(btn => {
                btn.addEventListener('click', () => {
                    filters.forEach(item => item.classList.remove('active'));
                    btn.classList.add('active');
                    const target = btn.getAttribute('data-filter');
                    applyStatusFilter(target);
                });
            });

            statusForm?.addEventListener('submit', async event => {
                event.preventDefault();
                const formData = new FormData(statusForm);
                const response = await fetch(statusForm.action, {
                    method: 'POST',
                    body: formData,
                    headers: {
                        'X-Requested-With': 'XMLHttpRequest'
                    }
                });
                const result = await response.json();
                if (!result.success) {
                    alert(result.message ?? 'Không thể cập nhật trạng thái.');
                    return;
                }

                const tableId = formData.get('tableId');
                const newStatus = String(result.statusId);
                const card = document.querySelector(`.table-card[data-table-id="${tableId}"]`);
                const wrapper = card?.closest('.table-card-wrapper');
                if (card && wrapper) {
                    wrapper.setAttribute('data-status', newStatus);
                    const badge = card.querySelector('.table-status-badge');
                    if (badge) {
                        badge.textContent = result.statusName;
                        badge.className = `badge table-status-badge ${result.badgeClass}`;
                    }
                    const trigger = card.querySelector('.js-update-status');
                    trigger?.setAttribute('data-current-status', newStatus);
                    card.querySelector('.js-edit-table')?.setAttribute('data-status-id', newStatus);
                    const booking = result.table;
                    const previous = card.querySelector('.booking-pill, .booking-placeholder');
                    if (booking && previous) {
                        const content = document.createElement('div');
                        content.className = booking.hasActiveBooking ? 'booking-pill' : 'booking-placeholder';
                        if (booking.hasActiveBooking) {
                            const fields = [
                                ['pill-title', booking.bookingStatusLabel],
                                ['pill-detail', booking.customerName],
                                ['pill-detail', booking.bookingTimeFrame]
                            ];
                            if (booking.bookingNote) fields.push(['pill-note', booking.bookingNote]);
                            fields.forEach(([className, text]) => {
                                const line = document.createElement('div');
                                line.className = className;
                                line.textContent = text || '';
                                content.appendChild(line);
                            });
                        } else {
                            content.textContent = 'Chưa có khách đặt';
                        }
                        previous.replaceWith(content);
                    }
                }

                applyStatusFilter();
                recomputeCounters();
                statusModal?.hide();
                setLastSync();
            });

            createForm?.addEventListener('submit', async event => {
                event.preventDefault();
                const formData = new FormData(createForm);
                const response = await fetch(createForm.action, {
                    method: 'POST',
                    body: formData,
                    headers: {
                        'X-Requested-With': 'XMLHttpRequest'
                    }
                });
                const result = await response.json();
                if (!result.success) {
                    alert(result.message ?? 'Không thể tạo bàn mới.');
                    return;
                }

                const redirectUrl = result.redirectUrl ?? window.location.href;
                window.location.href = redirectUrl;
            });

            editForm?.addEventListener('submit', async event => {
                event.preventDefault();
                const formData = new FormData(editForm);
                const response = await fetch(editForm.action, {
                    method: 'POST',
                    body: formData,
                    headers: {
                        'X-Requested-With': 'XMLHttpRequest'
                    }
                });
                const result = await response.json();
                if (!result.success) {
                    alert(result.message ?? 'Không thể cập nhật bàn.');
                    return;
                }

                const redirectUrl = result.redirectUrl ?? window.location.href;
                window.location.href = redirectUrl;
            });

            areaForm?.addEventListener('submit', async event => {
                event.preventDefault();
                const formData = new FormData(areaForm);
                const response = await fetch(areaForm.action, {
                    method: 'POST',
                    body: formData,
                    headers: {
                        'X-Requested-With': 'XMLHttpRequest'
                    }
                });
                const result = await response.json();
                if (!result.success) {
                    alert(result.message ?? 'Không thể tạo khu vực mới.');
                    return;
                }

                const redirectUrl = result.redirectUrl ?? window.location.href;
                window.location.href = redirectUrl;
            });
        })();
    
