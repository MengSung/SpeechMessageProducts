/*
檔案整體說明
目的與定位：驗證 G1-1 apply LIFF 頁面只以 LINE SDK 身分呼叫受保護申請 API，並沿同一 correlation ID 安全重送。
主要功能與流程：使用 Node 內建 test/strict assert 載入產品 UMD 模組，以合成 window、LIFF SDK、sessionStorage、FormData、HTTP response 與 timer 執行頁面啟動和提交；同分頁更換 ID Token 時驗證伺服器輪替後的 correlation 覆寫舊值。
故障注入與決定性斷言：假 fetch 記錄 Authorization、路徑及本文；測試斷言身分 token 只來自 SDK、表單不含 applicant userId、第二次載入重用伺服器 correlation ID、未知結果重送沿原 ID，且重複統編回應只顯示末四碼。
資源與隔離：每項測試建立獨立 window/DOM/listener/storage；pagehide 必須 abort 在途 fetch、移除 listener 並重置表單。初始化失敗或未登入時也須立即回到同一排空基線，且不開放送出。沒有真實 LINE、D365、SQL、網路或跨測試共享 mutable state；結果不代表 LIFF 手機實機驗收。
*/
'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const apply = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/apply/apply.js');

const correlation = '51bf8529-9952-4ddb-bf3e-90c2f6bc4421';

function response(data, ok = true, status = 200) {
    return { ok, status, body: { cancel: async () => {} }, json: async () => data };
}

function createWindow(fetchHandler, options = {}) {
    const {
        storedCorrelation = null,
        storage = new Map(),
        idToken = 'verified-id-token-from-sdk'
    } = options;
    const listeners = new Map();
    const values = new Map([
        ['organizationName', '恩典教會'],
        ['organizationAddress', '台北市中正區測試路 1 號'],
        ['estimatedMemberCount', '120'],
        ['taxId', '12345678'],
        ['registrationNumber', ''],
        ['contactName', '申請人'],
        ['contactPhone', '0912345678'],
        ['contactEmail', 'apply@example.test'],
        ['consentAccepted', 'on']
    ]);
    const form = {
        hidden: false,
        reportValidity: () => true,
        reset() { this.resetCalls = (this.resetCalls || 0) + 1; },
        addEventListener(name, callback) { listeners.set(name, callback); },
        removeEventListener(name) { listeners.delete(name); }
    };
    const button = { disabled: false };
    const status = { textContent: '', dataset: {} };
    const elements = new Map([
        ['application-form', form],
        ['submit-application', button],
        ['status', status]
    ]);
    if (storedCorrelation) storage.set('gs2-apply-correlation-v1', storedCorrelation);
    const win = {
        AbortController,
        document: {
            head: { appendChild() { throw new Error('Unexpected SDK script load'); } },
            createElement() { throw new Error('Unexpected SDK script creation'); },
            getElementById(id) { return elements.get(id); }
        },
        location: {},
        sessionStorage: {
            getItem(key) { return storage.get(key) ?? null; },
            setItem(key, value) { storage.set(key, value); }
        },
        setTimeout,
        clearTimeout,
        addEventListener(name, callback) { listeners.set(name, callback); },
        removeEventListener(name) { listeners.delete(name); },
        fetch: fetchHandler,
        liff: {
            async init(options) { win.initOptions = options; },
            isLoggedIn: () => true,
            getIDToken: () => idToken
        },
        FormData: class {
            constructor() {}
            get(name) { return values.get(name) ?? null; }
        },
        _elements: { form, button, status, listeners, values, storage }
    };
    return win;
}

async function waitUntil(predicate) {
    for (let attempt = 0; attempt < 50; attempt++) {
        if (predicate()) return;
        await new Promise(resolve => setTimeout(resolve, 0));
    }
    assert.fail('Timed out waiting for the page operation.');
}

test('LIFF submission uses the verified SDK token and the server-issued correlation ID', async () => {
    const calls = [];
    const win = createWindow(async (url, options) => {
        calls.push({ url, options });
        if (url === '/api/liff/config') return response({ speechMessageLiffId: 'speechmessage-apply-liff' });
        if (url === '/api/onboarding/apply/existing') return response({ correlationId: correlation, outcome: 'New' });
        return response({ outcome: 'Created' });
    });

    const scope = await apply.start(win);
    assert.equal(win.initOptions.liffId, 'speechmessage-apply-liff');
    assert.equal(win._elements.storage.get('gs2-apply-correlation-v1'), correlation);
    assert.equal(win._elements.listeners.has('submit'), true, win._elements.status.textContent);

    win._elements.listeners.get('submit')({ preventDefault() {} });
    await waitUntil(() => win._elements.form.hidden || win._elements.status.dataset.kind === 'error');
    assert.equal(win._elements.form.hidden, true,
        `${win._elements.status.textContent}; calls=${calls.map(call => call.url).join(',')}`);

    const submitCall = calls.find(call => call.url === '/api/onboarding/apply');
    assert.equal(submitCall.options.headers.Authorization, 'Bearer verified-id-token-from-sdk');
    assert.deepEqual(JSON.parse(submitCall.options.body), {
        correlationId: correlation,
        organizationName: '恩典教會',
        organizationAddress: '台北市中正區測試路 1 號',
        estimatedMemberCount: 120,
        taxId: '12345678',
        registrationNumber: '',
        contactName: '申請人',
        contactPhone: '0912345678',
        contactEmail: 'apply@example.test',
        consentAccepted: true
    });
    assert.equal(JSON.stringify(submitCall.options.body).includes('userId'), false);
    assert.equal(win._elements.status.textContent, '申請已送出。');

    scope.dispose();
    assert.equal(win._elements.listeners.size, 0);
    assert.equal(win._elements.form.resetCalls, 1);
});

