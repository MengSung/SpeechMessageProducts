/*
檔案整體說明
目的與定位：驗證 G4-1 LIFF 的本人原單查證、登入範圍及頁面清理。
主要功能與流程：真實 LIFF 頁面 scope 綁定合成 DOM、假登入及 HTTP 替身，
驗證結果未知時只有原單查詢，回覆錯帳單時清空顯示。所有請求都落在本機替身。
使用邊界與維護：事件與暫存帳單只屬當次測試。pagehide 或 dispose 排空，
借出而未回覆的請求以測試閘門釋放；任何過期回應不得發布。
*/
'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const root = '../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/';
const router = require(root + 'liff-router.js');
const page = require(root + 'billing/billing.js');

const billId = 'ee1aff0a-7ada-4f29-b7ca-86c5117bd027';
const bill = Object.freeze({ billId, period: '2027-01', dueDate: '2027-02-12',
    amount: { currency: 'TWD', amount: 100 }, status: 'Unknown', canUseVirtualAccount: true });

// 以真正 EventTarget 與共用 scope 群組裝配每頁，不共享資料或 callback。
function buildPage(reconcile) {
    const nodeIds = ['status', 'bill', 'login', 'check', 'account', 'account-detail', 'period', 'amount', 'due'];
    const nodes = Object.fromEntries(nodeIds.map(key => [key, Object.assign(new EventTarget(),
        { hidden: key !== 'status', textContent: '', disabled: false })]));
    const requests = [];
    const win = Object.assign(new EventTarget(), {
        AbortController, setTimeout, clearTimeout,
        document: { getElementById: id => nodes[id.slice('billing-'.length)] },
        liff: { init: async () => {}, getIDToken: () => 'host-local' },
        fetch: async (url, options) => {
            requests.push({ url, options });
            if (url === '/api/liff/config') return Response.json({ liffId: 'test' });
            if (url === '/api/billing/current') return Response.json(bill);
            return reconcile();
        }
    });
    return { win, nodes, requests };
}

test('未知帳單只能查同一原單，異單回覆清空且不公開另一筆帳款', async () => {
    const foreign = { ...bill, billId: '8608808c-278a-4c56-814f-54a374cf1571', status: 'Due' };
    const { win, nodes, requests } = buildPage(() => Response.json(foreign));
    const scope = await page.start(win, router);
    try {
        assert.match(nodes.status.textContent, /結果尚無法確認/);
        assert.equal(nodes.check.hidden, false);
        assert.equal(nodes.account.hidden, true);
        nodes.account.dispatchEvent(new Event('click'));
        nodes.check.dispatchEvent(new Event('click'));
        nodes.check.dispatchEvent(new Event('click'));
        await new Promise(setImmediate);
        assert.deepEqual(requests.map(item => item.url), ['/api/liff/config', '/api/billing/current',
            '/api/billing/bills/' + billId + '/payment-status']);
        assert.equal(requests[2].options.method, 'POST');
        assert.equal(requests[2].options.redirect, 'error');
        assert.equal(nodes.bill.hidden, true);
        assert.equal(nodes.amount.textContent, '');
        assert.equal(nodes.status.textContent, '目前無法確認帳務。');
    } finally {
        scope.dispose();
    }
    assert.ok(scope.signal.aborted);
});

test('離頁中止原單查證並清除畫面，延遲付款回覆不得發布', async () => {
    let release;
    const pending = new Promise(resolve => { release = resolve; });
    const { win, nodes, requests } = buildPage(() => pending);
    const scope = await page.start(win, router);
    try {
        nodes.check.dispatchEvent(new Event('click'));
        win.dispatchEvent(new Event('pagehide'));
        assert.ok(requests[2].options.signal.aborted);
        release(Response.json({ ...bill, status: 'Paid' }));
        await new Promise(setImmediate);
        assert.equal(nodes.bill.hidden, true);
        assert.equal(nodes.status.textContent, '');
        assert.equal(nodes.amount.textContent, '');
        nodes.check.dispatchEvent(new Event('click'));
        assert.equal(requests.length, 3);
    } finally {
        release(Response.json(bill));
        scope.dispose();
    }
});
