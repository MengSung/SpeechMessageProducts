# G4-3 LiveGS2 自有額度資料閉環

2026-12-14 09:25 Asia/Taipei (UTC+08:00) 依最新 Published metadata 離線確認 new_quotamonth、new_quotaledger 欄型、owner、audit、concurrency、Lookup Audit 與三把帳本／月額度 Active key。使用正式 D365QuotaLedgerFactory 在 g201 對本月缺少月額度列時，以回合專屬主鍵及名稱建立最低合成額度；建立唯一預扣、同事件重播讀回原列，再以原 EventKey／RetryKey 及 RowVersion 刪除。finally 核對該月沒有其他帳本後，依回合標記及原 RowVersion 移除自建月額度。兩項剩餘列均為零。本測試不操作 70／90 通知 outbox，不呼叫 F4／F5／LINE。

離線與實機驗證暴露並修正兩個缺陷：
1. 部署 SDK 回傳系統主鍵的基底 metadata 型別，使 gate 的 CLR 子類判斷誤拒；改依 SDK AttributeTypeCode.Uniqueidentifier 判斷 Primary ID。
2. D365 9.1 對 TopCount=20001 回覆超出 0–5000 範圍。正式讀取改成依主鍵排序的 5000 列分頁、最多 20,000 列，遇重複主鍵、缺游標或超限拒絕；離線案例以 5,001 筆資料證明會讀取兩頁並在餘額不足時拒絕新帳目。

- 離線 D365QuotaLedgerTests：9／9 通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-a-lock-20261214/refresh/quota-offline/tests_net10.0_20261214093750.trx，SHA-256 71A7C00EAAF86830C146217F5621928B85D19AB928DC094A7BDD905B9DFA83DF。
- LiveGS2：1／1 通過，確認本月列為本輪新建，預扣及本月列清理後均為零。回執 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-a-lock-20261214/refresh/G4-3/tests_net10.0_20261214092527.trx，SHA-256 8D9CF5807A033AAC9ABD9C82C16C72C39F487D7B1CB8EB3991D3FCF1F5DE4B6A。
- Published schema 來源 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/d365/snapshots/goodshepherd20/20261214-012405-4721629-698354a3fd9447d497e4159fe1c8cc74/metadata.json，SHA-256 B0C2D580ED02961299AE924AF6DE05C3772140307970F70A8A4A6CD453EA39BB。
- 分類：已對自有 new_quotaledger 完成正式 adapter 寫入、讀回與精確清理，狀態可改為「實機待補（已接 D365）」。outbox 與跨包 authority 尚未驗證，維持 fail closed。
