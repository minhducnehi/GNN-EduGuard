/**
 * GNN-EduGuard Interactive Heterogeneous Ego-Graph Visualizer
 * Zero-dependency SVG Engine supporting:
 * - Concentric / Hierarchical Semantic Layout (Ring 0: Student, Ring 1: Course/Attendance/GPA/Assignment, Ring 2: Concept/Peer)
 * - Node Drag & Drop, Wheel Zoom, Canvas Pan, Fit-to-View & PNG Export
 * - Interactive Edge & Node Message-Passing Highlighting + Detail Inspector
 * - Filter Modes (All, Risk Signals Only, Attendance & GPA, Assignments & Concepts)
 * - Automatic Dark / Light Mode adaptation
 */
(function () {
    'use strict';

    const TYPE_META = {
        student: { label: 'Sinh viên', icon: 'SV', radius: 30, baseColor: '#2563EB' },
        course: { label: 'Lớp học phần', icon: 'HP', radius: 22, baseColor: '#4F46E5' },
        attendance: { label: 'Chuyên cần', icon: 'CC', radius: 23, baseColor: '#0EA5E9' },
        gpa: { label: 'Nền tảng GPA', icon: 'GPA', radius: 22, baseColor: '#7C3AED' },
        assignment: { label: 'Kiểm tra / BT', icon: 'BT', radius: 21, baseColor: '#0284C7' },
        concept: { label: 'Khái niệm (2-hop)', icon: 'KN', radius: 20, baseColor: '#0D9488' },
        peer: { label: 'Đồng môn', icon: 'ĐM', radius: 19, baseColor: '#64748B' }
    };

    const STATUS_COLORS = {
        danger: { fill: '#FEE2E2', stroke: '#DC2626', text: '#991B1B', darkFill: '#451A1A', darkStroke: '#F87171', darkText: '#FECACA', badge: 'Tín hiệu Rủi ro Cao' },
        warning: { fill: '#FEF3C7', stroke: '#D97706', text: '#92400E', darkFill: '#42280E', darkStroke: '#FBBF24', darkText: '#FDE68A', badge: 'Cần lưu ý' },
        safe: { fill: '#DCFCE7', stroke: '#16A34A', text: '#166534', darkFill: '#143824', darkStroke: '#4ADE80', darkText: '#BBF7D0', badge: 'Ổn định / Tích cực' },
        neutral: { fill: '#E0E7FF', stroke: '#4F46E5', text: '#3730A3', darkFill: '#1E2448', darkStroke: '#818CF8', darkText: '#E0E7FF', badge: 'Ngữ cảnh Cấu trúc' }
    };

    function createSvgEl(tag, attrs) {
        const el = document.createElementNS('http://www.w3.org/2000/svg', tag);
        if (attrs) {
            for (const [k, v] of Object.entries(attrs)) {
                el.setAttribute(k, String(v));
            }
        }
        return el;
    }

    function isDarkMode() {
        return document.documentElement.getAttribute('data-bs-theme') === 'dark';
    }

    function getPalette(status) {
        const s = STATUS_COLORS[status] || STATUS_COLORS.neutral;
        const dark = isDarkMode();
        return {
            fill: dark ? s.darkFill : s.fill,
            stroke: dark ? s.darkStroke : s.stroke,
            text: dark ? s.darkText : s.text,
            badge: s.badge
        };
    }

    window.initEduGuardEgoGraph = function (options) {
        const container = document.getElementById(options.containerId);
        const inspector = document.getElementById(options.inspectorId);
        const graph = options.data;
        if (!container || !graph || !Array.isArray(graph.nodes) || graph.nodes.length === 0) return;

        const width = 820;
        const height = 460;
        const cx = width / 2;
        const cy = height / 2;
        const centerNodeId = graph.centerNodeId || graph.center_node_id || graph.nodes[0].id;

        // Normalize both C# camelCase (nodeType) and Python snake_case (node_type)
        const nodes = graph.nodes.map(n => ({
            ...n,
            node_type: n.nodeType || n.node_type || 'concept',
            x: cx,
            y: cy,
            visible: true
        }));
        const edges = (graph.edges || []).map(e => ({ ...e, visible: true }));
        const nodeMap = new Map(nodes.map(n => [n.id, n]));

        function computeInitialPositions() {
            const ring1 = nodes.filter(n => n.ring === 1);
            const ring2 = nodes.filter(n => n.ring === 2);

            nodes.forEach(n => {
                if (n.ring === 0) {
                    n.x = cx;
                    n.y = cy;
                }
            });

            const r1RadiusX = 185;
            const r1RadiusY = 128;
            ring1.forEach((n, idx) => {
                const angle = -Math.PI / 2 + (idx * 2 * Math.PI) / Math.max(1, ring1.length);
                n.x = cx + r1RadiusX * Math.cos(angle);
                n.y = cy + r1RadiusY * Math.sin(angle);
                n._angle = angle;
            });

            const r2RadiusX = 330;
            const r2RadiusY = 185;
            ring2.forEach((n, idx) => {
                // Anchor near parent ring-1 node if connected
                const parentEdge = edges.find(e =>
                    (e.target === n.id && nodeMap.get(e.source)?.ring === 1) ||
                    (e.source === n.id && nodeMap.get(e.target)?.ring === 1)
                );
                let angle;
                if (parentEdge) {
                    const pNode = nodeMap.get(parentEdge.source === n.id ? parentEdge.target : parentEdge.source);
                    const siblings = ring2.filter(sib => edges.some(ed =>
                        (ed.source === pNode.id && ed.target === sib.id) ||
                        (ed.target === pNode.id && ed.source === sib.id)
                    ));
                    const sibIdx = Math.max(0, siblings.indexOf(n));
                    const spread = (sibIdx - (siblings.length - 1) / 2) * 0.34;
                    angle = (pNode._angle ?? 0) + spread;
                } else {
                    angle = -Math.PI / 3 + (idx * 2 * Math.PI) / Math.max(1, ring2.length);
                }
                n.x = Math.max(68, Math.min(width - 68, cx + r2RadiusX * Math.cos(angle)));
                n.y = Math.max(46, Math.min(height - 52, cy + r2RadiusY * Math.sin(angle)));
            });
        }

        computeInitialPositions();

        // Build SVG root
        container.innerHTML = '';
        const svg = createSvgEl('svg', {
            viewBox: `0 0 ${width} ${height}`,
            width: '100%',
            height: '100%',
            role: 'img',
            'aria-label': 'Đồ thị tương tác học tập cá nhân GNN Ego-Graph',
            style: 'user-select:none; touch-action:none; cursor:grab; display:block;'
        });

        // Defs for subtle glow & arrowheads
        const defs = createSvgEl('defs');
        ['danger', 'warning', 'safe', 'neutral'].forEach(st => {
            const marker = createSvgEl('marker', {
                id: `eg-arrow-${st}`,
                viewBox: '0 0 10 10',
                refX: '9',
                refY: '5',
                markerWidth: '5.5',
                markerHeight: '5.5',
                orient: 'auto-start-reverse'
            });
            marker.appendChild(createSvgEl('path', {
                d: 'M 0 1.5 L 9 5 L 0 8.5 z',
                fill: getPalette(st).stroke
            }));
            defs.appendChild(marker);
        });
        svg.appendChild(defs);

        const viewport = createSvgEl('g', { class: 'eg-graph-viewport' });
        const guideLayer = createSvgEl('g', { class: 'eg-guide-rings' });
        const edgeLayer = createSvgEl('g', { class: 'eg-edges-layer' });
        const nodeLayer = createSvgEl('g', { class: 'eg-nodes-layer' });

        viewport.appendChild(guideLayer);
        viewport.appendChild(edgeLayer);
        viewport.appendChild(nodeLayer);
        svg.appendChild(viewport);
        container.appendChild(svg);

        // Viewport transform state (pan + zoom)
        let scale = 1.0;
        let tx = 0;
        let ty = 0;
        let selectedId = centerNodeId;
        let selectedKind = 'node';
        let activeFilter = 'all';

        function applyViewportTransform() {
            viewport.setAttribute('transform', `translate(${tx}, ${ty}) scale(${scale})`);
        }

        function setInspectorContent(kind, item) {
            if (!inspector || !item) return;
            if (kind === 'node') {
                const meta = TYPE_META[item.node_type] || { label: item.node_type };
                const pal = getPalette(item.status);
                inspector.innerHTML = `
                    <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-1">
                        <div>
                            <span class="badge border me-1" style="background:${pal.fill}; color:${pal.text}; border-color:${pal.stroke} !important;">
                                ${escapeHtml(meta.label)}
                            </span>
                            <strong class="text-body">${escapeHtml(item.label)}</strong>
                            ${item.subtitle ? `<span class="text-muted small ms-1">(${escapeHtml(item.subtitle)})</span>` : ''}
                        </div>
                        <span class="badge border" style="background:${pal.fill}; color:${pal.text}; border-color:${pal.stroke} !important;">
                            ${pal.badge}
                        </span>
                    </div>
                    <p class="small text-secondary mb-0">${escapeHtml(item.detail || '')}</p>
                `;
            } else {
                const pal = getPalette(item.status);
                const srcNode = nodeMap.get(item.source);
                const dstNode = nodeMap.get(item.target);
                inspector.innerHTML = `
                    <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-1">
                        <div>
                            <span class="badge bg-secondary-subtle text-body border me-1">Cạnh truyền thông điệp GNN</span>
                            <strong class="small">${escapeHtml(srcNode?.label || item.source)} &rarr; ${escapeHtml(dstNode?.label || item.target)}</strong>
                        </div>
                        <span class="badge border" style="background:${pal.fill}; color:${pal.text}; border-color:${pal.stroke} !important;">
                            Trọng số cạnh: ${(item.weight * 100).toFixed(0)}%
                        </span>
                    </div>
                    <p class="small text-secondary mb-0">${escapeHtml(item.explanation || item.label || '')}</p>
                `;
            }
        }

        function escapeHtml(str) {
            return String(str)
                .replace(/&/g, '&amp;')
                .replace(/</g, '&lt;')
                .replace(/>/g, '&gt;')
                .replace(/"/g, '&quot;');
        }

        function applyFilter(mode) {
            activeFilter = mode;
            nodes.forEach(n => {
                if (n.ring === 0) {
                    n.visible = true;
                } else if (mode === 'risk') {
                    n.visible = (n.status === 'danger' || n.status === 'warning');
                } else if (mode === 'attendance') {
                    n.visible = (n.node_type === 'attendance' || n.node_type === 'gpa' || n.node_type === 'course');
                } else if (mode === 'academic') {
                    n.visible = (n.node_type === 'assignment' || n.node_type === 'concept');
                } else {
                    n.visible = true;
                }
            });

            // Keep intermediate Ring-1 bridge visible if a Ring-2 concept is visible
            edges.forEach(e => {
                const s = nodeMap.get(e.source);
                const t = nodeMap.get(e.target);
                if (mode === 'risk' && t && t.visible && s && !s.visible) {
                    s.visible = true;
                }
            });

            edges.forEach(e => {
                const s = nodeMap.get(e.source);
                const t = nodeMap.get(e.target);
                e.visible = Boolean(s?.visible && t?.visible);
            });
            render();
        }

        function getHighlightedSet() {
            const hlNodes = new Set();
            const hlEdges = new Set();
            if (selectedKind === 'edge') {
                const edge = edges.find(e => e.id === selectedId);
                if (edge) {
                    hlEdges.add(edge.id);
                    hlNodes.add(edge.source);
                    hlNodes.add(edge.target);
                }
                return { hlNodes, hlEdges };
            }
            if (!selectedId || selectedId === centerNodeId) {
                nodes.forEach(n => hlNodes.add(n.id));
                edges.forEach(e => hlEdges.add(e.id));
                return { hlNodes, hlEdges };
            }

            // Highlight 2-hop path connected to selected node
            hlNodes.add(selectedId);
            edges.forEach(e => {
                if (e.source === selectedId || e.target === selectedId) {
                    hlEdges.add(e.id);
                    hlNodes.add(e.source);
                    hlNodes.add(e.target);
                }
            });
            // Also include bridge back to center student if selected is Ring 2
            const selNode = nodeMap.get(selectedId);
            if (selNode && selNode.ring === 2) {
                edges.forEach(e => {
                    if (e.source === centerNodeId && hlNodes.has(e.target)) {
                        hlEdges.add(e.id);
                        hlNodes.add(centerNodeId);
                    }
                });
            }
            return { hlNodes, hlEdges };
        }

        function render() {
            const dark = isDarkMode();
            // Refresh marker colors for theme switches
            ['danger', 'warning', 'safe', 'neutral'].forEach(st => {
                const path = defs.querySelector(`#eg-arrow-${st} path`);
                if (path) path.setAttribute('fill', getPalette(st).stroke);
            });

            guideLayer.innerHTML = '';
            edgeLayer.innerHTML = '';
            nodeLayer.innerHTML = '';

            // Subtle concentric semantic rings (1-hop & 2-hop message-passing zones)
            [
                { rx: 185, ry: 128, label: 'Bậc 1 (Tương tác trực tiếp)' },
                { rx: 330, ry: 185, label: 'Bậc 2 (Khái niệm & Đồng môn)' }
            ].forEach(r => {
                guideLayer.appendChild(createSvgEl('ellipse', {
                    cx,
                    cy,
                    rx: r.rx,
                    ry: r.ry,
                    fill: 'none',
                    stroke: dark ? 'rgba(148,163,184,0.14)' : 'rgba(100,116,139,0.15)',
                    'stroke-dasharray': '5,5',
                    'stroke-width': '1'
                }));
            });

            const { hlNodes, hlEdges } = getHighlightedSet();

            // Render edges
            edges.forEach(edge => {
                if (!edge.visible) return;
                const src = nodeMap.get(edge.source);
                const dst = nodeMap.get(edge.target);
                if (!src || !dst) return;

                const pal = getPalette(edge.status);
                const isHl = hlEdges.has(edge.id);
                const isSelectedEdge = selectedKind === 'edge' && selectedId === edge.id;

                const dx = dst.x - src.x;
                const dy = dst.y - src.y;
                const dist = Math.hypot(dx, dy) || 1;
                const dstMeta = TYPE_META[dst.node_type] || { radius: 20 };
                const srcMeta = TYPE_META[src.node_type] || { radius: 20 };

                const startX = src.x + (dx / dist) * (srcMeta.radius + 2);
                const startY = src.y + (dy / dist) * (srcMeta.radius + 2);
                const endX = dst.x - (dx / dist) * (dstMeta.radius + 6);
                const endY = dst.y - (dy / dist) * (dstMeta.radius + 6);

                const strokeW = (1.6 + edge.weight * 3.4) * (isSelectedEdge ? 1.35 : 1.0);
                const gEdge = createSvgEl('g', {
                    style: `cursor:pointer; opacity:${isHl ? '1' : '0.22'}; transition:opacity 0.18s ease;`
                });

                // Invisible fat hit-target for easy clicking
                gEdge.appendChild(createSvgEl('line', {
                    x1: startX, y1: startY, x2: endX, y2: endY,
                    stroke: 'transparent',
                    'stroke-width': '14'
                }));

                const visibleLine = createSvgEl('line', {
                    x1: startX,
                    y1: startY,
                    x2: endX,
                    y2: endY,
                    stroke: pal.stroke,
                    'stroke-width': strokeW.toFixed(2),
                    'stroke-dasharray': edge.status === 'danger' ? 'none' : (edge.relation === 'co_enrolled' || edge.relation === 'tests' ? '5,3' : 'none'),
                    'marker-end': `url(#eg-arrow-${edge.status in STATUS_COLORS ? edge.status : 'neutral'})`
                });
                gEdge.appendChild(visibleLine);

                // Edge midpoint pill for high-impact or selected edges
                if ((edge.status === 'danger' || isSelectedEdge) && edge.label) {
                    const mx = (startX + endX) / 2;
                    const my = (startY + endY) / 2;
                    const pillText = edge.label.length > 18 ? edge.label.slice(0, 17) + '…' : edge.label;
                    const pillW = Math.max(54, pillText.length * 6.1 + 12);
                    gEdge.appendChild(createSvgEl('rect', {
                        x: mx - pillW / 2,
                        y: my - 9,
                        width: pillW,
                        height: 18,
                        rx: 9,
                        fill: dark ? '#0F172A' : '#FFFFFF',
                        stroke: pal.stroke,
                        'stroke-width': '1'
                    }));
                    const lbl = createSvgEl('text', {
                        x: mx,
                        y: my + 3.5,
                        'text-anchor': 'middle',
                        fill: pal.text,
                        'font-size': '9.5',
                        'font-weight': '600',
                        'font-family': 'Plus Jakarta Sans, system-ui, sans-serif'
                    });
                    lbl.textContent = pillText;
                    gEdge.appendChild(lbl);
                }

                gEdge.addEventListener('click', ev => {
                    ev.stopPropagation();
                    selectedKind = 'edge';
                    selectedId = edge.id;
                    setInspectorContent('edge', edge);
                    render();
                });

                edgeLayer.appendChild(gEdge);
            });

            // Render nodes
            nodes.forEach(node => {
                if (!node.visible) return;
                const meta = TYPE_META[node.node_type] || { label: node.node_type, icon: 'N', radius: 20 };
                const pal = getPalette(node.status);
                const isHl = hlNodes.has(node.id);
                const isSelected = selectedKind === 'node' && selectedId === node.id;

                const gNode = createSvgEl('g', {
                    transform: `translate(${node.x}, ${node.y})`,
                    style: `cursor:pointer; opacity:${isHl ? '1' : '0.28'}; transition:opacity 0.18s ease;`
                });

                // Pulse halo for center student or selected node
                if (node.ring === 0 || isSelected) {
                    gNode.appendChild(createSvgEl('circle', {
                        r: meta.radius + 6,
                        fill: 'none',
                        stroke: pal.stroke,
                        'stroke-width': isSelected ? '2.2' : '1.4',
                        'stroke-opacity': isSelected ? '0.65' : '0.35',
                        'stroke-dasharray': node.ring === 0 ? 'none' : '3,3'
                    }));
                }

                // Main node circle
                gNode.appendChild(createSvgEl('circle', {
                    r: meta.radius,
                    fill: pal.fill,
                    stroke: pal.stroke,
                    'stroke-width': node.ring === 0 ? '3' : '2.2'
                }));

                // Type badge text inside circle
                const iconText = createSvgEl('text', {
                    x: 0,
                    y: 4,
                    'text-anchor': 'middle',
                    fill: pal.text,
                    'font-size': node.ring === 0 ? '12.5' : '10.5',
                    'font-weight': '700',
                    'font-family': 'Plus Jakarta Sans, system-ui, sans-serif'
                });
                iconText.textContent = node.ring === 0 && typeof node.score === 'number'
                    ? `${Math.round(node.score * 100)}%`
                    : meta.icon;
                gNode.appendChild(iconText);

                // Node main label below circle
                const titleY = meta.radius + 14;
                const labelBgW = Math.max(66, node.label.length * 6.4 + 14);
                gNode.appendChild(createSvgEl('rect', {
                    x: -labelBgW / 2,
                    y: titleY - 10.5,
                    width: labelBgW,
                    height: node.subtitle ? 29 : 16,
                    rx: 6,
                    fill: dark ? 'rgba(15, 23, 42, 0.86)' : 'rgba(255, 255, 255, 0.90)'
                }));

                const titleEl = createSvgEl('text', {
                    x: 0,
                    y: titleY + 0.5,
                    'text-anchor': 'middle',
                    fill: dark ? '#F8FAFC' : '#0F172A',
                    'font-size': node.ring === 0 ? '11.5' : '10.5',
                    'font-weight': '700',
                    'font-family': 'Plus Jakarta Sans, system-ui, sans-serif'
                });
                titleEl.textContent = node.label;
                gNode.appendChild(titleEl);

                if (node.subtitle) {
                    const subEl = createSvgEl('text', {
                        x: 0,
                        y: titleY + 13,
                        'text-anchor': 'middle',
                        fill: pal.text,
                        'font-size': '9.2',
                        'font-weight': '600',
                        'font-family': 'Plus Jakarta Sans, system-ui, sans-serif'
                    });
                    subEl.textContent = node.subtitle.length > 28 ? node.subtitle.slice(0, 27) + '…' : node.subtitle;
                    gNode.appendChild(subEl);
                }

                // Drag & Click interaction on node
                let draggingNode = false;
                let moved = false;
                let startClientX = 0;
                let startClientY = 0;

                gNode.addEventListener('pointerdown', ev => {
                    ev.stopPropagation();
                    draggingNode = true;
                    moved = false;
                    startClientX = ev.clientX;
                    startClientY = ev.clientY;
                    gNode.setPointerCapture(ev.pointerId);
                });

                gNode.addEventListener('pointermove', ev => {
                    if (!draggingNode) return;
                    const dxClient = ev.clientX - startClientX;
                    const dyClient = ev.clientY - startClientY;
                    if (Math.hypot(dxClient, dyClient) > 3) moved = true;
                    const rect = svg.getBoundingClientRect();
                    const svgScaleX = width / Math.max(1, rect.width);
                    const svgScaleY = height / Math.max(1, rect.height);
                    node.x += (dxClient * svgScaleX) / scale;
                    node.y += (dyClient * svgScaleY) / scale;
                    startClientX = ev.clientX;
                    startClientY = ev.clientY;
                    render();
                });

                gNode.addEventListener('pointerup', ev => {
                    if (!draggingNode) return;
                    draggingNode = false;
                    gNode.releasePointerCapture(ev.pointerId);
                    if (!moved) {
                        selectedKind = 'node';
                        selectedId = node.id;
                        setInspectorContent('node', node);
                        render();
                    }
                });

                nodeLayer.appendChild(gNode);
            });
        }

        // Background canvas pan & click-to-reset selection
        let panning = false;
        let panStartX = 0;
        let panStartY = 0;
        let panMoved = false;

        svg.addEventListener('pointerdown', ev => {
            panning = true;
            panMoved = false;
            panStartX = ev.clientX;
            panStartY = ev.clientY;
            svg.style.cursor = 'grabbing';
        });

        window.addEventListener('pointermove', ev => {
            if (!panning) return;
            const dx = ev.clientX - panStartX;
            const dy = ev.clientY - panStartY;
            if (Math.hypot(dx, dy) > 3) panMoved = true;
            const rect = svg.getBoundingClientRect();
            tx += dx * (width / Math.max(1, rect.width));
            ty += dy * (height / Math.max(1, rect.height));
            panStartX = ev.clientX;
            panStartY = ev.clientY;
            applyViewportTransform();
        });

        window.addEventListener('pointerup', () => {
            if (!panning) return;
            panning = false;
            svg.style.cursor = 'grab';
        });

        svg.addEventListener('click', () => {
            if (panMoved) return;
            selectedKind = 'node';
            selectedId = centerNodeId;
            setInspectorContent('node', nodeMap.get(selectedId));
            render();
        });

        svg.addEventListener('wheel', ev => {
            ev.preventDefault();
            const factor = ev.deltaY < 0 ? 1.1 : 0.9;
            scale = Math.min(2.2, Math.max(0.65, scale * factor));
            applyViewportTransform();
        }, { passive: false });

        // Bind Filter Buttons
        if (options.filterButtonsSelector) {
            document.querySelectorAll(options.filterButtonsSelector).forEach(btn => {
                btn.addEventListener('click', () => {
                    document.querySelectorAll(options.filterButtonsSelector).forEach(b => b.classList.remove('active'));
                    btn.classList.add('active');
                    applyFilter(btn.getAttribute('data-eg-filter') || 'all');
                });
            });
        }

        // Reset Layout & Zoom Button
        const resetBtn = options.resetBtnId ? document.getElementById(options.resetBtnId) : null;
        if (resetBtn) {
            resetBtn.addEventListener('click', () => {
                scale = 1.0;
                tx = 0;
                ty = 0;
                computeInitialPositions();
                selectedKind = 'node';
                selectedId = centerNodeId;
                applyViewportTransform();
                setInspectorContent('node', nodeMap.get(selectedId));
                render();
            });
        }

        // Re-render automatically if user toggles Light / Dark theme
        const observer = new MutationObserver(() => render());
        observer.observe(document.documentElement, { attributes: true, attributeFilter: ['data-bs-theme', 'data-eg-theme'] });

        // Initial render
        setInspectorContent('node', nodeMap.get(selectedId) || nodes[0]);
        render();
    };
})();
