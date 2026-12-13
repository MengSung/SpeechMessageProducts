# CR-A-012 離線 planner 拒絕根因與修正回執

更新時間：2026-12-14 06:21 Asia/Taipei (UTC+08:00)

## 根因

以 CR-A-012 專用 planner 使用既有 Published snapshot 重現原先 `InvalidDataException`。守門把新實體上 Dataverse 自動衍生的 Lookup 名稱欄誤判為未列自訂欄，且 `new_approval` 的衍生名稱欄預期長度設為 100，實際 Published metadata 為 String(120)。Contact 讀音欄為 String(450)，Account 讀音欄為 String(160)。另外，Published 多欄 Active key 的回傳欄序與 schema 宣告順序不同，但欄位集合、鍵名及 Active 狀態相符。

## 修正範圍

- 只接受與 CR-A-012 schema 中 Lookup 一對一對應的自動衍生 `name` 欄及 Account／Contact `yominame` 欄，並精確核對字串型別與已知長度。
- 將 `new_approval` Lookup 顯示名稱長度校準至 Published String(120)。
- Published key 核對維持鍵名與狀態精確相等、欄位數相同及欄位集合相同，允許 metadata 改變回傳順序；錯誤欄位集合仍拒絕。
- 不放寬實體、欄位或鍵白名單。故障測試證明未知欄、投影欄長度漂移及鍵欄集合錯誤均被拒絕。

## 驗證

- `G3LeaveChangeOrderSchemaTests` Release 10／10 通過。TRX `artifacts/test-results/cr-a-012-diagnosis-20261214-fixed/tests_net10.0_20261214061505.trx`，SHA-256 `8271E30BA090D33F702658125E880127B68DC5D8F8E9984B60F1E1BB7270554A`。
- Deployment.Tests 全套 Release 4,413 通過、50 略過、0 失敗。TRX `artifacts/test-results/deployment-full-20261214-after-cr-a-012-fix/tests_net10.0_20261214061919.trx`，SHA-256 `3E028C3D559E92E5BA58B07F7C25C537F4396DF30C22FD69B3396F1BCD0FC15D`。依共用測試入口執行，篩選排除 P7Live、P8Live、PaymentsLive、SqlIntegration、Live3P、LiveEI、LiveGS2 及 Live。
- 使用 2026-12-13 21:50 匯出之現有 snapshot 離線合併九張來源清冊，plan 0 operations。來源為 CR-A-010／011／012／015／017、CR-B-007／011／015／016。Plan SHA-256 `A5D755DAD7694262C3A90F3DDF2083606BFCE68A593AD353F94F3F8ED78C5091`，計畫檔 SHA-256 `B998F8E65C058D5D06204DD6A621F60532C0CF1D21881C4CF1243501B3333FCC`，檔案 `artifacts/d365/goodshepherd20/20261213-221710-1224094-8a6e0cb2c3e849cdb786922475f97932/schema-change-order-batch-plan.json`。
- 快照與 before 複本 SHA-256 均為 `171C7D4F5F2D148B98F2676F66B7DB9014B0442BA5AC37255FDB0F0705EC9A41`。此離線計畫僅供 planner 診斷，零操作，不作為寫入依據。
- 本輪沒有 D365 SDK I/O、apply、Published verify 或 LiveGS2。G3-0 LiveGS2 因必要鎖目錄寫入被執行政策拒絕，仍未啟動。沒有 D365 操作鎖被建立或持有。
- 外部雙模型審查因供應商額度不足未完成，沒有標記為審查通過。

## 後續

目前九單均沒有可套用操作。下一批若有新增項目，須先取得新的 goodshepherd20 export，再依當批來源清冊重建合批 plan；不得以本回執的零操作 plan 進行 apply。G3-0 LiveGS2 須在安全入口可建立核准鎖後執行，測試前置仍未通過。
