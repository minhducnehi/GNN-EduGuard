/**
 * GNN-EduGuard Real-Time Counterfactual ("What-If") Simulator
 * Calls POST /api/predictionsapi/what-if/{id} with 180ms debounce without mutating real student records.
 */
(function () {
    'use strict';

    function formatSessions(val) {
        const num = Number(val);
        return Math.abs(num - Math.round(num)) < 1e-6 ? String(Math.round(num)) : num.toFixed(1);
    }

    function levelBadgeInfo(level) {
        if (level === 'High' || level === 'HighRisk') {
            return { text: 'Nguy cơ cao', cls: 'bg-danger-subtle text-danger border-danger-subtle' };
        }
        if (level === 'Medium' || level === 'Moderate') {
            return { text: 'Nguy cơ vừa', cls: 'bg-warning-subtle text-warning-emphasis border-warning-subtle' };
        }
        return { text: 'An toàn', cls: 'bg-success-subtle text-success border-success-subtle' };
    }

    window.initEduGuardWhatIf = function (cfg) {
        const root = document.getElementById(cfg.rootId);
        if (!root) return;

        const attSlider = document.getElementById('wiAttendedSlider');
        const scoreSlider = document.getElementById('wiScoreSlider');
        const subSlider = document.getElementById('wiSubmissionSlider');
        const lateSlider = document.getElementById('wiLateSlider');

        const attLabel = document.getElementById('wiAttendedValue');
        const attRuleBadge = document.getElementById('wiAttendanceRuleBadge');
        const scoreLabel = document.getElementById('wiScoreValue');
        const subLabel = document.getElementById('wiSubmissionValue');
        const lateLabel = document.getElementById('wiLateValue');

        const simPctEl = document.getElementById('wiSimulatedPercent');
        const simLevelBadge = document.getElementById('wiSimulatedLevelBadge');
        const deltaBadge = document.getElementById('wiDeltaBadge');
        const simBar = document.getElementById('wiSimulatedProgressBar');
        const guidanceList = document.getElementById('wiGuidanceList');

        const initial = {
            attended: Number(cfg.initialAttended),
            total: Number(cfg.targetTotalSessions || 9),
            score10: Number(cfg.initialScore10),
            subPct: Number(cfg.initialSubmissionPct),
            latePct: Number(cfg.initialLatePct),
            baseRisk: Number(cfg.currentRisk)
        };

        let debounceTimer = null;
        let activeAbort = null;

        function updateSliderLabels() {
            const att = Number(attSlider.value);
            const tot = initial.total;
            const attPct = Math.round((att / Math.max(1, tot)) * 100);
            const absent = Math.max(0, tot - att);
            attLabel.textContent = `${formatSessions(att)}/${tot} buổi (${attPct}%)`;

            if (absent >= 2.0 || att / Math.max(1, tot) < 0.8) {
                attRuleBadge.className = 'badge bg-danger-subtle text-danger border border-danger-subtle';
                attRuleBadge.textContent = `Mất ${formatSessions(absent)} buổi (< 80% · Cảnh báo cấm thi)`;
            } else {
                attRuleBadge.className = 'badge bg-success-subtle text-success border border-success-subtle';
                attRuleBadge.textContent = `Đủ điều kiện dự thi (≥ 80%)`;
            }

            scoreLabel.textContent = `${Number(scoreSlider.value).toFixed(1)}/10`;
            subLabel.textContent = `${Math.round(Number(subSlider.value))}%`;
            lateLabel.textContent = `${Math.round(Number(lateSlider.value))}%`;
        }

        function renderResult(data) {
            const simRisk = Number(data.simulated_risk ?? data.simulatedRisk ?? initial.baseRisk);
            const curRisk = Number(data.current_risk ?? data.currentRisk ?? initial.baseRisk);
            const simPct = (simRisk * 100).toFixed(1);
            const diffPct = ((simRisk - curRisk) * 100);

            simPctEl.textContent = `${simPct}%`;
            const lvl = levelBadgeInfo(data.simulated_level || data.simulatedLevel);
            simLevelBadge.className = `badge border ${lvl.cls}`;
            simLevelBadge.textContent = lvl.text;

            if (simBar) {
                simBar.style.width = `${Math.min(100, Math.max(2, Math.round(simRisk * 100)))}%`;
                simBar.className = 'progress-bar ' + (simRisk >= 0.70 ? 'bg-danger' : (simRisk >= 0.40 ? 'bg-warning' : 'bg-success'));
            }

            if (Math.abs(diffPct) < 0.15) {
                deltaBadge.className = 'badge bg-secondary-subtle text-secondary border';
                deltaBadge.textContent = 'Giữ nguyên hiện trạng (0.0%)';
            } else if (diffPct < 0) {
                deltaBadge.className = 'badge bg-success-subtle text-success border border-success-subtle';
                deltaBadge.innerHTML = `&darr; Giảm ${Math.abs(diffPct).toFixed(1)}% nguy cơ`;
            } else {
                deltaBadge.className = 'badge bg-danger-subtle text-danger border border-danger-subtle';
                deltaBadge.innerHTML = `&uarr; Tăng +${diffPct.toFixed(1)}% nguy cơ`;
            }

            const items = data.guidance || [];
            if (guidanceList && Array.isArray(items) && items.length > 0) {
                guidanceList.innerHTML = items.map(line => `<li class="py-1">${escapeHtml(line)}</li>`).join('');
            }
        }

        function escapeHtml(s) {
            return String(s)
                .replace(/&/g, '&amp;')
                .replace(/</g, '&lt;')
                .replace(/>/g, '&gt;')
                .replace(/"/g, '&quot;');
        }

        async function runSimulation() {
            if (activeAbort) activeAbort.abort();
            activeAbort = new AbortController();

            const payload = {
                attendedSessions: Number(attSlider.value),
                totalSessions: initial.total,
                assignmentScore10: Number(scoreSlider.value),
                submissionRate: Number(subSlider.value) / 100.0,
                lateSubmissionRate: Number(lateSlider.value) / 100.0
            };

            try {
                const resp = await fetch(`/api/predictionsapi/what-if/${cfg.studentId}`, {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': document.querySelector('meta[name="csrf-token"]').content },
                    body: JSON.stringify(payload),
                    signal: activeAbort.signal
                });
                if (!resp.ok) return;
                const json = await resp.json();
                renderResult(json);
            } catch (err) {
                if (err && err.name === 'AbortError') return;
            }
        }

        function scheduleSimulation() {
            updateSliderLabels();
            clearTimeout(debounceTimer);
            debounceTimer = setTimeout(runSimulation, 180);
        }

        [attSlider, scoreSlider, subSlider, lateSlider].forEach(sl => {
            if (sl) sl.addEventListener('input', scheduleSimulation);
        });

        // Preset buttons
        const btnOptimal = document.getElementById('wiPresetOptimal');
        if (btnOptimal) {
            btnOptimal.addEventListener('click', () => {
                attSlider.value = String(cfg.maxRealisticAttended);
                scoreSlider.value = String(Math.max(7.5, initial.score10));
                subSlider.value = '100';
                lateSlider.value = String(Math.min(10, initial.latePct));
                scheduleSimulation();
            });
        }

        const btnMax = document.getElementById('wiPresetFullRecovery');
        if (btnMax) {
            btnMax.addEventListener('click', () => {
                attSlider.value = String(Math.max(8.0, Number(attSlider.max)));
                scoreSlider.value = String(Math.max(8.5, initial.score10));
                subSlider.value = '100';
                lateSlider.value = '0';
                scheduleSimulation();
            });
        }

        const btnReset = document.getElementById('wiPresetReset');
        if (btnReset) {
            btnReset.addEventListener('click', () => {
                attSlider.value = String(initial.attended);
                scoreSlider.value = String(initial.score10);
                subSlider.value = String(initial.subPct);
                lateSlider.value = String(initial.latePct);
                scheduleSimulation();
            });
        }

        updateSliderLabels();
    };
})();
