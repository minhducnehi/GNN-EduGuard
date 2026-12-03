(function () {
    const dialog = document.querySelector('#advisorDialog');
    if (!dialog) return;

    const openBtn = document.querySelector('#advisorOpen');
    const closeBtn = document.querySelector('#advisorClose');
    const clearBtn = document.querySelector('#advisorClear');
    const chatForm = document.querySelector('#advisorForm');
    const questionInput = document.querySelector('#advisorInput');
    const chatBody = document.querySelector('#advisorBody');
    const chatLog = document.querySelector('#advisorLog');

    let waiting = false;
    const chatHistory = [];

    const SOURCE_LABELS = {
        'quy-che/quy_dinh_diem_danh_9_buoi.md': 'Quy định Điểm danh 9 Buổi',
        'quy-che/quy_che_canh_bao_hoc_vu.md': 'Quy chế Cảnh báo Học vụ',
        'huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co.md': 'Kịch bản Tư vấn Sinh viên Nguy cơ',
        'gnn-ai/mo_hinh_gnn_eduguard.md': 'Tài liệu Mô hình GNN EduGuard',
        'mon-hoc/cau_truc_mon_hoc_va_concept.md': 'Cấu trúc Môn học & Khái niệm'
    };

    function humanizeSource(src) {
        const clean = String(src || '').replace(/\\/g, '/').trim();
        if (SOURCE_LABELS[clean]) return SOURCE_LABELS[clean];
        const base = clean.split('/').pop().replace(/\.md$/i, '').replace(/[_-]+/g, ' ');
        return base ? base.charAt(0).toUpperCase() + base.slice(1) : clean;
    }

    function nowTime() {
        return new Date().toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' });
    }

    function escapeHtml(raw) {
        const div = document.createElement('div');
        div.textContent = raw;
        return div.innerHTML;
    }

    function preventOrphanUnits(text) {
        // Keep numbers glued to Vietnamese units (e.g., "8/9 buổi", "45 tiết", "2 tuần") so they never split across lines
        return (text || '').replace(/(\d+(?:[\/.,]\d+)?%?)\s+(buổi|tiết|bài|tuần|ngày|lần|sinh viên)\b/gi, '$1\u00A0$2');
    }

    function detectTone(label) {
        const l = (label || '').toLowerCase();
        if (l.includes('cấm thi') || l.includes('nguy cơ cao') || l.includes('nguy cơ 9') || l.includes('nguy cơ 8') || l.includes('nguy cơ 7') || l.includes('thiếu 4') || l.includes('thiếu 3')) {
            return 'danger';
        }
        if (l.includes('nguy cơ vừa') || l.includes('cảnh báo') || l.includes('thiếu')) {
            return 'warning';
        }
        if (l.includes('đủ điều kiện') || l.includes('an toàn') || l.includes('đạt')) {
            return 'success';
        }
        return 'info';
    }

    function formatInline(raw) {
        let safe = escapeHtml(preventOrphanUnits(raw || ''));
        safe = safe.replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>');
        safe = safe.replace(/`([^`]+)`/g, '<span class="eg-inline-formula">$1</span>');
        safe = safe.replace(/\*(.+?)\*/g, '<em>$1</em>');
        safe = safe.replace(/\[([^\]]+)\]/g, (_, label) => {
            const tone = detectTone(label);
            return `<span class="eg-md-badge eg-md-badge-${tone}">${label}</span>`;
        });
        return safe;
    }

    function formatStructuredBlocks(text) {
        const raw = (text || '').replace(/\r\n/g, '\n').trim();
        if (!raw) return '';

        const rawLines = raw.split('\n');
        const blocks = [];
        let currentBulletGroup = null;

        for (let i = 0; i < rawLines.length; i++) {
            const line = rawLines[i];
            const trimmed = line.trim();
            if (!trimmed) continue;

            // Standalone class KPI summary line: "Tổng số: 7 sinh viên (Nguy cơ cao: 3, Nguy cơ vừa: 2, An toàn: 2)."
            const summaryMatch = trimmed.match(/^(?:\*\*[^*]+\*\*\s*)?Tổng số:\s*(\d+)\s*sinh viên\s*\(Nguy cơ cao:\s*(\d+),\s*Nguy cơ vừa:\s*(\d+),\s*An toàn:\s*(\d+)\)\.?$/i);
            if (summaryMatch) {
                currentBulletGroup = null;
                blocks.push({
                    type: 'kpi',
                    total: summaryMatch[1],
                    high: summaryMatch[2],
                    mod: summaryMatch[3],
                    safe: summaryMatch[4]
                });
                continue;
            }

            // Standalone formula line wrapped in backticks: `...`
            const formulaLineMatch = trimmed.match(/^`([^`]+)`\.?$/);
            if (formulaLineMatch) {
                currentBulletGroup = null;
                blocks.push({ type: 'formula', text: formulaLineMatch[1] });
                continue;
            }

            const bulletMatch = trimmed.match(/^(?:[•\-*]|(\d+)\.)\s+(.+)$/);
            const isIndentedContinuation = /^\s{2,}\S/.test(line) && currentBulletGroup && currentBulletGroup.items.length > 0;

            if (bulletMatch) {
                if (!currentBulletGroup) {
                    currentBulletGroup = { type: 'list', items: [] };
                    blocks.push(currentBulletGroup);
                }
                currentBulletGroup.items.push({
                    head: bulletMatch[2],
                    sublines: []
                });
            } else if (isIndentedContinuation) {
                currentBulletGroup.items[currentBulletGroup.items.length - 1].sublines.push(trimmed);
            } else {
                currentBulletGroup = null;
                blocks.push({ type: 'p', text: trimmed });
            }
        }

        return blocks.map((b, idx) => {
            if (b.type === 'kpi') {
                return `
                    <div class="eg-kpi-strip">
                        <div class="eg-kpi-strip-title">
                            <span>Phạm vi lớp phụ trách</span>
                            <strong>${escapeHtml(b.total)}\u00A0sinh\u00A0viên</strong>
                        </div>
                        <div class="eg-kpi-strip-pills">
                            <span class="eg-meta-chip eg-meta-chip-danger">Nguy cơ cao: ${escapeHtml(b.high)}</span>
                            <span class="eg-meta-chip eg-meta-chip-warn">Nguy cơ vừa: ${escapeHtml(b.mod)}</span>
                            <span class="eg-meta-chip eg-meta-chip-safe">An toàn: ${escapeHtml(b.safe)}</span>
                        </div>
                    </div>
                `;
            }

            if (b.type === 'formula') {
                return `
                    <div class="eg-formula-card">
                        <i class="ph-duotone ph-calculator"></i>
                        <span>${escapeHtml(preventOrphanUnits(b.text))}</span>
                    </div>
                `;
            }

            if (b.type === 'p') {
                const isLeadHeading = idx === 0 && b.text.startsWith('**') && blocks.length > 1;
                return `<div class="${isLeadHeading ? 'eg-md-lead' : 'eg-md-p'}">${formatInline(b.text)}</div>`;
            }

            // Case 1: Student Mini-Cards (bullet items with indented metric sublines)
            const hasSublines = b.items.some(it => it.sublines.length > 0);
            if (hasSublines) {
                const cards = b.items.map(it => {
                    const metaChips = it.sublines
                        .join(' · ')
                        .split('·')
                        .map(s => s.trim())
                        .filter(Boolean)
                        .map(chip => {
                            const cl = chip.toLowerCase();
                            let cls = 'eg-meta-chip';
                            if (cl.startsWith('nguy cơ cao')) cls += ' eg-meta-chip-danger';
                            else if (cl.startsWith('nguy cơ vừa')) cls += ' eg-meta-chip-warn';
                            else if (cl.startsWith('an toàn')) cls += ' eg-meta-chip-safe';
                            return `<span class="${cls}">${escapeHtml(preventOrphanUnits(chip))}</span>`;
                        })
                        .join('');

                    return `
                        <div class="eg-student-mini-card">
                            <div class="eg-student-mini-top">${formatInline(it.head)}</div>
                            <div class="eg-student-mini-meta">${metaChips}</div>
                        </div>
                    `;
                }).join('');
                return `<div class="eg-student-mini-list">${cards}</div>`;
            }

            // Case 2: Structured Key-Value Rule Cards (when bullets follow "**Label**: Value")
            const kvParsed = b.items.map(it => {
                const m = it.head.match(/^\*\*(.+?)\*\*:\s*(.+)$/);
                return m ? { key: m[1], val: m[2] } : null;
            });

            if (kvParsed.every(Boolean)) {
                const rows = kvParsed.map(kv => {
                    const tone = detectTone(kv.key);
                    const tagMatch = kv.key.match(/^(.+?)\s*\[([^\]]+)\]$/);
                    const keyHtml = tagMatch
                        ? `<span>${escapeHtml(preventOrphanUnits(tagMatch[1].trim()))}</span><span class="eg-md-badge eg-md-badge-${tone}">${escapeHtml(tagMatch[2])}</span>`
                        : `<span>${escapeHtml(preventOrphanUnits(kv.key))}</span>`;
                    return `
                        <div class="eg-kv-row eg-kv-row-${tone}">
                            <div class="eg-kv-key">${keyHtml}</div>
                            <div class="eg-kv-val">${formatInline(kv.val)}</div>
                        </div>
                    `;
                }).join('');
                return `<div class="eg-kv-list">${rows}</div>`;
            }

            // Case 3: Standard spaced bullet list
            const lis = b.items.map(it => `<li>${formatInline(it.head)}</li>`).join('');
            return `<ul class="eg-md-list">${lis}</ul>`;
        }).join('');
    }

    function scrollToBottom() {
        requestAnimationFrame(() => {
            chatBody.scrollTo({ top: chatBody.scrollHeight, behavior: 'smooth' });
        });
    }

    function appendWelcomeMessage() {
        chatLog.innerHTML = '';
        const isStudent = dialog.dataset.role === 'Student';
        const hasProfile = Boolean(dialog.dataset.student);
        const welcomeText = isStudent
            ? '**Xin chào! Mình là Cố vấn Học tập AI**\n• Hỏi nhanh tỷ lệ chuyên cần và số bài tập đã làm.\n• Xem gợi ý việc cần ưu tiên cải thiện trong tuần này.'
            : hasProfile
                ? '**Đã nạp ngữ cảnh hồ sơ đang xem**\n• Bấm gợi ý phía trên để lập kế hoạch can thiệp 3 bước.\n• Hoặc hỏi trực tiếp về điểm danh, bài tập và ngưỡng cấm thi.'
                : '**Xin chào! Cố vấn Học tập AI đã sẵn sàng**\n• Tra cứu danh sách sinh viên nguy cơ cao hoặc thiếu bài tập.\n• Giải đáp quy định chuyên cần 9 buổi (45 tiết) & 3 mức cảnh báo.';
        renderAdvisorMessage(welcomeText, [], false);
    }

    function renderUserMessage(text) {
        const row = document.createElement('div');
        row.className = 'eg-msg-row eg-msg-row-user';
        row.innerHTML = `
            <div class="eg-bubble eg-bubble-user">
                <div class="eg-bubble-user-text">${escapeHtml(text)}</div>
                <span class="eg-bubble-time">Bạn · ${nowTime()}</span>
            </div>
        `;
        chatLog.appendChild(row);
        scrollToBottom();
    }

    function renderTypingIndicator() {
        const row = document.createElement('div');
        row.className = 'eg-msg-row eg-msg-row-advisor';
        row.innerHTML = `
            <div class="eg-msg-avatar" aria-hidden="true"><i class="ph-fill ph-sparkle"></i></div>
            <div class="eg-bubble eg-bubble-advisor eg-bubble-typing">
                <div class="eg-typing-dots" aria-hidden="true">
                    <span></span><span></span><span></span>
                </div>
                <span class="eg-typing-text">Đang tổng hợp dữ liệu...</span>
            </div>
        `;
        chatLog.appendChild(row);
        scrollToBottom();
        return row;
    }

    function renderAdvisorMessage(text, sources, isError, retryCallback) {
        const row = document.createElement('div');
        row.className = 'eg-msg-row eg-msg-row-advisor';

        const sourceBadges = Array.isArray(sources) && sources.length > 0
            ? `<div class="eg-bubble-sources">
                   <i class="ph-duotone ph-book-bookmark"></i>
                   <span>Tham chiếu:</span>
                   ${sources.map(s => `<span class="eg-source-chip">${escapeHtml(humanizeSource(s))}</span>`).join('')}
               </div>`
            : '';

        row.innerHTML = `
            <div class="eg-msg-avatar ${isError ? 'eg-msg-avatar-error' : ''}" aria-hidden="true">
                <i class="${isError ? 'ph-fill ph-warning' : 'ph-duotone ph-robot'}"></i>
            </div>
            <div class="eg-bubble ${isError ? 'eg-bubble-error' : 'eg-bubble-advisor'}">
                <div class="eg-bubble-sender">Cố vấn AI · ${nowTime()}</div>
                <div class="eg-bubble-content">${formatStructuredBlocks(text)}</div>
                ${sourceBadges}
            </div>
        `;

        if (isError && typeof retryCallback === 'function') {
            const retryBtn = document.createElement('button');
            retryBtn.type = 'button';
            retryBtn.className = 'eg-retry-btn';
            retryBtn.innerHTML = '<i class="ph-bold ph-arrows-clockwise"></i> Gửi lại câu hỏi';
            retryBtn.onclick = () => {
                row.remove();
                retryCallback();
            };
            row.querySelector('.eg-bubble').appendChild(retryBtn);
        }

        chatLog.appendChild(row);
        scrollToBottom();
    }

    function setControlsDisabled(disabled) {
        waiting = disabled;
        dialog.querySelectorAll('.eg-questions button, #advisorSubmit').forEach(btn => {
            btn.disabled = disabled;
        });
    }

    async function ask(question, plan = false, skipUserEcho = false) {
        const trimmed = (question || '').trim();
        if (!trimmed || waiting) return;

        setControlsDisabled(true);
        if (!skipUserEcho) {
            renderUserMessage(trimmed);
        }
        const typingRow = renderTypingIndicator();

        try {
            const studentIdNum = Number(dialog.dataset.student) || null;
            const endpoint = plan && studentIdNum
                ? '/api/predictionsapi/consult/' + studentIdNum
                : '/api/predictionsapi/chat';

            const options = { method: 'POST', credentials: 'same-origin', headers: { 'RequestVerificationToken': document.querySelector('meta[name="csrf-token"]').content } };
            if (!plan) {
                options.headers['Content-Type'] = 'application/json';
                options.body = JSON.stringify({
                    message: trimmed,
                    studentId: studentIdNum,
                    history: chatHistory.slice(-6).map(turn => ({
                        role: turn.role,
                        content: turn.content.slice(0, 800)
                    }))
                });
            }

            const response = await fetch(endpoint, options);
            if (!response.ok) {
                let serverErr = '';
                try {
                    const errJson = await response.json();
                    serverErr = errJson.error || errJson.message || '';
                } catch { /* ignore */ }
                throw new Error(serverErr || `HTTP ${response.status}`);
            }

            const data = await response.json();
            const reply = plan ? data.agent_consultation?.analysis_and_plan : data.reply;
            if (typeof reply !== 'string' || !reply.trim()) {
                throw new Error('Phản hồi rỗng từ dịch vụ AI.');
            }
            const sources = plan
                ? (data.agent_consultation?.retrieved_sources || [])
                : (data.sources || []);

            typingRow.remove();
            renderAdvisorMessage(reply.trim(), sources, false);

            chatHistory.push({ role: 'user', content: trimmed });
            chatHistory.push({ role: 'assistant', content: reply.trim() });
        } catch (err) {
            typingRow.remove();
            const detail = err instanceof Error && err.message ? ` (${err.message})` : '';
            renderAdvisorMessage(
                `Chưa nhận được phản hồi từ dịch vụ AI${detail}. Bạn có thể bấm nút bên dưới để thử gửi lại ngay.`,
                [],
                true,
                () => ask(trimmed, plan, true)
            );
        } finally {
            setControlsDisabled(false);
            questionInput.focus();
        }
    }

    openBtn.onclick = () => {
        dialog.showModal();
        if (!chatLog.children.length) {
            appendWelcomeMessage();
        }
        setTimeout(() => questionInput.focus(), 60);
    };

    closeBtn.onclick = () => dialog.close();

    dialog.addEventListener('click', (e) => {
        if (e.target === dialog) {
            dialog.close();
        }
    });

    clearBtn.onclick = () => {
        chatHistory.length = 0;
        appendWelcomeMessage();
        questionInput.focus();
    };

    chatForm.onsubmit = (event) => {
        event.preventDefault();
        const question = questionInput.value.trim();
        if (question && !waiting) {
            questionInput.value = '';
            ask(question, false);
        }
    };

    dialog.querySelectorAll('.eg-questions button').forEach(button => {
        button.onclick = () => ask(button.textContent.trim(), button.dataset.route === 'plan');
    });

    appendWelcomeMessage();
})();
