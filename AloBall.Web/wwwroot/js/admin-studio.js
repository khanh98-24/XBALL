/**
 * XBALL Command Studio — Client Interactions (CSP-Nonce Safe, Zero Inline Handlers)
 * Handles Mobile Sidebar, Global Ctrl+K Command Palette (/Admin/QuickSearch),
 * and User RBAC Slide-Over Inspector Drawer (/Admin/UserInspector/{id}).
 */
(function () {
    'use strict';

    function escapeHtml(value) {
        if (value === null || value === undefined) return '';
        return String(value)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function getCsrfToken() {
        const meta = document.querySelector('meta[name="csrf-token"]');
        return meta ? meta.getAttribute('content') || '' : '';
    }

    // -------------------------------------------------------------------------
    // 1. Mobile Sidebar Drawer
    // -------------------------------------------------------------------------
    const sidebar = document.getElementById('admSidebar');
    const scrim = document.getElementById('admScrim');
    const openSidebarBtn = document.getElementById('admOpenSidebar');
    const closeSidebarBtn = document.getElementById('admCloseSidebar');

    function setSidebar(open) {
        if (!sidebar || !scrim) return;
        sidebar.classList.toggle('is-open', open);
        scrim.classList.toggle('is-open', open);
    }

    if (openSidebarBtn) openSidebarBtn.addEventListener('click', () => setSidebar(true));
    if (closeSidebarBtn) closeSidebarBtn.addEventListener('click', () => setSidebar(false));
    if (scrim) scrim.addEventListener('click', () => setSidebar(false));

    // -------------------------------------------------------------------------
    // 2. Global Command Palette (Ctrl + K)
    // -------------------------------------------------------------------------
    const cmdModal = document.getElementById('admCmdModal');
    const cmdInput = document.getElementById('admCmdInput');
    const cmdResults = document.getElementById('admCmdResults');
    let cmdItems = [];
    let cmdSelected = 0;
    let cmdDebounce = null;

    function openCmd() {
        if (!cmdModal || !cmdInput) return;
        cmdModal.classList.add('is-open');
        cmdModal.setAttribute('aria-hidden', 'false');
        cmdInput.value = '';
        cmdSelected = 0;
        fetchCmdResults('');
        setTimeout(() => cmdInput.focus(), 20);
    }

    function closeCmd() {
        if (!cmdModal) return;
        cmdModal.classList.remove('is-open');
        cmdModal.setAttribute('aria-hidden', 'true');
    }

    async function fetchCmdResults(query) {
        if (!cmdResults) return;
        try {
            const res = await fetch('/Admin/QuickSearch?q=' + encodeURIComponent(query || ''), {
                headers: { 'Accept': 'application/json' }
            });
            if (!res.ok) {
                cmdResults.innerHTML = '<div class="adm-cmd-empty">Không thể tải kết quả tìm kiếm.</div>';
                return;
            }
            const data = await res.json();
            cmdItems = Array.isArray(data.items) ? data.items : [];
            cmdSelected = 0;
            renderCmdList();
        } catch (_) {
            cmdResults.innerHTML = '<div class="adm-cmd-empty">Lỗi kết nối tìm kiếm.</div>';
        }
    }

    function renderCmdList() {
        if (!cmdResults) return;
        if (cmdItems.length === 0) {
            cmdResults.innerHTML = '<div class="adm-cmd-empty">Không tìm thấy kết quả phù hợp.</div>';
            return;
        }
        cmdResults.innerHTML = cmdItems.map((item, idx) => `
            <a href="${escapeHtml(item.url)}" class="adm-cmd-item ${idx === cmdSelected ? 'is-selected' : ''}" data-cmd-idx="${idx}">
                <span>
                    <strong>${escapeHtml(item.title)}</strong>
                    ${item.subtitle ? `<span class="text-muted ms-2 small">${escapeHtml(item.subtitle)}</span>` : ''}
                </span>
                <span class="small text-muted">${escapeHtml(item.group)}</span>
            </a>
        `).join('');
    }

    document.querySelectorAll('[data-open-cmd]').forEach(btn => {
        btn.addEventListener('click', openCmd);
    });
    document.querySelectorAll('[data-close-cmd]').forEach(btn => {
        btn.addEventListener('click', closeCmd);
    });

    if (cmdInput) {
        cmdInput.addEventListener('input', () => {
            clearTimeout(cmdDebounce);
            cmdDebounce = setTimeout(() => fetchCmdResults(cmdInput.value.trim()), 140);
        });
    }

    document.addEventListener('keydown', (e) => {
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
            e.preventDefault();
            if (cmdModal && cmdModal.classList.contains('is-open')) closeCmd();
            else openCmd();
            return;
        }
        if (e.key === 'Escape') {
            closeCmd();
            closeDrawer();
            return;
        }
        if (cmdModal && cmdModal.classList.contains('is-open') && cmdItems.length > 0) {
            if (e.key === 'ArrowDown') {
                e.preventDefault();
                cmdSelected = (cmdSelected + 1) % cmdItems.length;
                renderCmdList();
            } else if (e.key === 'ArrowUp') {
                e.preventDefault();
                cmdSelected = (cmdSelected - 1 + cmdItems.length) % cmdItems.length;
                renderCmdList();
            } else if (e.key === 'Enter') {
                e.preventDefault();
                const target = cmdItems[cmdSelected];
                if (target && target.url) window.location.href = target.url;
            }
        }
    });

    // -------------------------------------------------------------------------
    // 3. Slide-Over Inspector Drawer (Real User RBAC & Support Operations)
    // -------------------------------------------------------------------------
    const drawer = document.getElementById('admDrawer');
    const drawerEyebrow = document.getElementById('admDrawerEyebrow');
    const drawerTitle = document.getElementById('admDrawerTitle');
    const drawerBody = document.getElementById('admDrawerBody');

    function openDrawer(eyebrow, title, bodyHtml) {
        if (!drawer) return;
        if (drawerEyebrow) drawerEyebrow.textContent = eyebrow;
        if (drawerTitle) drawerTitle.textContent = title;
        if (drawerBody) drawerBody.innerHTML = bodyHtml;
        drawer.classList.add('is-open');
        drawer.setAttribute('aria-hidden', 'false');
    }

    function closeDrawer() {
        if (!drawer) return;
        drawer.classList.remove('is-open');
        drawer.setAttribute('aria-hidden', 'true');
    }

    document.querySelectorAll('[data-close-drawer]').forEach(el => {
        el.addEventListener('click', closeDrawer);
    });

    async function inspectUser(userId) {
        openDrawer('SLIDE-OVER INSPECTOR · NGƯỜI DÙNG & RBAC', 'Đang tải...', '<div class="text-center py-5 text-muted"><div class="spinner-border spinner-border-sm me-2"></div>Đang tải dữ liệu tài khoản...</div>');
        try {
            const res = await fetch('/Admin/UserInspector/' + encodeURIComponent(userId), {
                headers: { 'Accept': 'application/json' }
            });
            if (!res.ok) {
                openDrawer('LỖI', 'Không thể tải hồ sơ', '<div class="alert alert-danger small">Không tìm thấy tài khoản hoặc bạn không đủ quyền xem.</div>');
                return;
            }
            const u = await res.json();
            const csrf = getCsrfToken();

            const roleDescriptions = [
                { val: 'Admin', label: 'Admin hệ thống', desc: 'Toàn quyền Command Studio: tài khoản, CLB, kiểm duyệt, cài đặt, sân & trọng tài' },
                { val: 'TeamLeader', label: 'Tài khoản Lãnh đội', desc: 'Tạo & quản lý CLB, điểm danh, chia tiền sân, cáp kèo, giải đấu & nâng cấp người chơi' },
                { val: 'Player', label: 'Tài khoản Người chơi', desc: 'Hồ sơ cá nhân, Miniface, tham gia CLB, điểm danh 1 chạm & đi đá ké' }
            ];

            const roleLocked = !u.canAssignRoles || u.isLastSuperAdmin;

            const roleFormHtml = `
                <form method="post" action="/Admin/UpdateUserRole" class="mb-4">
                    <input type="hidden" name="__RequestVerificationToken" value="${escapeHtml(csrf)}" />
                    <input type="hidden" name="userId" value="${escapeHtml(u.id)}" />
                    <div class="d-flex justify-content-between align-items-center mb-2">
                        <strong class="small text-uppercase">Loại tài khoản (3 vai trò)</strong>
                        ${!u.canAssignRoles ? '<span class="badge bg-warning text-dark">Chỉ Admin hệ thống</span>' : ''}
                    </div>
                    ${u.isLastSuperAdmin ? '<div class="alert alert-warning py-2 px-3 small mb-2">Khóa an toàn: Không thể hạ quyền Admin hệ thống duy nhất còn lại.</div>' : ''}
                    ${roleDescriptions.map(r => `
                        <label class="adm-role-option ${u.highestRole === r.val ? 'is-active' : ''} ${roleLocked ? 'opacity-50' : ''}">
                            <input type="radio" name="newRole" value="${r.val}" ${u.highestRole === r.val ? 'checked' : ''} ${roleLocked ? 'disabled' : ''} class="mt-1" />
                            <div>
                                <div class="fw-bold small">${r.label} <span class="text-muted font-monospace">(${r.val})</span></div>
                                <div class="text-muted" style="font-size:12px;">${r.desc}</div>
                            </div>
                        </label>
                    `).join('')}
                    ${!roleLocked ? `
                        <input type="text" name="reason" class="form-control form-control-sm mb-2" placeholder="Lý do thay đổi quyền (ghi Audit Log)..." required />
                        <button type="submit" class="btn btn-sm btn-success w-100 fw-bold">Lưu phân quyền &amp; Xoay SecurityStamp</button>
                    ` : ''}
                </form>
            `;

            const supportActionsHtml = `
                <div class="mb-4">
                    <strong class="small text-uppercase d-block mb-2">Thao tác hỗ trợ &amp; Bảo mật</strong>
                    <div class="d-grid gap-2">
                        <div class="row g-2">
                            <div class="col-6">
                                <form method="post" action="/Admin/VerifyUserContact">
                                    <input type="hidden" name="__RequestVerificationToken" value="${escapeHtml(csrf)}" />
                                    <input type="hidden" name="userId" value="${escapeHtml(u.id)}" />
                                    <input type="hidden" name="type" value="email" />
                                    <button type="submit" class="btn btn-sm btn-outline-secondary w-100" ${u.emailConfirmed ? 'disabled' : ''}>
                                        ${u.emailConfirmed ? '<i data-lucide="check" class="me-1" aria-hidden="true"></i>Email đã X.Thực' : 'Xác thực hộ Email'}
                                    </button>
                                </form>
                            </div>
                            <div class="col-6">
                                <form method="post" action="/Admin/VerifyUserContact">
                                    <input type="hidden" name="__RequestVerificationToken" value="${escapeHtml(csrf)}" />
                                    <input type="hidden" name="userId" value="${escapeHtml(u.id)}" />
                                    <input type="hidden" name="type" value="phone" />
                                    <button type="submit" class="btn btn-sm btn-outline-secondary w-100" ${u.phoneConfirmed ? 'disabled' : ''}>
                                        ${u.phoneConfirmed ? '<i data-lucide="check" class="me-1" aria-hidden="true"></i>SĐT đã X.Thực' : 'Xác thực hộ SĐT'}
                                    </button>
                                </form>
                            </div>
                        </div>
                        <form method="post" action="/Admin/ForceUserSignOut">
                            <input type="hidden" name="__RequestVerificationToken" value="${escapeHtml(csrf)}" />
                            <input type="hidden" name="userId" value="${escapeHtml(u.id)}" />
                            <button type="submit" class="btn btn-sm btn-outline-warning w-100 fw-semibold">
                                <i data-lucide="log-out" class="me-1" aria-hidden="true"></i>Ép đăng xuất khỏi mọi thiết bị
                            </button>
                        </form>
                        ${u.highestRole !== 'Admin' ? `
                            <form method="post" action="/Admin/ToggleUserLock">
                                <input type="hidden" name="__RequestVerificationToken" value="${escapeHtml(csrf)}" />
                                <input type="hidden" name="userId" value="${escapeHtml(u.id)}" />
                                <input type="hidden" name="lockAccount" value="${u.isLocked ? 'false' : 'true'}" />
                                <input type="text" name="reason" class="form-control form-control-sm mb-2" placeholder="Lý do ${u.isLocked ? 'mở khóa' : 'khóa'} tài khoản..." />
                                <button type="submit" class="btn btn-sm ${u.isLocked ? 'btn-outline-success' : 'btn-outline-danger'} w-100 fw-semibold">
                                    <i data-lucide="${u.isLocked ? 'unlock' : 'lock'}" class="me-1" aria-hidden="true"></i>${u.isLocked ? 'Mở khóa tài khoản' : 'Khóa tài khoản vĩnh viễn'}
                                </button>
                            </form>
                        ` : ''}
                    </div>
                </div>
            `;

            const auditsHtml = (u.recentAudits && u.recentAudits.length > 0)
                ? `<div class="list-group list-group-flush small">` + u.recentAudits.map(a => `
                    <div class="list-group-item px-0 py-2 bg-transparent">
                        <div class="d-flex justify-content-between">
                            <strong class="font-monospace">${escapeHtml(a.action)}</strong>
                            <span class="text-muted font-monospace">${escapeHtml(a.createdAt)}</span>
                        </div>
                        <div class="text-muted">${escapeHtml(a.actorEmail)} · ${escapeHtml(a.reason || '—')}</div>
                    </div>
                `).join('') + `</div>`
                : '<div class="small text-muted">Chưa có nhật ký quản trị nào trên tài khoản này.</div>';

            const html = `
                <div class="p-3 rounded-3 mb-3 small" style="background:var(--adm-elev);border:1px solid var(--adm-border);">
                    <div class="d-flex justify-content-between py-1"><span class="text-muted">Email</span><span class="font-monospace fw-semibold">${escapeHtml(u.email)}</span></div>
                    <div class="d-flex justify-content-between py-1"><span class="text-muted">Số điện thoại</span><span class="font-monospace">${escapeHtml(u.phoneNumber || 'Chưa cập nhật')}</span></div>
                    <div class="d-flex justify-content-between py-1"><span class="text-muted">CLB tham gia</span><span>${escapeHtml(u.teamsSummary || 'Chưa vào CLB')}</span></div>
                    <div class="d-flex justify-content-between py-1"><span class="text-muted">Số dư XB Coin</span><strong class="text-warning adm-tabular">${u.abCoinBalance} XB Coin</strong></div>
                    <div class="d-flex justify-content-between py-1"><span class="text-muted">Ngày tạo</span><span>${escapeHtml(u.createdAt)}</span></div>
                </div>
                ${roleFormHtml}
                ${supportActionsHtml}
                <div>
                    <strong class="small text-uppercase d-block mb-2">Lịch sử Kiểm toán gần đây</strong>
                    ${auditsHtml}
                </div>
            `;

            openDrawer('SLIDE-OVER INSPECTOR · NGƯỜI DÙNG & RBAC', u.fullName || u.email, html);
        } catch (_) {
            openDrawer('LỖI', 'Không thể kết nối', '<div class="alert alert-danger small">Lỗi mạng khi tải hồ sơ người dùng.</div>');
        }
    }

    document.addEventListener('click', (e) => {
        const trigger = e.target.closest('[data-inspect-user]');
        if (trigger) {
            e.preventDefault();
            const uid = trigger.getAttribute('data-inspect-user');
            if (uid) inspectUser(uid);
        }
    });

    // Auto-open user drawer if ?inspectUserId=... is in query string (e.g. from Ctrl+K!)
    const urlParams = new URLSearchParams(window.location.search);
    const autoInspect = urlParams.get('inspectUserId');
    if (autoInspect) {
        inspectUser(autoInspect);
    }
})();
