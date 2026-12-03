(function (window) {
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

    function parseFlaParts(flaString) {
        if (!flaString || !String(flaString).trim()) return [];
        const raw = String(flaString).trim();
        let parts = raw.split(/[\r\n,]+/).map(s => s.trim()).filter(Boolean);
        if (parts.length <= 1 && raw.includes(')')) {
            const multiMatches = raw.match(/[^()]+(?:\([^)]*\))/g);
            if (multiMatches && multiMatches.length > 1) {
                parts = multiMatches.map(s => s.trim()).filter(Boolean);
            }
        }
        return parts;
    }

    function getFlaCount(flaString) {
        return parseFlaParts(flaString).length;
    }

    function renderMultilineFla(container, flaString) {
        if (!container) return;
        const parts = parseFlaParts(flaString);
        if (parts.length === 0) {
            container.textContent = '-';
            return;
        }
        const fragment = document.createDocumentFragment();
        parts.forEach((p, idx) => {
            fragment.appendChild(document.createTextNode(p));
            if (idx < parts.length - 1) fragment.appendChild(document.createElement('br'));
        });
        container.replaceChildren(fragment);
    }

    function formatNumVal(val) {
        if (val === undefined || val === null || isNaN(val)) return '';
        const s = Number(val).toFixed(1);
        return s === '392.0' ? '392' : s;
    }

    function excelRound(val, ndigits) {
        const multiplier = Math.pow(10, ndigits == null ? 1 : ndigits);
        return Math.floor(val * multiplier + 0.5) / multiplier;
    }

    function doubleRound(val) {
        const v2 = Math.floor(val * 100.0 + 0.5) / 100.0;
        return Math.floor(v2 * 10.0 + 0.5) / 10.0;
    }

    function getStatisticalError(volume) {
        const statTable = [
            [0.0, 0.379], [50.0, 0.379], [60.0, 0.344], [70.0, 0.317],
            [80.0, 0.295], [90.0, 0.277], [100.0, 0.262], [110.0, 0.249],
            [120.0, 0.238], [130.0, 0.229], [140.0, 0.220], [150.0, 0.213]
        ];
        let res = 0.379;
        for (const [thresh, err] of statTable) {
            if (volume >= thresh) res = err;
            else break;
        }
        return res;
    }

    function calculateSachetLimits(volume, density) {
        let pct = 0.045;
        if (volume <= 50) pct = 0.09;
        else if (volume <= 500) pct = 0.03;

        const sMl = getStatisticalError(volume);
        const nMl = volume;
        const lMl = sMl;

        const mlStopMin = excelRound(nMl - lMl, 1);
        const mlAdjMin = excelRound(nMl - (2.0 / 3.0 * lMl), 1);
        const mlRunMin = excelRound(nMl - (1.0 / 3.0 * lMl), 1);
        const mlNominal = excelRound(nMl, 1);
        const mlRunMax = excelRound(nMl + (1.0 / 3.0 * lMl), 1);
        const mlAdjMax = excelRound(nMl + (2.0 / 3.0 * lMl), 1);
        const mlLinkBom = excelRound(nMl + sMl, 1);
        const mlStopMax = excelRound(mlLinkBom + 0.1, 1);

        const gNominal = doubleRound(mlNominal * density);
        const gLinkBom = doubleRound(mlLinkBom * density);
        const gStopMax = doubleRound(gLinkBom + 0.1);

        return {
            type: 'Sachet',
            limitsMl: {
                stopMin: mlStopMin,
                adjMin: mlAdjMin,
                runMin: mlRunMin,
                nominal: mlNominal,
                linkBom: mlLinkBom,
                runMax: mlRunMax,
                adjMax: mlAdjMax,
                stopMax: mlStopMax,
                syaratLegal: pct
            },
            limitsGram: {
                stopMin: doubleRound(mlStopMin * density),
                adjMin: doubleRound(mlAdjMin * density),
                runMin: doubleRound(mlRunMin * density),
                nominal: gNominal,
                linkBom: gLinkBom,
                runMax: doubleRound(mlRunMax * density),
                adjMax: doubleRound(mlAdjMax * density),
                stopMax: gStopMax,
                syaratLegal: pct,
                density: density
            }
        };
    }

    function calculateNormalLimits(volume, density) {
        let pct = 0.045;
        if (volume <= 50) pct = 0.09;
        else if (volume <= 100) pct = 4.5;
        else if (volume <= 200) pct = 0.045;
        else if (volume <= 300) pct = 9.0;
        else if (volume <= 500) pct = 0.03;
        else if (volume < 1000) pct = 15.0;
        else pct = 0.015;

        const sMl = getStatisticalError(volume);
        const nG = volume * density;
        const nMl = volume;

        let lG = 15.0;
        if (volume <= 50) lG = nG * 0.09;
        else if (volume <= 100) lG = 4.5;
        else if (volume <= 200) lG = nG * 0.045;
        else if (volume <= 300) lG = 9.0;
        else if (volume < 500) lG = nG * 0.03;
        else if (volume < 1000) lG = 15.0;
        else lG = nG * 0.015;

        const linkBomMlExact = nMl + sMl;
        const linkBomGExact = linkBomMlExact * density;
        const linkBomGram = excelRound(linkBomGExact, 1);
        const roundedDensity = Math.round(density * 1000) / 1000;
        const linkBomMl = roundedDensity === 0 ? 0 : excelRound(linkBomGram / roundedDensity, 1);

        const exactGram = {
            stopMin: nG - lG,
            adjMin: nG - (2.0 / 3.0 * lG),
            runMax: nG + (1.0 / 3.0 * lG),
            adjMax: nG + (2.0 / 3.0 * lG),
            stopMax: nG + lG
        };

        return {
            type: 'Normal',
            limitsGram: {
                stopMin: excelRound(exactGram.stopMin, 1),
                adjMin: excelRound(exactGram.adjMin, 1),
                runMin: null,
                nominal: excelRound(nG, 1),
                linkBom: linkBomGram,
                runMax: excelRound(exactGram.runMax, 1),
                adjMax: excelRound(exactGram.adjMax, 1),
                stopMax: excelRound(exactGram.stopMax, 1),
                syaratLegal: pct,
                density: density
            },
            limitsMl: {
                stopMin: roundedDensity === 0 ? 0 : excelRound(exactGram.stopMin / density, 1),
                adjMin: roundedDensity === 0 ? 0 : excelRound(exactGram.adjMin / density, 1),
                runMin: null,
                nominal: roundedDensity === 0 ? 0 : excelRound(nG / density, 1),
                linkBom: linkBomMl,
                runMax: roundedDensity === 0 ? 0 : excelRound(exactGram.runMax / density, 1),
                adjMax: roundedDensity === 0 ? 0 : excelRound(exactGram.adjMax / density, 1),
                stopMax: roundedDensity === 0 ? 0 : excelRound(exactGram.stopMax / density, 1),
                syaratLegal: pct
            }
        };
    }

    function computeQcResult(qcFillingData, lineType) {
        const tmpl = qcFillingData.templateIm || 'Normal';
        const isSachet = String(lineType || '').trim().toUpperCase() === 'SACHET LINE';

        if (tmpl === 'Duo') {
            const v1 = parseFloat(qcFillingData.volPhase1) || 0;
            const d1 = parseFloat(qcFillingData.denPhase1) || 0;
            const v2 = parseFloat(qcFillingData.volPhase2) || 0;
            const d2 = parseFloat(qcFillingData.denPhase2) || 0;
            if (v1 <= 0 && v2 <= 0) return null;

            const p1 = isSachet ? calculateSachetLimits(v1, d1) : calculateNormalLimits(v1, d1);
            const p2 = isSachet ? calculateSachetLimits(v2, d2) : calculateNormalLimits(v2, d2);
            if (!isSachet) {
                p1.limitsGram.syaratLegal = 0.090;
                p1.limitsMl.syaratLegal = 0.090;
                p2.limitsGram.syaratLegal = 0.090;
                p2.limitsMl.syaratLegal = 0.090;
            }
            const volTot = v1 + v2;
            const pctTot = volTot <= 50 ? 0.09 : 0.045;
            const totalSyarat = isSachet ? pctTot : 0.090;

            return {
                type: 'Duo',
                isSachet,
                phase1: p1,
                phase2: p2,
                total: {
                    limitsGram: {
                        stopMin: p1.limitsGram.stopMin + p2.limitsGram.stopMin,
                        adjMin: p1.limitsGram.adjMin + p2.limitsGram.adjMin,
                        runMin: p1.limitsGram.runMin ? p1.limitsGram.runMin + p2.limitsGram.runMin : null,
                        nominal: p1.limitsGram.nominal + p2.limitsGram.nominal,
                        linkBom: p1.limitsGram.linkBom + p2.limitsGram.linkBom,
                        runMax: p1.limitsGram.runMax ? p1.limitsGram.runMax + p2.limitsGram.runMax : null,
                        adjMax: p1.limitsGram.adjMax + p2.limitsGram.adjMax,
                        stopMax: p1.limitsGram.stopMax + p2.limitsGram.stopMax,
                        syaratLegal: totalSyarat
                    },
                    limitsMl: {
                        stopMin: p1.limitsMl.stopMin + p2.limitsMl.stopMin,
                        adjMin: p1.limitsMl.adjMin + p2.limitsMl.adjMin,
                        runMin: p1.limitsMl.runMin ? p1.limitsMl.runMin + p2.limitsMl.runMin : null,
                        nominal: p1.limitsMl.nominal + p2.limitsMl.nominal,
                        linkBom: p1.limitsMl.linkBom + p2.limitsMl.linkBom,
                        runMax: p1.limitsMl.runMax ? p1.limitsMl.runMax + p2.limitsMl.runMax : null,
                        adjMax: p1.limitsMl.adjMax + p2.limitsMl.adjMax,
                        stopMax: p1.limitsMl.stopMax + p2.limitsMl.stopMax,
                        syaratLegal: totalSyarat
                    }
                }
            };
        }

        if (tmpl === 'Biphase' || tmpl === 'LIP EYE MAKE UP REMOVER') {
            const v1 = parseFloat(qcFillingData.volPhase1) || 0;
            const d1 = parseFloat(qcFillingData.denPhase1) || 0;
            const v2 = parseFloat(qcFillingData.volPhase2) || 0;
            const d2 = parseFloat(qcFillingData.denPhase2) || 0;
            if (v1 <= 0 && v2 <= 0) return null;

            const p1 = calculateNormalLimits(v1, d1);
            const p2 = calculateNormalLimits(v2, d2);
            const volTot = v1 + v2;
            const denTot = volTot > 0 ? ((v1 * d1) + (v2 * d2)) / volTot : 1.0;
            const totalSummary = calculateNormalLimits(volTot, denTot);

            return {
                type: tmpl === 'Biphase' ? 'Biphase' : 'LipEye',
                isSachet: false,
                phase1: p1,
                phase2: p2,
                total: totalSummary
            };
        }

        const vol = parseFloat(qcFillingData.volumeFg) || 0;
        const den = parseFloat(qcFillingData.density) || 0;
        if (vol <= 0 || den <= 0) return null;
        return isSachet ? calculateSachetLimits(vol, den) : calculateNormalLimits(vol, den);
    }

    function getPhaseTitle(doc, index, defaultName) {
        if (!doc || !doc.noFla) return `(${defaultName})`;
        const parts = parseFlaParts(doc.noFla);
        if (parts.length > index) {
            const p1 = parts[index];
            if (p1.includes('(') && p1.includes(')')) return `: ${p1.replace(/^:\s*/, '')}`;
            const desc = (doc.description || doc.productName || '').trim();
            const descPart = desc ? ` (${desc} ${defaultName})` : ` (${defaultName})`;
            return `: ${p1.replace(/^:\s*/, '')}${descPart}`;
        }
        return `(${defaultName})`;
    }

    function getShortPhaseName(doc, index) {
        if (!doc || !doc.noFla) return index === 0 ? 'BLACK' : 'WHITE';
        const parts = parseFlaParts(doc.noFla);
        if (parts.length > index) {
            const p = parts[index];
            const match = p.match(/PHS\s+([A-Z]+)/i);
            if (match) return match[1].toUpperCase();
            const parenMatch = p.match(/\((.*?)\)/);
            if (parenMatch) {
                const words = parenMatch[1].split(' ');
                return words[words.length - 1].toUpperCase();
            }
        }
        return index === 0 ? 'BLACK' : 'WHITE';
    }

    function buildNormalRow(title, limits, defaultLegal) {
        const legal = limits ? limits.syaratLegal.toFixed(3) : (defaultLegal || '0.030');
        return `
        <div class="d-flex flex-column w-100 text-dark" style="font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
            <div style="background-color: #FCE9D9; height: 20px; font-size: 9.5px; font-weight: bold; color: #000000; border-top: 1px solid #000000; display: grid !important; grid-template-columns: 14% 20% 32% 20% 14%; align-items: center; padding: 0 6px; line-height: 1;">
                <div style="text-align: left;">${escapeHtml(title)}</div>
                <div style="text-align: left;">Syarat Legal :</div>
                <div style="text-align: left;">${escapeHtml(legal)}</div>
                <div></div>
                <div></div>
            </div>
            <div style="height: 14px; font-size: 10px; font-weight: bold; border-top: 1px solid #000000; display: grid !important; grid-template-columns: 14% 20% 32% 20% 14%; text-align: center; align-items: stretch; line-height: 1; overflow: hidden;">
                <div style="background-color: #FF0000; color: #000000; height: 100%; display: flex; align-items: center; justify-content: center;">STOP</div>
                <div style="background-color: #FFFF00; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">ADJUST</div>
                <div style="background-color: #00AF50; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center; letter-spacing: 0.1em;">RUNNING</div>
                <div style="background-color: #FFFF00; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">ADJUST</div>
                <div style="background-color: #FF0000; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">STOP</div>
            </div>
            <div style="background-color: #FCE9D9; height: 40px; font-size: 11px; border-top: 1px solid #000000; display: grid !important; grid-template-columns: 14% 20% 32% 20% 14%; align-items: center; position: relative;">
                <div style="display: flex; flex-direction: column; justify-content: space-between; height: 100%; padding: 3px 6px;">
                    <span style="color: #0000CC; font-weight: bold; line-height: 1.1; text-align: left;">${limits ? formatNumVal(limits.stopMin) : ''}</span>
                    <span style="color: #000000; font-weight: bold; font-size: 9.5px; line-height: 1.1; text-align: right;">min</span>
                </div>
                <div style="display: flex; flex-direction: column; justify-content: space-between; height: 100%; padding: 3px 4px;">
                    <span style="color: #000000; font-weight: bold; line-height: 1.1; text-align: left;">${limits ? formatNumVal(limits.adjMin) : ''}</span>
                    <span></span>
                </div>
                <div style="display: grid !important; grid-template-columns: 1fr auto 1fr; height: 100%; align-items: center;">
                    <div style="display: flex; flex-direction: column; justify-content: space-between; height: 100%; padding: 3px 4px;">
                        <span style="color: #0000CC; font-weight: bold; line-height: 1.1; text-align: left;">${limits ? formatNumVal(limits.nominal) : ''}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 9.5px; line-height: 1.1; text-align: left;">nominal</span>
                    </div>
                    <div style="background-color: #FFC000; border-left: 1px solid #000000; border-right: 1px solid #000000; display: flex; flex-direction: column; align-items: center; justify-content: center; height: 100%; padding: 0 14px; min-width: 75px;">
                        <span style="color: #000000; font-weight: bold; line-height: 1.1; font-size: 11px;">${limits ? formatNumVal(limits.linkBom) : ''}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 8.5px; line-height: 1.1; text-transform: uppercase; letter-spacing: 0.5px; margin-top: 2px;">LINK BOM</span>
                    </div>
                    <div style="display: flex; flex-direction: column; justify-content: space-between; height: 100%; padding: 3px 4px;">
                        <span style="color: #000000; font-weight: bold; line-height: 1.1; text-align: right;">${limits ? formatNumVal(limits.runMax) : ''}</span>
                        <span></span>
                    </div>
                </div>
                <div style="display: flex; flex-direction: column; justify-content: space-between; height: 100%; padding: 3px 4px;">
                    <span style="color: #000000; font-weight: bold; line-height: 1.1; text-align: right;">${limits ? formatNumVal(limits.adjMax) : ''}</span>
                    <span></span>
                </div>
                <div style="display: flex; flex-direction: column; justify-content: space-between; height: 100%; padding: 3px 6px;">
                    <span style="color: #000000; font-weight: bold; line-height: 1.1; text-align: right;">${limits ? formatNumVal(limits.stopMax) : ''}</span>
                    <span style="color: #000000; font-weight: bold; font-size: 9.5px; line-height: 1.1; text-align: left;">max</span>
                </div>
            </div>
        </div>`;
    }

    function buildSachetRow(title, limits, isVolume) {
        const unit = isVolume ? 'ML' : 'Gram';
        return `
        <div class="d-flex flex-column w-100 text-dark" style="font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
            <div class="border-top border-dark d-flex justify-content-between align-items-center position-relative" style="background-color: #EAEFE3; height: 20px; padding: 0 6px; font-size: 9px; font-weight: bold;">
                <div style="color: #000000; width: 150px;">${escapeHtml(title)}</div>
                <div class="position-absolute start-50 translate-middle-x d-flex align-items-center justify-content-center">
                    ${limits ? `
                    <span style="position: absolute; right: 100%; margin-right: 8px; color: #000000; font-weight: bold; white-space: nowrap;">LINK BOM</span>
                    <span style="color: #000000; font-weight: bold; font-size: 11px; line-height: 1;">${limits.linkBom.toFixed(1)}</span>
                    <span style="position: absolute; left: 100%; margin-left: 8px; color: #000000; font-weight: normal; white-space: nowrap;">${unit}</span>
                    ` : `LINK BOM &nbsp;&nbsp;<span style="color: #000000; font-weight: 600;">&nbsp;</span>&nbsp;&nbsp; ${unit}`}
                </div>
                <div style="color: #000000; width: 150px; text-align: right; z-index: 10;">
                    Syarat Legal &nbsp;&nbsp;<span style="color: #000000; font-weight: 600;">${limits ? limits.syaratLegal.toFixed(3).replace(/0$/, '') : ''}</span>
                </div>
            </div>
            <div class="grid-cols-7-sachet text-center fw-bold border-top border-dark" style="height: 14px; font-size: 10px; align-items: stretch; line-height: 1; overflow: hidden;">
                <div class="d-flex align-items-center justify-content-center h-100" style="background-color: #C00000; color: #FFFFFF;">STOP</div>
                <div class="d-flex align-items-center justify-content-center h-100" style="background-color: #FFFF00; color: #000000; border-left: 1px solid #000000;">ADJUST</div>
                <div class="d-flex align-items-center justify-content-center h-100" style="background-color: #00B050; color: #FFFFFF; border-left: 1px solid #000000; grid-column: span 3; letter-spacing: 0.1em;">RUNNING</div>
                <div class="d-flex align-items-center justify-content-center h-100" style="background-color: #FFFF00; color: #000000; border-left: 1px solid #000000;">ADJUST</div>
                <div class="d-flex align-items-center justify-content-center h-100" style="background-color: #C00000; color: #FFFFFF; border-left: 1px solid #000000;">STOP</div>
            </div>
            <div class="grid-cols-7-sachet text-center border-top border-dark align-items-center position-relative" style="background-color: #EAEFE3; height: 35px; font-size: 11px;">
                <div class="d-flex flex-column align-items-end justify-content-center h-100" style="padding-right: 4px;">
                    ${limits ? `<span style="color: #0078D4; font-weight: bold; line-height: 1;">${limits.stopMin.toFixed(1)}</span>` : ''}
                    <span style="color: #000000; font-weight: ${limits ? 'bold' : 'normal'}; font-size: ${limits ? '9.5px' : '10px'}; line-height: 1.25; margin-top: 2px;">min</span>
                </div>
                <div></div>
                <div class="d-flex flex-column align-items-start justify-content-center h-100" style="padding-left: 8px;">
                    ${limits ? `<span style="color: #0078D4; font-weight: bold; line-height: 1;">${(limits.runMin ? limits.runMin : limits.adjMin).toFixed(1)}</span>` : ''}
                </div>
                <div class="d-flex flex-column align-items-center justify-content-center h-100" style="background-color: #FFA500; border-left: 1px solid #000000; border-right: 1px solid #000000;">
                    ${limits ? `<span style="color: #000000; font-weight: bold; line-height: 1; margin-bottom: 2px; font-size: 11px;">${limits.nominal.toFixed(1)}</span>` : ''}
                    <span style="color: #000000; font-weight: bold; text-transform: uppercase; line-height: 1; letter-spacing: 0.05em; font-size: 8.5px;">NOMINAL</span>
                </div>
                <div class="d-flex flex-column align-items-end justify-content-center h-100" style="padding-right: 8px;">
                    ${limits ? `<span style="color: #0078D4; font-weight: bold; line-height: 1;">${(limits.runMax ? limits.runMax : limits.adjMax).toFixed(1)}</span>` : ''}
                </div>
                <div></div>
                <div class="d-flex flex-column align-items-start justify-content-center h-100" style="padding-left: 4px;">
                    ${limits ? `<span style="color: #000000; font-weight: bold; line-height: 1;">${limits.stopMax.toFixed(1)}</span>` : ''}
                    <span style="color: #000000; font-weight: ${limits ? 'bold' : 'normal'}; font-size: ${limits ? '9.5px' : '10px'}; line-height: 1.25; margin-top: 2px;">max</span>
                </div>
            </div>
        </div>`;
    }

    function buildNormalHtml(qcResult, qcFillingData, isSachet) {
        const limitsGram = qcResult ? qcResult.limitsGram : null;
        const limitsMl = qcResult ? qcResult.limitsMl : null;
        if (!isSachet) {
            const denVal = qcFillingData && qcFillingData.density
                ? parseFloat(qcFillingData.density).toFixed(3)
                : (limitsGram && limitsGram.nominal && limitsMl && limitsMl.nominal ? (limitsGram.nominal / limitsMl.nominal).toFixed(3) : '-');
            return `
            ${buildNormalRow('Berat (gram)', limitsGram)}
            ${buildNormalRow('Volume (ml)', limitsMl)}
            <div style="background-color: #FCE9D9; border-top: 1px solid #000000; height: 24px; font-size: 11px; font-weight: bold; padding: 0 6px; display: flex; align-items: center; font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
                <span style="color: #000000; width: 68px;">Density</span>
                <span style="color: #000000; margin-right: 8px;">:</span>
                <span style="color: #0000CC; background-color: rgba(224, 242, 254, 0.6); font-weight: bold; font-size: 11px; padding: 0.5px 6px; border: 1px solid #BFDBFE; border-radius: 0;">${escapeHtml(denVal)}</span>
            </div>`;
        }

        const denVal = qcFillingData && qcFillingData.density
            ? parseFloat(qcFillingData.density).toFixed(3)
            : (limitsGram && limitsGram.density != null ? Number(limitsGram.density).toFixed(3) : '-');
        return `
        ${buildSachetRow('Berat : (gram)', limitsGram, false)}
        <div class="text-white fw-bold d-flex align-items-center border-top border-dark" style="background-color: #4C1D1D; padding: 0 4px; height: 16px; font-size: 10px; line-height: 1; overflow: hidden;">
            A.5. Volume (ML) di FLEXNET
        </div>
        ${buildSachetRow('Volume : (ml)', limitsMl, true)}
        <div style="background-color: #EAEFE3; border-top: 1px solid #000000; height: 24px; font-size: 11px; font-weight: bold; padding: 0 6px; display: flex; align-items: center; font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
            <span style="color: #000000; width: 80px;">Density</span>
            <span style="color: #000000; margin-right: 8px;">:</span>
            <span style="color: #0000CC; background-color: rgba(224, 242, 254, 0.6); font-weight: bold; font-size: 11px; padding: 0.5px 6px; border: 1px solid #BFDBFE; border-radius: 0;">${escapeHtml(denVal)}</span>
        </div>`;
    }

    function renderDuoRow(title, limits, density, isTotal, volStr) {
        const legalStr = limits && limits.syaratLegal ? limits.syaratLegal.toFixed(3).replace(/0$/, '') : '0.09';
        const stopMinVal = limits && limits.stopMin != null ? limits.stopMin.toFixed(1) : '';
        const adjMinVal = limits && limits.adjMin != null ? limits.adjMin.toFixed(1) : '';
        const nominalVal = limits && limits.nominal != null ? limits.nominal.toFixed(1) : '';
        const linkBomVal = limits && limits.linkBom != null ? limits.linkBom.toFixed(1) : '';
        const runMaxVal = limits && limits.runMax != null ? limits.runMax.toFixed(1) : '';
        const adjMaxVal = limits && limits.adjMax != null ? limits.adjMax.toFixed(1) : '';
        const stopMaxVal = limits && limits.stopMax != null ? limits.stopMax.toFixed(1) : '';

        return `
        <div style="display: flex; flex-direction: column; width: 100%; color: #000000; font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
            <div style="background-color: #B8CCE4; border-top: 1px solid #000000; height: 15px; display: flex; align-items: center; padding: 0 6px; font-weight: bold; font-size: 9.5px; color: #000000; flex-shrink: 0; line-height: 1; overflow: hidden;">
                ${escapeHtml(title)}
            </div>
            ${!isTotal ? `
            <div style="display: grid !important; grid-template-columns: 14% 20% 32% 20% 14%; height: 12px; border-top: 1px solid #000000; background-color: #FFFFFF; align-items: center; font-size: 7.5px; color: #000000; flex-shrink: 0; line-height: 1; overflow: hidden;">
                <div style="padding-left: 8px; text-align: left; font-weight: normal; line-height: 1;">. Syarat legal</div>
                <div></div>
                <div style="padding-left: 4px; text-align: left; font-weight: normal; line-height: 1;">${escapeHtml(legalStr)}</div>
                <div></div>
                <div></div>
            </div>` : ''}
            <div style="display: grid !important; grid-template-columns: 14% 20% 32% 20% 14%; text-align: center; font-size: 8px; font-weight: bold; border-top: 1px solid #000000; height: 12px; flex-shrink: 0; align-items: stretch; line-height: 1; overflow: hidden;">
                <div style="background-color: #FF0000; color: #000000; display: flex; align-items: center; justify-content: center; height: 100%;">STOP</div>
                <div style="background-color: #FFFF00; color: #000000; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">ADJUST</div>
                <div style="background-color: #00AF50; color: #000000; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%; letter-spacing: 0.15em;">RUNNING</div>
                <div style="background-color: #FFFF00; color: #000000; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">ADJUST</div>
                <div style="background-color: #FF0000; color: #000000; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">STOP</div>
            </div>
            <div style="display: grid !important; grid-template-columns: 14% 20% 32% 20% 14%; border-top: 1px solid #000000; background-color: #FFFFFF; align-items: start; position: relative; height: 27px; flex-shrink: 0;">
                <div style="display: flex; flex-direction: column; justify-content: space-between; height: 100%; padding: 1px 6px;">
                    <div style="text-align: left; line-height: 1;"><span style="color: #002060; font-weight: bold; font-size: 13px; line-height: 1;">${stopMinVal}</span></div>
                    <div style="text-align: right; line-height: 1;"><span style="color: #000000; font-weight: bold; font-size: 7.5px; line-height: 1;">min</span></div>
                </div>
                <div style="display: flex; flex-direction: column; align-items: flex-start; padding-left: 12px; justify-content: flex-start; padding-top: 1px; height: 100%; line-height: 1;">
                    <span style="color: #000000; font-weight: bold; font-size: 13px; line-height: 1;">${adjMinVal}</span>
                </div>
                <div style="position: relative; display: flex; justify-content: space-between; align-items: flex-start; height: 100%; padding: 1px 6px;">
                    <div style="display: flex; flex-direction: column; align-items: center; justify-content: flex-start; min-width: 36px; line-height: 1;">
                        <span style="color: #002060; font-weight: bold; font-size: 13px; line-height: 1;">${nominalVal}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 7.5px; line-height: 1; margin-top: 1.5px;">nominal</span>
                    </div>
                    <div style="background-color: #FFC000; border-left: 1px solid #000000; border-right: 1px solid #000000; display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 0 6px; min-width: 52px; position: absolute; left: 50%; transform: translateX(-50%); top: 0; height: 100%; z-index: 10;">
                        <span style="color: #000000; font-weight: bold; font-size: 13px; line-height: 1;">${linkBomVal}</span>
                        <span style="color: #000000; font-weight: normal; font-size: 6.5px; line-height: 1; white-space: nowrap; margin-top: 1px;">LINK BOM</span>
                    </div>
                    <div style="display: flex; flex-direction: column; align-items: center; justify-content: flex-start; min-width: 36px; line-height: 1;">
                        <span style="color: #000000; font-weight: bold; font-size: 13px; line-height: 1;">${runMaxVal}</span>
                    </div>
                </div>
                <div style="display: flex; flex-direction: column; align-items: flex-end; padding-right: 12px; justify-content: flex-start; padding-top: 1px; height: 100%; line-height: 1;">
                    <span style="color: #000000; font-weight: bold; font-size: 13px; line-height: 1;">${adjMaxVal}</span>
                </div>
                <div style="display: flex; justify-content: space-between; align-items: flex-start; height: 100%; padding: 1px 4px; position: relative;">
                    <div style="display: flex; flex-direction: column; align-items: flex-start; justify-content: flex-end; height: 100%; line-height: 1;">
                        <span style="color: #000000; font-weight: bold; font-size: 7.5px; line-height: 1;">max</span>
                        ${!isTotal ? '<span style="color: #000000; font-weight: bold; font-size: 7px; line-height: 1; margin-top: 1px;">2/3</span>' : ''}
                    </div>
                    <div style="display: flex; flex-direction: column; align-items: flex-end; justify-content: flex-start; height: 100%; line-height: 1;">
                        <span style="color: #000000; font-weight: bold; font-size: 13px; line-height: 1;">${stopMaxVal}</span>
                    </div>
                </div>
            </div>
            ${!isTotal ? `
            <div style="display: grid !important; grid-template-columns: 14% 20% 32% 20% 14%; height: 13px; background-color: #FFFFFF; align-items: center; font-size: 8px; font-weight: bold; color: #000000; border-top: 1px solid transparent; flex-shrink: 0; line-height: 1;">
                <div style="grid-column: span 2; padding-left: 8px; display: flex; align-items: center; line-height: 1;">
                    <span>Density &nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp;&nbsp; : &nbsp;&nbsp;</span>
                    <span style="color: #002060; font-weight: bold; font-size: 9.5px; line-height: 1;">${escapeHtml(density)}</span>
                </div>
                <div></div>
                <div></div>
                <div style="text-align: right; padding-right: 4px; line-height: 1;">
                    ${volStr ? `<span style="color: #C00000; font-weight: bold; font-size: 8.5px; line-height: 1;">${escapeHtml(volStr)}</span>` : ''}
                </div>
            </div>` : ''}
        </div>`;
    }

    function buildDuoHtml(doc, qcFillingData, phase1, phase2, total) {
        const d1Str = (parseFloat(qcFillingData.denPhase1) || 1).toFixed(3);
        const d2Str = (parseFloat(qcFillingData.denPhase2) || 1).toFixed(3);
        const v1 = parseFloat(qcFillingData.volPhase1) || 0;
        const v2 = parseFloat(qcFillingData.volPhase2) || 0;
        const titleP1 = getPhaseTitle(doc, 0, 'PHASE 1');
        const titleP2 = getPhaseTitle(doc, 1, 'PHASE 2');
        const short0 = getShortPhaseName(doc, 0);
        const short1 = getShortPhaseName(doc, 1);

        return `
        ${renderDuoRow(titleP1, phase1 ? phase1.limitsGram : null, d1Str, false, v1 > 0 ? v1.toFixed(1) : undefined)}
        ${renderDuoRow(titleP2, phase2 ? phase2.limitsGram : null, d2Str, false, v2 > 0 ? v2.toFixed(1) : undefined)}
        ${renderDuoRow(`BERAT TOTAL (PHASE ${short0} + ${short1})`, total ? total.limitsGram : null, '', true)}`;
    }

    function renderBiphaseRow(title, limits, pctStr, title2, density, rowLabel) {
        const l = limits || {};
        const val = k => (l[k] != null ? Number(l[k]).toFixed(1) : '');
        return `
        <div style="display: flex; flex-direction: column; width: 100%; font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
            <div style="background-color: #F8F9FA; border-top: 1px solid #000000; height: 16px; display: flex; align-items: center; padding: 0 4px; font-size: 8.5px; color: #000000; line-height: 1; overflow: hidden;">
                <span style="width: 90px; font-weight: 600;">${escapeHtml(rowLabel)}</span>
                <span style="width: 50px; text-align: left; font-weight: normal;">${escapeHtml(pctStr)}</span>
                <span style="flex: 1; text-align: center; font-weight: bold;">${escapeHtml(title)}</span>
                <span style="width: 150px; text-align: right; font-weight: bold;">${escapeHtml(title2)} <span style="color: #0078D4; font-weight: bold; margin-left: 4px;">${escapeHtml(density)}</span></span>
            </div>
            <div style="display: grid !important; grid-template-columns: repeat(5, 1fr); text-align: center; font-size: 8.5px; font-weight: bold; border-top: 1px solid #000000; height: 14px; align-items: stretch; line-height: 1; overflow: hidden;">
                <div style="background-color: #C00000; color: #FFFFFF; display: flex; align-items: center; justify-content: center; height: 100%;">STOP</div>
                <div style="background-color: #FFFF00; color: #000000; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">ADJUST</div>
                <div style="background-color: #00B050; color: #FFFFFF; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%; letter-spacing: 0.15em;">RUNNING</div>
                <div style="background-color: #FFFF00; color: #000000; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">ADJUST</div>
                <div style="background-color: #C00000; color: #FFFFFF; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">STOP</div>
            </div>
            <div style="display: grid !important; grid-template-columns: repeat(5, 1fr); text-align: center; background-color: #FFFFFF; border-top: 1px solid #000000; height: 28px; position: relative; align-items: center;">
                <div style="position: relative; display: flex; align-items: center; justify-content: flex-start; height: 100%; width: 100%;">
                    <div style="display: flex; flex-direction: column; align-items: flex-start; font-weight: bold; margin-left: 4px; position: relative; z-index: 20;">
                        <span style="color: #003366; line-height: 1; font-size: 9.5px;">${val('stopMin')}</span>
                        <span style="color: #000000; font-weight: normal; line-height: 1; margin-left: 10px; font-size: 6.5px;">min</span>
                    </div>
                    <div style="position: absolute; right: 0; transform: translateX(50%); display: flex; flex-direction: column; align-items: center; justify-content: center; z-index: 20;">
                        <span style="color: #003366; font-weight: bold; line-height: 1; font-size: 9.5px; background-color: #FFFFFF; padding: 0 2px;">${val('adjMin')}</span>
                    </div>
                </div>
                <div style="position: relative; display: flex; align-items: center; justify-content: flex-start; height: 100%; width: 100%;">
                    <div style="position: absolute; right: 0; transform: translateX(50%); display: flex; flex-direction: column; align-items: center; justify-content: center; z-index: 20;">
                        <span style="color: #003366; font-weight: bold; line-height: 1; font-size: 9.5px; background-color: #FFFFFF; padding: 0 2px;">${val('nominal')}</span>
                        <span style="color: #000000; font-weight: normal; font-size: 6.5px; line-height: 1; background-color: #FFFFFF; padding: 0 2px;">nominal</span>
                    </div>
                </div>
                <div style="position: relative; display: flex; align-items: center; justify-content: center; height: 100%; width: 100%;">
                    <div style="background-color: #FFC000; border-left: 1px solid #000000; border-right: 1px solid #000000; display: flex; flex-direction: column; align-items: center; justify-content: center; width: 40px; height: 100%; z-index: 10;">
                        <span style="color: #000000; font-weight: normal; font-size: 9.5px; line-height: 1; margin-top: 1px; margin-bottom: 1px;">${val('linkBom')}</span>
                        <span style="color: #555555; font-weight: normal; font-size: 6.5px; line-height: 1;">LINK BOM</span>
                    </div>
                    <div style="position: absolute; right: 0; transform: translateX(50%); display: flex; flex-direction: column; align-items: center; justify-content: center; z-index: 20;">
                        <span style="color: #000000; font-weight: normal; line-height: 1; font-size: 9.5px; background-color: #FFFFFF; padding: 0 2px;">${val('runMax')}</span>
                    </div>
                </div>
                <div style="position: relative; display: flex; align-items: center; justify-content: flex-start; height: 100%; width: 100%;">
                    <div style="position: absolute; right: 0; transform: translateX(50%); display: flex; flex-direction: column; align-items: center; justify-content: center; z-index: 20;">
                        <span style="color: #000000; font-weight: normal; line-height: 1; font-size: 9.5px; background-color: #FFFFFF; padding: 0 2px;">${val('adjMax')}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 6.5px; line-height: 1; background-color: #FFFFFF; padding: 0 2px; margin-top: 1px;">max</span>
                    </div>
                </div>
                <div style="position: relative; display: flex; align-items: center; justify-content: flex-end; height: 100%; width: 100%; padding-right: 4px;">
                    <span style="color: #000000; line-height: 1; font-size: 9.5px;">${val('stopMax')}</span>
                </div>
            </div>
        </div>`;
    }

    function renderBiphaseVolRow(title, limits, densityLabel, pctStr, rowLabel) {
        const l = limits || {};
        const val = k => (l[k] != null ? Number(l[k]).toFixed(1) : '');
        return `
        <div style="display: flex; flex-direction: column; width: 100%; font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
            <div style="background-color: #F8F9FA; border-top: 1px solid #000000; height: 16px; display: flex; align-items: center; padding: 0 4px; font-size: 10px; color: #000000; line-height: 1; overflow: hidden;">
                <span style="width: 90px; font-weight: 600;">${escapeHtml(rowLabel)}</span>
                <span style="width: 50px; text-align: left; font-weight: normal;"></span>
                <span style="flex: 1; text-align: center; font-weight: bold;">${escapeHtml(title)}</span>
                <span style="width: 150px; text-align: right; font-weight: bold;">${escapeHtml(densityLabel)} &nbsp;&nbsp; <span style="color: #0078D4; font-weight: bold; margin-left: 4px;">${escapeHtml(pctStr)}</span></span>
            </div>
            <div style="display: grid !important; grid-template-columns: repeat(5, 1fr); text-align: center; font-size: 10px; font-weight: bold; border-top: 1px solid #000000; height: 14px; align-items: stretch; line-height: 1; overflow: hidden;">
                <div style="background-color: #C00000; color: #FFFFFF; display: flex; align-items: center; justify-content: center; height: 100%;">STOP</div>
                <div style="background-color: #FFFF00; color: #000000; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">ADJUST</div>
                <div style="background-color: #00B050; color: #FFFFFF; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%; letter-spacing: 0.15em;">RUNNING</div>
                <div style="background-color: #FFFF00; color: #000000; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">ADJUST</div>
                <div style="background-color: #C00000; color: #FFFFFF; display: flex; align-items: center; justify-content: center; border-left: 1px solid #000000; height: 100%;">STOP</div>
            </div>
            <div style="display: grid !important; grid-template-columns: repeat(5, 1fr); text-align: center; background-color: #FFFFFF; border-top: 1px solid #000000; height: 28px; position: relative; align-items: center;">
                <div style="position: relative; display: flex; align-items: center; justify-content: flex-start; height: 100%; width: 100%;">
                    <div style="display: flex; flex-direction: column; align-items: flex-start; font-weight: bold; margin-left: 4px; position: relative; z-index: 20;">
                        <span style="color: #003366; line-height: 1; font-size: 11px;">${val('stopMin')}</span>
                        <span style="color: #000000; font-weight: normal; line-height: 1; margin-left: 10px; font-size: 8px;">min</span>
                    </div>
                    <div style="position: absolute; right: 0; transform: translateX(50%); display: flex; flex-direction: column; align-items: center; justify-content: center; z-index: 20;">
                        <span style="color: #003366; font-weight: bold; line-height: 1; font-size: 11px; background-color: #FFFFFF; padding: 0 2px;">${val('adjMin')}</span>
                    </div>
                </div>
                <div style="position: relative; display: flex; align-items: center; justify-content: flex-start; height: 100%; width: 100%;">
                    <div style="position: absolute; right: 0; transform: translateX(50%); display: flex; flex-direction: column; align-items: center; justify-content: center; z-index: 20;">
                        <span style="color: #003366; font-weight: bold; line-height: 1; font-size: 11px; background-color: #FFFFFF; padding: 0 2px;">${val('nominal')}</span>
                        <span style="color: #000000; font-weight: normal; font-size: 8px; line-height: 1; background-color: #FFFFFF; padding: 0 2px;">nominal</span>
                    </div>
                </div>
                <div style="position: relative; display: flex; align-items: center; justify-content: center; height: 100%; width: 100%;">
                    <div style="background-color: #FFC000; border-left: 1px solid #000000; border-right: 1px solid #000000; display: flex; flex-direction: column; align-items: center; justify-content: center; width: 40px; height: 100%; z-index: 10;">
                        <span style="color: #000000; font-weight: normal; font-size: 10.5px; line-height: 1; margin-top: 1px; margin-bottom: 1px;">${val('linkBom')}</span>
                        <span style="color: #555555; font-weight: normal; font-size: 7px; line-height: 1;">LINK BOM</span>
                    </div>
                    <div style="position: absolute; right: 0; transform: translateX(50%); display: flex; flex-direction: column; align-items: center; justify-content: center; z-index: 20;">
                        <span style="color: #000000; font-weight: normal; line-height: 1; font-size: 10.5px; background-color: #FFFFFF; padding: 0 2px;">${val('runMax')}</span>
                    </div>
                </div>
                <div style="position: relative; display: flex; align-items: center; justify-content: flex-start; height: 100%; width: 100%;">
                    <div style="position: absolute; right: 0; transform: translateX(50%); display: flex; flex-direction: column; align-items: center; justify-content: center; z-index: 20;">
                        <span style="color: #000000; font-weight: normal; line-height: 1; font-size: 10.5px; background-color: #FFFFFF; padding: 0 2px;">${val('adjMax')}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 8px; line-height: 1; background-color: #FFFFFF; padding: 0 2px; margin-top: 1px;">max</span>
                    </div>
                </div>
                <div style="position: relative; display: flex; align-items: center; justify-content: flex-end; height: 100%; width: 100%; padding-right: 4px;">
                    <span style="color: #000000; line-height: 1; font-size: 10.5px;">${val('stopMax')}</span>
                </div>
            </div>
        </div>`;
    }

    function buildBiphaseHtml(qcFillingData, phase1, phase2, total) {
        const d1Str = (parseFloat(qcFillingData.denPhase1) || 1).toFixed(3);
        const d2Str = (parseFloat(qcFillingData.denPhase2) || 1).toFixed(3);
        const v1 = parseFloat(qcFillingData.volPhase1) || 0;
        const v2 = parseFloat(qcFillingData.volPhase2) || 0;
        const vTot = v1 + v2;
        const totDenStr = (vTot > 0 ? ((v1 * parseFloat(qcFillingData.denPhase1 || 0) + v2 * parseFloat(qcFillingData.denPhase2 || 0)) / vTot) : 1).toFixed(3);

        return `
        ${renderBiphaseRow('OIL', phase1 ? phase1.limitsGram : null, phase1 && phase1.limitsGram ? phase1.limitsGram.syaratLegal.toFixed(3) : '', 'Density Oil :', d1Str, 'Berat: (gram)')}
        ${renderBiphaseRow('AQUEOUS', phase2 ? phase2.limitsGram : null, phase2 && phase2.limitsGram ? phase2.limitsGram.syaratLegal.toFixed(3) : '', 'Density Water  :', d2Str, 'Berat: (gram)')}
        ${renderBiphaseRow('BiPhase', total ? total.limitsGram : null, total && total.limitsGram ? total.limitsGram.syaratLegal.toFixed(3) : '', 'Density BiPhase :', totDenStr, 'Berat: (gram)')}
        <div class="text-white px-2 fw-bold d-flex align-items-center border-top border-dark" style="background-color: #4C1D1D; height: 16px; font-size: 10px; font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif; line-height: 1; overflow: hidden;">
            A.5. Volume
        </div>
        ${renderBiphaseVolRow('OIL', phase1 ? phase1.limitsMl : null, 'Phase Oil', '15%', 'Volume : (ml)')}
        ${renderBiphaseVolRow('AQUEOUS', phase2 ? phase2.limitsMl : null, 'Phase Aqueous', '85%', 'Volume : (ml)')}
        ${renderBiphaseVolRow('BiPhase', total ? total.limitsMl : null, 'BiPhase', '100%', 'Volume : (ml)')}`;
    }

    function renderLipEyeBeratBlock(headerText, titleLeft, syaratLegal, density, limits, volText, pctText, midText, statError, onCalcClickName) {
        const l = limits || {};
        const val = k => (l[k] != null ? Number(l[k]).toFixed(1) : '');
        const showCalc = headerText.includes('A.4.') && !headerText.includes('A.4.1') && onCalcClickName;
        return `
        <div style="display: flex; flex-direction: column; width: 100%; color: #000000; font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
            <div style="background-color: #C0504D; color: #FFFFFF; font-weight: bold; padding: 1px 6px; font-size: 9.5px; border-top: 1px solid #000000; display: flex; align-items: center; justify-content: space-between; height: 18px; line-height: 1; overflow: hidden;">
                <span>${escapeHtml(headerText)}</span>
                ${showCalc ? `
                <div class="d-flex align-items-center gap-1 d-print-none flex-shrink-0">
                    <button type="button" class="btn btn-sm d-flex align-items-center text-dark fw-bold border-0 shadow-sm" style="background-color: #FFE082; color: #3E2723; font-size: 7.5px; padding: 0.5px 6px; border-radius: 0; height: 15px; white-space: nowrap;" onclick="${escapeHtml(onCalcClickName)}()" title="Klik untuk melihat rumus & rincian perhitungan A.4">
                        <i class="bi bi-info-circle me-1"></i> Rincian Perhitungan
                    </button>
                </div>` : ''}
            </div>
            <div style="display: grid !important; grid-template-columns: 20% 19.5% 26% 14.5% 20%; background-color: #FAEAD6; height: 15px; align-items: center; font-size: 8.5px; border-top: 1px solid #000000; line-height: 1; overflow: hidden;">
                <div style="text-align: left; padding-left: 4px; font-weight: bold; overflow: hidden; text-overflow: ellipsis; white-space: nowrap;">${escapeHtml(titleLeft)}</div>
                <div style="text-align: right; padding-right: 4px; font-weight: bold;">Syarat legal :</div>
                <div style="text-align: left; padding-left: 4px; font-weight: bold;">${escapeHtml(syaratLegal)}</div>
                <div style="text-align: right; padding-right: 4px; font-weight: bold;">density :</div>
                <div style="text-align: left; padding-left: 8px; font-weight: bold;">${escapeHtml(density)}</div>
            </div>
            <div style="display: grid !important; grid-template-columns: 20% 19.5% 26% 14.5% 20%; text-align: center; font-size: 8px; font-weight: bold; border-top: 1px solid #000000; height: 13px; align-items: stretch; line-height: 1; overflow: hidden;">
                <div style="background-color: #FF0000; color: #000000; height: 100%; display: flex; align-items: center; justify-content: center;">STOP</div>
                <div style="background-color: #FFFF00; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">ADJUST</div>
                <div style="background-color: #00AF50; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center; letter-spacing: 0.15em;">RUNNING</div>
                <div style="background-color: #FFFF00; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">ADJUST</div>
                <div style="background-color: #FF0000; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">STOP</div>
            </div>
            <div style="display: grid !important; grid-template-columns: 20% 19.5% 26% 14.5% 20%; background-color: #FAEAD6; border-top: 1px solid #000000; padding-top: 1px; padding-bottom: 2px; align-items: start; font-size: 9px; position: relative;">
                <div style="display: flex; flex-direction: column; align-items: flex-end; padding-right: 8px; justify-content: flex-start;">
                    <span style="color: #002060; font-weight: bold;">${val('stopMin')}</span>
                    <span style="color: #000000; font-weight: bold; font-size: 8px; margin-top: -1px;">min</span>
                </div>
                <div style="display: flex; flex-direction: column; align-items: flex-start; padding-left: 24px; justify-content: flex-start;">
                    <span style="color: #000000; font-weight: bold;">${val('adjMin')}</span>
                </div>
                <div style="position: relative; display: flex; justify-content: space-between; align-items: flex-start; height: 100%; padding: 0 4px;">
                    <div style="display: flex; flex-direction: column; align-items: center; justify-content: flex-start; min-width: 36px;">
                        <span style="color: #002060; font-weight: bold;">${val('nominal')}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 8px; margin-top: -1px;">nominal</span>
                    </div>
                    <div style="background-color: #FFC000; border: 1px solid #000000; display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 0.5px 6px; min-width: 54px;">
                        <span style="color: #000000; font-weight: bold; font-size: 9px; line-height: 1.1;">${val('linkBom')}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 7.5px; line-height: 1.1; white-space: nowrap;">LINK BOM</span>
                    </div>
                    <div style="display: flex; flex-direction: column; align-items: center; justify-content: flex-start; min-width: 36px;">
                        <span style="color: #000000; font-weight: bold;">${val('runMax')}</span>
                    </div>
                </div>
                <div style="display: flex; flex-direction: column; align-items: flex-end; padding-right: 24px; justify-content: flex-start;">
                    <span style="color: #000000; font-weight: bold;">${val('adjMax')}</span>
                </div>
                <div style="display: flex; flex-direction: column; align-items: flex-start; padding-left: 8px; justify-content: flex-start;">
                    <span style="color: #000000; font-weight: bold;">${val('stopMax')}</span>
                    <span style="color: #000000; font-weight: bold; font-size: 8px; margin-top: -1px;">max</span>
                </div>
            </div>
            <div style="display: grid !important; grid-template-columns: 20% 19.5% 26% 14.5% 20%; background-color: #FAEAD6; padding-bottom: 2px; align-items: center; font-size: 8.5px; font-weight: bold;">
                <div style="text-align: right; padding-right: 8px; font-weight: bold;">Vol :</div>
                <div style="text-align: center; font-weight: bold;">${escapeHtml(volText)}</div>
                <div style="position: relative; display: flex; justify-content: space-between; align-items: center; padding: 0 4px; font-weight: bold;">
                    <span style="text-align: center; min-width: 36px;">${escapeHtml(pctText)}</span>
                    <span style="position: absolute; left: 50%; transform: translateX(-50%);">${escapeHtml(midText)}</span>
                    <span style="min-width: 36px;"></span>
                </div>
                <div style="text-align: right; padding-right: 4px; font-weight: bold;">stat error :</div>
                <div style="text-align: left; padding-left: 8px; font-weight: bold;">${escapeHtml(statError)}</div>
            </div>
        </div>`;
    }

    function renderLipEyeVolumeBlock(headerText, limits) {
        const l = limits || {};
        const val = k => (l[k] != null ? Number(l[k]).toFixed(1) : '');
        const parts = String(headerText || '').split('>>');
        const mainTitle = parts[0] ? parts[0].trim() : headerText;
        const refTitle = parts[1] ? parts[1].trim() : '';

        return `
        <div style="display: flex; flex-direction: column; width: 100%; color: #000000; font-family: 'Segoe UI', Tahoma, Geneva, Verdana, sans-serif;">
            <div style="background-color: #C0504D; color: #FFFFFF; font-weight: bold; padding: 1px 6px; font-size: 9.5px; border-top: 1px solid #000000; display: flex; align-items: center; height: 18px; line-height: 1; overflow: hidden;">
                <span>${escapeHtml(mainTitle)}</span>
                ${refTitle ? `<span style="margin-left: 20px; font-weight: bold; font-size: 9px; color: #FFFFFF;">&gt;&gt; ${escapeHtml(refTitle)}</span>` : ''}
            </div>
            <div style="background-color: #FAEAD6; height: 15px; border-top: 1px solid #000000;"></div>
            <div style="display: grid !important; grid-template-columns: 20% 19.5% 26% 14.5% 20%; text-align: center; font-size: 8px; font-weight: bold; border-top: 1px solid #000000; height: 13px; align-items: stretch; line-height: 1; overflow: hidden;">
                <div style="background-color: #FF0000; color: #000000; height: 100%; display: flex; align-items: center; justify-content: center;">STOP</div>
                <div style="background-color: #FFFF00; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">ADJUST</div>
                <div style="background-color: #00AF50; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center; letter-spacing: 0.15em;">RUNNING</div>
                <div style="background-color: #FFFF00; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">ADJUST</div>
                <div style="background-color: #FF0000; color: #000000; border-left: 1px solid #000000; height: 100%; display: flex; align-items: center; justify-content: center;">STOP</div>
            </div>
            <div style="display: grid !important; grid-template-columns: 20% 19.5% 26% 14.5% 20%; background-color: #FAEAD6; border-top: 1px solid #000000; padding-top: 1px; padding-bottom: 4px; align-items: start; font-size: 9px; position: relative;">
                <div style="display: flex; flex-direction: column; align-items: flex-end; padding-right: 8px; justify-content: flex-start;">
                    <span style="color: #002060; font-weight: bold;">${val('stopMin')}</span>
                    <span style="color: #000000; font-weight: bold; font-size: 8px; margin-top: -1px;">min</span>
                </div>
                <div style="display: flex; flex-direction: column; align-items: flex-start; padding-left: 24px; justify-content: flex-start;">
                    <span style="color: #000000; font-weight: bold;">${val('adjMin')}</span>
                </div>
                <div style="position: relative; display: flex; justify-content: space-between; align-items: flex-start; height: 100%; padding: 0 4px;">
                    <div style="display: flex; flex-direction: column; align-items: center; justify-content: flex-start; min-width: 36px;">
                        <span style="color: #002060; font-weight: bold;">${val('nominal')}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 8px; margin-top: -1px;">nominal</span>
                    </div>
                    <div style="background-color: #FFC000; border: 1px solid #000000; display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 0.5px 6px; min-width: 54px;">
                        <span style="color: #000000; font-weight: bold; font-size: 9px; line-height: 1.1;">${val('linkBom')}</span>
                        <span style="color: #000000; font-weight: bold; font-size: 7.5px; line-height: 1.1; white-space: nowrap;">LINK BOM</span>
                    </div>
                    <div style="display: flex; flex-direction: column; align-items: center; justify-content: flex-start; min-width: 36px;">
                        <span style="color: #000000; font-weight: bold;">${val('runMax')}</span>
                    </div>
                </div>
                <div style="display: flex; flex-direction: column; align-items: flex-end; padding-right: 24px; justify-content: flex-start;">
                    <span style="color: #000000; font-weight: bold;">${val('adjMax')}</span>
                </div>
                <div style="display: flex; flex-direction: column; align-items: flex-start; padding-left: 8px; justify-content: flex-start;">
                    <span style="color: #000000; font-weight: bold;">${val('stopMax')}</span>
                    <span style="color: #000000; font-weight: bold; font-size: 8px; margin-top: -1px;">max</span>
                </div>
            </div>
        </div>`;
    }

    function buildLipEyeHtml(doc, qcFillingData, phase1, phase2, total, onCalcClickName) {
        const d1Str = (parseFloat(qcFillingData.denPhase1) || 1).toFixed(3);
        const d2Str = (parseFloat(qcFillingData.denPhase2) || 1).toFixed(3);
        const v1 = parseFloat(qcFillingData.volPhase1) || 0;
        const v2 = parseFloat(qcFillingData.volPhase2) || 0;
        const vTot = v1 + v2;
        const dTotStr = (vTot > 0 ? ((v1 * parseFloat(qcFillingData.denPhase1 || 0) + v2 * parseFloat(qcFillingData.denPhase2 || 0)) / vTot) : 1).toFixed(3);
        const pct1 = vTot > 0 ? ((v1 / vTot) * 100).toFixed(0) : '0';
        const pct2 = vTot > 0 ? ((v2 / vTot) * 100).toFixed(0) : '0';
        const fmtSyarat = (val) => val == null ? '' : (val < 1 ? Number(val).toFixed(3) : String(val));

        return `
        ${renderLipEyeBeratBlock('A.4. Berat (OILY)', 'Berat filling oily phase', fmtSyarat(phase1 && phase1.limitsGram ? phase1.limitsGram.syaratLegal : null), d1Str, phase1 ? phase1.limitsGram : null, vTot.toFixed(0), pct1 + '%', v1.toFixed(1), getStatisticalError(v1).toFixed(3), onCalcClickName)}
        ${renderLipEyeBeratBlock('A.4.1 Berat ( AQUA)', 'Berat filling aqua phase', fmtSyarat(phase2 && phase2.limitsGram ? phase2.limitsGram.syaratLegal : null), d2Str, phase2 ? phase2.limitsGram : null, vTot.toFixed(0), pct2 + '%', v2.toFixed(1), getStatisticalError(v2).toFixed(3), '')}
        ${renderLipEyeBeratBlock('A.5. Berat Total', 'Berat filling Total', fmtSyarat(total && total.limitsGram ? total.limitsGram.syaratLegal : null), dTotStr, total ? total.limitsGram : null, vTot.toFixed(0), '100%', vTot.toFixed(1), getStatisticalError(vTot).toFixed(3), '')}
        ${renderLipEyeVolumeBlock('A.6. Volume OILY (ML)    >> REFERENSI di FLEXNET', phase1 ? phase1.limitsMl : null)}
        ${renderLipEyeVolumeBlock('A.6.1 Volume AQUA (ML)    >> REFERENSI di FLEXNET', phase2 ? phase2.limitsMl : null)}
        ${renderLipEyeVolumeBlock('A.7. Volume Total (ML)    >> REFERENSI di FLEXNET', total ? total.limitsMl : null)}`;
    }

    function renderReadonlyQcSection(opts) {
        const {
            qcResult,
            qcFillingData,
            doc,
            lineType,
            secA4Container,
            secA4Header,
            secA4Title,
            volumeFgRow,
            volumeFgValueEl,
            onCalcClickName
        } = opts;

        const flaCount = getFlaCount(doc ? doc.noFla : '');
        const tmpl = (qcResult && qcResult.type) ? qcResult.type : (qcFillingData.templateIm || (flaCount > 1 ? 'Duo' : 'Normal'));
        const tmplLower = String(tmpl || '').trim().toLowerCase();
        const isLipEye = tmplLower === 'lipeye' || tmplLower === 'lip eye make up remover';
        const isBiphase = tmplLower === 'biphase';
        const isDuo = tmplLower === 'duo' || (flaCount > 1 && !isBiphase && !isLipEye);
        const isMulti = isLipEye || isBiphase || isDuo || flaCount > 1;

        if (volumeFgRow) {
            volumeFgRow.classList.toggle('d-none', isMulti);
            volumeFgRow.classList.toggle('d-flex', !isMulti);
            volumeFgRow.style.setProperty('display', isMulti ? 'none' : 'flex', 'important');
            if (volumeFgValueEl) {
                const volDisplay = qcFillingData.volumeFg || (qcResult && qcResult.limitsMl ? qcResult.limitsMl.nominal : '');
                volumeFgValueEl.textContent = volDisplay ? String(volDisplay) : '';
            }
        }

        if (!secA4Container) return;

        if (isLipEye) {
            if (secA4Header) secA4Header.style.setProperty('display', 'none', 'important');
            secA4Container.innerHTML = buildLipEyeHtml(
                doc,
                qcFillingData,
                qcResult ? qcResult.phase1 : null,
                qcResult ? qcResult.phase2 : null,
                qcResult ? qcResult.total : null,
                onCalcClickName
            );
            return;
        }

        if (secA4Header) secA4Header.style.setProperty('display', 'flex', 'important');

        if (isDuo) {
            if (secA4Header) secA4Header.style.backgroundColor = '#F79646';
            if (secA4Title) secA4Title.textContent = 'A.4. Berat';
            secA4Container.innerHTML = buildDuoHtml(
                doc,
                qcFillingData,
                qcResult ? qcResult.phase1 : null,
                qcResult ? qcResult.phase2 : null,
                qcResult ? qcResult.total : null
            );
            return;
        }

        if (isBiphase) {
            if (secA4Header) secA4Header.style.backgroundColor = '#4C1D1D';
            if (secA4Title) secA4Title.textContent = 'A.4. Berat';
            secA4Container.innerHTML = buildBiphaseHtml(
                qcFillingData,
                qcResult ? qcResult.phase1 : null,
                qcResult ? qcResult.phase2 : null,
                qcResult ? qcResult.total : null
            );
            return;
        }

        const isSachet = (lineType || '').trim().toUpperCase() === 'SACHET LINE' || (qcResult && qcResult.type === 'Sachet');
        if (secA4Header) secA4Header.style.backgroundColor = isSachet ? '#4C1D1D' : '#C0504D';
        if (secA4Title) secA4Title.textContent = isSachet ? 'A.4. Berat (gram) di timbangan' : 'A.4. Berat';
        secA4Container.innerHTML = buildNormalHtml(qcResult, qcFillingData, isSachet);
    }

    function normalizeA7Item(raw) {
        if (!raw || typeof raw !== 'object') return null;
        return {
            type: (raw.type || raw.Type || 'JACOMEX').toUpperCase(),
            pressure: raw.pressure ?? raw.Pressure ?? '',
            duration: raw.duration ?? raw.Duration ?? '',
            minCondition: raw.minCondition ?? raw.MinCondition ?? raw.min_cond ?? '',
            maxCondition: raw.maxCondition ?? raw.MaxCondition ?? raw.max_cond ?? '',
            minDuration: raw.minDuration ?? raw.MinDuration ?? raw.min_dur ?? '',
            maxDuration: raw.maxDuration ?? raw.MaxDuration ?? raw.max_dur ?? '',
            minTorsi: raw.minTorsi ?? raw.MinTorsi ?? raw.min_torsi ?? '',
            maxTorsi: raw.maxTorsi ?? raw.MaxTorsi ?? raw.max_torsi ?? '',
            description: raw.description ?? raw.Description ?? ''
        };
    }

    function getA7DisplayText(item) {
        if (!item) return '';
        const t = String(item.type || '').toUpperCase();
        let text = '';
        if (t === 'JACOMEX') {
            text = `>> TEST JACOMEX PRESSURE ${item.pressure || '1.5'} BAR SELAMA ${item.duration || '10'} DETIK`;
        } else if (t === 'VACCUM') {
            text = `>> Test Vaccum sampai dengan kondisi ${item.minCondition || '-0.75'} s/d ${item.maxCondition || '-0.8'} bar dan tahan selama ${item.minDuration || '10'}-${item.maxDuration || '15'} detik`;
        } else if (t === 'TORSI') {
            text = `>> Torque Check, Standar T0 : Min/Max ${item.minTorsi || '9'}-${item.maxTorsi || '15'} Kgf.cm`;
        }
        if (item.description && String(item.description).trim()) {
            text += '\n' + String(item.description).trim();
        }
        return text;
    }

    function renderOtherDivisions(divisionsList, opts) {
        const { batchEl, qsEl, sigMap } = opts;
        const findDiv = name => (divisionsList || []).find(d => (d.division || '').toUpperCase() === name.toUpperCase());

        const iqDiv = findDiv('IQ');
        let iqJson = null;
        if (iqDiv && iqDiv.dataJson) {
            try { iqJson = JSON.parse(iqDiv.dataJson); } catch { }
        }

        if (batchEl) {
            if (iqJson && iqJson.iqBatchText) {
                const formatted = escapeHtml(iqJson.iqBatchText).replace(/--&gt;/g, '\u2011\u2011&gt;');
                batchEl.innerHTML = `<div style="font-size: 9.5px; color: #000000; white-space: pre-wrap; line-height: 1.3; margin-top: 2px;">${formatted}</div>`;
            } else {
                batchEl.innerHTML = '';
            }
        }

        if (qsEl) {
            if (iqJson && iqJson.hasQsData) {
                const defaultAwal = [
                    { no: '1', pemeriksaan: 'Berat Tara Kemasan', deskripsi: 'Individual Tara', spesifikasi: 'Individual Tara', frekuensi: 'Awal Produksi' },
                    { no: '2', pemeriksaan: 'Daftar Material (BOM)', deskripsi: 'Pastikan bulk dan item sesuai OC', spesifikasi: 'Lihat OC', frekuensi: 'Setiap Supply baru tangki bulk' },
                    { no: '3', pemeriksaan: 'Posisi Label FG', deskripsi: 'Ukur dengan Caliper/Penggaris', spesifikasi: 'Lihat A.1', frekuensi: 'Awal dan setiap setelah breakdown stop' },
                    { no: '4', pemeriksaan: 'Dimensi Produk', deskripsi: 'Ukur dengan Caliper/Penggaris', spesifikasi: 'Lihat A.1', frekuensi: 'Awal dan setiap setelah breakdown stop' }
                ];
                const defaultPeriodik = [
                    { no: '1', pemeriksaan: 'Berat', deskripsi: 'Timbang dengan Timbangan', spesifikasi: 'Lihat A.4', frekuensi: '5 pcs/30 mnt' },
                    { no: '2', pemeriksaan: 'Tampilan Fisik (Appearance)', deskripsi: 'Pemeriksaan Visual', spesifikasi: 'Lihat A.1-A.3', frekuensi: '5 pcs/30 mnt' },
                    { no: '3', pemeriksaan: 'Tes Kebocoran FG', deskripsi: 'Lihat A.7', spesifikasi: 'Tidak Bocor', frekuensi: '5 pcs/30 mnt' },
                    { no: '4', pemeriksaan: 'Isi Label Shipper', deskripsi: 'Cek kode FG, lot bulk, dan lot FG', spesifikasi: 'Kode FG, Lot Bulk, dan Lot FG di label Shipper', frekuensi: '5 pcs/30 mnt' },
                    { no: '5', pemeriksaan: 'Barcode Label Shipper', deskripsi: 'Verifikasi barcode dengan verifikator barcode', spesifikasi: 'Minimal grade C', frekuensi: 'Setiap awal shift 3 pcs' },
                    { no: '6', pemeriksaan: 'Barcode FG', deskripsi: 'Pemeriksaan Visual', spesifikasi: 'Barcode label belakang = barcode label shipper', frekuensi: 'Setiap awal OC' }
                ];

                const normRow = (r, def, i) => {
                    const d = def || { no: String(i + 1), pemeriksaan: '', deskripsi: '', spesifikasi: '', frekuensi: '' };
                    if (!r) return d;
                    const no = String(r.no ?? r.No ?? (i + 1));
                    let p = String(r.pemeriksaan ?? r.Pemeriksaan ?? '').trim();
                    let desc = String(r.deskripsi ?? r.Deskripsi ?? '').trim();
                    let s = String(r.spesifikasi ?? r.Spesifikasi ?? '').trim();
                    let f = String(r.frekuensi ?? r.Frekuensi ?? '').trim();
                    if (!p && !desc && !s && def) {
                        p = def.pemeriksaan || '';
                        desc = def.deskripsi || '';
                        s = def.spesifikasi || '';
                        f = f || def.frekuensi || '';
                    }
                    return { no, pemeriksaan: p, deskripsi: desc, spesifikasi: s, frekuensi: f };
                };

                const rawAwal = (iqJson.qsAwalRows && iqJson.qsAwalRows.length > 0) ? iqJson.qsAwalRows : defaultAwal;
                const rawPeriodik = (iqJson.qsPeriodikRows && iqJson.qsPeriodikRows.length > 0) ? iqJson.qsPeriodikRows : defaultPeriodik;

                const awalRows = rawAwal.map((r, i) => {
                    const row = normRow(r, defaultAwal[i], i);
                    return `
                    <tr${i < (rawAwal.length - 1) ? ' style="border-bottom: 1px solid #000;"' : ''}>
                        <td class="border-end border-dark fw-bold" style="padding: 1px 3px; font-size: 8.5px;">${escapeHtml(row.no)}</td>
                        <td class="border-end border-dark" style="padding: 1px 3px; font-size: 8.5px; line-height: 1.15;">${escapeHtml(row.pemeriksaan)}</td>
                        <td class="border-end border-dark" style="padding: 1px 3px; font-size: 8.5px; line-height: 1.15;">${escapeHtml(row.deskripsi)}</td>
                        <td class="border-end border-dark" style="padding: 1px 3px; font-size: 8px; line-height: 1.15;">${escapeHtml(row.spesifikasi)}</td>
                        <td style="padding: 1px 3px; font-size: 8px; line-height: 1.15;">${escapeHtml(row.frekuensi)}</td>
                    </tr>`;
                }).join('');

                const periodikRows = rawPeriodik.map((r, i) => {
                    const row = normRow(r, defaultPeriodik[i], i);
                    return `
                    <tr${i < (rawPeriodik.length - 1) ? ' style="border-bottom: 1px solid #000;"' : ''}>
                        <td class="border-end border-dark fw-bold" style="padding: 1px 3px; font-size: 8.5px;">${escapeHtml(row.no)}</td>
                        <td class="border-end border-dark" style="padding: 1px 3px; font-size: 8.5px; line-height: 1.15;">${escapeHtml(row.pemeriksaan)}</td>
                        <td class="border-end border-dark" style="padding: 1px 3px; font-size: 8.5px; line-height: 1.15;">${escapeHtml(row.deskripsi)}</td>
                        <td class="border-end border-dark" style="padding: 1px 3px; font-size: 8px; line-height: 1.15;">${escapeHtml(row.spesifikasi)}</td>
                        <td style="padding: 1px 3px; font-size: 8px; line-height: 1.15; white-space: pre-wrap;">${escapeHtml(row.frekuensi)}</td>
                    </tr>`;
                }).join('');

                qsEl.innerHTML = `
                    <div class="w-100 h-100 d-flex flex-column text-dark bg-white" style="font-size: 8.5px; overflow: hidden;">
                        <div class="text-black fw-bold text-center border-bottom border-dark" style="background-color: #00B050; font-size: 10.5px; padding: 2px 0; height: 18px; line-height: 14px; flex-shrink: 0;">
                            Jenis Pemeriksaan Quality Surveillance
                        </div>
                        <div class="flex-grow-1 d-flex flex-column" style="min-height: 0;">
                            <table class="w-100 border-bottom border-dark text-center" style="border-collapse: collapse; font-size: 8.5px; flex: 4;">
                                <thead>
                                    <tr style="background-color: #E2EFDA; border-bottom: 1px solid #000; font-weight: bold; font-size: 9px;">
                                        <th class="border-end border-dark" style="width: 25px; padding: 2px 2px;">No</th>
                                        <th class="border-end border-dark" style="width: 140px; padding: 2px 2px;">Pemeriksaan Awal</th>
                                        <th class="border-end border-dark" style="padding: 2px 2px;">Deskripsi Kerja</th>
                                        <th class="border-end border-dark" style="width: 105px; padding: 2px 2px;">Spesifikasi</th>
                                        <th style="width: 180px; padding: 2px 2px;">Frekuensi</th>
                                    </tr>
                                </thead>
                                <tbody>${awalRows}</tbody>
                            </table>
                            <table class="w-100 text-center" style="border-collapse: collapse; font-size: 8.5px; flex: 6;">
                                <thead>
                                    <tr style="background-color: #E2EFDA; border-bottom: 1px solid #000; font-weight: bold; font-size: 9px;">
                                        <th class="border-end border-dark" style="width: 25px; padding: 2px 2px;">No</th>
                                        <th class="border-end border-dark" style="width: 140px; padding: 2px 2px;">Pemeriksaan Periodik</th>
                                        <th class="border-end border-dark" style="padding: 2px 2px;">Deskripsi Kerja</th>
                                        <th class="border-end border-dark" style="width: 105px; padding: 2px 2px;">Spesifikasi</th>
                                        <th style="width: 180px; padding: 2px 2px;">Frekuensi</th>
                                    </tr>
                                </thead>
                                <tbody>${periodikRows}</tbody>
                            </table>
                        </div>
                    </div>`;
            } else {
                qsEl.innerHTML = `<div class="d-flex align-items-center justify-content-center w-100 h-100 fw-bold text-secondary" style="font-size: 12px; min-height: 100px;">No Quality Surveillance data available yet</div>`;
            }
        }

        if (sigMap) {
            Object.entries(sigMap).forEach(([divKey, cfg]) => {
                const container = document.getElementById(cfg.elementId);
                if (!container) return;
                let sigDiv = findDiv(divKey);
                if (divKey === 'HEAD LAB' && !sigDiv) sigDiv = findDiv('QA LAB');

                let sigData = null;
                if (sigDiv && sigDiv.dataJson) {
                    try { sigData = JSON.parse(sigDiv.dataJson); } catch { }
                }
                const isSigned = sigData && (sigData.signed === true || (sigData.status && sigData.status.toUpperCase() === 'FILLED' && (sigData.signedBy || sigData.signerName)));
                const signerName = (sigData && (sigData.signedFullName || sigData.signerName || sigData.signedBy)) || cfg.defaultName;

                if (isSigned) {
                    const nameParts = signerName.trim().split(/\s+/);
                    const splitName = nameParts.length > 1
                        ? `${escapeHtml(nameParts[0])}<br>${escapeHtml(nameParts.slice(1).join(' '))}`
                        : escapeHtml(signerName);
                    const d = new Date(sigData.signedAt || new Date().toISOString());
                    const pad = n => String(n).padStart(2, '0');
                    const ds = `${d.getFullYear()}.${pad(d.getMonth() + 1)}.${pad(d.getDate())}`;
                    const ts = `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())} +07'00'`;

                    // For UP FILLING MANAGER, the titleholder in parentheses is always (Ari Nugroho) as in Next.js
                    const titleHolderName = (divKey === 'UP FILLING MANAGER') ? 'Ari Nugroho' : signerName;

                    container.innerHTML = `
                        <div class="text-dark" style="font-size: 9px; margin-bottom: 2px;">${escapeHtml(cfg.topLabel)}</div>
                        <div class="d-flex align-items-center justify-content-center gap-1 w-100 px-1" style="margin-bottom: 2px;">
                            <div class="fw-bold fst-italic text-end flex-grow-1" style="font-size: 11px; line-height: 1.1; color: #111827;">${splitName}</div>
                            <div class="text-start fst-italic flex-grow-1" style="font-size: 7px; line-height: 1.1; color: #4B5563;">
                                <div>Digitally signed</div>
                                <div>by ${escapeHtml(signerName)}</div>
                                <div class="mt-1">Date: ${escapeHtml(ds)}</div>
                                <div>${escapeHtml(ts)}</div>
                            </div>
                        </div>
                        <div class="fw-bold text-black" style="font-size: 8px;">(${escapeHtml(titleHolderName)})</div>
                        <div class="text-secondary" style="font-size: 7px;">${escapeHtml(cfg.bottomTitle)}</div>`;
                } else {
                    container.innerHTML = `
                        <div class="text-dark" style="font-size: 9px; margin-bottom: 2px;">${escapeHtml(cfg.topLabel)}</div>
                        <div class="flex-grow-1 d-flex align-items-center justify-content-center">
                            <span class="fw-bold text-dark" style="font-size: 9px;">(${escapeHtml(cfg.defaultName)})</span>
                        </div>
                        <div class="text-secondary" style="font-size: 7px;">${escapeHtml(cfg.bottomTitle)}</div>`;
                }
            });
        }
    }

    function getDocumentPdfFileName(doc) {
        if (!doc) return 'INSTRUKSI_MUTU';
        const raw = doc.rawDocument || doc;

        let sfCode = (raw.kodeSf || raw.KodeSf || doc.kodeSf || doc.KodeSf || '').toString().trim();
        let fgCode = (raw.imCode || raw.ImCode || raw.fgCode || raw.FgCode || raw.kodeFg || raw.KodeFg || doc.imCode || doc.ImCode || doc.fgCode || doc.kodeFg || '').toString().trim();
        let desc = (raw.description || raw.Description || raw.productName || raw.ProductName || raw.namaProduk || raw.NamaProduk || doc.description || doc.Description || doc.productName || '').toString().trim();

        // Validasi Kode SF: Jika kosong, bernilai '-', 'null', atau 'undefined', jangan sertakan (langsung dimulai Kode FG)
        if (sfCode === '-' || sfCode.toLowerCase() === 'null' || sfCode.toLowerCase() === 'undefined') {
            sfCode = '';
        }
        if (fgCode === '-' || fgCode.toLowerCase() === 'null' || fgCode.toLowerCase() === 'undefined') {
            fgCode = '';
        }
        if (desc === '-' || desc.toLowerCase() === 'null' || desc.toLowerCase() === 'undefined') {
            desc = '';
        }

        const parts = [];
        if (sfCode) parts.push(sfCode);
        if (fgCode) parts.push(fgCode);
        if (desc) parts.push(desc);

        let finalName = parts.length > 0 ? parts.join(' ') : 'INSTRUKSI_MUTU';
        // Bersihkan karakter terlarang Windows file name: \ / : * ? " < > | dan rapikan spasi berlebih
        finalName = finalName.replace(/[/\\?%*:|"<>]/g, ' ').replace(/\s+/g, ' ').trim();
        return finalName || 'INSTRUKSI_MUTU';
    }

    function sanitizeImageSrc(src) {
        if (!src || typeof src !== 'string') return '';
        const trimmed = src.trim();
        if (/^data:image\/(png|jpeg|jpg|gif|webp|bmp);base64,[A-Za-z0-9+/=]+$/i.test(trimmed)) return trimmed;
        if (trimmed.startsWith('/') && !trimmed.startsWith('//')) return trimmed;
        return '';
    }

    function toImageDataUri(rawVal) {
        if (!rawVal || typeof rawVal !== 'string') return '';
        const trimmed = rawVal.trim();
        if (!trimmed) return '';
        const uri = trimmed.startsWith('data:') ? trimmed : `data:image/jpeg;base64,${trimmed}`;
        return sanitizeImageSrc(uri);
    }

    function reconstructSheetState(payload) {
        const doc = (payload && payload.document) || {};
        const divisionsList = Array.isArray(payload && payload.divisions) ? payload.divisions : [];
        const matchedSpec = (payload && payload.matchedSpec) || null;
        const findDiv = name => divisionsList.find(d => (d.division || '').toUpperCase() === name.toUpperCase());

        let upFormData = { lineType: doc.jenisLine || 'BOTTLE LINE', kategori: '', lines: [], nozzles: '' };
        let isUpConfirmed = false;
        let qcFillingData = { templateIm: 'Normal', volumeFg: '', density: '', volPhase1: '', denPhase1: '', volPhase2: '', denPhase2: '' };
        let qcResult = null;

        const upDiv = findDiv('UP');
        if (upDiv && upDiv.dataJson) {
            try {
                const u = JSON.parse(upDiv.dataJson);
                if (u.savedUpFormData) {
                    upFormData = {
                        lineType: u.savedUpFormData.lineType || doc.jenisLine || 'TUBE LINE',
                        kategori: u.savedUpFormData.kategori || '',
                        lines: Array.isArray(u.savedUpFormData.lines) ? u.savedUpFormData.lines : [],
                        nozzles: u.savedUpFormData.nozzles || ''
                    };
                    isUpConfirmed = upFormData.lines.length > 0;
                } else if (u.Line || u.JenisLine) {
                    const lines = u.Line ? String(u.Line).split(',').map(x => x.trim()).filter(Boolean) : [];
                    upFormData = {
                        lineType: u.JenisLine || doc.jenisLine || 'TUBE LINE',
                        kategori: u.Kategori || '',
                        lines,
                        nozzles: u.JumlahNozzel || ''
                    };
                    isUpConfirmed = lines.length > 0;
                }

                if (u.savedQcFillingData) {
                    qcFillingData = { ...qcFillingData, ...u.savedQcFillingData };
                } else if (u.up_qc_data || u.Volume || u.VolPhase1) {
                    const q = u.up_qc_data || {};
                    qcFillingData = {
                        templateIm: u.TemplateIm || q.template_im || 'Normal',
                        volumeFg: String(u.Volume || q.vol_fg || ''),
                        density: String(u.Density || q.density || ''),
                        volPhase1: String(u.VolPhase1 || q.vol_phase1 || ''),
                        denPhase1: String(u.DenPhase1 || q.density_phase1 || ''),
                        volPhase2: String(u.VolPhase2 || q.vol_phase2 || ''),
                        denPhase2: String(u.DenPhase2 || q.density_phase2 || '')
                    };
                }

                qcResult = u.savedQcResult || computeQcResult(qcFillingData, upFormData.lineType);
            } catch { }
        }

        const flaCount = getFlaCount(doc.noFla);
        const tmpl = (qcResult && qcResult.type) ? qcResult.type : (qcFillingData.templateIm || (flaCount > 1 ? 'Duo' : 'Normal'));
        const tmplLower = String(tmpl || '').trim().toLowerCase();
        const isLipEye = tmplLower === 'lipeye' || tmplLower === 'lip eye make up remover';
        const isBiphase = tmplLower === 'biphase';
        const isDuo = tmplLower === 'duo' || (flaCount > 1 && !isBiphase && !isLipEye);
        const isSachet = (upFormData.lineType || '').trim().toUpperCase() === 'SACHET LINE' || tmplLower === 'sachet';

        let poleData = {};
        let a7List = [];
        let specA6Obj = null;

        const mergeImg = (secKey, rawVal) => {
            const safeUri = toImageDataUri(rawVal);
            if (safeUri && (!poleData[secKey] || !poleData[secKey].imageDataUrl)) {
                poleData[secKey] = { ...(poleData[secKey] || {}), imageDataUrl: safeUri };
            }
        };

        const poleDiv = findDiv('POLE');
        if (poleDiv && poleDiv.dataJson) {
            try {
                const p = JSON.parse(poleDiv.dataJson);
                if (p.poleData && typeof p.poleData === 'object') {
                    poleData = { ...p.poleData };
                }
                mergeImg('A.1', p.A1ImageData);
                mergeImg('A.2', p.A2ImageData);
                mergeImg('A.3', p.A3PoleImageData);
                mergeImg('A.6', p.PaletloadImageData);
                if (p.PaletloadOuterBox || p.PaletloadLayers || p.PaletloadFg) {
                    poleData['A.6'] = {
                        ...(poleData['A.6'] || {}),
                        outerBox: poleData['A.6']?.outerBox || p.PaletloadOuterBox || '',
                        layers: poleData['A.6']?.layers || p.PaletloadLayers || '',
                        fg: poleData['A.6']?.fg || p.PaletloadFg || ''
                    };
                }
                const rawA7 = p.a7List || p.JacomexList || (p.a7Data ? [p.a7Data] : (p.A7Data ? [p.A7Data] : []));
                if (Array.isArray(rawA7)) {
                    a7List = rawA7.map(normalizeA7Item).filter(Boolean);
                }
            } catch { }
        }

        if (isLipEye && (!poleData['A.2'] || !poleData['A.2'].imageDataUrl) && poleData['A.3'] && poleData['A.3'].imageDataUrl) {
            // Legacy LipEye fallback: POLE previously saved Assembly under key A.3
            poleData['A.2'] = poleData['A.3'];
        }

        const mscDiv = findDiv('MSC ADM');
        if (mscDiv && mscDiv.dataJson) {
            try {
                const m = JSON.parse(mscDiv.dataJson);
                const mscPole = (m.poleData && typeof m.poleData === 'object')
                    ? m.poleData
                    : (m.savedPoleData && typeof m.savedPoleData === 'object' ? m.savedPoleData : {});
                if (mscPole['A.3_MSC']) {
                    poleData['A.3_MSC'] = mscPole['A.3_MSC'];
                } else if (isLipEye && mscPole['A.2']) {
                    // Legacy LipEye fallback: MSC previously saved Packing under key A.2
                    poleData['A.3_MSC'] = mscPole['A.2'];
                }
                mergeImg('A.3_MSC', m.A3MscImageData);
                if (isLipEye && (!poleData['A.3_MSC'] || !poleData['A.3_MSC'].imageDataUrl)) {
                    mergeImg('A.3_MSC', m.A2ImageData);
                }
            } catch { }
        }

        const secMap = [
            { key: 'A.1', divs: ['A.1. Appearance Filling'] },
            { key: 'A.2', divs: ['A.2. Appearance Assembly'] },
            { key: 'A.3', divs: isLipEye ? [] : ['A.3. Appearance Packing (POLE)'] },
            { key: 'A.3_MSC', divs: isLipEye ? ['A.3. Appearance Packing (MSC)', 'A.2. Appearance Packing'] : ['A.3. Appearance Packing (MSC)'] },
            { key: 'A.6', divs: ['A.6. Paletisasi'] }
        ];
        secMap.forEach(cfg => {
            const sd = cfg.divs.map(findDiv).find(Boolean);
            if (!sd) return;
            let sceneState = {};
            let note = '';
            try {
                if (sd.dataJson) {
                    sceneState = JSON.parse(sd.dataJson);
                    note = sceneState.note || '';
                }
            } catch { }
            if (sd.imageData) {
                const prev = poleData[cfg.key] || {};
                const safeImg = sanitizeImageSrc(sd.imageData);
                poleData[cfg.key] = {
                    ...prev,
                    imageDataUrl: prev.imageDataUrl || safeImg,
                    sceneState: (prev.sceneState && Object.keys(prev.sceneState).length > 0) ? prev.sceneState : sceneState,
                    note: prev.note || note,
                    outerBox: prev.outerBox || sceneState.outerBox || '',
                    layers: prev.layers || sceneState.layers || '',
                    fg: prev.fg || sceneState.fg || ''
                };
            }
        });

        if (a7List.length === 0) {
            const a7Div = findDiv('A.7. VACCUM / JACOMEX');
            if (a7Div && a7Div.dataJson) {
                try {
                    const a7Parsed = JSON.parse(a7Div.dataJson);
                    const arr = Array.isArray(a7Parsed) ? a7Parsed : (a7Parsed.data || []);
                    a7List = arr.map(normalizeA7Item).filter(Boolean);
                } catch { }
            }
        }

        // Check if this IM document already has saved/customized A.6 or A.7 data
        const hasSavedA6 = Boolean(
            poleData['A.6'] && (
                poleData['A.6'].imageDataUrl ||
                poleData['A.6'].outerBox ||
                poleData['A.6'].layers ||
                poleData['A.6'].fg ||
                (poleData['A.6'].sceneState && (
                    (poleData['A.6'].sceneState.images && poleData['A.6'].sceneState.images.length > 0) ||
                    (poleData['A.6'].sceneState.annotations && poleData['A.6'].sceneState.annotations.length > 0)
                ))
            )
        );
        const hasSavedA7 = Boolean(a7List && a7List.length > 0);

        if (matchedSpec) {
            if (matchedSpec.a6DataJson) {
                try {
                    const a6 = typeof matchedSpec.a6DataJson === 'string' ? JSON.parse(matchedSpec.a6DataJson) : matchedSpec.a6DataJson;
                    specA6Obj = a6;
                    // Only prefill from Master Spec Code if A.6 has not yet been saved/edited for this IM
                    if (!hasSavedA6) {
                        const outer = a6.outerBox || a6.paletloadOuterBox || '';
                        const layers = a6.layers || a6.paletloadLayers || '';
                        const fg = a6.fg || a6.paletloadFg || '';
                        const imgUrl = sanitizeImageSrc(a6.imageDataUrl || a6.paletloadImageData || '');
                        if (outer || layers || fg || imgUrl) {
                            poleData['A.6'] = {
                                imageDataUrl: imgUrl || null,
                                outerBox: outer,
                                layers: layers,
                                fg: fg,
                                sceneState: a6.sceneState || { images: [], annotations: [], outerBox: outer, layers: layers, fg: fg }
                            };
                        }
                    }
                } catch { }
            }
            if (matchedSpec.a7DataJson) {
                try {
                    const a7p = JSON.parse(matchedSpec.a7DataJson);
                    const items = Array.isArray(a7p) ? a7p : (a7p.data || []);
                    // Only prefill from Master Spec Code if A.7 has not yet been saved/edited for this IM
                    if (!hasSavedA7 && items.length > 0) {
                        a7List = items.map(normalizeA7Item).filter(Boolean);
                    }
                } catch { }
            }
        }

        const hasMultipleFla = flaCount > 1;
        const hasUpData = isUpConfirmed && upFormData.lines.length > 0;
        const isUpPrerequisiteMet = !hasMultipleFla || hasUpData;

        return {
            doc,
            divisionsList,
            matchedSpec,
            specA6Obj,
            upFormData,
            isUpConfirmed,
            hasMultipleFla,
            hasUpData,
            isUpPrerequisiteMet,
            qcFillingData,
            qcResult,
            flaCount,
            poleData,
            a7List,
            tmplLower,
            isLipEye,
            isBiphase,
            isDuo,
            isSachet
        };
    }

    function renderAppearanceBoxHtml(opts) {
        const {
            sectionKey,
            sectionTitle,
            secData,
            isPaletload,
            isEditable,
            isBlockedByUp,
            waitingUpText,
            addButtonText,
            onOpenFn,
            onDeleteFn,
            emptyReadonlyText
        } = opts || {};

        const sec = secData || {};
        const hasPaletValues = !!(isPaletload && (sec.outerBox || sec.layers || sec.fg));
        const safeImg = sanitizeImageSrc(sec.imageDataUrl || '');
        const hasContent = !!(safeImg || sec.note || (sec.sceneState && ((sec.sceneState.images && sec.sceneState.images.length) || (sec.sceneState.annotations && sec.sceneState.annotations.length))) || hasPaletValues);

        let paletBadgeHtml = '';
        if (!safeImg && isPaletload && hasPaletValues) {
            const ob = parseFloat(sec.outerBox) || 0;
            const lay = parseFloat(sec.layers) || 0;
            const fg = parseFloat(sec.fg) || 0;
            const pcsPerBox = (ob * lay > 0 && fg > 0) ? (Number.isInteger(fg / (ob * lay)) ? String(fg / (ob * lay)) : (fg / (ob * lay)).toFixed(1)) : '-';
            paletBadgeHtml = `
                <div class="position-absolute top-0 start-0 p-1 fw-bold" style="font-size: 9px; line-height: 1.25; color: #0F172A; z-index: 15; pointer-events: none; background: rgba(255,255,255,0.85);">
                    PALETLOAD : ${escapeHtml(sec.outerBox || '-')} OUTER x ${escapeHtml(sec.layers || '-')} LAYERS<br />
                    = ${escapeHtml(sec.fg || '-')} FG<br />
                    ( ${escapeHtml(pcsPerBox)} PCS/BOX )
                </div>`;
        }

        const safeKeyArg = escapeHtml(JSON.stringify(String(sectionKey || '')));
        const safeTitleArg = escapeHtml(JSON.stringify(String(sectionTitle || '')));

        let innerHtml = '';
        if (safeImg) {
            innerHtml = `<img src="${escapeHtml(safeImg)}" alt="${escapeHtml(sectionTitle || '')}" class="w-100 h-100" style="object-fit: contain; display: block;" />`;
        } else if (!hasContent) {
            if (isBlockedByUp) {
                const waitLabel = waitingUpText || 'Menunggu UP mengisi data';
                innerHtml = `
                    <div class="d-flex flex-column align-items-center justify-content-center w-100 h-100 p-2 text-center" style="background-color: #EAEFE3;">
                        <span class="px-2 py-1 border fw-semibold" style="font-size: 11px; background-color: #FEF3C7; color: #92400E; border-color: #FCD34D !important;">
                            <i class="bi bi-hourglass-split me-1"></i>${escapeHtml(waitLabel)}
                        </span>
                    </div>`;
            } else if (isEditable && onOpenFn) {
                const btnLabel = addButtonText || 'ADD DATA BY MSC ADM';
                innerHtml = `
                    <div class="w-100 h-100 d-flex align-items-center justify-content-center p-2">
                        <button type="button" class="btn-pole-add d-print-none d-inline-flex align-items-center gap-1"
                                onclick="${escapeHtml(onOpenFn)}(${safeKeyArg}, ${safeTitleArg})">
                            <i class="bi bi-plus-lg"></i><span>${escapeHtml(btnLabel)}</span>
                        </button>
                    </div>`;
            } else if (emptyReadonlyText) {
                innerHtml = `
                    <div class="w-100 h-100 d-flex align-items-center justify-content-center text-muted" style="font-size: 9px; font-style: italic;">
                        ${escapeHtml(emptyReadonlyText)}
                    </div>`;
            }
        }

        let actionsHtml = '';
        if (isEditable && !isBlockedByUp && hasContent && onOpenFn && onDeleteFn) {
            actionsHtml = `
                <div class="pole-section-actions d-print-none">
                    <button type="button" class="btn btn-sm text-white fw-bold px-2 py-0 d-inline-flex align-items-center gap-1"
                            style="background-color: #1E3A8A; font-size: 10px; border-radius: 0;"
                            onclick="${escapeHtml(onOpenFn)}(${safeKeyArg}, ${safeTitleArg})" title="Edit Section">
                        <i class="bi bi-pencil-square" style="font-size: 8px;"></i><span>EDIT</span>
                    </button>
                    <button type="button" class="btn btn-sm text-white fw-bold px-2 py-0 d-inline-flex align-items-center gap-1"
                            style="background-color: #DC2626; font-size: 10px; border-radius: 0;"
                            onclick="${escapeHtml(onDeleteFn)}(${safeKeyArg})" title="Hapus Section">
                        <i class="bi bi-trash3" style="font-size: 8px;"></i><span>DELETE</span>
                    </button>
                </div>`;
        }

        return `<div class="pole-section-box w-100 h-100 position-relative overflow-hidden" style="background-color: #EAEFE3;">${paletBadgeHtml}${innerHtml}${actionsHtml}</div>`;
    }

    function renderAppearanceSectionsHtml(opts) {
        const {
            poleData,
            isLipEye,
            editableKey,
            isBlockedByUp,
            waitingUpText,
            addButtonText,
            onOpenFn,
            onDeleteFn
        } = opts || {};
        const data = poleData || {};
        const mkBox = (key, title, emptyText) => {
            const isActiveTarget = editableKey === key;
            return renderAppearanceBoxHtml({
                sectionKey: key,
                sectionTitle: title,
                secData: data[key],
                isPaletload: false,
                isEditable: isActiveTarget && !isBlockedByUp,
                isBlockedByUp: isActiveTarget && !!isBlockedByUp,
                waitingUpText,
                addButtonText,
                onOpenFn,
                onDeleteFn,
                emptyReadonlyText: emptyText
            });
        };

        const hdrStyle = 'background-color: #FFB300; color: #1E3A8A; font-size: 9px; padding: 0 4px; height: 14px; flex-shrink: 0; line-height: 1; overflow: hidden;';
        const boxA1 = mkBox('A.1', 'A.1. Appearance Filling', '');

        if (isLipEye) {
            const boxA2 = mkBox('A.2', 'A.2. Appearance Assembly', '');
            const boxA3 = mkBox('A.3_MSC', 'A.3. Appearance Packing', '');
            return `
                <div class="d-flex flex-column" style="flex: 1 1 0%; min-height: 0;">
                    <div class="fw-bold border-bottom border-dark d-flex align-items-center" style="${hdrStyle}">A.1. Appearance Filling</div>
                    <div style="flex: 1 1 0%; min-height: 100px; overflow: hidden;">${boxA1}</div>
                </div>
                <div class="d-flex flex-row border-top border-dark position-relative" style="flex: 1 1 0%; min-height: 0; z-index: 10;">
                    <div class="d-flex flex-column border-end border-dark" style="flex: 1 1 0%; min-width: 0; min-height: 0;">
                        <div class="fw-bold border-bottom border-dark d-flex align-items-center justify-content-center text-center" style="${hdrStyle}">A.2. Appearance Assembly</div>
                        <div style="flex: 1 1 0%; min-height: 0; overflow: hidden;">${boxA2}</div>
                    </div>
                    <div class="d-flex flex-column" style="flex: 1 1 0%; min-width: 0; min-height: 0;">
                        <div class="fw-bold border-bottom border-dark d-flex align-items-center justify-content-center text-center" style="${hdrStyle}">A.3. Appearance Packing</div>
                        <div style="flex: 1 1 0%; min-height: 0; overflow: hidden;">${boxA3}</div>
                    </div>
                </div>`;
        }

        const boxA2 = mkBox('A.2', 'A.2. Appearance Assembly', '');
        const boxA3Msc = mkBox('A.3_MSC', 'A.3. Appearance Packing (MSC)', '');
        const boxA3Pole = mkBox('A.3', 'A.3. Appearance Packing (POLE)', '');

        return `
            <div class="d-flex flex-column" style="flex: 1 1 0%; min-height: 120px;">
                <div class="fw-bold border-bottom border-dark d-flex align-items-center" style="${hdrStyle}">A.1. Appearance Filling</div>
                <div style="flex: 1 1 0%; min-height: 0; overflow: hidden;">${boxA1}</div>
            </div>
            <div class="d-flex flex-column border-top border-dark" style="flex: 1 1 0%; min-height: 120px;">
                <div class="fw-bold border-bottom border-dark d-flex align-items-center" style="${hdrStyle}">A.2. Appearance Assembly</div>
                <div style="flex: 1 1 0%; min-height: 0; overflow: hidden;">${boxA2}</div>
            </div>
            <div class="d-flex flex-column border-top border-dark" style="flex: 1 1 0%; min-height: 120px;">
                <div class="fw-bold border-bottom border-dark d-flex align-items-center" style="${hdrStyle}">A.3. Appearance Packing</div>
                <div class="d-flex flex-row" style="flex: 1 1 0%; min-height: 0;">
                    <div style="flex: 1 1 0%; min-width: 0; min-height: 0; overflow: hidden;">${boxA3Msc}</div>
                    <div style="flex: 1 1 0%; min-width: 0; min-height: 0; overflow: hidden;">${boxA3Pole}</div>
                </div>
            </div>`;
    }

    function renderReadonlyA7BoxHtml(a7List, emptyText) {
        if (!Array.isArray(a7List) || a7List.length === 0) {
            if (emptyText) {
                return `<div class="w-100 h-100 d-flex align-items-center justify-content-center text-muted" style="background-color: #EAEFE3; font-size: 9px; font-style: italic;">${escapeHtml(emptyText)}</div>`;
            }
            return '<div class="w-100 h-100" style="background-color: #EAEFE3;"></div>';
        }
        const itemsHtml = a7List.map(item => `
            <div class="fw-bold text-black lh-1" style="font-size: 11px; white-space: pre-wrap;">${escapeHtml(getA7DisplayText(item))}</div>`
        ).join('');
        return `<div class="w-100 h-100 overflow-auto d-flex flex-column justify-content-center px-3 py-1 gap-1" style="background-color: #EAEFE3;">${itemsHtml}</div>`;
    }

    window.ImSheetShared = {
        escapeHtml,
        sanitizeImageSrc,
        parseFlaParts,
        getFlaCount,
        renderMultilineFla,
        formatNumVal,
        calculateSachetLimits,
        calculateNormalLimits,
        computeQcResult,
        renderReadonlyQcSection,
        normalizeA7Item,
        getA7DisplayText,
        renderOtherDivisions,
        reconstructSheetState,
        renderAppearanceBoxHtml,
        renderAppearanceSectionsHtml,
        renderReadonlyA7BoxHtml,
        getDocumentPdfFileName
    };
})(window);

