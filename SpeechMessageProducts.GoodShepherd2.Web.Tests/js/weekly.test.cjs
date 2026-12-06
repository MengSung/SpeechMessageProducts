/*
檔案整體說明
目的與定位：驗證好牧人 2.0 小組週報儀表在瀏覽器拿到已發布純值時的列驗證。
主要功能與流程：以 Node 執行頁面實際使用的 readSnapshot，讓兩筆同名小組保留，
並分別注入重複正式識別、跨週、部分缺值以及無法對應資料列的區域總計。
使用邊界與維護：測試只有在該次執行存在的合成物件，沒有 DOM、服務端、帳號、LINE 或
網路資源，不把純資料核對算成手機驗收。原始回覆被修改後，已準備的候選不能跟著改變。
*/
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const { readSnapshot } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/weekly/weekly.js');
const { isGuid } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');

function candidate() {
    return {
        version: 1, weekKey: '20261206',
        rows: [
            { groupId: '00000000-0000-0000-0000-000000000001', path: ['第一區', '同名'], present: 0, newcomers: 0, linkedAttendance: 0 },
            { groupId: '00000000-0000-0000-0000-000000000002', path: ['第一區', '同名'], present: null, newcomers: null, linkedAttendance: null }
        ],
        totals: { uploaded: 1, unknown: 1, present: 0, newcomers: 0, linkedAttendance: 0 }
    };
}

test('同名正式列保留，未知與已回報零人分開，且不借用來源的可變集合', () => {
    const source = candidate();
    const displayed = readSnapshot(source, '20261206', isGuid);
    source.rows[0].path[0] = '改變前一來源';
    assert.deepEqual(displayed.rows, [['第一區／同名', 0, 0, 0], ['第一區／同名', null, null, null]]);
});

test('重複正式識別、不同週及與列不相符的統計拒絕整份候選', () => {
    const duplicate = candidate();
    duplicate.rows[1].groupId = duplicate.rows[0].groupId;
    assert.throws(() => readSnapshot(duplicate, '20261206', isGuid), /Duplicate weekly row/);
    const wrongTotal = candidate();
    wrongTotal.totals.present = 42;
    assert.throws(() => readSnapshot(wrongTotal, '20261206', isGuid), /Inconsistent weekly totals/);
    assert.throws(() => readSnapshot(candidate(), '20261213', isGuid), /Invalid weekly snapshot/);
});

test('未回報的部分列不能顯示殘留的簽到紀錄', () => {
    const partial = candidate();
    partial.rows[1].linkedAttendance = 1;
    assert.throws(() => readSnapshot(partial, '20261206', isGuid), /Incomplete weekly row/);
});
