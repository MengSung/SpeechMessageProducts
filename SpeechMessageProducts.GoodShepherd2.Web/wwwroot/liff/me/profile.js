/*
檔案整體說明
目的與定位：G1-7 本人資料 LIFF 控制器，借用共用初始化、同源請求與頁面資源擁有者。
主要功能與流程：向固定本人端點讀取資料，驗證全部欄位後以純文字一次呈現。缺值顯示未填寫，
拒絕時只顯示固定訊息。重新載入會重新核身。
使用邊界與維護：網址不提供教會或會友識別。Token 只活在當次讀取函式，回應前後比較同一登入。
離頁中止等待、移除監聽及清空畫面，不寫 storage 或 cookie。合成測試驗證登入變更與離頁清理。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports)
        module.exports = factory();
    else
        void factory().startProfilePage(root, root.LiffRouter);
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    const limits = Object.freeze({ churchName: 200, fullName: 160, phone: 50, group: 200, commitment: 200,
        birthday: 10, anniversary: 10 });

    function validate(data) {
        if (!data || typeof data !== 'object' || Object.keys(data).length !== Object.keys(limits).length)
            throw new Error('Invalid member profile');
        for (const [name, max] of Object.entries(limits)) {
            const value = data[name];
            if (value === null && name !== 'churchName' && name !== 'fullName') continue;
            if (typeof value !== 'string' || !value.trim() || value.length > max)
                throw new Error('Invalid member field');
            if ((name === 'birthday' || name === 'anniversary') && !/^\d{4}-\d{2}-\d{2}$/.test(value))
                throw new Error('Invalid member date');
        }
    }

    async function startProfilePage(win, router) {
        const scope = router.createPageScope(win);
        const element = name => win.document.getElementById('profile-' + name);
        const values = element('values');
        const status = element('status');
        const login = element('login');
        const retry = element('retry');
        function clear() {
            values.hidden = true;
            for (const name of Object.keys(limits)) element(name).textContent = '';
            status.textContent = '';
            login.hidden = true;
            retry.hidden = true;
        }
        scope.addCleanup(clear);
        scope.listen(retry, 'click', () => {
            if (!retry.hidden && !scope.closed) win.location.reload();
        });
        scope.listen(login, 'click', async () => {
            if (login.hidden || login.disabled || scope.closed) return;
            login.disabled = true;
            try {
                await scope.waitFor(win.liff.login());
            } catch (_error) {
                if (!scope.closed) status.textContent = '目前無法登入 LINE，請稍後再試。';
            } finally {
                if (!scope.closed) login.disabled = false;
            }
        });
        try {
            const config = await router.loadConfig(win, scope);
            scope.assertActive();
            if (!config) { status.textContent = '目前無法載入個人資料。'; retry.hidden = false; return scope; }
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            scope.assertActive();
            const token = win.liff.getIDToken();
            const response = typeof token === 'string' && token
                ? await router.requestJson(win, scope, '/api/gs2/me', { Authorization: 'Bearer ' + token })
                : { ok: false, status: 401 };
            scope.assertActive();
            if (response.status === 401 || win.liff.getIDToken() !== token) {
                status.textContent = '請登入 LINE 後查看資料。';
                login.hidden = false;
                return scope;
            }
            if (response.status === 403) {
                status.textContent = '目前無法確認您的教會綁定。';
                return scope;
            }
            if (!response.ok) throw new Error('Profile unavailable');
            validate(response.data);
            for (const name of Object.keys(limits)) element(name).textContent = response.data[name] ?? '未填寫';
            status.textContent = '';
            values.hidden = false;
        } catch (_error) {
            if (!scope.closed) {
                clear();
                status.textContent = '無法載入個人資料，請稍後再試。';
                retry.hidden = false;
            }
        }
        return scope;
    }
    return Object.freeze({ startProfilePage });
}));
