/*
 * 檔案整體說明
 * 目的與定位：G1-8 LIFF 會友匯入控制器，提供範本、預覽、確認及去識別錯誤提示。
 * 主要功能與流程：共用路由工具初始化官方 SDK，之後每次向 SDK 借用當次登入憑證。預覽
 * 成功才保留短效票據，選檔改變即清除。確認以同一檔案重新傳送，成功顯示三種計數與 LINE 通知的待確認狀態。
 * 使用邊界與維護：只呼叫固定同源 API，瀏覽器不做授權判定或讀寫任何 storage。
 * 同頁最多一個請求，離頁中止請求、解除所有監聽並清除檔案及票據。範本下載的物件 URL
 * 在觸發下載後釋放。伺服器回應只轉為固定字串，不把檔案內容或錯誤本文寫入畫面。
 */
(function (win) {
    'use strict';
    const router = win.LiffRouter;
    const scope = router.createPageScope(win);
    const element = id => win.document.getElementById(id);
    const status = element('import-status');
    const controls = element('import-controls');
    const input = element('import-file');
    const login = element('import-login');
    const template = element('import-template');
    const preview = element('import-preview');
    const confirm = element('import-confirm');
    let receipt = null;
    let busy = false;

    const issues = Object.freeze({
        'file-size': '請選擇 2 MB 以內的 CSV。',
        'invalid-utf8': '請將檔案另存為 UTF-8 CSV。',
        'invalid-header': '欄位名稱與順序須符合範本。',
        'row-limit': '資料列數超過本次上限，請分批匯入。',
        'invalid-phone': '電話格式有誤。',
        'invalid-name': '請填寫有效姓名。',
        'invalid-csv': '欄位或引號格式有誤。',
        'duplicate-member': '同姓名及電話出現多次。',
        'ambiguous-member': '有多筆相符的既有會友，請先核對名冊。',
        'invalid-pastoral-code': '牧養節點代碼格式有誤。',
        'invalid-pastoral-reference': '找不到本教會唯一且使用中的小組參照。',
        'member-version-missing': '既有會友目前無法更新，請稍後再試。',
        'missing-rows': '檔案中沒有會友資料。',
        'preview-hash-mismatch': '檔案已變更，請重新預覽。'
    });

    /** 全部控制項共享同一個操作狀態，避免並行確認與選檔更換。 */
    function updateControls() {
        input.disabled = busy;
        template.disabled = busy;
        preview.disabled = busy || input.files.length !== 1;
        confirm.disabled = busy || receipt === null;
    }

    /** 當頁唯一資源 owner 結束時，清除票據、檔案與結果文案。 */
    scope.addCleanup(() => {
        receipt = null;
        input.value = '';
        controls.hidden = true;
        login.hidden = true;
        status.textContent = '';
    });

    /** 固定 API 路徑，由呼叫端提供此次 Bearer 與當頁唯一取消訊號。 */
    async function request(path, options) {
        scope.assertActive();
        const token = win.liff.getIDToken();
        if (typeof token !== 'string' || !token) return { ok: false, status: 401 };
        return await win.fetch('/api/gs2/import/' + path, {
            ...options, headers: { ...options.headers, Authorization: 'Bearer ' + token },
            credentials: 'omit', cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer', signal: scope.signal
        });
    }

    /** 預期輸入錯誤只接受已知代碼，不回顯回應提供的資料內容。 */
    async function showFailure(response) {
        if (response.status === 422) {
            const issue = (await response.json())?.issues?.[0];
            scope.assertActive();
            const line = Number.isSafeInteger(issue?.line) && issue.line > 0 ? '第 ' + issue.line + ' 行：' : '';
            status.textContent = line + (Object.hasOwn(issues, issue?.code) ? issues[issue.code] : '請檢查匯入檔。');
            return;
        }
        if (response.body) await response.body.cancel();
        scope.assertActive();
        login.hidden = response.status !== 401;
        status.textContent = ({ 400: '請重新預覽再確認。', 401: '請登入 LINE。', 403: '您沒有本教會的匯入權限。',
            413: '請選擇 2 MB 以內的 CSV。' })[response.status] || '未收到完成結果，請稍後檢查或重送同一檔案。';
    }

    /** 唯一操作期間停用控制項，成功或故障後只發布固定畫面文字。 */
    async function run(action) {
        if (busy || scope.closed) return;
        busy = true;
        login.hidden = true;
        updateControls();
        try { await action(); }
        catch (_error) {
            if (!scope.closed) status.textContent = '未收到完成結果，請稍後檢查或重送同一檔案。';
        } finally {
            busy = false;
            if (!scope.closed) updateControls();
        }
    }

    scope.listen(input, 'change', () => {
        receipt = null;
        status.textContent = '選擇預覽以檢查檔案。';
        updateControls();
    });
    scope.listen(login, 'click', () => void run(async () => { await win.liff.login(); }));
    scope.listen(template, 'click', () => void run(async () => {
        const response = await request('template', { method: 'GET' });
        if (!response.ok) { await showFailure(response); return; }
        const blob = await response.blob();
        scope.assertActive();
        const link = win.document.createElement('a');
        const url = win.URL.createObjectURL(blob);
        try {
            link.href = url;
            link.download = 'members-template.csv';
            link.click();
        } finally { win.URL.revokeObjectURL(url); }
        status.textContent = '範本已交給瀏覽器下載。';
    }));
    scope.listen(preview, 'click', () => void run(async () => {
        receipt = null;
        const file = input.files[0];
        if (!file || file.size > 2 * 1024 * 1024) {
            status.textContent = '請選擇 2 MB 以內的 CSV。';
            return;
        }
        status.textContent = '正在預覽…';
        const response = await request('preview', { method: 'POST', headers: { 'Content-Type': 'text/csv' }, body: file });
        if (!response.ok) { await showFailure(response); return; }
        const result = await response.json();
        scope.assertActive();
        if (typeof result?.previewReceipt !== 'string' || result.previewReceipt.length > 1024 ||
            !Number.isSafeInteger(result.acceptedCount) || result.acceptedCount < 1) throw new Error('Invalid preview');
        receipt = result.previewReceipt;
        status.textContent = '已檢核 ' + result.acceptedCount + ' 筆會友，請確認匯入。';
    }));
    scope.listen(confirm, 'click', () => void run(async () => {
        if (!receipt || input.files.length !== 1) return;
        status.textContent = '正在匯入，請稍候…';
        const response = await request('confirm', { method: 'POST', body: input.files[0],
            headers: { 'Content-Type': 'text/csv', 'X-Import-Preview': receipt } });
        if (!response.ok) {
            if (response.status === 400 || response.status === 403 || response.status === 422) receipt = null;
            await showFailure(response);
            return;
        }
        const { createdCount, updatedCount, skippedCount, isReplay, notification } = await response.json();
        scope.assertActive();
        if (![createdCount, updatedCount, skippedCount].every(value => Number.isSafeInteger(value) && value >= 0))
            throw new Error('Invalid summary');
        receipt = null;
        input.value = '';
        status.textContent = (isReplay ? '此檔案已匯入。' : '匯入完成。') +
            ' 新增 ' + createdCount + ' 筆，更新 ' + updatedCount + ' 筆，略過 ' + skippedCount + ' 筆。';
        if (notification === 'reconciliation') status.textContent += ' LINE 通知結果待確認。';
        if (notification === 'unavailable') status.textContent += ' 目前無法確認 LINE 通知。';
    }));

    void run(async () => {
        const config = await router.loadConfig(win, scope);
        if (!config) { status.textContent = '目前尚未設定 LINE 匯入。'; return; }
        await scope.waitFor(win.liff.init({ liffId: config.liffId }));
        scope.assertActive();
        if (!win.liff.getIDToken()) {
            login.hidden = false;
            status.textContent = '請登入 LINE。';
            return;
        }
        controls.hidden = false;
        status.textContent = '請選擇 CSV 檔案或下載範本。';
    });
}(window));
