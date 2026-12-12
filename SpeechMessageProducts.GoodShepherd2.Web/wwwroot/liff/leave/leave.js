/*
 * 檔案整體說明
 * 目的與定位：管理 G3-4 同工 LIFF 請假、同步狀態與附件上傳，先取得已驗證的當次選項。
 * 主要功能與流程：從 F6 固定來源取得身分後讀同教會選項，完整檢核穩定識別且同名不同 ID 保留。
 * 依正式請假 ID 讀原案、上傳附件，檔案不變時手動重送沿用當次鍵，傳輸禁自動重試與快取。伺服器驗證本人、假別、代理、時數與附件。
 * 使用邊界與維護：不保存 ID token、附件或個資於瀏覽器儲存。附件不上傳檔名、不產公開檔案 URI。
 * 資源與驗證：共用停止 signal 與十秒期限控制一次 I/O。離頁清除檔案欄位、身分相關選項及 listener，
 * 離線驗證路由和拒絕語意，手機與檔案正式讀回另驗。
 */
(function (win) {
    'use strict';
    const router = win.LiffRouter;
    const scope = router.createPageScope(win);
    const get = name => win.document.getElementById('leave-' + name);
    const form = get('form'), status = get('status'), login = get('login'), refresh = get('refresh'),
        types = get('type'), deputies = get('deputy'), starts = get('start'), ends = get('end'),
        upload = get('attachment-form'), attachment = get('attachment');
    const base = '/api/leave';
    let current = null;
    let pending = false;
    let attachmentOperation = null;

    scope.addCleanup(() => {
        current = null;
        attachmentOperation = null;
        form.hidden = refresh.hidden = upload.hidden = login.hidden = true;
        status.textContent = '';
        types.replaceChildren();
        deputies.replaceChildren();
        attachment.value = starts.value = ends.value = '';
    });

    /** 不跨來源送 Bearer，完成或取消前由當次 scope 持有 response。 */
    async function request(path, method = 'GET', body, media, idempotencyKey) {
        scope.assertActive();
        const token = win.liff.getIDToken();
        if (!token) return { ok: false, status: 401 };
        const headers = { Authorization: 'Bearer ' + token };
        if (method === 'GET') return router.requestJson(win, scope, path, headers);
        if (media) headers['Content-Type'] = media;
        if (idempotencyKey) headers['Idempotency-Key'] = idempotencyKey;
        return scope.waitFor((async () => {
            const response = await win.fetch(path, { method, headers, body, signal: scope.signal,
                cache: 'no-store', credentials: 'omit', redirect: 'error', referrerPolicy: 'no-referrer' });
            if (!response.ok) {
                if (response.body) await response.body.cancel();
                return { ok: false, status: response.status };
            }
            const data = await response.json();
            scope.assertActive();
            return { ok: true, status: response.status, data };
        })());
    }

    /** 單操作進行，降級原因用有限提示，頁面關閉時不發布遲到的結果。 */
    async function run(action) {
        if (pending || scope.closed) return;
        pending = true;
        try { await action(); }
        catch (_error) { if (!scope.closed) fail(503); }
        finally { pending = false; }
    }

    /** 只使用固定回覆語意，敏感權限、申請原因與附件路徑皆不進入提示。 */
    function fail(code) {
        login.hidden = code !== 401;
        status.textContent = code === 401 ? '請先登入 LINE。'
            : code === 403 ? '目前無法使用請假功能。'
            : code === 409 ? '請核對請假時段、代理或可用額度。'
            : code === 413 ? '附件大小不得超過 5 MiB。'
            : '暫時無法確認，請稍後查看。';
    }

    /** 只發布已完整驗證且無重複主鍵的選項，name 僅用於顯示。 */
    function options(rows, maximum, key, label, validKey) {
        if (!Array.isArray(rows) || rows.length > maximum) throw new Error('Invalid leave options');
        const fragment = win.document.createDocumentFragment();
        const ids = new Set();
        for (const row of rows) {
            if (!row || !validKey(row[key]) || ids.has(row[key].toLowerCase()) ||
                typeof row[label] !== 'string' || !row[label].trim() || row[label].length > 120)
                throw new Error('Invalid leave option');
            ids.add(row[key].toLowerCase());
            const node = win.document.createElement('option');
            node.value = row[key];
            node.textContent = row[label];
            fragment.append(node);
        }
        return fragment;
    }

    /** 回覆的請假單要吻合本次可讀案件，狀態改變後立即關閉上傳能力。 */
    function show(row) {
        if (!router.isGuid(row?.requestId) || (current && row.requestId !== current) ||
            !Number.isSafeInteger(row.totalMinutes) || row.totalMinutes < 0) throw new Error('Invalid leave request');
        current = row.requestId;
        form.hidden = true;
        refresh.hidden = false;
        upload.hidden = row.status !== 'Pending';
        if (upload.hidden) {
            attachmentOperation = null;
            attachment.value = '';
        }
        status.textContent = row.status === 'Approved' ? '請假已核准。'
            : row.status === 'Rejected' ? '請假已退回。' : '請假已送出，等待簽核。';
        status.textContent += ' 本單共 ' + row.totalMinutes + ' 分鐘。';
    }

    scope.listen(login, 'click', () => run(async () => {
        if (!login.hidden) await scope.waitFor(Promise.resolve(win.liff.login()));
    }));
    scope.listen(refresh, 'click', () => run(async () => {
        if (!current) return;
        const result = await request(base + '/requests/' + current);
        if (!result.ok) return fail(result.status);
        show(result.data);
    }));
    scope.listen(form, 'submit', event => {
        event.preventDefault();
        return run(async () => {
            if (form.hidden) return;
            if (!types.value || !router.isGuid(deputies.value) || !starts.value || starts.value >= ends.value)
                return fail(409);
            const result = await request(base + '/requests', 'POST', JSON.stringify({
                leaveTypeCode: types.value, deputyContactId: deputies.value,
                startsAtLocal: starts.value, endsAtLocal: ends.value
            }), 'application/json');
            if (!result.ok) return fail(result.status);
            starts.value = ends.value = '';
            show(result.data);
        });
    });
    scope.listen(attachment, 'change', () => { attachmentOperation = null; });
    scope.listen(upload, 'submit', event => {
        event.preventDefault();
        return run(async () => {
            if (upload.hidden || !current) return;
            const file = attachment.files?.[0];
            if (!file || file.size < 1 || file.size > 5 * 1024 * 1024) return fail(413);
            attachmentOperation ??= win.crypto.randomUUID();
            const result = await request(base + '/requests/' + current + '/attachments', 'POST',
                file, 'application/octet-stream', attachmentOperation);
            if (!result.ok) return fail(result.status);
            if (!router.isGuid(result.data?.attachmentId)) throw new Error('Invalid leave attachment reply');
            attachmentOperation = null;
            attachment.value = '';
            status.textContent = '附件已上傳。';
        });
    });
    void run(async () => {
        const config = await router.loadConfig(win, scope);
        if (!config) return fail(503);
        await scope.waitFor(win.liff.init({ liffId: config.liffId }));
        const result = await request(base + '/options');
        if (!result.ok) return fail(result.status);
        const typeOptions = options(result.data.types, 64, 'code', 'name',
            code => typeof code === 'string' && code.length <= 32 && code.trim().length > 0);
        const deputyOptions = options(result.data.deputies, 200, 'id', 'displayName', router.isGuid);
        types.replaceChildren(typeOptions);
        deputies.replaceChildren(deputyOptions);
        form.hidden = result.data.types.length === 0 || result.data.deputies.length === 0;
        status.textContent = form.hidden ? '目前沒有可使用的假別或代理人。' : '';
    });
}(window));
