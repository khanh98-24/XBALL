/* XBALL — Minimalist Lucide Icon Runtime (1.65px stroke) */
(function () {
    'use strict';

    var LUCIDE_OPTS = { attrs: { 'stroke-width': 1.65 } };
    var pending = false;

    function refresh(root) {
        if (!window.lucide || typeof window.lucide.createIcons !== 'function') return;
        var scope = root && root.nodeType === 1 ? root : document;
        if (scope.querySelector && !scope.querySelector('[data-lucide]') && !(scope.hasAttribute && scope.hasAttribute('data-lucide'))) {
            return;
        }
        window.lucide.createIcons(LUCIDE_OPTS);
    }

    function setIcon(el, iconName, extraClasses) {
        if (!el || !iconName) return;
        var preserved = [];
        if (el.classList) {
            el.classList.forEach(function (cls) {
                if (cls !== 'lucide' && cls.indexOf('lucide-') !== 0 && cls !== 'bi' && cls.indexOf('bi-') !== 0) {
                    preserved.push(cls);
                }
            });
        }
        if (extraClasses) {
            String(extraClasses).split(/\s+/).forEach(function (cls) {
                if (cls && preserved.indexOf(cls) === -1) preserved.push(cls);
            });
        }
        var fresh = document.createElement('i');
        fresh.setAttribute('data-lucide', iconName);
        fresh.setAttribute('aria-hidden', 'true');
        if (preserved.length) fresh.className = preserved.join(' ');
        var parent = el.parentNode;
        if (parent) {
            parent.replaceChild(fresh, el);
            refresh(parent);
        }
    }

    window.abRefreshIcons = refresh;
    window.abSetIcon = setIcon;

    function scheduleRefresh() {
        if (pending) return;
        pending = true;
        requestAnimationFrame(function () {
            pending = false;
            refresh(document);
        });
    }

    function init() {
        refresh(document);
        if (typeof MutationObserver === 'function' && document.body) {
            var observer = new MutationObserver(function (mutations) {
                for (var i = 0; i < mutations.length; i++) {
                    var added = mutations[i].addedNodes;
                    for (var j = 0; j < added.length; j++) {
                        var node = added[j];
                        if (node.nodeType === 1 && ((node.hasAttribute && node.hasAttribute('data-lucide')) || (node.querySelector && node.querySelector('[data-lucide]')))) {
                            scheduleRefresh();
                            return;
                        }
                    }
                }
            });
            observer.observe(document.body, { childList: true, subtree: true });
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
