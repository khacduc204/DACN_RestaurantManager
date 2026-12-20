
        (() => {
            function formPayload(form, Data = FormData) {
                const data = new Data(form);
                const active = form.querySelector('input[type="checkbox"][name="IsActive"]');
                if (active) data.set('IsActive', active.checked ? 'true' : 'false');
                return data;
            }
            if (typeof module !== 'undefined' && module.exports) module.exports = { formPayload };
            if (typeof document === 'undefined') return;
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

            document.addEventListener('click', event => {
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

            const notice = document.querySelector('[data-table-notice]');
            const showNotice = (message, success = false) => {
                if (!notice) return;
                notice.textContent = message;
                notice.classList.remove('d-none', 'alert-success', 'alert-danger');
                notice.classList.add(success ? 'alert-success' : 'alert-danger');
            };
            document.querySelectorAll('[data-edit-catalog]').forEach(button => {
                button.addEventListener('click', () => {
                    const isArea = button.dataset.editCatalog === 'area';
                    const modal = document.getElementById(isArea ? 'areaEditModal' : 'typeEditModal');
                    const form = modal?.querySelector('form');
                    if (!form) return;
                    form.reset();
                    const set = (name, value) => { const input = form.elements.namedItem(name); if (input) input.value = value || ''; };
                    set('Id', button.dataset.id); set(isArea ? 'AreaName' : 'TypeName', button.dataset.name);
                    set('Description', button.dataset.description);
                    if (isArea) set('BranchId', button.dataset.branch); else set('MaxSeats', button.dataset.seats);
                    form.querySelector('[name="IsActive"]').checked = button.dataset.active === 'true';
                    form.querySelector('[data-form-error]')?.classList.add('d-none');
                    bootstrap.Modal.getOrCreateInstance(modal).show();
                });
            });
            const forms = new Set([statusForm, createForm, editForm, areaForm, ...document.querySelectorAll('[data-catalog-form]')].filter(Boolean));
            forms.forEach(form => form.addEventListener('submit', async event => {
                event.preventDefault();
                if (form.dataset.saving === 'true' || !form.reportValidity()) return;
                if (form.dataset.confirm && !window.confirm(form.dataset.confirm)) return;
                const data = formPayload(form);
                const controls = Array.from(form.querySelectorAll('button[type="submit"],button:not([type])'));
                form.dataset.saving = 'true'; form.setAttribute('aria-busy', 'true');
                controls.forEach(b => b.disabled = true);
                let error = form.querySelector('[data-form-error]');
                if (!error && form.closest('.modal')) {
                    error = document.createElement('div'); error.className = 'alert alert-danger d-none mt-3';
                    error.dataset.formError = ''; error.setAttribute('role', 'alert');
                    (form.querySelector('.modal-body') || form).appendChild(error);
                }
                error?.classList.add('d-none');
                try {
                    const response = await fetch(form.action, { method: 'POST', body: data, credentials: 'same-origin', headers: { 'X-Requested-With': 'XMLHttpRequest', Accept: 'application/json' } });
                    if (!response.headers.get('content-type')?.includes('application/json'))
                        throw new Error(response.status === 403 ? 'Bạn không có quyền thao tác hoặc dữ liệu ngoài phạm vi chi nhánh.' : 'Phiên làm việc hết hạn hoặc máy chủ chưa sẵn sàng. Vui lòng tải lại trang.');
                    const result = await response.json();
                    if (!response.ok || !result.success) throw new Error(result.message || 'Không thể lưu thay đổi. Vui lòng kiểm tra lại dữ liệu.');
                    try { sessionStorage.setItem('kd-tables-notice', result.message || 'Đã lưu thay đổi.'); } catch (_) { }
                    window.location.assign(result.redirectUrl || window.location.href);
                } catch (e) {
                    const message = e.message || 'Không thể kết nối máy chủ. Vui lòng thử lại.';
                    if (error) { error.textContent = message; error.classList.remove('d-none'); } else showNotice(message);
                } finally {
                    form.dataset.saving = 'false'; form.removeAttribute('aria-busy'); controls.forEach(b => b.disabled = false);
                }
            }));
            try {
                const message = sessionStorage.getItem('kd-tables-notice');
                sessionStorage.removeItem('kd-tables-notice'); if (message) showNotice(message, true);
                const target = sessionStorage.getItem('kd-tables-tab');
                const tab = Array.from(document.querySelectorAll('[data-bs-toggle="tab"]')).find(b => b.dataset.bsTarget === target);
                if (tab) bootstrap.Tab.getOrCreateInstance(tab).show();
            } catch (_) { }
            document.querySelectorAll('[data-bs-toggle="tab"]').forEach(tab => tab.addEventListener('shown.bs.tab', () => {
                try { sessionStorage.setItem('kd-tables-tab', tab.dataset.bsTarget); } catch (_) { }
            }));
        })();