test('correlation conflict reveals only the four-character suffix', () => {
    assert.deepEqual(apply.applyOutcome({ outcome: 'ExistingOpenApplication', maskedCaseSuffix: '7A2B' }), {
        kind: 'error', message: '已有申請中的案件，案件編號末四碼為 7A2B。'
    });
    assert.deepEqual(apply.applyOutcome({ outcome: 'CorrelationConflict', caseNumber: 'PRIVATE-CASE-1234' }), {
        kind: 'error', message: '目前無法送出申請，請稍後再試。'
    });
});

test('account switch stores the server-rotated correlation before enabling the form', async () => {
    const previousCorrelation = correlation;
    const rotatedCorrelation = '712b22b5-35b2-4517-988b-44c189d83bb5';
    const storage = new Map([['gs2-apply-correlation-v1', previousCorrelation]]);
    const calls = [];
    const win = createWindow(async (url, options) => {
        calls.push({ url, options });
        if (url === '/api/liff/config') return response({ speechMessageLiffId: 'speechmessage-apply-liff' });
        return response({ outcome: 'NoExistingApplication', correlationId: rotatedCorrelation });
    }, { storage, idToken: 'verified-id-token-for-next-applicant' });

    const scope = await apply.start(win);

    const lookup = calls.find(call => call.url.startsWith('/api/onboarding/apply/existing'));
    assert.equal(lookup.url, '/api/onboarding/apply/existing');
    assert.equal(lookup.options.headers['X-Application-Correlation'], previousCorrelation);
    assert.equal(lookup.options.headers.Authorization, 'Bearer verified-id-token-for-next-applicant');
    assert.equal(storage.get('gs2-apply-correlation-v1'), rotatedCorrelation);
    assert.equal(win._elements.listeners.has('submit'), true);

    scope.dispose();
    assert.equal(win._elements.listeners.size, 0);
});

test('pagehide aborts pending submission and clears the form owner', async () => {
    let submitStarted;
    const paths = [];
    const started = new Promise(resolve => { submitStarted = resolve; });
    const win = createWindow((url, options) => {
        paths.push(url);
        if (url === '/api/liff/config') return Promise.resolve(response({ speechMessageLiffId: 'speechmessage-apply-liff' }));
        if (url === '/api/onboarding/apply/existing') return Promise.resolve(response({ correlationId: correlation, outcome: 'New' }));
        submitStarted(options.signal);
        return new Promise((_resolve, reject) => options.signal.addEventListener('abort', () => reject(new Error('aborted')), { once: true }));
    });
    const scope = await apply.start(win);
    assert.equal(win._elements.listeners.has('submit'), true,
        `${win._elements.status.textContent}; calls=${paths.join(',')}`);
    win._elements.listeners.get('submit')({ preventDefault() {} });
    const signal = await started;

    win._elements.listeners.get('pagehide')();
    await waitUntil(() => signal.aborted);

    assert.equal(scope.closed, true);
    assert.equal(win._elements.listeners.size, 0);
    assert.equal(win._elements.form.resetCalls, 1);
});

test('initialization failure immediately disposes the application page scope', async () => {
    const win = createWindow(async url => {
        if (url === '/api/liff/config') return response({ speechMessageLiffId: 'speechmessage-apply-liff' });
        return response(null, false, 503);
    });
    const scope = await apply.start(win);

    try {
        assert.equal(win._elements.status.dataset.kind, 'error');
        assert.equal(scope.signal.aborted, true);
        assert.equal(win._elements.listeners.size, 0);
        assert.equal(win._elements.button.disabled, true);
        assert.equal(win._elements.form.resetCalls, 1);
    } finally {
        scope.dispose();
    }
});

test('logged-out applicant receives a login hint and leaves no active page scope', async () => {
    const paths = [];
    const win = createWindow(async url => {
        paths.push(url);
        return response({ speechMessageLiffId: 'speechmessage-apply-liff' });
    });
    win.liff.isLoggedIn = () => false;
    const scope = await apply.start(win);

    try {
        assert.deepEqual(paths, ['/api/liff/config']);
        assert.equal(win._elements.status.textContent, '請先登入 LINE 後再申請。');
        assert.equal(scope.signal.aborted, true);
        assert.equal(win._elements.listeners.size, 0);
        assert.equal(win._elements.button.disabled, true);
        assert.equal(win._elements.form.resetCalls, 1);
    } finally {
        scope.dispose();
    }
});
