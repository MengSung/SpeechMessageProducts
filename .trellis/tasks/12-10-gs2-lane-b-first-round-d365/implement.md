# 執行計畫

1. 核對遠端與本機 SHA、未提交差異、線 B lane 歷程、協助單與第 3 版要求；完成第 1 項的正式重基與整合。
2. 先完成 G1-7 同交易 F9／邀請用途實作可離線的部分，再完成 G1-6 D365 pastoral reader；追蹤線 C 權限與 CR-B 讀回，不等待手機時段。
3. 依序補 G2-1 writer／VersePicker／F4 readiness，G2-3 Care owner 與 F4 job，G2-4 Greeting owner，G3-1 日曆 writer／F4 job，G3-3 排班 owner／Host job，G4-5 帳務 consumer/ledger 及 G5-4 retention 守門。
4. 每包先寫具名測試，再實作。更新對應報告、協助單與第二輪外部前置清冊；沒有新提交或新讀回時不改 lane 及進度 JS。
5. 每次程式提交前執行目標 Release 測試、`python tools/RepoQuality/check_file_documentation.py`、適用的 Changed encoding 檢查與 `git diff --check`。C# 位元組需 UTF-8 無 BOM、CRLF、尾端 CRLF。
6. 線 C 完成相應 CR-B 發布讀回後，持核定鎖執行具名 LiveGS2，逐項核對建立、讀回、重送/並行與本輪資料精確清理，再分類進度。
7. 最後依 02 §5.2 持鎖重基、完整 Release／文件／編碼／方案守門、整合推送及遠端 SHA 讀回；外部雙模型審查維持未完成。

## 2026-12-10 15:58 Asia/Taipei (UTC+08:00) 續作結果

- 線 B 提交 `2340b31b40cd8b542fd5f7522a1c5f1f38785c13` 已重基至整合基線 `689683b7d00d4e09acaf471bc4f1d52c5b2891c3`，`origin/gs2/lane-b` 以明確舊 SHA lease 推送並讀回相同 SHA。
- 重基後 Release 建置 0 錯誤／0 警告；32 個 TRX 共 16,387 通過、42 略過、0 失敗。文件說明 3,326 檔零失敗、Changed 編碼 30 檔零問題、方案清單指令成功。第一次測試漏設 `EINVOICE_TEST_DB` 的 60 項 setup failures 已用 `EInvoice_LaneB_Test` 修正環境後完整重跑。
- G2-4 Host 限定固定產品及 goodshepherd20，負向組合測試 10／10；G5-4 retention 十列離線矩陣 1／1。C-047 仍未提供 `new_pastoralnode` F8 權限，G1-6 R2-B-006 未解除。
- 正式整合工作樹仍含其他候選未提交檔案。線 B 未修改；需樹乾淨後再做 02 §5.2 快轉整合。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 16:03 Asia/Taipei (UTC+08:00) 執行狀態

第 3 版 §5 第 1 項的線 B 重基、Release 守門、分支推送及遠端讀回已完成。整合樹尚有未提交候選，整合快轉及共享狀態檔更新待工作樹可依 02 §5.2 合併時完成。下一個獨立工作依 §5 順序處理 G2-1 Prayer／Proxy 資料端與 F4 的離線契約及測試；G1-6 牧養 LiveGS2 仍受 R2-B-006 權限讀回缺件限制。外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 19:52 Asia/Taipei (UTC+08:00) G1-7 現況續核

