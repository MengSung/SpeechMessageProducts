/*
檔案整體說明
目的與定位：直接執行好牧人 2.0 管理中心的教會識別、牧養層名與祝福控制器，以合成 LIFF、DOM 及 HTTP 測試實際產品邏輯。
主要功能與流程：確認初次讀回後才能送出、PUT 帶同次編輯標記，版本衝突保持草稿並停用重送，
只有使用者明確重新載入才替換草稿。教會範圍變動立即清除畫面。權限清單驗證同名角色保留、
重複及空白識別拒絕、權限失效與離頁清除資料。
角色指派涵蓋同名會友的選擇、正式指派識別、原票證重試及離頁歸還。待審清單覆蓋同名、重複主鍵、撤權與離頁。
管理員邀請注入遺失的 POST 回覆、拒絕與延遲回應，驗證原操作重送、拒絕時不顯示明碼及離頁清除。
使用邊界與維護：測試不連網，僅持有個別案例擁有的事件、假資料與請求記錄。結束以 pagehide 釋放
scope、清除 DOM 值並驗證計時器歸零。此為離線驗證，手機及實際授權仍須另驗。
*/
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const { webcrypto } = require('node:crypto');
const { startSettingsPage } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/admin/settings.js');

const endpoint = '/api/gs2/admin/settings/church-identity';
const blessingEndpoint = '/api/gs2/admin/settings/blessing';
const layersEndpoint = '/api/gs2/admin/settings/pastoral-layer-names';
const rolesEndpoint = '/api/gs2/admin/settings/roles';
const adminInviteEndpoint = '/api/onboarding/admin-invite';
const reviewsEndpoint = '/api/gs2/admin/registration-reviews';
const tag = '"' + 'a'.repeat(64) + '"';

