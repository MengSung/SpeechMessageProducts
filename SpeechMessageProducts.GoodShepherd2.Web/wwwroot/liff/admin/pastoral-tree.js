/*
檔案整體說明
目的與定位：管理中心的牧養節點編輯表單，經已初始化的 LIFF 呼叫同源牧養 API。
主要功能與流程：驗證完整樹、唯一節點及父鏈，再按正式識別呈現新增與搬移選項。
提交使用當次讀回版本及標記，成功後讀回權威資料。版本衝突或未知結果停止重送。
使用邊界與維護：權限及教會由伺服器判定。Token 僅用於當次請求，樹及草稿只存在頁面記憶體。
沿用管理中心 scope 的逾時及離頁取消，清除事件、草稿及選項。控制器不保存全域資料。
*/
(function (root, factory) {
    'use strict';
    const pastoral = factory();
    if (typeof module === 'object' && module.exports) module.exports = pastoral;
    else root.PastoralTreeAdmin = pastoral;
}(globalThis, function () {
    'use strict';
    const endpoint = '/api/gs2/admin/settings/pastoral-tree';
    const guid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/;
    const validId = value => typeof value === 'string' && guid.test(value) && value !== '00000000-0000-0000-0000-000000000000';

    /** 先驗證所有節點再產生選單路徑，不以名稱辨認節點或填入 HTML。 */
    function parseTree(data) {
        if (!Array.isArray(data.nodes) || data.nodes.length > 5000) throw new Error('Invalid pastoral tree');
        const nodes = new Map();
        for (const node of data.nodes) {
            if (!node || !validId(node.id) || nodes.has(node.id) ||
                (node.parentId !== null && !validId(node.parentId)) ||
                typeof node.name !== 'string' || !node.name.trim() || node.name.length > 100)
                throw new Error('Invalid pastoral node');
            nodes.set(node.id, { id: node.id, parentId: node.parentId, name: node.name });
        }
        const labelCounts = new Map();
        for (const node of nodes.values()) {
            const path = [node];
            while (path.at(-1).parentId !== null) {
                const parent = nodes.get(path.at(-1).parentId);
                if (!parent || path.length === 4 || path.includes(parent)) throw new Error('Invalid pastoral path');
                path.push(parent);
            }
            node.path = path;
            node.label = path.slice().reverse().map(part => part.name).join(' › ');
            labelCounts.set(node.label, (labelCounts.get(node.label) ?? 0) + 1);
        }
        for (const node of nodes.values()) {
            if (labelCounts.get(node.label) > 1) node.label += ` (${node.id})`;
        }
        return nodes;
    }

    /** 借用管理中心 scope 管理同源請求、回應消費及逾時。 */
    async function request(win, scope, method, edit) {
        scope.assertActive();
        const token = win.liff.getIDToken();
        if (typeof token !== 'string' || !token) return { status: 401 };
        const headers = { Authorization: `Bearer ${token}` };
        if (edit) {
            headers['Content-Type'] = 'application/json';
            headers['If-Match'] = edit.tag;
        }
        return scope.waitFor((async () => {
            const response = await win.fetch(endpoint, {
                method, headers, body: edit ? JSON.stringify(edit.values) : undefined,
                credentials: 'omit', cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer', signal: scope.signal
            });
            if (!response.ok || scope.signal.aborted) {
                if (response.body) await response.body.cancel();
                scope.assertActive();
                return { status: response.status };
            }
            const data = await response.json();
            scope.assertActive();
            // 同一次請求期間如果登入主體切換，不發布先前回應。
            if (win.liff.getIDToken() !== token) return { status: 412 };
            const tag = response.headers.get('etag');
            if (!data || !Number.isInteger(data.version) || data.version < 0 || data.version > 2147483647 ||
                !/^"[0-9a-f]{64}"$/.test(tag ?? '')) throw new Error('Invalid pastoral response');
            return { status: response.status, data, tag };
        })());
    }

    /** 表單與節點資料由當頁擁有。每次只接受一個操作，離頁後不得再發布。 */
    async function mountPastoralTree(win, scope) {
        const find = id => win.document.getElementById(id);
        const form = find('pastoral-form');
        if (!form) return;
        const nodeInput = find('pastoral-node');
        const nameField = find('pastoral-name-field');
        const nameInput = find('pastoral-name');
        const parentInput = find('pastoral-parent');
        const submit = find('pastoral-submit');
        const reload = find('pastoral-reload');
        const status = find('pastoral-status');
        let current = null;
        let busy = false;

        function clear() {
            current = null;
            form.hidden = true;
            nodeInput.replaceChildren();
            parentInput.replaceChildren();
            nameInput.value = '';
            submit.disabled = true;
        }

        function setBusy(value) {
            busy = value;
            nodeInput.disabled = value || current === null;
            parentInput.disabled = value || current === null;
            nameInput.disabled = value || current === null;
            submit.disabled = value || current === null;
            reload.disabled = value || scope.signal.aborted;
        }

        function option(value, label) {
            const element = win.document.createElement('option');
            element.value = value;
            element.textContent = label;
            return element;
        }

        function updateParents() {
            if (!current) return;
            const moving = current.nodes.get(nodeInput.value);
            nameField.hidden = Boolean(moving);
            nameInput.required = !moving;
            submit.textContent = moving ? '搬移節點' : '新增節點';
            const choices = [option('', '無上層（根節點）')];
            for (const destination of current.nodes.values()) {
                if (!destination.path.includes(moving)) choices.push(option(destination.id, destination.label));
            }
            parentInput.replaceChildren(...choices);
            parentInput.value = moving?.parentId ?? '';
        }

        function rejectIdentity(code) {
            clear();
            status.textContent = code === 401 ? '請重新登入。' : code === 403 ?
                '您沒有這項牧養操作的權限。' : '登入或教會範圍已變更，請重新載入。';
        }

        async function read(successMessage = '') {
            clear();
            status.textContent = '正在讀取牧養架構…';
            const result = await request(win, scope, 'GET');
            if ([401, 403, 412].includes(result.status)) {
                rejectIdentity(result.status);
                return;
            }
            if (result.status !== 200) throw new Error('Pastoral read failed');
            const nodes = parseTree(result.data);
            current = { nodes, version: result.data.version, tag: result.tag };
            nodeInput.replaceChildren(option('', '新增節點'), ...Array.from(nodes.values(), node => option(node.id, node.label)));
            nodeInput.value = '';
            updateParents();
            form.hidden = false;
            status.textContent = successMessage;
        }

        async function reloadTree() {
            if (busy || scope.closed || scope.signal.aborted) return;
            setBusy(true);
            try { await read(); }
            catch (_error) {
                if (!scope.closed) status.textContent = scope.signal.aborted ?
                    '讀取逾時，請重新開啟此頁。' : '無法讀取牧養架構，請重新載入。';
            } finally { if (!scope.closed) setBusy(false); }
        }

        scope.addCleanup(() => { clear(); status.textContent = ''; });
        scope.listen(nodeInput, 'change', updateParents);
        scope.listen(reload, 'click', reloadTree);
        scope.listen(form, 'submit', async event => {
            event.preventDefault();
            if (busy || !current || scope.closed || scope.signal.aborted) return;
            const nodeId = nodeInput.value;
            const parentId = parentInput.value || null;
            const moving = current.nodes.get(nodeId);
            const parent = current.nodes.get(parentId);
            const name = nameInput.value.trim();
            if ((nodeId && !moving) || (parentId && (!parent || parent.path.includes(moving))) ||
                (!moving && (!name || name.length > 100))) {
                status.textContent = '請檢查節點名稱及上層。';
                return;
            }
            const values = { expectedVersion: current.version, parentId, ...(moving ? { nodeId } : { name }) };
            const expected = current.version + (moving && moving.parentId === parentId ? 0 : 1);
            const tag = current.tag;
            setBusy(true);
            status.textContent = '正在儲存…';
            let confirmed = false;
            try {
                const result = await request(win, scope, moving ? 'PUT' : 'POST', { tag, values });
                if ([401, 403, 412].includes(result.status)) {
                    rejectIdentity(result.status);
                } else if (result.status === 400) {
                    status.textContent = '無法儲存，請確認上層與四層限制。';
                } else if (result.status === 409) {
                    current = null;
                    status.textContent = '牧養架構已變更。重新載入後再編輯。';
                } else if (result.status === 200 && result.data.version === expected &&
                    validId(result.data.nodeId) && (!moving || result.data.nodeId === nodeId)) {
                    confirmed = true;
                    await read('已儲存。');
                } else {
                    throw new Error('Unknown pastoral result');
                }
            } catch (_error) {
                if (!scope.closed) {
                    current = null;
                    status.textContent = confirmed ? '已儲存，請重新載入查閱最新架構。' :
                        scope.signal.aborted ? '無法確認儲存結果，請重新開啟此頁查閱。' :
                            '無法確認儲存結果，請重新載入並確認異動是否已生效。';
                }
            } finally { if (!scope.closed) setBusy(false); }
        });
        await reloadTree();
    }

    return Object.freeze({ mountPastoralTree });
}));