- 起始 `gs2/lane-b` HEAD 與 `origin/gs2/lane-b` 同為 `c509e3e30cdd039b76ae18302ea1d203a5624e63`，工作樹乾淨；未清除、重設或改寫任何既有修改。
- G1-7 邀請／F9 定向 Web Release 42／42 通過，TRX SHA-256 `FAB46D501BA7632D79C0B7D5F2107C63CDE01E8E3E3223F3753357CD67E65065`。前次 19:12 的 139／139 Web 與 Core 雙目標 5／5 回執仍有效。
- 原始碼盤點確認目前只有 Administrator `IInvitePurposeHandler` 生產實作。Host 只有在三種用途接手者全部存在時才註冊 `InviteRedeemTextHandler`。會員綁定與代理註冊若沒有持久 owner／可靠原事件續作，不能用空 handler 取代，否則會先耗用邀請再失去後續作業。
- 13:54 Published metadata 舊回執仍顯示 `new_codeprotected` 與 `new_inviteredeemfailure` 缺席；不把本地測試結果當新鮮讀回或資料端接通。本輪未連 D365／LINE，未部署、未做 LiveGS2。
- 第一個未完成包仍是 G1-7。依序後續仍須核對 G1-6 的 `new_pastoralnode` F8 權限及其後各包的同交易 owner／欄鍵；外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 20:11 Asia/Taipei (UTC+08:00) G1-6 LiveGS2 權限複驗

- 使用已核定 g201 F12 清冊執行唯一具名 LiveGS2 案例。F8 `new_pastoralnode` 教會級 Read 仍回 `NoPermission`，故在讀牧養設定／節點 baseline 或執行寫入前中止；本輪資料列寫入 0，測試鎖已釋放。
- intent SHA-256 `EF5DE3B9B07BB4DD96F7906FFB45AFCEF9B7836B8B222147A57D9F21CA4C00AD`；TRX SHA-256 `11BA6F914315212B3EE6E2FE62F0A5453F69122C1EF42C2F254F88B8FE8D9F29`。
- R2-B-006 仍待權威維運者交付有效 Read／Create／Update 權限回執。G1-7 仍是第一個未完成包；外部雙模型審查因供應商額度不足未完成。

## 2026-12-11 G1-7 管理員用途同交易候選

- 管理員邀請在文字入口只做候選驗證，邀請耗用由綁定 owner 在原子交易提交。
- 原子交易含邀請 RowVersion CAS、Contact、管理員角色、唯一稽核及存在時的失敗窗口 RowVersion 清除。
- 定向 Release 75／75；TRX SHA-256 `11ACB5B99552AC42AAB1757CC5D63F6D3A4E6C29D3A86816EBFD050ED2263302`。
- `check_file_documentation.py` 3,327／0，六個 C# 檔位元組檢查及 `git diff --check` 通過。
- G1-7 未完成。MemberBinding／ProxyRegistration owner 與新鮮 Published 欄位讀回仍缺，入口維持未註冊。沒有 D365／LINE 連線、部署或 LiveGS2。
- 完整 Web.Tests Release 2,709／2,709 通過；TRX SHA-256 `78C410E3AAC6406F7AA0EC9ECD6AEA94F6AA1603B8A4B2286F5D6A6F1B7A47AF`，與定向 TRX 同存於 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/g17-admin-purpose-atomicity-20261211-0114/`。
## 2026-12-11 01:31 G1-7 service 級原事件回歸

管理員專用 `RedeemForDispatchAsync` 使用合成 SDK 驗證同原事件重送只回同一未耗用候選；`RedeemAsync` 不再允許新的 Administrator 邀請以獨立交易耗用。定向 Release 76／76，TRX SHA-256 `F85EEF4216BA986778B7E1BBC3CC006C3512F7B54E475CCEDE0E194E341581C8`。文件守門 3,329／0，六個 C# 檔位元組與 `git diff --check` 通過。MemberBinding／ProxyRegistration、Published 欄鍵與 LiveGS2 仍未完成。
- 完整 Web.Tests Release 2,713／2,713，TRX SHA-256 `8D76DCEF2AF3B7FDD8747C85DB06EF1188FF8D87C9F2979C5F6192C1FCD94313`，保存於 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/g17-admin-purpose-replay-20261211-0129/`。
2026-12-11 01:36 Asia/Taipei (UTC+08:00)｜補強三種訊息入口用途候選重送。管理員、MemberBinding、ProxyRegistration 皆只由 `RedeemForDispatchAsync` 交接候選，不在目的 owner 前消耗邀請。定向 Release 78／78，Web.Tests Release 2,714／2,714；TRX SHA-256 分別為 `F85EEF4216BA986778B7E1BBC3CC006C3512F7B54E475CCEDE0E194E341581C8`、`F96055364EB81649476A337BC537AE3AAC65F3FAA049F1DAFE1F26C3639A67C1`。用途 owner 缺席仍保持 Host handler 未註冊，G1-7 未完成。
## 2026-12-11 18:02 Asia/Taipei (UTC+08:00) G2-1 依新鮮 Published 回讀續作