/** 建立單案控制環境，直接等待委派給真實控制器的事件處理。 */
function createPage(t, saveStatus, blessingReplies, layerReplies, roleReplies, assignmentReplies, reviewReplies, adminInviteReplies, selection) {
    const ids = ['settings-status', 'identity-form', 'church-name', 'theme-color', 'save-button',
        'reload-button', 'login-button'];
    if (blessingReplies) ids.push('blessing-form', 'blessing-status', 'blessing-save', 'blessing-reload',
        'blessing-login', 'attendance-reply', 'birthday-push', 'anniversary-push', 'blessing-send-time',
        'blessing-role-level', 'blessing-maximum-count');
    if (layerReplies) ids.push('pastoral-layers-form', 'pastoral-layers-status', 'pastoral-layers-save',
        'pastoral-layers-reload', 'pastoral-layers-login', 'pastoral-layer-1', 'pastoral-layer-2', 'pastoral-layer-3', 'pastoral-layer-4');
    if (assignmentReplies) ids.push('role-member-search', 'role-member-name', 'role-member-find',
        'role-assignment-controls', 'role-member-select', 'role-assignment-select', 'role-assignment-apply',
        'role-assignment-status');
    if (adminInviteReplies) ids.push('admin-invite-issue', 'admin-invite-status', 'admin-invite-result');
    const nodes = Object.fromEntries(ids.map(id => [id, { value: '', checked: false, hidden: false, disabled: false }]));
    if (assignmentReplies) {
        for (const id of ['role-member-select', 'role-assignment-select']) {
            nodes[id].children = [];
            nodes[id].replaceChildren = function (...children) { this.children = children; };
        }
    }
    if (roleReplies) {
        nodes['roles-list'] = { children: [], replaceChildren(...children) { this.children = children; } };
        nodes['roles-status'] = {};
        nodes['roles-reload'] = {};
    }
    if (reviewReplies) {
        nodes['registration-review-list'] = { children: [], replaceChildren(...children) { this.children = children; } };
        nodes['registration-review-status'] = {};
        nodes['registration-review-reload'] = {};
    }
    if (selection) {
        for (const id of ['registration-selection-form', 'registration-selection-contact',
            'registration-selection-save', 'registration-selection-status'])
            nodes[id] = { value: '', hidden: false, children: [], replaceChildren(...children) { this.children = children; } };
    }
    const requests = [];
    const listeners = new Map();
    const timers = new Set();
    let reads = 0;
    let initialized = false;
    for (const target of Object.values(nodes)) {
        target.addEventListener = (name, fn) => listeners.set(target, { name, fn });
        target.removeEventListener = () => listeners.delete(target);
    }

    const win = {
        AbortController,
        crypto: webcrypto,
        URLSearchParams,
        location: { search: selection?.search ?? '' },
        setTimeout(callback, delay) {
            const timer = setTimeout(callback, delay);
            timers.add(timer);
            return timer;
        },
        clearTimeout(timer) { timers.delete(timer); clearTimeout(timer); },
        addEventListener(name, fn) { listeners.set(win, { name, fn }); },
        removeEventListener() { listeners.delete(win); },
        document: { getElementById: id => nodes[id], createElement: tagName => ({ tagName }) },
        liff: {
            async init() { initialized = true; },
            getIDToken() { assert.ok(initialized); return 'synthetic-id-token'; }
        },
        async fetch(url, init) {
            requests.push({ url, init });
            if (url === '/api/liff/config') return response(200, { liffId: 'offline' });
            if (selection && url === selection.endpoint) return selection.replies.shift();
            const replies = (url === reviewsEndpoint ? reviewReplies : undefined) ?? assignmentReplies?.get(url) ?? adminInviteReplies?.get(url) ??
                (url === blessingEndpoint ? blessingReplies : url === layersEndpoint ? layerReplies : url === rolesEndpoint ? roleReplies : null);
            if (replies) {
                assert.equal(init.headers.Authorization, 'Bearer synthetic-id-token');
                const reply = replies.shift();
                if (reply instanceof Error) throw reply;
                assert.ok(reply);
                return reply;
            }
            assert.equal(url, endpoint);
            assert.equal(init.headers.Authorization, 'Bearer synthetic-id-token');
            assert.equal(init.cache, 'no-store');
            assert.equal(init.redirect, 'error');
            if (init.method === 'PUT') return response(Array.isArray(saveStatus) ? saveStatus.shift() : saveStatus, { version: 3 });
            reads += 1;
            return response(200, { version: reads + 1, churchName: reads === 1 ? '原教會' : '最新教會', themeColor: '#2F5F4F' });
        }
    };
    t.after(() => {
        listeners.get(win)?.fn();
        assert.equal(listeners.size, 0);
        assert.equal(timers.size, 0);
        assert.equal(nodes['church-name'].value, '');
        if (blessingReplies) {
            assert.equal(nodes['birthday-push'].checked, false);
            assert.equal(nodes['blessing-maximum-count'].value, '');
        }
        if (layerReplies) assert.equal(nodes['pastoral-layer-1'].value, '');
        if (roleReplies) assert.deepEqual(nodes['roles-list'].children, []);
        if (reviewReplies) assert.deepEqual(nodes['registration-review-list'].children, []);
        if (assignmentReplies) {
            assert.equal(nodes['role-member-name'].value, '');
            assert.deepEqual(nodes['role-member-select'].children, []);
            assert.equal(nodes['role-assignment-controls'].hidden, true);
        }
    });
    return {
        win, nodes, requests,
        hide() { listeners.get(win)?.fn(); },
        async event(id) { await listeners.get(nodes[id]).fn({ preventDefault() {} }); }
    };
}

/** 建立含同源編輯標記的合成 HTTP 回應。 */
function response(status, data) {
    return { status, ok: status >= 200 && status < 300, headers: { get: key => key.toLowerCase() === 'etag' ? tag : null },
        async json() { return data; }, body: { async cancel() {} } };
}

