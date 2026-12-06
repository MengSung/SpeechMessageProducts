/*
檔案整體說明
目的與定位：好牧人 2.0 G3-1 會友行事曆控制器，使用共用 LIFF 存活期與同源接口讀取本次授權事件。
主要功能與流程：選擇日、週或月及本地日期；權威時間從伺服器取得。整份校驗含正式主鍵唯一、日期格式、
類別白名單與教會時區。按 UTC 內容以教會時區顯示，所有事件名稱用 DOM textContent。
使用邊界與維護：請求才借用 ID token，每次工作最多一個在途查詢。以已驗查詢前後的 LIFF 主體比對阻擋晚到
回覆。切換篩選先清空既有資料，離頁或授權失效清除清單和畫面，借用的子 scope 及計時器歸還。
沒有 Cookie、Storage、批次發送或跨頁資料。合成測試注入錯列、異身分、取消，驗收實機須同輪正式證據。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) module.exports = factory();
    else void factory().startCalendarPage(root, root.LiffRouter);
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    const views = new Set(['day', 'week', 'month']);
    const types = new Map([
        [100000000, '主日'], [100000001, '課程'], [100000002, '小組'], [100000003, '服事'],
        [100000004, '場地'], [100000005, '教會活動'], [100000006, '停課或改期'], [100000007, '個人']
    ]);

    /** 純本地曆日用 UTC 午夜做界面比較，從不作為當地事件時間。 */
    function dateKey(value) {
        if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(value)) return false;
        const parsed = new Date(value);
        return Number.isFinite(parsed.getTime()) && parsed.toISOString().slice(0, 10) === value;
    }

    /** 只接受明確 UTC 瞬間；當地瀏覽器時區不能改變事件原時刻。 */
    function utcInstant(value) {
        if (typeof value !== 'string' ||
            !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(value))
            return null;
        const parsed = new Date(value);
        return Number.isFinite(parsed.getTime()) && parsed.toISOString().slice(0, 19) === value.slice(0, 19)
            ? parsed : null;
    }

    /** 完整檢核後才組裝當次 UI 純值。效期來自教會日曆，格式及重複正式 ID 失敗時整頁不顯示。 */
    function prepareCalendar(router, result, requested) {
        if (!dateKey(result?.selectedDate) || !dateKey(result.from) || !dateKey(result.until) ||
            result.from > result.selectedDate || result.selectedDate >= result.until ||
            requested !== 'today' && result.selectedDate !== requested || typeof result.ianaTimeZoneId !== 'string' ||
            !/^[A-Za-z_+0-9-]+(?:\/[A-Za-z_+0-9-]+){0,3}$/.test(result.ianaTimeZoneId) || result.ianaTimeZoneId.length > 64 ||
            !Array.isArray(result.items) || result.items.length > 500)
            throw new Error('行事曆資料無效');

        const zone = new Intl.DateTimeFormat('zh-TW', {
            timeZone: result.ianaTimeZoneId, month: 'numeric', day: 'numeric', weekday: 'short',
            hour: '2-digit', minute: '2-digit', hourCycle: 'h23'
        });
        const keys = new Set();
        const items = result.items.map(item => {
            const from = utcInstant(item?.fromUtc);
            const until = utcInstant(item?.untilUtc);
            if (typeof item?.id !== 'string' || !router.isGuid(item.id) || keys.has(item.id.toLowerCase()) ||
                !types.has(item.type) || typeof item.name !== 'string' || !item.name.trim() || item.name.length > 100 ||
                !from || !until || from >= until)
                throw new Error('行事曆事件無效');
            keys.add(item.id.toLowerCase());
            return { name: item.name, description: types.get(item.type) + ' · ' + zone.formatRange(from, until) };
        });

        const lastDay = new Date(new Date(result.until).getTime() - 86_400_000).toISOString().slice(0, 10);
        return { selected: result.selectedDate, period: result.from === lastDay ? result.from : result.from + ' 至 ' + lastDay, items };
    }

    /** 每頁只有一個 scope 持有所有監聽；讀取結果全部通過才同步發布。 */
    async function startCalendarPage(win, router) {
        const page = router.createPageScope(win);
        const node = key => win.document.getElementById('calendar-' + key);
        const el = Object.fromEntries(['status', 'login', 'content', 'filter', 'view', 'date', 'submit',
            'result', 'period', 'events'].map(key => [key, node(key)]));
        let active;
        let subject;

        function clearCalendar() {
            el.events.replaceChildren();
            el.period.textContent = '';
            el.result.hidden = true;
        }

        page.addCleanup(() => {
            active?.dispose();
            subject = undefined;
            clearCalendar();
            el.date.value = '';
            el.content.hidden = true;
            el.login.hidden = true;
            el.status.textContent = '';
        });

        function stopForLogin() {
            page.dispose();
            el.status.textContent = '登入或授權已變更，請重新開啟行事曆。';
        }

        /** 不使用 Session，登入只依共用 LIFF SDK；離頁仍由外層 scope 取消。 */
        page.listen(el.login, 'click', async () => {
            if (el.login.hidden || el.login.disabled || page.closed) return;
            el.login.disabled = true;
            try { await page.waitFor(win.liff.login()); }
            catch (_error) { if (!page.closed) el.status.textContent = '目前無法登入 LINE。'; }
            finally { if (!page.closed) el.login.disabled = false; }
        });

        async function load(view, date) {
            if (page.closed || active || !views.has(view) || date !== 'today' && !dateKey(date)) return;
            clearCalendar();
            el.status.textContent = '正在讀取行事曆…';
            const token = win.liff.getIDToken();
            const matches = () => token === win.liff.getIDToken() && subject === win.liff.getDecodedIDToken()?.sub;
            if (typeof token !== 'string' || !token || token.length > 16384 || !matches()) {
                stopForLogin();
                return;
            }

            const owner = router.createPageScope(win);
            active = owner;
            el.submit.disabled = true;
            try {
                await owner.waitFor((async () => {
                    const uri = '/api/gs2/calendar/' + view + '/' + date;
                    const response = await win.fetch(uri, {
                        method: 'GET', headers: { Authorization: 'Bearer ' + token }, cache: 'no-store',
                        credentials: 'omit', referrerPolicy: 'no-referrer', redirect: 'error', signal: owner.signal
                    });
                    if (response.status === 401 || response.status === 403 || !matches()) {
                        stopForLogin();
                        return;
                    }
                    if (!response.ok) {
                        if (response.body) await response.body.cancel();
                        throw new Error('行事曆查詢未完成');
                    }

                    const result = await response.json();
                    owner.assertActive();
                    if (!matches()) {
                        stopForLogin();
                        return;
                    }
                    const candidate = prepareCalendar(router, result, date);
                    const content = win.document.createDocumentFragment();
                    for (const item of candidate.items) {
                        const row = win.document.createElement('li');
                        const name = win.document.createElement('strong');
                        const detail = win.document.createElement('p');
                        name.textContent = item.name;
                        detail.textContent = item.description;
                        row.append(name, detail);
                        content.append(row);
                    }
                    el.events.replaceChildren(content);
                    el.period.textContent = candidate.period;
                    el.date.value = candidate.selected;
                    el.result.hidden = false;
                    el.status.textContent = candidate.items.length ? '' : '這段期間沒有活動。';
                })());
            } catch (_error) {
                if (!page.closed) {
                    if (!matches()) stopForLogin();
                    else el.status.textContent = '目前無法讀取行事曆。';
                }
            } finally {
                owner.dispose();
                active = undefined;
                if (!page.closed) el.submit.disabled = false;
            }
        }

        page.listen(el.filter, 'submit', event => {
            event.preventDefault();
            return load(el.view.value, el.date.value);
        });

        try {
            const configuration = await router.loadConfig(win, page);
            if (!configuration) throw new Error('行事曆設定無法使用');
            await page.waitFor(win.liff.init({ liffId: configuration.liffId }));
            page.assertActive();
            if (!win.liff.getIDToken()) {
                el.login.hidden = false;
                el.status.textContent = '請先登入 LINE。';
                return page;
            }
            subject = win.liff.getDecodedIDToken()?.sub;
            if (typeof subject !== 'string' || !/^U[0-9a-f]{32}$/.test(subject)) throw new Error('身分無效');
            el.content.hidden = false;
            await load('week', 'today');
            return page;
        } catch (_error) {
            if (!page.closed) {
                page.dispose();
                el.status.textContent = '目前無法開啟行事曆。';
            }
            return page;
        }
    }

    return Object.freeze({ startCalendarPage, prepareCalendar });
}));
