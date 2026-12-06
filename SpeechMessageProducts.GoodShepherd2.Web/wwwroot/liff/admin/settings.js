/*
檔案整體說明
教會識別儲存未確認時保留同頁原表單，只允許原送件重試。離頁時一併清除。
目的與定位：控制好牧人 2.0 管理中心的教會識別、牧養層名、祝福設定及角色清單，將表單連接到固定同源端點。
主要功能與流程：先完成 LIFF 初始化才讀當次 token。表單共用頁面 scope，並各自保留版本與編輯標記。
儲存帶同一編輯標記，等待期間唯讀。衝突保留草稿並停用重送，權限或教會範圍變動清除舊草稿。
使用邊界與維護：資料只存在單頁 DOM 與頁面 scope。token 只存單次請求變數，不讀寫 storage、
不記錄文字或 token。共用 scope 管理有界逾時、離頁取消及 listener，離頁後不得再發布資料。
角色清單由使用者查詢，先驗證完整正式主鍵及欄位再以文字發布，重新查詢與離頁皆清除舊清單。
待審清單只顯示已驗正式主鍵的申請摘要，重新查詢或離頁即清除。
第二位管理員邀請只使用線 A 的同源 F6／F8 發碼入口。單頁最多保留一份伺服器發碼憑據，
回覆不明只允許當次登入人工重送同一憑據。待重送時只保留 token 摘要及憑據。確認後的明碼只顯示在當頁，離頁清除明碼及憑據。
角色指派按完整姓名查本教會會友，再核對指定會友的指派。未確認的提交只保留原票證，離頁確定清除。
取消或不明儲存結果不自動重送。離線測試驗證請求、衝突、角色資料及清理，手機另行驗收。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) {
        module.exports = factory(require('../liff-router.js'), require('./pastoral-tree.js'));
    } else {
        void factory(root.LiffRouter, root.PastoralTreeAdmin).startSettingsPage(root);
    }
}(globalThis, function (router, pastoral) {
    'use strict';
    const defaultColor = '#2f5f4f';
    const versionIsValid = value => Number.isInteger(value) && value >= 0 && value <= 2147483647;

    /** 每次重新取得當次 Bearer，只呼叫固定同源端點，失敗回應不讀取內容。 */
    async function requestJson(win, scope, endpoint, edit, post, bindAdminInvite = false) {
        scope.assertActive();
        const token = win.liff.getIDToken();
        if (typeof token !== 'string' || !token) return { status: 401 };
        let adminInviteSession;
        if (bindAdminInvite) {
            const bytes = new TextEncoder().encode(token);
            try {
                const digest = await scope.waitFor(win.crypto.subtle.digest('SHA-256', bytes));
                adminInviteSession = Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join('');
            } finally {
                bytes.fill(0);
            }
            scope.assertActive();
            if (win.liff.getIDToken() !== token || (post && post.session !== adminInviteSession))
                return { status: 412 };
        }
        const headers = { Authorization: `Bearer ${token}` };
        if (edit) {
            headers['Content-Type'] = 'application/json';
            headers['If-Match'] = edit.tag;
        }
        if (post?.values) headers['Content-Type'] = 'application/json';
        if (post?.ticket) headers['X-Role-Change-Ticket'] = post.ticket;
        if (post?.adminInviteOperation) headers['X-Admin-Invite-Operation'] = post.adminInviteOperation;
        return scope.waitFor((async () => {
            const response = await win.fetch(endpoint, {
                method: post ? 'POST' : edit ? 'PUT' : 'GET', headers,
                body: edit || post?.values ? JSON.stringify((edit ?? post).values) : undefined,
                credentials: 'omit', cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer', signal: scope.signal
            });
            if (!response.ok || scope.signal.aborted) {
                if (response.body) await response.body.cancel();
                scope.assertActive();
                return { status: response.status };
            }
            const data = response.status === 204 ? null : await response.json();
            scope.assertActive();
            if (win.liff.getIDToken() !== token) return { status: 412 };
            return { status: response.status, data, tag: response.headers.get('etag'), adminInviteSession };
        })());
    }

    /** 設定表單使用既有回應版本及編輯標記，清單不需要編輯標記。 */
    async function request(win, scope, endpoint, edit) {
        const result = await requestJson(win, scope, endpoint, edit);
        if (Object.hasOwn(result, 'data') &&
            (!result.data || !versionIsValid(result.data.version) || !/^"[0-9a-f]{64}"$/.test(result.tag ?? '')))
            throw new Error('Invalid settings response');
        return result;
    }

    /** 驗證完整角色候選後才建立畫面資料。同名可存在，正式 ID 重複一律拒絕。 */
    function buildRoleItems(document, roles) {
        if (!Array.isArray(roles) || roles.length > 256) throw new Error('Invalid roles response');
        const identities = new Set();
        return roles.map(role => {
            const id = typeof role?.id === 'string' ? role.id.toLowerCase() : '';
            if (!/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(id ?? '') ||
                id === '00000000-0000-0000-0000-000000000000' || identities.has(id) ||
                typeof role.name !== 'string' || !role.name.trim() || role.name.length > 200 ||
                typeof role.code !== 'string' || !role.code.trim() || role.code.length > 64 ||
                typeof role.isAdministrator !== 'boolean' || typeof role.isActive !== 'boolean')
                throw new Error('Invalid role');
            identities.add(id);
            const item = document.createElement('li');
            const kind = role.isAdministrator ? '，管理員' : '';
            const state = role.isActive ? '啟用' : '停用';
            item.textContent = role.name + '（' + role.code + '，' + state + kind + '）';
            return item;
        });
    }

    /** 使用既有 LIFF 頁面範圍讀取受 F8 保護的角色，重新查詢及離頁皆清除前次資料。 */
    function mountRoleDirectory(win, scope, find) {
        const list = find('roles-list');
        const status = find('roles-status');
        const reload = find('roles-reload');
        reload.disabled = false;
        scope.addCleanup(() => {
            list.replaceChildren();
            status.textContent = '';
            reload.disabled = true;
        });
        scope.listen(reload, 'click', async () => {
            if (reload.disabled || scope.closed || scope.signal.aborted) return;
            reload.disabled = true;
            list.replaceChildren();
            status.textContent = '正在讀取角色…';
            try {
                const result = await requestJson(win, scope, '/api/gs2/admin/settings/roles');
                scope.assertActive();
                if (result.status === 401 || result.status === 412) {
                    status.textContent = '請重新登入後查詢角色。';
                    return;
                }
                if (result.status === 403) {
                    status.textContent = '您沒有讀取教會角色的權限。';
                    return;
                }
                if (result.status !== 200) throw new Error('Unable to read roles');
                const items = buildRoleItems(win.document, result.data);
                list.replaceChildren(...items);
                status.textContent = items.length === 0 ? '目前沒有角色。' : '';
            } catch (_error) {
                if (!scope.closed) status.textContent = scope.signal.aborted
                    ? '讀取逾時，請重新開啟此頁。' : '無法讀取角色，請重新查詢。';
            } finally {
                if (!scope.closed) reload.disabled = scope.signal.aborted;
            }
        });
    }

    /**
     * 由已完成 LIFF 初始化的管理中心發出第二位管理員邀請。每張頁面只有一個發碼流程。
     * 線 A 的入口負責最新 F8 與教會／Channel 權威。此處只保存伺服器憑據及原登入摘要並在離頁釋放。
     */
    function mountAdminInvite(win, scope, find) {
        const endpoint = '/api/onboarding/admin-invite';
        const issue = find('admin-invite-issue');
        const status = find('admin-invite-status');
        const result = find('admin-invite-result');
        const date = new Intl.DateTimeFormat('zh-TW', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Taipei' });
        let operation = null;
        let final = false;
        issue.disabled = false;
        result.textContent = '';

        scope.addCleanup(() => {
            operation = null;
            issue.disabled = true;
            status.textContent = '';
            result.textContent = '';
            result.hidden = true;
        });

        function rejected(response) {
            if (![401, 403, 412].includes(response.status)) return false;
            status.textContent = response.status === 403
                ? '您沒有發碼權限，或原邀請操作已失效。'
                : '登入已失效，請重新登入並確認原邀請狀態。';
            operation = null;
            final = true;
            return true;
        }

        scope.listen(issue, 'click', async () => {
            if (issue.disabled || scope.closed || scope.signal.aborted) return;
            issue.disabled = true;
            status.textContent = '正在確認管理員邀請…';
            try {
                if (!operation) {
                    const prepared = await requestJson(win, scope, endpoint + '/operation', null, null, true);
                    scope.assertActive();
                    if (rejected(prepared)) return;
                    if (prepared.status !== 200 || typeof prepared.data?.operation !== 'string' ||
                        !/^[A-Za-z0-9_-]{1,256}$/.test(prepared.data.operation))
                        throw new Error('Invalid administrator invite operation');
                    operation = { adminInviteOperation: prepared.data.operation, session: prepared.adminInviteSession };
                }

                const issued = await requestJson(win, scope, endpoint, null, operation, true);
                scope.assertActive();
                if (rejected(issued)) return;
                const code = issued.data?.code;
                const expiresAt = issued.data?.expiresAt;
                if (issued.status !== 200 || typeof code !== 'string' || !/^[A-Za-z0-9]{8}$/.test(code) ||
                    typeof expiresAt !== 'string' || !/^\d{4}-\d{2}-\d{2}T[^ ]{1,32}(?:Z|[+-]\d{2}:\d{2})$/.test(expiresAt))
                    throw new Error('Invalid administrator invite result');
                const expires = new Date(expiresAt);
                if (!Number.isFinite(expires.getTime()) || expires.getTime() <= Date.now())
                    throw new Error('Invalid administrator invite expiry');
                result.textContent = '邀請碼 ' + code + '，有效至 ' + date.format(expires) + '（台北時間）。';
                result.hidden = false;
                status.textContent = '已取得管理員邀請碼。';
                operation = null;
                final = true;
            } catch (_error) {
                if (!scope.closed) {
                    status.textContent = scope.signal.aborted && operation ? '操作逾時，請先核對原邀請狀態。'
                        : operation ? '原邀請結果未確認，可重試原邀請。' : '無法準備邀請，請稍後再試。';
                }
            } finally {
                if (!scope.closed) {
                    if (scope.signal.aborted) operation = null;
                    issue.disabled = final || scope.signal.aborted;
                    issue.textContent = operation ? '重試原邀請' : '產生管理員邀請碼';
                }
            }
        });
    }

    /** 清單只在本頁借用一次 LIFF Bearer，完整驗證回應後才發布。 */
    function mountRegistrationReviews(win, scope, find) {
        const list = find('registration-review-list');
        const status = find('registration-review-status');
        const reload = find('registration-review-reload');
        reload.disabled = false;
        scope.addCleanup(() => {
            list.replaceChildren();
            status.textContent = '';
            reload.disabled = true;
        });
        scope.listen(reload, 'click', async () => {
            if (reload.disabled || scope.closed || scope.signal.aborted) return;
            reload.disabled = true;
            list.replaceChildren();
            status.textContent = '正在讀取待審案件…';
            try {
                const result = await requestJson(win, scope, '/api/gs2/admin/registration-reviews');
                scope.assertActive();
                if (result.status === 401 || result.status === 412) {
                    status.textContent = '請重新登入後查詢。';
                    return;
                }
                if (result.status === 403) {
                    status.textContent = '您沒有查詢會友註冊待審案件的權限。';
                    return;
                }
                if (result.status !== 200) throw new Error('Unable to read registration reviews');
                const items = buildRegistrationReviewItems(win, result.data);
                list.replaceChildren(...items);
                status.textContent = items.length === 0 ? '目前沒有待審案件。' : '';
            } catch (_error) {
                if (!scope.closed) status.textContent = scope.signal.aborted
                    ? '讀取逾時，請重新開啟此頁。' : '無法讀取待審案件，請重新查詢。';
            } finally {
                if (!scope.closed) reload.disabled = scope.signal.aborted;
            }
        });
    }

    /** 原卡只傳同案提示。從已驗 LIFF 讀候選並要求明選，資料與事件於離頁一併清除。 */
    async function mountRegistrationSelection(win, scope, find) {
        const form = find('registration-selection-form');
        const select = find('registration-selection-contact');
        const save = find('registration-selection-save');
        const status = find('registration-selection-status');
        const reviews = new win.URLSearchParams(win.location.search).getAll('review');
        if (reviews.length === 0) return;
        if (reviews.length !== 1 || reviews[0].length !== 36 || !router.isGuid(reviews[0])) {
            status.textContent = '無法辨識原審核案件。';
            return;
        }

        const endpoint = '/api/gs2/admin/registration-reviews/' + reviews[0].toLowerCase() + '/selection';
        const version = /^[1-9][0-9]{0,18}$/;
        let token = win.liff.getIDToken();
        let candidates;
        let draftVersion;
        const clear = () => {
            token = null;
            candidates = undefined;
            draftVersion = undefined;
            select.value = '';
            select.replaceChildren();
            form.hidden = true;
            save.disabled = true;
        };
        scope.addCleanup(() => { clear(); status.textContent = ''; });
        status.textContent = '正在讀取原審核案件…';
        try {
            const result = await requestJson(win, scope, endpoint);
            scope.assertActive();
            if (result.status !== 200 || win.liff.getIDToken() !== token ||
                typeof result.data?.draftVersion !== 'string' || !version.test(result.data.draftVersion))
                throw new Error('Selection unavailable');
            candidates = roleRecordIndex(result.data.candidates, 1000);
            const option = (value, label) => {
                const item = win.document.createElement('option');
                item.value = value;
                item.textContent = label;
                return item;
            };
            const choices = [option('', '請選擇既有會友或明確新建')];
            for (const [id, row] of candidates) {
                if (typeof row.name !== 'string' || !row.name.trim() || row.name.length > 160 ||
                    typeof row.phoneSuffix !== 'string' || !/^[0-9]{3}$/.test(row.phoneSuffix))
                    throw new Error('Invalid registration candidate');
                choices.push(option(id, row.name + '（電話末三碼 ' + row.phoneSuffix + '）'));
            }
            choices.push(option('new', '建立新會友'));
            select.replaceChildren(...choices);
            select.value = '';
            draftVersion = result.data.draftVersion;
            form.hidden = false;
            save.disabled = false;
            status.textContent = '';
        } catch (_error) {
            clear();
            if (!scope.closed) status.textContent = '無法讀取原審核案件，請重新開啟原卡。';
            return;
        }

        scope.listen(form, 'submit', async event => {
            event.preventDefault();
            if (save.disabled || scope.closed || scope.signal.aborted) return;
            if (win.liff.getIDToken() !== token) {
                clear();
                status.textContent = '登入已變更，請重新開啟原卡。';
                return;
            }
            const createNew = select.value === 'new';
            if (!createNew && !candidates?.has(select.value)) {
                status.textContent = '請選擇會友或建立新會友。';
                return;
            }
            save.disabled = true;
            try {
                const result = await requestJson(win, scope, endpoint, undefined, { values: {
                    draftVersion, contactId: createNew ? null : select.value, createNew
                } });
                scope.assertActive();
                const accepted = result.status === 200 && typeof result.data?.selectionVersion === 'string' &&
                    version.test(result.data.selectionVersion);
                clear();
                status.textContent = accepted ? '已儲存選擇，請回原審核卡確認。'
                    : '無法確認選擇，請從原卡重新查詢。';
            } catch (_error) {
                clear();
                if (!scope.closed) status.textContent = '尚未取得保存結果，請從原卡查詢。';
            }
        });
    }

    /** 以正式識別驗重，再將最少必要欄位轉成純文字，避免輸入內容成為網頁標記。 */
    function buildRegistrationReviewItems(win, rows) {
        const records = roleRecordIndex(rows, 128);
        const date = new Intl.DateTimeFormat('zh-TW', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Taipei' });
        return Array.from(records.values(), row => {
            if (typeof row.name !== 'string' || !row.name.trim() || row.name.length > 50 ||
                typeof row.phoneSuffix !== 'string' || !/^[0-9]{3}$/.test(row.phoneSuffix) ||
                typeof row.expiresAt !== 'string' || !/^(?:[0-9]{4}-[0-9]{2}-[0-9]{2})T.+(?:Z|[+]00:00)$/.test(row.expiresAt) ||
                typeof row.needsReconciliation !== 'boolean')
                throw new Error('Invalid registration review');
            const expiresAt = new Date(row.expiresAt);
            if (!Number.isFinite(expiresAt.getTime())) throw new Error('Invalid registration review expiry');
            const item = win.document.createElement('li');
            const state = row.needsReconciliation ? '，待核對原審核單' : '';
            item.textContent = row.name + '（電話末三碼 ' + row.phoneSuffix + '，到期 ' + date.format(expiresAt) + state + '）';
            return item;
        });
    }

    /** 回傳已驗證的正式識別，大小寫只做 GUID 格式正規化，不能用名稱或位置替代。 */
    function roleRecordId(value) {
        const id = typeof value === 'string' ? value.toLowerCase() : '';
        if (!/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(id) ||
            id === '00000000-0000-0000-0000-000000000000') throw new Error('Invalid record identity');
        return id;
    }

    /** 驗證作用範圍的候選完整且主鍵唯一之後，才交付本頁使用。 */
    function roleRecordIndex(rows, limit) {
        if (!Array.isArray(rows) || rows.length > limit) throw new Error('Invalid record list');
        const index = new Map();
        for (const row of rows) {
            const id = roleRecordId(row?.id);
            if (index.has(id)) throw new Error('Duplicate record identity');
            index.set(id, row);
        }
        return index;
    }

    /** 以固定文字及正式識別建立原生選項。未選擇時不預設任何可修改的目標。 */
    function roleOption(document, text, value = '') {
        const item = document.createElement('option');
        item.value = value;
        item.textContent = text;
        return item;
    }

    /** 查詢、選取與原票證提交共用頁面所有權。一段未確認的異動完成前鎖定目標，防止重複核發。 */
    function mountRoleAssignments(win, scope, find) {
        const route = '/api/gs2/admin/settings/roles';
        const form = find('role-member-search');
        const input = find('role-member-name');
        const search = find('role-member-find');
        const controls = find('role-assignment-controls');
        const members = find('role-member-select');
        const roles = find('role-assignment-select');
        const apply = find('role-assignment-apply');
        const status = find('role-assignment-status');
        const actions = { grant: '授予角色', reactivate: '重新啟用指派', revoke: '撤銷指派' };
        let churchRoles = new Map();
        let memberIndex = new Map();
        let assignments = new Map();
        let selectedMember = '';
        let pending = null;
        let busy = false;

        function updateControls() {
            const enabled = !scope.closed && !scope.signal.aborted && !busy;
            input.disabled = search.disabled = members.disabled = !enabled || pending !== null;
            roles.disabled = members.disabled || selectedMember === '';
            const assignment = assignments.get(roles.value);
            const action = assignment ? (assignment.isActive ? 'revoke' : 'reactivate') : 'grant';
            apply.disabled = !enabled || (!pending && (!selectedMember || !churchRoles.has(roles.value)));
            apply.textContent = pending ? '重試原指派' : actions[action];
        }

        function clearRoles() {
            selectedMember = '';
            assignments = new Map();
            roles.replaceChildren(roleOption(win.document, '請選擇角色'));
            roles.value = '';
        }

        function clearResults() {
            clearRoles();
            memberIndex = new Map();
            churchRoles = new Map();
            members.replaceChildren();
            members.value = '';
            controls.hidden = true;
        }

        function rejectStatus(result, fallback) {
            if ([401, 403, 412].includes(result.status)) {
                pending = null;
                input.value = '';
                clearResults();
            }
            status.textContent = {
                401: '請重新登入後查詢。',
                403: '您沒有此項操作的權限。',
                409: '角色狀態已改變或不能撤銷，請重新查詢。',
                412: '身分或操作已失效，請重新查詢。',
                422: '同名會友過多，請由教會管理員核對資料。'
            }[result.status] ?? fallback;
        }

        scope.addCleanup(() => {
            input.value = '';
            status.textContent = '';
            pending = null;
            clearResults();
            updateControls();
        });
        updateControls();

        scope.listen(form, 'submit', async event => {
            event.preventDefault();
            const name = input.value.trim();
            if (search.disabled || !name || name.length > 160) return;
            busy = true;
            clearResults();
            updateControls();
            status.textContent = '正在查詢會友…';
            try {
                const result = await requestJson(win, scope, route + '/member-search', null, { values: { name } });
                if (result.status !== 200) return rejectStatus(result, '無法查詢會友。');
                const candidates = roleRecordIndex(result.data, 100);
                const options = [roleOption(win.document, '請選擇會友')];
                for (const [id, member] of candidates) {
                    if (typeof member.name !== 'string' || !member.name.trim() || member.name.length > 160)
                        throw new Error('Invalid member name');
                    const label = candidates.size === 1 ? member.name : member.name + '（' + id + '）';
                    options.push(roleOption(win.document, label, id));
                }
                members.replaceChildren(...options);
                memberIndex = candidates;
                controls.hidden = candidates.size === 0;
                status.textContent = candidates.size === 0 ? '找不到符合姓名的會友。' : '';
            } catch (_error) {
                if (!scope.closed) status.textContent = '無法查詢會友。';
            } finally {
                busy = false;
                if (!scope.closed) updateControls();
            }
        });

        scope.listen(members, 'change', async () => {
            if (members.disabled) return;
            const contact = members.value;
            clearRoles();
            busy = true;
            updateControls();
            try {
                if (!memberIndex.has(contact)) return;
                const directory = await requestJson(win, scope, route);
                if (directory.status !== 200) return rejectStatus(directory, '無法讀取教會角色。');
                buildRoleItems(win.document, directory.data);
                const allRoles = roleRecordIndex(directory.data, 256);
                const response = await requestJson(win, scope, route + '/assignments?contactId=' + contact);
                if (response.status !== 200) return rejectStatus(response, '無法讀取會友指派。');
                const byRole = new Map();
                for (const [id, row] of roleRecordIndex(response.data, 256)) {
                    const roleId = roleRecordId(row.roleId);
                    if (byRole.has(roleId) || !allRoles.has(roleId) || typeof row.isActive !== 'boolean')
                        throw new Error('Invalid assignment row');
                    byRole.set(roleId, { id, isActive: row.isActive });
                }
                const active = new Map([...allRoles].filter(([, role]) => role.isActive));
                const options = [...active].map(([id, role]) => roleOption(win.document,
                    role.name + '（' + role.code + '，' +
                    (byRole.has(id) ? byRole.get(id).isActive ? '已指派' : '指派停用' : '未指派') + '）', id));
                roles.replaceChildren(roleOption(win.document, '請選擇角色'), ...options);
                assignments = byRole;
                churchRoles = active;
                selectedMember = contact;
                status.textContent = options.length ? '' : '目前沒有可選角色。';
            } catch (_error) {
                if (!scope.closed) status.textContent = '無法讀取會友指派。';
            } finally {
                busy = false;
                if (!scope.closed) updateControls();
            }
        });

        scope.listen(roles, 'change', updateControls);
        scope.listen(apply, 'click', async () => {
            if (apply.disabled) return;
            const roleId = roles.value;
            const assignment = assignments.get(roleId);
            const action = assignment ? (assignment.isActive ? 'revoke' : 'reactivate') : 'grant';
            busy = true;
            updateControls();
            try {
                if (!pending) {
                    const values = action === 'revoke' ? { action, assignmentId: assignment.id }
                        : { action, contactId: selectedMember, roleId };
                    const issued = await requestJson(win, scope, route + '/assignment-ticket', null, { values });
                    if (issued.status !== 200) return rejectStatus(issued, '無法準備角色異動。');
                    if (typeof issued.data?.ticket !== 'string' || !/^[A-Za-z0-9_-]{1,512}$/.test(issued.data.ticket))
                        throw new Error('Invalid role change ticket');
                    pending = issued.data.ticket;
                }
                const result = await requestJson(win, scope, route + '/assignments', null, { ticket: pending });
                if (result.status === 200 || result.status === 204) {
                    pending = null;
                    clearResults();
                    status.textContent = '角色指派已確認。請重新查詢會友查看結果。';
                } else if (result.status >= 500) {
                    status.textContent = '異動結果未確認，可重試原指派。';
                } else {
                    pending = null;
                    clearResults();
                    rejectStatus(result, '角色異動已停止，請重新查詢。');
                }
            } catch (_error) {
                if (!scope.closed) status.textContent = pending && !scope.signal.aborted
                    ? '異動結果未確認，可重試原指派。' : '請重新開啟此頁並查詢指派狀態。';
            } finally {
                busy = false;
                if (!scope.closed) updateControls();
            }
        });
    }

    /** 每張設定卡分別持有版本及草稿，序列化其操作並在離頁清除。 */
    async function mountSettingsCard(win, scope, card) {
        const { status, form, fields, save, reload, login, endpoint } = card;
        let current = null;
        let retryEdit = null;
        let busy = false;

        function clear() {
            retryEdit = null;
            current = null;
            card.clearFields();
            form.hidden = true;
            save.disabled = true;
            reload.hidden = true;
            login.hidden = true;
        }

        function setBusy(value) {
            busy = value;
            for (const field of fields) field.disabled = value || retryEdit !== null;
            save.disabled = value || current === null;
            reload.disabled = value;
            login.disabled = value;
        }

        function rejectIdentity(code) {
            clear();
            login.hidden = code !== 401;
            reload.hidden = code !== 412;
            status.textContent = code === 401 ? '請重新登入。' :
                code === 403 ? '您沒有這項教會設定的權限。' : '目前的教會已變更，請重新載入設定。';
        }

        async function read() {
            if (busy || scope.closed) return;
            retryEdit = null;
            setBusy(true);
            try {
                const result = await request(win, scope, endpoint);
                scope.assertActive();
                if ([401, 403, 412].includes(result.status)) {
                    rejectIdentity(result.status);
                    return;
                }
                const data = result.data;
                if (result.status !== 200 || !data || !card.accepts(data))
                    throw new Error('Invalid settings response');

                current = { version: data.version, tag: result.tag };
                card.fill(data);
                reload.hidden = true;
                login.hidden = true;
                form.hidden = false;
                status.textContent = '';
            } catch (_error) {
                if (!scope.closed) {
                    current = null;
                    reload.hidden = scope.signal.aborted;
                    status.textContent = scope.signal.aborted ? '讀取逾時，請重新開啟此頁。' : '無法讀取設定，請重新載入。';
                }
            } finally {
                if (!scope.closed) setBusy(false);
            }
        }

        scope.addCleanup(() => { clear(); status.textContent = ''; });
        clear();
        scope.listen(form, 'submit', async event => {
            event.preventDefault();
            if (busy || current === null || scope.closed || scope.signal.aborted) return;
            const values = retryEdit?.values ?? card.collect();
            if (!card.accepts(values)) {
                status.textContent = card.invalidMessage;
                return;
            }
            const edit = retryEdit ?? { tag: current.tag, values: { expectedVersion: current.version, ...values } };
            setBusy(true);
            status.textContent = '正在儲存…';
            try {
                const result = await request(win, scope, endpoint, edit);
                scope.assertActive();
                if ([401, 403, 412].includes(result.status)) {
                    rejectIdentity(result.status);
                } else if (result.status === 400) {
                    retryEdit = null;
                    status.textContent = card.invalidMessage;
                } else if (result.status === 409) {
                    retryEdit = null;
                    current = null;
                    reload.hidden = false;
                    status.textContent = '設定已被更新。草稿已保留，重新載入會取代目前草稿。';
                } else if (result.status === 200 && result.data.version === edit.values.expectedVersion + 1) {
                    retryEdit = null;
                    reload.hidden = true;
                    current = { version: result.data.version, tag: result.tag };
                    card.fill(edit.values);
                    status.textContent = '已儲存。';
                } else {
                    throw new Error('Unknown save result');
                }
            } catch (_error) {
                if (!scope.closed && card.canReplay && !scope.signal.aborted) {
                    retryEdit = edit;
                    reload.hidden = false;
                    status.textContent = '尚未確認儲存結果，可重送原送件。';
                } else if (!scope.closed) {
                    retryEdit = null;
                    current = null;
                    reload.hidden = scope.signal.aborted;
                    status.textContent = scope.signal.aborted
                        ? '無法確認儲存結果，請重新開啟此頁查閱。'
                        : '無法確認儲存結果，請重新載入設定查閱。';
                }
            } finally {
                if (!scope.closed) setBusy(false);
            }
        });

        scope.listen(reload, 'click', read);
        scope.listen(login, 'click', async () => {
                if (scope.closed || scope.signal.aborted || login.disabled) return;
                login.disabled = true;
                try {
                    await scope.waitFor(Promise.resolve(win.liff.login()));
                } catch (_error) {
                    if (!scope.closed) status.textContent = '無法重新登入，請重新開啟此頁。';
                } finally {
                    if (!scope.closed) login.disabled = false;
                }
        });
        await read();
    }

    /** 將兩個可編輯的品牌欄位綁定識別表單，維持原有預設色及讀寫格式。 */
    function identityCard(find) {
        const name = find('church-name');
        const color = find('theme-color');
        function fill(data) {
            name.value = data.churchName ?? '';
            color.value = data.themeColor ?? defaultColor;
        }
        return {
            canReplay: true,
            endpoint: '/api/gs2/admin/settings/church-identity', form: find('identity-form'), status: find('settings-status'),
            save: find('save-button'), reload: find('reload-button'), login: find('login-button'), fields: [name, color],
            clearFields: () => fill({}), fill,
            collect: () => ({ churchName: name.value.trim(), themeColor: color.value }),
            accepts: data => (data.churchName === null || (typeof data.churchName === 'string' && data.churchName.length <= 256)) &&
                (data.themeColor === null || /^#[0-9a-f]{6}$/i.test(data.themeColor)),
            invalidMessage: '請檢查教會名稱與主題色，主題色須與白字有足夠對比。'
        };
    }

    /** 祝福表單只承載核定選項，空白上限在 JSON 中送出 null。 */
    function blessingCard(find) {
        const attendance = find('attendance-reply');
        const birthday = find('birthday-push');
        const anniversary = find('anniversary-push');
        const time = find('blessing-send-time');
        const level = find('blessing-role-level');
        const maximum = find('blessing-maximum-count');
        function fill(data) {
            attendance.checked = data.attendanceReply ?? false;
            birthday.checked = data.birthdayPush ?? false;
            anniversary.checked = data.anniversaryPush ?? false;
            time.value = data.sendTime ?? '';
            level.value = String(data.minimumRoleLevel ?? '');
            maximum.value = String(data.maximumCount ?? '');
        }
        return {
            endpoint: '/api/gs2/admin/settings/blessing', form: find('blessing-form'), status: find('blessing-status'),
            save: find('blessing-save'), reload: find('blessing-reload'), login: find('blessing-login'),
            fields: [attendance, birthday, anniversary, time, level, maximum], clearFields: () => fill({}), fill,
            collect: () => ({
                attendanceReply: attendance.checked, birthdayPush: birthday.checked, anniversaryPush: anniversary.checked,
                sendTime: time.value, minimumRoleLevel: Number(level.value),
                maximumCount: maximum.value === '' ? null : Number(maximum.value)
            }),
            accepts: data => typeof data.attendanceReply === 'boolean' && typeof data.birthdayPush === 'boolean' &&
                typeof data.anniversaryPush === 'boolean' && typeof data.sendTime === 'string' &&
                /^(?:[01][0-9]|2[0-3]):[0-5][0-9]$/.test(data.sendTime) &&
                Number.isInteger(data.minimumRoleLevel) && data.minimumRoleLevel >= 10 && data.minimumRoleLevel <= 80 &&
                (data.maximumCount === null || (versionIsValid(data.maximumCount) && data.maximumCount > 0)),
            invalidMessage: '請檢查發送時間、身分門檻與次數上限。'
        };
    }

    /** 四個層級依位置編輯。留空送出 null，同名層級仍各自保留。 */
    function pastoralLayersCard(find) {
        const fields = [1, 2, 3, 4].map(level => find(`pastoral-layer-${level}`));
        function fill(data) {
            fields.forEach((field, index) => { field.value = data.layerNames?.[index] ?? ''; });
        }
        return {
            endpoint: '/api/gs2/admin/settings/pastoral-layer-names',
            form: find('pastoral-layers-form'), status: find('pastoral-layers-status'),
            save: find('pastoral-layers-save'), reload: find('pastoral-layers-reload'), login: find('pastoral-layers-login'),
            fields, clearFields: () => fill({}), fill,
            collect: () => ({ layerNames: fields.map(field => field.value.trim() || null) }),
            accepts: data => Array.isArray(data.layerNames) && data.layerNames.length === fields.length &&
                data.layerNames.every(name => name === null || (typeof name === 'string' && name.length <= 100)),
            invalidMessage: '請檢查各層名稱。'
        };
    }

    /** 只初始化 LIFF 一次，再交由同頁各表單讀取自己所需的權威資料。 */
    async function startSettingsPage(win) {
        const scope = router.createPageScope(win);
        const find = id => win.document.getElementById(id);
        try {
            const config = await router.loadConfig(win, scope);
            if (!config) throw new Error('LIFF configuration unavailable');
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            scope.assertActive();
            if (find('registration-review-list')) mountRegistrationReviews(win, scope, find);
            if (find('roles-list')) mountRoleDirectory(win, scope, find);
            if (find('role-member-search')) mountRoleAssignments(win, scope, find);
            if (find('admin-invite-issue')) mountAdminInvite(win, scope, find);
            await Promise.all([
                find('registration-selection-form') ? mountRegistrationSelection(win, scope, find) : undefined,
                mountSettingsCard(win, scope, identityCard(find)),
                pastoral.mountPastoralTree(win, scope),
                find('pastoral-layers-form') ? mountSettingsCard(win, scope, pastoralLayersCard(find)) : undefined,
                find('blessing-form') ? mountSettingsCard(win, scope, blessingCard(find)) : undefined
            ]);
        } catch (_error) {
            if (!scope.closed) {
                for (const id of ['settings-status', 'pastoral-status', 'pastoral-layers-status', 'blessing-status', 'roles-status', 'registration-review-status', 'registration-selection-status', 'admin-invite-status']) {
                    const status = find(id);
                    if (status) status.textContent = '無法開啟管理中心，請重新開啟此頁。';
                }
            }
        }
        return scope;
    }

    return Object.freeze({ startSettingsPage });
}));
