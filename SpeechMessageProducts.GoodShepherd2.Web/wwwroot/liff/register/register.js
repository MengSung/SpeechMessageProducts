/*
檔案整體說明
目的與定位：好牧人 2.0 LIFF 會友註冊的 C-048 控制器。只向固定同源端點提交當次已登入者的資料。
主要功能與流程：一般註冊先用教會代碼換取短效票證；ProxyRegistration 從原 LINE Webhook Reply 接收同一原邀請的短效密文票證，再以票證送姓名及電話。送件回覆遺失時，
同頁只能以相同票證及表單續查，確定欄位有誤時才能修正。只有 202 顯示已送出待審。
使用邊界與維護：瀏覽器的教會代碼只用於查找，配發與主體由伺服器重驗。沒有 storage、
跨頁快取或背景重送。任一時間只允許一次操作，請求最多十秒，結束時清除計時器和取消登錄。
完成、票證失效或離頁清除表單及票證，僅顯示固定訊息。離線測試以合成 LIFF 和傳輸驗證。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) {
        module.exports = factory();
    } else {
        void factory().startRegisterPage(root, root.LiffRouter);
    }
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    /** 初始化固定 LIFF、管理本頁表單與票證，離頁後不發布舊請求結果。 */
    async function startRegisterPage(win, router) {
        const scope = router.createPageScope(win);
        const element = id => win.document.getElementById('register-' + id);
        const form = element('form');
        const code = element('code');
        const codeField = element('code-field');
        const name = element('name');
        const phone = element('phone');
        const button = element('submit');
        const login = element('login');
        const status = element('status');
        let busy = false;
        let ticket = ReadInviteFragment(win);
        let inviteContinuation = ticket.length > 0;
        let submitted = null;

        if (inviteContinuation) {
            codeField.hidden = true;
            code.required = false;
            code.readOnly = true;
        }

        function clearForm() {
            ticket = '';
            submitted = null;
            code.value = '';
            name.value = '';
            phone.value = '';
            codeField.hidden = false;
            code.required = true;
            code.readOnly = false;
            name.readOnly = false;
            phone.readOnly = false;
            form.hidden = true;
        }

        scope.addCleanup(() => {
            clearForm();
            login.hidden = true;
            status.textContent = '';
        });

        /** 票證及固定端點由控制器選擇。回應用畢取消未使用的串流，傳輸不附帶 Cookie。 */
        async function post(action, payload) {
            scope.assertActive();
            const token = win.liff.getIDToken();
            if (typeof token !== 'string' || !token) return { status: 401 };
            const controller = new win.AbortController();
            const abort = () => controller.abort();
            scope.signal.addEventListener('abort', abort, { once: true });
            const timer = win.setTimeout(abort, 10000);
            try {
                const headers = { 'Content-Type': 'application/json', Authorization: 'Bearer ' + token };
                if (action === 'draft') headers['X-Registration-Ticket'] = ticket;
                const response = await win.fetch('/api/gs2/register/' + action, {
                    method: 'POST', headers, body: JSON.stringify(payload), credentials: 'omit',
                    cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer', signal: controller.signal
                });
                if (action === 'ticket' && response.status === 200) {
                    const result = await response.json();
                    return { status: 200, ticket: result?.ticket };
                }
                if (response.body) await response.body.cancel();
                return { status: response.status };
            } finally {
                win.clearTimeout(timer);
                scope.signal.removeEventListener('abort', abort);
            }
        }

        scope.listen(form, 'submit', async event => {
            event.preventDefault();
            if (busy || scope.closed || form.hidden) return;
            const draft = submitted ?? { name: name.value.trim(), phone: phone.value.trim() };
            const churchCode = code.value.trim();
            if ((!ticket && !churchCode) || !draft.name || !draft.phone) {
                status.textContent = ticket ? '請填寫姓名及聯絡電話。' : '請填寫教會代碼、姓名及聯絡電話。';
                return;
            }

            busy = true;
            button.disabled = true;
            code.readOnly = true;
            name.readOnly = true;
            phone.readOnly = true;
            status.textContent = '正在送出…';
            try {
                if (!ticket) {
                    const result = await post('ticket', { churchCode });
                    scope.assertActive();
                    if (result.status !== 200) {
                        login.hidden = result.status !== 401;
                        status.textContent = result.status === 403 ? '無法使用這個教會代碼，請向教會確認。' :
                            '目前無法驗證教會代碼，請稍後再試。';
                        return;
                    }
                    if (typeof result.ticket !== 'string' || !/^[A-Za-z0-9_-]{1,2048}$/.test(result.ticket))
                        throw new Error('Invalid registration ticket');
                    ticket = result.ticket;
                }

                submitted = draft;
                const result = await post('draft', submitted);
                scope.assertActive();
                if (result.status === 202) {
                    clearForm();
                    status.textContent = '已送出註冊資料，請等候教會審核。';
                } else if (result.status === 400) {
                    submitted = null;
                    status.textContent = '請檢查姓名及聯絡電話。';
                } else if (result.status === 401 || result.status === 403) {
                    clearForm();
                    status.textContent = '這次送件無法繼續，請向教會確認是否收到資料。';
                } else {
                    status.textContent = '尚未確認送件結果，可重送本次資料。';
                }
            } catch (_error) {
                if (!scope.closed) status.textContent = submitted ? '尚未確認送件結果，可重送本次資料。' :
                    '目前無法驗證教會代碼，請稍後再試。';
            } finally {
                busy = false;
                if (!scope.closed) {
                    button.disabled = false;
                    code.readOnly = Boolean(ticket);
                    name.readOnly = submitted !== null;
                    phone.readOnly = submitted !== null;
                }
            }
        });

        scope.listen(login, 'click', async () => {
            login.disabled = true;
            try { await scope.waitFor(win.liff.login()); }
            catch (_error) {
                if (!scope.closed) status.textContent = '目前無法登入 LINE，請稍後再試。';
            } finally { if (!scope.closed) login.disabled = false; }
        });

        try {
            const config = await router.loadConfig(win, scope);
            if (!config) {
                status.textContent = '目前尚未開放會友註冊。';
                return scope;
            }
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            scope.assertActive();
            if (!win.liff.getIDToken()) {
                login.hidden = false;
                status.textContent = '請先登入 LINE。';
            } else {
                form.hidden = false;
                status.textContent = inviteContinuation ? '邀請已驗證，請填寫姓名及聯絡電話。' : '';
            }
        } catch (_error) {
            if (!scope.closed) status.textContent = '無法開啟會友註冊，請稍後再試。';
        }
        return scope;
    }

    /** 讀取一次性 fragment 票證後立刻清除位址列，避免其進入 HTTP 請求、Referer 或後續瀏覽歷史。 */
    function ReadInviteFragment(win) {
        const hash = win.location?.hash;
        if (typeof hash !== 'string' || hash.length === 0) return '';
        let ticket = '';
        try {
            const values = new URLSearchParams(hash.slice(1)).getAll('invite');
            if (values.length === 1 && /^[A-Za-z0-9_-]{1,2048}$/.test(values[0])) ticket = values[0];
        } catch (_error) {
            ticket = '';
        }
        if (typeof win.history?.replaceState === 'function')
            win.history.replaceState(null, '', win.location.pathname + win.location.search);
        return ticket;
    }

    return { startRegisterPage };
}));
