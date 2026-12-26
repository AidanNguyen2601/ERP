(function () {
    'use strict';
    var root = document.getElementById('dash'); if (!root) return;
    var layout = JSON.parse(root.dataset.layout), catalog = JSON.parse(root.dataset.catalog), presets = JSON.parse(root.dataset.presets), workshops = JSON.parse(root.dataset.workshops || '[]');
    var grid = document.getElementById('dash-grid'), empty = document.getElementById('dash-empty'), editing = false, timer = null, dragId = null, editId = null;
    var token = (document.querySelector('meta[name=csrf-token]') || {}).content || '';
    var byKey = {}; catalog.forEach(function (c) { byKey[c.key] = c; });
    var COLORS = ['#3b82f6', '#f59e0b', '#22c55e', '#ef4444', '#8b5cf6'];
    var $ = function (id) { return document.getElementById(id); };

    function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]; }); }
    function post(url, body) {
        return fetch(url, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token }, body: body == null ? undefined : JSON.stringify(body) })
            .then(function (r) { return r.json().then(function (j) { if (!r.ok) throw new Error(j.error || r.statusText); return j; }); });
    }
    var saveTimer = null;
    function save() { clearTimeout(saveTimer); saveTimer = setTimeout(function () { post(root.dataset.saveUrl, layout).catch(function (e) { ERP.toast(e.message, 'danger'); }); }, 400); }

    // ---------- vẽ nội dung widget
    function link(url, inner) { return url ? '<a href="' + esc(url) + '">' + inner + '</a>' : inner; }
    function barsHtml(items, tone) {
        var max = Math.max.apply(null, items.map(function (i) { return Math.abs(i.value); }).concat([1e-9]));
        if (!items.length) return '<div class="dw-sub">—</div>';
        return items.map(function (i) { return '<div class="dw-bar"><span class="text-truncate" title="' + esc(i.label) + '">' + esc(i.label) + '</span><span class="tr"><span class="fl ' + (tone || '') + '" style="display:block;width:' + Math.max(2, Math.abs(i.value) / max * 100) + '%"></span></span><b>' + esc(i.text) + '</b></div>'; }).join('');
    }
    function chartSvg(d, mode) {
        var n = d.labels.length, W = 520, H = 170, pl = 6, pb = 20, pt = 8, all = [];
        d.series.forEach(function (s) { all = all.concat(s.values); });
        var max = Math.max.apply(null, all.concat([1e-9])), cw = (W - pl) / Math.max(n, 1), ch = H - pb - pt, k = d.series.length, svg = '';
        function y(v) { return pt + ch - (Math.max(v, 0) / max) * ch; }
        if (mode === 'line') {
            d.series.forEach(function (s, si) {
                var pts = s.values.map(function (v, i) { return (pl + cw * i + cw / 2).toFixed(1) + ',' + y(v).toFixed(1); });
                svg += '<polyline fill="none" stroke="' + COLORS[si % 5] + '" stroke-width="2" points="' + pts.join(' ') + '"/>';
                s.values.forEach(function (v, i) { svg += '<circle cx="' + (pl + cw * i + cw / 2).toFixed(1) + '" cy="' + y(v).toFixed(1) + '" r="3" fill="' + COLORS[si % 5] + '"><title>' + esc(d.labels[i] + ' · ' + s.name + ': ' + s.text[i]) + '</title></circle>'; });
            });
        } else {
            var bw = Math.max(2, Math.min(28, cw * 0.8 / k));
            d.series.forEach(function (s, si) {
                s.values.forEach(function (v, i) {
                    var x = pl + cw * i + (cw - bw * k) / 2 + bw * si, yy = y(v);
                    svg += '<rect x="' + x.toFixed(1) + '" y="' + yy.toFixed(1) + '" width="' + bw.toFixed(1) + '" height="' + Math.max(0, pt + ch - yy).toFixed(1) + '" rx="2" fill="' + COLORS[si % 5] + '"><title>' + esc(d.labels[i] + ' · ' + s.name + ': ' + s.text[i]) + '</title></rect>';
                });
            });
        }
        var step = Math.ceil(n / 12);
        d.labels.forEach(function (l, i) { if (i % step === 0) svg += '<text x="' + (pl + cw * i + cw / 2).toFixed(1) + '" y="' + (H - 5) + '" font-size="10" text-anchor="middle" fill="currentColor" opacity=".6">' + esc(l) + '</text>'; });
        svg += '<line x1="' + pl + '" x2="' + W + '" y1="' + (pt + ch) + '" y2="' + (pt + ch) + '" stroke="currentColor" opacity=".2"/>';
        var legend = '<div class="dw-legend">' + d.series.map(function (s, i) { return '<span><i style="background:' + COLORS[i % 5] + '"></i>' + esc(s.name) + '</span>'; }).join('') + '</div>';
        return legend + '<svg viewBox="0 0 ' + W + ' ' + H + '" style="width:100%;height:auto;max-height:100%">' + svg + '</svg>';
    }
    function tableHtml(cols, rows, links) {
        return '<table class="table table-sm dw-table mb-0"><thead><tr>' + cols.map(function (c) { return '<th>' + esc(c) + '</th>'; }).join('') + '</tr></thead><tbody>' +
            rows.map(function (r, ri) { return '<tr>' + r.map(function (c, i) { return '<td' + (i === r.length - 1 && r.length > 1 && /^[\d.,\-–]/.test(c) ? ' class="text-end"' : '') + '>' + (i === 0 && links && links[ri] ? '<a href="' + esc(links[ri]) + '">' + esc(c) + '</a>' : esc(c)) + '</td>'; }).join('') + '</tr>'; }).join('') + '</tbody></table>';
    }
    function gaugeHtml(d) {
        var pct = Math.max(0, Math.min(1, d.value)), r = 52, c = Math.PI * r, off = c * (1 - pct);
        var col = d.tone === 'good' ? '#22c55e' : d.tone === 'warn' ? '#f59e0b' : '#ef4444';
        return '<div class="text-center"><svg viewBox="0 0 130 78" style="width:170px"><path d="M13 65 A52 52 0 0 1 117 65" fill="none" stroke="rgba(100,116,139,.2)" stroke-width="12" stroke-linecap="round"/>' +
            '<path d="M13 65 A52 52 0 0 1 117 65" fill="none" stroke="' + col + '" stroke-width="12" stroke-linecap="round" stroke-dasharray="' + c.toFixed(1) + '" stroke-dashoffset="' + off.toFixed(1) + '"/>' +
            '<text x="65" y="62" text-anchor="middle" font-size="22" font-weight="700" fill="currentColor">' + esc(d.text) + '</text></svg>' +
            '<div class="dw-sub">' + esc(d.sub || '') + '</div><div class="dw-sub">' + (d.parts || []).map(function (p) { return esc(p.label) + ' <b>' + esc(p.text) + '</b>'; }).join(' · ') + '</div></div>';
    }
    function render(w, d) {
        var mode = w.chart && w.chart !== 'auto' ? w.chart : null;
        switch (d.kind) {
            case 'kpi': return '<div class="dw-kpi tone-' + esc(d.tone || '') + '">' + link(d.url, esc(d.value)) + (d.delta != null ? ' <small>' + (d.delta >= 0 ? '▲' : '▼') + Math.abs(d.delta) + '%</small>' : '') + '</div>' + (d.sub ? '<div class="dw-sub">' + esc(d.sub) + '</div>' : '');
            case 'bars': return mode === 'table' ? tableHtml(['', ''], d.items.map(function (i) { return [i.label, i.text]; })) : barsHtml(d.items, d.tone);
            case 'multi': return mode === 'table' ? tableHtml([''].concat(d.series.map(function (s) { return s.name; })), d.labels.map(function (l, i) { return [l].concat(d.series.map(function (s) { return s.text[i]; })); })) : chartSvg(d, mode === 'bar' ? 'bar' : mode === 'line' ? 'line' : (d.labels.length > 14 ? 'line' : 'bar'));
            case 'table': return mode === 'bar' && d.bars ? barsHtml(d.bars) : tableHtml(d.cols, d.rows, d.links);
            case 'list': return d.items.length ? '<ul class="dw-list">' + d.items.map(function (i) { return '<li class="' + esc(i.tone) + '">' + link(i.url, esc(i.text)) + (i.sub ? '<span class="sub">' + esc(i.sub) + '</span>' : '') + '</li>'; }).join('') + '</ul>' : '<div class="dw-sub">✓</div>';
            case 'gauge': return gaugeHtml(d);
            case 'tiles': return '<div class="dw-sub mb-2">' + [['running', 's1'], ['down', 's2'], ['waiting', 's3'], ['maintenance', 's4']].map(function (p) { return '<span class="me-3"><b>' + (d.summary[p[0]] || 0) + '</b> ' + p[0] + '</span>'; }).join('') + '</div>' +
                '<div class="dw-tiles">' + d.items.map(function (i) { return '<div class="dw-tile s' + i.state + '"><b>' + esc(i.code) + '</b> ' + esc(i.name) + '<div class="dw-sub">' + esc(i.stateName) + (i.job ? ' · ' + esc(i.job) : '') + (i.calls ? ' · 🔔' + i.calls : '') + '</div></div>'; }).join('') + '</div>';
        }
        return '';
    }
    function qs(w, extra) {
        var s = 'key=' + encodeURIComponent(w.key) + '&days=' + w.days + '&top=' + w.top + '&dir=' + (w.dir || 'high') + '&workshop=' + (w.workshop || 0);
        if (w.warn != null) s += '&warn=' + w.warn;
        if (w.bad != null) s += '&bad=' + w.bad;
        return s + (extra || '');
    }
    function load(w, el) {
        var body = el.querySelector('.dw-body'); var first = !body.dataset.ok;
        if (first) body.innerHTML = '<div class="dw-load">…</div>';
        fetch(root.dataset.widgetUrl + '?' + qs(w), { credentials: 'same-origin' })
            .then(function (r) { return r.json().then(function (j) { if (!r.ok) throw new Error(j.error || r.statusText); return j; }); })
            .then(function (d) { body.innerHTML = render(w, d); body.dataset.ok = '1'; var h = el.querySelector('.dw-head a'); if (d.url && h) h.href = d.url; })
            .catch(function (e) { body.innerHTML = '<div class="dw-err">' + esc(e.message) + '</div>'; });
    }

    // ---------- khung widget
    function draw() {
        grid.innerHTML = ''; empty.classList.toggle('d-none', layout.widgets.length > 0);
        layout.widgets.forEach(function (w) {
            var def = byKey[w.key]; if (!def) return;
            var el = document.createElement('div'); el.className = 'dash-w h' + w.h; el.style.gridColumn = 'span ' + w.w; el.dataset.id = w.id; el.dataset.w = w.w; el.draggable = editing;
            el.innerHTML = '<div class="dw-head"><a href="' + esc(def.url || '#') + '">' + esc(w.title || def.title) + '</a><button class="dw-exp" data-a="expand" title="Xem chi tiết">⤢</button><span class="dw-tools"><button data-a="narrow" title="Hẹp hơn">◀</button><button data-a="wide" title="Rộng hơn">▶</button><button data-a="opts" title="Tùy chọn">⚙</button><button data-a="del" title="Xóa">✕</button></span></div><div class="dw-body"></div>';
            grid.appendChild(el); load(w, el);
        });
    }
    function reload() { grid.querySelectorAll('.dash-w').forEach(function (el) { var w = find(el.dataset.id); if (w) load(w, el); }); $('dash-updated').textContent = new Date().toLocaleTimeString(); }
    function find(id) { return layout.widgets.filter(function (w) { return w.id === id; })[0]; }
    function schedule() { clearInterval(timer); if (layout.refresh > 0) timer = setInterval(function () { if (!document.hidden && !editing) reload(); }, layout.refresh * 1000); $('dash-refresh').value = String(layout.refresh); }
    function setEdit(on) { editing = on; root.classList.toggle('dash-edit', on); $('dash-bar').classList.toggle('d-none', !on); $('dash-edit').classList.toggle('d-none', on); grid.querySelectorAll('.dash-w').forEach(function (e) { e.draggable = on; }); }
    function uid() { var n = 1; while (find('w' + n)) n++; return 'w' + n; }
    var WIDTHS = [3, 4, 6, 8, 12];

    grid.addEventListener('click', function (e) {
        var b = e.target.closest('button[data-a]'); if (!b) return; var el = b.closest('.dash-w'), w = find(el.dataset.id); if (!w) return;
        var a = b.dataset.a, i = WIDTHS.indexOf(w.w);
        if (a === 'expand') { openDetail(w); return; }
        if (a === 'del') { layout.widgets = layout.widgets.filter(function (x) { return x !== w; }); save(); draw(); }
        else if (a === 'wide' && i < WIDTHS.length - 1) { w.w = WIDTHS[i + 1]; el.style.gridColumn = 'span ' + w.w; el.dataset.w = w.w; save(); }
        else if (a === 'narrow' && i > 0) { w.w = WIDTHS[i - 1]; el.style.gridColumn = 'span ' + w.w; el.dataset.w = w.w; save(); }
        else if (a === 'opts') openOpts(w);
    });
    grid.addEventListener('dragstart', function (e) { var el = e.target.closest('.dash-w'); if (!editing || !el) return; dragId = el.dataset.id; el.classList.add('dragging'); e.dataTransfer.effectAllowed = 'move'; try { e.dataTransfer.setData('text/plain', dragId); } catch (x) { } });
    grid.addEventListener('dragend', function () { dragId = null; grid.querySelectorAll('.dragging,.over').forEach(function (e) { e.classList.remove('dragging', 'over'); }); });
    grid.addEventListener('dragover', function (e) { if (!dragId) return; e.preventDefault(); var el = e.target.closest('.dash-w'); grid.querySelectorAll('.over').forEach(function (x) { x.classList.remove('over'); }); if (el && el.dataset.id !== dragId) el.classList.add('over'); });
    grid.addEventListener('drop', function (e) {
        if (!dragId) return; e.preventDefault(); var el = e.target.closest('.dash-w'), from = layout.widgets.findIndex(function (w) { return w.id === dragId; });
        if (from < 0) return; var item = layout.widgets.splice(from, 1)[0], to = el ? layout.widgets.findIndex(function (w) { return w.id === el.dataset.id; }) : layout.widgets.length;
        layout.widgets.splice(to < 0 ? layout.widgets.length : (from <= to ? to + 1 : to), 0, item); save(); draw();
    });

    // ---------- tùy chọn một widget
    var optsModal = null;
    function modal(id) { return window.bootstrap ? window.bootstrap.Modal.getOrCreateInstance($(id)) : null; }
    function openOpts(w) {
        editId = w.id; var def = byKey[w.key], o = def.opts || [];
        $('o-title').value = w.title || ''; $('o-title').placeholder = def.title; $('o-w').value = w.w; $('o-h').value = w.h; $('o-days').value = w.days; $('o-top').value = w.top; $('o-chart').value = w.chart;
        document.querySelector('.o-days').style.display = o.indexOf('days') >= 0 ? '' : 'none'; document.querySelector('.o-top').style.display = o.indexOf('top') >= 0 ? '' : 'none'; document.querySelector('.o-chart').style.display = o.indexOf('chart') >= 0 ? '' : 'none';
        document.querySelector('.o-workshop').style.display = o.indexOf('workshop') >= 0 ? '' : 'none'; document.querySelector('.o-target').style.display = o.indexOf('target') >= 0 ? '' : 'none';
        var ws = $('o-ws'); ws.innerHTML = '<option value="0">Tất cả xưởng được phép</option>' + workshops.map(function (x) { return '<option value="' + x.id + '">' + esc(x.label) + '</option>'; }).join(''); ws.value = String(w.workshop || 0);
        $('o-dir').value = w.dir || 'high'; $('o-warn').value = w.warn != null ? w.warn : ''; $('o-bad').value = w.bad != null ? w.bad : '';
        modal('dash-opts').show();
    }
    $('o-ok').onclick = function () {
        var w = find(editId); if (!w) return;
        w.title = $('o-title').value.trim() || null; w.w = +$('o-w').value; w.h = +$('o-h').value; w.days = +$('o-days').value; w.top = Math.max(3, Math.min(20, +$('o-top').value || 5)); w.chart = $('o-chart').value; w.workshop = +$('o-ws').value || 0; w.dir = $('o-dir').value;
        w.warn = $('o-warn').value === '' ? null : +$('o-warn').value; w.bad = $('o-bad').value === '' ? null : +$('o-bad').value;
        modal('dash-opts').hide(); save(); draw();
    };

    // ---------- thêm widget
    function renderCatalog() {
        var q = $('dash-q').value.trim().toLowerCase(), cats = {}, h = '';
        catalog.forEach(function (c) { if (q && (c.title + ' ' + c.category).toLowerCase().indexOf(q) < 0) return; (cats[c.category] = cats[c.category] || []).push(c); });
        Object.keys(cats).forEach(function (k) {
            h += '<div class="fw-semibold small text-muted mt-2">' + esc(k) + '</div>' + cats[k].map(function (c) {
                var n = layout.widgets.filter(function (w) { return w.key === c.key; }).length;
                return '<div class="d-flex align-items-center border-bottom py-1"><span class="me-auto">' + esc(c.title) + (n ? ' <span class="badge text-bg-light">' + n + '</span>' : '') + '</span><button class="btn btn-sm btn-outline-primary" data-add="' + esc(c.key) + '">+</button></div>';
            }).join('');
        });
        $('dash-list').innerHTML = h || '<div class="text-muted small">—</div>';
    }
    $('dash-list').addEventListener('click', function (e) {
        var b = e.target.closest('[data-add]'); if (!b) return; var c = byKey[b.dataset.add];
        if (layout.widgets.length >= 40) { ERP.alert('Tối đa 40 widget'); return; }
        layout.widgets.push({ id: uid(), key: c.key, w: c.w, h: 1, title: null, days: 30, top: 5, chart: 'auto', dir: 'high', workshop: 0 }); save(); draw(); renderCatalog();
    });
    $('dash-q').oninput = renderCatalog;
    $('dash-add').onclick = function () { $('dash-q').value = ''; renderCatalog(); modal('dash-catalog').show(); };

    // ---------- thanh công cụ
    presets.forEach(function (p) { var o = document.createElement('option'); o.value = p.key; o.textContent = p.name; $('dash-preset').appendChild(o); });
    function apply(j) { layout = j.layout; draw(); schedule(); $('dash-updated').textContent = new Date().toLocaleTimeString(); }
    $('dash-preset').onchange = function () { var k = this.value; this.value = ''; if (k) ERP.confirm('Thay bố cục hiện tại bằng mẫu này?').then(function (ok) { if (ok) post(root.dataset.presetUrl + '?key=' + encodeURIComponent(k)).then(apply).catch(function (e) { ERP.toast(e.message, 'danger'); }); }); };
    $('dash-reset').onclick = function () { ERP.confirm('Đặt lại bố cục về mặc định theo vai trò?').then(function (ok) { if (ok) post(root.dataset.resetUrl).then(apply).catch(function (e) { ERP.toast(e.message, 'danger'); }); }); };
    $('dash-edit').onclick = function () { setEdit(true); };
    $('dash-done').onclick = function () { setEdit(false); };
    $('dash-reload').onclick = reload;
    $('dash-refresh').onchange = function () { layout.refresh = +this.value; save(); schedule(); };

    // ---------- xem chi tiết (drill-down)
    var ddW = null;
    function detailHtml(w, d) {
        if (d.kind === 'kpi' || d.kind === 'gauge' || d.kind === 'tiles') return render(w, d);
        if (d.kind === 'bars') return '<div class="row g-3"><div class="col-lg-6">' + barsHtml(d.items, d.tone) + '</div><div class="col-lg-6">' + tableHtml(['', ''], d.items.map(function (i) { return [i.label, i.text]; })) + '</div></div>';
        if (d.kind === 'multi') return '<div class="row g-3"><div class="col-lg-6">' + chartSvg(d, d.labels.length > 14 ? 'line' : 'bar') + '</div><div class="col-lg-6">' + tableHtml([''].concat(d.series.map(function (s) { return s.name; })), d.labels.map(function (l, i) { return [l].concat(d.series.map(function (s) { return s.text[i]; })); })) + '</div></div>';
        if (d.kind === 'list') return d.items.length ? '<table class="table table-sm dw-table mb-0"><tbody>' + d.items.map(function (i) { return '<tr class="tone-' + esc(i.tone) + '"><td>' + link(i.url, esc(i.text)) + '</td><td class="text-muted">' + esc(i.sub || '') + '</td></tr>'; }).join('') + '</tbody></table>' : '<div class="dw-sub">✓</div>';
        return render(w, d);
    }
    function loadDetail() {
        var w = ddW, body = $('dd-body'); body.innerHTML = '<div class="dw-load">…</div>';
        var ex = JSON.parse(JSON.stringify(w)); ex.days = +$('dd-days').value; ex.top = 100;
        fetch(root.dataset.widgetUrl + '?' + qs(ex, '&expand=true'), { credentials: 'same-origin' })
            .then(function (r) { return r.json().then(function (j) { if (!r.ok) throw new Error(j.error || r.statusText); return j; }); })
            .then(function (d) { body.innerHTML = detailHtml(ex, d); if (d.url) $('dd-open').href = d.url; })
            .catch(function (e) { body.innerHTML = '<div class="dw-err">' + esc(e.message) + '</div>'; });
    }
    function openDetail(w) {
        ddW = w; var def = byKey[w.key]; $('dd-title').textContent = w.title || def.title; $('dd-open').href = def.url || '#'; $('dd-days').value = String(w.days);
        $('dd-days').style.display = (def.opts || []).indexOf('days') >= 0 ? '' : 'none'; loadDetail(); modal('dash-detail').show();
    }
    $('dd-days').onchange = loadDetail;

    // ---------- bố cục mặc định theo vai trò (Admin / Giám đốc) và in
    if ($('dash-share')) {
        $('dash-role-set').onclick = async function () {
            var role = $('dash-role').value, apply = $('dash-role-apply').checked;
            if (!await ERP.confirm(apply ? 'Đặt bố cục hiện tại làm mặc định và GHI ĐÈ bố cục cá nhân của mọi người dùng vai trò này?' : 'Đặt bố cục hiện tại làm mặc định cho vai trò này (người đã tự chỉnh vẫn giữ bố cục riêng)?', { danger: apply })) return;
            post(root.dataset.roleUrl + '?role=' + encodeURIComponent(role) + '&apply=' + apply).then(function (j) { ERP.toast('Đã đặt mặc định cho vai trò.' + (j.affected ? ' Đã áp cho ' + j.affected + ' người dùng.' : ''), 'success'); var o = $('dash-role').selectedOptions[0]; if (o.text.indexOf('★') < 0) o.text += ' ★'; }).catch(function (e) { ERP.toast(e.message, 'danger'); });
        };
        $('dash-role-clear').onclick = async function () {
            var role = $('dash-role').value; if (!await ERP.confirm('Bỏ bố cục mặc định của vai trò này?')) return;
            post(root.dataset.roleClearUrl + '?role=' + encodeURIComponent(role)).then(function () { var o = $('dash-role').selectedOptions[0]; o.text = o.text.replace(' ★', ''); }).catch(function (e) { ERP.toast(e.message, 'danger'); });
        };
    }
    $('dash-print').onclick = function () { setEdit(false); window.print(); };

    draw(); schedule(); $('dash-updated').textContent = new Date().toLocaleTimeString();
})();
