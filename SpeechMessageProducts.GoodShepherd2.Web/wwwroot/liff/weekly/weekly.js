/*
 * 檔案整體說明
 * 目的與定位：好牧人 2.0 LIFF 小組回報及週報統計共用控制器；導出純快照驗證供離線測試。
 * 主要功能與流程：F6 共用工具初始化官方 SDK，以 GET 取得本次權限與網站時鐘週鍵。
 * 表單附伺服器的期別比對值，不接受網址身分；查閱只送選定區與已截止日期。回應列先驗證
 * 正式識別、完整度與計數，使用候選片段以純文字一次發布。
 * 使用邊界與維護：當頁 scope 唯一持有取消、逾時及事件清理。禁止重複並行操作、瀏覽器
 * 持久化、快取及轉址。沒有跨頁 credential 或回應。換查閱範圍或離頁立即清表，離頁也
 * 清除敘述。未收到明確回執保留該表單供使用者核對；不自動重送。實機驗收由 M3 負責。
 */
(function (root, factory) {
    'use strict';
    const weekly = factory();
    if (typeof module === 'object' && module.exports) module.exports = weekly;
    else if (root.document && root.LiffRouter) void weekly.start(root);
}(typeof globalThis !== 'undefined' ? globalThis : this, function () {
    'use strict';
    const api = '/api/gs2/weekly';
    const weekKey = /^\d{8}$/;
    const maxRows = 1000;

    /** 無時區的伺服器週鍵只作顯示與日期控制項值，不使用本機 UTC 或 local 換算。 */
    function asDate(value) {
        return value.slice(0, 4) + '-' + value.slice(4, 6) + '-' + value.slice(6, 8);
    }

    /** 核對並分離整份候選，容許同名但拒絕正式 GUID 重複，以及缺列或不完整的計數。 */
    function readSnapshot(value, expectedWeek, isGuid) {
        if (!value || value.weekKey !== expectedWeek || !Array.isArray(value.rows) || value.rows.length > maxRows ||
            !Number.isSafeInteger(value.version) || value.version < 1) throw new Error('Invalid weekly snapshot');
        const ids = new Set();
        const totals = { uploaded: 0, unknown: 0, present: 0, newcomers: 0, linkedAttendance: 0 };
        const boundedCount = number => Number.isSafeInteger(number) && number >= 0 && number <= 10000;
        const rows = value.rows.map(row => {
            if (!row || !isGuid(row.groupId) || !Array.isArray(row.path) || row.path.length < 2 || row.path.length > 4 ||
                !row.path.every(name => typeof name === 'string' && name.trim() && name.length <= 100))
                throw new Error('Invalid weekly row');
            const id = row.groupId.toLowerCase();
            if (ids.has(id)) throw new Error('Duplicate weekly row');
            ids.add(id);
            if (row.present === null) {
                if (row.newcomers !== null || row.linkedAttendance !== null) throw new Error('Incomplete weekly row');
                totals.unknown++;
            } else {
                if (!boundedCount(row.present) || !boundedCount(row.newcomers) || row.newcomers > row.present ||
                    !boundedCount(row.linkedAttendance)) throw new Error('Invalid weekly count');
                totals.uploaded++;
                totals.present += row.present;
                totals.newcomers += row.newcomers;
                totals.linkedAttendance += row.linkedAttendance;
            }
            return [row.path.join('／'), row.present, row.newcomers, row.linkedAttendance];
        });
        if (!value.totals || !Object.keys(totals).every(key => value.totals[key] === totals[key]))
            throw new Error('Inconsistent weekly totals');
        return { rows, totals };
    }

    /** 由 F6 scope 擁有當頁控制器，測試及瀏覽器共用此入口。 */
    async function start(win) {
        const router = win.LiffRouter;
        const scope = router.createPageScope(win);
        const doc = win.document;
        const element = id => doc.getElementById(id);
        const status = element('page-status');
        const login = element('login');
        const submit = element('submit-form');
        const dashboard = element('dashboard-form');
        const form = submit || dashboard;
        const fields = form.querySelector('fieldset');
        let busy = false;
        let currentWeek = '';
        let formTag = '';

        /** 固定路徑的同源請求。每次直接向 SDK 借登入值，回應或取消完成後不留 headers。 */
        async function request(path, body) {
            scope.assertActive();
            const token = win.liff.getIDToken();
            if (!token) return { ok: false, status: 401 };
            if (body === undefined && path !== api)
                return router.requestJson(win, scope, path, { Authorization: 'Bearer ' + token });
            const options = body === undefined
                ? { method: 'GET', headers: { Authorization: 'Bearer ' + token } }
                : { method: 'POST', headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json', 'If-Match': formTag },
                    body: JSON.stringify(body) };
            return scope.waitFor((async () => {
                const response = await win.fetch(path, {
                    ...options, signal: scope.signal, credentials: 'omit', cache: 'no-store',
                    redirect: 'error', referrerPolicy: 'no-referrer'
                });
                scope.assertActive();
                if (response.ok) return { ok: true, data: await response.json(), formTag: response.headers.get('ETag') };
                if (response.body) await response.body.cancel();
                return { ok: false, status: response.status };
            })());
        }

        /** 每次操作只允許一個工作；頁面離開後所有採用結果的路徑都須先驗 owner。 */
        async function run(operation, failureText) {
            if (busy || scope.closed) return;
            busy = true;
            fields.disabled = true;
            try { await operation(); }
            catch (_error) { if (!scope.closed) status.textContent = failureText; }
            finally {
                busy = false;
                if (!scope.closed && !scope.signal.aborted) fields.disabled = false;
            }
        }

        /** 清除舊區的列與統計，避免權限或查閱範圍變更時維持舊資料。 */
        function clearReport() {
            if (!dashboard) return;
            element('report-view').hidden = true;
            element('report-results').replaceChildren();
            element('report-totals').textContent = '';
        }

        scope.addCleanup(() => {
            currentWeek = '';
            formTag = '';
            form.reset();
            form.hidden = true;
            if (submit) element('group').replaceChildren();
            else element('report-scope').replaceChildren();
            if (element('open-dashboard')) element('open-dashboard').hidden = true;
            login.hidden = true;
            status.textContent = '';
            clearReport();
        });

        /** 顯示固定結果文案，不放入外部回覆、例外或提供的舊權限。 */
        function showFailure(code, fallback) {
            scope.assertActive();
            if (code === 401) {
                login.hidden = false;
                status.textContent = '請先登入 LINE。';
            } else if (code === 403) {
                status.textContent = '您目前沒有這項週報權限。';
            } else if (code === 503) {
                status.textContent = '週報目前尚未開放。';
            } else status.textContent = fallback;
        }

        /** 以公開顯示名稱建立標準選項，正式識別保留為 value 並由伺服器再次查權。 */
        function addOption(select, value, name) {
            const option = doc.createElement('option');
            option.value = value;
            option.textContent = name;
            select.append(option);
        }

        scope.listen(login, 'click', () => void run(async () => { await win.liff.login(); }, '無法登入 LINE。'));

        if (submit) {
            scope.listen(submit, 'submit', event => {
                event.preventDefault();
                if (busy || !submit.reportValidity()) return;
                const present = element('present').valueAsNumber;
                const newcomers = element('newcomers').valueAsNumber;
                if (newcomers > present) { status.textContent = '新朋友人數不得超過出席人數。'; return; }
                void run(async () => {
                    const result = await request(api, {
                        groupId: element('group').value, expectedWeek: currentWeek, present, newcomers,
                        prayer: element('prayer').value, notes: element('notes').value
                    });
                    scope.assertActive();
                    if (!result.ok) {
                        showFailure(result.status, (result.status === 409 || result.status === 412)
                            ? '週別或登入範圍已變更，請重新開啟週報後核對。' : '未確認提交結果，請核對後再送出同份回報。');
                        return;
                    }
                    if (!router.isGuid(result.data?.id) || result.data.week !== currentWeek)
                        throw new Error('Invalid weekly receipt');
                    submit.reset();
                    status.textContent = asDate(currentWeek) + ' 的本週回報已確認。';
                }, '未確認提交結果，請核對後再送出同份回報。');
            });
        } else {
            scope.listen(element('report-scope'), 'change', clearReport);
            scope.listen(element('report-week'), 'change', clearReport);
            scope.listen(dashboard, 'submit', event => {
                event.preventDefault();
                if (busy || !dashboard.reportValidity()) return;
                const selection = element('report-scope').value;
                const selectedWeek = element('report-week').value.replaceAll('-', '');
                if (!weekKey.test(selectedWeek) || (selection !== 'church' && !router.isGuid(selection))) return;
                clearReport();
                void run(async () => {
                    const path = selection === 'church' ? '/dashboard?week=' + selectedWeek
                        : '/area?week=' + selectedWeek + '&areaId=' + selection;
                    const result = await request(api + path);
                    scope.assertActive();
                    if (!result.ok) {
                        showFailure(result.status, result.status === 404 ? '這一週尚未發布。' : '無法讀取指定週的週報。');
                        return;
                    }
                    const report = readSnapshot(result.data, selectedWeek, router.isGuid);
                    const candidate = doc.createDocumentFragment();
                    for (const row of report.rows) {
                        const tr = doc.createElement('tr');
                        for (const value of row) {
                            const cell = doc.createElement('td');
                            cell.textContent = value === null ? '未知' : String(value);
                            tr.append(cell);
                        }
                        candidate.append(tr);
                    }
                    element('report-results').replaceChildren(candidate);
                    const totals = report.totals;
                    element('report-totals').textContent = '已回報 ' + totals.uploaded + ' 組，未知 ' + totals.unknown +
                        ' 組。已回報出席 ' + totals.present + ' 人，新朋友 ' + totals.newcomers + ' 人。';
                    element('report-view').hidden = false;
                    status.textContent = asDate(selectedWeek) + ' 的週報。';
                }, '無法讀取指定週的週報。');
            });
        }

        await run(async () => {
            const config = await router.loadConfig(win, scope);
            if (!config) { status.textContent = '週報目前尚未開放。'; return; }
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            const result = await request(api);
            scope.assertActive();
            if (!result.ok) { showFailure(result.status, '無法確認週報權限。'); return; }
            const access = result.data;
            if (!access || !weekKey.test(access.currentWeek) || !weekKey.test(access.lastClosedWeek))
                throw new Error('Invalid weekly access');
            currentWeek = access.currentWeek;
            if (submit) {
                element('open-dashboard').hidden = !access.canViewChurch && access.areas.length === 0;
                if (access.groups.length > 0 && !/^"[0-9a-f]{64}"$/.test(result.formTag)) throw new Error('Invalid weekly form tag');
                formTag = result.formTag || '';
                for (const group of access.groups) addOption(element('group'), group.id, group.name);
                element('submission-week').textContent = asDate(currentWeek) + ' 當週回報';
                form.hidden = access.groups.length === 0;
            } else {
                if (access.canViewChurch) addOption(element('report-scope'), 'church', '全教會');
                for (const area of access.areas) addOption(element('report-scope'), area.id, area.name);
                const date = asDate(access.lastClosedWeek);
                element('report-week').value = date;
                element('report-week').max = date;
                form.hidden = !access.canViewChurch && access.areas.length === 0;
            }
            status.textContent = form.hidden && (dashboard || element('open-dashboard').hidden)
                ? '您目前沒有這項週報權限。' : '';
        }, '無法確認週報權限。');
        return scope;
    }

    return Object.freeze({ start, readSnapshot });
}));
