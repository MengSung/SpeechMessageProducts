# G3-3 第一輪資料端補完計畫

## 範圍與不變條件

以 `gs2/lane-b` 現有候選與線 C 2026-12-14 goodshepherd20 Published snapshot 為基線。只實作 G3-3 自有資料端、AddLaneB 組合與具名離線／LiveGS2 驗收。任何缺少已核定 F8/F4/F5 權威的產品操作保持 fail closed，不用合成權威、直接 SDK 測試替身或通用 bypass 代替正式執行路徑，不發布 D365 結構。

## 步驟

1. 對照九張已發布自有表、欄型、Audit、RowVersion 與 Active key，確認目前 gate 沒有與 2026-12-14 snapshot 漂移。
2. 將「可安全建立／讀回／精確清理本包自有排班資料」與「原事件邀請提交及 F4/F5 派送權威」分離。只在能維持角色／教會／Channel 隔離並以同一原鍵確定清理的正式 adapter 契約下實作自有表操作。
3. 新增具名離線測試，涵蓋 Active key 重送、RowVersion 競爭、錯教會／錯 Channel 拒絕、未知結果僅查原鍵及逐列清理；維持 AddLaneB 固定 goodshepherd20 註冊條件。
4. 透過 `tools/RepoQuality/Invoke-Gs2ProjectTest.ps1` 執行 G3-3 定向 Release。未經線 C 明確解除 LiveGS2 寫入窗口前，不執行 D365 寫入測試。
5. 具備正式 adapter 的安全建立、讀回與精確清理入口後，使用 g201 本輪前綴執行 G3-3 LiveGS2。以原鍵讀回建立列、重送／並行結果、精確刪除並讀回零殘留，保留完整 TRX 與 JSON 回執路徑。
6. 按 12/13 15:57 狀態定義，只有自有表資料層 LiveGS2 閉環通過才更新為「實機待補（已接 D365）」。原事件／Channel 權威、同交易 receipt/F4/F5 與手機仍列 R2，且產品缺權威時繼續 fail closed。
7. 完成後同步工作包報告、進度 JS、lane-B 歷程與 task review，依 02 §5.2 單獨整合任何進度 JS 更新。

## 最新 Published 預檢

線 C snapshot `d365/snapshots/goodshepherd20/20261214-022802-1075181-a68742c7738649a788113782f0e91670/metadata.json` SHA-256 為 `B0C2D580ED02961299AE924AF6DE05C3772140307970F70A8A4A6CD453EA39BB`。三表的 Published 欄序為 `new_ak_servicerole(new_code,new_tenantid)`、`new_ak_conflictgroup(new_code,new_tenantid)`、`new_ak_conflictmember(new_conflictgroupid,new_serviceroleid)`，前兩把 key 已修正到正式 gate 與合成 fixture。欄型、字串長度、RequiredLevel、Lookup target、Audit、UserOwned、RowVersion 及寫入 Choice 值均與 snapshot 相符。安全入口 `D365ServiceDefaultsStoreTests` Release 9／9 通過。LiveGS2 仍待線 C D365 寫入窗口結束通知。

## 外部依賴

線 C 已於 2026-12-14 10:20 收到 CR-B-008 缺項確認請求。確認項目為原邀請／原 Channel 關聯來源、slot/candidate RowVersion 交易 owner、receipt 原鍵與未知提交重查契約，以及 F4/F5 durable outbox 同交易或可界定恢復的 owner。這些跨包缺項不授權 schema apply，也不得造成產品流程 fail open。
