/*
 * 檔案整體說明
 * 目的與定位：G3-2 場地借用 LIFF 表單，讀同教會場地和每日占用，發布唯一完整快照。
 * 主要功能與流程：F6 初始化、核對穩定識別、以臺北半小時區間申請，衝突時只提供其它候選時間。
 * 使用邊界與維護：瀏覽器只保留當頁原業務 ID 及版本，無 Session、Cookie、快取或權限來源。
 * 資源與驗證：共用 LIFF scope 擁有請求、事件與十秒期限，離頁清空表單及資料表；所有 I/O 同源、
 * 不會重送並等待排空。伺服器權威的保留交易與手機驗收各自執行。
 */
(function (win) {
    'use strict';
    const router = win.LiffRouter;
    const scope = router.createPageScope(win);
    const get = key => win.document.getElementById('venue-' + key);
    const status = get('status'), form = get('form'), login = get('login'), resource = get('resource'),
        day = get('day'), slots = get('slots'), start = get('start'), end = get('end'), purpose = get('purpose'),
        attendance = get('attendance'), quantity = get('quantity'), alternatives = get('alternatives'),
        read = get('read'), cancel = get('cancel'), weeks = get('weeks'), submit = get('submit'), newBooking = get('new');
    const entryFields = [resource, day, start, end, purpose, attendance, quantity, weeks];
    const base = '/api/venues';
    let booking = null;
    let pendingRequest = null;
    let busy = false;
    let selectionVersion = 0;

    scope.addCleanup(() => {
        booking = null;
        pendingRequest = null;
        form.hidden = login.hidden = read.hidden = cancel.hidden = newBooking.hidden = true;
        status.textContent = '';
        resource.replaceChildren();
        slots.replaceChildren();
        alternatives.replaceChildren();
        day.value = start.value = end.value = purpose.value = attendance.value = quantity.value = weeks.value = '';
    });

    /** 只向固定相對 API 送取同次 LIFF token，等待所有回覆 JSON 讀取或釋放。 */
    async function request(path, payload) {
        scope.assertActive();
        const token = win.liff.getIDToken();
        if (!token) return { ok: false, status: 401 };
        const headers = { Authorization: 'Bearer ' + token };
        if (!payload) return router.requestJson(win, scope, path, headers);
        headers['Content-Type'] = 'application/json';
        // 此筆逾時只中止這次傳輸，頁面仍可用原鍵確認；離頁中止並清除 pendingRequest。
        const owner = new win.AbortController();
        const abort = () => owner.abort();
        scope.signal.addEventListener('abort', abort, { once: true });
        const timer = win.setTimeout(abort, 10000);
        try {
            const response = await win.fetch(path, { method: 'POST', headers, signal: owner.signal,
                body: JSON.stringify(payload), cache: 'no-store', credentials: 'omit', redirect: 'error',
                referrerPolicy: 'no-referrer' });
            scope.assertActive();
            if (response.status === 204) return { ok: true };
            if (response.ok || response.status === 409) {
                if (response.status === 409 && !response.headers.get('Content-Type')?.includes('json')) {
                    if (response.body) await response.body.cancel();
                    return { ok: false, status: 409 };
                }
                const data = await response.json();
                scope.assertActive();
                return { ok: response.ok, status: response.status, data };
            }
            if (response.body) await response.body.cancel();
            return { ok: false, status: response.status };
        } finally {
            win.clearTimeout(timer);
            scope.signal.removeEventListener('abort', abort);
        }
    }

    /** 每頁同時間只允許單一操作，離頁和資源失效時不套用回覆。 */
    async function run(action) {
        if (busy || scope.closed) return;
        busy = true;
        try { await action(); }
        catch (_error) { if (!scope.closed) fail(503); }
        finally { busy = false; }
    }

    /** 有限失敗提示不揭露私人預約、角色或原始關聯。 */
    function fail(code) {
        login.hidden = code !== 401;
        if (pendingRequest && code !== 401) {
            status.textContent = '這筆借用結果仍在確認。請使用原申請確認結果。';
            return;
        }
        status.textContent = code === 401 ? '請登入 LINE 後查看場地。'
            : code === 409 ? '時段有衝突或申請已變動，請查最新狀態。'
            : '目前無法處理場地借用，請稍後查看。';
    }

    /** 完整候選 ID 必須唯一，同名場地可各自選擇。 */
    function publishResources(rows) {
        if (!Array.isArray(rows) || rows.length > 100) throw new Error('Invalid venue resources');
        const ids = new Set();
        const fragment = win.document.createDocumentFragment();
        for (const row of rows) {
            if (!router.isGuid(row?.id) || ids.has(row.id.toLowerCase()) ||
                typeof row.name !== 'string' || !row.name.trim() || row.name.length > 100)
                throw new Error('Invalid venue resource');
            ids.add(row.id.toLowerCase());
            const option = win.document.createElement('option');
            option.value = row.id;
            option.textContent = row.name;
            fragment.append(option);
        }
        resource.replaceChildren(fragment);
        form.hidden = rows.length === 0;
        status.textContent = form.hidden ? '目前沒有可借用的資源。' : '';
    }

    /** 權威資料是帶時區的 UTC 瞬間，以臺北時間格式顯示，不用瀏覽器機器時區。 */
    function label(at) {
        if (typeof at !== 'string' || !/(Z|[+-][0-9]{2}:[0-9]{2})$/.test(at)) throw new Error('Missing offset');
        const time = Date.parse(at);
        if (!Number.isFinite(time)) throw new Error('Invalid slot time');
        return new Date(time + 8 * 60 * 60 * 1000).toISOString().slice(0, 16).replace('T', ' ');
    }

    /** 清單以正式時段作有效識別；阻擋格只呈現不可用，不顯示任何其他預約。 */
    function publishSlots(list, rows, limit, alternative) {
        if (!Array.isArray(rows) || rows.length > limit) throw new Error('Invalid venue slots');
        const times = new Set();
        const fragment = win.document.createDocumentFragment();
        for (const row of rows) {
            const from = label(row?.startsAt);
            if (times.has(from) || (!alternative && typeof row.available !== 'boolean')) throw new Error('Invalid venue slots');
            times.add(from);
            const item = win.document.createElement('li');
            item.textContent = alternative ? from + ' ～ ' + label(row.endsAt)
                : from + (row.available ? ' 可借用' : ' 已保留或使用中');
            fragment.append(item);
        }
        list.replaceChildren(fragment);
    }

    /** 只保留權威回覆的原借用及列版本，已知狀態再開啟本人取消。 */
    function show(row) {
        if (!router.isGuid(row?.bookingId) || (booking && booking.bookingId !== row.bookingId) ||
            (pendingRequest && pendingRequest.resourceId !== row.resourceId) ||
            !['Pending', 'Approved', 'Rejected', 'Cancelled', 'Expired', 'Revoked'].includes(row.status) ||
            !Number.isInteger(row.weeklyOccurrences) || row.weeklyOccurrences < 1 || row.weeklyOccurrences > 12 ||
            !Number.isSafeInteger(row.version) || row.version < 1) throw new Error('Invalid booking reply');
        booking = row;
        form.hidden = true;
        read.hidden = false;
        cancel.hidden = row.status !== 'Pending' && row.status !== 'Approved';
        newBooking.hidden = !cancel.hidden;
        status.textContent = row.status === 'Approved' ? '場地借用已核准。'
            : row.status === 'Pending' ? '已保留時段，等待簽核。' : '這筆借用已結束。';
    }

    scope.listen(login, 'click', () => run(async () => {
        if (!login.hidden) await scope.waitFor(Promise.resolve(win.liff.login()));
    }));
    /** 清空舊選擇的占用與替代快照，遲到回覆即使遇到同樣選擇也不能重新公開。 */
    function resetAvailability() {
        selectionVersion++;
        slots.replaceChildren();
        alternatives.replaceChildren();
    }

    scope.listen(resource, 'change', resetAvailability);
    scope.listen(day, 'change', resetAvailability);
    scope.listen(get('availability'), 'click', () => run(async () => {
        if (!router.isGuid(resource.value) || !/^\d{4}-\d{2}-\d{2}$/.test(day.value)) return fail(400);
        const resourceId = resource.value, localDay = day.value, requestedVersion = selectionVersion;
        const result = await request(base + '/resources/' + resourceId + '/availability?day=' + localDay);
        if (selectionVersion !== requestedVersion || resource.value !== resourceId || day.value !== localDay) return;
        if (!result.ok) return fail(result.status);
        publishSlots(slots, result.data, 48, false);
    }));
    /** 未確認操作只保留在當前頁，鎖住輸入，重送使用相同的業務意圖與完整快照。 */
    function setPending(request) {
        pendingRequest = request;
        for (const field of entryFields) field.disabled = !!request;
        get('availability').disabled = !!request;
        submit.textContent = request ? '確認原申請' : '送出借用申請';
    }

    scope.listen(form, 'submit', event => {
        event.preventDefault();
        return run(async () => {
            if (form.hidden) return;
            const aligned = /^\d{4}-\d{2}-\d{2}T\d{2}:(00|30)$/;
            if (!pendingRequest) {
                const count = Number(weeks.value);
                if (!router.isGuid(resource.value) || !aligned.test(start.value) || !aligned.test(end.value) ||
                    end.value <= start.value || !purpose.value.trim() || !Number.isInteger(count) || count < 1 || count > 12)
                    return fail(400);
                setPending(Object.freeze({
                    operationId: win.crypto.randomUUID(), resourceId: resource.value, startsAt: start.value + ':00+08:00',
                    endsAt: end.value + ':00+08:00', purpose: purpose.value, attendance: Number(attendance.value),
                    quantity: Number(quantity.value), weeklyOccurrences: count
                }));
            }
            alternatives.replaceChildren();
            const requestedVersion = selectionVersion;
            const result = await request(base + '/bookings', pendingRequest);
            if (!result.ok) {
                if (result.status === 400 || result.status === 409) setPending(null);
                if (result.status === 409 && result.data && selectionVersion === requestedVersion)
                    publishSlots(alternatives, result.data.alternatives, 3, true);
                return fail(result.status);
            }
            show(result.data);
            setPending(null);
        });
    });
    scope.listen(read, 'click', () => run(async () => {
        if (!booking) return;
        const result = await request(base + '/bookings/' + booking.bookingId);
        if (!result.ok) return fail(result.status);
        show(result.data);
    }));
    scope.listen(cancel, 'click', () => run(async () => {
        if (!booking || cancel.hidden) return;
        const result = await request(base + '/bookings/' + booking.bookingId + '/cancel', { version: booking.version });
        if (!result.ok) return fail(result.status);
        cancel.hidden = true;
        newBooking.hidden = false;
        status.textContent = '已取消這筆借用。';
    }));
    scope.listen(newBooking, 'click', () => run(() => {
        if (newBooking.hidden || !booking) return;
        booking = null;
        setPending(null);
        resetAvailability();
        read.hidden = cancel.hidden = newBooking.hidden = true;
        form.hidden = false;
        status.textContent = '';
    }));
    void run(async () => {
        const config = await router.loadConfig(win, scope);
        if (!config) return fail(503);
        await scope.waitFor(win.liff.init({ liffId: config.liffId }));
        const resources = await request(base + '/resources');
        if (!resources.ok) return fail(resources.status);
        publishResources(resources.data);
    });
}(window));