test('同名會友以正式主鍵選擇，撤銷未確認時原票證只核發一次', async t => {
    const contactId = '10000000-0000-4000-8000-000000000001';
    const second = '10000000-0000-4000-8000-000000000002';
    const roleId = '20000000-0000-4000-8000-000000000001';
    const assignmentId = '30000000-0000-4000-8000-000000000001';
    const assignmentRoute = rolesEndpoint + '/assignments';
    const ticketRoute = rolesEndpoint + '/assignment-ticket';
    const replies = new Map([
        [rolesEndpoint + '/member-search', [response(200, [{ id: contactId, name: '同名' }, { id: second, name: '同名' }])]],
        [rolesEndpoint, [response(200, [{ id: roleId, name: '管理員', code: 'admin', isAdministrator: true, isActive: true }])]],
        [assignmentRoute + '?contactId=' + contactId, [response(200, [{ id: assignmentId, roleId, isActive: true }])]],
        [ticketRoute, [response(200, { ticket: 'synthetic_role_ticket' })]],
        [assignmentRoute, [response(503), response(204)]]
    ]);
    const page = createPage(t, 200, null, null, null, replies);
    await startSettingsPage(page.win);
    page.nodes['role-member-name'].value = '同名';
    await page.event('role-member-search');
    const member = page.nodes['role-member-select'];
    assert.deepEqual(member.children.slice(1).map(option => option.value), [contactId, second]);
    assert.notEqual(member.children[1].textContent, member.children[2].textContent);
    member.value = contactId;
    await page.event('role-member-select');
    page.nodes['role-assignment-select'].value = roleId;
    await page.event('role-assignment-select');
    assert.equal(page.nodes['role-assignment-apply'].textContent, '撤銷指派');
    await page.event('role-assignment-apply');
    assert.equal(member.disabled, true);
    assert.equal(page.nodes['role-assignment-apply'].textContent, '重試原指派');
    await page.event('role-assignment-apply');
    const issued = page.requests.filter(request => request.url === ticketRoute);
    assert.equal(issued.length, 1);
    assert.deepEqual(JSON.parse(issued[0].init.body), { action: 'revoke', assignmentId });
    const applied = page.requests.filter(request => request.url === assignmentRoute);
    assert.equal(applied.length, 2);
    for (const request of applied) {
        assert.equal(request.init.method, 'POST');
        assert.equal(request.init.headers['X-Role-Change-Ticket'], 'synthetic_role_ticket');
        assert.equal(request.init.body, undefined);
    }
    assert.match(page.nodes['role-assignment-status'].textContent, /已確認/);
    assert.deepEqual(member.children, []);
});

test('使用讀回版號與標記儲存，成功後可用新版號繼續編輯', async t => {
    const page = createPage(t, 200);
    await startSettingsPage(page.win);
    page.nodes['church-name'].value = '更新教會';
    await page.event('identity-form');
    const put = page.requests.find(request => request.init.method === 'PUT').init;
    assert.equal(put.headers['If-Match'], tag);
    assert.deepEqual(JSON.parse(put.body), { expectedVersion: 2, churchName: '更新教會', themeColor: '#2F5F4F' });
    assert.match(page.nodes['settings-status'].textContent, /已儲存/);
    assert.equal(page.nodes['save-button'].disabled, false);
});

test('品牌送件未確認時只重送原表單及原編輯標記', async t => {
    const page = createPage(t, [503, 200]);
    await startSettingsPage(page.win);
    page.nodes['church-name'].value = '原送件';
    page.nodes['theme-color'].value = '#224433';
    await page.event('identity-form');
    assert.match(page.nodes['settings-status'].textContent, /原送件/);
    assert.equal(page.nodes['church-name'].disabled, true);
    assert.equal(page.nodes['save-button'].disabled, false);

    page.nodes['church-name'].value = '第二份表單';
    await page.event('identity-form');
    const [first, retry] = page.requests.filter(r => r.init.method === 'PUT').map(r => r.init);
    assert.equal(retry.headers['If-Match'], first.headers['If-Match']);
    assert.equal(retry.body, first.body);
    assert.equal(page.nodes['church-name'].value, '原送件');
    assert.equal(page.nodes['church-name'].disabled, false);
});

