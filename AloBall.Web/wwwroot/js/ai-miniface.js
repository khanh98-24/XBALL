/**
 * XBALL AI Pro Mini Face Studio
 * - Real human face detection via MediaPipe BlazeFace neural network
 *   (strictly rejects non-face photos: "Người dùng phải sử dụng ảnh có mặt thật")
 * - AI background removal via MediaPipe Selfie Multiclass segmenter
 * - XBALL Pro bust framing, studio grading,
 *   3D game-render shader preset, and bottom-torso card fade-out
 */
(function () {
    'use strict';

    const REAL_FACE_ERROR = 'Người dùng phải sử dụng ảnh có mặt thật';
    const VISION_BUNDLE_URLS = [
        'https://cdn.jsdelivr.net/npm/@mediapipe/tasks-vision@0.10.14/vision_bundle.mjs',
        'https://unpkg.com/@mediapipe/tasks-vision@0.10.14/vision_bundle.mjs'
    ];
    const WASM_ROOT = 'https://cdn.jsdelivr.net/npm/@mediapipe/tasks-vision@0.10.14/wasm';
    const FACE_MODEL_URL = 'https://storage.googleapis.com/mediapipe-models/face_detector/blaze_face_short_range/float16/1/blaze_face_short_range.tflite';
    const SEG_MODEL_URL = 'https://storage.googleapis.com/mediapipe-models/image_segmenter/selfie_multiclass_256x256/float32/latest/selfie_multiclass_256x256.tflite';

    let visionModulePromise = null;
    let faceDetectorPromise = null;
    let segmenterPromise = null;

    function clamp(v, min, max) {
        return v < min ? min : (v > max ? max : v);
    }

    function smoothstep(edge0, edge1, x) {
        const t = clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    function escapeHtml(str) {
        if (str === null || str === undefined) return '';
        return String(str)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    async function loadVisionModule() {
        if (visionModulePromise) return visionModulePromise;
        visionModulePromise = (async () => {
            let lastErr = null;
            for (const url of VISION_BUNDLE_URLS) {
                try {
                    const mod = await import(url);
                    if (mod && mod.FilesetResolver && mod.FaceDetector) return mod;
                } catch (err) {
                    lastErr = err;
                }
            }
            visionModulePromise = null;
            throw lastErr || new Error('Không thể tải mô hình AI nhận diện khuôn mặt. Kiểm tra kết nối mạng.');
        })();
        return visionModulePromise;
    }

    async function getFaceDetector() {
        if (faceDetectorPromise) return faceDetectorPromise;
        faceDetectorPromise = (async () => {
            const mod = await loadVisionModule();
            const fileset = await mod.FilesetResolver.forVisionTasks(WASM_ROOT);
            return await mod.FaceDetector.createFromOptions(fileset, {
                baseOptions: {
                    modelAssetPath: FACE_MODEL_URL,
                    delegate: 'CPU'
                },
                runningMode: 'IMAGE',
                minDetectionConfidence: 0.62
            });
        })().catch((err) => {
            faceDetectorPromise = null;
            throw err;
        });
        return faceDetectorPromise;
    }

    async function getSegmenter() {
        if (segmenterPromise) return segmenterPromise;
        segmenterPromise = (async () => {
            const mod = await loadVisionModule();
            const fileset = await mod.FilesetResolver.forVisionTasks(WASM_ROOT);
            return await mod.ImageSegmenter.createFromOptions(fileset, {
                baseOptions: {
                    modelAssetPath: SEG_MODEL_URL,
                    delegate: 'CPU'
                },
                runningMode: 'IMAGE',
                outputCategoryMask: false,
                outputConfidenceMasks: true
            });
        })().catch(() => {
            segmenterPromise = null;
            return null;
        });
        return segmenterPromise;
    }

    function loadFileAsImage(file) {
        return new Promise((resolve, reject) => {
            if (!file || !file.type || !file.type.startsWith('image/')) {
                reject(new Error('Vui lòng chọn tệp hình ảnh hợp lệ (JPG, PNG, WebP).'));
                return;
            }
            if (file.size > 10 * 1024 * 1024) {
                reject(new Error('Ảnh quá lớn (tối đa 10MB). Vui lòng chọn ảnh nhẹ hơn.'));
                return;
            }
            const reader = new FileReader();
            reader.onload = () => {
                const img = new Image();
                img.onload = () => resolve(img);
                img.onerror = () => reject(new Error('Không thể đọc tệp ảnh này.'));
                img.src = reader.result;
            };
            reader.onerror = () => reject(new Error('Lỗi khi đọc tệp ảnh.'));
            reader.readAsDataURL(file);
        });
    }

    function normalizeSourceCanvas(img, maxDim = 960) {
        const w = img.naturalWidth || img.width;
        const h = img.naturalHeight || img.height;
        const scale = Math.min(1, maxDim / Math.max(w, h));
        const cw = Math.max(1, Math.round(w * scale));
        const ch = Math.max(1, Math.round(h * scale));
        const canvas = document.createElement('canvas');
        canvas.width = cw;
        canvas.height = ch;
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        ctx.imageSmoothingEnabled = true;
        ctx.imageSmoothingQuality = 'high';
        ctx.drawImage(img, 0, 0, cw, ch);
        return canvas;
    }

    /**
     * Checks that pixels inside the detected face box have realistic photographic texture
     * (rejects solid flat-color drawings / icons / empty frames while passing all real skin tones).
     */
    function verifyPhotographicFace(canvas, bbox) {
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        const x = clamp(Math.floor(bbox.originX), 0, canvas.width - 1);
        const y = clamp(Math.floor(bbox.originY), 0, canvas.height - 1);
        const w = clamp(Math.floor(bbox.width), 1, canvas.width - x);
        const h = clamp(Math.floor(bbox.height), 1, canvas.height - y);
        if (w < 28 || h < 28) return false;

        const data = ctx.getImageData(x, y, w, h).data;
        const step = Math.max(1, Math.floor((w * h) / 1800));
        let count = 0;
        let sumL = 0;
        let sumL2 = 0;
        let uniqueBuckets = new Set();

        for (let idx = 0; idx < w * h; idx += step) {
            const o = idx * 4;
            const r = data[o];
            const g = data[o + 1];
            const b = data[o + 2];
            const lum = 0.299 * r + 0.587 * g + 0.114 * b;
            sumL += lum;
            sumL2 += lum * lum;
            // Quantize into 16x16x16 color cube to detect flat cartoon/clipart blocks
            uniqueBuckets.add(((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4));
            count++;
        }

        if (count < 20) return false;
        const mean = sumL / count;
        const std = Math.sqrt(Math.max(0, sumL2 / count - mean * mean));

        // Flat synthetic clipart / monochrome silhouettes have very low luminance variance or tiny color palette
        return std >= 9.5 && uniqueBuckets.size >= 14;
    }

    async function detectPrimaryRealFace(sourceCanvas) {
        const detector = await getFaceDetector();
        const result = detector.detect(sourceCanvas);
        const detections = (result && Array.isArray(result.detections)) ? result.detections : [];

        if (detections.length === 0) {
            throw new Error(REAL_FACE_ERROR);
        }

        // Pick largest / highest-confidence valid face
        let best = null;
        let bestScore = -1;
        for (const det of detections) {
            const cat = det.categories && det.categories[0];
            const conf = cat ? cat.score : 0;
            const box = det.boundingBox;
            if (!box || conf < 0.62) continue;

            const relW = box.width / sourceCanvas.width;
            const relH = box.height / sourceCanvas.height;
            if (relW < 0.06 || relH < 0.06) continue;

            const kps = Array.isArray(det.keypoints) ? det.keypoints : [];
            if (kps.length < 4) continue;

            const areaRank = conf * Math.sqrt(relW * relH);
            if (areaRank > bestScore) {
                bestScore = areaRank;
                best = { confidence: conf, boundingBox: box, keypoints: kps, count: detections.length };
            }
        }

        if (!best) {
            throw new Error(REAL_FACE_ERROR);
        }

        if (!verifyPhotographicFace(sourceCanvas, best.boundingBox)) {
            throw new Error(REAL_FACE_ERROR);
        }

        return best;
    }

    /**
     * Produces a transparent foreground cutout canvas (same size as sourceCanvas)
     * using MediaPipe Selfie Multiclass segmentation + soft alpha matting & face protection.
     */
    async function buildForegroundCutoutCanvas(sourceCanvas, faceInfo) {
        const w = sourceCanvas.width;
        const h = sourceCanvas.height;
        const cutout = document.createElement('canvas');
        cutout.width = w;
        cutout.height = h;
        const cctx = cutout.getContext('2d', { willReadFrequently: true });
        cctx.drawImage(sourceCanvas, 0, 0);

        const segmenter = await getSegmenter();
        const box = faceInfo.boundingBox;

        if (segmenter) {
            let segResult = null;
            try {
                segResult = segmenter.segment(sourceCanvas);
                const masks = segResult && segResult.confidenceMasks;
                if (masks && masks.length > 0) {
                    // Index 0 in selfie_multiclass_256x256 is background confidence [0..1]
                    const bgMask = masks[0];
                    const mw = bgMask.width;
                    const mh = bgMask.height;
                    const bgData = bgMask.getAsFloat32Array();

                    const maskCanvas = document.createElement('canvas');
                    maskCanvas.width = mw;
                    maskCanvas.height = mh;
                    const mctx = maskCanvas.getContext('2d');
                    const mImg = mctx.createImageData(mw, mh);
                    const md = mImg.data;

                    // Convert face box to mask coordinates for face-interior protection
                    const fx0 = (box.originX / w) * mw;
                    const fy0 = (box.originY / h) * mh;
                    const fcx = fx0 + ((box.width / w) * mw) * 0.5;
                    const fcy = fy0 + ((box.height / h) * mh) * 0.48;
                    const frx = ((box.width / w) * mw) * 0.56;
                    const fry = ((box.height / h) * mh) * 0.65;

                    let fgPixels = 0;
                    for (let py = 0; py < mh; py++) {
                        for (let px = 0; px < mw; px++) {
                            const i = py * mw + px;
                            let fg = 1.0 - bgData[i];

                            // Softly protect inner face oval so lighting reflections never poke holes in the face
                            const dx = (px - fcx) / Math.max(1, frx);
                            const dy = (py - fcy) / Math.max(1, fry);
                            const dist2 = dx * dx + dy * dy;
                            if (dist2 < 0.85) {
                                fg = Math.max(fg, 0.96);
                            } else if (dist2 < 1.15) {
                                fg = Math.max(fg, 1.0 - smoothstep(0.85, 1.15, dist2) * 0.6);
                            }

                            const alpha = Math.round(smoothstep(0.28, 0.72, fg) * 255);
                            if (alpha > 128) fgPixels++;

                            const o = i * 4;
                            md[o] = 255;
                            md[o + 1] = 255;
                            md[o + 2] = 255;
                            md[o + 3] = alpha;
                        }
                    }

                    // Ensure segmentation found reasonable person area (>3% of image)
                    if (fgPixels > mw * mh * 0.03) {
                        mctx.putImageData(mImg, 0, 0);

                        const softMask = document.createElement('canvas');
                        softMask.width = w;
                        softMask.height = h;
                        const sctx = softMask.getContext('2d');
                        sctx.imageSmoothingEnabled = true;
                        sctx.imageSmoothingQuality = 'high';
                        sctx.filter = 'blur(1.2px)';
                        sctx.drawImage(maskCanvas, 0, 0, w, h);

                        cctx.globalCompositeOperation = 'destination-in';
                        cctx.drawImage(softMask, 0, 0);
                        cctx.globalCompositeOperation = 'source-over';

                        segResult.close();
                        return cutout;
                    }
                }
            } catch (err) {
                console.warn('AI segmentation fallback triggered:', err);
            } finally {
                if (segResult && typeof segResult.close === 'function') {
                    try { segResult.close(); } catch (_) { }
                }
            }
        }

        // Graceful studio bust silhouette fallback if segmenter model is offline
        const fbMask = document.createElement('canvas');
        fbMask.width = w;
        fbMask.height = h;
        const fctx = fbMask.getContext('2d');
        const cx = box.originX + box.width * 0.5;
        const cy = box.originY + box.height * 0.45;
        fctx.fillStyle = '#ffffff';
        fctx.filter = 'blur(8px)';
        // Head oval
        fctx.beginPath();
        fctx.ellipse(cx, cy, box.width * 0.72, box.height * 0.88, 0, 0, Math.PI * 2);
        fctx.fill();
        // Shoulders bust arc
        fctx.beginPath();
        fctx.ellipse(cx, box.originY + box.height * 1.68, box.width * 1.45, box.height * 0.98, 0, Math.PI, Math.PI * 2);
        fctx.fill();

        cctx.globalCompositeOperation = 'destination-in';
        cctx.drawImage(fbMask, 0, 0);
        cctx.globalCompositeOperation = 'source-over';
        return cutout;
    }

    /**
     * Fast edge-preserving bilateral/stylized game-shader pass for the "XBALL 3D Pro Render" look.
     * Smooths photographic skin noise while sharpening eyes, hair, and jawline contours.
     */
    function applyGameRenderShader(canvas) {
        const w = canvas.width;
        const h = canvas.height;
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        const imgData = ctx.getImageData(0, 0, w, h);
        const src = imgData.data;
        const out = new Uint8ClampedArray(src.length);

        const radius = 2;
        const sigmaColor = 30;
        const inv2SigmaColor2 = 1 / (2 * sigmaColor * sigmaColor);

        // Pass 1: Edge-preserving bilateral smooth (gives EA Frostbite 3D render skin smoothness)
        for (let y = 0; y < h; y++) {
            for (let x = 0; x < w; x++) {
                const idx = (y * w + x) * 4;
                const a0 = src[idx + 3];
                if (a0 < 8) {
                    out[idx + 3] = 0;
                    continue;
                }
                const r0 = src[idx], g0 = src[idx + 1], b0 = src[idx + 2];
                let sumR = 0, sumG = 0, sumB = 0, sumW = 0;

                for (let dy = -radius; dy <= radius; dy++) {
                    const ny = y + dy;
                    if (ny < 0 || ny >= h) continue;
                    for (let dx = -radius; dx <= radius; dx++) {
                        const nx = x + dx;
                        if (nx < 0 || nx >= w) continue;
                        const nIdx = (ny * w + nx) * 4;
                        if (src[nIdx + 3] < 24) continue;
                        const dr = src[nIdx] - r0;
                        const dg = src[nIdx + 1] - g0;
                        const db = src[nIdx + 2] - b0;
                        const distColor2 = dr * dr + dg * dg + db * db;
                        const wgt = Math.exp(-distColor2 * inv2SigmaColor2) / (1 + dx * dx + dy * dy);
                        sumR += src[nIdx] * wgt;
                        sumG += src[nIdx + 1] * wgt;
                        sumB += src[nIdx + 2] * wgt;
                        sumW += wgt;
                    }
                }

                // Blend 68% stylized smooth + 32% original crisp detail + warm studio boost
                const sr = sumW > 0 ? sumR / sumW : r0;
                const sg = sumW > 0 ? sumG / sumW : g0;
                const sb = sumW > 0 ? sumB / sumW : b0;

                let fr = sr * 0.68 + r0 * 0.32;
                let fg = sg * 0.68 + g0 * 0.32;
                let fb = sb * 0.68 + b0 * 0.32;

                // Subtle broadcast S-curve contrast & warm highlight lift
                fr = clamp((fr - 128) * 1.12 + 132, 0, 255);
                fg = clamp((fg - 128) * 1.11 + 130, 0, 255);
                fb = clamp((fb - 128) * 1.09 + 126, 0, 255);

                out[idx] = fr;
                out[idx + 1] = fg;
                out[idx + 2] = fb;
                out[idx + 3] = a0;
            }
        }

        // Pass 2: Micro-sharpen crisp eyes/hair edges
        const sharp = new Uint8ClampedArray(out);
        for (let y = 1; y < h - 1; y++) {
            for (let x = 1; x < w - 1; x++) {
                const idx = (y * w + x) * 4;
                if (out[idx + 3] < 32) continue;
                for (let c = 0; c < 3; c++) {
                    const center = out[idx + c] * 5
                        - out[((y - 1) * w + x) * 4 + c]
                        - out[((y + 1) * w + x) * 4 + c]
                        - out[(y * w + x - 1) * 4 + c]
                        - out[(y * w + x + 1) * 4 + c];
                    // Gentle 28% unsharp blend
                    sharp[idx + c] = clamp(out[idx + c] * 0.72 + center * 0.28, 0, 255);
                }
            }
        }

        imgData.data.set(sharp);
        ctx.putImageData(imgData, 0, 0);
    }

    /**
     * Gentle clarity sharpening & broadcast studio grading for "XBALL Pro Cutout".
     */
    function applyProStudioGrade(canvas) {
        const w = canvas.width;
        const h = canvas.height;
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        const imgData = ctx.getImageData(0, 0, w, h);
        const d = imgData.data;
        const copy = new Uint8ClampedArray(d);

        for (let y = 1; y < h - 1; y++) {
            for (let x = 1; x < w - 1; x++) {
                const idx = (y * w + x) * 4;
                if (copy[idx + 3] < 24) continue;
                for (let c = 0; c < 3; c++) {
                    const sharp = copy[idx + c] * 5
                        - copy[((y - 1) * w + x) * 4 + c]
                        - copy[((y + 1) * w + x) * 4 + c]
                        - copy[(y * w + x - 1) * 4 + c]
                        - copy[(y * w + x + 1) * 4 + c];
                    const blended = copy[idx + c] * 0.80 + sharp * 0.20;
                    // Punchy broadcast contrast + subtle brightness lift
                    d[idx + c] = clamp((blended - 128) * 1.07 + 131, 0, 255);
                }
            }
        }
        ctx.putImageData(imgData, 0, 0);
    }

    /**
     * Renders final 384x384 transparent XBALL Pro Mini Face cutout with clean bust framing,
     * optional zoom/offset adjustments, studio rim glow, and bottom chest fade-out.
     */
    function renderAloBallMiniFaceCanvas(cutoutCanvas, faceInfo, options) {
        const size = 384;
        const zoom = options.zoom || 1.0;
        const offsetY = options.offsetY || 0; // -0.25 .. +0.25
        const style = options.style || 'pro'; // 'pro' | 'game3d'

        const box = faceInfo.boundingBox;
        const faceCx = box.originX + box.width * 0.5;
        const faceCy = box.originY + box.height * 0.5;

        // XBALL Pro bust geometry: head + hair + shoulders/collar
        const baseSpan = Math.max(box.width, box.height) * 2.38;
        const cropSpan = baseSpan / zoom;

        // Place eyes ~35% from top, leaving headroom for hair and room for shoulders below
        const srcX = faceCx - cropSpan * 0.5;
        const srcY = (faceCy - cropSpan * 0.34) + (offsetY * cropSpan * 0.4);

        const out = document.createElement('canvas');
        out.width = size;
        out.height = size;
        const ctx = out.getContext('2d', { willReadFrequently: true });
        ctx.imageSmoothingEnabled = true;
        ctx.imageSmoothingQuality = 'high';

        // Draw cutout person with studio filter
        ctx.save();
        if (style === 'game3d') {
            ctx.filter = 'contrast(1.06) saturate(1.16) brightness(1.03)';
        } else {
            ctx.filter = 'contrast(1.04) saturate(1.08) brightness(1.02)';
        }
        ctx.drawImage(cutoutCanvas, srcX, srcY, cropSpan, cropSpan, 0, 0, size, size);
        ctx.restore();

        // Apply pixel-level studio or 3D game-render shader
        if (style === 'game3d') {
            applyGameRenderShader(out);
        } else {
            applyProStudioGrade(out);
        }

        // Subtle golden-white EA Sports stadium rim glow behind silhouette
        const rimCanvas = document.createElement('canvas');
        rimCanvas.width = size;
        rimCanvas.height = size;
        const rctx = rimCanvas.getContext('2d');
        rctx.save();
        rctx.shadowColor = style === 'game3d' ? 'rgba(255, 232, 160, 0.55)' : 'rgba(255, 255, 255, 0.35)';
        rctx.shadowBlur = style === 'game3d' ? 10 : 6;
        rctx.shadowOffsetX = 0;
        rctx.shadowOffsetY = -1;
        rctx.drawImage(out, 0, 0);
        rctx.restore();

        // XBALL Pro bottom chest alpha fade-out (bottom 20%)
        const fadeMask = document.createElement('canvas');
        fadeMask.width = size;
        fadeMask.height = size;
        const mctx = fadeMask.getContext('2d');
        const grad = mctx.createLinearGradient(0, size * 0.78, 0, size);
        grad.addColorStop(0, 'rgba(0, 0, 0, 1)');
        grad.addColorStop(0.65, 'rgba(0, 0, 0, 0.55)');
        grad.addColorStop(1, 'rgba(0, 0, 0, 0)');
        mctx.fillStyle = '#000000';
        mctx.fillRect(0, 0, size, size * 0.78);
        mctx.fillStyle = grad;
        mctx.fillRect(0, size * 0.78, size, size * 0.22);

        rctx.globalCompositeOperation = 'destination-in';
        rctx.drawImage(fadeMask, 0, 0);
        rctx.globalCompositeOperation = 'source-over';

        return rimCanvas;
    }

    function encodeMiniFaceDataUrl(canvas) {
        // Prefer compact transparent WebP (~20-45KB); gracefully fall back to PNG
        try {
            const webp = canvas.toDataURL('image/webp', 0.88);
            if (webp && webp.startsWith('data:image/webp;base64,')) {
                return webp;
            }
        } catch (_) { }
        return canvas.toDataURL('image/png');
    }

    function encodeCompactOriginalJpeg(sourceCanvas) {
        const maxW = 512;
        const scale = Math.min(1, maxW / Math.max(sourceCanvas.width, sourceCanvas.height));
        const c = document.createElement('canvas');
        c.width = Math.max(1, Math.round(sourceCanvas.width * scale));
        c.height = Math.max(1, Math.round(sourceCanvas.height * scale));
        c.getContext('2d').drawImage(sourceCanvas, 0, 0, c.width, c.height);
        return c.toDataURL('image/jpeg', 0.82);
    }

    // =========================================================================
    // GLOBAL XBALL MINI FACE STUDIO MODAL UI
    // =========================================================================
    let studioState = {
        options: null,
        sourceCanvas: null,
        cutoutCanvas: null,
        faceInfo: null,
        style: 'pro',
        zoom: 1.0,
        offsetY: 0,
        finalDataUrl: null,
        isProcessing: false
    };

    function ensureStudioModal() {
        let el = document.getElementById('aloballMiniFaceModal');
        if (el) return el;

        const styleTag = `
        <style id="aloballMiniFaceStyles">
            .mf-dropzone {
                border: 2px dashed rgba(16, 185, 129, 0.5);
                border-radius: 16px;
                padding: 24px 16px;
                text-align: center;
                cursor: pointer;
                transition: all .2s ease;
                background: rgba(16, 185, 129, 0.05);
            }
            .mf-dropzone:hover, .mf-dropzone.is-drag {
                border-color: #10b981;
                background: rgba(16, 185, 129, 0.12);
            }
            .mf-preview-stage {
                display: grid;
                grid-template-columns: 1fr 1fr;
                gap: 16px;
                align-items: center;
            }
            @media (max-width: 640px) {
                .mf-preview-stage { grid-template-columns: 1fr; }
            }
            .mf-card-preview {
                width: 210px;
                height: 288px;
                margin: 0 auto;
                border-radius: 18px 18px 46px 46px / 18px 18px 34px 34px;
                background: linear-gradient(155deg, #FEF08A 0%, #EAB308 55%, #A16207 100%);
                border: 2px solid #FDE68A;
                box-shadow: 0 18px 40px -10px rgba(234, 179, 8, 0.55), inset 0 1px 0 rgba(255,255,255,0.8);
                position: relative;
                overflow: hidden;
                padding: 12px 14px;
                color: #2A1A02;
                display: flex;
                flex-direction: column;
                justify-content: space-between;
            }
            .mf-card-preview__top {
                position: relative;
                height: 175px;
                display: flex;
                justify-content: space-between;
            }
            .mf-card-preview__meta {
                display: flex;
                flex-direction: column;
                align-items: center;
                font-family: 'Barlow Condensed', 'Be Vietnam Pro', sans-serif;
                line-height: 0.95;
                z-index: 3;
            }
            .mf-card-preview__ovr { font-size: 36px; font-weight: 900; }
            .mf-card-preview__pos { font-size: 14px; font-weight: 800; margin-top: 2px; }
            .mf-card-preview__img {
                position: absolute;
                right: -6px;
                bottom: -6px;
                width: 158px;
                height: 168px;
                object-fit: contain;
                object-position: center bottom;
                filter: drop-shadow(0 8px 14px rgba(0,0,0,0.38));
                z-index: 2;
            }
            .mf-card-preview__name {
                text-align: center;
                border-top: 1px solid rgba(42, 26, 2, 0.25);
                padding-top: 6px;
                font-family: 'Barlow Condensed', 'Be Vietnam Pro', sans-serif;
                font-size: 20px;
                font-weight: 900;
                text-transform: uppercase;
                letter-spacing: 0.5px;
                z-index: 3;
            }
            .mf-card-preview__sub {
                text-align: center;
                font-size: 10px;
                font-weight: 700;
                opacity: 0.8;
                text-transform: uppercase;
                letter-spacing: 1px;
            }
            .mf-style-pill {
                border-radius: 12px;
                padding: 10px 12px;
                border: 1.5px solid rgba(148, 163, 184, 0.35);
                cursor: pointer;
                text-align: left;
                background: transparent;
                color: inherit;
                transition: all .15s ease;
                width: 100%;
            }
            .mf-style-pill.active {
                border-color: #10b981;
                background: rgba(16, 185, 129, 0.14);
                box-shadow: 0 0 0 2px rgba(16, 185, 129, 0.2);
            }
            .mf-check-grid {
                background-image: linear-gradient(45deg, rgba(148,163,184,0.14) 25%, transparent 25%),
                                  linear-gradient(-45deg, rgba(148,163,184,0.14) 25%, transparent 25%),
                                  linear-gradient(45deg, transparent 75%, rgba(148,163,184,0.14) 75%),
                                  linear-gradient(-45deg, transparent 75%, rgba(148,163,184,0.14) 75%);
                background-size: 16px 16px;
                background-position: 0 0, 0 8px, 8px -8px, -8px 0;
                border-radius: 14px;
                padding: 8px;
                border: 1px solid rgba(148, 163, 184, 0.25);
            }
        </style>`;

        const modalHtml = `
        <div class="modal fade" id="aloballMiniFaceModal" tabindex="-1" aria-labelledby="mfModalLabel" aria-hidden="true">
            <div class="modal-dialog modal-dialog-centered modal-lg">
                <div class="modal-content rounded-4 border-0 shadow-lg">
                    <div class="modal-header border-bottom">
                        <div>
                            <h5 class="modal-title fw-bold mb-0" id="mfModalLabel">
                                Tạo Ảnh Đại Diện Miniface AI
                            </h5>
                            <small class="text-muted">AI tự nhận diện khuôn mặt thật, tách nền &amp; dựng chân dung Miniface sắc nét</small>
                        </div>
                        <button type="button" class="btn-close" data-bs-dismiss="modal" aria-label="Đóng"></button>
                    </div>
                    <div class="modal-body p-3 p-md-4">
                        <input type="file" id="mfFileInput" accept="image/jpeg,image/png,image/webp" class="d-none" />

                        <div id="mfErrorBox" class="alert alert-danger d-none align-items-center gap-2 mb-3" role="alert">
                            <i data-lucide="alert-octagon" class="fs-5" aria-hidden="true"></i>
                            <div id="mfErrorText" class="fw-semibold"></div>
                        </div>

                        <div id="mfDropzone" class="mf-dropzone mb-3">
                            <div class="fs-1 text-success mb-1"><i data-lucide="scan-face" aria-hidden="true"></i></div>
                            <div class="fw-bold mb-1">Chọn hoặc kéo thả ảnh chân dung có mặt thật</div>
                            <div class="small text-muted mb-2">Hỗ trợ JPG, PNG, WebP · Chụp thẳng mặt, đủ sáng để AI tách nền đẹp nhất</div>
                            <button type="button" class="btn btn-success btn-sm px-4 fw-bold" id="mfPickBtn">
                                <i data-lucide="upload" class="me-1" aria-hidden="true"></i>Chọn ảnh từ thiết bị
                            </button>
                        </div>

                        <div id="mfLoadingBox" class="text-center py-4 d-none">
                            <div class="spinner-border text-success mb-3" style="width: 2.6rem; height: 2.6rem;" role="status"></div>
                            <div class="fw-bold" id="mfLoadingStep">Đang khởi động AI quét khuôn mặt thật...</div>
                            <div class="small text-muted mt-1">Xử lý trực tiếp bằng mạng nơ-ron MediaPipe AI · Bảo mật tuyệt đối</div>
                        </div>

                        <div id="mfEditorBox" class="d-none">
                            <div class="d-flex flex-wrap align-items-center justify-content-between gap-2 mb-3">
                                <span class="badge bg-success px-3 py-2" id="mfVerifiedBadge">
                                    Đã xác thực khuôn mặt thật
                                </span>
                                <button type="button" class="btn btn-sm btn-outline-secondary" id="mfChangePhotoBtn">
                                    <i data-lucide="repeat" class="me-1" aria-hidden="true"></i>Chọn ảnh khác
                                </button>
                            </div>

                            <div class="mf-preview-stage mb-3">
                                <div class="text-center">
                                    <div class="small fw-bold text-muted mb-2 text-uppercase">Xem trước trên Thẻ XBALL Pro</div>
                                    <div class="mf-card-preview">
                                        <div class="mf-card-preview__top">
                                            <div class="mf-card-preview__meta">
                                                <span class="mf-card-preview__ovr" id="mfPreviewOvr">85</span>
                                                <span class="mf-card-preview__pos" id="mfPreviewPos">ST</span>
                                            </div>
                                            <img id="mfCardPreviewImg" class="mf-card-preview__img" alt="XBALL MiniFace Preview" />
                                        </div>
                                        <div>
                                            <div class="mf-card-preview__name" id="mfPreviewName">PLAYER</div>
                                            <div class="mf-card-preview__sub">XBALL · PRO CARD</div>
                                        </div>
                                    </div>
                                </div>

                                <div>
                                    <div class="small fw-bold text-muted mb-2 text-uppercase">Phong cách Mini Face AI</div>
                                    <div class="d-grid gap-2 mb-3">
                                        <button type="button" class="mf-style-pill active" data-mf-style="pro">
                                            <div class="fw-bold small"><i data-lucide="camera" class="text-success me-1" aria-hidden="true"></i>XBALL Pro Cutout</div>
                                            <div class="small text-muted" style="font-size:11.5px;">Tách nền sạch, ánh sáng studio &amp; mờ chân áo chuẩn thẻ cầu thủ XBALL</div>
                                        </button>
                                        <button type="button" class="mf-style-pill" data-mf-style="game3d">
                                            <div class="fw-bold small"><i data-lucide="wand-sparkles" class="text-warning me-1" aria-hidden="true"></i>XBALL 3D Pro Render</div>
                                            <div class="small text-muted" style="font-size:11.5px;">AI xử lý bề mặt mượt &amp; viền sáng phong cách đồ họa game EA Sports</div>
                                        </button>
                                    </div>

                                    <div class="mb-2">
                                        <label class="form-label small fw-bold d-flex justify-content-between mb-1">
                                            <span>Thu phóng khuôn mặt</span>
                                            <span id="mfZoomLabel">100%</span>
                                        </label>
                                        <input type="range" id="mfZoomRange" class="form-range" min="0.80" max="1.35" step="0.02" value="1.00" />
                                    </div>
                                    <div class="mb-2">
                                        <label class="form-label small fw-bold d-flex justify-content-between mb-1">
                                            <span>Căn vị trí lên / xuống</span>
                                            <span id="mfOffsetLabel">0</span>
                                        </label>
                                        <input type="range" id="mfOffsetRange" class="form-range" min="-0.25" max="0.25" step="0.02" value="0.00" />
                                    </div>

                                    <div class="d-flex align-items-center gap-2 mt-2">
                                        <div class="mf-check-grid" style="width: 68px; height: 68px; flex-shrink: 0;">
                                            <img id="mfCutoutThumb" style="width: 100%; height: 100%; object-fit: contain;" alt="Cutout PNG" />
                                        </div>
                                        <div class="small text-muted" style="font-size: 11.5px;">
                                            File tách nền trong suốt chuẩn Miniface, tự đồng bộ lên Miniface, Xây dựng đội hình &amp; Hồ sơ cá nhân.
                                        </div>
                                    </div>
                                </div>
                            </div>
                        </div>
                    </div>
                    <div class="modal-footer border-top d-flex justify-content-between">
                        <button type="button" class="btn btn-outline-secondary px-4" data-bs-dismiss="modal">Đóng</button>
                        <button type="button" class="btn btn-success px-4 fw-bold d-none" id="mfSaveBtn">
                            <i data-lucide="check-circle" class="me-1" aria-hidden="true"></i>Lưu XBALL MiniFace
                        </button>
                    </div>
                </div>
            </div>
        </div>`;

        document.head.insertAdjacentHTML('beforeend', styleTag);
        document.body.insertAdjacentHTML('beforeend', modalHtml);
        el = document.getElementById('aloballMiniFaceModal');
        bindStudioEvents(el);
        return el;
    }

    function showStudioError(msg) {
        const box = document.getElementById('mfErrorBox');
        const txt = document.getElementById('mfErrorText');
        if (!box || !txt) return;
        txt.textContent = msg;
        box.classList.remove('d-none');
        box.classList.add('d-flex');
    }

    function hideStudioError() {
        const box = document.getElementById('mfErrorBox');
        if (!box) return;
        box.classList.add('d-none');
        box.classList.remove('d-flex');
    }

    function updateRenderedPreview() {
        if (!studioState.cutoutCanvas || !studioState.faceInfo) return;
        const rendered = renderAloBallMiniFaceCanvas(studioState.cutoutCanvas, studioState.faceInfo, {
            style: studioState.style,
            zoom: studioState.zoom,
            offsetY: studioState.offsetY
        });
        const dataUrl = encodeMiniFaceDataUrl(rendered);
        studioState.finalDataUrl = dataUrl;

        const cardImg = document.getElementById('mfCardPreviewImg');
        const thumbImg = document.getElementById('mfCutoutThumb');
        if (cardImg) cardImg.src = dataUrl;
        if (thumbImg) thumbImg.src = dataUrl;
    }

    async function handleSelectedFile(file) {
        if (!file || studioState.isProcessing) return;
        studioState.isProcessing = true;
        hideStudioError();

        const dropzone = document.getElementById('mfDropzone');
        const loading = document.getElementById('mfLoadingBox');
        const stepEl = document.getElementById('mfLoadingStep');
        const editor = document.getElementById('mfEditorBox');
        const saveBtn = document.getElementById('mfSaveBtn');

        dropzone.classList.add('d-none');
        editor.classList.add('d-none');
        saveBtn.classList.add('d-none');
        loading.classList.remove('d-none');

        try {
            stepEl.textContent = 'Bước 1/3 · Đang phân tích ảnh & nhận diện khuôn mặt thật...';
            const img = await loadFileAsImage(file);
            const srcCanvas = normalizeSourceCanvas(img, 960);

            const faceInfo = await detectPrimaryRealFace(srcCanvas);

            stepEl.textContent = 'Bước 2/3 · Đã thấy khuôn mặt thật! AI đang tách nền & dựng chân dung...';
            const cutoutCanvas = await buildForegroundCutoutCanvas(srcCanvas, faceInfo);

            stepEl.textContent = 'Bước 3/3 · Đang dựng XBALL MiniFace chuẩn thẻ cầu thủ Pro...';
            studioState.sourceCanvas = srcCanvas;
            studioState.cutoutCanvas = cutoutCanvas;
            studioState.faceInfo = faceInfo;
            studioState.zoom = 1.0;
            studioState.offsetY = 0;

            const zoomRange = document.getElementById('mfZoomRange');
            const offsetRange = document.getElementById('mfOffsetRange');
            if (zoomRange) zoomRange.value = '1.00';
            if (offsetRange) offsetRange.value = '0.00';
            document.getElementById('mfZoomLabel').textContent = '100%';
            document.getElementById('mfOffsetLabel').textContent = '0';

            const pct = Math.round(faceInfo.confidence * 100);
            document.getElementById('mfVerifiedBadge').innerHTML =
                `<i data-lucide="badge-check" class="me-1" aria-hidden="true"></i>Đã xác thực khuôn mặt thật (${pct}%)`;

            updateRenderedPreview();

            loading.classList.add('d-none');
            editor.classList.remove('d-none');
            saveBtn.classList.remove('d-none');
        } catch (err) {
            loading.classList.add('d-none');
            dropzone.classList.remove('d-none');
            showStudioError(err && err.message ? err.message : REAL_FACE_ERROR);
        } finally {
            studioState.isProcessing = false;
            const fileInput = document.getElementById('mfFileInput');
            if (fileInput) fileInput.value = '';
        }
    }

    async function saveCurrentMiniFace() {
        if (!studioState.finalDataUrl || !studioState.faceInfo) return;
        const saveBtn = document.getElementById('mfSaveBtn');
        const origHtml = saveBtn.innerHTML;
        saveBtn.disabled = true;
        saveBtn.innerHTML = '<span class="spinner-border spinner-border-sm me-2"></span>Đang lưu Mini Face...';
        hideStudioError();

        try {
            const opts = studioState.options || {};
            const payload = {
                playerId: opts.playerId || null,
                userId: opts.userId || null,
                miniFaceDataUrl: studioState.finalDataUrl,
                originalPhotoDataUrl: studioState.sourceCanvas ? encodeCompactOriginalJpeg(studioState.sourceCanvas) : null,
                faceDetected: true,
                faceConfidence: studioState.faceInfo.confidence,
                faceCount: studioState.faceInfo.count || 1,
                style: studioState.style
            };

            const csrfToken =
                document.querySelector('meta[name="csrf-token"]')?.getAttribute('content') ||
                document.querySelector('input[name="__RequestVerificationToken"]')?.value ||
                '';

            const headers = { 'Content-Type': 'application/json' };
            if (csrfToken) {
                headers['RequestVerificationToken'] = csrfToken;
            }

            const res = await fetch('/api/avatar/mini-face', {
                method: 'POST',
                headers,
                body: JSON.stringify(payload)
            });

            const data = await res.json().catch(() => ({}));
            if (!res.ok) {
                throw new Error(data.error || REAL_FACE_ERROR);
            }

            const modalEl = document.getElementById('aloballMiniFaceModal');
            const modalInst = bootstrap.Modal.getInstance(modalEl);
            if (modalInst) modalInst.hide();

            if (typeof opts.onSaved === 'function') {
                opts.onSaved(data);
            }
        } catch (err) {
            showStudioError(err && err.message ? err.message : 'Không thể lưu ảnh đại diện.');
        } finally {
            saveBtn.disabled = false;
            saveBtn.innerHTML = origHtml;
        }
    }

    function bindStudioEvents(el) {
        const fileInput = el.querySelector('#mfFileInput');
        const dropzone = el.querySelector('#mfDropzone');
        const pickBtn = el.querySelector('#mfPickBtn');
        const changeBtn = el.querySelector('#mfChangePhotoBtn');
        const saveBtn = el.querySelector('#mfSaveBtn');
        const zoomRange = el.querySelector('#mfZoomRange');
        const offsetRange = el.querySelector('#mfOffsetRange');

        pickBtn.addEventListener('click', (e) => { e.stopPropagation(); fileInput.click(); });
        dropzone.addEventListener('click', () => fileInput.click());
        changeBtn.addEventListener('click', () => fileInput.click());

        dropzone.addEventListener('dragover', (e) => { e.preventDefault(); dropzone.classList.add('is-drag'); });
        dropzone.addEventListener('dragleave', () => dropzone.classList.remove('is-drag'));
        dropzone.addEventListener('drop', (e) => {
            e.preventDefault();
            dropzone.classList.remove('is-drag');
            if (e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files[0]) {
                handleSelectedFile(e.dataTransfer.files[0]);
            }
        });

        fileInput.addEventListener('change', () => {
            if (fileInput.files && fileInput.files[0]) {
                handleSelectedFile(fileInput.files[0]);
            }
        });

        el.querySelectorAll('[data-mf-style]').forEach((btn) => {
            btn.addEventListener('click', () => {
                el.querySelectorAll('[data-mf-style]').forEach(b => b.classList.remove('active'));
                btn.classList.add('active');
                studioState.style = btn.getAttribute('data-mf-style') || 'pro';
                updateRenderedPreview();
            });
        });

        zoomRange.addEventListener('input', () => {
            studioState.zoom = parseFloat(zoomRange.value) || 1.0;
            el.querySelector('#mfZoomLabel').textContent = Math.round(studioState.zoom * 100) + '%';
            updateRenderedPreview();
        });

        offsetRange.addEventListener('input', () => {
            studioState.offsetY = parseFloat(offsetRange.value) || 0;
            el.querySelector('#mfOffsetLabel').textContent = Math.round(studioState.offsetY * 100);
            updateRenderedPreview();
        });

        saveBtn.addEventListener('click', saveCurrentMiniFace);
    }

    window.AloBallMiniFace = {
        open: function (options) {
            const opts = options || {};
            const modalEl = ensureStudioModal();

            studioState.options = opts;
            studioState.sourceCanvas = null;
            studioState.cutoutCanvas = null;
            studioState.faceInfo = null;
            studioState.finalDataUrl = null;
            studioState.style = 'pro';

            hideStudioError();
            modalEl.querySelector('#mfDropzone').classList.remove('d-none');
            modalEl.querySelector('#mfLoadingBox').classList.add('d-none');
            modalEl.querySelector('#mfEditorBox').classList.add('d-none');
            modalEl.querySelector('#mfSaveBtn').classList.add('d-none');

            modalEl.querySelectorAll('[data-mf-style]').forEach(b => {
                b.classList.toggle('active', b.getAttribute('data-mf-style') === 'pro');
            });

            modalEl.querySelector('#mfPreviewName').textContent = (opts.displayName || 'CẦU THỦ').toUpperCase();
            modalEl.querySelector('#mfPreviewPos').textContent = (opts.posCode || 'ST').toUpperCase();
            modalEl.querySelector('#mfPreviewOvr').textContent = String(opts.ovr || 84);

            const modal = bootstrap.Modal.getOrCreateInstance(modalEl);
            modal.show();
        }
    };
})();
