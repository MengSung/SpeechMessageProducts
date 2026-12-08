# 執行紀錄

- [x] 新增 GS-D8 版本 1 暫定假別範本，限定員工且未確認前不生效。
- [x] 更新資源測試並執行定向測試 4／4。
- [x] 封存輸入全方案重跑時六個 F12 證據閘門維持跳過，不列為該輪通過。2026-12-08 18:40 更正：閘門因環境變數未設定而跳過；另存 F12 離線 TRX SHA-256 `831E93DFDD52D44A5436F6906C70F3FB7A71451426D46EC466EB197B85F5E81F` 僅為非驗收附件，不作通過證據。缺少有效權限、執行者、權威時鐘與同步交易／回滾證據，部署／apply 關閉。
- [ ] F12 V2 goodshepherd20 發布、讀回及線 A G1-2 同案清理。現有部署 CLI 無父 Action apply 入口，核准 D365 有效 privilege 與同步交易／回滾證據未提供；此前唯讀入口補齊合作標記後仍於 connect and verify organization 失敗，未取得讀回；此後依 CX-034／CX-036 補記不再連線 D365。
- [x] 交付 F3 權威配發入口與 G1-3 雙教會唯讀入口契約，說明不可替代的上游操作證據。
- [x] 保存 dotnet sln 清單及 SHA-256。
- [x] 守門附記登錄使用者提供的首次並行 13 個 LocalDB 失敗，沒有原始並行 TRX。以 11 個核驗封存輸入重跑的 32 TRX 共 15,978 項，15,972 通過、0 失敗、6 略過；六個略過為 F12 閘門，未計入通過，G3／G4 封存來源回放已執行。
- [x] 重基整合 HEAD `b9b14090e74ca580de52f99fa04693b7599f06f5` 後，篩選守門、Release 建置、串行測試、文件、進度頁與方案清單均 exit 0。全方案測試 log SHA-256 `40591AAA7E377308C24596E74910388863A57A281BB0266EE6906AA4CFE21C86`，索引 SHA-256 `AC5397595C04E6DD22B22C8DFD9D3CB9671F935998496ED6EE36CDD6C99CD12E`；F12 六個正式證據閘門因環境變數未設定而跳過；另存 F12 離線 TRX 僅作非驗收附件，實機部署／apply 維持關閉。
- [x] 線 C 提交 `a14b2ce68cf9ae0994c2f995f18ac36cb43dbce0` 與進度提交 `66462159fd1f9aa3761567615fa6b849f1d4d777` 已依 02 §5.2 快轉整合並推送；整合本機、遠端 SHA 已核對一致。
- [x] 重新對照 90 和進度資料時發現 G4-3／G4-4 清冊列仍為進行中，依 05 §2 將兩列同步為自動測試通過（實機待補），保留 R2-C-031。進度頁測試 28／28、文件說明 3,236 檔零失敗、`git diff --check` 通過。

外部雙模型審查因供應商額度不足未完成，未標示為通過。

## 2026-12-08 19:28 Asia/Taipei (UTC+08:00) 續驗

- 篩選守門 `test_solution_test_filter.py` 3／3 通過。
- G1-7 `G1BindingInviteOfflinePlanTests` 排除需當次匯出的 `ObservedPublishedExportProducesExactOfflinePlan` 後，Release 13／13 通過。包含該匯出測試的初次執行因未設定 `GS2_CX017_EXPORTED_METADATA` 失敗；此測項需新鮮核准匯出，不能用舊快照補跑或宣稱通過。
- GS-D8 `LeaveTypeDefaultsTests` net10.0 與 net48 各 4／4 通過。
- G5-1 `TwentyChurchesConcurrentTests.Stress_TwentyChurches_NoCrossTenantLeak` 經篩選守門後 Release 1／1 通過。TRX `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-g5-1-20261208-1928/G5-1-TwentyChurches.trx`，SHA-256 `3FE9BD3AC7B8E589EE85B8FF2E35C4AA72A15E16618F91D8B09ACD29B8E566B6`。
- F12 父 Action 部署／apply 仍依 CX-034／CX-036 關閉。G1-3 F3 入口與 GS-D8 範本已在前置交接回執中提供 A；首次並行 13 個 LocalDB 失敗依使用者紀錄登錄，原始並行回執仍未找到，串行全方案不代表那 13 項有逐筆驗證。
- M4 同案 F4／F9 權威時間軸列 R2-C-030，M5 測試站帳期及同輪資源列 R2-C-031，CX-037 平台端外部紀錄列 R2-C-027。第一輪仍有實機待補，不標記完成。

## 2026-12-08 20:26 Asia/Taipei (UTC+08:00) 全方案守門重跑

