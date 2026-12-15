/**
 * XBALL Nationwide Vietnam Football Pitch Radar
 * - Self-hosted Leaflet 1.9.4 + MarkerCluster 1.5.3 (zero unpkg CDN failure)
 * - Complete 63 Provinces & Nationwide Vietnam Football Pitch Database (/data/vietnam-pitches.json)
 * - Server-side OSM Overpass & Vietnam Geocode Proxy (/api/pitches/nearby, /api/pitches/geocode)
 * - Automatic Multi-Provider Tile Failover (Google Vietnam -> Carto Voyager -> OSM Standard)
 * - Real Road Turn-by-Turn Routing via OSRM
 */
(function () {
    'use strict';

    var EARTH_RADIUS_KM = 6371.0088;
    var DEFAULT_CENTER = { lat: 21.0245, lng: 105.8018, label: 'Hà Nội' };
    var VIETNAM_CENTER = { lat: 16.05, lng: 106.35, zoom: 6 };

    function toRad(deg) { return deg * (Math.PI / 180); }

    function haversineKm(lat1, lng1, lat2, lng2) {
        var dLat = toRad(lat2 - lat1);
        var dLng = toRad(lng2 - lng1);
        var r1 = toRad(lat1);
        var r2 = toRad(lat2);
        var a = Math.sin(dLat / 2) * Math.sin(dLat / 2) +
            Math.cos(r1) * Math.cos(r2) * Math.sin(dLng / 2) * Math.sin(dLng / 2);
        return Math.round(EARTH_RADIUS_KM * 2 * Math.atan2(Math.sqrt(a), Math.sqrt(Math.max(0, 1 - a))) * 10) / 10;
    }

    function escapeHtml(str) {
        if (!str) return '';
        return String(str)
            .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    function normalizeVi(str) {
        return String(str || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd');
    }

    function formatVndShort(price) {
        if (!price || isNaN(price)) return '';
        var n = Number(price);
        if (n >= 1000000) return (n / 1000000).toFixed(1).replace(/\.0$/, '') + 'tr';
        if (n >= 1000) return Math.round(n / 1000) + 'k';
        return String(n);
    }

    function createPartnerPinIcon(price) {
        var priceTag = price ? '<span class="XBALL-pitch-pin-price">' + escapeHtml(formatVndShort(price)) + '</span>' : '';
        var svg =
            '<svg width="30" height="38" viewBox="0 0 32 40" fill="none" xmlns="http://www.w3.org/2000/svg">' +
            '<path d="M16 1C7.716 1 1 7.716 1 16C1 26.8 16 39 16 39C16 39 31 26.8 31 16C31 7.716 24.284 1 16 1Z" fill="#059669" stroke="#FFFFFF" stroke-width="2"/>' +
            '<circle cx="16" cy="15.5" r="7" fill="#FFFFFF"/>' +
            '<path d="M16 11L19.2 13.4L18 17.4H14L12.8 13.4L16 11Z" fill="#064E3B"/>' +
            '</svg>';
        return L.divIcon({
            className: 'XBALL-pitch-pin-wrap',
            html: '<div class="XBALL-pitch-pin">' + priceTag + svg + '</div>',
            iconSize: [42, 48],
            iconAnchor: [21, 46],
            popupAnchor: [0, -44]
        });
    }

    function createVnPitchPinIcon(isStadium) {
        var fill = isStadium ? '#2563EB' : '#EA580C';
        var svg =
            '<svg width="24" height="31" viewBox="0 0 32 40" fill="none" xmlns="http://www.w3.org/2000/svg">' +
            '<path d="M16 1C7.716 1 1 7.716 1 16C1 26.8 16 39 16 39C16 39 31 26.8 31 16C31 7.716 24.284 1 16 1Z" fill="' + fill + '" stroke="#FFFFFF" stroke-width="2.2"/>' +
            '<circle cx="16" cy="15.5" r="5.8" fill="#FFFFFF"/>' +
            '<circle cx="16" cy="15.5" r="2.7" fill="' + fill + '"/>' +
            '</svg>';
        return L.divIcon({
            className: 'XBALL-pitch-pin-wrap',
            html: '<div class="XBALL-pitch-pin">' + svg + '</div>',
            iconSize: [24, 31],
            iconAnchor: [12, 30],
            popupAnchor: [0, -28]
        });
    }

    function createUserPinIcon() {
        return L.divIcon({
            className: 'XBALL-user-pin-wrap',
            html: '<div class="XBALL-user-pin" title="Vị trí của bạn (kéo để đổi tâm quét)"><span class="user-pulse"></span><span class="user-core"></span></div>',
            iconSize: [22, 22],
            iconAnchor: [11, 11]
        });
    }

    function initPitchRadarMap() {
        var mapEl = document.getElementById('aloballPitchRadarMap');
        var dataEl = document.getElementById('aloballVenueMapData');
        var statusTextEl = document.getElementById('radarGpsStatusText');
        var gpsDotEl = document.getElementById('radarGpsDot');
        var telemetryEl = document.getElementById('radarTelemetryText');
        if (!mapEl || !dataEl) return;

        if (typeof L === 'undefined') {
            if (statusTextEl) statusTextEl.textContent = 'Không thể khởi tạo thư viện bản đồ. Hãy tải lại trang.';
            return;
        }

        try {
            runRadarApp(mapEl, dataEl, statusTextEl, gpsDotEl, telemetryEl);
        } catch (err) {
            if (statusTextEl) statusTextEl.textContent = 'Bản đồ gặp sự cố tạm thời. Vui lòng tải lại trang.';
            if (window.console && console.warn) console.warn('XBALL radar init error:', err);
        }
    }

    function runRadarApp(mapEl, dataEl, statusTextEl, gpsDotEl, telemetryEl) {
        var config = {};
        try { config = JSON.parse(dataEl.textContent || '{}'); } catch (e) { config = {}; }

        var partnerVenues = Array.isArray(config.venues) ? config.venues : [];
        var provinces = [];
        var vnStaticPitches = [];
        var liveOsmPitches = [];
        var liveFetchedCells = {};
        var liveAbortCtrl = null;

        var state = {
            userLat: DEFAULT_CENTER.lat,
            userLng: DEFAULT_CENTER.lng,
            hasRealGps: false,
            userPinnedLocation: false,
            locationLabel: DEFAULT_CENTER.label,
            radiusKm: 15, // 5 | 15 | 30 | 0 (All Vietnam)
            sourceFilter: 'all', // 'all' | 'partner' | 'vn'
            layerKey: 'roadmap'
        };

        var map = L.map(mapEl, {
            center: [state.userLat, state.userLng],
            zoom: 12,
            zoomControl: false,
            scrollWheelZoom: true,
            preferCanvas: true
        });

        L.control.scale({ metric: true, imperial: false, maxWidth: 110 }).addTo(map);

        // Same-origin CDN-cached tile layers (auto Google VN -> Carto -> OSM failover on server)
        var tileLayers = {
            roadmap: L.tileLayer('/api/pitches/tile/roadmap/{z}/{x}/{y}.png', {
                maxZoom: 20,
                attribution: '&copy; Google Maps · OpenStreetMap · XBALL'
            }),
            hybrid: L.tileLayer('/api/pitches/tile/hybrid/{z}/{x}/{y}.png', {
                maxZoom: 20,
                attribution: '&copy; Google Satellite · XBALL'
            }),
            dark: L.tileLayer('/api/pitches/tile/dark/{z}/{x}/{y}.png', {
                maxZoom: 20,
                attribution: '&copy; OpenStreetMap &copy; CARTO'
            }),
            osm: L.tileLayer('/api/pitches/tile/osm/{z}/{x}/{y}.png', {
                maxZoom: 19,
                attribution: '&copy; OpenStreetMap contributors'
            })
        };

        var currentTileLayer = tileLayers.roadmap.addTo(map);
        var tileErrorCount = 0;
        var failoverTriggered = false;

        function attachTileFailover(layer) {
            layer.on('tileerror', function () {
                tileErrorCount++;
                if (!failoverTriggered && tileErrorCount >= 4 && currentTileLayer !== tileLayers.osm) {
                    failoverTriggered = true;
                    switchTileLayer('osm', true);
                }
            });
        }
        attachTileFailover(tileLayers.roadmap);
        attachTileFailover(tileLayers.hybrid);
        attachTileFailover(tileLayers.dark);

        function switchTileLayer(key, silent) {
            if (!tileLayers[key] || key === state.layerKey) return;
            map.removeLayer(currentTileLayer);
            currentTileLayer = tileLayers[key].addTo(map);
            state.layerKey = key;
            var sel = document.getElementById('radarLayerSelect');
            if (sel && sel.value !== key) sel.value = key;
            if (!silent) tileErrorCount = 0;
        }

        // Layers: Radar Ring, User Pin, Route Polyline, Partner Layer, Clustered Nationwide Vietnam Layer
        var ringLayer = L.layerGroup().addTo(map);
        var userLayer = L.layerGroup().addTo(map);
        var routeLayer = L.layerGroup().addTo(map);
        var partnerLayer = L.layerGroup().addTo(map);
        var vnClusterLayer = (typeof L.markerClusterGroup === 'function')
            ? L.markerClusterGroup({
                maxClusterRadius: 48,
                spiderfyOnMaxZoom: true,
                showCoverageOnHover: false,
                disableClusteringAtZoom: 15,
                iconCreateFunction: function (cluster) {
                    var count = cluster.getChildCount();
                    var size = count >= 100 ? 44 : count >= 25 ? 38 : 32;
                    var cls = count >= 50 ? 'ab-cluster-bubble ab-cluster-bubble--lg' : 'ab-cluster-bubble';
                    return L.divIcon({
                        html: '<div class="' + cls + '">' + count + '</div>',
                        className: 'ab-cluster-icon',
                        iconSize: L.point(size, size)
                    });
                }
            }).addTo(map)
            : L.layerGroup().addTo(map);

        var partnerMarkersById = {};
        var userMarker = null;

        function setHud(mode, text) {
            if (gpsDotEl) {
                gpsDotEl.classList.remove('is-loading', 'is-fallback');
                if (mode === 'loading') gpsDotEl.classList.add('is-loading');
                else if (mode === 'fallback') gpsDotEl.classList.add('is-fallback');
            }
            if (statusTextEl) statusTextEl.textContent = text;
        }

        function drawOriginAndRing(fitView) {
            ringLayer.clearLayers();
            userLayer.clearLayers();

            if (state.radiusKm > 0) {
                L.circle([state.userLat, state.userLng], {
                    radius: state.radiusKm * 1000,
                    color: '#10B981',
                    weight: 1.8,
                    dashArray: '6 5',
                    fillColor: '#10B981',
                    fillOpacity: 0.07,
                    interactive: false
                }).addTo(ringLayer);
            }

            userMarker = L.marker([state.userLat, state.userLng], {
                icon: createUserPinIcon(),
                draggable: true,
                zIndexOffset: 900
            }).addTo(userLayer);

            userMarker.on('dragend', function () {
                var ll = userMarker.getLatLng();
                setOrigin(ll.lat, ll.lng, false, 'Điểm chọn (' + ll.lat.toFixed(3) + ', ' + ll.lng.toFixed(3) + ')', true);
            });

            if (fitView) {
                if (state.radiusKm === 0) {
                    map.setView([VIETNAM_CENTER.lat, VIETNAM_CENTER.lng], VIETNAM_CENTER.zoom, { animate: true });
                } else {
                    var targetZoom = state.radiusKm <= 5 ? 13 : state.radiusKm <= 15 ? 12 : 11;
                    map.setView([state.userLat, state.userLng], targetZoom, { animate: true });
                }
            }
        }

        function buildPartnerPopup(v, distKm) {
            var gmaps = 'https://www.google.com/maps/dir/?api=1&destination=' + encodeURIComponent(v.lat + ',' + v.lng);
            var priceLine = v.indicativePricePerHour
                ? '<strong>' + Number(v.indicativePricePerHour).toLocaleString('vi-VN') + 'đ/giờ</strong>'
                : 'Liên hệ';
            var detailHref = (config.detailsBaseUrl || '/Contact/PitchVenueDetails') + '/' + v.id;
            var bookHref = (config.bookingBaseUrl || '/Contact/CreatePitchBookingRequest') + '?venueId=' + v.id + '&date=' + encodeURIComponent(config.tomorrowDate || '');
            return '<div class="ab-map-popup">' +
                '<span class="ab-map-popup__badge ab-map-popup__badge--partner"><i data-lucide="star" class="me-1" aria-hidden="true"></i>Đối tác XBALL</span>' +
                '<h6 class="ab-map-popup__title">' + escapeHtml(v.name) + '</h6>' +
                '<div class="ab-map-popup__meta">' +
                '<div>' + escapeHtml(v.fullAddress || (v.district + ', ' + v.city)) + '</div>' +
                '<div><i data-lucide="maximize" class="me-1" aria-hidden="true"></i>Sân ' + escapeHtml(v.supportedFormats || '7 người') + ' · ' + priceLine + ' · Cách <strong>' + distKm + ' km</strong></div>' +
                '</div>' +
                '<div class="ab-map-popup__actions">' +
                '<button type="button" class="ab-map-popup__btn js-draw-route" data-lat="' + v.lat + '" data-lng="' + v.lng + '" data-name="' + escapeHtml(v.name) + '">Chỉ đường</button>' +
                '<a href="' + gmaps + '" target="_blank" rel="noopener noreferrer" class="ab-map-popup__btn">Maps</a>' +
                (config.canBook
                    ? '<a href="' + bookHref + '" class="ab-map-popup__btn ab-map-popup__btn--primary">Đặt sân</a>'
                    : '<a href="' + detailHref + '" class="ab-map-popup__btn ab-map-popup__btn--primary">Chi tiết</a>') +
                '</div></div>';
        }

        function loadSavedPitchTip(name) {
            try {
                var mapTips = JSON.parse(localStorage.getItem('ab_pitch_tips') || '{}');
                return mapTips[normalizeVi(name)] || null;
            } catch (e) { return null; }
        }

        function buildVnPitchPopup(p, distKm) {
            var gmaps = 'https://www.google.com/maps/dir/?api=1&destination=' + encodeURIComponent(p.lat + ',' + p.lng);
            var badge = p.isStadium ? '<i data-lucide="building" class="me-1" aria-hidden="true"></i>Sân vận động VN' : '<i data-lucide="map-pin" class="me-1" aria-hidden="true"></i>Sân bóng VN';
            var tip = loadSavedPitchTip(p.name);
            var tipHtml = '';
            if (tip) {
                var parts = [];
                if (tip.price) parts.push('<i data-lucide="coins" class="me-1" aria-hidden="true"></i>~' + Number(tip.price).toLocaleString('vi-VN') + 'đ/h');
                if (tip.phone) parts.push('<i data-lucide="phone" class="me-1" aria-hidden="true"></i>' + escapeHtml(tip.phone));
                if (tip.lighting) parts.push('<i data-lucide="lightbulb" class="me-1" aria-hidden="true"></i>Đèn sáng');
                if (tip.womenLocker) parts.push('<i data-lucide="user" class="me-1" aria-hidden="true"></i>Phòng thay đồ nữ');
                if (parts.length) {
                    tipHtml = '<div style="margin-top:4px;padding:4px 6px;border-radius:6px;background:#ECFDF5;color:#065F46;font-size:0.72rem;font-weight:600;">' + parts.join(' · ') + '</div>';
                }
            }
            return '<div class="ab-map-popup">' +
                '<span class="ab-map-popup__badge ab-map-popup__badge--vn">' + badge + '</span>' +
                '<h6 class="ab-map-popup__title">' + escapeHtml(p.name) + '</h6>' +
                '<div class="ab-map-popup__meta">' +
                '<div>' + escapeHtml(p.address || 'Việt Nam') + '</div>' +
                '<div><i data-lucide="grid-3x3" class="me-1" aria-hidden="true"></i>' + escapeHtml(p.surface || 'Cỏ nhân tạo') + ' · Cách tâm <strong>' + distKm + ' km</strong></div>' +
                tipHtml +
                '</div>' +
                '<div class="ab-map-popup__actions">' +
                '<button type="button" class="ab-map-popup__btn ab-map-popup__btn--primary js-draw-route" data-lat="' + p.lat + '" data-lng="' + p.lng + '" data-name="' + escapeHtml(p.name) + '">Chỉ đường</button>' +
                '<a href="' + gmaps + '" target="_blank" rel="noopener noreferrer" class="ab-map-popup__btn">Maps</a>' +
                '<button type="button" class="ab-map-popup__btn js-contribute-pitch" data-name="' + escapeHtml(p.name) + '" data-address="' + escapeHtml(p.address || '') + '">+ Giá/SĐT</button>' +
                '</div></div>';
        }

        function syncPartnerCardDistances() {
            document.querySelectorAll('.js-venue-card-col').forEach(function (col) {
                var lat = parseFloat(col.getAttribute('data-lat'));
                var lng = parseFloat(col.getAttribute('data-lng'));
                var badge = col.querySelector('.js-venue-dist-badge');
                if (!badge || isNaN(lat) || isNaN(lng)) return;
                var d = haversineKm(state.userLat, state.userLng, lat, lng);
                badge.textContent = 'Cách ' + d + ' km';
                badge.classList.remove('d-none');
            });
        }

        function renderMarkers() {
            partnerLayer.clearLayers();
            vnClusterLayer.clearLayers();
            partnerMarkersById = {};

            var shownPartners = 0;
            var shownVn = 0;
            var partnerGrid = {};

            // 1. Partner Venues
            if (state.sourceFilter !== 'vn') {
                partnerVenues.forEach(function (v) {
                    if (v.lat == null || v.lng == null) return;
                    var dist = haversineKm(state.userLat, state.userLng, v.lat, v.lng);
                    partnerGrid[Math.round(v.lat * 700) + ':' + Math.round(v.lng * 700)] = true;
                    if (state.radiusKm > 0 && dist > state.radiusKm) return;

                    var m = L.marker([v.lat, v.lng], {
                        icon: createPartnerPinIcon(v.indicativePricePerHour),
                        zIndexOffset: 500
                    }).bindPopup(buildPartnerPopup(v, dist));
                    m.addTo(partnerLayer);
                    partnerMarkersById[String(v.id)] = m;
                    shownPartners++;
                });
            }

            // 2. Combined Nationwide Vietnam Static + Live OSM Pitches (clustered for 60fps!)
            if (state.sourceFilter !== 'partner') {
                var seenGrid = {};
                var clusterMarkers = [];
                var combined = vnStaticPitches.concat(liveOsmPitches);

                for (var i = 0; i < combined.length; i++) {
                    var p = combined[i];
                    var gKey = Math.round(p.lat * 700) + ':' + Math.round(p.lng * 700);
                    if (partnerGrid[gKey] || seenGrid[gKey]) continue;
                    var dist = haversineKm(state.userLat, state.userLng, p.lat, p.lng);
                    if (state.radiusKm > 0 && dist > state.radiusKm) continue;
                    seenGrid[gKey] = true;

                    var marker = L.marker([p.lat, p.lng], { icon: createVnPitchPinIcon(p.isStadium) })
                        .bindPopup(buildVnPitchPopup(p, dist));
                    clusterMarkers.push(marker);
                    shownVn++;
                }

                if (clusterMarkers.length > 0) {
                    if (typeof vnClusterLayer.addLayers === 'function') {
                        vnClusterLayer.addLayers(clusterMarkers);
                    } else {
                        clusterMarkers.forEach(function (mk) { mk.addTo(vnClusterLayer); });
                    }
                }
            }

            var totalShown = shownPartners + shownVn;
            var totalDatabase = partnerVenues.length + vnStaticPitches.length + liveOsmPitches.length;
            var scopeLabel = state.radiusKm === 0 ? 'Toàn quốc (63 tỉnh)' : (state.locationLabel + ' · ' + state.radiusKm + 'km');
            setHud(state.hasRealGps ? 'live' : 'fallback', totalShown.toLocaleString('vi-VN') + ' sân bóng · ' + scopeLabel);
            if (telemetryEl) {
                telemetryEl.textContent = totalDatabase.toLocaleString('vi-VN') + ' sân đã nạp · 63 tỉnh thành';
            }
            syncPartnerCardDistances();
        }

        // Load Built-In 63-Province Nationwide Vietnam Database (/data/vietnam-pitches.json)
        function loadNationwideCatalog() {
            fetch('/data/vietnam-pitches.json?v=412', { credentials: 'same-origin' })
                .then(function (r) { return r.ok ? r.json() : null; })
                .then(function (payload) {
                    if (!payload) return;
                    provinces = Array.isArray(payload.provinces) ? payload.provinces : [];
                    var raw = Array.isArray(payload.pitches) ? payload.pitches : [];
                    vnStaticPitches = raw.map(function (t, idx) {
                        return {
                            id: 'vn-' + idx,
                            name: t[0],
                            address: t[1],
                            lat: t[2],
                            lng: t[3],
                            isStadium: t[4] === 1,
                            surface: t[5] === 0 ? 'Cỏ tự nhiên' : 'Cỏ nhân tạo'
                        };
                    });
                    populateProvinceDropdown();
                    renderMarkers();
                })
                .catch(function () { renderMarkers(); });
        }

        function populateProvinceDropdown() {
            var sel = document.getElementById('radarProvinceSelect');
            if (!sel || !provinces.length) return;
            var groups = { 'Miền Bắc': [], 'Miền Trung': [], 'Tây Nguyên': [], 'Miền Nam': [] };
            provinces.forEach(function (p) {
                var bucket = groups[p.r] || groups['Miền Bắc'];
                bucket.push(p);
            });
            sel.innerHTML = '<option value="all">Toàn quốc (63 tỉnh)</option>';
            Object.keys(groups).forEach(function (regionName) {
                if (!groups[regionName].length) return;
                var og = document.createElement('optgroup');
                og.label = regionName + ' (' + groups[regionName].length + ')';
                groups[regionName].forEach(function (p) {
                    var opt = document.createElement('option');
                    opt.value = p.id;
                    opt.textContent = p.n;
                    og.appendChild(opt);
                });
                sel.appendChild(og);
            });
        }

        // Live Server-Side OSM Overpass Enrichment (ZERO browser CORS errors!)
        function fetchLiveAreaPitches(lat, lng, radiusKm) {
            var cell = (Math.round(lat * 10) / 10).toFixed(1) + ',' + (Math.round(lng * 10) / 10).toFixed(1);
            if (liveFetchedCells[cell]) return;
            liveFetchedCells[cell] = true;

            if (liveAbortCtrl) { try { liveAbortCtrl.abort(); } catch (e) { } }
            liveAbortCtrl = typeof AbortController !== 'undefined' ? new AbortController() : null;

            var rKm = Math.max(10, Math.min(30, radiusKm || 15));
            var url = '/api/pitches/nearby?lat=' + encodeURIComponent(lat.toFixed(4)) + '&lng=' + encodeURIComponent(lng.toFixed(4)) + '&radiusKm=' + rKm;
            fetch(url, { signal: liveAbortCtrl ? liveAbortCtrl.signal : undefined })
                .then(function (r) { return r.ok ? r.json() : null; })
                .then(function (data) {
                    if (!data || !Array.isArray(data.items) || !data.items.length) return;
                    var existingIds = {};
                    liveOsmPitches.forEach(function (x) { existingIds[x.id] = true; });
                    var added = 0;
                    data.items.forEach(function (item) {
                        if (existingIds[item.id]) return;
                        existingIds[item.id] = true;
                        liveOsmPitches.push({
                            id: item.id,
                            name: item.name,
                            address: item.address,
                            lat: item.lat,
                            lng: item.lng,
                            isStadium: (item.formats || '').indexOf('11') !== -1,
                            surface: item.surface || 'Cỏ nhân tạo'
                        });
                        added++;
                    });
                    if (added > 0) renderMarkers();
                })
                .catch(function () { /* Graceful silent fallback to built-in nationwide database */ });
        }

        function setOrigin(lat, lng, isRealGps, label, fetchLive) {
            state.userLat = lat;
            state.userLng = lng;
            state.hasRealGps = Boolean(isRealGps);
            if (label) state.locationLabel = label;
            drawOriginAndRing(true);
            renderMarkers();
            if (fetchLive !== false) fetchLiveAreaPitches(lat, lng, state.radiusKm || 20);
        }

        function selectRadius(km, shouldFit) {
            state.radiusKm = km;
            document.querySelectorAll('.js-radar-radius').forEach(function (btn) {
                btn.classList.toggle('active', parseInt(btn.getAttribute('data-radius') || '0', 10) === km);
            });
            drawOriginAndRing(shouldFit !== false);
            renderMarkers();
        }

        // Real Road Routing (OSRM)
        var routeCard = document.getElementById('radarRouteCard');
        function clearRoute() {
            routeLayer.clearLayers();
            if (routeCard) routeCard.classList.add('d-none');
        }

        function drawRouteTo(destLat, destLng, destName) {
            clearRoute();
            var gmaps = 'https://www.google.com/maps/dir/?api=1&origin=' + state.userLat + ',' + state.userLng + '&destination=' + destLat + ',' + destLng;
            var distStraight = haversineKm(state.userLat, state.userLng, destLat, destLng);
            if (routeCard) {
                routeCard.classList.remove('d-none');
                var elDest = document.getElementById('radarRouteDest');
                var elDist = document.getElementById('radarRouteDist');
                var elTime = document.getElementById('radarRouteTime');
                var elNote = document.getElementById('radarRouteNote');
                var elGmaps = document.getElementById('radarRouteGmaps');
                if (elDest) elDest.textContent = destName || 'Sân bóng';
                if (elDist) elDist.textContent = '~' + distStraight + ' km';
                if (elTime) elTime.textContent = '~' + Math.max(3, Math.round((distStraight / 24) * 60)) + ' phút';
                if (elNote) elNote.textContent = 'Đang tính cung đường di chuyển...';
                if (elGmaps) elGmaps.href = gmaps;
            }

            var osrmUrl = 'https://router.project-osrm.org/route/v1/driving/' +
                state.userLng.toFixed(5) + ',' + state.userLat.toFixed(5) + ';' +
                destLng.toFixed(5) + ',' + destLat.toFixed(5) + '?overview=full&geometries=geojson';

            fetch(osrmUrl)
                .then(function (r) { return r.ok ? r.json() : null; })
                .then(function (json) {
                    var route = json && json.routes && json.routes[0];
                    if (route && route.geometry && Array.isArray(route.geometry.coordinates)) {
                        var coords = route.geometry.coordinates.map(function (c) { return [c[1], c[0]]; });
                        var poly = L.polyline(coords, { color: '#10B981', weight: 5, opacity: 0.9 }).addTo(routeLayer);
                        map.fitBounds(poly.getBounds(), { padding: [44, 44] });
                        var km = (route.distance / 1000).toFixed(1);
                        var mins = Math.max(2, Math.round(route.duration / 60));
                        var elDist = document.getElementById('radarRouteDist');
                        var elTime = document.getElementById('radarRouteTime');
                        var elNote = document.getElementById('radarRouteNote');
                        if (elDist) elDist.textContent = km + ' km';
                        if (elTime) elTime.textContent = mins + ' phút đi xe';
                        if (elNote) elNote.textContent = 'Tuyến đường ngắn nhất từ ' + state.locationLabel;
                        return;
                    }
                    throw new Error('No route');
                })
                .catch(function () {
                    var line = L.polyline([[state.userLat, state.userLng], [destLat, destLng]], { color: '#38BDF8', weight: 3.5, dashArray: '6 6' }).addTo(routeLayer);
                    map.fitBounds(line.getBounds(), { padding: [44, 44] });
                    var elNote = document.getElementById('radarRouteNote');
                    if (elNote) elNote.textContent = 'Bấm nút bên dưới để dẫn đường từng ngã rẽ trên Google Maps.';
                });
        }

        // Document-level delegation for Leaflet popup actions (never lost on re-render or spiderfy)
        document.addEventListener('click', function (ev) {
            var routeBtn = ev.target && ev.target.closest ? ev.target.closest('.js-draw-route') : null;
            if (routeBtn && routeBtn.closest('#aloballPitchRadarMap')) {
                ev.preventDefault();
                ev.stopPropagation();
                var lat = parseFloat(routeBtn.getAttribute('data-lat'));
                var lng = parseFloat(routeBtn.getAttribute('data-lng'));
                if (!isNaN(lat) && !isNaN(lng)) drawRouteTo(lat, lng, routeBtn.getAttribute('data-name') || '');
                return;
            }
            var contribBtn = ev.target && ev.target.closest ? ev.target.closest('.js-contribute-pitch') : null;
            if (contribBtn) {
                ev.preventDefault();
                ev.stopPropagation();
                var modalEl = document.getElementById('abPitchContributeModal');
                if (!modalEl) return;
                var pName = contribBtn.getAttribute('data-name') || '';
                var pAddr = contribBtn.getAttribute('data-address') || state.locationLabel || '';
                var nameInput = document.getElementById('abContribPitchName');
                var provInput = document.getElementById('abContribProvince');
                var titleLabel = document.getElementById('abContribTitlePitch');
                if (nameInput) nameInput.value = pName;
                if (provInput) provInput.value = pAddr;
                if (titleLabel) titleLabel.textContent = pName;
                if (typeof bootstrap !== 'undefined' && bootstrap.Modal) {
                    bootstrap.Modal.getOrCreateInstance(modalEl).show();
                }
            }
        });

        var contribForm = document.getElementById('abPitchContributeForm');
        if (contribForm) {
            contribForm.addEventListener('submit', function (ev) {
                ev.preventDefault();
                var pitchName = (document.getElementById('abContribPitchName')?.value || '').trim();
                var province = (document.getElementById('abContribProvince')?.value || '').trim();
                var priceRaw = (document.getElementById('abContribPrice')?.value || '').trim();
                var phone = (document.getElementById('abContribPhone')?.value || '').trim();
                var lighting = Boolean(document.getElementById('abContribLighting')?.checked);
                var womenLocker = Boolean(document.getElementById('abContribWomenLocker')?.checked);
                var note = (document.getElementById('abContribNote')?.value || '').trim();
                var statusEl = document.getElementById('abContribStatus');
                var payload = {
                    pitchName: pitchName,
                    province: province,
                    studentHourlyPriceVnd: priceRaw ? parseInt(priceRaw, 10) : null,
                    contactPhone: phone,
                    hasBrightLighting: lighting,
                    hasWomenLockerRoom: womenLocker,
                    note: note
                };
                fetch('/api/pitches/contribute', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify(payload)
                })
                .then(function (r) { return r.json().then(function (j) { return { ok: r.ok, body: j }; }); })
                .then(function (res) {
                    if (res.ok && res.body && res.body.success) {
                        try {
                            var tips = JSON.parse(localStorage.getItem('ab_pitch_tips') || '{}');
                            tips[normalizeVi(pitchName)] = {
                                price: payload.studentHourlyPriceVnd,
                                phone: phone,
                                lighting: lighting,
                                womenLocker: womenLocker
                            };
                            localStorage.setItem('ab_pitch_tips', JSON.stringify(tips));
                        } catch (e) { }
                        if (typeof window.aloballToast === 'function') {
                            window.aloballToast(res.body.message || 'Đã ghi nhận thông tin sân!', 'success');
                        }
                        if (statusEl) {
                            statusEl.className = 'small text-success fw-semibold mt-2';
                            statusEl.textContent = res.body.message;
                        }
                        renderMarkers();
                        setTimeout(function () {
                            var modalEl = document.getElementById('abPitchContributeModal');
                            if (modalEl && typeof bootstrap !== 'undefined') {
                                bootstrap.Modal.getOrCreateInstance(modalEl).hide();
                            }
                            contribForm.reset();
                            if (statusEl) statusEl.textContent = '';
                        }, 850);
                    } else if (statusEl) {
                        statusEl.className = 'small text-danger fw-semibold mt-2';
                        statusEl.textContent = (res.body && res.body.message) || 'Không thể gửi thông tin, vui lòng thử lại.';
                    }
                })
                .catch(function () {
                    if (statusEl) {
                        statusEl.className = 'small text-danger fw-semibold mt-2';
                        statusEl.textContent = 'Mất kết nối tạm thời, vui lòng thử lại.';
                    }
                });
            });
        }

        document.getElementById('btnRadarCloseRoute')?.addEventListener('click', clearRoute);
        document.getElementById('btnMapZoomIn')?.addEventListener('click', function () { map.zoomIn(); });
        document.getElementById('btnMapZoomOut')?.addEventListener('click', function () { map.zoomOut(); });
        document.getElementById('btnMapFitRadius')?.addEventListener('click', function () { drawOriginAndRing(true); });

        document.getElementById('radarLayerSelect')?.addEventListener('change', function () {
            switchTileLayer(this.value, false);
        });

        document.getElementById('radarProvinceSelect')?.addEventListener('change', function () {
            var val = this.value;
            state.userPinnedLocation = true;
            if (val === 'all') {
                state.locationLabel = 'Toàn quốc (63 tỉnh)';
                selectRadius(0, true);
                return;
            }
            var found = provinces.find(function (p) { return p.id === val; });
            if (found) {
                state.radiusKm = 30;
                document.querySelectorAll('.js-radar-radius').forEach(function (b) {
                    b.classList.toggle('active', parseInt(b.getAttribute('data-radius') || '0', 10) === 30);
                });
                setOrigin(found.lat, found.lng, false, found.n, true);
            }
        });

        document.querySelectorAll('.js-radar-radius').forEach(function (btn) {
            btn.addEventListener('click', function () {
                var r = parseInt(btn.getAttribute('data-radius') || '15', 10);
                var pSel = document.getElementById('radarProvinceSelect');
                if (r === 0) {
                    state.userPinnedLocation = true;
                    state.locationLabel = 'Toàn quốc (63 tỉnh)';
                    if (pSel) pSel.value = 'all';
                }
                selectRadius(r, true);
            });
        });

        document.querySelectorAll('.js-radar-source').forEach(function (btn) {
            btn.addEventListener('click', function () {
                state.sourceFilter = btn.getAttribute('data-source') || 'all';
                document.querySelectorAll('.js-radar-source').forEach(function (b) { b.classList.toggle('active', b === btn); });
                renderMarkers();
            });
        });

        // GPS Locate (only prompts cleanly; never overwrites a province/place the user already chose)
        function locateUser(manual) {
            if (!navigator.geolocation) {
                if (manual) setHud('fallback', 'Trình duyệt không hỗ trợ GPS · Đang xem ' + state.locationLabel);
                return;
            }
            if (manual) {
                state.userPinnedLocation = false;
                setHud('loading', 'Đang định vị GPS...');
            }
            navigator.geolocation.getCurrentPosition(
                function (pos) {
                    if (!manual && state.userPinnedLocation) return;
                    var lat = pos.coords.latitude;
                    var lng = pos.coords.longitude;
                    // Only center if inside Vietnam bounds
                    if (lat >= 8.1 && lat <= 23.6 && lng >= 102.0 && lng <= 109.7) {
                        setOrigin(lat, lng, true, 'Vị trí GPS của bạn', true);
                    } else if (manual) {
                        setHud('fallback', 'GPS ngoài Việt Nam · Đang xem toàn bộ sân bóng VN');
                    }
                },
                function () {
                    if (manual) setHud('fallback', 'Chưa cấp quyền GPS · Kéo chấm xanh hoặc chọn 63 tỉnh thành');
                },
                { enableHighAccuracy: false, timeout: 6000, maximumAge: 120000 }
            );
        }

        document.getElementById('btnRadarLocateMe')?.addEventListener('click', function () { locateUser(true); });

        // Fullscreen Toggle
        var shellEl = document.getElementById('pitchRadarShell');
        var fsBtn = document.getElementById('btnRadarFullscreen');
        function setFs(on) {
            if (!shellEl) return;
            shellEl.classList.toggle('is-fullscreen', on);
            document.body.classList.toggle('XBALL-map-fs-lock', on);
            if (fsBtn) {
                fsBtn.classList.toggle('active', on);
                fsBtn.innerHTML = on ? '<i data-lucide="minimize-2" aria-hidden="true"></i>' : '<i data-lucide="maximize-2" aria-hidden="true"></i>';
            }
            setTimeout(function () { map.invalidateSize({ animate: false }); }, 160);
        }
        fsBtn?.addEventListener('click', function () { setFs(!shellEl.classList.contains('is-fullscreen')); });
        document.addEventListener('keydown', function (ev) {
            if (ev.key === 'Escape' && shellEl && shellEl.classList.contains('is-fullscreen')) setFs(false);
        });

        // Inline Search across 63 Provinces + All Built-in Vietnam Pitches + Partner Venues + Server Geocode
        var searchInput = document.getElementById('radarAddressSearch');
        var searchClear = document.getElementById('btnRadarSearchClear');
        var searchDropdown = document.getElementById('radarSearchResults');
        var searchBox = document.getElementById('radarSearchBox');
        var searchTimer = null;

        function closeDropdown() {
            if (searchDropdown) searchDropdown.classList.add('d-none');
        }

        function renderSearchHits(items) {
            if (!searchDropdown) return;
            if (!items.length) {
                searchDropdown.innerHTML = '<div class="radar-search-empty">Không tìm thấy địa điểm phù hợp. Thử gõ tên tỉnh/quận hoặc tên sân.</div>';
                searchDropdown.classList.remove('d-none');
                return;
            }
            searchDropdown.innerHTML = items.slice(0, 8).map(function (it, idx) {
                var icon = it.kind === 'partner' ? '<i data-lucide="star" class="text-warning" aria-hidden="true"></i>' : it.kind === 'province' ? '<i data-lucide="map" class="text-success" aria-hidden="true"></i>' : it.kind === 'pitch' ? '<i data-lucide="flag" class="text-success" aria-hidden="true"></i>' : '<i data-lucide="map-pin" class="text-primary" aria-hidden="true"></i>';
                return '<button type="button" class="radar-search-item" data-idx="' + idx + '">' +
                    '<span>' + icon + '</span><div class="min-w-0">' +
                    '<div class="radar-search-item-title text-truncate">' + escapeHtml(it.title) + '</div>' +
                    '<div class="radar-search-item-sub text-truncate">' + escapeHtml(it.sub) + '</div></div></button>';
            }).join('');
            searchDropdown.classList.remove('d-none');

            searchDropdown.querySelectorAll('.radar-search-item').forEach(function (btn) {
                btn.addEventListener('click', function () {
                    var chosen = items[parseInt(btn.getAttribute('data-idx') || '0', 10)];
                    if (!chosen) return;
                    if (searchInput) searchInput.value = chosen.title;
                    closeDropdown();
                    if (state.radiusKm === 0) selectRadius(15, false);
                    setOrigin(chosen.lat, chosen.lng, false, chosen.title, true);
                    map.setView([chosen.lat, chosen.lng], chosen.kind === 'province' ? 12 : 15, { animate: true });
                });
            });
        }

        function runSearch(rawQuery) {
            var q = (rawQuery || '').trim();
            if (searchClear) searchClear.classList.toggle('d-none', !q);
            if (q.length < 2) { closeDropdown(); return; }
            var norm = normalizeVi(q);
            var localHits = [];

            provinces.forEach(function (p) {
                if (normalizeVi(p.n).indexOf(norm) !== -1) {
                    localHits.push({ kind: 'province', title: p.n, sub: p.r + ' · Tỉnh/Thành phố', lat: p.lat, lng: p.lng });
                }
            });
            partnerVenues.forEach(function (v) {
                if (normalizeVi(v.name + ' ' + v.fullAddress + ' ' + v.district + ' ' + v.city).indexOf(norm) !== -1) {
                    localHits.push({ kind: 'partner', title: v.name, sub: v.fullAddress || (v.district + ', ' + v.city), lat: v.lat, lng: v.lng });
                }
            });
            for (var i = 0; i < vnStaticPitches.length && localHits.length < 7; i++) {
                var sp = vnStaticPitches[i];
                if (normalizeVi(sp.name + ' ' + sp.address).indexOf(norm) !== -1) {
                    localHits.push({ kind: 'pitch', title: sp.name, sub: sp.address, lat: sp.lat, lng: sp.lng });
                }
            }

            if (localHits.length > 0) renderSearchHits(localHits);

            // Also enrich via server-side Vietnam geocode proxy when typing streets/universities
            if (localHits.length < 5) {
                fetch('/api/pitches/geocode?q=' + encodeURIComponent(q))
                    .then(function (r) { return r.ok ? r.json() : []; })
                    .then(function (geo) {
                        if (!Array.isArray(geo) || !geo.length) {
                            if (!localHits.length) renderSearchHits([]);
                            return;
                        }
                        var merged = localHits.concat(geo.map(function (g) {
                            return { kind: 'geo', title: g.title, sub: g.subtitle, lat: g.lat, lng: g.lng };
                        }));
                        renderSearchHits(merged);
                    })
                    .catch(function () { if (!localHits.length) renderSearchHits([]); });
            }
        }

        searchInput?.addEventListener('input', function () {
            if (searchTimer) clearTimeout(searchTimer);
            var val = searchInput.value;
            searchTimer = setTimeout(function () { runSearch(val); }, 260);
        });
        searchClear?.addEventListener('click', function () {
            if (searchInput) searchInput.value = '';
            searchClear.classList.add('d-none');
            closeDropdown();
        });
        document.addEventListener('click', function (ev) {
            if (searchBox && !searchBox.contains(ev.target)) closeDropdown();
        });

        // Sync: "Đường đi" buttons on venue cards below map
        document.querySelectorAll('.js-focus-venue-map').forEach(function (btn) {
            btn.addEventListener('click', function () {
                var id = btn.getAttribute('data-venue-id');
                var lat = parseFloat(btn.getAttribute('data-lat'));
                var lng = parseFloat(btn.getAttribute('data-lng'));
                var name = btn.getAttribute('data-venue-name') || '';
                if (shellEl && shellEl.scrollIntoView) shellEl.scrollIntoView({ behavior: 'smooth', block: 'start' });
                setTimeout(function () {
                    map.invalidateSize();
                    var marker = id ? partnerMarkersById[id] : null;
                    if (marker) {
                        map.flyTo([lat, lng], 15, { duration: 0.6 });
                        marker.openPopup();
                    }
                    if (!isNaN(lat) && !isNaN(lng)) drawRouteTo(lat, lng, name);
                }, 240);
            });
        });

        // Auto-sync when map moves to a new Vietnam area (lazy live OSM enrichment on pan!)
        var panTimer = null;
        map.on('moveend', function () {
            if (map.getZoom() < 11) return;
            if (panTimer) clearTimeout(panTimer);
            panTimer = setTimeout(function () {
                var c = map.getCenter();
                if (c.lat >= 8.1 && c.lat <= 23.6 && c.lng >= 102.0 && c.lng <= 109.7) {
                    fetchLiveAreaPitches(c.lat, c.lng, 15);
                }
            }, 700);
        });

        // Initial instant paint + load 63-province dataset + passive GPS check
        drawOriginAndRing(false);
        renderMarkers();
        loadNationwideCatalog();
        fetchLiveAreaPitches(state.userLat, state.userLng, 15);
        locateUser(false);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initPitchRadarMap);
    } else {
        initPitchRadarMap();
    }
})();
