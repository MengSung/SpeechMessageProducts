/*
 * 檔案整體說明
 * 目的與定位：保存好牧人 2.0 所有規劃中 LIFF 功能的固定本機路由表，由 liff-router.js
 * 在同源以固定檔案路徑載入，不讀取網址、部署設定、使用者身分或租戶資料。
 * 主要功能與流程：輸出 01 §3.1 核定的功能鍵及規劃書 11.2 的 A0 入口，每個鍵只對應自身目錄的 index.html；
 * Node 測試以 CommonJS 取得凍結物件，瀏覽器只經單次 callback 交給當頁路由 scope。
 * 使用邊界與維護：此表僅作導覽 allowlist，不提供授權。路由器再次驗證鍵與路徑完全相符，
 * 未存在的頁面由路由器以固定訊息提示。資料是公開常數，無請求或使用者狀態、timer、listener
 * 或網路工作；修改前須同步核對 01 §3.1 與路由契約測試，並檢查 UTF-8 無 BOM、CRLF、末尾 CRLF。
 */
(function (root, factory) {
    'use strict';
    const routes = factory();
    if (typeof module === 'object' && module.exports) {
        module.exports = routes;
    } else if (root && typeof root.__goodShepherd2RegisterRoutes === 'function') {
        root.__goodShepherd2RegisterRoutes(routes);
    }
}(typeof globalThis !== 'undefined' ? globalThis : this, function () {
    'use strict';
    return Object.freeze({
        apply: '/liff/apply/index.html',
        pricing: '/liff/pricing/index.html',
        'trial-help': '/liff/trial-help/index.html',
        faq: '/liff/faq/index.html',
        contact: '/liff/contact/index.html',
        courses: '/liff/courses/index.html',
        offering: '/liff/offering/index.html',
        venue: '/liff/venue/index.html',
        leave: '/liff/leave/index.html',
        billing: '/liff/billing/index.html',
        register: '/liff/register/index.html',
        me: '/liff/me/index.html',
        admin: '/liff/admin/index.html',
        bulletin: '/liff/bulletin/index.html',
        daily: '/liff/daily/index.html',
        care: '/liff/care/index.html',
        calendar: '/liff/calendar/index.html',
        service: '/liff/service/index.html',
        import: '/liff/import/index.html',
        weekly: '/liff/weekly/index.html',
        dashboard: '/liff/dashboard/index.html'
    });
}));
