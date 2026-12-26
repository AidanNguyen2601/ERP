/* Màn hình xưởng: nhập liệu cho công nhân, làm việc được khi mất mạng.
   Thao tác được lưu vào hàng đợi trên máy (localStorage) kèm mã duy nhất, gửi lên máy chủ khi có mạng; máy chủ bỏ qua mã đã nhận nên gửi lại không bị ghi trùng. */
(function () {
    'use strict';
    var C = window.SHOP, L = C.labels;
    function t(s) { return L[s] || s; }
    function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]; }); }
    function $(id) { return document.getElementById(id); }
    var KQ = 'shop.queue', KS = 'shop.state.', KW = 'shop.wc', KR = 'shop.rej';
    function load(k, d) { try { var v = localStorage.getItem(k); return v ? JSON.parse(v) : d; } catch (e) { return d; } }
    function save(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); } catch (e) { } }
    var can = $('shop').getAttribute('data-can') === '1';
    var wc = C.wc || load(KW, null) || (C.centers[0] && C.centers[0].id);
    var sopOpen = {};
    var server = null, queue = load(KQ, []), rejected = load(KR, []), busy = false, online = navigator.onLine, token = (document.querySelector('input[name=__RequestVerificationToken]') || {}).value;

    function pad(n) { return (n < 10 ? '0' : '') + n; }
    function localIso(d) { return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate()) + 'T' + pad(d.getHours()) + ':' + pad(d.getMinutes()) + ':' + pad(d.getSeconds()); }
    function uid() { return 'S' + Date.now().toString(36) + Math.random().toString(36).slice(2, 9); }
    function toast(msg, ok) { var d = document.createElement('div'); d.className = 'alert alert-' + (ok === false ? 'danger' : 'success') + ' shadow py-2 mb-2'; d.textContent = msg; $('toast').appendChild(d); setTimeout(function () { d.remove(); }, 5000); }

    function enqueue(a) {
        a.uid = a.uid || uid(); a.at = localIso(new Date()); a.workCenterId = a.workCenterId || wc;
        queue.push(a); save(KQ, queue); render(); flush();
    }

    // Áp các thao tác chưa đồng bộ lên dữ liệu đã tải để màn hình phản ánh ngay
    function view() {
        if (!server) return null;
        var s = JSON.parse(JSON.stringify(server));
        queue.forEach(function (a) {
            var j = a.jobId ? s.jobs.filter(function (x) { return x.id === a.jobId; })[0] : null;
            if (a.type === 'start' && j) { j.status = 2; j.statusName = t('Đang chạy'); s.state = 1; s.stateName = t('Chạy'); }
            else if (a.type === 'report' && j) { j.good += a.good || 0; j.scrap += a.scrap || 0; s.todayGood += a.good || 0; s.todayScrap += a.scrap || 0; if (a.finish) j.done = true; }
            else if (a.type === 'stop') { var r = s.reasons.filter(function (x) { return x.id === a.reasonId; })[0]; s.state = 2; s.stateName = t('Dừng'); s.detail = r ? r.name : ''; }
            else if (a.type === 'sop' && j && j.sop) { j.sop.acked = true; }
            else if (a.type === 'crewin' && j) { j.crew = (j.crew || []).concat([a.code]); }
            else if (a.type === 'crewout') { s.jobs.forEach(function (x) { x.crew = (x.crew || []).filter(function (n) { return n.indexOf(a.code) !== 0; }); }); }
            else if (a.type === 'resume') { s.state = 1; s.stateName = t('Chạy'); s.detail = ''; }
        });
        s.jobs = s.jobs.filter(function (x) { return !x.done; });
        return s;
    }

    function render() {
        var s = view(), n = queue.length;
        $('net').className = 'badge ' + (online ? 'bg-success' : 'bg-danger');
        $('net').textContent = online ? t('Trực tuyến') : t('Ngoại tuyến – dữ liệu được lưu trên máy và sẽ tự đồng bộ');
        $('pending').classList.toggle('d-none', n === 0); $('pending').textContent = n + ' ' + t('thao tác chờ đồng bộ');
        $('syncBtn').classList.toggle('d-none', n === 0 || !online);
        $('wcSel').innerHTML = C.centers.map(function (c) { return '<option value="' + c.id + '"' + (c.id === wc ? ' selected' : '') + '>' + esc(c.name) + '</option>'; }).join('');
        if (!s) { $('banner').innerHTML = '<div class="alert alert-warning">' + esc(t('Chưa nhận được dữ liệu và chưa có bản lưu trên máy.')) + '</div>'; $('jobs').innerHTML = ''; return; }
        $('stamp').textContent = (s.at || '');
        var col = { 1: '#198754', 2: '#dc3545', 3: '#fd7e14', 4: '#0dcaf0' }[s.state] || '#6c757d';
        var stop = can ? (s.state === 1 || s.state === 3 ? '<button class="btn btn-light big" id="stopBtn" type="button">' + esc(t('Dừng máy')) + '</button>' : '<button class="btn btn-light big" id="resumeBtn" type="button">' + esc(t('Chạy lại')) + '</button>') : '';
        $('banner').innerHTML = '<div class="banner d-flex flex-wrap justify-content-between align-items-center gap-2" style="background:' + col + '"><div><div class="fs-4 fw-bold">' + esc(s.center.code) + ' – ' + esc(s.center.name) + '</div>'
            + '<div>' + esc(s.stateName) + (s.detail ? ' · ' + esc(s.detail) : '') + (s.since ? ' · ' + esc(t('Từ')) + ' ' + esc(s.since) : '') + '</div></div>'
            + '<div class="text-end"><div>' + esc(t('Hôm nay')) + ': <b>' + s.todayGood + '</b> ' + esc(t('Đạt')) + ' / <b>' + s.todayScrap + '</b> ' + esc(t('Lỗi')) + '</div>' + stop + '</div></div>';
        $('jobs').innerHTML = s.jobs.map(function (j) {
            var run = j.status === 2;
            var h = '<div class="card jobcard mb-2 ' + (run ? 'run' : '') + (j.late ? ' late' : '') + '"><div class="card-body">'
                + '<div class="d-flex justify-content-between flex-wrap"><div><b>' + esc(j.number) + '</b> · ' + esc(j.item) + '<div class="small text-muted">' + esc(j.order) + ' · ' + esc(j.op) + ' · ' + esc(t('Lô')) + ' ' + esc(j.lot) + ' · ' + esc(j.shift) + ' · ' + esc(j.start) + ' – ' + esc(j.end) + '</div></div>'
                + '<div class="text-end"><span class="badge ' + (run ? 'bg-primary' : 'bg-warning text-dark') + '">' + esc(j.statusName) + '</span>' + (j.late ? ' <span class="badge bg-danger">' + esc(t('Trễ')) + '</span>' : '') + '</div></div>'
                + '<div class="progress my-2" style="height:20px"><div class="progress-bar ' + (run ? '' : 'bg-secondary') + '" style="width:' + Math.min(100, j.plan > 0 ? j.good * 100 / j.plan : 0) + '%">' + j.good + ' / ' + j.plan + ' ' + esc(j.unit || '') + '</div></div>';
            if (j.sop) {
                h += '<div class="mb-2"><button class="btn btn-sm btn-outline-info" data-act="sop" data-id="' + j.id + '" type="button">' + esc(t('Hướng dẫn công việc')) + ': ' + esc(j.sop.code) + ' v' + j.sop.version + (j.sop.acked ? ' ✓' : (j.sop.requireAck ? ' – ' + esc(t('Cần xác nhận đã đọc')) : '')) + '</button>';
                if (sopOpen[j.id]) {
                    h += '<div class="mt-2 border rounded p-2"><div class="fw-bold">' + esc(j.sop.title) + '</div><ol class="mb-2">' + j.sop.steps.map(function (x) { return '<li' + (x.critical ? ' class="text-danger fw-bold"' : '') + '>' + esc(x.text) + (x.critical ? ' (' + esc(t('Quan trọng')) + ')' : '') + '</li>'; }).join('') + '</ol>';
                    if (!j.sop.acked && can) h += '<button class="btn btn-sm btn-success" data-act="sopack" data-id="' + j.id + '" data-sop="' + j.sop.id + '" type="button">' + esc(t('Đã đọc và hiểu')) + '</button>';
                    h += '</div>';
                }
                h += '</div>';
            }
            if (run) {
                h += '<div class="small mb-1">' + esc(t('Nhân sự')) + ': ' + ((j.crew || []).map(esc).join(', ') || '–') + '</div>';
                if (can) h += '<div class="row g-2 mb-2"><div class="col-auto"><input id="e' + j.id + '" class="form-control big" style="width:150px" placeholder="' + esc(t('Mã nhân viên')) + '" /></div><div class="col-auto"><button class="btn btn-outline-primary big" data-act="crewin" data-id="' + j.id + '" type="button">' + esc(t('Vào việc')) + '</button></div><div class="col-auto"><button class="btn btn-outline-secondary big" data-act="crewout" data-id="' + j.id + '" type="button">' + esc(t('Ra việc')) + '</button></div></div>';
            }
            if (can) {
                if (!run) h += '<button class="btn btn-primary big" data-act="start" data-id="' + j.id + '" type="button"' + (j.sop && j.sop.requireAck && !j.sop.acked ? ' disabled title="' + esc(t('Đọc hướng dẫn trước khi bắt đầu')) + '"' : '') + '>' + esc(t('Bắt đầu')) + '</button>';
                else h += '<div class="row g-2 align-items-center"><div class="col-auto"><input type="number" min="0" step="any" value="1" class="form-control big" style="width:110px" id="q' + j.id + '" aria-label="' + esc(t('Số lượng')) + '" /></div>'
                    + '<div class="col-auto"><button class="btn btn-success big" data-act="good" data-id="' + j.id + '" type="button">+ ' + esc(t('Ghi đạt')) + '</button></div>'
                    '<div class="col-auto"><select id="s' + j.id + '" class="form-select big" style="width:190px"><option value="">' + esc(t('Nguyên nhân lỗi')) + '</option>' + (s.scrapReasons || []).map(function (r) { return '<option value="' + r.id + '">' + esc(r.name) + '</option>'; }).join('') + '</select></div>'
                    + '<div class="col-auto"><button class="btn btn-outline-danger big" data-act="scrap" data-id="' + j.id + '" type="button">+ ' + esc(t('Ghi lỗi')) + '</button></div>'
                    + '<div class="col-auto"><button class="btn btn-dark big" data-act="finish" data-id="' + j.id + '" type="button">' + esc(t('Hoàn thành')) + '</button></div></div>';
            }
            return h + '</div></div>';
        }).join('') || '<div class="alert alert-light border">' + esc(t('Chưa có lệnh việc nào được phát cho chuyền này.')) + '</div>';
        $('reasonGrid').innerHTML = s.reasons.map(function (r) { return '<div class="col-6 col-md-4"><button class="btn btn-outline-danger w-100 reasonbtn" data-reason="' + r.id + '" type="button">' + esc(r.name) + '<div class="small">' + esc(r.categoryName) + '</div></button></div>'; }).join('');
        var running = s.jobs.filter(function (j) { return j.status === 2; })[0];
        $('paramBox').innerHTML = can ? ('<div class="row g-2"><div class="col-12"><select id="pName" class="form-select big">' + s.specs.map(function (p) { return '<option value="' + esc(p.parameter) + '">' + esc(p.parameter) + (p.unit ? ' (' + esc(p.unit) + ')' : '') + ' ' + (p.min != null ? p.min : '–') + ' … ' + (p.max != null ? p.max : '–') + '</option>'; }).join('') + '</select></div>'
            + '<div class="col-8"><input id="pVal" type="number" step="any" class="form-control big" placeholder="' + esc(t('Giá trị')) + '" /></div><div class="col-4"><button id="pBtn" class="btn btn-primary big w-100" type="button">' + esc(t('Ghi thông số')) + '</button></div></div>'
            + (running ? '<div class="small text-muted mt-1">' + esc(t('Lô')) + ' ' + esc(running.lot) + '</div>' : '')) : '';
        $('rejected').innerHTML = rejected.length ? '<div class="alert alert-danger"><b>' + esc(t('Thao tác bị từ chối')) + '</b> <button class="btn btn-sm btn-link" id="clearRej" type="button">' + esc(t('Xóa')) + '</button><ul class="mb-0">' + rejected.map(function (r) { return '<li>' + esc(r.type) + ': ' + esc(r.message) + '</li>'; }).join('') + '</ul></div>' : '';
    }

    function api(url, opt) { return fetch(url, Object.assign({ credentials: 'same-origin' }, opt)); }

    function loadState() {
        if (!wc) return Promise.resolve();
        return api(C.stateUrl + '?workCenterId=' + wc).then(function (r) { if (!r.ok) throw new Error('x'); return r.json(); }).then(function (d) { server = d; save(KS + wc, d); online = true; render(); })
            .catch(function () { online = false; if (!server) server = load(KS + wc, null); render(); });
    }

    function refreshToken() { return api(C.tokenUrl).then(function (r) { return r.json(); }).then(function (d) { token = d.token; }); }

    function flush(retry) {
        if (busy || !queue.length || !navigator.onLine) return Promise.resolve();
        busy = true;
        var batch = queue.slice(0, 100);
        return api(C.syncUrl, { method: 'POST', headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token }, body: JSON.stringify(batch) }).then(function (r) {
            if (r.status === 400 && !retry) { busy = false; return refreshToken().then(function () { return flush(true); }); }
            if (r.status === 401 || r.status === 403 || r.redirected) { busy = false; toast(t('Bị từ chối'), false); return; }
            if (!r.ok) throw new Error('x');
            return r.json().then(function (res) {
                var done = {}; res.forEach(function (x) { done[x.uid] = x; });
                queue = queue.filter(function (a) { return !done[a.uid]; }); save(KQ, queue);
                res.forEach(function (x) {
                    var a = batch.filter(function (b) { return b.uid === x.uid; })[0] || {};
                    if (!x.ok) { rejected.push({ type: a.type, message: x.message }); toast(x.message, false); }
                    else if (a.type === 'scan') toast(x.message, true);
                });
                save(KR, rejected); busy = false; online = true;
                return loadState().then(function () { if (queue.length) return flush(); });
            });
        }).catch(function () { busy = false; online = false; render(); });
    }

    document.addEventListener('click', function (e) {
        var b = e.target.closest('button'); if (!b) return;
        if (b.getAttribute('data-andon')) { enqueue({ type: 'andon', code: b.getAttribute('data-andon') }); toast(t('Đã gửi cuộc gọi hỗ trợ'), true); return; }
        var id = b.getAttribute('data-id') && parseInt(b.getAttribute('data-id'), 10), act = b.getAttribute('data-act');
        if (act === 'start') enqueue({ type: 'start', jobId: id });
        else if (act === 'good' || act === 'scrap') { var q = parseFloat($('q' + id).value); if (!(q > 0)) return; var sr = act === 'scrap' ? parseInt($('s' + id).value, 10) : null; if (act === 'scrap' && !sr) { toast(t('Chọn nguyên nhân phế phẩm'), false); return; }
            enqueue({ type: 'report', jobId: id, good: act === 'good' ? q : 0, scrap: act === 'scrap' ? q : 0, workers: 1, scrapReasonId: sr || null }); }
        else if (act === 'sop') { sopOpen[id] = !sopOpen[id]; render(); }
        else if (act === 'sopack') { enqueue({ type: 'sop', jobId: id, sopId: parseInt(b.getAttribute('data-sop'), 10) }); }
        else if (act === 'crewin') { var ec = $('e' + id).value.trim(); if (!ec) return; enqueue({ type: 'crewin', jobId: id, code: ec }); }
        else if (act === 'crewout') { var eo = $('e' + id).value.trim(); if (!eo) return; enqueue({ type: 'crewout', code: eo }); }
        else if (act === 'finish') { ERP.confirm(t('Hoàn thành lệnh việc này?')).then(function (ok) { if (ok) enqueue({ type: 'report', jobId: id, good: 0, scrap: 0, finish: true, workers: 1 }); }); }
        else if (b.id === 'stopBtn') $('reasons').classList.remove('d-none');
        else if (b.id === 'reasonCancel') $('reasons').classList.add('d-none');
        else if (b.getAttribute('data-reason')) { $('reasons').classList.add('d-none'); enqueue({ type: 'stop', reasonId: parseInt(b.getAttribute('data-reason'), 10) }); }
        else if (b.id === 'resumeBtn') { ERP.confirm(t('Chạy lại máy?')).then(function (ok) { if (ok) enqueue({ type: 'resume' }); }); }
        else if (b.id === 'pBtn') {
            var v = parseFloat($('pVal').value), n = $('pName').value; if (isNaN(v) || !n) return;
            var s = view(), run = s && s.jobs.filter(function (j) { return j.status === 2; })[0];
            enqueue({ type: 'param', parameter: n, value: v, jobId: run ? run.id : null }); $('pVal').value = '';
        }
        else if (b.id === 'syncBtn') flush();
        else if (b.id === 'clearRej') { rejected = []; save(KR, rejected); render(); }
        else if (b.id === 'scanBtn') camera();
    });
    $('wcSel').addEventListener('change', function () { wc = parseInt(this.value, 10); save(KW, wc); server = load(KS + wc, null); render(); loadState(); });
    $('scanIn').addEventListener('keydown', function (e) {
        if (e.key !== 'Enter') return; e.preventDefault();
        var c = this.value.trim(); if (!c) return; this.value = '';
        enqueue({ type: 'scan', code: c, qty: 1 }); toast(t('Đã lưu thao tác trên máy'), true);
    });

    // Quét bằng camera (Chrome / Edge trên Android): dùng BarcodeDetector của trình duyệt
    var stream = null, timer = null;
    function camera() {
        var vid = $('scanVid');
        if (stream) { stream.getTracks().forEach(function (x) { x.stop(); }); stream = null; clearInterval(timer); vid.classList.add('d-none'); return; }
        if (!('BarcodeDetector' in window) || !navigator.mediaDevices) { toast(t('Trình duyệt không hỗ trợ quét camera – dùng máy quét mã vạch hoặc gõ mã.'), false); return; }
        var det = new BarcodeDetector(), last = '', lastAt = 0;
        navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment' } }).then(function (s) {
            stream = s; vid.srcObject = s; vid.classList.remove('d-none'); vid.play();
            timer = setInterval(function () { det.detect(vid).then(function (r) { if (!r.length) return; var c = r[0].rawValue, now = Date.now(); if (c === last && now - lastAt < 2500) return; last = c; lastAt = now; enqueue({ type: 'scan', code: c, qty: 1 }); }).catch(function () { }); }, 400);
        }).catch(function () { toast(t('Trình duyệt không hỗ trợ quét camera – dùng máy quét mã vạch hoặc gõ mã.'), false); });
    }

    window.addEventListener('online', function () { online = true; render(); flush(); loadState(); });
    window.addEventListener('offline', function () { online = false; render(); });
    if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js', { scope: '/' }).catch(function () { });

    server = load(KS + wc, null);
    render();
    loadState().then(flush);
    setInterval(function () { loadState().then(flush); }, 15000);
})();