- 線 C 17:35 fresh Published snapshot 中，三個 G2-1 Prayer／Proxy 候選實體均不存在。
- 現行 Prayer／Proxy transaction builder 是純離線候選，缺實際 D365 writer、發布欄鍵與同交易 F6／F8／Channel／Contact／Group authority fencing。禁止以分離讀取或對 Audit=true Contact／list／pastoralnode 同值更新冒充 fence。
- 已通知線 C 進行只新增 plan／readback 並交付可用的交易權威 fence 契約。線 B 不中斷其他包，接續 G2-3。

## 2026-12-11 18:18 Asia/Taipei (UTC+08:00) G2-3 AddLaneB 接線續作

- 在 `AddLaneB` 加入固定 goodshepherd20 的 `ICareTaskTransactions`、`ICareOperations`、`ICareDispatchAuthority` D365 adapter 註冊。
- Care detection／dispatch F4 handler 仍各由正式來源、交易、排程與 LINE gateway 的組合條件控制；升級及自動結案目前仍只有 Core service，不能宣稱已登記 F4 工作。
- Release Care 組合測試 9／9，相關 Web Care 測試 152／152 通過；TRX SHA-256 `D3B5F92709B71D11458222FC4BAB68BA8E24F26D06B6CD1AC8BB4CD8FC678985`，路徑 `C:/ProgramData/SpeechMessage/evidence/gs2/G2-3/lane-b-20261211-care-composition/g23-care-composition-release.trx`。
- 文件說明 3,360／0，`git diff --check` 通過。Published metadata 仍缺 `new_originalgroupid`、CareLog operation Active key 與 `new_caredeliveryoutbox`，所有業務資料列操作保持 fail closed。下一步完成 G2-3 可安全的 F4 work source／宿主接線，再核對線 C 新讀回。

## 2026-12-11 18:42 Asia/Taipei (UTC+08:00) G2-4 D365 adapter candidate

- AddLaneB 固定 goodshepherd20 下註冊同一 scoped `D365GreetingAdapterCandidate` 為規劃、授權、日額度及 F5 delivery 四個介面。
- GreetingHosting 先檢查 Host 呼叫前已存在的正式 owner，候選註冊不會補開 F4；缺 Contact 偏好／教會政策／同意／角色／Channel、年意圖與每日額度交易、F5 原鍵 owner 時，操作只讀 metadata gate 後 fail closed，不讀寫業務列或送 LINE。
- Greeting Web Release 27／27 通過，TRX SHA-256 `9FFF246905839E30F467361897F7FAF62D27593C28C5E375D28E8B225795B594`，路徑 `C:/ProgramData/SpeechMessage/evidence/gs2/G2-4/lane-b-20261211-d365-adapter-candidate/g24-greeting-release.trx`。
- 此為 D365 adapter candidate 與組合拒絕契約，不是完整資料寫入 owner 或 F4/F5 readiness。CR-B-G2-4 欄鍵與新增日額度實體仍需線 C fresh metadata 核對；LiveGS2 尚未執行。

## 2026-12-13 G3-3 服務預設資料端候選

