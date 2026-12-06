/*
 * 檔案整體說明
 * 目的與定位：G2-6 會友奉獻操作與既有原單讀回，先查原案，再決定是否提供首次付款。
 * 主要流程：初始化 LIFF 及同源 API、完整核對類別；逾時、回跳無幣別或缺付款頁時只保留原單查詢。
 * 信任與資料邊界：教會和會友由伺服器決定，頁面資料僅存於當次 scope，不寫瀏覽器儲存、Cookie 或診斷。
 * 生命週期：共用 scope 擁有唯一取消信號、listener 及十秒期限。離頁清除按鈕、表單、當次識別與請求。
 * 失敗與驗證：拒絕重複類別主鍵、錯誤付款來源與未知後再送出。Node 合成測試覆蓋重載、付款缺頁與連點。
 */
(function (win) {
    'use strict';
    const router = win.LiffRouter;
    const scope = router.createPageScope(win);
    const element = key => win.document.getElementById('offering-' + key);
    const status = element('status'), login = element('login'), form = element('form'),
        category = element('category'), amount = element('amount'), note = element('note'),
        checkout = element('checkout'), check = element('check'), add = element('new');
    const base = '/api/offerings';
    let draft = null;
    let predecessor = null;
    let attempted = false;
    let pending = false;

    /** 若操作回覆失聯，將資料留在伺服器權威，不在瀏覽器保存原單資訊以外的衍生狀態。 */
    function resetView() {
        form.hidden = checkout.hidden = check.hidden = add.hidden = true;
    }

    scope.addCleanup(() => {
        resetView();
        draft = predecessor = null;
        status.textContent = '';
        amount.value = note.value = category.value = '';
        category.replaceChildren?.();
    });

    /** 每次取當下 token，限固定同源、禁快取及轉址，所有回應等待至消費或釋放。 */
    async function request(path, method = 'GET', payload) {
        scope.assertActive();
        const token = win.liff.getIDToken();
        if (!token) return { status: 401, ok: false };
        const headers = { Authorization: 'Bearer ' + token };
        if (method === 'GET') return router.requestJson(win, scope, path, headers);
        if (payload) headers['Content-Type'] = 'application/json';
        return scope.waitFor((async () => {
            const response = await win.fetch(path, { method, headers, signal: scope.signal,
                credentials: 'omit', cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer',
                body: payload ? JSON.stringify(payload) : undefined });
            if (!response.ok) {
                if (response.body) await response.body.cancel();
                return { ok: false, status: response.status };
            }
            const data = await response.json();
            scope.assertActive();
            return { ok: true, status: response.status, data };
        })());
    }

    /** 未登入可重啟登入，其他錯誤只呈現同一確認訊息，保持原單查詢。 */
    function failed(code) {
        resetView();
        login.hidden = code !== 401;
        check.hidden = code === 401;
        status.textContent = code === 401 ? '請登入 LINE 後查看奉獻。' : '奉獻狀態尚待確認，請查看原單。';
    }

    /** 候選必須完整且正式主鍵唯一才一次發布，顯示字串不作資料身分。 */
    async function showForm(previous) {
        const reply = await request(base + '/categories');
        if (!reply.ok) return failed(reply.status);
        if (!Array.isArray(reply.data) || reply.data.length > 200) throw new Error('Invalid offering categories');
        const ids = new Set();
        const fragment = win.document.createDocumentFragment();
        for (const item of reply.data) {
            if (!router.isGuid(item?.id) || typeof item.name !== 'string' || !item.name.trim() ||
                ids.has(item.id.toLowerCase())) throw new Error('Invalid offering category');
            ids.add(item.id.toLowerCase());
            const option = win.document.createElement('option');
            option.value = item.id;
            option.textContent = item.name;
            fragment.append(option);
        }
        category.replaceChildren(fragment);
        predecessor = previous;
        amount.value = note.value = '';
        form.hidden = ids.size === 0;
        add.hidden = true;
        status.textContent = ids.size === 0 ? '目前沒有開放奉獻類別。' : '';
    }

    /** 依權威目前狀態，只有仍未送出且未曾點擊付款時提供首次付款。 */
    function showOrder(order, expected) {
        if (!router.isGuid(order?.draftId) || (expected && order.draftId !== expected)) throw new Error('Invalid draft');
        if (draft !== order.draftId) attempted = false;
        draft = order.draftId;
        resetView();
        if (order.status === 'Paid') {
            status.textContent = '奉獻付款已確認。';
            add.hidden = false;
            return;
        }
        status.textContent = order.status === 'Prepared' && !attempted ? '已保留這筆奉獻。' : '付款確認中，請稍後查看。';
        check.hidden = false;
        checkout.hidden = order.status !== 'Prepared' || order.canStart !== true || attempted;
    }

    /** 首次開啟先讀權威目前原案；只有確定不存在才顯示新表單。 */
    async function readOrder(id) {
        const reply = await request(base + '/card/' + (id || 'current'));
        if (reply.status === 404 && !id) return showForm(null);
        if (!reply.ok) return failed(reply.status);
        showOrder(reply.data, id);
    }

    /** 不排隊、不將事件保留跨頁，同一時間只允許一個操作更新畫面。 */
    async function run(action) {
        if (pending || scope.closed) return;
        pending = true;
        try { await action(); }
        catch (_error) { if (!scope.closed) failed(503); }
        finally { pending = false; }
    }

    scope.listen(login, 'click', () => run(async () => {
        if (!login.hidden) await scope.waitFor(Promise.resolve(win.liff.login()));
    }));
    scope.listen(check, 'click', () => run(async () => {
        if (!check.hidden) await readOrder(draft);
    }));
    scope.listen(add, 'click', () => run(async () => {
        if (!add.hidden && draft) await showForm(draft);
    }));
    scope.listen(form, 'submit', event => {
        event.preventDefault();
        return run(async () => {
            if (form.hidden) return;
            const value = Number(amount.value);
            if (!router.isGuid(category.value) || !Number.isSafeInteger(value) || value < 1 || value > 2000000 ||
                note.value.length > 120) {
                status.textContent = '請核對類別與奉獻金額。';
                return;
            }
            const previous = predecessor;
            draft = null;
            form.hidden = true;
            const reply = await request(base + '/card', 'POST',
                { categoryId: category.value, amount: value, note: note.value || null, previousSettledDraftId: previous });
            amount.value = note.value = '';
            if (!reply.ok) return failed(reply.status);
            showOrder(reply.data, null);
        });
    });
    scope.listen(checkout, 'click', () => run(async () => {
        if (checkout.hidden || attempted || !draft) return;
        attempted = true;
        checkout.hidden = true;
        status.textContent = '付款確認中，請稍後查看。';
        const reply = await request(base + '/card/' + draft + '/checkout', 'POST');
        if (!reply.ok) return failed(reply.status);
        showOrder(reply.data, draft);
        if (reply.data.status !== 'Unknown' || typeof reply.data.paymentPage !== 'string' ||
            reply.data.paymentPage.length > 2048) return;
        const target = new win.URL(reply.data.paymentPage);
        if (target.origin === 'https://sandbox.sinopac.com' && target.pathname !== '/' &&
            !target.username && !target.password && !target.hash) win.location.assign(target.href);
    }));

    void run(async () => {
        const config = await router.loadConfig(win, scope);
        if (!config) return failed(503);
        await scope.waitFor(win.liff.init({ liffId: config.liffId }));
        await readOrder(null);
    });
}(window));
