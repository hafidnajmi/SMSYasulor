(function (window) {
    'use strict';

    const MAX_FILE_BYTES = 15 * 1024 * 1024;
    const ALLOWED_MIMES = ['image/png', 'image/jpeg', 'image/jpg', 'image/webp', 'image/gif', 'image/bmp'];

    class PoleCanvasEditor {
        constructor() {
            this.state = {
                sectionKey: '',
                sectionTitle: '',
                isPaletload: false,
                isBiphaseDoc: false,
                isSmallNote: false,
                dims: { width: 640, height: 175 },
                images: [],
                annotations: [],
                selectedItemId: null,
                editingTextId: null,
                dragState: null,
                paletload: { outerBox: '', layers: '', fg: '', pcsPerBox: '' }
            };
            this.onSave = null;
            this.onAlert = null;
            this._boundMouseMove = this._onMouseMove.bind(this);
            this._boundMouseUp = this._onMouseUp.bind(this);
            this._boundKeyDown = this._onKeyDown.bind(this);
            this._boundPaste = this._onPaste.bind(this);
            this._initialized = false;
        }

        init(options) {
            this.onSave = options.onSave;
            this.onAlert = options.onAlert || ((t, m) => alert(m));
            if (this._initialized) return;
            this._initialized = true;

            const fileInput = document.getElementById('poleCanvasFileInput');
            if (fileInput) {
                fileInput.addEventListener('change', (e) => this._handleFileSelect(e));
            }

            const canvas = document.getElementById('pole-canvas-container');
            if (canvas) {
                canvas.addEventListener('click', (e) => {
                    if (e.target === canvas || e.target.id === 'pole-canvas-image-layer' || e.target.id === 'pole-canvas-svg' || e.target.id === 'pole-canvas-html-layer') {
                        this.state.selectedItemId = null;
                        this.state.editingTextId = null;
                        this.render();
                    }
                });
                canvas.addEventListener('dragover', (e) => {
                    if (e.dataTransfer && Array.from(e.dataTransfer.types || []).includes('Files')) {
                        e.preventDefault();
                        canvas.style.outline = '2px dashed #0078D4';
                    }
                });
                canvas.addEventListener('dragleave', () => {
                    canvas.style.outline = '';
                });
                canvas.addEventListener('drop', (e) => this._onDrop(e));
            }

            const bindBtn = (id, fn) => {
                const el = document.getElementById(id);
                if (el) el.addEventListener('click', fn);
            };
            bindBtn('btnCanvasUpload', () => fileInput && fileInput.click());
            bindBtn('btnCanvasRotate', () => this.rotateSelected());
            bindBtn('btnCanvasArrow', () => this.addArrow());
            bindBtn('btnCanvasDim', () => this.addDimension());
            bindBtn('btnCanvasText', () => this.addText());
            bindBtn('btnCanvasNote', () => this.addNote());
            bindBtn('btnCanvasCircle', () => this.addCircle());
            bindBtn('btnCanvasDelete', () => this.deleteSelected());
            bindBtn('btnCanvasSaveResult', () => this.saveResult());

            const obInput = document.getElementById('inpPaletOuterBox');
            const layInput = document.getElementById('inpPaletLayers');
            const pcsInput = document.getElementById('inpPaletPcsPerBox');
            const fgInput = document.getElementById('inpPaletFg');

            if (obInput) obInput.addEventListener('input', e => this.updatePaletOuterBox(e.target.value));
            if (layInput) layInput.addEventListener('input', e => this.updatePaletLayers(e.target.value));
            if (pcsInput) pcsInput.addEventListener('input', e => this.updatePaletPcsPerBox(e.target.value));
            if (fgInput) fgInput.addEventListener('input', e => this.updatePaletFg(e.target.value));

            document.querySelectorAll('.pole-preset-btn').forEach(btn => {
                btn.addEventListener('click', () => this.updatePaletPcsPerBox(btn.dataset.val || ''));
            });

            window.addEventListener('mousemove', this._boundMouseMove);
            window.addEventListener('mouseup', this._boundMouseUp);
            window.addEventListener('keydown', this._boundKeyDown);
            window.addEventListener('paste', this._boundPaste);
        }

        _toCamelKeys(obj) {
            if (!obj || typeof obj !== 'object') return obj;
            if (Array.isArray(obj)) return obj.map(item => this._toCamelKeys(item));
            const out = {};
            for (const [k, v] of Object.entries(obj)) {
                const ck = k ? (k.charAt(0).toLowerCase() + k.slice(1)) : k;
                const val = (v && typeof v === 'object') ? this._toCamelKeys(v) : v;
                if (k === ck || !(ck in out)) out[ck] = val;
            }
            return out;
        }

        open(opts) {
            const { sectionKey, sectionTitle, isPaletload, dims, existingData, specA6Data, isBiphaseDoc, isMscSection, modalTitlePrefix } = opts;
            this.state.sectionKey = sectionKey;
            this.state.sectionTitle = sectionTitle;
            this.state.isPaletload = !!isPaletload;
            this.state.isBiphaseDoc = !!isBiphaseDoc;
            this.state.isSmallNote = !!(isMscSection || this.state.isBiphaseDoc || sectionKey === 'A.3_MSC');
            this.state.dims = dims || { width: 640, height: 175 };
            this.state.editingTextId = null;
            this.state.dragState = null;

            const existing = this._toCamelKeys(existingData || {});
            const scene = (existing.sceneState && typeof existing.sceneState === 'object') ? existing.sceneState : null;
            const isSmallNote = this.state.isSmallNote;

            let annotations = ((scene && Array.isArray(scene.annotations) ? scene.annotations : []) || []).map(a => {
                const clone = { ...a };
                if (clone.type === 'text') {
                    clone.color = '#000000';
                    clone.fontSize = clone.fontSize || 12;
                    clone.isBold = true;
                } else if (clone.type === 'note') {
                    const defFs = isSmallNote ? 8.5 : 11;
                    clone.bg = '#FFFFFF';
                    clone.border = (clone.border && clone.border !== '#D97706') ? clone.border : '#EF4444';
                    clone.text = clone.text || 'NOTE';
                    clone.fontSize = (isSmallNote && (!clone.fontSize || clone.fontSize === 11)) ? 8.5 : (clone.fontSize || defFs);
                }
                return clone;
            });

            const hasNote = annotations.some(a => a.type === 'note');
            if (!hasNote && existing.note && existing.note.trim() && existing.note.trim() !== 'NOTE' && !scene) {
                annotations.push({
                    id: 'note_' + Date.now(),
                    type: 'note',
                    x: isSmallNote ? 40 : 90,
                    y: 20,
                    width: isSmallNote ? 120 : 140,
                    height: isSmallNote ? 50 : 60,
                    fontSize: isSmallNote ? 8.5 : 11,
                    text: existing.note,
                    bg: '#FFFFFF',
                    border: '#EF4444',
                    color: '#000000'
                });
            }

            const hasAnyAnn = annotations.length > 0;
            let loadedImages = [];

            if (scene) {
                if (Array.isArray(scene.images)) {
                    loadedImages = scene.images
                        .filter(im => {
                            if (!im || !im.src) return false;
                            if (im.src === existing.imageDataUrl || im.src === scene.imageDataUrl) {
                                return !hasAnyAnn && !isPaletload;
                            }
                            return true;
                        })
                        .map((im, idx) => ({
                            id: im.id || `img_${Date.now()}_${idx}`,
                            src: im.src,
                            left: im.left ?? 30,
                            top: im.top ?? 15,
                            width: im.width ?? (this.state.dims.width - 60),
                            height: im.height ?? (this.state.dims.height - 30),
                            rotation: im.rotation ?? (scene.rotation || 0),
                            cropLeft: im.cropLeft ?? 0,
                            cropTop: im.cropTop ?? 0,
                            cropRight: im.cropRight ?? 0,
                            cropBottom: im.cropBottom ?? 0
                        }));
                } else if (scene.imageState && scene.imageState.src && (!hasAnyAnn || (scene.imageState.src !== existing.imageDataUrl))) {
                    loadedImages = [{
                        id: scene.imageState.id || 'img_1',
                        src: scene.imageState.src,
                        left: scene.imageState.left ?? 30,
                        top: scene.imageState.top ?? 15,
                        width: scene.imageState.width ?? (this.state.dims.width - 60),
                        height: scene.imageState.height ?? (this.state.dims.height - 30),
                        rotation: scene.rotation ?? 0,
                        cropLeft: scene.imageState.cropLeft ?? 0,
                        cropTop: scene.imageState.cropTop ?? 0,
                        cropRight: scene.imageState.cropRight ?? 0,
                        cropBottom: scene.imageState.cropBottom ?? 0
                    }];
                } else if (scene.imageSrc && (!hasAnyAnn || scene.imageSrc !== existing.imageDataUrl)) {
                    loadedImages = [{
                        id: 'img_1',
                        src: scene.imageSrc,
                        left: 30,
                        top: 15,
                        width: this.state.dims.width - 60,
                        height: this.state.dims.height - 30,
                        rotation: scene.rotation ?? 0,
                        cropLeft: 0,
                        cropTop: 0,
                        cropRight: 0,
                        cropBottom: 0
                    }];
                }
            }

            if (loadedImages.length === 0 && existing.imageDataUrl && !isPaletload && !hasAnyAnn) {
                loadedImages = [{
                    id: 'img_1',
                    src: existing.imageDataUrl,
                    left: 0,
                    top: 0,
                    width: this.state.dims.width,
                    height: this.state.dims.height,
                    rotation: 0,
                    cropLeft: 0,
                    cropTop: 0,
                    cropRight: 0,
                    cropBottom: 0
                }];
            }

            if (isPaletload) {
                loadedImages = loadedImages.filter(im => im.src !== existing.imageDataUrl);
            }

            this.state.images = loadedImages;
            this.state.annotations = annotations;
            this.state.selectedItemId = loadedImages.length > 0 ? loadedImages[0].id : (annotations.length > 0 ? annotations[0].id : null);

            let initOuter = existing.outerBox || (scene && scene.outerBox) || '';
            let initLayers = existing.layers || (scene && scene.layers) || '';
            let initFg = existing.fg || (scene && scene.fg) || '';

            if (isPaletload && !initOuter && !initLayers && !initFg && specA6Data) {
                initOuter = specA6Data.outerBox || specA6Data.paletloadOuterBox || '';
                initLayers = specA6Data.layers || specA6Data.paletloadLayers || '';
                initFg = specA6Data.fg || specA6Data.paletloadFg || '';
            }

            this.state.paletload.outerBox = initOuter ? String(initOuter) : '';
            this.state.paletload.layers = initLayers ? String(initLayers) : '';
            this.state.paletload.fg = initFg ? String(initFg) : '';

            const ob = parseFloat(this.state.paletload.outerBox) || 0;
            const lay = parseFloat(this.state.paletload.layers) || 0;
            const fg = parseFloat(this.state.paletload.fg) || 0;
            if (ob * lay > 0 && fg > 0) {
                const pcs = fg / (ob * lay);
                this.state.paletload.pcsPerBox = Number.isInteger(pcs) ? String(pcs) : pcs.toFixed(1);
            } else {
                this.state.paletload.pcsPerBox = '';
            }

            const prefix = modalTitlePrefix || (opts.isMscSection ? 'MSC ADM DATA INPUT' : 'POLE DATA INPUT');
            const titleTop = `${prefix} (${sectionTitle})`;
            const headerBarEl = document.getElementById('poleCanvasModalTitleBar');
            const headingEl = document.getElementById('poleCanvasModalHeading');
            if (headerBarEl) headerBarEl.textContent = titleTop;
            if (headingEl) headingEl.textContent = titleTop;

            const paletPanel = document.getElementById('polePaletloadPanel');
            if (paletPanel) paletPanel.style.display = isPaletload ? 'flex' : 'none';

            this._syncPaletInputs();
            this.render();

            const modalEl = document.getElementById('modalPoleCanvas');
            if (modalEl) {
                bootstrap.Modal.getOrCreateInstance(modalEl).show();
            }
        }

        _handleFileSelect(e) {
            const file = e.target.files && e.target.files[0];
            e.target.value = '';
            this._loadImageFile(file);
        }

        _onPaste(e) {
            const modalEl = document.getElementById('modalPoleCanvas');
            if (!modalEl || !modalEl.classList.contains('show')) return;

            const cd = e.clipboardData || window.clipboardData;
            if (!cd) return;

            let imageFile = null;
            if (cd.items && cd.items.length > 0) {
                for (const item of cd.items) {
                    if (item.kind === 'file' && (item.type || '').toLowerCase().startsWith('image/')) {
                        imageFile = item.getAsFile();
                        break;
                    }
                }
            }
            if (!imageFile && cd.files && cd.files.length > 0) {
                for (const f of cd.files) {
                    if ((f.type || '').toLowerCase().startsWith('image/')) {
                        imageFile = f;
                        break;
                    }
                }
            }

            if (!imageFile) return;

            e.preventDefault();
            this._loadImageFile(imageFile);
        }

        _onDrop(e) {
            const canvas = document.getElementById('pole-canvas-container');
            if (canvas) canvas.style.outline = '';

            const files = e.dataTransfer && e.dataTransfer.files;
            if (!files || files.length === 0) return;

            const imageFile = Array.from(files).find(f => (f.type || '').toLowerCase().startsWith('image/')) || files[0];
            e.preventDefault();
            this._loadImageFile(imageFile);
        }

        _loadImageFile(file) {
            if (!file) return;

            const mime = (file.type || '').toLowerCase();
            if (!ALLOWED_MIMES.includes(mime) && !mime.startsWith('image/')) {
                this.onAlert('Peringatan', 'Format file tidak didukung. Harap pilih atau paste gambar PNG, JPG, WebP, atau BMP.');
                return;
            }
            if (file.size > MAX_FILE_BYTES) {
                this.onAlert('Peringatan', 'Ukuran gambar terlalu besar (maksimal 15 MB).');
                return;
            }

            const reader = new FileReader();
            reader.onload = (evt) => {
                const rawDataUrl = evt.target && evt.target.result;
                if (typeof rawDataUrl !== 'string') return;
                const img = new Image();
                img.onload = () => {
                    let srcToStore = rawDataUrl;
                    try {
                        const maxDim = 1200;
                        let compW = img.width;
                        let compH = img.height;
                        if (compW > maxDim || compH > maxDim) {
                            const ratio = Math.min(maxDim / compW, maxDim / compH);
                            compW = Math.round(compW * ratio);
                            compH = Math.round(compH * ratio);
                        }
                        const compCanvas = document.createElement('canvas');
                        compCanvas.width = compW;
                        compCanvas.height = compH;
                        const compCtx = compCanvas.getContext('2d');
                        if (compCtx) {
                            compCtx.fillStyle = '#FFFFFF';
                            compCtx.fillRect(0, 0, compW, compH);
                            compCtx.drawImage(img, 0, 0, compW, compH);
                            srcToStore = compCanvas.toDataURL('image/jpeg', 0.85);
                        }
                    } catch {
                        srcToStore = rawDataUrl;
                    }

                    const dims = this.state.dims;
                    const maxW = dims.width - 60;
                    const maxH = dims.height - 40;
                    const scale = Math.min(maxW / img.width, maxH / img.height, 1);
                    const w = Math.max(60, Math.round(img.width * scale));
                    const h = Math.max(40, Math.round(img.height * scale));
                    const offset = (this.state.images.length % 8) * 20;
                    const l = Math.max(10, Math.min(dims.width - w - 10, Math.round((dims.width - w) / 2) + offset));
                    const t = Math.max(10, Math.min(dims.height - h - 10, Math.round((dims.height - h) / 2) + offset));

                    const newId = 'img_' + Date.now() + '_' + Math.random().toString(36).substring(2, 6);
                    this.state.images.push({
                        id: newId,
                        src: srcToStore,
                        left: l,
                        top: t,
                        width: w,
                        height: h,
                        rotation: 0,
                        cropLeft: 0,
                        cropTop: 0,
                        cropRight: 0,
                        cropBottom: 0
                    });
                    this.state.selectedItemId = newId;
                    this.render();
                };
                img.src = rawDataUrl;
            };
            reader.readAsDataURL(file);
        }

        rotateSelected() {
            const selId = this.state.selectedItemId;
            let rotated = false;
            this.state.images = this.state.images.map(img => {
                if (selId && (img.id === selId || (selId === 'image' && this.state.images.length === 1))) {
                    rotated = true;
                    return { ...img, rotation: ((img.rotation || 0) + 90) % 360 };
                }
                return img;
            });
            if (!rotated && this.state.images.length === 1) {
                this.state.images[0].rotation = ((this.state.images[0].rotation || 0) + 90) % 360;
            }
            this.render();
        }

        addArrow() {
            const item = { id: 'arrow_' + Date.now(), type: 'arrow', x1: 80, y1: 40, x2: 200, y2: 40, color: '#DC2626' };
            this.state.annotations.push(item);
            this.state.selectedItemId = item.id;
            this.render();
        }

        addDimension() {
            const item = { id: 'dim_' + Date.now(), type: 'dimension', x1: 60, y1: 40, x2: 220, y2: 40, text: '10 mm', color: '#DC2626' };
            this.state.annotations.push(item);
            this.state.selectedItemId = item.id;
            this.render();
        }

        addText() {
            const item = { id: 'text_' + Date.now(), type: 'text', x: 100, y: 30, width: 140, height: 35, text: 'DOUBLE-CLICK TO EDIT', fontSize: 11, isBold: true, color: '#000000' };
            this.state.annotations.push(item);
            this.state.selectedItemId = item.id;
            this.render();
        }

        addNote() {
            const isSmallNote = !!this.state.isSmallNote;
            const item = {
                id: 'note_' + Date.now(),
                type: 'note',
                x: isSmallNote ? 40 : 90,
                y: 20,
                width: isSmallNote ? 120 : 140,
                height: isSmallNote ? 50 : 60,
                fontSize: isSmallNote ? 8.5 : 11,
                text: 'NOTE',
                bg: '#FFFFFF',
                border: '#EF4444',
                color: '#000000'
            };
            this.state.annotations.push(item);
            this.state.selectedItemId = item.id;
            this.render();
        }

        addCircle() {
            const item = { id: 'circle_' + Date.now(), type: 'circle', x: 150, y: 40, radiusX: 30, radiusY: 30, radius: 30, color: '#DC2626' };
            this.state.annotations.push(item);
            this.state.selectedItemId = item.id;
            this.render();
        }

        deleteSelected() {
            const selId = this.state.selectedItemId;
            if (!selId) return;
            if (selId.startsWith('img_') || selId === 'image') {
                this.state.images = this.state.images.filter(im => im.id !== selId && selId !== 'image');
            } else {
                this.state.annotations = this.state.annotations.filter(a => a.id !== selId);
            }
            this.state.selectedItemId = null;
            this.state.editingTextId = null;
            this.render();
        }

        updatePaletOuterBox(val) {
            this.state.paletload.outerBox = val;
            this._recalcFgFromBoxes();
            this._syncPaletInputs();
            this._renderPaletBadge();
        }

        updatePaletLayers(val) {
            this.state.paletload.layers = val;
            this._recalcFgFromBoxes();
            this._syncPaletInputs();
            this._renderPaletBadge();
        }

        updatePaletPcsPerBox(val) {
            this.state.paletload.pcsPerBox = val;
            this._recalcFgFromBoxes();
            this._syncPaletInputs();
            this._renderPaletBadge();
        }

        updatePaletFg(val) {
            this.state.paletload.fg = val;
            const ob = parseFloat(this.state.paletload.outerBox) || 0;
            const lay = parseFloat(this.state.paletload.layers) || 0;
            const fg = parseFloat(val) || 0;
            const totalBox = ob * lay;
            if (totalBox > 0 && fg > 0) {
                const pcs = fg / totalBox;
                this.state.paletload.pcsPerBox = Number.isInteger(pcs) ? String(pcs) : pcs.toFixed(1);
            }
            this._syncPaletInputs(true);
            this._renderPaletBadge();
        }

        _recalcFgFromBoxes() {
            const ob = parseFloat(this.state.paletload.outerBox) || 0;
            const lay = parseFloat(this.state.paletload.layers) || 0;
            const pcs = parseFloat(this.state.paletload.pcsPerBox) || 0;
            if (ob > 0 && lay > 0 && pcs > 0) {
                this.state.paletload.fg = String(Math.round(ob * lay * pcs));
            }
        }

        _syncPaletInputs(skipFg) {
            const setVal = (id, v) => {
                const el = document.getElementById(id);
                if (el && el.value !== v) el.value = v;
            };
            setVal('inpPaletOuterBox', this.state.paletload.outerBox);
            setVal('inpPaletLayers', this.state.paletload.layers);
            setVal('inpPaletPcsPerBox', this.state.paletload.pcsPerBox);
            if (!skipFg) setVal('inpPaletFg', this.state.paletload.fg);

            const ob = parseFloat(this.state.paletload.outerBox) || 0;
            const lay = parseFloat(this.state.paletload.layers) || 0;
            const totalBox = ob * lay;
            const boxBadge = document.getElementById('paletTotalBoxBadge');
            if (boxBadge) {
                boxBadge.textContent = totalBox > 0 ? `${totalBox} Box` : '';
                boxBadge.style.display = totalBox > 0 ? 'inline-block' : 'none';
            }
            document.querySelectorAll('.pole-preset-btn').forEach(btn => {
                btn.classList.toggle('active', (btn.dataset.val || '') === String(this.state.paletload.pcsPerBox || ''));
            });
        }

        _renderPaletBadge() {
            const badge = document.getElementById('pole-canvas-palet-badge');
            if (!badge) return;
            if (!this.state.isPaletload) {
                badge.style.display = 'none';
                return;
            }
            badge.style.display = 'block';
            badge.replaceChildren();
            const rows = [
                `Jumlah Outer Box per layer  ~ ${this.state.paletload.outerBox || '...'} Box`,
                `Jumlah Layer                ~ ${this.state.paletload.layers || '...'} Layer`,
                `Jumlah FG per palet         ~ ${this.state.paletload.fg || '...'} pcs`
            ];
            rows.forEach(txt => {
                const d = document.createElement('div');
                d.style.whiteSpace = 'pre';
                d.textContent = txt;
                badge.appendChild(d);
            });
        }

        render() {
            const canvas = document.getElementById('pole-canvas-container');
            const imgLayer = document.getElementById('pole-canvas-image-layer');
            const svgLayer = document.getElementById('pole-canvas-svg');
            const htmlLayer = document.getElementById('pole-canvas-html-layer');
            if (!canvas || !imgLayer || !svgLayer || !htmlLayer) return;

            canvas.style.width = `${this.state.dims.width}px`;
            canvas.style.height = `${this.state.dims.height}px`;

            this._renderImages(imgLayer);
            this._renderPaletBadge();
            this._renderSvgAnnotations(svgLayer);
            this._renderHtmlAnnotations(htmlLayer);
        }

        _getCanvasRelative(e) {
            const rect = document.getElementById('pole-canvas-container').getBoundingClientRect();
            return { x: e.clientX - rect.left, y: e.clientY - rect.top };
        }

        _renderImages(layer) {
            layer.replaceChildren();
            this.state.images.forEach(imgItem => {
                const isSelected = this.state.selectedItemId === imgItem.id || (this.state.selectedItemId === 'image' && this.state.images.length === 1);
                const cropW = Math.max(1, imgItem.width - imgItem.cropLeft - imgItem.cropRight);
                const cropH = Math.max(1, imgItem.height - imgItem.cropTop - imgItem.cropBottom);

                const wrap = document.createElement('div');
                wrap.className = 'pole-img-layer';
                wrap.style.left = `${imgItem.left}px`;
                wrap.style.top = `${imgItem.top}px`;
                wrap.style.width = `${imgItem.width}px`;
                wrap.style.height = `${imgItem.height}px`;
                wrap.style.zIndex = isSelected ? '15' : '10';

                const viewport = document.createElement('div');
                viewport.className = 'pole-img-viewport';
                viewport.style.left = `${imgItem.cropLeft}px`;
                viewport.style.top = `${imgItem.cropTop}px`;
                viewport.style.width = `${cropW}px`;
                viewport.style.height = `${cropH}px`;

                const img = document.createElement('img');
                img.src = imgItem.src;
                img.alt = 'Pole Image';
                img.draggable = false;
                img.style.position = 'absolute';
                img.style.left = `${-imgItem.cropLeft}px`;
                img.style.top = `${-imgItem.cropTop}px`;
                img.style.width = `${imgItem.width}px`;
                img.style.height = `${imgItem.height}px`;
                img.style.maxWidth = 'none';
                img.style.maxHeight = 'none';
                img.style.transform = `rotate(${imgItem.rotation || 0}deg)`;
                img.style.transformOrigin = `${imgItem.width / 2}px ${imgItem.height / 2}px`;
                img.style.pointerEvents = 'none';
                viewport.appendChild(img);

                viewport.addEventListener('mousedown', (e) => {
                    e.stopPropagation();
                    this.state.selectedItemId = imgItem.id;
                    this.state.editingTextId = null;
                    const pt = this._getCanvasRelative(e);
                    this.state.dragState = {
                        mode: 'drag-image',
                        activeImageId: imgItem.id,
                        startX: pt.x, startY: pt.y,
                        initLeft: imgItem.left, initTop: imgItem.top,
                        initWidth: imgItem.width, initHeight: imgItem.height,
                        initCropL: imgItem.cropLeft, initCropT: imgItem.cropTop,
                        initCropR: imgItem.cropRight, initCropB: imgItem.cropBottom
                    };
                    this.render();
                });

                viewport.addEventListener('dblclick', (e) => {
                    e.stopPropagation();
                    imgItem.cropLeft = 0;
                    imgItem.cropTop = 0;
                    imgItem.cropRight = 0;
                    imgItem.cropBottom = 0;
                    this.render();
                });

                viewport.addEventListener('wheel', (e) => {
                    e.preventDefault();
                    e.stopPropagation();
                    const zoomFactor = e.deltaY < 0 ? 1.05 : 0.95;
                    const newW = Math.max(30, Math.min(1600, Math.round(imgItem.width * zoomFactor)));
                    const newH = Math.max(20, Math.min(1200, Math.round(imgItem.height * zoomFactor)));
                    const r = newW / imgItem.width;
                    imgItem.width = newW;
                    imgItem.height = newH;
                    imgItem.cropLeft = Math.round(imgItem.cropLeft * r);
                    imgItem.cropTop = Math.round(imgItem.cropTop * r);
                    imgItem.cropRight = Math.round(imgItem.cropRight * r);
                    imgItem.cropBottom = Math.round(imgItem.cropBottom * r);
                    this.render();
                }, { passive: false });

                wrap.appendChild(viewport);

                if (isSelected) {
                    const selBorder = document.createElement('div');
                    selBorder.className = 'pole-sel-border';
                    selBorder.style.left = `${imgItem.cropLeft}px`;
                    selBorder.style.top = `${imgItem.cropTop}px`;
                    selBorder.style.width = `${cropW}px`;
                    selBorder.style.height = `${cropH}px`;
                    wrap.appendChild(selBorder);

                    const corners = [
                        { h: 'tl', x: imgItem.cropLeft, y: imgItem.cropTop, cur: 'nwse-resize' },
                        { h: 'tr', x: imgItem.width - imgItem.cropRight, y: imgItem.cropTop, cur: 'nesw-resize' },
                        { h: 'bl', x: imgItem.cropLeft, y: imgItem.height - imgItem.cropBottom, cur: 'nesw-resize' },
                        { h: 'br', x: imgItem.width - imgItem.cropRight, y: imgItem.height - imgItem.cropBottom, cur: 'nwse-resize' }
                    ];
                    corners.forEach(c => {
                        const dot = document.createElement('div');
                        dot.className = 'pole-handle-dot';
                        dot.style.left = `${c.x}px`;
                        dot.style.top = `${c.y}px`;
                        dot.style.cursor = c.cur;
                        dot.addEventListener('mousedown', (e) => {
                            e.stopPropagation();
                            const pt = this._getCanvasRelative(e);
                            this.state.dragState = {
                                mode: 'scale-image',
                                activeImageId: imgItem.id,
                                handle: c.h,
                                startX: pt.x, startY: pt.y,
                                initLeft: imgItem.left, initTop: imgItem.top,
                                initWidth: imgItem.width, initHeight: imgItem.height,
                                initCropL: imgItem.cropLeft, initCropT: imgItem.cropTop,
                                initCropR: imgItem.cropRight, initCropB: imgItem.cropBottom
                            };
                        });
                        wrap.appendChild(dot);
                    });

                    const pills = [
                        { h: 'top', cls: 'pole-crop-pill-h', x: imgItem.cropLeft + cropW / 2, y: imgItem.cropTop },
                        { h: 'bottom', cls: 'pole-crop-pill-h', x: imgItem.cropLeft + cropW / 2, y: imgItem.height - imgItem.cropBottom },
                        { h: 'left', cls: 'pole-crop-pill-v', x: imgItem.cropLeft, y: imgItem.cropTop + cropH / 2 },
                        { h: 'right', cls: 'pole-crop-pill-v', x: imgItem.width - imgItem.cropRight, y: imgItem.cropTop + cropH / 2 }
                    ];
                    pills.forEach(p => {
                        const pill = document.createElement('div');
                        pill.className = p.cls;
                        pill.style.left = `${p.x}px`;
                        pill.style.top = `${p.y}px`;
                        pill.addEventListener('mousedown', (e) => {
                            e.stopPropagation();
                            const pt = this._getCanvasRelative(e);
                            this.state.dragState = {
                                mode: 'crop-image',
                                activeImageId: imgItem.id,
                                handle: p.h,
                                startX: pt.x, startY: pt.y,
                                initLeft: imgItem.left, initTop: imgItem.top,
                                initWidth: imgItem.width, initHeight: imgItem.height,
                                initCropL: imgItem.cropLeft, initCropT: imgItem.cropTop,
                                initCropR: imgItem.cropRight, initCropB: imgItem.cropBottom
                            };
                        });
                        wrap.appendChild(pill);
                    });
                }

                layer.appendChild(wrap);
            });
        }

        _bindAnnDrag(el, item) {
            el.addEventListener('mousedown', (e) => {
                e.stopPropagation();
                this.state.selectedItemId = item.id;
                this.state.editingTextId = null;
                const pt = this._getCanvasRelative(e);
                this.state.dragState = {
                    mode: 'drag-annotation',
                    startX: pt.x,
                    startY: pt.y,
                    initItem: { ...item }
                };
                this.render();
            });
        }

        _renderSvgAnnotations(svg) {
            const NS = 'http://www.w3.org/2000/svg';
            svg.replaceChildren();

            this.state.annotations.forEach(item => {
                const isSelected = this.state.selectedItemId === item.id;
                const color = item.color || '#DC2626';

                if (item.type === 'arrow' || item.type === 'dimension') {
                    const g = document.createElementNS(NS, 'g');
                    const hitLine = document.createElementNS(NS, 'line');
                    hitLine.setAttribute('x1', item.x1);
                    hitLine.setAttribute('y1', item.y1);
                    hitLine.setAttribute('x2', item.x2);
                    hitLine.setAttribute('y2', item.y2);
                    hitLine.setAttribute('stroke', 'transparent');
                    hitLine.setAttribute('stroke-width', '16');
                    hitLine.style.pointerEvents = 'auto';
                    hitLine.style.cursor = 'move';
                    this._bindAnnDrag(hitLine, item);
                    g.appendChild(hitLine);

                    const mainLine = document.createElementNS(NS, 'line');
                    mainLine.setAttribute('x1', item.x1);
                    mainLine.setAttribute('y1', item.y1);
                    mainLine.setAttribute('x2', item.x2);
                    mainLine.setAttribute('y2', item.y2);
                    mainLine.setAttribute('stroke', color);
                    mainLine.setAttribute('stroke-width', isSelected ? '3' : '2.2');
                    mainLine.setAttribute('stroke-linecap', 'round');
                    mainLine.style.pointerEvents = 'auto';
                    mainLine.style.cursor = 'move';
                    this._bindAnnDrag(mainLine, item);
                    g.appendChild(mainLine);

                    const angle = Math.atan2(item.y2 - item.y1, item.x2 - item.x1);

                    if (item.type === 'arrow') {
                        const headlen = 12;
                        const p1x = item.x2 - headlen * Math.cos(angle - Math.PI / 6.5);
                        const p1y = item.y2 - headlen * Math.sin(angle - Math.PI / 6.5);
                        const p2x = item.x2 - headlen * Math.cos(angle + Math.PI / 6.5);
                        const p2y = item.y2 - headlen * Math.sin(angle + Math.PI / 6.5);
                        const poly = document.createElementNS(NS, 'polygon');
                        poly.setAttribute('points', `${item.x2},${item.y2} ${p1x},${p1y} ${p2x},${p2y}`);
                        poly.setAttribute('fill', color);
                        poly.style.pointerEvents = 'auto';
                        poly.style.cursor = 'move';
                        this._bindAnnDrag(poly, item);
                        g.appendChild(poly);
                    } else {
                        const tlen = 6;
                        const addT = (cx, cy) => {
                            const bar = document.createElementNS(NS, 'line');
                            bar.setAttribute('x1', cx + tlen * Math.cos(angle + Math.PI / 2));
                            bar.setAttribute('y1', cy + tlen * Math.sin(angle + Math.PI / 2));
                            bar.setAttribute('x2', cx + tlen * Math.cos(angle - Math.PI / 2));
                            bar.setAttribute('y2', cy + tlen * Math.sin(angle - Math.PI / 2));
                            bar.setAttribute('stroke', color);
                            bar.setAttribute('stroke-width', isSelected ? '2' : '1.4');
                            bar.setAttribute('stroke-linecap', 'round');
                            bar.style.pointerEvents = 'auto';
                            bar.style.cursor = 'move';
                            this._bindAnnDrag(bar, item);
                            g.appendChild(bar);
                        };
                        addT(item.x1, item.y1);
                        addT(item.x2, item.y2);
                    }

                    if (isSelected) {
                        [
                            { mode: 'resize-arrow-start', cx: item.x1, cy: item.y1 },
                            { mode: 'resize-arrow-end', cx: item.x2, cy: item.y2 }
                        ].forEach(h => {
                            const circ = document.createElementNS(NS, 'circle');
                            circ.setAttribute('cx', h.cx);
                            circ.setAttribute('cy', h.cy);
                            circ.setAttribute('r', '5.5');
                            circ.setAttribute('fill', '#FFFFFF');
                            circ.setAttribute('stroke', '#2563EB');
                            circ.setAttribute('stroke-width', '2');
                            circ.style.pointerEvents = 'auto';
                            circ.style.cursor = 'crosshair';
                            circ.addEventListener('mousedown', (e) => {
                                e.stopPropagation();
                                const pt = this._getCanvasRelative(e);
                                this.state.dragState = {
                                    mode: h.mode,
                                    startX: pt.x, startY: pt.y,
                                    initItem: { ...item }
                                };
                            });
                            g.appendChild(circ);
                        });
                    }
                    svg.appendChild(g);
                } else if (item.type === 'circle') {
                    const rx = item.radiusX || item.radius || 25;
                    const ry = item.radiusY || item.radius || 25;
                    const g = document.createElementNS(NS, 'g');
                    const ell = document.createElementNS(NS, 'ellipse');
                    ell.setAttribute('cx', item.x);
                    ell.setAttribute('cy', item.y);
                    ell.setAttribute('rx', rx);
                    ell.setAttribute('ry', ry);
                    ell.setAttribute('fill', 'rgba(255,255,255,0.001)');
                    ell.setAttribute('stroke', color);
                    ell.setAttribute('stroke-width', isSelected ? '3.5' : '2.5');
                    ell.style.pointerEvents = 'auto';
                    ell.style.cursor = 'move';
                    this._bindAnnDrag(ell, item);
                    g.appendChild(ell);

                    if (isSelected) {
                        [
                            { h: 'tl', cx: item.x - rx, cy: item.y - ry, cur: 'nwse-resize' },
                            { h: 'tr', cx: item.x + rx, cy: item.y - ry, cur: 'nesw-resize' },
                            { h: 'bl', cx: item.x - rx, cy: item.y + ry, cur: 'nesw-resize' },
                            { h: 'br', cx: item.x + rx, cy: item.y + ry, cur: 'nwse-resize' }
                        ].forEach(c => {
                            const dot = document.createElementNS(NS, 'circle');
                            dot.setAttribute('cx', c.cx);
                            dot.setAttribute('cy', c.cy);
                            dot.setAttribute('r', '5');
                            dot.setAttribute('fill', '#2563EB');
                            dot.setAttribute('stroke', '#FFFFFF');
                            dot.setAttribute('stroke-width', '1.5');
                            dot.style.pointerEvents = 'auto';
                            dot.style.cursor = c.cur;
                            dot.addEventListener('mousedown', (e) => {
                                e.stopPropagation();
                                const pt = this._getCanvasRelative(e);
                                this.state.dragState = {
                                    mode: 'resize-circle',
                                    handle: c.h,
                                    startX: pt.x, startY: pt.y,
                                    initItem: { ...item }
                                };
                            });
                            g.appendChild(dot);
                        });
                    }
                    svg.appendChild(g);
                }
            });
        }

        _renderHtmlAnnotations(layer) {
            const isSmallNote = this.state.sectionKey === 'A.3_MSC' || this.state.isBiphaseDoc;
            const existingBoxes = new Map();
            Array.from(layer.children).forEach(el => {
                if (el.dataset && el.dataset.itemId) {
                    existingBoxes.set(el.dataset.itemId, el);
                } else {
                    el.remove();
                }
            });

            const activeIds = new Set();
            this.state.annotations.forEach(item => {
                if (item.type !== 'text' && item.type !== 'note') return;
                const key = String(item.id);
                activeIds.add(key);
                const isSelected = this.state.selectedItemId === item.id;
                let box = existingBoxes.get(key);

                if (!box || box.dataset.itemType !== item.type) {
                    if (box) box.remove();
                    box = item.type === 'text'
                        ? this._createTextBox(item)
                        : this._createNoteBox(item, isSmallNote);
                    layer.appendChild(box);
                }

                if (item.type === 'text') {
                    this._updateTextBox(box, item, isSelected);
                } else {
                    this._updateNoteBox(box, item, isSelected, isSmallNote);
                }
            });

            existingBoxes.forEach((el, id) => {
                if (!activeIds.has(id)) el.remove();
            });
        }

        _createTextBox(item) {
            const getItem = () => this.state.annotations.find(a => a.id === item.id);
            const box = document.createElement('div');
            box.dataset.itemId = String(item.id);
            box.dataset.itemType = 'text';
            box.style.position = 'absolute';
            box.style.padding = '4px';
            box.style.lineHeight = '1.2';
            box.style.color = '#000000';
            box.style.fontFamily = "'Segoe UI', sans-serif";
            box.style.pointerEvents = 'auto';
            box.style.userSelect = 'none';
            box.title = 'Tarik untuk geser, double-click untuk ketik teks';

            const slot = document.createElement('div');
            slot.className = 'pole-text-slot';
            slot.style.width = '100%';
            box.appendChild(slot);

            box.addEventListener('mousedown', (e) => {
                e.stopPropagation();
                if (this.state.editingTextId === item.id) return;
                const cur = getItem();
                if (!cur) return;
                const pt = this._getCanvasRelative(e);
                this.state.dragState = {
                    mode: 'drag-annotation',
                    startX: pt.x, startY: pt.y,
                    initItem: { ...cur }
                };
                if (this.state.selectedItemId !== item.id || this.state.editingTextId !== null) {
                    this.state.editingTextId = null;
                    this.state.selectedItemId = item.id;
                    this.render();
                }
            });

            box.addEventListener('dblclick', (e) => {
                e.stopPropagation();
                if (this.state.editingTextId === item.id) return;
                this.state.dragState = null;
                this.state.selectedItemId = item.id;
                this.state.editingTextId = item.id;
                this.render();
            });

            return box;
        }

        _updateTextBox(box, item, isSelected) {
            const getItem = () => this.state.annotations.find(a => a.id === item.id);
            const isEditing = this.state.editingTextId === item.id;
            const w = item.width || 140;
            const h = item.height || 35;

            box.style.left = `${item.x}px`;
            box.style.top = `${item.y}px`;
            box.style.width = `${w}px`;
            box.style.minHeight = `${h}px`;
            box.style.fontSize = `${item.fontSize || 11}px`;
            box.style.fontWeight = item.isBold !== false ? 'bold' : 'normal';
            box.style.border = isSelected ? '1px solid #EF4444' : '1px solid transparent';
            box.style.cursor = isEditing ? 'text' : 'move';
            box.style.zIndex = isSelected ? '25' : '20';

            const slot = box.querySelector('.pole-text-slot');
            const wasEditing = box.dataset.editing === '1';

            if (slot && (box.dataset.rendered !== '1' || wasEditing !== isEditing)) {
                slot.replaceChildren();
                box.dataset.rendered = '1';
                box.dataset.editing = isEditing ? '1' : '0';

                if (isEditing) {
                    const ta = document.createElement('textarea');
                    ta.className = 'pole-text-input';
                    ta.value = item.text || '';
                    ta.style.display = 'block';
                    ta.style.width = '100%';
                    ta.style.minHeight = `${Math.max(20, h - 8)}px`;
                    ta.style.background = 'transparent';
                    ta.style.border = 'none';
                    ta.style.outline = 'none';
                    ta.style.resize = 'none';
                    ta.style.overflow = 'hidden';
                    ta.style.lineHeight = '1.2';
                    ta.style.fontWeight = item.isBold !== false ? 'bold' : 'normal';
                    ta.style.color = '#000000';
                    ta.style.padding = '0';
                    ta.style.margin = '0';
                    ta.style.fontSize = `${item.fontSize || 11}px`;
                    ta.style.fontFamily = "'Segoe UI', sans-serif";
                    ta.style.overflowWrap = 'break-word';
                    ta.style.wordBreak = 'break-word';
                    ta.style.userSelect = 'text';
                    ta.style.cursor = 'text';

                    const syncHeight = () => {
                        ta.style.height = 'auto';
                        ta.style.height = `${Math.max(h - 8, ta.scrollHeight)}px`;
                    };

                    ta.addEventListener('mousedown', ev => ev.stopPropagation());
                    ta.addEventListener('click', ev => ev.stopPropagation());
                    ta.addEventListener('dblclick', ev => ev.stopPropagation());
                    ta.addEventListener('input', ev => {
                        const cur = getItem();
                        if (cur) cur.text = ev.target.value;
                        syncHeight();
                    });
                    ta.addEventListener('blur', () => {
                        if (this.state.editingTextId === item.id) {
                            this.state.editingTextId = null;
                            this.render();
                        }
                    });
                    ta.addEventListener('keydown', ev => {
                        ev.stopPropagation();
                        if (ev.key === 'Escape') {
                            this.state.editingTextId = null;
                            this.render();
                        }
                    });

                    slot.appendChild(ta);
                    syncHeight();
                    ta.focus();
                    if ((item.text || '') === 'DOUBLE-CLICK TO EDIT') {
                        ta.select();
                    } else {
                        const end = ta.value.length;
                        ta.setSelectionRange(end, end);
                    }
                } else {
                    const txt = document.createElement('div');
                    txt.className = 'pole-text-display';
                    txt.style.whiteSpace = 'pre-wrap';
                    txt.style.overflowWrap = 'break-word';
                    txt.style.wordBreak = 'break-word';
                    txt.textContent = item.text || 'DOUBLE-CLICK TO EDIT';
                    slot.appendChild(txt);
                }
            } else if (slot && !isEditing) {
                const txt = slot.querySelector('.pole-text-display');
                if (txt) txt.textContent = item.text || 'DOUBLE-CLICK TO EDIT';
            }

            this._syncBoxResizeHandles(box, item, isSelected, 'resize-text');
        }

        _createNoteBox(item, isSmallNote) {
            const getItem = () => this.state.annotations.find(a => a.id === item.id);
            const box = document.createElement('div');
            box.dataset.itemId = String(item.id);
            box.dataset.itemType = 'note';
            box.style.position = 'absolute';
            box.style.color = '#000000';
            box.style.fontFamily = "'Segoe UI', sans-serif";
            box.style.pointerEvents = 'auto';
            box.style.cursor = 'move';
            box.title = 'Tarik untuk geser, ketik langsung untuk isi note';

            box.addEventListener('mousedown', (e) => {
                if (e.target.tagName === 'TEXTAREA' && document.activeElement === e.target) return;
                e.stopPropagation();
                const cur = getItem();
                if (!cur) return;
                const pt = this._getCanvasRelative(e);
                this.state.dragState = {
                    mode: 'drag-annotation',
                    startX: pt.x, startY: pt.y,
                    initItem: { ...cur }
                };
                if (this.state.selectedItemId !== item.id || this.state.editingTextId !== null) {
                    this.state.editingTextId = null;
                    this.state.selectedItemId = item.id;
                    this.render();
                }
            });

            const ta = document.createElement('textarea');
            ta.className = 'pole-note-input';
            ta.value = item.text || '';
            ta.placeholder = 'NOTE';
            ta.style.width = '100%';
            ta.style.height = '100%';
            ta.style.background = 'transparent';
            ta.style.border = 'none';
            ta.style.outline = 'none';
            ta.style.resize = 'none';
            ta.style.fontWeight = 'bold';
            ta.style.color = '#000000';
            ta.style.padding = '0';
            ta.style.overflow = 'hidden';
            ta.style.fontFamily = "'Segoe UI', sans-serif";
            ta.style.userSelect = 'text';
            ta.addEventListener('focus', () => {
                if (this.state.selectedItemId !== item.id || this.state.editingTextId !== null) {
                    this.state.editingTextId = null;
                    this.state.selectedItemId = item.id;
                    this.render();
                }
            });
            ta.addEventListener('input', ev => {
                const cur = getItem();
                if (cur) cur.text = ev.target.value;
            });
            ta.addEventListener('keydown', ev => ev.stopPropagation());
            box.appendChild(ta);

            return box;
        }

        _updateNoteBox(box, item, isSelected, isSmallNote) {
            const defaultFs = isSmallNote ? 8.5 : 11;
            const noteFs = item.fontSize || defaultFs;
            const noteLh = isSmallNote ? 11 : 14;
            const w = item.width || (isSmallNote ? 120 : 140);
            const h = item.height || (isSmallNote ? 50 : 60);

            box.style.left = `${item.x}px`;
            box.style.top = `${item.y}px`;
            box.style.width = `${w}px`;
            box.style.height = `${h}px`;
            box.style.padding = isSmallNote ? '4px' : '6px';
            box.style.backgroundColor = item.bg || '#FFFFFF';
            box.style.border = `1.5px solid ${item.border || '#EF4444'}`;
            box.style.zIndex = isSelected ? '25' : '20';

            const ta = box.querySelector('.pole-note-input');
            if (ta) {
                ta.style.fontSize = `${noteFs}px`;
                ta.style.lineHeight = `${noteLh}px`;
                if (document.activeElement !== ta && ta.value !== (item.text || '')) {
                    ta.value = item.text || '';
                }
            }

            this._syncBoxResizeHandles(box, item, isSelected, 'resize-note');
        }

        _syncBoxResizeHandles(box, item, isSelected, mode) {
            const hasHandles = !!box.querySelector('.pole-note-dot');
            if (!isSelected) {
                if (hasHandles) {
                    box.querySelectorAll('.pole-note-dot').forEach(d => d.remove());
                }
                return;
            }
            if (hasHandles) return;

            const handles = [
                { h: 'tl', top: '-5px', left: '-5px', cur: 'nwse-resize' },
                { h: 'tr', top: '-5px', right: '-5px', cur: 'nesw-resize' },
                { h: 'bl', bottom: '-5px', left: '-5px', cur: 'nesw-resize' },
                { h: 'br', bottom: '-5px', right: '-5px', cur: 'nwse-resize' }
            ];
            handles.forEach(cfg => {
                const dot = document.createElement('div');
                dot.className = 'pole-note-dot';
                if (cfg.top) dot.style.top = cfg.top;
                if (cfg.bottom) dot.style.bottom = cfg.bottom;
                if (cfg.left) dot.style.left = cfg.left;
                if (cfg.right) dot.style.right = cfg.right;
                dot.style.cursor = cfg.cur;
                dot.addEventListener('mousedown', (e) => {
                    e.stopPropagation();
                    const cur = this.state.annotations.find(a => a.id === item.id);
                    if (!cur) return;
                    const pt = this._getCanvasRelative(e);
                    this.state.dragState = {
                        mode,
                        handle: cfg.h,
                        startX: pt.x, startY: pt.y,
                        initItem: { ...cur }
                    };
                });
                box.appendChild(dot);
            });
        }

        _onMouseMove(e) {
            const ds = this.state.dragState;
            if (!ds) return;
            const canvas = document.getElementById('pole-canvas-container');
            if (!canvas) return;
            const rect = canvas.getBoundingClientRect();
            const dx = (e.clientX - rect.left) - ds.startX;
            const dy = (e.clientY - rect.top) - ds.startY;
            if (isNaN(dx) || isNaN(dy)) return;

            if (ds.mode === 'drag-image') {
                const im = this.state.images.find(x => x.id === ds.activeImageId);
                if (im) {
                    im.left = Math.round(ds.initLeft + dx);
                    im.top = Math.round(ds.initTop + dy);
                    this.render();
                }
            } else if (ds.mode === 'scale-image') {
                const im = this.state.images.find(x => x.id === ds.activeImageId);
                if (im) {
                    const aspect = (ds.initWidth || 100) / (ds.initHeight || 100);
                    let newW = ds.initWidth, newH = ds.initHeight, newL = ds.initLeft, newT = ds.initTop;
                    if (ds.handle === 'br') {
                        newW = Math.max(30, ds.initWidth + dx);
                        newH = Math.round(newW / aspect);
                    } else if (ds.handle === 'bl') {
                        newW = Math.max(30, ds.initWidth - dx);
                        newH = Math.round(newW / aspect);
                        newL = ds.initLeft + (ds.initWidth - newW);
                    } else if (ds.handle === 'tr') {
                        newW = Math.max(30, ds.initWidth + dx);
                        newH = Math.round(newW / aspect);
                        newT = ds.initTop + (ds.initHeight - newH);
                    } else if (ds.handle === 'tl') {
                        newW = Math.max(30, ds.initWidth - dx);
                        newH = Math.round(newW / aspect);
                        newL = ds.initLeft + (ds.initWidth - newW);
                        newT = ds.initTop + (ds.initHeight - newH);
                    }
                    const r = newW / ds.initWidth;
                    im.left = Math.round(newL);
                    im.top = Math.round(newT);
                    im.width = Math.round(newW);
                    im.height = Math.round(newH);
                    im.cropLeft = Math.round(ds.initCropL * r);
                    im.cropTop = Math.round(ds.initCropT * r);
                    im.cropRight = Math.round(ds.initCropR * r);
                    im.cropBottom = Math.round(ds.initCropB * r);
                    this.render();
                }
            } else if (ds.mode === 'crop-image') {
                const im = this.state.images.find(x => x.id === ds.activeImageId);
                if (im) {
                    if (ds.handle === 'top') im.cropTop = Math.round(Math.max(0, Math.min(im.height - im.cropBottom - 15, ds.initCropT + dy)));
                    else if (ds.handle === 'bottom') im.cropBottom = Math.round(Math.max(0, Math.min(im.height - im.cropTop - 15, ds.initCropB - dy)));
                    else if (ds.handle === 'left') im.cropLeft = Math.round(Math.max(0, Math.min(im.width - im.cropRight - 15, ds.initCropL + dx)));
                    else if (ds.handle === 'right') im.cropRight = Math.round(Math.max(0, Math.min(im.width - im.cropLeft - 15, ds.initCropR - dx)));
                    this.render();
                }
            } else if (ds.mode === 'drag-annotation' && ds.initItem) {
                const a = this.state.annotations.find(x => x.id === ds.initItem.id);
                if (a) {
                    if (a.type === 'arrow' || a.type === 'dimension') {
                        a.x1 = Math.round((Number(ds.initItem.x1) || 0) + dx);
                        a.y1 = Math.round((Number(ds.initItem.y1) || 0) + dy);
                        a.x2 = Math.round((Number(ds.initItem.x2) || 0) + dx);
                        a.y2 = Math.round((Number(ds.initItem.y2) || 0) + dy);
                    } else {
                        a.x = Math.round((Number(ds.initItem.x) || 0) + dx);
                        a.y = Math.round((Number(ds.initItem.y) || 0) + dy);
                    }
                    this.render();
                }
            } else if (ds.mode === 'resize-arrow-start' && ds.initItem) {
                const a = this.state.annotations.find(x => x.id === ds.initItem.id);
                if (a) {
                    a.x1 = Math.round((Number(ds.initItem.x1) || 0) + dx);
                    a.y1 = Math.round((Number(ds.initItem.y1) || 0) + dy);
                    this.render();
                }
            } else if (ds.mode === 'resize-arrow-end' && ds.initItem) {
                const a = this.state.annotations.find(x => x.id === ds.initItem.id);
                if (a) {
                    a.x2 = Math.round((Number(ds.initItem.x2) || 0) + dx);
                    a.y2 = Math.round((Number(ds.initItem.y2) || 0) + dy);
                    this.render();
                }
            } else if ((ds.mode === 'resize-note' || ds.mode === 'resize-text') && ds.initItem) {
                const a = this.state.annotations.find(x => x.id === ds.initItem.id);
                if (a) {
                    const initX = Number(ds.initItem.x) || 0;
                    const initY = Number(ds.initItem.y) || 0;
                    const initW = Number(ds.initItem.width) || 140;
                    const initH = Number(ds.initItem.height) || (a.type === 'text' ? 35 : 60);
                    let newX = initX, newY = initY, newW = initW, newH = initH;
                    if (ds.handle === 'br') { newW = Math.max(30, initW + dx); newH = Math.max(20, initH + dy); }
                    else if (ds.handle === 'bl') { newW = Math.max(30, initW - dx); newH = Math.max(20, initH + dy); newX = initX + (initW - newW); }
                    else if (ds.handle === 'tr') { newW = Math.max(30, initW + dx); newH = Math.max(20, initH - dy); newY = initY + (initH - newH); }
                    else if (ds.handle === 'tl') { newW = Math.max(30, initW - dx); newH = Math.max(20, initH - dy); newX = initX + (initW - newW); newY = initY + (initH - newH); }
                    a.x = Math.round(newX); a.y = Math.round(newY);
                    a.width = Math.round(newW); a.height = Math.round(newH);
                    this.render();
                }
            } else if (ds.mode === 'resize-circle' && ds.initItem) {
                const a = this.state.annotations.find(x => x.id === ds.initItem.id);
                if (a) {
                    const initRx = Number(ds.initItem.radiusX) || Number(ds.initItem.radius) || 25;
                    const initRy = Number(ds.initItem.radiusY) || Number(ds.initItem.radius) || 25;
                    let newRx = initRx, newRy = initRy;
                    if (ds.handle === 'br') { newRx = Math.max(8, initRx + dx); newRy = Math.max(8, initRy + dy); }
                    else if (ds.handle === 'bl') { newRx = Math.max(8, initRx - dx); newRy = Math.max(8, initRy + dy); }
                    else if (ds.handle === 'tr') { newRx = Math.max(8, initRx + dx); newRy = Math.max(8, initRy - dy); }
                    else if (ds.handle === 'tl') { newRx = Math.max(8, initRx - dx); newRy = Math.max(8, initRy - dy); }
                    a.radiusX = Math.round(newRx);
                    a.radiusY = Math.round(newRy);
                    a.radius = Math.round(newRx);
                    this.render();
                }
            }
        }

        _onMouseUp() {
            this.state.dragState = null;
        }

        _onKeyDown(e) {
            const modalEl = document.getElementById('modalPoleCanvas');
            if (!modalEl || !modalEl.classList.contains('show')) return;
            const tag = (e.target && e.target.tagName) || '';
            if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
            if (e.key === 'Delete' || e.key === 'Backspace') {
                this.deleteSelected();
            }
        }

        _wrapCanvasLines(ctx, text, maxW) {
            const lines = [];
            String(text || '').split('\n').forEach(para => {
                if (para === '') { lines.push(''); return; }
                let currentLine = '';
                para.split(' ').forEach(word => {
                    const testLine = currentLine ? `${currentLine} ${word}` : word;
                    if (ctx.measureText(testLine).width <= maxW) {
                        currentLine = testLine;
                    } else {
                        if (currentLine) lines.push(currentLine);
                        if (ctx.measureText(word).width <= maxW) {
                            currentLine = word;
                        } else {
                            let buf = '';
                            for (let ci = 0; ci < word.length; ci++) {
                                const tb = buf + word[ci];
                                if (ctx.measureText(tb).width <= maxW) {
                                    buf = tb;
                                } else {
                                    if (buf) lines.push(buf);
                                    buf = word[ci];
                                }
                            }
                            currentLine = buf;
                        }
                    }
                });
                if (currentLine) lines.push(currentLine);
            });
            return lines;
        }

        async _renderComposite() {
            const { width, height } = this.state.dims;
            const MULTIPLIER = 2;
            const canvas = document.createElement('canvas');
            canvas.width = width * MULTIPLIER;
            canvas.height = height * MULTIPLIER;
            const ctx = canvas.getContext('2d');
            if (!ctx) return '';

            ctx.scale(MULTIPLIER, MULTIPLIER);
            ctx.fillStyle = '#EAEFE3';
            ctx.fillRect(0, 0, width, height);

            for (const imgItem of this.state.images) {
                if (!imgItem.src) continue;
                await new Promise(resolve => {
                    const img = new Image();
                    img.crossOrigin = 'anonymous';
                    img.onload = () => {
                        const cropL = imgItem.cropLeft || 0;
                        const cropT = imgItem.cropTop || 0;
                        const cropR = imgItem.cropRight || 0;
                        const cropB = imgItem.cropBottom || 0;
                        const cropW = Math.max(1, imgItem.width - cropL - cropR);
                        const cropH = Math.max(1, imgItem.height - cropT - cropB);

                        ctx.save();
                        ctx.beginPath();
                        ctx.rect(imgItem.left + cropL, imgItem.top + cropT, cropW, cropH);
                        ctx.clip();
                        ctx.translate(imgItem.left + imgItem.width / 2, imgItem.top + imgItem.height / 2);
                        ctx.rotate(((imgItem.rotation || 0) * Math.PI) / 180);
                        ctx.drawImage(img, -imgItem.width / 2, -imgItem.height / 2, imgItem.width, imgItem.height);
                        ctx.restore();
                        resolve();
                    };
                    img.onerror = () => resolve();
                    img.src = imgItem.src;
                });
            }

            if (this.state.isPaletload) {
                ctx.fillStyle = '#0F172A';
                ctx.font = 'bold 10px Segoe UI, sans-serif';
                ctx.fillText(`Jumlah Outer Box per layer  ~ ${this.state.paletload.outerBox || '...'} Box`, 12, 20);
                ctx.fillText(`Jumlah Layer                ~ ${this.state.paletload.layers || '...'} Layer`, 12, 36);
                ctx.fillText(`Jumlah FG per palet         ~ ${this.state.paletload.fg || '...'} pcs`, 12, 52);
            }

            const isSmallNote = this.state.sectionKey === 'A.3_MSC' || this.state.isBiphaseDoc;
            this.state.annotations.forEach(item => {
                if (item.type === 'arrow') {
                    ctx.strokeStyle = item.color || '#DC2626';
                    ctx.fillStyle = item.color || '#DC2626';
                    ctx.lineWidth = 2.5;
                    ctx.beginPath();
                    ctx.moveTo(item.x1, item.y1);
                    ctx.lineTo(item.x2, item.y2);
                    ctx.stroke();

                    const angle = Math.atan2(item.y2 - item.y1, item.x2 - item.x1);
                    const headlen = 10;
                    ctx.beginPath();
                    ctx.moveTo(item.x2, item.y2);
                    ctx.lineTo(item.x2 - headlen * Math.cos(angle - Math.PI / 6), item.y2 - headlen * Math.sin(angle - Math.PI / 6));
                    ctx.lineTo(item.x2 - headlen * Math.cos(angle + Math.PI / 6), item.y2 - headlen * Math.sin(angle + Math.PI / 6));
                    ctx.closePath();
                    ctx.fill();
                } else if (item.type === 'dimension') {
                    const angle = Math.atan2(item.y2 - item.y1, item.x2 - item.x1);
                    ctx.strokeStyle = item.color || '#DC2626';
                    ctx.lineWidth = 2;
                    ctx.beginPath();
                    ctx.moveTo(item.x1, item.y1);
                    ctx.lineTo(item.x2, item.y2);
                    ctx.stroke();

                    const tlen = 6;
                    [[item.x1, item.y1], [item.x2, item.y2]].forEach(([px, py]) => {
                        ctx.beginPath();
                        ctx.moveTo(px + tlen * Math.cos(angle + Math.PI / 2), py + tlen * Math.sin(angle + Math.PI / 2));
                        ctx.lineTo(px + tlen * Math.cos(angle - Math.PI / 2), py + tlen * Math.sin(angle - Math.PI / 2));
                        ctx.stroke();
                    });
                } else if (item.type === 'text') {
                    ctx.fillStyle = item.color || '#000000';
                    const fSize = item.fontSize || 11;
                    ctx.font = `${item.isBold !== false ? 'bold' : 'normal'} ${fSize}px Segoe UI, sans-serif`;
                    ctx.textAlign = 'left';
                    ctx.textBaseline = 'top';
                    const lineHeight = Math.round(fSize * 1.25);
                    const maxW = item.width ? Math.max(20, item.width - 10) : 280;
                    const linesToDraw = this._wrapCanvasLines(ctx, item.text || '', maxW);
                    let curY = item.y + 5;
                    linesToDraw.forEach(ln => {
                        ctx.fillText(ln, item.x + 5, curY);
                        curY += lineHeight;
                    });
                } else if (item.type === 'note') {
                    const defaultFs = isSmallNote ? 8.5 : 11;
                    const noteFs = item.fontSize || defaultFs;
                    const noteLh = isSmallNote ? 11 : 14;
                    const w = item.width || (isSmallNote ? 120 : 140);
                    const h = item.height || (isSmallNote ? 50 : 60);

                    ctx.save();
                    ctx.fillStyle = item.bg || '#FFFFFF';
                    ctx.strokeStyle = item.border || '#EF4444';
                    ctx.lineWidth = 1.5;
                    ctx.fillRect(item.x, item.y, w, h);
                    ctx.strokeRect(item.x, item.y, w, h);
                    ctx.beginPath();
                    ctx.rect(item.x, item.y, w, h);
                    ctx.clip();

                    ctx.fillStyle = '#000000';
                    ctx.font = `bold ${noteFs}px Segoe UI, sans-serif`;
                    ctx.textAlign = 'left';
                    ctx.textBaseline = 'top';

                    const padX = isSmallNote ? 4 : 6;
                    const padY = isSmallNote ? 4 : 6;
                    const maxW = Math.max(10, w - (isSmallNote ? 8 : 12));
                    const linesToDraw = this._wrapCanvasLines(ctx, item.text || 'NOTE', maxW);

                    let curY = item.y + padY;
                    for (const ln of linesToDraw) {
                        if (curY + noteLh > item.y + h + 4) break;
                        ctx.fillText(ln, item.x + padX, curY);
                        curY += noteLh;
                    }
                    ctx.restore();
                } else if (item.type === 'circle') {
                    ctx.strokeStyle = item.color || '#DC2626';
                    ctx.lineWidth = 2.5;
                    ctx.beginPath();
                    const rx = item.radiusX || item.radius || 25;
                    const ry = item.radiusY || item.radius || 25;
                    if (typeof ctx.ellipse === 'function') ctx.ellipse(item.x, item.y, rx, ry, 0, 0, Math.PI * 2);
                    else ctx.arc(item.x, item.y, rx, 0, Math.PI * 2);
                    ctx.stroke();
                }
            });

            return canvas.toDataURL('image/jpeg', 0.85);
        }

        async saveResult() {
            if (this.state.editingTextId) {
                this.state.editingTextId = null;
                this.render();
            }
            const finalDataUrl = await this._renderComposite();
            const noteItem = this.state.annotations.find(a => a.type === 'note');
            const noteText = noteItem ? (noteItem.text || '') : '';

            const result = {
                sectionKey: this.state.sectionKey,
                sectionTitle: this.state.sectionTitle,
                isPaletload: this.state.isPaletload,
                sectionData: {
                    imageDataUrl: finalDataUrl,
                    note: noteText,
                    outerBox: this.state.paletload.outerBox,
                    layers: this.state.paletload.layers,
                    fg: this.state.paletload.fg,
                    sceneState: {
                        images: this.state.images.map(im => ({ ...im })),
                        imageSrc: this.state.images.length > 0 ? this.state.images[0].src : null,
                        annotations: this.state.annotations.map(a => ({ ...a })),
                        outerBox: this.state.paletload.outerBox,
                        layers: this.state.paletload.layers,
                        fg: this.state.paletload.fg
                    }
                }
            };

            const modalEl = document.getElementById('modalPoleCanvas');
            if (modalEl) {
                const inst = bootstrap.Modal.getInstance(modalEl);
                if (inst) inst.hide();
            }
            if (typeof this.onSave === 'function') {
                this.onSave(result);
            }
        }
    }

    window.PoleCanvasEditor = new PoleCanvasEditor();
})(window);