test('版本衝突保留草稿並停用重送，手動讀取才替換草稿', async t => {
    const page = createPage(t, 409);
    await startSettingsPage(page.win);
    page.nodes['church-name'].value = '待處理草稿';
    await page.event('identity-form');
    assert.equal(page.nodes['church-name'].value, '待處理草稿');
    assert.equal(page.nodes['save-button'].disabled, true);
    await page.event('identity-form');
    assert.equal(page.requests.filter(request => request.init.method === 'PUT').length, 1);
    await page.event('reload-button');
    assert.equal(page.nodes['church-name'].value, '最新教會');
    assert.equal(page.nodes['save-button'].disabled, false);
});

test('教會範圍變動時清除舊教會草稿', async t => {
    const page = createPage(t, 412);
    await startSettingsPage(page.win);
    page.nodes['church-name'].value = '原教會草稿';
    await page.event('identity-form');
    assert.equal(page.nodes['church-name'].value, '');
    assert.equal(page.nodes['identity-form'].hidden, true);
    assert.equal(page.nodes['save-button'].disabled, true);
});

/** 舊教會的明確設定值，付費開關初始為關。 */
function blessing(version, overrides = {}) {
    return response(200, {
        version, attendanceReply: true, birthdayPush: false, anniversaryPush: false, sendTime: '08:00',
        minimumRoleLevel: 10, maximumCount: null, ...overrides
    });
}

test('祝福卡保存獨立開關、時間、門檻與空白上限', async t => {
    const page = createPage(t, 200, [blessing(0), response(200, { version: 1 })]);
    await startSettingsPage(page.win);
    assert.equal(page.nodes['blessing-form'].hidden, false);
    assert.equal(page.nodes['birthday-push'].checked, false);
    page.nodes['birthday-push'].checked = true;
    page.nodes['blessing-send-time'].value = '09:15';
    page.nodes['blessing-role-level'].value = '50';
    await page.event('blessing-form');
    const put = page.requests.find(request => request.url === blessingEndpoint && request.init.method === 'PUT').init;
    assert.equal(put.headers['If-Match'], tag);
    assert.deepEqual(JSON.parse(put.body), {
        expectedVersion: 0, attendanceReply: true, birthdayPush: true, anniversaryPush: false,
        sendTime: '09:15', minimumRoleLevel: 50, maximumCount: null
    });
    assert.match(page.nodes['blessing-status'].textContent, /已儲存/);
});

for (const rejection of [response(409), response(412), new Error('合成傳輸失敗')]) {
    test(`祝福卡遇到 ${rejection.status ?? '傳輸失敗'} 時停用重送並重新讀回`, async t => {
        const page = createPage(t, 200, [blessing(1), rejection, blessing(2, { maximumCount: 8 })]);
        await startSettingsPage(page.win);
        page.nodes['birthday-push'].checked = true;
        page.nodes['blessing-maximum-count'].value = '2';
        await page.event('blessing-form');
        assert.equal(page.nodes['blessing-save'].disabled, true);
        assert.equal(page.nodes['birthday-push'].checked, rejection.status !== 412);
        await page.event('blessing-form');
        await page.event('blessing-reload');
        assert.equal(page.nodes['blessing-maximum-count'].value, '8');
        assert.deepEqual(page.requests.filter(entry => entry.url === blessingEndpoint).map(entry => entry.init.method),
            ['GET', 'PUT', 'GET']);
    });
}

test('牧養層名依四個位置保存，版本衝突後須先重新讀取', async t => {
    const page = createPage(t, 200, null, [
        response(200, { version: 1, layerNames: ['原牧區', null, '小組', null] }),
        response(409), response(200, { version: 2, layerNames: ['最新牧區', null, null, null] }),
        response(200, { version: 3 })
    ]);
    await startSettingsPage(page.win);
    assert.equal(page.nodes['pastoral-layer-1'].value, '原牧區');
    assert.equal(page.nodes['pastoral-layer-3'].value, '小組');
    page.nodes['pastoral-layer-1'].value = '待處理草稿';
    await page.event('pastoral-layers-form');
    assert.equal(page.nodes['pastoral-layers-save'].disabled, true);
    assert.equal(page.nodes['pastoral-layer-1'].value, '待處理草稿');
    await page.event('pastoral-layers-form');
    await page.event('pastoral-layers-reload');
    assert.equal(page.nodes['pastoral-layer-1'].value, '最新牧區');
    page.nodes['pastoral-layer-4'].value = ' 小組 ';
    await page.event('pastoral-layers-form');
    const requests = page.requests.filter(entry => entry.url === layersEndpoint);
    assert.deepEqual(requests.map(entry => entry.init.method), ['GET', 'PUT', 'GET', 'PUT']);
    assert.equal(requests[3].init.headers['If-Match'], tag);
    assert.deepEqual(JSON.parse(requests[3].init.body), { expectedVersion: 2, layerNames: ['最新牧區', null, null, '小組'] });
});

