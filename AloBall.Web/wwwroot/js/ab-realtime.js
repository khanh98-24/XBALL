(function () {
    'use strict';

    if (typeof window === 'undefined') return;

    const listeners = {
        ScoreUpdated: [],
        GoalEventsUpdated: [],
        AttendanceUpdated: [],
        AttendanceNudge: [],
        TeamPollUpdated: []
    };

    let connection = null;
    let startPromise = null;
    const joinedMatchIds = new Set();
    const joinedSessionIds = new Set();
    const joinedTeamIds = new Set();
    let joinedGlobal = false;

    function showToast(title, body, opts) {
        opts = opts || {};
        let container = document.getElementById('abRealtimeToastContainer');
        if (!container) {
            container = document.createElement('div');
            container.id = 'abRealtimeToastContainer';
            container.className = 'toast-container position-fixed bottom-0 end-0 p-3';
            container.style.zIndex = '1090';
            document.body.appendChild(container);
        }

        const variant = opts.variant || 'dark';
        const el = document.createElement('div');
        el.className = `toast align-items-center text-bg-${variant} border-0 shadow-lg mb-2`;
        el.setAttribute('role', 'status');
        el.setAttribute('aria-live', 'polite');

        const linkHtml = opts.actionUrl
            ? `<div class="mt-2"><a href="${opts.actionUrl}" class="btn btn-sm btn-light fw-bold">${opts.actionLabel || 'Mở ngay'}</a></div>`
            : '';

        el.innerHTML = `
            <div class="d-flex">
                <div class="toast-body">
                    <div class="fw-bold small">${title}</div>
                    <div class="small opacity-90">${body}</div>
                    ${linkHtml}
                </div>
                <button type="button" class="btn-close btn-close-white me-2 m-auto" data-bs-dismiss="toast" aria-label="Đóng"></button>
            </div>
        `;
        container.appendChild(el);

        if (window.bootstrap && window.bootstrap.Toast) {
            const toast = new window.bootstrap.Toast(el, { delay: opts.delay || 5500 });
            el.addEventListener('hidden.bs.toast', () => el.remove());
            toast.show();
        } else {
            el.classList.add('show');
            setTimeout(() => el.remove(), opts.delay || 5500);
        }
    }

    function updateGlobalScoreElements(payload) {
        if (!payload || !payload.matchId) return;
        const nodes = document.querySelectorAll(`[data-live-match-id="${payload.matchId}"]`);
        nodes.forEach((el) => {
            const sep = el.getAttribute('data-live-sep') || ' : ';
            el.textContent = `${payload.scoreA}${sep}${payload.scoreB}`;
            el.classList.remove('bg-light', 'text-dark', 'border');
            el.classList.add('score-pill');
            el.style.transition = 'transform 0.25s ease';
            el.style.transform = 'scale(1.12)';
            setTimeout(() => { el.style.transform = 'scale(1)'; }, 350);
        });
    }

    function ensureConnection() {
        if (connection) return connection;
        if (!window.signalR || !window.signalR.HubConnectionBuilder) return null;

        connection = new window.signalR.HubConnectionBuilder()
            .withUrl('/hubs/match-score')
            .withAutomaticReconnect({
                nextRetryDelayInMilliseconds(ctx) {
                    const delays = [0, 1500, 3000, 5000, 8000];
                    return delays[Math.min(ctx.previousRetryCount, delays.length - 1)];
                }
            })
            .configureLogging(window.signalR.LogLevel.Warning)
            .build();

        connection.on('ScoreUpdated', (payload) => {
            updateGlobalScoreElements(payload);
            listeners.ScoreUpdated.forEach((fn) => { try { fn(payload); } catch (_) { } });
        });

        connection.on('GoalEventsUpdated', (payload) => {
            listeners.GoalEventsUpdated.forEach((fn) => { try { fn(payload); } catch (_) { } });
        });

        connection.on('AttendanceUpdated', (payload) => {
            listeners.AttendanceUpdated.forEach((fn) => { try { fn(payload); } catch (_) { } });
        });

        connection.on('AttendanceNudge', (payload) => {
            listeners.AttendanceNudge.forEach((fn) => { try { fn(payload); } catch (_) { } });
            if (payload) {
                showToast(
                    payload.title || 'Nhắc bình chọn ra sân',
                    payload.message || 'Lãnh đội vừa nhắc bạn xác nhận lịch ra sân!',
                    {
                        variant: 'primary',
                        actionUrl: payload.url || null,
                        actionLabel: 'Bình chọn ngay',
                        delay: 9000
                    }
                );
            }
        });

        connection.on('TeamPollUpdated', (payload) => {
            listeners.TeamPollUpdated.forEach((fn) => { try { fn(payload); } catch (_) { } });
        });

        connection.onreconnected(() => {
            rejoinAll();
            listeners.TeamPollUpdated.forEach((fn) => { try { fn({ eventType: 'reconnected' }); } catch (_) { } });
        });

        connection.onclose(() => {
            startPromise = null;
            setTimeout(() => { start(); }, 3000);
        });

        document.addEventListener('visibilitychange', () => {
            if (document.visibilityState === 'visible') {
                start().then(() => rejoinAll());
            }
        });

        return connection;
    }

    async function start() {
        const conn = ensureConnection();
        if (!conn) return null;
        if (conn.state === window.signalR.HubConnectionState.Connected) return conn;
        if (!startPromise) {
            startPromise = conn.start()
                .then(() => rejoinAll())
                .catch(() => { startPromise = null; });
        }
        await startPromise;
        return conn;
    }

    async function rejoinAll() {
        if (!connection || connection.state !== window.signalR.HubConnectionState.Connected) return;
        if (joinedGlobal) {
            try { await connection.invoke('JoinGlobalScoreboard'); } catch (_) { }
        }
        for (const matchId of joinedMatchIds) {
            try { await connection.invoke('JoinMatch', matchId); } catch (_) { }
        }
        for (const sessionId of joinedSessionIds) {
            try { await connection.invoke('JoinAttendanceSession', sessionId); } catch (_) { }
        }
        for (const teamId of joinedTeamIds) {
            try { await connection.invoke('JoinTeam', teamId); } catch (_) { }
        }
    }

    window.AloBallRealtime = {
        showToast,
        start,
        isConnected() {
            return !!(connection && window.signalR && connection.state === window.signalR.HubConnectionState.Connected);
        },
        on(eventName, handler) {
            if (listeners[eventName]) listeners[eventName].push(handler);
        },
        async joinMatch(matchId) {
            if (!matchId) return;
            joinedMatchIds.add(matchId);
            const conn = await start();
            if (conn && conn.state === window.signalR.HubConnectionState.Connected) {
                try { await conn.invoke('JoinMatch', matchId); } catch (_) { }
            }
        },
        async joinAttendanceSession(sessionId) {
            if (!sessionId) return;
            joinedSessionIds.add(sessionId);
            const conn = await start();
            if (conn && conn.state === window.signalR.HubConnectionState.Connected) {
                try { await conn.invoke('JoinAttendanceSession', sessionId); } catch (_) { }
            }
        },
        async joinTeam(teamId) {
            if (!teamId) return;
            joinedTeamIds.add(teamId);
            const conn = await start();
            if (conn && conn.state === window.signalR.HubConnectionState.Connected) {
                try { await conn.invoke('JoinTeam', teamId); } catch (_) { }
            }
        },
        async joinGlobalScoreboard() {
            joinedGlobal = true;
            const conn = await start();
            if (conn && conn.state === window.signalR.HubConnectionState.Connected) {
                try { await conn.invoke('JoinGlobalScoreboard'); } catch (_) { }
            }
        }
    };
    window.XballRealtime = window.AloBallRealtime;

    document.addEventListener('DOMContentLoaded', () => {
        const hasGlobalScores = document.querySelector('[data-live-match-id]');
        const isAuthenticated = document.body && document.body.getAttribute('data-authenticated') === 'true';
        if (hasGlobalScores) {
            window.AloBallRealtime.joinGlobalScoreboard();
        } else if (isAuthenticated) {
            start();
        }
    });
})();
