/*
檔案整體說明
目的與定位：離線驗證 G1-7 本人資料的頁面與登入狀態隔離。
主要功能與流程：合成 DOM、LIFF 及延後傳輸，核對固定同源路徑、文字發布、切換登入及離頁撤銷。
使用邊界與維護：測試各自擁有所有元素與合成回應，不讀真實 SDK 或資料，不建立計時器及背景工作。
測試等待延後傳輸完成，確認舊結果未發布並清空資料；真實手機另驗。
*/
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const { startProfilePage } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/me/profile.js');

const validProfile = Object.freeze({ churchName: '測試教會', fullName: '<b>合成會友</b>', phone: null,
    group: '晨光小組', commitment: '會友', birthday: '1990-04-16', anniversary: null });

function fixture(data = validProfile) {
    const nodes = new Map();
    const element = name => {
        if (!nodes.has(name)) nodes.set(name, { hidden: true, textContent: '' });
        return nodes.get(name);
    };
    let token = 'synthetic-initial';
    let cleanup = () => {};
    let request;
    const scope = {
        closed: false,
        addCleanup(callback) { cleanup = callback; },
        listen() {},
        waitFor(value) { return Promise.resolve(value); },
        assertActive() { if (this.closed) throw new Error('page closed'); },
        dispose() { this.closed = true; cleanup(); }
    };
    const win = {
        document: { getElementById: id => element(id.slice('profile-'.length)) },
        liff: { init() {}, getIDToken() { return token; } },
        location: { search: '?church=foreign&contact=foreign' }
    };
    const router = {
        createPageScope() { return scope; },
        async loadConfig() { return { liffId: 'synthetic' }; },
        async requestJson(_win, _scope, path, headers) {
            request = { path, headers };
            return typeof data === 'function' ? await data() : { ok: true, status: 200, data };
        }
    };
    return { element, scope, win, router, changeIdentity() { token = 'synthetic-replaced'; },
        get request() { return request; } };
}

test('本人頁只呼叫固定端點，純文字呈現且離頁清空', async () => {
    const f = fixture();
    await startProfilePage(f.win, f.router);
    assert.deepEqual(f.request, { path: '/api/gs2/me', headers: { Authorization: 'Bearer synthetic-initial' } });
    assert.equal(f.element('fullName').textContent, validProfile.fullName);
    assert.equal(f.element('values').hidden, false);
    f.scope.dispose();
    assert.equal(f.element('fullName').textContent, '');
    assert.equal(f.element('values').hidden, true);
});

test('舊登入的在途資料不會發布', async () => {
    let f;
    f = fixture(() => {
        f.changeIdentity();
        return { ok: true, status: 200, data: validProfile };
    });
    await startProfilePage(f.win, f.router);
    assert.equal(f.element('fullName').textContent, '');
    assert.equal(f.element('login').hidden, false);
});

test('缺一個欄位就保留空畫面', async () => {
    const f = fixture({ churchName: '測試教會', fullName: '不應發布' });
    await startProfilePage(f.win, f.router);
    assert.equal(f.element('fullName').textContent, '');
    assert.equal(f.element('retry').hidden, false);
});
