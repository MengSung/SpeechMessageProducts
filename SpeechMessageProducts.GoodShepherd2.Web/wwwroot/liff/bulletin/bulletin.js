/*
檔案整體說明
目的與定位：G1-9 教會公告 LIFF 的單頁控制器。借用共用 F6 初始化、同源 JSON 傳輸與頁面資源擁有者。
主要功能與流程：一次驗證至多五筆摘要的正式主鍵、標題與時間，在脫離 DOM 的候選完成後整批發布。
點擊只採本頁實際建立的按鈕對應，向固定端點重新讀取正文，並核對同一主鍵。正文及標題皆只以純文字顯示。
使用邊界與維護：帳戶及教會由伺服器驗證。不讀 URL 參數、不寫 Cookie 或 Storage，Bearer 只留在當次
讀取的區域變數及 HTTP 標頭。每次讀取前後核對同一登入，並行時只採一筆互動。離頁先取消十秒內的等待，
再移除監聽及清空畫面。返回列表重讀伺服器，未使用的回應由共用傳輸處理，錯誤只顯示固定提示。
以 Node 合成 DOM／傳輸驗證讀取隔離、重複拒絕及資源歸零，手機 LIFF 另依工作包驗收。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports)
        module.exports = factory();
    else
        void factory().startBulletinPage(root, root.LiffRouter);
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    const endpoint = '/api/gs2/bulletin';
    const dateFormat = new Intl.DateTimeFormat('zh-TW', { dateStyle: 'medium' });

    function validTitle(value) {
        return typeof value === 'string' && value.length <= 100 && value.trim().length > 0;
    }

    /** 在產生 DOM 前拒絕整批重複或形狀不完整，避免展示部分公告。 */
    function validateSummary(data, router) {
        if (!Array.isArray(data) || data.length > 5) throw new Error('Invalid bulletin list');
        const ids = new Set();
        for (const row of data) {
            if (!router.isGuid(row?.id) || !validTitle(row.title) ||
                typeof row.publishedAt !== 'string' || row.publishedAt.length > 40 ||
                !Number.isFinite(Date.parse(row.publishedAt))) throw new Error('Invalid bulletin row');
            const id = row.id.toLowerCase();
            if (ids.has(id)) throw new Error('Duplicate bulletin row');
            ids.add(id);
        }
    }

    /** 以目前頁面與本次 LINE 登入取得結果，禁止舊登入的在途結果發布。 */
    async function read(win, router, scope, path) {
        scope.assertActive();
        const token = win.liff.getIDToken();
        if (typeof token !== 'string' || !token) return { ok: false, status: 401 };
        const response = await router.requestJson(win, scope, path, { Authorization: 'Bearer ' + token });
        scope.assertActive();
        return win.liff.getIDToken() === token ? response : { ok: false, status: 401 };
    }

    /** 初始化本頁資源、事件與同一時刻唯一讀取工作。 */
    async function startBulletinPage(win, router) {
        const scope = router.createPageScope(win);
        const element = name => win.document.getElementById('bulletin-' + name);
        const list = element('list');
        const detail = element('detail');
        const title = element('title');
        const body = element('body');
        const status = element('status');
        const login = element('login');
        const retry = element('retry');
        const back = element('back');
        const buttons = new Map();
        let working = false;
        let initialized = false;

        function clear() {
            list.replaceChildren();
            buttons.clear();
            list.hidden = true;
            detail.hidden = true;
            title.textContent = '';
            body.textContent = '';
            status.textContent = '';
            login.hidden = true;
            retry.hidden = true;
            back.hidden = true;
        }

        function showFailure(code, wasDetail) {
            clear();
            if (code === 401) {
                status.textContent = '請先登入 LINE，再查看公告。';
                login.hidden = false;
            } else if (code === 403) {
                status.textContent = '目前的教會無法查看公告。';
            } else if (wasDetail) {
                status.textContent = code === 404 ? '這則公告目前無法查看。' : '無法載入全文。';
                back.hidden = false;
            } else {
                status.textContent = '無法載入公告，請稍後再試。';
                retry.hidden = false;
            }
        }

        function showSummary(data, restoreFocus) {
            validateSummary(data, router);
            const fragment = win.document.createDocumentFragment();
            for (const row of data) {
                const item = win.document.createElement('li');
                const button = win.document.createElement('button');
                const date = win.document.createElement('time');
                button.type = 'button';
                button.textContent = row.title;
                date.dateTime = row.publishedAt;
                date.textContent = dateFormat.format(new Date(row.publishedAt));
                item.append(button, date);
                fragment.append(item);
                buttons.set(button, row.id.toLowerCase());
            }
            list.replaceChildren(fragment);
            list.hidden = data.length === 0;
            status.textContent = data.length === 0 ? '目前沒有公告。' : '';
            if (restoreFocus) buttons.keys().next().value?.focus();
        }

        async function display(id, restoreFocus = false) {
            if (working || scope.closed) return;
            working = true;
            clear();
            status.textContent = id ? '正在載入全文…' : '正在載入公告…';
            try {
                const response = await read(win, router, scope, id ? endpoint + '/' + id : endpoint);
                if (!response.ok) { showFailure(response.status, Boolean(id)); return; }
                if (!id) { showSummary(response.data, restoreFocus); return; }
                const row = response.data;
                if (!router.isGuid(row?.id) || row.id.toLowerCase() !== id || !validTitle(row.title) ||
                    !(row.body === null || (typeof row.body === 'string' && row.body.length <= 4000)))
                    throw new Error('Invalid bulletin detail');
                title.textContent = row.title;
                body.textContent = row.body ?? '';
                detail.hidden = false;
                back.hidden = false;
                status.textContent = '';
                title.focus();
            } catch (_error) {
                if (!scope.closed) showFailure(500, Boolean(id));
            } finally { working = false; }
        }

        scope.addCleanup(clear);
        scope.listen(list, 'click', event => {
            const id = buttons.get(event.target);
            if (id) return display(id);
        });
        scope.listen(back, 'click', () => {
            if (back.hidden) return;
            if (scope.signal.aborted) { win.location.reload(); return; }
            return display(null, true);
        });
        scope.listen(retry, 'click', () => {
            if (retry.hidden) return;
            if (!initialized || scope.signal.aborted) { win.location.reload(); return; }
            return display(null, true);
        });
        scope.listen(login, 'click', async () => {
            if (login.hidden || login.disabled || scope.closed) return;
            login.disabled = true;
            try {
                scope.assertActive();
                await scope.waitFor(win.liff.login());
            } catch (_error) {
                if (!scope.closed) status.textContent = '目前無法登入 LINE，請稍後再試。';
            } finally { if (!scope.closed) login.disabled = false; }
        });

        try {
            const config = await router.loadConfig(win, scope);
            scope.assertActive();
            if (!config) { status.textContent = '目前尚未開放教會公告。'; return scope; }
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            scope.assertActive();
            initialized = true;
            await display(null);
        } catch (_error) {
            if (!scope.closed) showFailure(500, false);
        }
        return scope;
    }

    return Object.freeze({ startBulletinPage });
}));