test('角色保留同名正式資料，權限拒絕時清除原清單', async t => {
    const first = { id: '11111111-1111-1111-1111-111111111111', name: '同名 <b>角色</b>', code: 'one',
        isAdministrator: false, isActive: true };
    const second = { ...first, id: '22222222-2222-2222-2222-222222222222', code: 'two',
        isAdministrator: true, isActive: false };
    const page = createPage(t, 200, null, null, [response(200, [first, second]), response(403)]);
    await startSettingsPage(page.win);
    const list = page.nodes['roles-list'];
    await page.event('roles-reload');
    assert.equal(list.children.length, 2);
    assert.ok(list.children.every(row => row.tagName === 'li' && row.textContent.includes(first.name)));
    const request = page.requests.find(entry => entry.url === rolesEndpoint).init;
    assert.equal(request.method, 'GET');
    assert.equal(request.credentials, 'omit');
    assert.equal(request.cache, 'no-store');
    assert.equal(request.redirect, 'error');
    await page.event('roles-reload');
    assert.deepEqual(list.children, []);
    assert.match(page.nodes['roles-status'].textContent, /權限/);
});

test('角色回應有重複或空白正式主鍵時不發布部分清單', async t => {
    const role = { id: '11111111-1111-1111-1111-111111111111', name: '一般會友', code: 'member',
        isAdministrator: false, isActive: true };
    const page = createPage(t, 200, null, null, [
        response(200, [role, { ...role, code: 'other' }]),
        response(200, [{ ...role, id: '00000000-0000-0000-0000-000000000000' }]),
        response(200, [])
    ]);
    await startSettingsPage(page.win);
    for (let index = 0; index < 2; index += 1) {
        await page.event('roles-reload');
        assert.deepEqual(page.nodes['roles-list'].children, []);
        assert.match(page.nodes['roles-status'].textContent, /無法讀取/);
    }
    await page.event('roles-reload');
    assert.match(page.nodes['roles-status'].textContent, /目前沒有/);
});

test('離頁在角色讀取途中取消請求並拒絕延遲回應', async t => {
    let release;
    const delayed = response(200, []);
    delayed.json = () => new Promise(resolve => { release = resolve; });
    const page = createPage(t, 200, null, null, [delayed]);
    await startSettingsPage(page.win);
    const read = page.event('roles-reload');
    await Promise.resolve();
    assert.equal(typeof release, 'function');
    page.hide();
    release([{ id: '11111111-1111-1111-1111-111111111111', name: '原教會角色', code: 'member',
        isAdministrator: false, isActive: true }]);
    await read;
    assert.deepEqual(page.nodes['roles-list'].children, []);
    assert.equal(page.nodes['roles-reload'].disabled, true);
    assert.equal(page.requests.find(entry => entry.url === rolesEndpoint).init.signal.aborted, true);
});