合併候選首次串行全方案執行因未設定 `EINVOICE_TEST_DB`，電子發票 LocalDB 專案 6 項失敗且錯誤均為測試資料庫環境變數未設定；該次 exit=1，不作為通過回執。依 `LocalDbFixture` 核准名稱，重跑已設定 `GS2_TEST_DB=GS2_LaneC_Test` 與 `EINVOICE_TEST_DB=EInvoice_Audit_Test`，加入 `-m:1 -p:TestTfmsInParallel=false` 保持序列。重跑仍在 Hosting 架構測試專案執行，TRX 與完整輸出保存於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-wip-01a0b7494-retry1-20261208-2005/`；最終總數與 exit code 待程序完成後補記。

補記：串行全方案重跑 exit=0，32 TRX、15,930 總項、15,888 通過、0 失敗、42 略過。六項 F12 證據閘門因環境變數未設定而跳過，30 項 G3 歷史證據案例缺封存來源，5 項 G4 歷史案例缺封存來源；另 1 項 G5Answers wire replay 明確缺 G4 wire reference archive，併列 G4 缺件。略過項目均未計入通過。完整 TRX 清單、逐檔 SHA-256、篩選條件、資料庫環境與守門摘要在同目錄 `summary.json`。方案清單 SHA-256 `ED3D23D2B0FEF53990064B8978FD175F2F7F02CEFBDA575B15FBD1721A47F485`。篩選守門 3／3、文件說明 3,236 檔 0 失敗、變更檔編碼 15 檔 0 問題、進度頁 28／28、線 C 進度 JS 語法及方案清單均通過。首次並行 13 項 LocalDB 失敗仍只有使用者提供的紀錄，未找到原始並行 TRX。


狀態更正 2026-12-08 12:22 Asia/Taipei (UTC+08:00)：CX-034／CX-036 2026-12-08 補記要求六個證據閘門維持跳過。外部模型分析與審查維持暫停。


2026-12-08 12:32 Asia/Taipei (UTC+08:00)：CX-034／CX-036 六個證據閘門維持跳過，不得記為通過；已更新原回執。GS-D8 parser 測試 net10.0 與 net48 各 4／4，檔案說明檢查 3,236 檔零失敗。未新增 CLI，未再連線 D365。
## 2026-12-08 18:18 Asia/Taipei (UTC+08:00) 續作

- [x] 依線 B 到件順序整理 CR-B-009／010 phase 9 離線候選，部署專案 Release 全測 4,087 通過、42 略過、0 失敗；G1-7 定向 13／13。候選只新增，不代表 D365 發布。
- [x] 取得 goodshepherd20 寫前新鮮匯出嘗試結果，connector 初始化 exit 1，唯讀 TCP 443 不可達；未生成快照或 plan，未 apply，已釋放本線測試鎖。舊 12/04 匯出不作本輪基線。
- [x] CR-B-011 發現只保存最後 OperationId 無法保證較舊原事件在更新作業後重播回同一節經文，已通知線 B 修訂契約；不先新增 D365 schema 範圍。
- [x] G5-1 TwentyChurchesConcurrent Release 4／4；M5 同一合成帳期 D1／D5／D8／D11／D12 net48、net10.0 各 16／16；M4 可用分段離線向量各 1／1。
- [ ] M4 同一原案 F4／F9 24／48／72 小時權威時間軸，LeaveApprovalHandler 尚未接到共用 F9 typed dispatcher，列 R2-C-030。
- [ ] D365 CR-B-009／010 新鮮匯出、只新增 plan、apply、verify、SDK 讀回及 before/after 比較，待 goodshepherd20 端點可達後依 02 §7 續做。
- [ ] 完成報告／90／lane-C 同步、合併前 02 §4 全方案守門與 02 §5.2 整合推送；外部模型審查保持未完成。

## 2026-12-08 23:15 Asia/Taipei (UTC+08:00) CR-B-013

- [x] 核對封存 goodshepherd20 metadata、`new_billingperiod` OrganizationOwned／Audit／Primary ID／RowVersion／Active key 與 Core `IBillingInvoiceStatusStore` 契約。新增審查回執及本地 D365 變更紀錄，並更新協作原列及 lane-C 進度。
- [x] 確認 CR-B-013 三個候選欄位須可空且不回填舊列，`ulong Revision` 寫入前只接受正 Int64；RowVersion 更新與未知提交需按同一 `new_billingperiodid` 完整核對。
- [x] 確認現行 phase 12 部署器不支援既有表欄位變更或自訂 BigInt。未產生 plan、未連線 D365、未部署、未寫資料列；正式 writer 維持關閉。
- [x] 文件說明檢查 3,244 檔零失敗、變更編碼檢查 4 檔零問題、`git diff --check` 通過。未跑產品測試，因本次為文件審查。

外部雙模型審查因供應商額度不足未完成，且依使用者指示維持暫停，未標記為通過。
2026-12-08 23:30 Asia/Taipei (UTC+08:00)｜CR-B-013 補核發現封存 metadata 的 Active key 欄序與本地 phase 12 schema 不同；本次僅記錄差異，未以舊快照推斷發布狀態，重建 key 與 D365 操作均未執行。
2026-12-08 23:49 Asia/Taipei (UTC+08:00)｜lane-C `d7c1c9436` 已推送。整合分支遠端維持 `84ec2cfd1`；共享整合工作樹有線 B 未提交檔案且本機分支落後遠端 17 個提交，依 02 §5.2 未合併、未取得合併鎖，已在協作記錄通知 B，其他離線工作續行。
