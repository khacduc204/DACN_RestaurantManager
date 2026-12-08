const bookingServiceConfig=document.getElementById("bookingServiceConfig").dataset;

        document.addEventListener('DOMContentLoaded', () => {
            const timerEls = document.querySelectorAll('.live-timer');
            const walkInTrigger = document.querySelector('[data-action="create-walkin"]');
            const walkInModal = document.getElementById('walkInModal');
            const walkInForm = document.getElementById('walkInForm');
            const branchSelect = walkInForm?.querySelector('[data-walkin-branch]');
            const tableSelect = walkInForm?.querySelector('[data-walkin-table]');
            const guestsInput = walkInForm?.querySelector('[data-walkin-guests]');
            const tablesApi = bookingServiceConfig.tablesApi;
            const formatDuration = (totalSeconds) => {
                const hours = Math.floor(totalSeconds / 3600);
                const minutes = Math.floor((totalSeconds % 3600) / 60);
                const seconds = Math.floor(totalSeconds % 60);
                return `${hours.toString().padStart(2, '0')}:${minutes.toString().padStart(2, '0')}:${seconds.toString().padStart(2, '0')}`;
            };

            const setTableLoadingState = (message, disabled = true) => {
                if (!tableSelect) {
                    return;
                }
                tableSelect.innerHTML = `<option value="">${message}</option>`;
                tableSelect.disabled = disabled;
            };

            const currentTimeSlot = () => {
                const now = new Date();
                const hours = now.getHours().toString().padStart(2, '0');
                const minutes = now.getMinutes().toString().padStart(2, '0');
                return `${hours}:${minutes}`;
            };

            const loadWalkInTables = async () => {
                if (!branchSelect || !tableSelect) {
                    return;
                }
                const branchId = branchSelect.value;
                if (!branchId) {
                    setTableLoadingState('Chọn chi nhánh để hiển thị bàn trống');
                    return;
                }
                const date = new Date().toISOString().slice(0, 10);
                const params = new URLSearchParams({
                    date,
                    timeSlot: currentTimeSlot(),
                    branchId,
                    minSeats: guestsInput?.value || ''
                });
                tableSelect.disabled = true;
                tableSelect.innerHTML = '<option value="">Đang tải danh sách...</option>';
                try {
                    const response = await fetch(`${tablesApi}?${params.toString()}`);
                    const tables = await response.json();
                    if (!Array.isArray(tables) || tables.length === 0) {
                        setTableLoadingState('Không còn bàn trống phù hợp', true);
                        return;
                    }
                    tableSelect.innerHTML = '<option value="">-- Chọn bàn --</option>';
                    tables.forEach(table => {
                        const option = document.createElement('option');
                        option.value = table.id;
                        const areaLabel = table.area ? ` • ${table.area}` : '';
                        const seatLabel = table.seats ? ` • ${table.seats} ghế` : '';
                        option.textContent = `${table.name}${areaLabel}${seatLabel}`;
                        tableSelect.appendChild(option);
                    });
                    tableSelect.disabled = false;
                } catch (error) {
                    console.error(error);
                    setTableLoadingState('Không thể tải danh sách bàn', true);
                }
            };

            if (timerEls.length) {
                const tick = () => {
                    const now = Date.now();
                    timerEls.forEach((el) => {
                        const start = Date.parse(el.dataset.start);
                        if (Number.isNaN(start)) {
                            return;
                        }
                        const elapsedSeconds = Math.max(0, (now - start) / 1000);
                        el.textContent = formatDuration(elapsedSeconds);
                    });
                };

                tick();
                setInterval(tick, 1000);
            }

            const highlightId = bookingServiceConfig.highlight;
            if (highlightId) {
                const highlightCard = document.querySelector(`[data-booking-card][data-booking-id="${highlightId}"]`);
                if (highlightCard) {
                    highlightCard.classList.add('order-card--focus');
                    highlightCard.scrollIntoView({ behavior: 'smooth', block: 'center' });
                    highlightCard.dataset.highlighted = 'true';
                }
            }

            if (walkInForm && walkInModal) {
                branchSelect?.addEventListener('change', loadWalkInTables);
                guestsInput?.addEventListener('change', () => {
                    if (tableSelect && !tableSelect.disabled) {
                        loadWalkInTables();
                    }
                });

                walkInTrigger?.addEventListener('click', () => {
                    const modal = bootstrap.Modal.getOrCreateInstance(walkInModal);
                    modal.show();
                    if (branchSelect?.value) {
                        loadWalkInTables();
                    } else {
                        setTableLoadingState('Chọn chi nhánh để hiển thị bàn trống');
                    }
                });

                walkInForm.addEventListener('submit', async (evt) => {
                    evt.preventDefault();
                    const formData = new FormData(walkInForm);
                    try {
                        const response = await fetch(walkInForm.action, {
                            method: 'POST',
                            body: formData
                        });
                        const result = await response.json();
                        if (!result.success) {
                            alert(result.message ?? 'Không thể tạo hoá đơn.');
                            return;
                        }
                        bootstrap.Modal.getInstance(walkInModal)?.hide();
                        if ((bookingServiceConfig.canOpen === "true") && result.redirectUrl) {
                            window.location.href = result.redirectUrl;
                        } else {
                            window.location.reload();
                        }
                    } catch (error) {
                        console.error(error);
                        alert('Không thể tạo hoá đơn.');
                    }
                });
            }
        });
    