test('待審清單保留同名正式案件，拒絕重複主鍵並在撤權及離頁時清除', async t => {
    const first = { id: '10000000-0000-4000-8000-000000000001', name: '<同名>',
        phoneSuffix: '123', expiresAt: '2027-01-04T04:30:00+00:00', needsReconciliation: true };
    const second = { ...first, id: '10000000-0000-4000-8000-000000000002', phoneSuffix: '456',
        needsReconciliation: false };
    const replies = [response(200, [first, second]), response(200, [first, first]), response(403), response(200, [second])];
    const page = createPage(t, 200, null, null, null, null, replies);
    await startSettingsPage(page.win);

    const list = page.nodes['registration-review-list'];
    const status = page.nodes['registration-review-status'];
    await page.event('registration-review-reload');
    assert.equal(list.children.length, 2);
    assert.match(list.children[0].textContent, /<同名>.*123.*待核對原審核單/);
    assert.match(list.children[1].textContent, /<同名>.*456/);
    assert.ok(list.children.every(item => item.innerHTML === undefined));
    await page.event('registration-review-reload');
    assert.deepEqual(list.children, []);
    assert.match(status.textContent, /無法讀取/);
    await page.event('registration-review-reload');
    assert.deepEqual(list.children, []);
    assert.match(status.textContent, /沒有查詢/);
    await page.event('registration-review-reload');
    assert.equal(list.children.length, 1);
    page.hide();
    assert.deepEqual(list.children, []);
    assert.equal(status.textContent, '');
    const queries = page.requests.filter(item => item.url === reviewsEndpoint);
    assert.equal(queries.length, 4);
    assert.ok(queries.every(item => item.init.method === 'GET' && item.init.cache === 'no-store'));
});


test('第二位管理員邀請在回覆遺失時只重送原操作，確認後顯示並在離頁清除', async t => {
    const expiry = new Date(Date.now() + 86400000).toISOString();
    const page = createPage(t, 200, null, null, null, null, null, new Map([
        [adminInviteEndpoint + '/operation', [response(200, { operation: 'original_operation' })]],
        [adminInviteEndpoint, [new Error('response lost'), response(200, { code: 'K2D7F4M9', expiresAt: expiry })]]
    ]));
    await startSettingsPage(page.win);

    const button = page.nodes['admin-invite-issue'];
    const result = page.nodes['admin-invite-result'];
    await page.event('admin-invite-issue');
    assert.equal(result.textContent, '');
    assert.match(button.textContent, /重試原邀請/);
    await page.event('admin-invite-issue');
    assert.match(result.textContent, /K2D7F4M9.*有效至/);
    assert.equal(button.disabled, true);
    assert.equal(page.requests.filter(request => request.url === adminInviteEndpoint + '/operation').length, 1);
    const writes = page.requests.filter(request => request.url === adminInviteEndpoint);
    assert.equal(writes.length, 2);
    for (const { init } of writes) {
        assert.equal(init.method, 'POST');
        assert.equal(init.headers['X-Admin-Invite-Operation'], 'original_operation');
        assert.equal(init.body, undefined);
        assert.equal(init.cache, 'no-store');
        assert.equal(init.credentials, 'omit');
        assert.equal(init.redirect, 'error');
    }
    page.hide();
    assert.equal(result.textContent, '');
    assert.equal(result.hidden, true);
});

test('管理員權限拒絕及失效操作不得顯示明碼或重新發新操作', async t => {
    for (const [prepare, issue, expectedWrites] of [
        [response(403), [], 0],
        [response(200, { operation: 'original_operation' }), [response(403)], 1]
    ]) {
        const page = createPage(t, 200, null, null, null, null, null, new Map([
            [adminInviteEndpoint + '/operation', [prepare]],
            [adminInviteEndpoint, issue]
        ]));
        await startSettingsPage(page.win);
        await page.event('admin-invite-issue');
        await page.event('admin-invite-issue');
        assert.equal(page.nodes['admin-invite-result'].textContent, '');
        assert.match(page.nodes['admin-invite-status'].textContent, /權限|失效/);
        assert.equal(page.requests.filter(request => request.url === adminInviteEndpoint + '/operation').length, 1);
        assert.equal(page.requests.filter(request => request.url === adminInviteEndpoint).length, expectedWrites);
    }
});

