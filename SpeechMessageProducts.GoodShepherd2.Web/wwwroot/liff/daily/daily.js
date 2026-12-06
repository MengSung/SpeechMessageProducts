/*
檔案整體說明
目的與定位：好牧人 2.0 G2-1 教會日常的代禱及小組出席代登控制器，沿用共用 LIFF 初始化與頁面擁有者。
主要功能與流程：顯示表單及查閱代登名單前先取得伺服器核發的當頁授權，四個業務請求皆以同一授權識別原教會。
代禱首次送出才申領原案票證，結果不明時只在當頁人工續送原票與原正文。代登只發佈完整權威目錄，
允許同名不同正式主鍵。送出僅附成員正式主鍵及曆法週日，資格與時限由伺服器重驗。
使用邊界與維護：ID token 只借用於當次固定同源請求。當頁授權只留在頁面記憶體，頁面失效不自動換票。
瀏覽器比對同頁登入主體以避免換人，仍由伺服器查驗教會與會友。沒有 Storage、Cookie、背景重送或 URL 傳票證。
每筆傳輸等候最多十秒。頁面授權失效立即排空在途請求並清除正文、票證與名單；晚到回覆只清理，不更新畫面。
合成測試覆蓋穩定主鍵、拒絕、重送及資源回基線，手機登入與伺服器實機資料另依工作包驗收。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) module.exports = factory();
    else void factory().startDailyPage(root, root.LiffRouter);
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    const base = '/api/gs2/daily';
    const contextHeader = 'X-GS2-Daily-Context';
    const maximumPrayerLength = 2000;
    const maximumMembers = 5000;
    const maximumMemberNameLength = 200;
    const pendingPrayerMessage = '尚未確認代禱結果。可重送原代禱。';

    /** 只接受具界限的 Data Protection Base64url 產物，不能把缺值或其他回應欄位當成票證。 */
    function validTicket(value) {
        return typeof value === 'string' && value.length > 0 && value.length <= 2048 && !/[^A-Za-z0-9_-]/.test(value);
    }

    /** 檢查完整曆法日期及星期日，不根據使用者時區或裝置時鐘判定可補登範圍。 */
    function isLocalSunday(value) {
        if (!/^[0-9]{4}-[0-9]{2}-[0-9]{2}$/.test(value) || value.startsWith('0000-')) return false;
        const date = new Date(value + 'T00:00:00Z');
        return date.getUTCDay() === 0 && date.toISOString().startsWith(value + 'T');
    }

    /** 完整驗證正式選項後才建立可發佈的同一批純值，大小寫差異不能掩蓋同一 GUID。 */
    function validateDirectory(router, data) {
        if (!Array.isArray(data?.members) || data.members.length > maximumMembers)
            throw new Error('Daily directory unavailable');
        const keys = new Set();
        for (const row of data.members) {
            if (row?.id?.length !== 36 || !router.isGuid(row.id) || typeof row.name !== 'string' ||
                row.name.length > maximumMemberNameLength ||
                !row.name.trim() || keys.has(row.id.toLowerCase()))
                throw new Error('Daily member unavailable');
            keys.add(row.id.toLowerCase());
        }
        return data.members;
    }

    /** 初始化兩張表單，分別持有當前互動狀態。所有請求完成或離頁即釋放各自的子 scope。 */
    async function startDailyPage(win, router) {
        const scope = router.createPageScope(win);
        const find = key => win.document.getElementById('daily-' + key);
        const field = Object.fromEntries(['status', 'login', 'operations', 'prayer-form', 'prayer-status', 'prayer-body',
            'prayer-submit', 'prayer-retry', 'proxy-form', 'proxy-contact', 'proxy-sunday', 'proxy-submit', 'proxy-status']
            .map(key => [key, find(key)]));
        const requests = new Set();
        const memberIds = new Set();
        let subject;
        let contextTicket;
        let pending;
        let prayerBusy = false;
        let prayerBlocked = false;
        let proxyBusy = false;

        function clearPrayer() {
            pending = undefined;
            field['prayer-body'].value = '';
            field['prayer-retry'].hidden = true;
        }

        function hideProxy() {
            memberIds.clear();
            field['proxy-contact'].replaceChildren();
            field['proxy-contact'].value = '';
            field['proxy-sunday'].value = '';
            field['proxy-form'].hidden = true;
        }

        scope.addCleanup(() => {
            for (const request of requests) request.dispose();
            requests.clear();
            subject = undefined;
            contextTicket = undefined;
            clearPrayer();
            hideProxy();
            field.operations.hidden = true;
            field.login.hidden = true;
            field.status.textContent = '';
            field['prayer-status'].textContent = '';
            field['proxy-status'].textContent = '';
        });

        /** 固定業務端點只接受當頁原授權。失效回應先封鎖全頁，再完成回應本文的清理。 */
        async function request(path, payload, readJson = false) {
            scope.assertActive();
            const needsContext = path !== '/context';
            const ticket = contextTicket;
            if (needsContext && !ticket) return { status: 428 };

            const token = win.liff.getIDToken();
            const matches = () => subject === win.liff.getDecodedIDToken()?.sub && token === win.liff.getIDToken();
            if (typeof token !== 'string' || !token || token.length > 16384 || !subject || !matches())
                return { status: 401 };

            const owner = router.createPageScope(win);
            requests.add(owner);
            try {
                return await owner.waitFor((async () => {
                    const headers = { Authorization: 'Bearer ' + token };
                    if (needsContext) headers[contextHeader] = ticket;
                    if (payload) headers['Content-Type'] = 'application/json';
                    const response = await win.fetch(base + path, {
                        method: payload ? 'POST' : 'GET', headers,
                        body: payload ? JSON.stringify(payload) : undefined,
                        credentials: 'omit', cache: 'no-store', redirect: 'error',
                        referrerPolicy: 'no-referrer', signal: owner.signal
                    });
                    if (response.status === 428) {
                        lostIdentity(428);
                        if (response.body) await response.body.cancel();
                        return { status: 428 };
                    }
                    if (!readJson || response.status !== 200 || owner.signal.aborted || !matches()) {
                        if (response.body) await response.body.cancel();
                        owner.assertActive();
                        return { status: matches() ? response.status : 401 };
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
                requests.delete(owner);
            }
        }

        /** 登入失效、教會切換或頁票逾期時清空整頁與所有在途工作，需從新頁重新核身。 */
        function lostIdentity(status) {
            if (status !== 401 && status !== 428) return false;
            if (!scope.closed) {
                scope.dispose();
                field.status.textContent = status === 428 ? '頁面授權已失效。請重新開啟此頁。' :
                    '登入或目前教會已變更，請重新開啟此頁。';
            }
            return true;
        }

        /** 顯示一個成功驗證的目錄，拒絕時保留代禱功能並隱藏代登。 */
        async function loadProxy() {
            try {
                const result = await request('/proxy-directory', undefined, true);
                scope.assertActive();
                if (lostIdentity(result.status)) return;
                if (result.status === 403) {
                    field['proxy-status'].textContent = '目前沒有小組代登權限。';
                    return;
                }
                if (result.status !== 200) throw new Error('Daily directory unavailable');
                const rows = validateDirectory(router, result.data);
                if (rows.length === 0) {
                    field['proxy-status'].textContent = '目前沒有可代登的小組成員。';
                    return;
                }

                const options = win.document.createDocumentFragment();
                const placeholder = win.document.createElement('option');
                placeholder.value = '';
                placeholder.textContent = '請選擇小組成員';
                options.append(placeholder);
                for (const row of rows) {
                    const option = win.document.createElement('option');
                    option.value = row.id;
                    option.textContent = row.name;
                    options.append(option);
                    memberIds.add(row.id);
                }
                field['proxy-contact'].replaceChildren(options);
                field['proxy-form'].hidden = false;
                field['proxy-status'].textContent = '';
            } catch (_error) {
                if (!scope.closed) {
                    hideProxy();
                    field['proxy-status'].textContent = '目前無法讀取可代登的小組成員。';
                }
            }
        }

        function updatePrayerControls() {
            field['prayer-body'].readOnly = prayerBusy || prayerBlocked || Boolean(pending);
            field['prayer-submit'].disabled = prayerBusy || prayerBlocked || Boolean(pending);
            field['prayer-retry'].hidden = !pending || prayerBlocked;
            field['prayer-retry'].disabled = prayerBusy;
        }

        /** 續辦時只可使用當頁不可變原案。既有請求結果未明前不得再領票。 */
        async function submitPrayer(continuing) {
            if (scope.closed || field.operations.hidden || prayerBusy || prayerBlocked || continuing !== Boolean(pending)) return;
            const body = pending?.body ?? field['prayer-body'].value;
            if (!body.trim() || body.length > maximumPrayerLength) {
                field['prayer-status'].textContent = '請填寫代禱內容，最多 2,000 字。';
                return;
            }

            prayerBusy = true;
            updatePrayerControls();
            field['prayer-status'].textContent = '正在送出代禱…';
            try {
                if (!pending) {
                    const issued = await request('/prayer-ticket', undefined, true);
                    scope.assertActive();
                    if (lostIdentity(issued.status)) return;
                    if (issued.status === 403) {
                        clearPrayer();
                        prayerBlocked = true;
                        field['prayer-status'].textContent = '目前無法提交代禱。';
                        return;
                    }
                    const operationTicket = issued.data?.operationTicket;
                    if (issued.status !== 200 || !validTicket(operationTicket))
                        throw new Error('Daily prayer ticket unavailable');
                    pending = { operationTicket, body };
                }

                const result = await request('/prayer', pending);
                scope.assertActive();
                if (lostIdentity(result.status)) return;
                if (result.status === 200) {
                    clearPrayer();
                    field['prayer-status'].textContent = '已送出代禱。';
                } else if (result.status === 403) {
                    clearPrayer();
                    prayerBlocked = true;
                    field['prayer-status'].textContent = '原代禱無法繼續，請向教會確認是否已收到。';
                } else {
                    field['prayer-status'].textContent = pendingPrayerMessage;
                }
            } catch (_error) {
                if (!scope.closed) field['prayer-status'].textContent = pending ? pendingPrayerMessage :
                    '目前無法準備代禱，請稍後再試。';
            } finally {
                prayerBusy = false;
                if (!scope.closed) updatePrayerControls();
            }
        }

        scope.listen(field['prayer-form'], 'submit', event => {
            event.preventDefault();
            return submitPrayer(false);
        });
        scope.listen(field['prayer-retry'], 'click', () => submitPrayer(true));
        scope.listen(field['proxy-form'], 'submit', async event => {
            event.preventDefault();
            if (scope.closed || proxyBusy || field['proxy-form'].hidden) return;
            const contactId = field['proxy-contact'].value;
            const localSunday = field['proxy-sunday'].value;
            if (!memberIds.has(contactId) || !isLocalSunday(localSunday)) {
                field['proxy-status'].textContent = '請選擇可代登成員及出席週的星期日。';
                return;
            }

            proxyBusy = true;
            for (const key of ['proxy-contact', 'proxy-sunday', 'proxy-submit']) field[key].disabled = true;
            field['proxy-status'].textContent = '正在登記出席…';
            try {
                const result = await request('/proxy', { contactId, localSunday });
                scope.assertActive();
                if (lostIdentity(result.status)) return;
                if (result.status === 200) {
                    field['proxy-contact'].value = '';
                    field['proxy-sunday'].value = '';
                    field['proxy-status'].textContent = '已登記出席。';
                } else if (result.status === 400) {
                    field['proxy-status'].textContent = '請核對可代登的出席週。';
                } else {
                    hideProxy();
                    field['proxy-status'].textContent = result.status === 403 ? '目前沒有小組代登權限。' :
                        '尚未確認登記結果。請重新開啟此頁。';
                }
            } catch (_error) {
                if (!scope.closed) {
                    hideProxy();
                    field['proxy-status'].textContent = '尚未確認登記結果。請重新開啟此頁。';
                }
            } finally {
                proxyBusy = false;
                if (!scope.closed)
                    for (const key of ['proxy-contact', 'proxy-sunday', 'proxy-submit']) field[key].disabled = false;
            }
        });

        scope.listen(field.login, 'click', async () => {
            if (field.login.disabled || scope.closed) return;
            field.login.disabled = true;
            const owner = router.createPageScope(win);
            requests.add(owner);
            try { await owner.waitFor(win.liff.login()); }
            catch (_error) {
                if (!scope.closed) field.status.textContent = '目前無法登入 LINE，請稍後再試。';
            } finally {
                owner.dispose();
                requests.delete(owner);
                if (!scope.closed) field.login.disabled = false;
            }
        });

        try {
            const config = await router.loadConfig(win, scope);
            if (!config) throw new Error('Daily configuration unavailable');
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            scope.assertActive();
            if (!win.liff.getIDToken()) {
                field.login.hidden = false;
                field.status.textContent = '請先登入 LINE。';
                return scope;
            }
            subject = win.liff.getDecodedIDToken()?.sub;
            if (typeof subject !== 'string' || subject.length !== 33 || !/^U[0-9a-f]{32}$/.test(subject))
                throw new Error('Daily session unavailable');
            const issued = await request('/context', undefined, true);
            scope.assertActive();
            if (lostIdentity(issued.status)) return scope;
            if (issued.status !== 200 || !validTicket(issued.data?.contextTicket))
                throw new Error('Daily page context unavailable');
            contextTicket = issued.data.contextTicket;
            field.status.textContent = '';
            field.operations.hidden = false;
            field['proxy-status'].textContent = '正在確認小組代登權限…';
            await loadProxy();
        } catch (_error) {
            if (!scope.closed) {
                scope.dispose();
                field.status.textContent = '無法開啟教會日常，請重新開啟此頁。';
            }
        }
        return scope;
    }

    return Object.freeze({ startDailyPage });
}));
