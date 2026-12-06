/*
檔案整體說明
目的與定位：G1-9 公告管理頁的清單、小組選項、草稿、發布及下架控制器。
主要功能與流程：初始化 LIFF 後取得伺服器的同教會頁面憑據。清單依正式主鍵驗證完整一頁，狀態更新只使用
畫面實際發布的原列版本。送出前取得短期原作業票證，回覆不明時凍結同一份命令。寫入票證過期後，管理員可使用獨立票證查原作業結果。
使用邊界與維護：伺服器重驗教會、操作者及 F8。瀏覽器只在單頁記憶體持有一份待確認命令與票證，
每次傳輸的 Bearer 限當次借用。離頁中止傳輸、清空資料與監聽，沒有 Storage、背景重送或跨頁快取。
共用 scope 各自限制一次請求的等候時間。以離線合成 DOM 及傳輸驗證同名、換教會、遺失回覆與排空。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) module.exports = factory();
    else void factory().startBulletinAdminPage(root, root.LiffRouter);
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    const base = '/api/gs2/admin/bulletin';
    const draft = 100000000;
    const published = 100000001;
    const withdrawn = 100000002;
    const groupAudience = 100000003;
    const statusName = new Map([[draft, '草稿'], [published, '已發布'], [withdrawn, '已下架']]);
    const validText = (value, max) => typeof value === 'string' && value.length <= max && value.trim().length > 0;
    const validTicket = value => typeof value === 'string' && /^[A-Za-z0-9_-]{1,512}$/.test(value);

    /** 驗證整頁來源及唯一正式主鍵，完成候選後才可呈現。 */
    function validatePage(router, data, check) {
        if (!Array.isArray(data?.items) || data.items.length > 50 || typeof data.hasMore !== 'boolean' ||
            (data.items.length === 0 && data.hasMore)) throw new Error('Invalid page');
        const ids = new Set();
        for (const row of data.items) {
            if (!router.isGuid(row?.id) || !check(row) || ids.has(row.id.toLowerCase())) throw new Error('Invalid row');
            ids.add(row.id.toLowerCase());
        }
        return data.items;
    }

    /** 綁定本頁的資源 owner、表單及固定同源路由。 */
    async function startBulletinAdminPage(win, router) {
        const scope = router.createPageScope(win);
        const find = name => win.document.getElementById('manage-' + name);
        const field = Object.fromEntries(['form', 'title', 'body', 'audience', 'group', 'group-field', 'group-prev',
            'group-next', 'expires', 'save', 'list', 'prev', 'next', 'reload', 'retry', 'status', 'operations']
            .map(name => [name, find(name)]));
        const actions = new Map();
        const groupIds = new Set();
        let activeRequest;
        let contextTicket;
        let pending;
        let locked = false;
        let working = false;
        let page = 1;
        let more = false;
        let groupPage = 1;
        let moreGroups = false;

        function clearDraft() {
            field.title.value = '';
            field.body.value = '';
            field.audience.value = String(draft);
            field.expires.value = '';
            field.group.replaceChildren();
            field['group-field'].hidden = true;
            groupIds.clear();
            groupPage = 1;
            moreGroups = false;
        }

        function clearPage() {
            activeRequest?.dispose();
            contextTicket = undefined;
            pending = undefined;
            locked = true;
            clearDraft();
            field.list.replaceChildren();
            actions.clear();
            field.form.hidden = true;
            field.operations.hidden = true;
            field.retry.hidden = true;
            field.status.textContent = '';
        }

        /** 每次送出借一個可單獨排空的 scope，等待逾時不會終止同頁人工續辦能力。 */
        async function request(path, command, originalTicket) {
            scope.assertActive();
            const token = win.liff.getIDToken();
            if (!token) return { status: 401 };
            const headers = { Authorization: 'Bearer ' + token };
            if (contextTicket) headers['X-Bulletin-Context'] = contextTicket;
            if (command) headers['Content-Type'] = 'application/json';
            if (originalTicket) headers[path === '/operation-status' ? 'X-Bulletin-Reconciliation-Ticket' :
                'X-Bulletin-Operation-Ticket'] = originalTicket;

            const owner = router.createPageScope(win);
            activeRequest = owner;
            try {
                return await owner.waitFor((async () => {
                    const response = await win.fetch(base + path, {
                        method: command ? 'POST' : 'GET', headers, body: command,
                        credentials: 'omit', cache: 'no-store', redirect: 'error',
                        referrerPolicy: 'no-referrer', signal: owner.signal
                    });
                    if (!response.ok || win.liff.getIDToken() !== token) {
                        if (response.body) await response.body.cancel();
                        return { status: win.liff.getIDToken() === token ? response.status : 428 };
                    }
                    const data = response.status === 202 ? null : await response.json();
                    owner.assertActive();
                    scope.assertActive();
                    return win.liff.getIDToken() === token ? { status: response.status, data } : { status: 428 };
                })());
            } finally {
                owner.dispose();
                activeRequest = undefined;
            }
        }

        /** 身分或教會異動時即清除畫面，避免把先前資料帶往另一個權威範圍。 */
        function lostScope(status) {
            if (status !== 401 && status !== 428) return false;
            clearPage();
            field.status.textContent = '登入或選定教會已變更，請重新開啟公告管理。';
            return true;
        }

        function updateControls() {
            const freeze = working || locked || Boolean(pending);
            for (const control of [field.title, field.body, field.audience, field.group, field.expires,
                field.save, ...actions.keys()]) control.disabled = freeze;
            field.reload.disabled = working;
            field.prev.disabled = working || page === 1;
            field.next.disabled = working || !more;
            field['group-prev'].disabled = freeze || groupPage === 1;
            field['group-next'].disabled = freeze || !moreGroups;
            field.retry.hidden = !pending || locked;
            field.retry.disabled = working;
            field.retry.textContent = pending?.readOnly ? '查核原作業' : '續辦原作業';
        }

        async function showPage(target, notice = '') {
            actions.clear();
            field.list.replaceChildren();
            more = false;
            const result = await request('?page=' + target);
            if (lostScope(result.status)) return;
            if (result.status !== 200) {
                field.status.textContent = result.status === 403 ? '目前權限無法讀取公告清單。' : '無法讀取公告。';
                return;
            }
            const rows = validatePage(router, result.data, row => validText(row.title, 100) &&
                statusName.has(row.status) && /^[1-9][0-9]{0,19}$/.test(row.version ?? '') && typeof row.version === 'string');
            const fragment = win.document.createDocumentFragment();
            for (const row of rows) {
                const item = win.document.createElement('li');
                const title = win.document.createElement('strong');
                const status = win.document.createElement('p');
                title.textContent = row.title;
                status.textContent = statusName.get(row.status);
                item.append(title, status);
                if (row.status !== withdrawn) {
                    const button = win.document.createElement('button');
                    button.type = 'button';
                    button.textContent = row.status === draft ? '發布' : '下架';
                    button.setAttribute('aria-label', button.textContent + ' ' + row.title);
                    actions.set(button, { action: row.status === draft ? 'publish' : 'withdraw', id: row.id, version: row.version });
                    item.append(button);
                }
                fragment.append(item);
            }
            field.list.replaceChildren(fragment);
            page = target;
            more = result.data.hasMore;
            field.status.textContent = notice || (rows.length === 0 ? '此頁沒有公告。' : '');
        }

        async function showGroups(target) {
            groupIds.clear();
            field.group.replaceChildren();
            moreGroups = false;
            const result = await request('/groups?page=' + target);
            if (lostScope(result.status)) return;
            if (result.status !== 200) {
                field.status.textContent = '無法讀取可指定的小組。';
                return;
            }
            const rows = validatePage(router, result.data, row => validText(row.name, 128));
            const choices = win.document.createDocumentFragment();
            const empty = win.document.createElement('option');
            empty.value = '';
            empty.textContent = '請選擇小組';
            choices.append(empty);
            for (const row of rows) {
                const option = win.document.createElement('option');
                option.value = row.id;
                option.textContent = row.name;
                choices.append(option);
                groupIds.add(row.id);
            }
            field.group.replaceChildren(choices);
            groupPage = target;
            moreGroups = result.data.hasMore;
            field.status.textContent = rows.length === 0 ? '此頁沒有可選小組。' : '';
        }

        async function sendOriginal() {
            const original = pending;
            const result = original.readOnly
                ? await request('/operation-status', original.command, original.reconciliationTicket)
                : await request('/operations', original.command, original.ticket);
            if (lostScope(result.status)) return;
            if (result.status === 412) {
                locked = original.readOnly;
                original.readOnly = true;
                field.status.textContent = locked ? '原作業查核憑證已失效，結果仍待確認。' :
                    '寫入票證已失效，可唯讀查核原作業。';
                return;
            }
            if (original.readOnly && result.status === 202) {
                field.status.textContent = '尚無足以確認原作業的紀錄，可再次查核。';
                return;
            }
            if (result.status === 400 || result.status === 403) {
                // 授權撤銷或參數錯誤只證明本次未寫。前次曾遺失回覆時仍保留原紀錄。
                if (original.readOnly || original.uncertain) original.readOnly = true;
                else pending = undefined;
                field.status.textContent = original.readOnly ? '仍待確認原作業結果。' :
                    result.status === 403 ? '目前權限無法執行此作業。' : '請檢查公告內容與到期時間。';
                return;
            }
            const row = result.data;
            if (result.status !== 200 || !router.isGuid(row?.id) ||
                (original.id && original.id.toLowerCase() !== row.id.toLowerCase()) || !statusName.has(row.status))
                throw new Error('Unconfirmed operation');
            pending = undefined;
            if (!original.id) clearDraft();
            const notice = row.status === draft ? '已建立草稿。' : '公告目前' + statusName.get(row.status) + '。';
            try { await showPage(original.id ? page : 1, notice); }
            catch (_error) { if (!scope.closed) field.status.textContent = notice + ' 請重新讀取清單。'; }
        }

        async function prepare(command) {
            const serialized = JSON.stringify(command);
            const issued = await request('/operation-ticket', serialized);
            if (lostScope(issued.status)) return;
            if (issued.status !== 200 || (!validTicket(issued.data?.ticket) || !validTicket(issued.data?.reconciliationTicket))) {
                field.status.textContent = '無法取得作業票證，請檢查輸入或權限。';
                return;
            }
            pending = { command: serialized, ticket: issued.data.ticket, reconciliationTicket: issued.data.reconciliationTicket,
                id: command.id, uncertain: false, readOnly: false };
            await sendOriginal();
        }

        /** 一次只接受一筆互動，失敗後等使用者明確操作才再次接觸伺服器。 */
        async function run(work, mayWrite = false) {
            if (!contextTicket || working || scope.closed || (mayWrite && locked)) return;
            working = true;
            updateControls();
            try { await work(); }
            catch (_error) {
                if (!scope.closed) {
                    if (mayWrite && pending) {
                        pending.uncertain = true;
                        field.status.textContent = pending.readOnly ? '尚未確認原作業結果，可再次查核。' :
                            '尚未確認原作業結果。可續辦原作業查回。';
                    } else field.status.textContent = '無法讀取或處理，請稍後再試。';
                }
            } finally {
                working = false;
                if (!scope.closed) updateControls();
            }
        }

        function fetchList(target) {
            const notice = pending ? '仍待確認原作業結果。' : '';
            return run(() => showPage(target, notice));
        }

        scope.addCleanup(clearPage);
        scope.listen(field.list, 'click', event => {
            const command = actions.get(event.target);
            if (command && !pending) return run(() => prepare(command), true);
        });
        scope.listen(field.reload, 'click', () => fetchList(page));
        scope.listen(field.prev, 'click', () => { if (page > 1) return fetchList(page - 1); });
        scope.listen(field.next, 'click', () => { if (more) return fetchList(page + 1); });
        scope.listen(field.retry, 'click', () => { if (pending) return run(sendOriginal, true); });
        scope.listen(field.audience, 'change', () => {
            const choosing = Number(field.audience.value) === groupAudience;
            field['group-field'].hidden = !choosing;
            if (choosing && !pending && !locked) return run(() => showGroups(1));
        });
        scope.listen(field['group-prev'], 'click', () => {
            if (!pending && !locked && groupPage > 1) return run(() => showGroups(groupPage - 1));
        });
        scope.listen(field['group-next'], 'click', () => {
            if (!pending && !locked && moreGroups) return run(() => showGroups(groupPage + 1));
        });
        scope.listen(field.form, 'submit', event => {
            event.preventDefault();
            if (working || pending || locked || !contextTicket) return;
            const title = field.title.value.trim();
            const body = field.body.value;
            const audience = Number(field.audience.value);
            const groupId = audience === groupAudience ? field.group.value : null;
            const expires = field.expires.value ? Date.parse(field.expires.value) : null;
            if (!validText(title, 100) || body.length > 4000 ||
                ![draft, published, withdrawn, groupAudience].includes(audience) ||
                (audience === groupAudience && !groupIds.has(groupId)) ||
                (expires !== null && !Number.isFinite(expires))) {
                field.status.textContent = '請確認標題、發布對象及到期時間。';
                return;
            }
            return run(() => prepare({ action: 'draft', title, body, audience, groupId,
                expiresAt: expires === null ? null : new Date(expires).toISOString() }), true);
        });

        try {
            const config = await router.loadConfig(win, scope);
            if (!config) throw new Error('Missing configuration');
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            const result = await request('/context');
            if (lostScope(result.status)) return scope;
            if (result.status !== 200 || !validTicket(result.data?.ticket)) throw new Error('Missing context');
            contextTicket = result.data.ticket;
            clearDraft();
            field.operations.hidden = false;
            field.form.hidden = false;
            await fetchList(1);
        } catch (_error) {
            if (!scope.closed) field.status.textContent = '無法開啟公告管理，請重新開啟此頁。';
        }
        return scope;
    }

    return Object.freeze({ startBulletinAdminPage });
}));
