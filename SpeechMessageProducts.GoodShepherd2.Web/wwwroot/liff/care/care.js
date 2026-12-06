/*
檔案整體說明
目的與定位：好牧人 2.0 G2-3 關懷任務控制器，只消費目前已驗登入者的權威指派，送固定關懷結果及結案意圖。
主要功能與流程：原子驗證並發佈有界任務，只以正式任務 ID 作選擇，日期以台北時間呈現。
POST 只用原字串版次、固定數值結果碼與布林結案。結果不明時只允許人工用完全相同的 URL 與內容續查；
確認成功後清除原決定並重讀，版次衝突則清除舊清單及原決定後要求手動重讀。
使用邊界與維護：令牌限傳輸期間借用。初次權威清冊通過後，將伺服器提供的十五分鐘頁面票置於頁面記憶體，
之後只用原票讀寫及續查。伺服器以同一 F6 身分與教會比對頁面票，並重新核對 F8、指派和版次。
當頁最多保留一個原決定，無 Storage、Cookie、背景重送或跨頁資料。共用頁面 owner 與單一子 scope
讓每次等候最多十秒。離頁、頁票失配或授權撤銷時中止在途傳輸並清除票、任務、選擇及原決定。
合成測試核對同一原版次續查、換教會及晚到回覆，未代表實機資料權限驗收。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) module.exports = factory();
    else void factory().startCarePage(root, root.LiffRouter);
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    const base = '/api/gs2/care';
    const pageHeader = 'X-GS2-Care-Page';
    const maximumVersion = '9223372036854775807';
    const maximumTasks = 200;
    const activeStatus = new Map([[100000000, '待處理'], [100000001, '處理中'], [100000003, '已升級']]);
    const resultCodes = new Set(['100000000', '100000001', '100000002', '100000003', '100000004']);
    const taipeiTime = new Intl.DateTimeFormat('zh-TW', {
        timeZone: 'Asia/Taipei', year: 'numeric', month: '2-digit', day: '2-digit',
        hour: '2-digit', minute: '2-digit', hourCycle: 'h23'
    });

    /** 固定 UTC 日期才可轉為顯示期限；資料來源空值直接顯示未設期限，不以裝置時間補足。 */
    function dueLabel(value) {
        if (value === null) return '未設期限';
        if (typeof value !== 'string' ||
            !/^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|\+00:00)$/.test(value))
            throw new Error('Care task deadline unavailable');
        const date = new Date(value);
        if (value.startsWith('0000-') || !Number.isFinite(date.getTime()) ||
            date.toISOString().slice(0, 19) !== value.slice(0, 19))
            throw new Error('Care task deadline unavailable');
        return '期限 ' + taipeiTime.format(date) + '（台北時間）';
    }

    /** 整批檢查正式識別與版次後才交候選。版次以十進位字串作長度及上限檢查，不轉 Number。 */
    function validateTasks(router, data) {
        if (!Array.isArray(data?.tasks) || data.tasks.length > maximumTasks)
            throw new Error('Care task directory unavailable');
        const candidate = new Map();
        for (const task of data.tasks) {
            if (task?.id?.length !== 36 || !router.isGuid(task.id) || !activeStatus.has(task.status) ||
                typeof task.version !== 'string' || !/^[1-9][0-9]{0,18}$/.test(task.version) ||
                (task.version.length === maximumVersion.length && task.version > maximumVersion))
                throw new Error('Care task directory unavailable');
            const id = task.id.toLowerCase();
            if (candidate.has(id)) throw new Error('Care task identity conflict');
            candidate.set(id, { version: task.version, label: activeStatus.get(task.status) + ' · ' + dueLabel(task.dueAtUtc) });
        }
        return candidate;
    }

    /** 這些回應使本頁授權失效。原頁的資料與未確認決定都要立即清除。 */
    function pageRejected(status) {
        return status === 401 || status === 403 || status === 428;
    }

    /** 開啟該次 LIFF 關懷頁，身分失效或離頁時由單一頁面 owner 排空子請求並清理。 */
    async function startCarePage(win, router) {
        const scope = router.createPageScope(win);
        const find = key => win.document.getElementById('care-' + key);
        const field = Object.fromEntries(['status', 'login', 'content', 'tasks', 'form', 'details', 'code',
            'close', 'submit', 'retry', 'reload'].map(key => [key, find(key)]));
        let tasks = new Map();
        let subject;
        let pageTicket;
        let activeRequest;
        let pending;
        let busy = false;

        function clearSelection() {
            field.tasks.value = '';
            field.code.value = '';
            field.close.checked = false;
            field.details.textContent = '';
        }

        function clearTasks() {
            tasks.clear();
            field.tasks.replaceChildren();
            clearSelection();
            field.form.hidden = true;
        }

        scope.addCleanup(() => {
            activeRequest?.dispose();
            subject = undefined;
            pageTicket = undefined;
            pending = undefined;
            clearTasks();
            field.content.hidden = true;
            field.retry.hidden = true;
            field.login.hidden = true;
            field.status.textContent = '';
        });

        /** 只借用本次 ID token 與既有頁面票，登入或教會失配時由頁面 owner 收回資料。 */
        async function request(url, body) {
            scope.assertActive();
            const token = win.liff.getIDToken();
            const matches = () => subject === win.liff.getDecodedIDToken()?.sub && token === win.liff.getIDToken();
            if (typeof token !== 'string' || !token || token.length > 16384 || !subject || !matches())
                return { status: 401 };

            const owner = router.createPageScope(win);
            activeRequest = owner;
            try {
                return await owner.waitFor((async () => {
                    const headers = { Authorization: 'Bearer ' + token };
                    if (pageTicket) headers[pageHeader] = pageTicket;
                    if (body) headers['Content-Type'] = 'application/json';
                    const response = await win.fetch(url, {
                        method: body ? 'POST' : 'GET', headers, body, credentials: 'omit',
                        cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer', signal: owner.signal
                    });
                    if (body || response.status !== 200 || owner.signal.aborted || !matches()) {
                        const status = matches() ? response.status : 401;
                        owner.assertActive();
                        // 已收到拒絕就先交由頁面清除。下方 finally 會以同一 AbortSignal 回收未讀回應。
                        if (pageRejected(status)) return { status };
                        if (response.body) await response.body.cancel();
                        owner.assertActive();
                        return { status: matches() ? status : 401 };
                    }
                    const data = await response.json();
                    owner.assertActive();
                    return matches() ? { status: response.status, data } : { status: 401 };
                })());
            } catch (error) {
                if (!scope.closed && !matches()) return { status: 401 };
                throw error;
            } finally {
                owner.dispose();
                activeRequest = undefined;
            }
        }

        function stopForAuthority(status, notice = '') {
            if (!pageRejected(status)) return false;
            scope.dispose();
            field.status.textContent = notice + (status === 403 ? '目前無權查看或處理關懷任務。' :
                '關懷頁面已失效，請重新開啟此頁。');
            return true;
        }

        /** 權威候選未通過時既有選擇立即失效，不能用舊版次繼續提交新決定。 */
        async function loadTasks(notice = '') {
            clearTasks();
            field.status.textContent = '正在讀取指派任務…';
            try {
                const opening = !pageTicket;
                const result = await request(opening ? base + '/page' : base);
                scope.assertActive();
                if (stopForAuthority(result.status, notice)) return;
                if (result.status !== 200) throw new Error('Care task directory unavailable');
                const candidate = validateTasks(router, result.data);
                if (opening) {
                    const issued = result.data.pageTicket;
                    if (typeof issued !== 'string' || !/^[A-Za-z0-9_-]{1,512}$/.test(issued))
                        throw new Error('Care page ticket unavailable');
                    pageTicket = issued;
                }
                if (candidate.size === 0) {
                    field.status.textContent = notice + '目前沒有待處理的指派任務。';
                    return;
                }

                const options = win.document.createDocumentFragment();
                const placeholder = win.document.createElement('option');
                placeholder.value = '';
                placeholder.textContent = '請選擇任務';
                options.append(placeholder);
                for (const [id, task] of candidate) {
                    const option = win.document.createElement('option');
                    option.value = id;
                    option.textContent = task.label + ' · ' + id;
                    options.append(option);
                }
                field.tasks.replaceChildren(options);
                field.tasks.value = '';
                tasks = candidate;
                field.form.hidden = false;
                field.status.textContent = notice;
            } catch (_error) {
                if (!scope.closed) field.status.textContent = notice + '目前無法讀取指派任務。';
            }
        }

        function updateControls() {
            const locked = busy || Boolean(pending);
            field.tasks.disabled = locked;
            field.code.disabled = locked || !tasks.has(field.tasks.value);
            field.close.disabled = field.code.disabled;
            field.submit.disabled = field.code.disabled;
            field.reload.disabled = locked;
            field.retry.hidden = !pending;
            field.retry.disabled = busy;
        }

        /** 單一互動擁有畫面權限。頁面關閉後只釋放工作，不覆蓋清除後的狀態。 */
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

        /** 使用原路徑及序列化原決定查回；絕不從當下選擇重組未明的操作。 */
        async function sendOriginal() {
            field.status.textContent = '正在處理關懷結果…';
            try {
                const result = await request(pending.url, pending.body);
                scope.assertActive();
                if (stopForAuthority(result.status)) return;
                if (result.status === 200) {
                    pending = undefined;
                    await loadTasks('已記錄關懷結果。');
                } else if (result.status === 409) {
                    pending = undefined;
                    clearTasks();
                    field.status.textContent = '任務資料已更新。請重新讀取任務後再選擇結果。';
                } else {
                    field.status.textContent = '尚未確認關懷結果。請查回原決定。';
                }
            } catch (_error) {
                if (!scope.closed) field.status.textContent = '尚未確認關懷結果。請查回原決定。';
            }
        }

        scope.listen(field.tasks, 'change', () => {
            if (pending || busy) return;
            const id = field.tasks.value;
            const selected = tasks.get(id);
            field.code.value = '';
            field.close.checked = false;
            field.details.textContent = selected ? selected.label + ' · 任務 ' + id : '';
            updateControls();
        });
        scope.listen(field.form, 'submit', event => {
            event.preventDefault();
            if (scope.closed || busy || pending || field.form.hidden) return;
            const id = field.tasks.value;
            const selected = tasks.get(id);
            const code = field.code.value;
            if (!selected || !resultCodes.has(code)) {
                field.status.textContent = '請選擇已指派的任務及關懷結果。';
                return;
            }
            pending = { url: base + '/' + id + '/result',
                body: JSON.stringify({ version: selected.version, code: Number(code), close: field.close.checked }) };
            return run(sendOriginal);
        });
        scope.listen(field.retry, 'click', () => { if (pending) return run(sendOriginal); });
        scope.listen(field.reload, 'click', () => { if (!pending) return run(loadTasks); });

        scope.listen(field.login, 'click', async () => {
            if (scope.closed || field.login.hidden || field.login.disabled) return;
            field.login.disabled = true;
            const owner = router.createPageScope(win);
            activeRequest = owner;
            try { await owner.waitFor(win.liff.login()); }
            catch (_error) {
                if (!scope.closed) field.status.textContent = '目前無法登入 LINE，請稍後再試。';
            } finally {
                owner.dispose();
                activeRequest = undefined;
                if (!scope.closed) field.login.disabled = false;
            }
        });

        try {
            const config = await router.loadConfig(win, scope);
            if (!config) throw new Error('Care configuration unavailable');
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            scope.assertActive();
            if (!win.liff.getIDToken()) {
                field.login.hidden = false;
                field.status.textContent = '請先登入 LINE。';
                return scope;
            }
            subject = win.liff.getDecodedIDToken()?.sub;
            if (typeof subject !== 'string' || subject.length !== 33 || !/^U[0-9a-f]{32}$/.test(subject))
                throw new Error('Care login unavailable');
            field.content.hidden = false;
            await run(loadTasks);
        } catch (_error) {
            if (!scope.closed) {
                scope.dispose();
                field.status.textContent = '無法開啟關懷任務，請重新開啟此頁。';
            }
        }
        return scope;
    }

    return Object.freeze({ startCarePage });
}));
