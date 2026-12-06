/*
檔案整體說明
目的與定位：G3-3 服事排班管理 LIFF 控制器，以 F6 同源請求查閱及發布本次已核對的正式班表。
主要功能與流程：完整校驗班表、正十進位版次、狀態白名單及名額正式 ID；合法同名與不同 ID 保留。
以 DOM textContent 發布分離候選。發布採已讀原班表及原版次，超時或未知只允許重送完全相同表單供原作業對帳。
使用邊界與維護：沒有 Storage、cookie、教會或人員參數。伺服器每次重新授權及驗 F8、原配發與列版次。
頁面唯一 owner 只保存目前登入主體與當次資料，子請求至多一個在途。bearer 只在單次請求借用。
頁面離開、登入失效、換人、401 或 403 均中止子工作、清除班表、版次與未明決定。離線測試注入晚到與格式故障。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) module.exports = factory();
    else void factory().startServicePage(root, root.LiffRouter);
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    const base = '/api/gs2/admin/service/schedules';
    const maximumVersion = '9223372036854775807';
    const states = new Map([
        [1, '草稿'], [2, '待回覆'], [3, '已接受'], [4, '遞補中'], [5, '缺口'], [6, '已完成'], [7, '已取消']
    ]);

    /** 正版次在字串空間驗上限與形狀，保留 JavaScript 無法精確表示的 Int64。 */
    function validVersion(value) {
        return typeof value === 'string' && value.length > 0 && value.length <= maximumVersion.length &&
            value[0] !== '0' && !/[^0-9]/.test(value) && (value.length < maximumVersion.length || value <= maximumVersion);
    }

    /** 正式 D 格式值不能因正規式尾端允許換行而成為不同的識別。 */
    function validGuid(router, value) {
        return typeof value === 'string' && value.length === 36 && router.isGuid(value);
    }

    /** 只接受 API 的正式班表及列契約，完整檢查後才交投影。 */
    function prepareDashboard(router, data, requested) {
        if (!validGuid(router, data?.scheduleId) || data.scheduleId.toLowerCase() !== requested ||
            Object.keys(data).length !== 4 || typeof data.published !== 'boolean' ||
            !validVersion(data.rowVersion) || !Array.isArray(data.slots) || data.slots.length > 200)
            throw new Error('服事班表資料無效');
        const seen = new Set();
        const rows = [];
        for (const row of data.slots) {
            if (!validGuid(router, row?.id) || Object.keys(row).length !== 4 || !states.has(row.state) ||
                !validVersion(row.rowVersion) || typeof row.roleName !== 'string' ||
                !row.roleName.trim() || row.roleName.length > 100 || /[\x00-\x1f\x7f]/.test(row.roleName))
                throw new Error('服事名額資料無效');
            const id = row.id.toLowerCase();
            if (seen.has(id)) throw new Error('服事名額識別重複');
            seen.add(id);
            rows.push({ name: row.roleName, state: states.get(row.state) });
        }
        return { scheduleId: requested, published: data.published, rowVersion: data.rowVersion, rows };
    }

    /** 一個頁面 owner 及至多一個子請求，進出操作都核對當下身分。 */
    async function startServicePage(win, router) {
        const scope = router.createPageScope(win);
        const node = key => win.document.getElementById('service-' + key);
        const field = Object.fromEntries(['status', 'login', 'content', 'lookup', 'schedule-id', 'read', 'result',
            'publication', 'rows', 'confirm-form', 'confirm', 'publish', 'retry'].map(key => [key, node(key)]));
        const scheduleInput = field['schedule-id'];
        const confirmationForm = field['confirm-form'];
        let subject;
        let current;
        let pending;
        let requestOwner;
        let busy = false;

        function clearDashboard() {
            current = undefined;
            field.rows.replaceChildren();
            field.publication.textContent = '';
            field.result.hidden = true;
            confirmationForm.hidden = true;
            field.confirm.checked = false;
            field.publish.disabled = true;
        }

        scope.addCleanup(() => {
            requestOwner?.dispose();
            subject = undefined;
            pending = undefined;
            clearDashboard();
            scheduleInput.value = '';
            field.retry.hidden = true;
            field.login.hidden = true;
            field.content.hidden = true;
            field.status.textContent = '';
        });

        function signedInToken() {
            const token = win.liff.getIDToken();
            return typeof token === 'string' && token.length > 0 && token.length <= 16384 &&
                !/[^\x21-\x2b\x2d-\x7e]/.test(token) &&
                subject && subject === win.liff.getDecodedIDToken()?.sub ? token : null;
        }

        function stopForAuthority(status) {
            if (status !== 401 && status !== 403) return false;
            scope.dispose();
            field.status.textContent = status === 403 ? '目前無權讀取或發布此班表。' : '登入已變更，請重新開啟此頁。';
            return true;
        }

        function checkLogin() {
            if (subject && !signedInToken()) stopForAuthority(401);
        }

        scope.listen(win, 'focus', checkLogin);
        scope.listen(win.document, 'visibilitychange', () => {
            if (win.document.visibilityState === 'visible') checkLogin();
        });

        scope.listen(field.login, 'click', async () => {
            if (scope.closed || field.login.hidden || field.login.disabled) return;
            field.login.disabled = true;
            try { await scope.waitFor(win.liff.login()); }
            catch (_error) { if (!scope.closed) field.status.textContent = '目前無法登入 LINE。'; }
            finally { if (!scope.closed) field.login.disabled = false; }
        });

        /** 每次 API 都只借用最新 ID token；回應途中換人或換 token 不能讓原資料落到目前畫面。 */
        async function request(path, body) {
            scope.assertActive();
            const token = signedInToken();
            if (!token) return { status: 401 };
            const owner = router.createPageScope(win);
            requestOwner = owner;
            try {
                return await owner.waitFor((async () => {
                    const headers = { Authorization: 'Bearer ' + token };
                    if (body) headers['Content-Type'] = 'application/json';
                    const response = await win.fetch(path, {
                        method: body ? 'POST' : 'GET', headers, body, cache: 'no-store', credentials: 'omit',
                        redirect: 'error', referrerPolicy: 'no-referrer', signal: owner.signal
                    });
                    owner.assertActive();
                    const status = token === signedInToken() ? response.status : 401;
                    if (status === 401 || status === 403) return { status };
                    let data;
                    if (!body && status === 200) data = await response.json();
                    else if (response.body) await response.body.cancel();
                    owner.assertActive();
                    return token === signedInToken() ? { status, data } : { status: 401 };
                })());
            } catch (error) {
                if (!scope.closed && token !== signedInToken()) return { status: 401 };
                throw error;
            } finally {
                owner.dispose();
                requestOwner = undefined;
            }
        }

        function updateControls() {
            const locked = busy || Boolean(pending);
            scheduleInput.disabled = locked;
            field.read.disabled = locked;
            field.confirm.disabled = locked;
            field.publish.disabled = locked || !current || current.published || !field.confirm.checked;
            field.retry.hidden = !pending;
            field.retry.disabled = busy;
        }

        /** 同一頁一次執行一個互動，關閉後不能重作或保留舊互動狀態。 */
        async function run(action) {
            if (scope.closed || busy || field.content.hidden) return;
            busy = true;
            updateControls();
            try { await action(); }
            finally {
                busy = false;
                if (!scope.closed) updateControls();
            }
        }

        /** 讀取先撤下舊資料，只有完整且與本次班表相符的投影可在同一步發布。 */
        async function load(scheduleId, notice = '') {
            scheduleInput.value = scheduleId;
            clearDashboard();
            field.status.textContent = notice + '正在讀取班表…';
            try {
                const result = await request(base + '/' + scheduleId + '/dashboard');
                scope.assertActive();
                if (stopForAuthority(result.status)) return;
                if (result.status !== 200) throw new Error('服事班表無法使用');
                const candidate = prepareDashboard(router, result.data, scheduleId);
                const rows = win.document.createDocumentFragment();
                for (const item of candidate.rows) {
                    const row = win.document.createElement('li');
                    const name = win.document.createElement('strong');
                    const status = win.document.createElement('span');
                    name.textContent = item.name;
                    status.textContent = item.state;
                    row.append(name, status);
                    rows.append(row);
                }
                field.rows.replaceChildren(rows);
                field.publication.textContent = candidate.published ? '已發布' : '尚未發布';
                field.result.hidden = false;
                confirmationForm.hidden = candidate.published;
                current = candidate;
                field.status.textContent = notice + (candidate.rows.length ? '' : '這份班表目前沒有服事名額。');
            } catch (_error) {
                if (!scope.closed) field.status.textContent = notice + '目前無法讀取班表。';
            }
        }

        /** 續查永遠用第一次凍結的原版 form。未知顯示待確認，明確版次衝突須重新查詢。 */
        async function sendOriginal() {
            field.status.textContent = '正在確認發布結果…';
            try {
                const result = await request(base + '/publish', pending.body);
                scope.assertActive();
                if (stopForAuthority(result.status)) return;
                if (result.status === 204) {
                    const original = pending.scheduleId;
                    pending = undefined;
                    await load(original, '班表已發布。');
                    return;
                }
                if (result.status === 409) {
                    pending = undefined;
                    clearDashboard();
                    field.status.textContent = '班表版本已變更，請重新查詢並確認。';
                    return;
                }
            } catch (_error) {
                if (scope.closed) return;
            }
            if (!scope.closed) field.status.textContent = '發布結果待確認。請查回原發布作業。';
        }

        scope.listen(scheduleInput, 'input', () => {
            if (pending) {
                scheduleInput.value = pending.scheduleId;
                return;
            }
            if (busy) return;
            if (current) clearDashboard();
            updateControls();
        });
        scope.listen(field.lookup, 'submit', event => {
            event.preventDefault();
            if (pending || busy) return;
            if (!validGuid(router, scheduleInput.value)) {
                clearDashboard();
                field.status.textContent = '請輸入有效的班表 ID。';
                return;
            }
            return run(() => load(scheduleInput.value.toLowerCase()));
        });
        scope.listen(field.confirm, 'change', updateControls);
        scope.listen(confirmationForm, 'submit', event => {
            event.preventDefault();
            if (pending || busy || !current || current.published || !field.confirm.checked ||
                current.scheduleId !== scheduleInput.value.toLowerCase()) return;
            return run(async () => {
                const { scheduleId, rowVersion } = current;
                pending = { scheduleId, body: JSON.stringify({ scheduleId, expectedRowVersion: rowVersion }) };
                clearDashboard();
                await sendOriginal();
            });
        });
        scope.listen(field.retry, 'click', () => {
            if (pending) return run(sendOriginal);
        });

        try {
            const configuration = await router.loadConfig(win, scope);
            if (!configuration) throw new Error('服事排班設定無法使用');
            await scope.waitFor(win.liff.init({ liffId: configuration.liffId }));
            scope.assertActive();
            if (!win.liff.getIDToken()) {
                field.login.hidden = false;
                field.status.textContent = '請先登入 LINE。';
                return scope;
            }
            subject = win.liff.getDecodedIDToken()?.sub;
            if (typeof subject !== 'string' || subject.length !== 33 || !/^U[0-9a-f]{32}$/.test(subject) || !signedInToken())
                throw new Error('服事排班身分無效');
            field.content.hidden = false;
            field.status.textContent = '';
            updateControls();
        } catch (_error) {
            if (!scope.closed) {
                scope.dispose();
                field.status.textContent = '目前無法開啟服事排班。';
            }
        }
        return scope;
    }

    return Object.freeze({ startServicePage });
}));
