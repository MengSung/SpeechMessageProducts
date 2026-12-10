# 實作計畫

1. 建立 Boolean、BigInt、字串 GUID 欄位與固定 CR-A-011 scope 的純 builder／schema 負向測試。
2. 建立 CR-A-011 固定 schema、SchemaFiles strict scope、goodshepherd20 baseline 與 operation whitelist。
3. 將 scope 接入 planner、CLI、engine、發布前後 metadata delta，並讓 apply 必須借用 45 分鐘 test-env-d365.lock。
4. 加入部署路由正反向測試；以當前具名只讀匯出重算完整 plan，確認精確操作及 plan 雜湊。
5. Release 定向測試、文件說明、UTF-8/CRLF 位元組檢查及方案清單。
6. 持 lock 重新 fresh export → plan；確認 same-batch before/unpublished baseline 與操作清單後 apply → verify → LiveGS2 → after export。
7. 同輪通知線 A，更新 D365 變更紀錄、lane-C 狀態與 CR-A-011 報告；依既有外審暫停狀態記錄未完成。

狀態：第 1–5 項實作中。2026-12-10 18:14 的 CLI plan 以當輪 goodshepherd20 組織 ID 產生 47 個新增／納入操作，0 pending keys，plan SHA-256 AA7C00BE85F987D0F754E27326206BBD8BAB5A4E37E40709301A6BF8DF4C9E20，metadata fingerprint 253DCEB9CB6D8DB84B5E43AC05846825A37C147EA365A1ED0FE4ACCB4B1148A3。先前 plan 拒絕根因為組織 metadata 中無 option tree 的 BooleanAttributeMetadata 被當作整份投影損壞，已改為對該欄投影空 options，CR-A-011 明列的政策欄仍要求精確 [0,1]。尚未 apply。等待按 02 §5.1 建立本線 test-env-d365.lock，外部雙模型審查維持未完成。
2026-12-10 19:56 Asia/Taipei：CR-A-011 專項 11／11 與 Deployment.Tests 完整串行 Release 4,246／4,246 通過，0 失敗、0 略過。Fresh export／plan 為 47 項、0 pending keys，操作集合符合核對候選。Apply 回 FileNotFoundException，未重試；鎖內 verify／after export 與鎖外新 plan 確認 metadata SHA 不變、仍有 47 項、無新實體，沒有 D365 結構變更。下一步離線釐清安全診斷所示檔案開啟失敗階段，外部雙模型審查維持未完成。
