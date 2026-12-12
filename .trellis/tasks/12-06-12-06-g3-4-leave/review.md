# G3-4 同工差勤 本地檢查

## 2026-12-10 09:49 Asia/Taipei (UTC+08:00) 本地續核

- CR-A-012 的【暫定】欄位候選已補到共享 D365 變更單，並通知線 C 核對既有七表及新增 F9 receipt、durable outbox、附件權威的 Published metadata、RequiredLevel、Lookup 行為、Active key 與受限同交易入口。
- Web.Tests Release 2,430／2,430、Core.Tests net10.0 與 net48 各 1,085／1,085 通過。這是候選的離線服務／業務規則驗證，不是 D365 持久交易或 LiveGS2。
- CR-A-012 欄鍵及同交易授權入口、F9 父 Action、附件正式主檔／claim／保留與 GS-D8 教會確認尚未交付。差勤寫入、附件保存／讀取及保留清理維持 fail closed。未連 D365、銀行或 LINE，未部署或寫入。
- 外部雙模型審查因供應商額度不足未完成；未呼叫外部模型，未標記雙模型審查通過。

2026-12-06 18:37 Asia/Taipei (UTC+08:00)｜候選 5be564699，合併與推送仍待本包整合次序及 05 §4 門檻。

- 本地證據：疊合 G2-5／G2-6。Release 差勤 Core net10.0、net48 各 29，Web 課程、奉獻、差勤及匿名端點 22。含 2027 年日曆出處、雙教會附件並行與清理、假別來源缺件拒絕。
- 第二輪待補：R2-A-022、024、025；假別核定清冊、實際 F9/F4、日曆及 ACL。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終交付驗收續列待補。
## 最新離線驗證

2026-12-06 18:46 Asia/Taipei (UTC+08:00)｜候選 5be564699。

- 結果：整合奉獻／課程後 Release Core 差勤 net10.0、net48 各 29，Web 差勤／課程／奉獻／匿名 API 22。公務日曆來源雜湊、附件 64 項並行讀寫與精確清理已留候選證據。
- 外部雙模型審查因供應商額度不足未完成。付款、權限、跨教會與資源安全的外部審查及最終交付驗收待第二輪。
- 待補：正確法定假別清冊尚未交付，部署時沒有假別資源則拒絕初始化；D365、F9、F4、F8 與行事曆及附件 ACL 留 R2-A-022。


## 2026-12-11 05:20 Asia/Taipei (UTC+08:00) 續作檢查

- 線 C 04:45 CR-A-012 回執為部分新增：三個新表外殼、停班 Active key 候選欄與請假 DateOnly 起訖欄已讀回，但 Active key 尚無、業務列寫入為零、78 項待套用。差勤正式 D365 DI 與 LiveGS2 必須保持關閉。
- 串行 Release 離線回歸：Core Leave net10.0／net48 各 32／32；Web `LeavePersistenceContractAdapterTests`、`D365LeaveEntryOptionsTests`、`LeaveEndpointTests`、`CompositionTests` 合計 72／72。文件說明檢查 3,326 檔零失敗，`git diff --check` 通過。這些結果只驗現有核心、唯讀選項與 fail-closed Host，沒有跨程序 D365 交易證據。
- 新增【暫定】CR-A-016 `new_leavescopefence` 以應對範圍查詢的跨主機 phantom／額度競爭，並通知線 C 核 metadata、CAS 與交易請求量。最大 366 日下的 fence／明細／分錄／日曆意圖總請求數仍待核算；沒有把未驗證的交易上限當成通過條件。
- g301 G3-0 種子回執為 95／95 讀回，但該空教會無 admin、會友與 Channel，不能作為 F12 LiveGS2 主體。
- 外部雙模型審查因供應商額度不足未完成；未呼叫 Gemini、Claude 或 runner，也未標記為通過。


## 2026-12-11 05:52 Asia/Taipei (UTC+08:00) 366 日原子交易容量複核

- 線 C 以目前一個 intent 對一個 D365 操作計得終關至少 1,116 requests；若重寫 detail 則 1,482，尚未計額外 F4/F5 outbox。這是候選 mapping 數量，並非已確認 D365 9.1.49.13 request-count 上限。
- Microsoft ExecuteTransaction 文件未列出 request count 限制；ExecuteMultiple 的 batch size 不可直接用來推定 ExecuteTransaction。goodshepherd20 實際服務限制仍未測得，故目前沒有證據證明 366 日終關可在同一交易提交。
- 正在評估同一 ExecuteTransaction 內的 bulk Create／Update 以壓縮操作數。只有測試站證明 request 支援、整批 rollback、Active key 衝突與原始版本讀回後才可採用。CR-A-016 不 apply，正式 writer 與 LiveGS2 保持關閉。
- 外部雙模型審查因供應商額度不足未完成，沒有呼叫外部模型。

## 2026-12-11 06:02 Asia/Taipei (UTC+08:00) Core intents 對映檢查

- `StageClose` 每個正分鐘日各產生一筆 ledger、blocked-date intent 與 calendar-event intent，合計 3×366。終關沒有要求重寫 detail。按一 intent／一 D365 operation 計，含 fence、request CAS、F9 receipt、audit 及通知的候選下限為 1,116。
- 此對映尚未由 D365 adapter 實作或讀回。批次 CreateMultiple 只能在同一外層交易的支援、同表 rollback、Active key 與 F8/F9 權威均經測試後採用；F4/F5 可能新增的 durable outbox 尚未計數。
- 未把 ExecuteMultiple 的容量視為 ExecuteTransaction 容量，未宣稱 366 日終關可執行，未修改 Core 的 366 日契約。
