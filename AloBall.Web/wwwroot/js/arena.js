(() => {
    const trigger = document.querySelector('.menu-trigger');
    const sidebar = document.querySelector('.arena-sidebar');
    const mobileMenu = window.matchMedia('(max-width: 991px)');
    const navGroups = [...document.querySelectorAll('.primary-nav .nav-group')];

    function setGroupOpen(target, open) {
        navGroups.forEach(group => {
            const shouldOpen = group === target ? open : false;
            group.classList.toggle('is-open', shouldOpen);
            group.querySelector('.nav-group-trigger')?.setAttribute('aria-expanded', String(shouldOpen));
        });
    }

    navGroups.forEach(group => {
        const groupBtn = group.querySelector('.nav-group-trigger');
        groupBtn?.addEventListener('click', () => {
            const nextOpen = !group.classList.contains('is-open');
            setGroupOpen(group, nextOpen);
            if (!nextOpen) groupBtn.blur();
        });
        group.addEventListener('mouseenter', () => {
            if (mobileMenu.matches) return;
            navGroups.forEach(other => {
                if (other !== group && other.classList.contains('is-open')) {
                    other.classList.remove('is-open');
                    other.querySelector('.nav-group-trigger')?.setAttribute('aria-expanded', 'false');
                }
            });
        });
    });

    document.addEventListener('click', event => {
        if (!sidebar || sidebar.contains(event.target)) return;
        setGroupOpen(null, false);
    });

    function syncSidebar() {
        const hidden = mobileMenu.matches && !document.body.classList.contains('menu-open');
        if (sidebar) sidebar.inert = hidden;
        sidebar?.setAttribute('aria-hidden', String(hidden));
    }
    function setMenu(open) {
        document.body.classList.toggle('menu-open', open);
        trigger?.setAttribute('aria-expanded', String(open));
        if (open && mobileMenu.matches && !navGroups.some(g => g.classList.contains('is-open'))) {
            const preferred = navGroups.find(g => g.classList.contains('has-active')) || navGroups[0];
            if (preferred) setGroupOpen(preferred, true);
        }
        syncSidebar();
        if (open) sidebar?.querySelector('a,button')?.focus();
        else trigger?.focus();
    }
    trigger?.addEventListener('click', () => setMenu(!document.body.classList.contains('menu-open')));
    document.querySelectorAll('.sidebar-close,.sidebar-scrim').forEach(button => button.addEventListener('click', () => setMenu(false)));
    document.addEventListener('keydown', event => {
        if (event.key === 'Escape') {
            if (document.body.classList.contains('menu-open')) setMenu(false);
            else setGroupOpen(null, false);
            return;
        }
        if (!document.body.classList.contains('menu-open')) return;
        if (event.key === 'Tab') {
            const items = [...sidebar.querySelectorAll('a,button')].filter(el => el.offsetParent !== null);
            const first = items[0], last = items[items.length - 1];
            if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
            if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
        }
    });
    sidebar?.querySelectorAll('a').forEach(link => link.addEventListener('click', () => {
        setGroupOpen(null, false);
        document.body.classList.remove('menu-open');
        trigger?.setAttribute('aria-expanded', 'false');
        syncSidebar();
    }));
    mobileMenu.addEventListener('change', () => {
        setGroupOpen(null, false);
        document.body.classList.remove('menu-open');
        trigger?.setAttribute('aria-expanded', 'false');
        syncSidebar();
    });
    syncSidebar();
    document.querySelectorAll('i.bi').forEach(icon => icon.setAttribute('aria-hidden', 'true'));
    document.querySelectorAll('.btn-close:not([aria-label])').forEach(button => button.setAttribute('aria-label', 'Đóng'));
    if ('serviceWorker' in navigator) window.addEventListener('load', () => navigator.serviceWorker.register('/sw.js').catch(() => {}));

    /* ---- Hoist Bootstrap modals to document.body to escape backdrop-filter stacking contexts ---- */
    function hoistModalToBody(modalEl) {
        if (!modalEl || modalEl.parentElement === document.body) return;
        // Don't detach a modal if it sits inside an outer <form>
        if (modalEl.closest('form')) return;
        document.body.appendChild(modalEl);
    }
    document.querySelectorAll('.modal').forEach(hoistModalToBody);
    document.addEventListener('show.bs.modal', (event) => {
        hoistModalToBody(event.target);
        // Remove any stale orphaned backdrop left by rapid modal switches
        if (!document.querySelector('.modal.show')) {
            document.querySelectorAll('.modal-backdrop').forEach(b => b.remove());
        }
    }, true);
    document.addEventListener('hidden.bs.modal', () => {
        setTimeout(() => {
            if (!document.querySelector('.modal.show')) {
                document.querySelectorAll('.modal-backdrop').forEach(b => b.remove());
                document.body.classList.remove('modal-open');
                document.body.style.overflow = '';
                document.body.style.paddingRight = '';
            }
        }, 60);
    }, true);

    /* ---- Resilient Clipboard Helper (works in Zalo in-app browser & iOS Safari) ---- */
    window.aloballCopyText = function (text) {
        if (!text) return Promise.reject(new Error('Empty text'));
        if (navigator.clipboard && window.isSecureContext) {
            return navigator.clipboard.writeText(text).catch(() => fallbackExecCopy(text));
        }
        return fallbackExecCopy(text);
    };
    function fallbackExecCopy(text) {
        return new Promise((resolve, reject) => {
            try {
                const ta = document.createElement('textarea');
                ta.value = text;
                ta.setAttribute('readonly', '');
                ta.style.cssText = 'position:fixed;left:-9999px;top:-9999px;opacity:0;';
                document.body.appendChild(ta);
                ta.focus();
                ta.select();
                const ok = document.execCommand('copy');
                ta.remove();
                if (ok) resolve();
                else reject(new Error('Copy failed'));
            } catch (e) {
                reject(e);
            }
        });
    }

    /* ---- Double-Submit Protection on POST Forms (prevents accidental duplicate submissions on slow 4G) ---- */
    document.addEventListener('submit', (event) => {
        const form = event.target;
        if (!(form instanceof HTMLFormElement)) return;
        if ((form.method || '').toLowerCase() !== 'post' || form.hasAttribute('data-no-disable')) return;
        if (event.defaultPrevented) return;
        if (form.dataset.submitting === '1') {
            event.preventDefault();
            return;
        }
        form.dataset.submitting = '1';
        const btn = event.submitter || form.querySelector('button[type="submit"], input[type="submit"]');
        if (btn && !btn.disabled) {
            btn.dataset.origDisabled = '0';
            btn.disabled = true;
            btn.classList.add('is-submitting');
            setTimeout(() => {
                delete form.dataset.submitting;
                btn.disabled = false;
                btn.classList.remove('is-submitting');
            }, 8000);
        }
    });
    window.addEventListener('pageshow', () => {
        document.querySelectorAll('form[data-submitting="1"]').forEach(f => delete f.dataset.submitting);
        document.querySelectorAll('.is-submitting').forEach(b => {
            b.disabled = false;
            b.classList.remove('is-submitting');
        });
    });

    /* ---- Theme toggle ---- */
    document.querySelectorAll('.ab-theme-toggle').forEach(btn => {
        btn.addEventListener('click', () => {
            const html = document.documentElement;
            const next = html.getAttribute('data-theme') === 'dark' ? 'light' : 'dark';
            html.setAttribute('data-theme', next);
            localStorage.setItem('XBALL-theme', next);
            /* Update meta theme-color */
            const meta = document.querySelector('meta[name="theme-color"]');
            if (meta) meta.content = next === 'dark' ? '#05080B' : '#F8FAFC';
        });
    });

    /* ---- Unified Global Toast System ---- */
    window.aloballToast = function (message, tone) {
        if (!message) return;
        const region = document.getElementById('abToastRegion');
        if (!region) return;
        const toast = document.createElement('div');
        toast.className = 'ab-toast ab-toast--' + (tone || 'success');
        const icon = tone === 'warning' ? 'alert-triangle' : tone === 'info' ? 'info' : 'check-circle';
        toast.innerHTML = '<i data-lucide="' + icon + '" aria-hidden="true"></i><span></span>';
        toast.querySelector('span').textContent = message;
        region.appendChild(toast);
        requestAnimationFrame(() => toast.classList.add('is-visible'));
        setTimeout(() => {
            toast.classList.remove('is-visible');
            setTimeout(() => toast.remove(), 260);
        }, 2800);
    };

    /* ---- Universal 1-Tap Copy-to-Zalo Button Handler ---- */
    document.addEventListener('click', (event) => {
        const btn = event.target.closest('.js-copy-quick-zalo');
        if (!btn) return;
        const text = btn.getAttribute('data-zalo-text') || '';
        const toastMsg = btn.getAttribute('data-toast') || 'Đã copy mẫu tin nhắn gửi nhóm Zalo!';
        if (!text) return;
        window.aloballCopyText(text).then(() => {
            window.aloballToast(toastMsg, 'success');
        }).catch(() => {
            window.aloballToast('Không thể copy tự động. Hãy chọn và copy thủ công.', 'warning');
        });
    });

    /* ---- Instant Pitch Split & VietQR Calculator Modal ---- */
    (function initQuickSplitCalc() {
        const modalEl = document.getElementById('abQuickSplitModal');
        if (!modalEl) return;

        const elLabel = document.getElementById('abSplitMatchLabel');
        const elPitch = document.getElementById('abSplitPitchFee');
        const elWater = document.getElementById('abSplitWaterFee');
        const elRef = document.getElementById('abSplitRefFee');
        const elRatio = document.getElementById('abSplitRatio');
        const elPlayers = document.getElementById('abSplitPlayers');
        const elBank = document.getElementById('abSplitBank');
        const elAcc = document.getElementById('abSplitAccount');
        const elHolder = document.getElementById('abSplitHolder');
        const outPerPerson = document.getElementById('abSplitPerPerson');
        const outBreakdown = document.getElementById('abSplitBreakdown');
        const qrBox = document.getElementById('abSplitQrBox');
        const qrImg = document.getElementById('abSplitQrImg');
        const qrBankSummary = document.getElementById('abSplitBankSummary');
        const qrOpenLink = document.getElementById('abSplitQrOpenLink');
        const qrPlaceholder = document.getElementById('abSplitQrPlaceholder');
        const copyBtn = document.getElementById('abSplitCopyZalo');

        const qrOfflineHint = document.getElementById('abSplitQrOfflineHint');
        const clearAccBtn = document.getElementById('abSplitClearAcc');
        const elRoundUp = document.getElementById('abSplitRoundUp1000');
        const outRoundingNote = document.getElementById('abSplitRoundingNote');
        const outContextNote = document.getElementById('abSplitContextNote');
        const errPlayersEl = document.getElementById('abSplitPlayersErr');
        const DUMMY_TEST_ACCOUNTS = new Set(['0987654321', '0123456789', '1234567890', '0000000000', '1111111111', '9999999999']);

        qrImg?.addEventListener('error', () => {
            qrImg.classList.add('d-none');
            qrOfflineHint?.classList.remove('d-none');
        });
        qrImg?.addEventListener('load', () => {
            qrImg.classList.remove('d-none');
            qrOfflineHint?.classList.add('d-none');
        });

        try {
            const savedBank = localStorage.getItem('ab_split_bank');
            const savedAcc = (localStorage.getItem('ab_split_acc') || '').trim();
            const savedHolder = localStorage.getItem('ab_split_holder');
            if (savedBank && elBank) elBank.value = savedBank;
            if (savedAcc && !DUMMY_TEST_ACCOUNTS.has(savedAcc) && elAcc) {
                elAcc.value = savedAcc;
            } else if (DUMMY_TEST_ACCOUNTS.has(savedAcc)) {
                localStorage.removeItem('ab_split_acc');
            }
            if (savedHolder && elHolder) elHolder.value = savedHolder;
        } catch { }

        clearAccBtn?.addEventListener('click', () => {
            if (elAcc) elAcc.value = '';
            if (elHolder) elHolder.value = '';
            try {
                localStorage.removeItem('ab_split_acc');
                localStorage.removeItem('ab_split_holder');
            } catch { }
            render();
        });

        function fmtVnd(n) {
            return Math.round(n).toLocaleString('vi-VN') + 'đ';
        }

        function computeState() {
            const rawPitch = elPitch ? Number(elPitch.value) : 0;
            const rawWater = elWater ? Number(elWater.value) : 0;
            const rawRef = elRef ? Number(elRef.value) : 0;
            const rawPlayers = elPlayers ? Number(elPlayers.value) : 14;
            const ratio = Math.max(10, Math.min(100, Number(elRatio?.value || 100)));
            const roundUp1000 = !!(elRoundUp && elRoundUp.checked);

            const errors = [];
            const pitchInvalid = Number.isNaN(rawPitch) || rawPitch < 0;
            const waterInvalid = Number.isNaN(rawWater) || rawWater < 0;
            const refInvalid = Number.isNaN(rawRef) || rawRef < 0;
            const playersInvalid = Number.isNaN(rawPlayers) || !Number.isInteger(rawPlayers) || rawPlayers < 1 || rawPlayers > 50;

            if (pitchInvalid) errors.push('Tiền sân không được âm.');
            if (waterInvalid) errors.push('Tiền nước/phụ phí không được âm.');
            if (refInvalid) errors.push('Tiền trọng tài không được âm.');
            if (playersInvalid) errors.push('Số cầu thủ phải là số nguyên từ 1 đến 50 (không nhận 0 người).');

            const isValid = errors.length === 0;
            const pitch = pitchInvalid ? 0 : rawPitch;
            const water = waterInvalid ? 0 : rawWater;
            const ref = refInvalid ? 0 : rawRef;
            const players = playersInvalid ? 0 : rawPlayers;
            const teamTotal = isValid ? Math.round((pitch + water + ref) * (ratio / 100)) : 0;

            let perPerson = 0;
            let baseShare = 0;
            let remainderCount = 0;
            let allocatedTotal = 0;
            let surplus = 0;

            if (isValid && players > 0) {
                if (roundUp1000) {
                    perPerson = Math.ceil((teamTotal / players) / 1000) * 1000;
                    allocatedTotal = perPerson * players;
                    surplus = Math.max(0, allocatedTotal - teamTotal);
                } else {
                    baseShare = Math.floor(teamTotal / players);
                    remainderCount = teamTotal - (baseShare * players);
                    perPerson = baseShare;
                    allocatedTotal = teamTotal;
                    surplus = 0;
                }
            }

            const bank = (elBank?.value || 'MB').trim();
            const acc = (elAcc?.value || '').replace(/[^0-9A-Za-z]/g, '').trim();
            const holder = (elHolder?.value || '').trim();
            const label = (elLabel?.value || 'Kèo bóng đá').trim();
            let qrUrl = '';
            if (isValid && perPerson > 0 && acc.length >= 6) {
                const addInfo = encodeURIComponent(('XBALL ' + label).slice(0, 50));
                const accName = holder ? '&accountName=' + encodeURIComponent(holder) : '';
                qrUrl = 'https://img.vietqr.io/image/' + encodeURIComponent(bank) + '-' + encodeURIComponent(acc) + '-compact2.png?amount=' + perPerson + '&addInfo=' + addInfo + accName;
            }
            return {
                isValid, errors, pitchInvalid, waterInvalid, refInvalid, playersInvalid,
                pitch, water, ref, ratio, players, teamTotal, roundUp1000,
                perPerson, baseShare, remainderCount, allocatedTotal, surplus,
                bank, acc, holder, label, qrUrl
            };
        }

        function render() {
            const s = computeState();

            elPitch?.classList.toggle('is-invalid', s.pitchInvalid);
            elWater?.classList.toggle('is-invalid', s.waterInvalid);
            elRef?.classList.toggle('is-invalid', s.refInvalid);
            elPlayers?.classList.toggle('is-invalid', s.playersInvalid);
            if (errPlayersEl) {
                errPlayersEl.textContent = s.playersInvalid ? 'Số cầu thủ phải từ 1 đến 50 (không nhận 0 người).' : '';
                errPlayersEl.classList.toggle('d-none', !s.playersInvalid);
            }

            if (copyBtn) {
                copyBtn.disabled = !s.isValid;
            }

            if (!s.isValid) {
                if (outPerPerson) outPerPerson.textContent = '--';
                if (outBreakdown) outBreakdown.textContent = s.errors[0] || 'Dữ liệu nhập chưa hợp lệ.';
                if (outRoundingNote) outRoundingNote.classList.add('d-none');
                if (qrBox && qrPlaceholder) {
                    qrImg?.removeAttribute('src');
                    qrBox.classList.add('d-none');
                    qrPlaceholder.classList.remove('d-none');
                }
                return;
            }

            if (outPerPerson) {
                outPerPerson.textContent = (!s.roundUp1000 && s.remainderCount > 0)
                    ? fmtVnd(s.baseShare) + ' – ' + fmtVnd(s.baseShare + 1)
                    : fmtVnd(s.perPerson);
            }
            if (outBreakdown) {
                outBreakdown.textContent = 'Tổng đội trả: ' + fmtVnd(s.teamTotal) + ' (' + s.ratio + '%) · Chia ' + s.players + ' người';
            }
            if (outRoundingNote) {
                if (s.roundUp1000 && s.surplus > 0) {
                    outRoundingNote.textContent = 'Làm tròn lên 1.000đ: thu tổng ' + fmtVnd(s.allocatedTotal) + ' (dư +' + fmtVnd(s.surplus) + ' vào quỹ đội).';
                    outRoundingNote.classList.remove('d-none');
                } else if (!s.roundUp1000 && s.remainderCount > 0) {
                    const lowerCount = s.players - s.remainderCount;
                    outRoundingNote.textContent = 'Khớp 100% tổng chi (' + fmtVnd(s.teamTotal) + '): ' + lowerCount + ' người × ' + fmtVnd(s.baseShare) + ' + ' + s.remainderCount + ' người × ' + fmtVnd(s.baseShare + 1) + '.';
                    outRoundingNote.classList.remove('d-none');
                } else {
                    outRoundingNote.textContent = 'Chia chẵn khớp 100% tổng chi (' + fmtVnd(s.teamTotal) + ').';
                    outRoundingNote.classList.remove('d-none');
                }
            }

            if (s.qrUrl && qrBox && qrImg && qrPlaceholder) {
                if (qrImg.getAttribute('src') !== s.qrUrl) {
                    qrImg.classList.remove('d-none');
                    qrImg.setAttribute('src', s.qrUrl);
                }
                if (qrBankSummary) {
                    qrBankSummary.textContent = s.bank + ' · ' + s.acc + (s.holder ? ' (' + s.holder + ')' : '') + ' · ' + fmtVnd(s.perPerson);
                }
                if (qrOpenLink) qrOpenLink.setAttribute('href', s.qrUrl);
                qrBox.classList.remove('d-none');
                qrPlaceholder.classList.add('d-none');
            } else if (qrBox && qrPlaceholder) {
                qrImg?.removeAttribute('src');
                qrBox.classList.add('d-none');
                qrPlaceholder.classList.remove('d-none');
            }
            try {
                if (elBank) localStorage.setItem('ab_split_bank', s.bank);
                if (elAcc) {
                    if (s.acc && !DUMMY_TEST_ACCOUNTS.has(s.acc)) localStorage.setItem('ab_split_acc', s.acc);
                    else localStorage.removeItem('ab_split_acc');
                }
                if (elHolder) localStorage.setItem('ab_split_holder', s.holder);
            } catch { }
        }

        [elLabel, elPitch, elWater, elRef, elRatio, elPlayers, elRoundUp, elBank, elAcc, elHolder].forEach(el => {
            el?.addEventListener('input', render);
            el?.addEventListener('change', render);
        });

        document.getElementById('abSplitPlayersDec')?.addEventListener('click', () => {
            if (!elPlayers) return;
            elPlayers.value = String(Math.max(1, Number(elPlayers.value || 14) - 1));
            render();
        });
        document.getElementById('abSplitPlayersInc')?.addEventListener('click', () => {
            if (!elPlayers) return;
            elPlayers.value = String(Math.min(50, Number(elPlayers.value || 14) + 1));
            render();
        });

        const presetBtns = [...modalEl.querySelectorAll('.js-split-preset')];
        presetBtns.forEach(btn => {
            btn.addEventListener('click', () => {
                if (elPitch) elPitch.value = btn.getAttribute('data-pitch') || '650000';
                if (elWater) elWater.value = btn.getAttribute('data-water') || '0';
                if (elRef) elRef.value = '0';
                if (elPlayers) elPlayers.value = btn.getAttribute('data-players') || '14';
                if (elRatio) elRatio.value = btn.getAttribute('data-ratio') || '100';
                if (outContextNote) outContextNote.classList.add('d-none');
                presetBtns.forEach(b => b.classList.toggle('active', b === btn));
                render();
            });
        });

        copyBtn?.addEventListener('click', () => {
            const s = computeState();
            if (!s.isValid) {
                window.aloballToast(s.errors[0] || 'Vui lòng nhập dữ liệu hợp lệ trước khi copy.', 'warning');
                return;
            }
            const shareText = (!s.roundUp1000 && s.remainderCount > 0)
                ? fmtVnd(s.baseShare) + ' – ' + fmtVnd(s.baseShare + 1) + ' (khớp tổng ' + fmtVnd(s.teamTotal) + ')'
                : fmtVnd(s.perPerson) + (s.surplus > 0 ? ' (làm tròn lên 1.000đ, dư +' + fmtVnd(s.surplus) + ' vào quỹ đội)' : '');
            const lines = [
                '[XBALL] CHIA TIỀN SÂN · ' + s.label.toUpperCase(),
                '- Tiền sân: ' + fmtVnd(s.pitch) + (s.water > 0 ? ' · Nước/bóng: ' + fmtVnd(s.water) : '') + (s.ref > 0 ? ' · Trọng tài: ' + fmtVnd(s.ref) : ''),
                '- Tổng đội trả (' + s.ratio + '%): ' + fmtVnd(s.teamTotal) + ' / ' + s.players + ' anh em',
                '- MỖI NGƯỜI ĐÓNG: ' + shareText
            ];
            if (s.acc.length >= 6) {
                lines.push('- CK: ' + s.bank + ' - ' + s.acc + (s.holder ? ' (' + s.holder + ')' : ''));
                lines.push('- Ảnh VietQR: ' + s.qrUrl);
            }
            lines.push('Tạo miễn phí tại: ' + window.location.origin);
            window.aloballCopyText(lines.join('\n')).then(() => {
                window.aloballToast('Đã copy hóa đơn chia tiền sân gửi nhóm Zalo!', 'success');
            });
        });

        window.aloballOpenSplitCalc = function (opts) {
            if (opts) {
                if (opts.pitchName && elLabel) elLabel.value = opts.pitchName;
                if (opts.pitchFee != null && elPitch) elPitch.value = String(opts.pitchFee);
                // AB-15: Khi mở từ thẻ sân, phụ phí mặc định = 0 nếu chưa chọn
                if (elWater) elWater.value = String(opts.waterFee != null ? opts.waterFee : 0);
                if (elRef) elRef.value = String(opts.refFee != null ? opts.refFee : 0);
                if (opts.players != null && elPlayers) elPlayers.value = String(opts.players);
                if (elRatio) elRatio.value = String(opts.ratio != null ? opts.ratio : 100);
                if (outContextNote) {
                    if (opts.hourlyPrice) {
                        const mins = opts.durationMinutes || 90;
                        outContextNote.textContent = 'Ước tính trận ' + mins + ' phút · Đơn giá ' + fmtVnd(opts.hourlyPrice) + '/giờ · Phụ phí mặc định 0đ.';
                        outContextNote.classList.remove('d-none');
                    } else {
                        outContextNote.classList.add('d-none');
                    }
                }
            }
            render();
            if (window.bootstrap && bootstrap.Modal) {
                bootstrap.Modal.getOrCreateInstance(modalEl).show();
            }
        };

        document.addEventListener('click', (event) => {
            const trigger = event.target.closest('.js-open-split-calc');
            if (!trigger) return;
            window.aloballOpenSplitCalc({
                pitchName: trigger.getAttribute('data-pitch-name') || undefined,
                pitchFee: trigger.getAttribute('data-pitch-fee') ? Number(trigger.getAttribute('data-pitch-fee')) : undefined,
                waterFee: trigger.getAttribute('data-water') !== null ? Number(trigger.getAttribute('data-water')) : 0,
                hourlyPrice: trigger.getAttribute('data-hourly-price') ? Number(trigger.getAttribute('data-hourly-price')) : undefined,
                durationMinutes: trigger.getAttribute('data-duration-minutes') ? Number(trigger.getAttribute('data-duration-minutes')) : 90,
                players: trigger.getAttribute('data-players') ? Number(trigger.getAttribute('data-players')) : undefined
            });
        });

        render();
    })();

    /* ---- Global Ctrl+K Command Palette ---- */
    (function initCommandPalette() {
        const modalEl = document.getElementById('abCommandPaletteModal');
        const input = document.getElementById('abCmdInput');
        const list = document.getElementById('abCmdList');
        const dynamicBox = document.getElementById('abCmdDynamicSearch');
        if (!modalEl || !input || !list) return;

        function stripAccents(str) {
            return (str || '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd').replace(/Đ/g, 'D').toLowerCase();
        }

        document.addEventListener('keydown', (e) => {
            if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
                e.preventDefault();
                if (window.bootstrap && bootstrap.Modal) {
                    bootstrap.Modal.getOrCreateInstance(modalEl).show();
                }
            }
        });

        modalEl.addEventListener('shown.bs.modal', () => {
            input.value = '';
            input.dispatchEvent(new Event('input'));
            input.focus();
        });

        input.addEventListener('input', () => {
            const raw = input.value.trim();
            const norm = stripAccents(raw);
            list.querySelectorAll(':scope > .ab-cmd-item').forEach(item => {
                const kw = stripAccents((item.getAttribute('data-keywords') || '') + ' ' + item.textContent);
                item.classList.toggle('d-none', norm.length > 0 && !kw.includes(norm));
            });

            if (dynamicBox) {
                dynamicBox.classList.toggle('d-none', raw.length === 0);
                if (raw.length > 0) {
                    const enc = encodeURIComponent(raw);
                    dynamicBox.querySelectorAll('.js-cmd-term').forEach(el => { el.textContent = raw; });
                    const aLoan = document.getElementById('abCmdSearchLoan');
                    const aMatch = document.getElementById('abCmdSearchMatch');
                    const aVenue = document.getElementById('abCmdSearchVenue');
                    if (aLoan) aLoan.href = '/LoanMarket?region=' + enc;
                    if (aMatch) aMatch.href = '/Matchmaking?area=' + enc;
                    if (aVenue) aVenue.href = '/Contact?search=' + enc;
                }
            }
        });

        document.getElementById('abCmdOpenSplit')?.addEventListener('click', () => {
            if (window.bootstrap && bootstrap.Modal) {
                bootstrap.Modal.getOrCreateInstance(modalEl).hide();
            }
            setTimeout(() => {
                if (window.aloballOpenSplitCalc) window.aloballOpenSplitCalc();
            }, 180);
        });
    })();

    /* ---- Non-intrusive Mobile PWA Install Prompt ---- */
    (function initPwaInstall() {
        const bar = document.getElementById('abPwaInstallBar');
        const installBtn = document.getElementById('abPwaInstallBtn');
        const dismissBtn = document.getElementById('abPwaDismissBtn');
        if (!bar || !installBtn || !dismissBtn) return;

        let deferredPrompt = null;
        try {
            if (localStorage.getItem('ab_pwa_dismissed') === '1') return;
        } catch { }

        window.addEventListener('beforeinstallprompt', (e) => {
            e.preventDefault();
            deferredPrompt = e;
            if (window.innerWidth <= 991) {
                bar.classList.remove('d-none');
            }
        });

        installBtn.addEventListener('click', async () => {
            if (!deferredPrompt) return;
            deferredPrompt.prompt();
            try { await deferredPrompt.userChoice; } catch { }
            deferredPrompt = null;
            bar.classList.add('d-none');
        });

        dismissBtn.addEventListener('click', () => {
            bar.classList.add('d-none');
            try { localStorage.setItem('ab_pwa_dismissed', '1'); } catch { }
        });
    })();
})();