- 保全既有未提交的 `D365ServiceDefaultsStore`、AddLaneB 註冊及測試候選，補上成功初始化、86 個 Create 同一交易、原鍵重播零新增、提交後回覆遺失只讀對帳等合成 SDK 驗收。
- 安全測試入口 Release 定向 9／9 通過，TRX SHA-256 `235FAB0DFAADBD51D28598A65EFB954D6E3E882C59B9DACBB0FF668562B590EC`，位於 `C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/lane-b-current/service-defaults/tests_net10.0_20261213073844.trx`。
- 文件守門 3,405／0、C# UTF-8 無 BOM／CRLF／檔尾 CRLF 與 `git diff --check` 通過。合成結果不等同 goodshepherd20 資料寫入或 Published 讀回；測試站 LiveGS2 待線 C 完成本輪 goodshepherd20 合批並釋放組織鎖後續驗。外部雙模型審查因供應商額度不足未完成。

## 2026-12-14 12:02 Asia/Taipei (UTC+08:00) G3-1 F4 故障邊界續作

- `CalendarNotificationF4Tests` 新增空白／空 GUID 原工作本文拒絕，以及來源查詢 `IOException` 原例外同一物件傳遞的組合回歸。兩種失敗均斷言提醒 store／gateway 不會被越界呼叫。
- 安全入口 Release 定向 7／7 通過。TRX `C:/ProgramData/SpeechMessage/evidence/gs2/G3-1/calendar-f4-fault-20261214-1209/tests_net10.0_20261214121015.trx`，SHA-256 `69881381123D022E087DEE2B63E64EF99E65258AA6C18960303F548615D05B81`。工作包報告已校正 String(36)／String(19) 契約，並更新 writer、Published 讀回與 F4 註冊的真實狀態。
- 文件守門 3,423／0、`git diff --check` 通過、C# UTF-8 無 BOM／CRLF／檔尾 CRLF。沒有 D365／SQL／LINE 連線或資料列 I/O。
- 線 C 於 12:02 前尚未交付 LiveGS2 寫入窗口結束通知。G3-1 自有列因缺正式同交易 fence 仍 fail closed；接續做 G3-3 可安全離線工作，窗口明確結束後再執行已備妥的自有表 LiveGS2。
- 外部雙模型審查因供應商額度不足未完成，未標為通過。

## 2026-12-14 12:26 Asia/Taipei (UTC+08:00) G3-3 自有 seed 表 LiveGS2

- 線 C 12:14 釋放 D365 操作鎖後，先核對本批 Published snapshot `D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/d365/goodshepherd20/20261214-041059-1525989-6672a945c6724adba360de4a8b9954af/after-metadata.json`，SHA-256 `9E9D91023C6C77D85B0607942CE92A0F561CDEC10488A42277F0D5A90C32BC55`。三張種子表的鍵欄序、型別、Lookup、Audit、RowVersion 與 AddLaneB gate 相符。
- 首次 LiveGS2 讀回失敗後保留 intent。定位為測試錯把所有角色 `new_isactive` 都期待為停用；原資料層按正式 seed 寫入。下一次安全入口先按 F12、隨機前綴、預期列數及 RowVersion 清掉原 intent，61／5／20 列全部讀回零殘留。
- 修正 LiveGS2 斷言依各 seed `DefaultEnabled` 讀回後，正式 adapter 並行建立及重播讀回 61 個職分、5 個互斥群組、20 個關聯，RowVersion 精確清理殘留 0。TRX `C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/service-defaults-live-20261214-1223/tests_net10.0_20261214122416.trx`，SHA-256 `3E96E5CAAD9B80A8BA1A299C6CB7BCF7339BBA5180F2E1F4108E279B77448E10`。精確清理回執 `C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/service-defaults-live-61e89f9d18fe4df4947da25908966552/cleanup-readback.json`，SHA-256 `D2C01E1C88C243DB0EC990544CACD114FCCE5DBDD81193255ABF9DACC670DE73`。
- 此回執只覆蓋 `new_servicerole`、`new_conflictgroup`、`new_conflictmember`，G3-3 其他自有資料表及 CR-B-008 同交易權威尚未完成，沒有改整包進度狀態。外部雙模型審查因供應商額度不足未完成。
