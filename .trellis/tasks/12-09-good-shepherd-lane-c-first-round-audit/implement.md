# G2-2 執行步驟

1. 對 `WeeklyReport`, `WeeklyRollupSource`, F4 scheduling 與 F5 receipt 介面做完整 source mapping，列出每個正式 D365 欄位、型別、Lookup、key 與 CAS owner。
2. 先新增 schema definition tests，精確鎖定 `new_nodepathsnapshot`、`new_gs2weeklycontent`、`new_gs2weeklysnapshot` 欄型、requiredness、UserOwned／Audit、兩把 Active key 及 lookup target。
3. 擴充 G2 phase 10 allowlist 與 schema manifest，plan 僅有新增操作；不改既有欄型、長度、鍵順序或發布元件。
4. 先以合成 SDK 實作並測試 `D365WeeklyReportStore`、`D365WeeklySnapshotStore`、歷史 List mapping、tenant roster 與 access authority；逐筆 inject unknown outcome、duplicate key、wrong scope、CAS failure、partial transaction failure 和 cancellation。
5. 在 `AddLaneC` 只註冊由當前固定組態可解析的正式資料端。新增 composition tests，證明正式 service 型別、G2-2 endpoints、F4 handlers 和 F5 sender 全部註冊且無佔位服務。
6. 離線確認 CR-A-011 檔案開啟失敗原因；未確認前停止 schema apply，繼續其他離線項目。
7. 原因及回復證據成立後，依 02 §7 持鎖 fresh export、plan、verify、必要的 phase 10 add-only apply、LiveGS2 readback、after export，當輪通知線 A、B。
8. 對 G2-2 重跑定向 Release、全方案 Release、文件與差異編碼檢查，保存 TRX、plan、before／after SHA-256 與 LiveGS2 回執。
