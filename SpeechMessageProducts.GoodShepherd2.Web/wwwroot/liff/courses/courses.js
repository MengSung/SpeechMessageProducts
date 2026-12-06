/*
 * 檔案整體說明
 * 目的與定位：管理 G2-5 會友 LIFF 課程清單及同一報名 API，宮格與 Flex 入口共用。
 * 主要流程：先向同源載入正式 LIFF 設定，再核身取得候選。整份候選通過唯一主鍵、數量與欄位檢查才發布。
 * 選取課程只提交官方候選識別，報名與原付款狀態以正式受保護 API 回應為準。
 * 使用邊界與維護：不保存 ID token、Cookie、localStorage、教會或會友識別。報名與查證不自動重試。
 * 生命週期：共用頁面 scope 擁有 abort、點擊監聽及十秒期限；離頁時清空資料並移除操作。
 * 付款僅接受固定 HTTPS 沙箱來源，原單未知或傳輸失敗時保留本人查證，無自動重送及重新付款提示。實機手機與支付依工作包驗收。
 */
(function (win) {
    'use strict';
    const router = win.LiffRouter;
    const scope = router.createPageScope(win);
    const list = win.document.getElementById('course-list');
    const status = win.document.getElementById('course-status');
    const login = win.document.getElementById('course-login');
    const checkout = win.document.getElementById('course-checkout');
    const check = win.document.getElementById('course-payment-status');
    let running = false;
    let original = null;
    let attempted = false;

    scope.addCleanup(() => {
        list.replaceChildren();
        status.textContent = '';
        login.hidden = true;
        checkout.hidden = true;
        check.hidden = true;
        original = null;
    });

    /** token 僅在同一函式內送到固定同源 API，無轉址、cookie、快取及背景重送。 */
    async function request(url, method) {
        scope.assertActive();
        const value = win.liff.getIDToken();
        if (typeof value !== 'string' || value.length === 0) return { status: 401 };
        const headers = { Authorization: 'Bearer ' + value };
        if (method === 'GET') return router.requestJson(win, scope, url, headers);
        return scope.waitFor((async () => {
            const response = await win.fetch(url, { method, headers, signal: scope.signal,
                credentials: 'omit', cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer' });
            scope.assertActive();
            if (!response.ok) {
                if (response.body) await response.body.cancel();
                return { status: response.status };
            }
            const data = await response.json();
            scope.assertActive();
            return { status: response.status, data };
        })());
    }

    /** 請求不明時只保留中性描述，禁止依 503 或傳輸故障推論沒有報名或要求重付。 */
    function showFailure(code) {
        login.hidden = code !== 401;
        status.textContent = code === 401 ? '請先登入 LINE。'
            : code === 403 ? '請先確認目前選擇的教會。'
            : code === 409 ? '課程名額已滿。'
            : code === 404 ? '目前無法報名此課程。'
            : '目前無法確認結果，請稍後查看。';
    }

    /** 一律核對同一已驗身分的原報名；有疑義時關閉建單，只保留查詢。 */
    async function readPayment() {
        checkout.hidden = true;
        const result = await request(original + '/payment-status', 'POST');
        scope.assertActive();
        if (result.status !== 200) return showFailure(result.status);
        if (result.data?.enrollmentId !== original.split('/').pop()) throw new Error('Invalid payment identity');
        switch (result.data.status) {
        case 'NotSubmitted':
            status.textContent = attempted ? '付款確認中，請稍後查看。' : '已保留名額，付款尚未完成。';
            checkout.hidden = result.data.canStart !== true || attempted;
            break;
        case 'Confirmed':
            status.textContent = '付款已確認。';
            check.hidden = true;
            break;
        case 'Cancelled':
            status.textContent = '這筆報名已取消。';
            check.hidden = true;
            break;
        case 'Rejected':
            status.textContent = '銀行已拒絕這筆付款。';
            check.hidden = true;
            break;
        default:
            status.textContent = '付款確認中，請稍後查看。';
        }
    }

    /** 操作不排隊，主動查詢及建單共用當前頁面唯一的執行狀態。 */
    scope.listen(check, 'click', async () => {
        if (running || !original || check.hidden || scope.closed) return;
        running = true;
        try { await readPayment(); }
        catch (_error) { if (!scope.closed) showFailure(503); }
        finally { running = false; }
    });

    /** 只送一次原單；回覆遺失時維持查詢，不重新開啟付款按鈕。 */
    scope.listen(checkout, 'click', async () => {
        if (running || !original || attempted || checkout.hidden || scope.closed) return;
        running = true;
        attempted = true;
        checkout.hidden = true;
        status.textContent = '付款確認中，請稍後查看。';
        try {
            const result = await request(original + '/checkout', 'POST');
            scope.assertActive();
            if (result.status !== 200 || result.data?.status !== 'Pending' ||
                result.data.enrollmentId !== original.split('/').pop() ||
                typeof result.data.paymentPage !== 'string' || result.data.paymentPage.length > 2048) return;
            const target = new win.URL(result.data.paymentPage);
            if (target.origin === 'https://sandbox.sinopac.com' && !target.username && !target.password &&
                !target.hash && target.pathname !== '/') win.location.assign(target.href);
        } catch (_error) { /* 結果仍需由原單查證。 */ }
        finally { running = false; }
    });

    /** 同頁只容許一個操作，離頁後不更新 DOM。 */
    async function enroll(course, button) {
        if (running || scope.closed) return;
        running = true;
        button.disabled = true;
        checkout.hidden = true;
        check.hidden = true;
        try {
            const result = await request('/api/courses/' + course.id + '/enroll', 'POST');
            scope.assertActive();
            if (result.status !== 200) { showFailure(result.status); return; }
            if (!result.data || !router.isGuid(result.data.enrollmentId)) throw new Error('Invalid enrollment response');
            const state = result.data.status;
            const enrolled = '/api/courses/enrollments/' + result.data.enrollmentId;
            if (enrolled !== original) attempted = false;
            original = enrolled;
            if (state === 'Unpaid') {
                check.hidden = false;
                await readPayment();
            } else if (state === 'AwaitingApproval') status.textContent = '已送出報名，等待審核。';
            else if (state === 'Enrolled') status.textContent = '報名成功。';
            else if (state === 'Cancelled') status.textContent = '這筆報名已取消。';
            else throw new Error('Invalid enrollment state');
        } catch (_error) {
            if (!scope.closed) showFailure(503);
        } finally {
            if (!scope.closed) button.disabled = false;
            running = false;
        }
    }

    /** 候選的每個正式 ID 唯一才可建立可點擊的離線 DOM，不從學員或課名派生身分。 */
    function publish(rows) {
        if (!Array.isArray(rows) || rows.length > 100) throw new Error('Invalid course list');
        const ids = new Set();
        for (const row of rows) {
            if (!row || !router.isGuid(row.id) || ids.has(row.id.toLowerCase()) ||
                typeof row.name !== 'string' || !row.name.trim() || row.name.length > 120 ||
                !Number.isSafeInteger(row.feeTwd) || row.feeTwd < 0 || row.feeTwd > 2000000)
                throw new Error('Invalid course row');
            ids.add(row.id.toLowerCase());
        }
        const fragment = win.document.createDocumentFragment();
        for (const row of rows) {
            const item = win.document.createElement('li');
            const title = win.document.createElement('p');
            title.textContent = row.name + ' · ' + (row.feeTwd === 0 ? '免費' : 'NT$ ' + row.feeTwd);
            const button = win.document.createElement('button');
            button.type = 'button';
            button.textContent = '我要報名';
            scope.listen(button, 'click', () => enroll(row, button));
            item.append(title, button);
            fragment.append(item);
        }
        list.replaceChildren(fragment);
        status.textContent = rows.length === 0 ? '目前沒有開放報名的課程。' : '';
    }

    scope.listen(login, 'click', async () => {
        if (login.hidden || login.disabled || scope.closed) return;
        login.disabled = true;
        try { await scope.waitFor(Promise.resolve(win.liff.login())); }
        catch (_error) { if (!scope.closed) showFailure(503); }
        finally { if (!scope.closed) login.disabled = false; }
    });

    void (async () => {
        try {
            const config = await router.loadConfig(win, scope);
            if (!config) { showFailure(503); return; }
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            const response = await request('/api/courses', 'GET');
            scope.assertActive();
            if (response.status !== 200) { showFailure(response.status); return; }
            publish(response.data);
        } catch (_error) {
            if (!scope.closed) showFailure(503);
        }
    })();
}(window));
