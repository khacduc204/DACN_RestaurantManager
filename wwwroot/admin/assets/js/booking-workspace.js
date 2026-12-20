
        (() => {
            const tablesApi = document.getElementById("bookingWorkspace").dataset.tablesApi;
            const checkInUrl = document.getElementById("bookingWorkspace").dataset.checkInUrl;
            const alertPlaceholder = document.getElementById('bookingAlert');
            const debounce = (fn, delay = 300) => {
                let timer;
                return (...args) => {
                    clearTimeout(timer);
                    timer = setTimeout(() => fn.apply(null, args), delay);
                };
            };

            const getAntiForgeryToken = () => {
                const tokenInput = document.querySelector('input[name="__RequestVerificationToken"]');
                return tokenInput?.value || '';
            };

            const showAlert = (message, type = 'success') => {
                if (!alertPlaceholder) return;
                const notice = document.createElement('div');
                notice.className = `alert alert-${type}`;
                notice.setAttribute('role', 'alert');
                notice.textContent = message;
                alertPlaceholder.replaceChildren(notice);
            };

            const reloadPage = (redirectUrl) => {
                if (redirectUrl) {
                    window.location.href = redirectUrl;
                } else {
                    window.location.reload();
                }
            };

            const submitAjaxForm = (form) => {
                if (!form) return;
                form.addEventListener('submit', async (evt) => {
                    evt.preventDefault();
                    if (form.dataset.busy === 'true') return;
                    form.dataset.busy = 'true';
                    const buttons = [...form.querySelectorAll('button[type="submit"]')];
                    buttons.forEach(button => button.disabled = true);
                    let navigating = false;
                    try {
                    const formData = new FormData(form);
                    const response = await fetch(form.action, {
                        method: 'POST',
                        body: formData
                    });

                    if (!response.ok) {
                        showAlert('Không thể xử lý yêu cầu, vui lòng thử lại.', 'danger');
                        return;
                    }

                    const result = await response.json();
                    if (result.success) {
                        navigating = true;
                        const modalRoot = form.closest('.modal');
                        if (modalRoot) {
                            const modalInstance = bootstrap.Modal.getInstance(modalRoot);
                            modalInstance?.hide();
                        }
                        showAlert('Thao tác thành công, đang tải lại dữ liệu...');
                        setTimeout(() => reloadPage(result.redirectUrl), 600);
                    } else {
                        showAlert(result.message || 'Có lỗi xảy ra', 'warning');
                    }
                    } catch (error) {
                        showAlert('Chưa xác định được kết quả. Hãy tải lại để kiểm tra trước khi gửi lại.', 'danger');
                    } finally {
                        if (!navigating) { form.dataset.busy = 'false'; buttons.forEach(button => button.disabled = false); }
                    }
                });
            };

            const buildTableOptions = (select, data) => {
                if (!select) return;
                select.innerHTML = '';
                if (!data || data.length === 0) {
                    select.innerHTML = '<option value="">Không còn bàn trống</option>';
                    return;
                }

                select.innerHTML = '<option value="">-- Chọn bàn --</option>';
                data.forEach(item => {
                    const option = document.createElement('option');
                    option.value = item.id;
                    option.textContent = `${item.name} • ${item.area || 'Khu vực ?'} • ${item.seats || '?'} ghế`;
                    select.appendChild(option);
                });
            };

            const fetchTables = async (params, select) => {
                const query = new URLSearchParams({
                    date: params.date,
                    timeSlot: params.timeSlot,
                    branchId: params.branchId || '',
                    bookingId: params.bookingId || '',
                    minSeats: params.minSeats || ''
                });

                select.innerHTML = '<option value="">Đang tải...</option>';
                try {
                    const res = await fetch(`${tablesApi}?${query.toString()}`);
                    const data = await res.json();
                    buildTableOptions(select, data);
                } catch (err) {
                    console.error(err);
                    select.innerHTML = '<option value="">Không tải được dữ liệu</option>';
                }
            };

            // Create modal table suggestions
            const createModal = document.getElementById('bookingCreateModal');
            if (createModal) {
                const form = document.getElementById('bookingCreateForm');
                const tableSelect = document.getElementById('createTableSelect');
                const dateInput = form?.querySelector('[name="BookingDate"]');
                const slotInput = form?.querySelector('[name="TimeSlot"]');
                const branchSelect = form?.querySelector('[name="BranchId"]');
                const guestsInput = form?.querySelector('[name="NumberGuests"]');

                const triggerLoad = debounce(() => {
                    if (!dateInput?.value || !slotInput?.value) return;
                    fetchTables({
                        date: dateInput.value,
                        timeSlot: slotInput.value,
                        branchId: branchSelect?.value,
                        minSeats: guestsInput?.value
                    }, tableSelect);
                }, 400);

                createModal.addEventListener('shown.bs.modal', triggerLoad);
                dateInput?.addEventListener('change', triggerLoad);
                slotInput?.addEventListener('input', triggerLoad);
                branchSelect?.addEventListener('change', triggerLoad);
                guestsInput?.addEventListener('input', triggerLoad);
                submitAjaxForm(form);
            }

            // Assign table modal
            const assignModal = document.getElementById('assignTableModal');
            if (assignModal) {
                const assignForm = document.getElementById('assignTableForm');
                const tableSelect = document.getElementById('assignTableSelect');
                submitAjaxForm(assignForm);

                document.addEventListener('click', (evt) => {
                    const target = evt.target.closest('[data-action="assign-table"]');
                    if (!target) return;

                    const bookingId = target.getAttribute('data-booking-id');
                    const date = target.getAttribute('data-date');
                    const slot = target.getAttribute('data-time-slot');
                    const branch = target.getAttribute('data-branch-id');
                    const minSeats = target.getAttribute('data-min-seats');

                    assignForm.querySelector('[name="BookingId"]').value = bookingId;
                    const modal = bootstrap.Modal.getOrCreateInstance(assignModal);
                    modal.show();
                    fetchTables({ date, timeSlot: slot, branchId: branch, bookingId, minSeats }, tableSelect);
                });
            }

            // Menu modal
            const menuModal = document.getElementById('bookingMenuModal');
            if (menuModal) {
                const menuForm = document.getElementById('bookingMenuForm');
                submitAjaxForm(menuForm);

                document.addEventListener('click', (evt) => {
                    const target = evt.target.closest('[data-action="add-menu"]');
                    if (!target) return;
                    menuForm.querySelector('[name="BookingId"]').value = target.getAttribute('data-booking-id');
                    menuForm.querySelector('[name="OrderId"]').value = target.getAttribute('data-order-id') || '';
                    bootstrap.Modal.getOrCreateInstance(menuModal).show();
                });
            }

            // Cancel modal
            const cancelModal = document.getElementById('bookingCancelModal');
            if (cancelModal) {
                const cancelForm = document.getElementById('bookingCancelForm');
                submitAjaxForm(cancelForm);

                document.addEventListener('click', (evt) => {
                    const target = evt.target.closest('[data-action="cancel-booking"]');
                    if (!target) return;
                    // Each Booking starts a separate cancellation request; an earlier
                    // no-show checkbox/reason must not leak into a future reservation.
                    cancelForm.reset();
                    cancelForm.querySelector('[name="BookingId"]').value = target.getAttribute('data-booking-id');
                    bootstrap.Modal.getOrCreateInstance(cancelModal).show();
                });
            }

            document.addEventListener('click', async evt => {
                const checkInBtn = evt.target.closest('[data-action="check-in"]');
                if (!checkInBtn) return;

                if (checkInBtn.hasAttribute('disabled')) {
                    alert('Hãy xếp bàn trước khi xác nhận khách nhận bàn.');
                    return;
                }

                if (!confirm('Xác nhận khách đã nhận bàn và bắt đầu phục vụ?')) {
                    return;
                }

                const bookingId = checkInBtn.getAttribute('data-booking-id');
                const formData = new FormData();
                formData.append('bookingId', bookingId);
                const orderId = checkInBtn.getAttribute('data-order-id');
                if (orderId) formData.append('orderId', orderId);
                const tokenValue = getAntiForgeryToken();
                if (tokenValue) {
                    formData.append('__RequestVerificationToken', tokenValue);
                }

                checkInBtn.disabled = true;

                try {
                    const response = await fetch(checkInUrl, {
                        method: 'POST',
                        body: formData
                    });
                    const result = await response.json();
                    if (!result.success) {
                        alert(result.message ?? 'Không thể cập nhật trạng thái.');
                        checkInBtn.disabled = false;
                        return;
                    }

                    if (result.redirectUrl) {
                        window.location.href = result.redirectUrl;
                    } else {
                        window.location.reload();
                    }
                } catch (error) {
                    console.error(error);
                    alert('Không thể xác nhận khách nhận bàn.');
                    checkInBtn.disabled = false;
                }
            });
        })();
    
