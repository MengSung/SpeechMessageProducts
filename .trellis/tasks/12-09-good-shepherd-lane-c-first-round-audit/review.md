# Review 記錄

## 2026-12-09 20:20 Asia/Taipei (UTC+08:00)

- CR-B-011：線 B 提交 `dbb6a31b61d8fa86bda155bf3beef6ad184ee520`，strict metadata gate 精確要求四條 Account／Contact 關聯 `Delete=Restrict`、`Merge=Cascade`，逐條以 `NoCascade` 注入負向測試。線 C 對乾淨提交 Release/net10.0 VerseReply 46／46 通過，TRX SHA-256 `FF1BD20C7B619DC98C0771DBE2A77067F8F0FB3AD43D9285A830A0C661B98EFF`。此為合成測試，無 D365 已發布讀回。
- CR-A-014：20:01 新欄仍不在 12/7 快照，phase 12 工具不支援既有帳表增欄／自訂 BigInt；`TryUpdateOrder`、D1、F4/F5 owner 仍 fail closed。
- CR-A-015：20:03 新增 `account.new_trialgeneration` BigInt 及 lifecycle 旁表超出 phase 12 七表／選項白名單與自訂 BigInt 能力。線 C 暫定建議 claim key 加 generation、cleanup key 加 entity logical name。20:13:59 部署工具唯讀 export 操作目錄未產生 metadata.json，輸出 TimeoutException，沒有 D365 寫入。
- CR-B-015：使用同一次 export 嘗試未取得新鮮 metadata，仍僅部分交付，既有 writer／F4 fail closed。
- **外部雙模型審查因供應商額度不足未完成，未標記為通過。**
- `gs2-merge.lock` 仍標示線 C／G2-2，尚未釋放；不可視為空閒。第一輪仍進行中。