test('管理員邀請等候回應時離頁，取消送出並丟棄延遲明碼', async t => {
    let release;
    const delayed = response(200);
    const ready = new Promise(ready => {
        delayed.json = () => new Promise(resolve => { release = resolve; ready(); });
    });
    const page = createPage(t, 200, null, null, null, null, null, new Map([
        [adminInviteEndpoint + '/operation', [response(200, { operation: 'original_operation' })]],
        [adminInviteEndpoint, [delayed]]
    ]));
    await startSettingsPage(page.win);

    const pending = page.event('admin-invite-issue');
    await ready;
    assert.equal(typeof release, 'function');
    page.hide();
    release({ code: 'K2D7F4M9', expiresAt: new Date(Date.now() + 86400000).toISOString() });
    await pending;
    assert.equal(page.nodes['admin-invite-result'].textContent, '');
    assert.equal(page.requests.find(request => request.url === adminInviteEndpoint).init.signal.aborted, true);
});


test('發碼回應期間 LIFF 身分改變，拒絕發布及重送原操作', async t => {
    let release;
    const delayed = response(200);
    const ready = new Promise(ready => {
        delayed.json = () => new Promise(resolve => { release = resolve; ready(); });
    });
    const page = createPage(t, 200, null, null, null, null, null, new Map([
        [adminInviteEndpoint + '/operation', [response(200, { operation: 'original_operation' })]],
        [adminInviteEndpoint, [delayed]]
    ]));
    await startSettingsPage(page.win);

    const pending = page.event('admin-invite-issue');
    await ready;
    assert.equal(typeof release, 'function');
    page.win.liff.getIDToken = () => 'changed-synthetic-id-token';
    release({ code: 'K2D7F4M9', expiresAt: new Date(Date.now() + 86400000).toISOString() });
    await pending;
    await page.event('admin-invite-issue');
    assert.equal(page.nodes['admin-invite-result'].textContent, '');
    assert.equal(page.nodes['admin-invite-issue'].disabled, true);
    assert.match(page.nodes['admin-invite-status'].textContent, /登入已失效/);
    assert.equal(page.requests.filter(request => request.url === adminInviteEndpoint).length, 1);
});


test('原邀請結果未確認後切換 LIFF 身分，原憑據不會送到新身分', async t => {
    const page = createPage(t, 200, null, null, null, null, null, new Map([
        [adminInviteEndpoint + '/operation', [response(200, { operation: 'original_operation' })]],
        [adminInviteEndpoint, [new Error('response lost')]]
    ]));
    await startSettingsPage(page.win);
    await page.event('admin-invite-issue');
    page.win.liff.getIDToken = () => 'changed-synthetic-id-token';
    await page.event('admin-invite-issue');
    assert.equal(page.nodes['admin-invite-issue'].disabled, true);
    assert.match(page.nodes['admin-invite-status'].textContent, /登入已失效/);
    assert.equal(page.requests.filter(request => request.url === adminInviteEndpoint).length, 1);
});

test('原卡明選必須主動指定唯一候選或新建，保存後只提示回原卡決定', async t => {
    const id = '10000000-0000-4000-8000-000000000001';
    const contact = '20000000-0000-4000-8000-000000000001';
    const route = reviewsEndpoint + '/' + id + '/selection';
    const selection = { endpoint: route, search: '?review=' + id, replies: [
        response(200, { draftVersion: '9007199254740993', candidates: [{ id: contact, name: '合成會友', phoneSuffix: '123' }] }),
        response(200, { selectionVersion: '12' })
    ] };
    const page = createPage(t, 200, null, null, null, null, null, null, selection);
    await startSettingsPage(page.win);
    const select = page.nodes['registration-selection-contact'];
    const status = page.nodes['registration-selection-status'];
    assert.equal(select.children.length, 3);
    await page.event('registration-selection-form');
    assert.equal(page.requests.filter(item => item.url === route).length, 1);
    select.value = contact;
    await page.event('registration-selection-form');
    const posts = page.requests.filter(item => item.url === route && item.init.method === 'POST');
    assert.equal(posts.length, 1);
    assert.deepEqual(JSON.parse(posts[0].init.body), { draftVersion: '9007199254740993', contactId: contact, createNew: false });
    assert.match(status.textContent, /回原審核卡/);
    page.hide();
    assert.deepEqual(select.children, []);
});
