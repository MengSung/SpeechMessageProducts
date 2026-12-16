# Review 記錄

## 2026-12-09 20:20 Asia/Taipei (UTC+08:00)

- CR-B-011：線 B 提交 `dbb6a31b61d8fa86bda155bf3beef6ad184ee520`，strict metadata gate 精確要求四條 Account／Contact 關聯 `Delete=Restrict`、`Merge=Cascade`，逐條以 `NoCascade` 注入負向測試。線 C 對乾淨提交 Release/net10.0 VerseReply 46／46 通過，TRX SHA-256 `FF1BD20C7B619DC98C0771DBE2A77067F8F0FB3AD43D9285A830A0C661B98EFF`。此為合成測試，無 D365 已發布讀回。
- CR-A-014：20:01 新欄仍不在 12/7 快照，phase 12 工具不支援既有帳表增欄／自訂 BigInt；`TryUpdateOrder`、D1、F4/F5 owner 仍 fail closed。
- CR-A-015：20:03 新增 `account.new_trialgeneration` BigInt 及 lifecycle 旁表超出 phase 12 七表／選項白名單與自訂 BigInt 能力。線 C 暫定建議 claim key 加 generation、cleanup key 加 entity logical name。20:13:59 部署工具唯讀 export 操作目錄未產生 metadata.json，輸出 TimeoutException，沒有 D365 寫入。
- CR-B-015：使用同一次 export 嘗試未取得新鮮 metadata，仍僅部分交付，既有 writer／F4 fail closed。
- **外部雙模型審查因供應商額度不足未完成，未標記為通過。**
- `gs2-merge.lock` 仍標示線 C／G2-2，尚未釋放；不可視為空閒。第一輪仍進行中。
## 2026-12-09 20:35 Asia/Taipei (UTC+08:00)

線 C 變更單覆核報告、決策紀錄與任務紀錄已提交至本機 `gs2/lane-c`，commit `e10e14071362e7e556b4ca803445a464b3954e26`。本機工作樹乾淨。整合遠端仍為 `b8c724860ed441d58b1f14acbe8f64fdcc4cd5e3`，遠端 `gs2/lane-c` 為 `d808747c9eb3d5f6f0d34f6774e6096c710f421a`，與本機提交非快轉；本輪不推送 lane 分支、不改寫歷史。`gs2-merge.lock` 仍顯示 `lane=C wp=G2-2` 且未釋放，未宣稱空閒。外部雙模型審查因供應商額度不足未完成，第一輪仍進行中。
## 2026-12-09 20:50 Asia/Taipei (UTC+08:00)

發現並修正 `實作進度資料-線C.js` G2-2 歷史紀錄多餘引號造成的解析錯誤，將 `lastUpdated` 更新至 2026-12-09T20:50:00+08:00 並記錄此次工作樹與鎖狀態。`node --check` 通過；`node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 28／28 通過。位元組檢查 UTF-8 無 BOM、全 CRLF、末尾 CRLF 通過。第一輪仍進行中，未標記完結。

## 2026-12-10 03:01 Asia/Taipei (UTC+08:00)

- CR-B-011：核對線 B HEAD `ec4a7e398da8078630cfb4dd0cf4e2b83ca0038c`，CR-B-011 capability、adapter、交易協議與測試相對 `dbb6a31b6` 無變更。兩表欄型、UserOwned／Audit、Active key、RowVersion CAS／同交易及四個 `Delete=Restrict`／【暫定】`Merge=Cascade` 閘門符合候選。沿用合成 Release 46／46 回執，SHA-256 `E62455268357A9B3E346370BD73AFFCD243614D3F91B816FCC00D508070713BB`，本輪未重跑測試。
- 90 的 GS-D15 仍為待決定；原 Webhook Receipt 保存期間及來源重送上限沒有權威值，清理保持停用。沒有新鮮 goodshepherd20 已發布 metadata，未批准 schema、DI、LiveGS2、plan 或 apply，未連線／寫入 D365。
- 外部雙模型審查因供應商額度不足未完成，未標記通過。

## 2026-12-10 03:55 Asia/Taipei (UTC+08:00)

- 合併前全方案守門第一次回合 60 項發票測試因未設定 `EINVOICE_TEST_DB` 失敗，錯誤均為 `EInvoice.TestSupport.LocalDbFixture.CreateAsync` 拒絕未核准資料庫名稱。設定核准名稱 `EInvoice_Audit_Test` 後，Invoicing 118／118、MofGateway 99／99 通過。
- 同一線 C 候選的完整 Release 守門重跑 32 份 TRX，15,962 通過、0 失敗、42 項 LiveGS2 略過未計通過。建置 0 警告／0 錯誤；文件說明 3,249／0；變更編碼檢查 3 檔、0 問題；方案列出 65 專案。`test.log` SHA-256 `8E9E0E48475C040A97C186674C0BACCDE724E9EDC908F4A3B6905337E619EE76`，完整輸出與 TRX 在 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/crb011-report-425b4a04-20261210-0301/full-configured/`。
- 本輪差異只有報告與 Trellis 任務文件；無產品程式或 D365 schema 變更。外部雙模型審查因供應商額度不足未完成，未標記通過。


## 2026-12-10 12:13 Asia/Taipei (UTC+08:00)

- 依使用者核定將三線 28 個「自動測試通過（實機待補）」包分為「實機待補（已接 D365）」6 包與「實機待補（資料端未接）」22 包。逐項以目前 HEAD 的正式資料類別、組合註冊及 goodshepherd20 已發布讀回為準，缺任一證據者列未接。G1-6 因 `IPastoralTreeReader` 在目前 HEAD 尚無 D365 實作與註冊，保守列未接。
- 總覽及三線頁已支援新狀態；一次性 Node VM renderer 核對兩張總覽卡計數 6／22，三線頁沒有狀態警告。`git diff --check` 通過。既有 28 項進度頁測試屬其他進度模組，不拿來證明本次 GS2 renderer；本次使用一次性 VM 驗證三線頁與總覽輸出。
- 外部雙模型審查因供應商額度不足未完成，本次狀態與頁面核對是本機驗證，未標記為外部審查通過。


## 2026-12-10 12:49 Asia/Taipei (UTC+08:00)

- 依使用者 12:34 補充核對四頁，總頁 CSS 已恢復原六欄，四頁 CSS 與拆分前基底相同。總頁及 A／B／C 頁逐包狀態一致，兩種狀態總數為 6／22，分線為 A 3／7、B 2／10、C 1／5；36 列含開工與終點。
- 進度資料只修改狀態、更新時間及狀態契約說明。既有工作包內容、SHA、讀回描述與歷史逐筆保持原文。四頁與三份 JS 的 UTF-8 無 BOM、CRLF 及末尾 CRLF 均通過；一次性實際 renderer 驗證保存於 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/progress-state-split-20261210-1248/summary.json。
- 既有進度頁通用守門 28／28，檔案說明 3,249 檔、0 失敗。這些離線輸出只驗證頁面與文件，D365 讀回仍沿各包既有證據。
- 外部雙模型審查因供應商額度不足未完成。


## 2026-12-10 14:30 Asia/Taipei (UTC+08:00)

- 連線定向 63／63。WSDL 慢速本文測試改從本機 TCP 送出不完整 Content-Length，單項重跑 1／1；部署測試整專案 Release 重跑通過 4,142、失敗 0、略過 42。略過不計通過。完整 TRX 在 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/connection-offline-20261210-tcp/deployment-after-fix.trx，SHA-256 5EFA4A6923647D4FA7DA80841FDE88185CF1D5EB53B7CA208ED164DA4924D0D7。
- §7 hosts 內網對應後，13:54 goodshepherd20 唯讀 metadata 匯出 exit 0，與既有已發布結構 SHA-256 A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568 一致。14:26 C-047 具名唯讀 1／1，g201 唯一啟用 admin、同教會有效指派 0、會友註冊審核教會級 Update 有效一筆。C-047 手機流程仍「實機待補（資料端未接）」與 R2-C-017；同輪無 D365 寫入。
- 方案專案清冊在 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/connection-offline-20261210-tcp/sln-list.txt，SHA-256 ED3D23D2B0FEF53990064B8978FD175F2F7F02CEFBDA575B15FBD1721A47F485。12/08 第一次並行全方案曾有 13 項 LocalDB 測試失敗，後續串行通過。此輪全方案須以重基後的精確候選重跑。
- 外部雙模型審查因供應商額度不足未完成。

## 2026-12-10 16:08 Asia/Taipei (UTC+08:00)

- 以提交 1cb38a9f7678dd464c2672f6fc74a0885a19ce97 完成 Release 全方案守門。02 §4 七類排除 filter 原樣生效，GS2_TEST_DB=GS2_LaneC_Test、EINVOICE_TEST_DB=EInvoice_Audit_Test，核對 G3／G4／G5 封存輸入後串行執行。32 份 TRX 共 16,485 項全通過，零失敗、零未執行。build、test、file documentation、changed encoding、solution list exit 均為 0；文件說明 3,325 檔零失敗、編碼檢查 21 檔零問題、方案 65 個專案。彙總與逐份 TRX／雜湊在 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-c-gate-1cb38a9f7-20261210-rerun，summary SHA-256 C41F791DD9C97E6703DB53336ACC074A20EF4B5BA46088DFE6FAFE0D881B8C54，測試 log SHA-256 75B4E55DFE446DEDC47B805E5CDF1D2F92867D4B4D6D3FD6B8A46A943CB3E229。
- 首輪缺 EINVOICE_TEST_DB 造成 60 個 LocalDB fixture setup failures，保留失敗回執但不採通過；同一候選補設核准 EInvoice_Audit_Test 後完整重跑通過。12/08 使用者記錄的 13 個並行 LocalDB 失敗／串行通過保留為歷史事實，當時原始 TRX 未找到，沒有推測細節。
- F12 父 Action V2 的離線證據不取代正式權限、執行者、時鐘與交易／回滾讀回，六個正式閘門維持未通過。D365 零寫入。外部雙模型審查因供應商額度不足未完成，未標記為通過。

## 2026-12-10 20:47 Asia/Taipei (UTC+08:00)

- G1-6／R2-B-006：goodshepherd20 同輪以部署工具在 g201 F12 清冊唯一有效 `admin` role `cf7c787a-c490-4058-aa93-a10f1ec7f029` 下建立 `new_pastoralnode` 教會級 Read／Create／Update 三列。Active `new_ak_rolepermission` 具四欄鍵；每列 Create 後原鍵讀回，20:46:48 重送皆為 `readback`。三權限列 ID 與命令 SHA-256 見 `wp-reports/GS2-C-G16-g201-牧養權限讀回.md`。這不證明管理員 Contact 已有效指派，亦未以小組長替代管理員。
- 新增 CLI／service 的離線定向 Release 6／6 通過；完整 Deployment.Tests Release/net10.0 為 4,159 通過、42 略過、0 失敗，TRX SHA-256 `FF8FAEA39165795255EA73ACA54084C028405CFD5CD80BB36486968A2AB48354`。外部雙模型審查因供應商額度不足未完成，未標記為通過。

## 2026-12-10 23:05 Asia/Taipei (UTC+08:00)

- G2-2 phase 10 候選加入週報歷史欄位與 `new_gs2weeklysnapshot`。使用者資料表 UserOwned、Audit=true，教會＋週鍵 Active key，BigInt 僅用於快照版本，一百萬字元 Memo 僅允許 payload。七個歷史欄位逐欄要求 Audit=true，遺漏或對不在白名單的欄位啟用 Audit 都被拒絕。定向 parser／plan 測試含 Audit 正反向故障注入與大型 Memo 越界案例。
- 第一次完整 Deployment.Tests 因 G3 baseline 硬編碼四張 G2 表，出現 81 項失敗；修正 G3 守門五表及快照 Active key 後，仍有兩個測試基線預期十鍵／漏投影 RequiresAudit。更新回讀 fixture 到十一把鍵及 synthetic metadata helper 後，G2 readback＋G3 candidate 45／45，TRX SHA-256 `F04C4887B0D2CA12A89E9A1FFF0CAFF4D5D872E3B041854D001476E0EFB7282C`；G3／G4／G5 相容 133／133，TRX SHA-256 `6907DA3DAE9A238FEA518CAEAAC8E297F9C0D7569AB3C6B7736E3A4393B4B583`；最新完整 G2 candidate 13／13，TRX SHA-256 `F84718D30EAD142640DD479E3B80FF69C2056CB6FC84C2139EFE2095EFF8CC53`。
- 最後完整 Deployment.Tests Release/net10.0 為 4,159 通過、42 略過、0 失敗，TRX SHA-256 `7926E47F1FAB9BCCCC5887AE086E82789231CE25D009351AF7337D17F0D0F0E3`。完整方案 Release 建置為 0 警告、0 錯誤；檔案說明 3,329／0，`git diff --check` 通過。略過項未計通過。進度頁自動測試 28／28 通過，三線分類精確計數為已接 6、資料端未接 17、進行中 5；A 3／2、B 2／10、C 1／5。
- B HEAD `ab545650e04b65a44cbd3a7fa2b893c6891d283f` 已含 `D365PastoralTreeReader`／`AddLaneB` 註冊提交 `3772e8639489e9fdf5ac35568b69483594497e9f`，但 G1-6 正式 F8 Read 於已發布 `new_pastoralnode` 的同輪 LiveGS2 仍回 NoPermission，包括權限列建立後重跑。線 B 已收知並由其更新狀態／報告；此回執不能當作 G1-6 已接 D365。
- CR-A-011 19:42 apply 的 FileNotFoundException incident 僅保留 `SafeFileHandle.CreateFile`，未含路徑或呼叫階段。現存證據不足以判明根因，before／after metadata hash 相同，未重試 apply。G2 正式 plan／apply、七個正式資料端、LiveGS2 仍待辦。外部雙模型審查因供應商額度不足未完成，未標示為通過。

2026-12-10 23:13 Asia/Taipei (UTC+08:00)｜依第一輪補完指示 §3 第 11 項，G2-2、G4-3、G4-4、G5-1 的進度由「實機待補（資料端未接）」改回「進行中」，保留既有驗收歷史與 SHA，不把離線候選描述成已接。現行三線資料檔計數為已接 D365 6、資料端未接 13、進行中 9；A 3／2、B 2／10、C 1／1（兩種待補狀態）。G1-6 仍資料端未接，因有效 F8 Read 與本輪 LiveGS2 在權限新增後仍回 NoPermission。進度頁測試 28／28 通過。90 為共用清冊，整合工作樹目前有線 A 未提交 Greeting／Calendar 檔，依 02 §5.4 未修改或合併；已通知線 A，將在其變更保全與整合樹清潔後取得鎖續辦。
## 2026-12-11 00:02 Asia/Taipei — CR-A-011 baseline correction local review

- Local review found that the shared G3 baseline had made the not-yet-deployed G2-2 weekly snapshot table a prerequisite for the independent CR-A-011 venue change. The scoped correction preserves the full G3 phase 11 requirement for all five G2 tables and the weekly snapshot Active key, while CR-A-011 checks the four existing G2 tables and their existing Active keys.
- The focused synthetic regression passed 8/8. Full Deployment.Tests Release/net10.0 passed 4,160, skipped 42, failed 0. The skipped cases remain unverified. File documentation passed 3,329/0, changed C# byte checks passed, and `git diff --check` passed.
- goodshepherd20 fresh metadata export succeeded and the CR-A-011 plan contained 47 Create/Include operations with zero pending keys. No apply or schema write ran. The prior apply `FileNotFoundException` remains undiagnosed, so the apply retry gate is still open.
- External dual-model review remains incomplete due to provider quota exhaustion. This is local verification only and is not a passed external review.
## 2026-12-11 00:43 Asia/Taipei (UTC+08:00)｜GS-D8 版本 2 假別數值範本

- 以當日有效的勞動基準法、勞工請假規則與性別平等工作法，將 d365/seed/goodshepherd/leave-types.json 更新為 9 種 provisional 範本。
new_isemployee=true 僅供範本選取，法律適用及生效日仍待教會確認。條文來源與尚未生效修法說明已記在 G3-0 報告及 JSON companion。
- JSON 解析及逐列條件驗證通過，規則欄位各小於 600 字元；G3ProductCandidateTests Release 36／36，檔案說明 3,329／0，git diff --check 通過。未寫入或讀回 D365。
- 外部雙模型審查因供應商額度不足未完成，維持未完成，未標示為通過。

## 2026-12-11 01:20 Asia/Taipei (UTC+08:00)｜G3-0 種子解析候選

- 已提交 `af35fb4a9ccc64f2258b794d77dc06ed9117d660`，內容包含清冊嚴格解析、欄位界限、跨清冊關聯及 95 筆純 Entity 候選投影。未接 CLI 寫入，也未執行 D365 種子寫入或讀回。
- Release 定向測試 3／3、檔案說明 3,330／0、`git diff --check` 通過。序列化保留繁中後依 Dataverse 字元上限驗證。
- 外部雙模型審查因供應商額度不足未完成。此項只完成本機檢查，沒有標為雙模型審查通過。
- 後續先診斷 CR-A-011 原 apply 的 `FileNotFoundException`，未重用原 plan；另完成 G3-0 受限寫入入口、Active key 驗證及逐鍵讀回。

## 2026-12-11 02:45 Asia/Taipei (UTC+08:00)｜CR-A-012 專用部署候選本機覆核

- 修正 CR-A-012 路由與 schema 驗證的建置缺口，新增 G3-4 goodshepherd20 專用 scope、環境鎖及只新增 plan gate。candidate 明列既有請假鍵欄、DateOnly、BigInt 與 GUID wire 型別，另外限制 UserOwned／Audit／Concurrency、Choice、lookup 與 Active key。
- 定向測試 7／7 通過；Deployment.Tests Release/net10.0 4,170 通過、42 略過、0 失敗；檔案說明檢查 3,333／0，`git diff --check` 通過。略過項未計通過。
- Fresh goodshepherd20 export 與專用 CR-A-012 plan 已完成，plan SHA `4EDBEC8688F5AB0CBB1AB08FCBF009D6093F0AC5C3F660F805150016B1794788`，93 項 Create／Include、0 pending keys；含既有 new_blockeddate／new_leaverequest 新增欄鍵及三個新實體。apply、verify、LiveGS2 與 after export 尚未執行，待此 plan 的書面 apply 核准。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。

## 2026-12-11 03:12 Asia/Taipei (UTC+08:00) CR-A-011 apply 原因定位更新

- 唯讀檢查本機 Application log 沒有 incident 對應的 .NET Runtime／Application Error 事件。plan 操作目錄有兩份 plan 檔，19:42:20 建立的 apply 操作目錄目前為空。依 ApplyCore 順序，最早的本機證據為 before-metadata.json，必須在第一個 SDK 結構寫入前落檔。現存資料只把失敗範圍縮小至首寫前的本機證據保存／讀回區段；空目錄無法識別單一檔案操作或 caller，故根因仍未確認，沒有重試。
- before／after metadata SHA 相同，確認沒有 D365 結構變更。外部雙模型審查仍因供應商額度不足未完成。

## 2026-12-11 07:26 Asia/Taipei (UTC+08:00) — local review

- G3-2, G3-4, G2-2, and G4-2 unsubmitted schema candidates now use String metadata for canonical 36-character GUIDs and zero-padded 19-character Int64 values. The generic custom-attribute builder and schema validator reject custom UniqueIdentifier and BigInt creation. Read-only metadata projection still recognizes those SDK types so an existing incompatible field remains a detected mismatch.
- Regression tests reproduced both CR-A-012 candidate defects before the correction. The targeted schema and metadata set passed 60/60 after correction. Full Deployment.Tests Release passed 4,193, skipped 42, failed 0. All-solution Release build passed with 0 warnings and 0 errors. File documentation check passed 3,338/0. The 42 skips are not counted as passes.
- The 06:33 CR-A-012 corrected-plan apply still failed. The original SDK fault details were not retained. The 06:35 readback shows String(19) version fields present and the attachment entity still without custom fields. The next expected create was `new_leaveattachment.new_attachmentid`, previously UniqueIdentifier. The cause remains a high-confidence inference, not direct fault text.
- Correction to earlier approval-gate notes: the 2026-12-10 first-round instruction §1.5 and 05 §5.3 authorize these add-only change-order plans and applies. Separate written user approval is not required. CR-A-011 must be processed before a fresh CR-A-012 plan under the current change-order order.
- External dual-model analysis and review remain incomplete because provider quota is unavailable. This is local review only and is not recorded as external review approval.

## 2026-12-11 10:16 Asia/Taipei (UTC+08:00)｜R2-C-024 scope 與初步回執

 scope、schema、plan guard 與定向測試已有本地驗證。外部雙模型審查因供應商額度不足未完成，未標記雙模型通過；依使用者先前指示繼續本地檢查。Apply 初次回 InvalidDataException，verify=0 與 Published after export 證明三欄已成功存在；未重試。

## 2026-12-11 12:03 Asia/Taipei｜R2-C-024 權限與結構讀回本機覆核

- 權限讀回檔 SHA-256 已重算並與紀錄相符。三列均屬 `weekly_report`，並指向 g201 唯一有效的管理員角色。
- Deployment.Tests Release/net10.0 為 4,218 通過、42 略過、0 失敗。既有部署及 LiveGS2 略過項未計為通過。
- 檔案說明檢查 3,347／0 通過。
- 本輪沒有建立業務資料列。有效群組來源映射、正式資料端、交易容量及 LiveGS2 仍未驗證。外部雙模型審查因供應商額度不足尚未完成。


## 2026-12-11 12:51 Asia/Taipei｜CR-A-013 Published 讀回

- Fresh plan contained zero operations. Apply and verify both returned 0, and before/after metadata SHA-256 matched. The three entities and four alternate keys were read back as Published/Active.
- Candidate min/max values for three Integer columns were removed because the server metadata has no corresponding bounds. Their numeric ranges remain application validation.
- Deployment.Tests Release/net10.0 passed 4,218, skipped 42, failed 0. File documentation passed 3,347/0. Skipped tests are not counted as passes.
- No business rows were created. External dual-model review remains incomplete because provider quota was unavailable.


## 2026-12-11 13:22 Asia/Taipei (UTC+08:00)｜第 0 項跨線 HEAD 盤點與移交資料修補

- 依 A HEAD `1fac64168cd8ae580b490c1b28852d331d14cb40`、B HEAD `d05168a57bcd7c6cc3449525cc97602de09959ad`、C HEAD `c6a6adbb1411578ddac08335f9df6e7ccc30350a`，逐包核對資料端與 AddLane 註冊，未把未提交檔案計入。
- G2-2 已移交線 B。B HEAD 含 D365WeeklyReportStore、D365WeeklySnapshotStore、週報目錄與授權來源及 AddLaneB 註冊。線 C 的 Published metadata SHA-256 `6C4D9EE9704A9F64A79B59E14A2290F905559AA378E7582128AF3C6B512FF436`、出席關聯 SHA-256 `52F66C5050412FBF3F372A3FB3732DEB446140BAF641C6ADCFDC84883745E05E` 與 g201 weekly_report 權限讀回 SHA-256 `76F2B0100C1703356B7E37AADD585338C56863473EC2706FD076D247EF2B33A8` 支持列為「實機待補（已接 D365）」。FetchXML fault 與 LiveGS2 仍依原界線待補。
- G4-3／G4-4 已移交線 A。A HEAD 含 D365QuotaLedgerFactory、D365QuotaReconcilePort、D365DashboardDataAuthority、DashboardAccessAuthority 及 AddLaneA 註冊；最新 Published snapshot `6C4D9EE...` 不含 `new_quotaoutbox` 與 `new_gs2operationssnapshot`，CR-A-017 所需 quota fence、outbox 與 operation snapshot 欄鍵尚未讀回，故兩包列「實機待補（資料端未接）」。
- 已在 A、B 進度資料新增三個移交包資料列。主頁 PLAN 34 包解析為 34/34，已接 7、資料端未接 15、完成（測試環境實機）5、完成（自動測試通過）（縮減）1、進行中 6；A/B/C 已接與未接數分別為 3/4、3/10、1/1。三線進度資料 JavaScript 語法檢查通過，主頁與 A/B/C 頁面渲染沒有包或狀態警告，`node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 為 28/28 通過，`git diff --check` 通過。
- 整合唯讀狀態顯示共享 `gs2-merge.lock` 由線 B 持有，整合樹仍有線 B 未提交檔案；線 C 未修改共享樹。第一輪未結案。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 14:22 Asia/Taipei (UTC+08:00) CR-A-011／018 本機覆核

STOP-002 維持待處理。兩單前後匯出、操作鎖範圍與失敗證據已保全。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 15:05 Asia/Taipei (UTC+08:00) CR-A-011／CR-A-018 Published 讀回與 CR-B-009 前置

- CR-A-011 apply 只執行一次，Published verify／export 顯示 `new_venueintent` 與 `new_tenantid` lookup 已建立，但 lookup Audit=false，`new_bookingid`／Active key 缺席。依 02 §7.2 退回，未重試，部分新增保留。
- CR-A-018 第一次因外層鎖工作包錯誤，在 connector 前拒絕且未送 D365 request。第二次用清冊 G2-5 鎖完成 fresh export／plan，plan 六項。apply 回 InvalidDataException，未重試；Published verify=0，after export SHA-256 8D3C04D6C8DD90FC36AC9412C422D5E2CE703671925C4A68462DF8517B7E23C9，三欄完整讀回。結構按讀回結果視為完成，apply failure 原文／request receipt 缺失列工具診斷追蹤。
- CR-B-009 fresh snapshot SHA-256 8D3C04D6C8DD90FC36AC9412C422D5E2CE703671925C4A68462DF8517B7E23C9 離線 preflight 17 項、0 pending key，含一個新 `new_channelid` lookup。因 CR-A-011 已實測的 Lookup Audit 路由缺口暫緩 apply，已通知 A、B 對齊共通能力。
- 安全啟動器篩選回歸 7／7、鎖工作包回歸 1／1、G5-1 二十教會離線壓力測試 4／4 通過。第一次誤選未包含該測試的部署專案僅列舉 0 tests，改用 Web.Tests 後 4／4 通過。沒有重播任何 Live 類別，也沒有重跑全方案。
- STOP-002 依本輪 12/10 目標恢復第一輪工作。平台獨立記錄仍未知並列第二輪待補。外部雙模型審查因供應商額度不足未完成，未標記為通過。

## 2026-12-12 15:31 Asia/Taipei (UTC+08:00) CR-B-010 共用 add-only 離線驗證

- 新增 `d365/schema/cr-b-010.schema.json`，只列既有 `new_memberinvite.new_codeprotected` ApplicationRequired Memo(4000)，保留原 Active key。新鮮快照的既有副本 SHA-256 `8D3C04D6C8DD90FC36AC9412C422D5E2CE703671925C4A68462DF8517B7E23C9`，離線 preflight 2 operations／0 pending keys，計畫 SHA-256 `614979208229D64433157BDAA8F3A260A461AC1EEE675EFED7CDCA3E63F2A3F1`。
- 以共同安全入口串行執行 `SchemaAddOnlyScopeTests` 15／15、`G1BindingInviteOfflinePlanTests` 13／13；文件說明 3,358／0、JSON 解析與 `git diff --check` 通過。略過數為零，無實機測試被選取。
- 建立測試環境鎖所需的 ProgramData 寫入遭命令執行政策拒絕，提權在 approval policy=Never 下不可用。因此本輪未做 fresh export／apply，亦未聲稱 D365 Published readback。下一步仍是持 G1-7 鎖 fresh export、重算 plan，再依 apply／verify／讀回閘門處理。
- 外部雙模型審查因供應商額度不足未完成，未標記為通過。

## 2026-12-12 15:49 Asia/Taipei (UTC+08:00) F12 離線閘門複驗

- 共同安全啟動器串行執行 Deployment.Tests `F12Parent` 定向測試，43 通過、6 略過、0 失敗；六個正式環境證據閘門仍因環境變數未設定而跳過，沒有計入通過。Platform.Plugins.Tests `F12Parent` 為 56／56 通過，全部為離線合成測試。
- 未取得正式 plugin entry point、有效 D365 權限、獨立時鐘、同步交易／回滾或新的 Published readback；沒有連線或發布。詳見 `wp-reports/GS2-C-CX034-F12-第一輪接線回執.md`。外部雙模型審查仍因供應商額度不足未完成。

## 2026-12-12 16:05 Asia/Taipei (UTC+08:00) Lookup Audit 發布路徑查核

- CR-A-011 在 goodshepherd20 的新 Lookup request 帶 `IsAuditEnabled=true`，但 Published metadata 讀回為 false。依 Microsoft SDK 文件，Lookup 建立走 `CreateOneToManyRequest`，既有欄位定義變更走 `UpdateAttributeRequest`。此變更單禁止 Update，因此 CR-B-009／CR-B-014 的含 Lookup 部分沒有可用的只新增補正路徑，維持未 apply。
- 此為工具／服務端限制查核，不放寬欄級 Audit，也不重播 D365 寫入。CR-B-010 等不受此 Lookup 缺口影響的變更單照佇列續行。外部雙模型審查仍因供應商額度不足未完成。


## 2026-12-12 18:30 Asia/Taipei (UTC+08:00)｜GS-D8 v2 parser 本機覆核

- 核對 `leave-types.json` v2 九筆資料與 parser 的版本／規則差異，保留 v1 不同資料版次的相容契約；v2 來源版次、日期、共同員工選取欄、允許的頂層規則欄、額度單位及法規來源清單皆有拒絕閘門。暫定 v2 規則仍映射為 `PendingChurchConfirmation`，不代表法規內容已獨立核實或任何教會已生效。
- 經共用安全入口全跑 Core.Tests，net10.0 與 net48 各 1,092／1,092 通過、0 失敗、0 略過。文件說明 3,359／0，`git diff --check` 與 C# UTF-8 無 BOM／CRLF 位元組檢查通過。
- 合批每項來源 CR 編號要求已記入 `D365變更單.md`。目前計畫型別仍只有單一 `SchemaDefinition.ChangeOrderId`，尚無多變更單合批後的逐項來源映射，因此是解除 STOP-002 後任何合批 apply 前必須完成的離線能力。正式組織仍按 02 §7 逐張完整流程。
- 外部雙模型審查因供應商額度不足未完成；本段為本機覆核，未標示為雙模型審查通過。STOP-002 仍待決，無 D365 寫入或整合。


## 2026-12-12 18:40 Asia/Taipei (UTC+08:00)｜離線回歸與合批來源欄位覆核

- GS2 Core.Tests 經共同入口 Release/net10.0、net48 各 1,092／1,092 通過；部署 `G5ProductCandidateTests` Release/net10.0 46／46 通過，均零失敗、零略過。G5 結果限離線候選，不當作 L2/L3 實機完成。
- M4 同一原案 F4/F9 Host 時間軸、M5 測試站同帳期權威回讀與同輪資源、G5-1 L2/L3 仍是各自未完成條件，既有 R2-C-030／031／028 仍有效。
- 新批次規則要求每一 plan 操作及每一讀回證據明列來源變更單。現行 `SchemaPlan`／`SchemaDefinition` 只存一個 `ChangeOrderId`，多單合批與逐項來源讀回尚未實作，未宣稱合批功能可部署。合批簡化僅適用 goodshepherd20，正式組織保留 02 §7 逐張完整流程。
- STOP-002 仍待使用者決定；本輪沒有 D365 寫入或整合。外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 18:45 Asia/Taipei (UTC+08:00)｜變更單操作來源標記本機覆核

- 通用 add-only plan 每個 `SchemaOperation` 已保存來源 `ChangeOrderId`，並納入完整 plan SHA-256。scope 對每一項檢查來源編號與當次清冊一致；計畫 Markdown 每操作列印來源編號。非變更單 plan 的 null 欄位省略。
- 共用安全入口定向結果為 SchemaAddOnlyScopeTests 18 通過、1 略過、0 失敗，CLI schema lifecycle 1／1。略過案例為依封存原件執行的 Lookup Audit 回放，不計入通過。文件守門 3,359／0、差異檢查與 C# 位元組檢查通過。
- 仍未實作多變更單合批器、跨清冊白名單聯集及多單讀回的逐項來源映射。現階段只完成單張變更單內操作來源標記，不能宣稱 18:15 的整批 apply 流程已可執行。
- 變更單補充已更新，批次範圍限 goodshepherd20，正式組織仍依 02 §7 逐張完整流程。STOP-002 待決，沒有 D365 寫入或整合；外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 18:50 Asia/Taipei (UTC+08:00)｜Deployment.Tests 全專案 Release 回歸

- 提交 `4133637f19ad4d940e8af1ef0d94df5f97895a38` 的完整 Deployment.Tests 經共同安全入口執行，4,248 通過、44 略過、0 失敗。44 個略過均不計通過，包含缺環境證據或封存回執條件案例。
- 建置有一筆既存 `ChannelCredentialExecutor.cs` CS8632 警告，沒有錯誤。這是單一部署測試專案回歸，尚非合併前全方案守門。
- D365 仍未連線或寫入，STOP-002 未解除。外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 21:41 Asia/Taipei (UTC+08:00)｜場地雙交易重疊驗收

G3-0 的 Venue_SlotLock_Overlap_Rejected 已接到獨立的 LiveGS2 寫入驗收類別。兩條獨立 SDK 租約在同一已發布 Active 場地時段鍵競爭。成功方的借用主鍵與兩個鎖須完整讀回，失敗方必須在指定重疊格回唯一鍵 fault，且借用與兩格皆查無。清理依同輪主鍵、合成標記及父查閱比對，再按子到父刪除；失敗或錯誤回覆保留原候選及失敗摘要，不重送。

線 C 共用專案安全入口的最終定向 19／19，零失敗、零略過，TRX SHA-256 7BA1B74056FEE657907000505A5FB6707E6257E7BFA12FCB789439CAB1D7CA25。完整部署專案回歸 4,317 通過、44 略過、0 失敗，TRX SHA-256 6C991FF9EBB181E728E502E41FB4DAFE1B529A47C6A5D1B4564BD14B70BB2BE7。完整回歸後僅將新案例分類改為 D365WriteReadback，已重做定向及測試列舉：G3-0 完整 LiveGS2 選集包含本案，ReadbackOnly 排除。TRX 位於 artifacts/gs2-venue-race-1212-final 與 artifacts/gs2-venue-race-1212-full。

STOP-002 仍記錄兩筆既有 Channel 異動，場地實機尚未執行。外部雙模型審查因供應商額度不足未完成。


## 2026-12-12 21:51 Asia/Taipei (UTC+08:00)｜同輪方案原件封存

第三版 §6 第 2 點的部署工具入口為 export-gs2-solutions --org goodshepherd20。固定正式複本及一次租約，使用同輪兩次已發布 metadata 指紋包住 SpeechMessageCore 與 SpeechMessagePlatformUi 的未受管理原始 ZIP；回執逐檔列位元組與 SHA-256。證據落於 ProgramData/SpeechMessage/evidence/gs2/solutions/<台北日期>/<操作識別>，套用者需在鎖內以該批回執引用同一份封存，結案時再取一次。匯出不自動匯入或發布，也不是 SQL 資料庫備份。

12/10 既有封存兩份原 ZIP 均核對 ImportExportXml、根層 solution.xml／customizations.xml、正式方案名稱與 Managed=0。新版入口的合成回歸 11／11，含錯組織、受管理、清單重複、Published 漂移、取消、第二份 ZIP 失敗與單租約歸還。完整部署 Release 4,328 通過、44 略過、0 失敗，文件守門 3,372／0。TRX artifacts/gs2-solution-backup-1212-final/tests_net10.0_20261212215010.trx，SHA-256 35DC0691A47186975572E0C012FD1C44475D2A97C3CC1F3EC93B09738F5691D7。此輪未連 D365，沒有新實機封存。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 台北｜G5-1 L2 同輪證據驗證

新增本機唯讀核對器，結合原交易清冊、清理前後逐 GUID 讀回及三階段資源取樣。固定 goodshepherd20 複本與 g050–g069，測試旗標、同部署／程序／Channel、二十教會峰值與首末排空、正式主鍵唯一性與歸屬均須具備。新測試 8／8，M2 調用相容回歸 20／20，無 D365 或外部服務呼叫。沒有 L2 執行器或實機結果；STOP-002 持續有效。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 22:13 Asia/Taipei (UTC+08:00)｜F12 獨立已提交時鐘錨點讀取

父交易的 SDK 轉接器現從 `new_f12clockauthority` 唯讀取得固定 D365APP01 錨點。以同一固定 `new_name` 查最多兩筆，逐欄核對正式主鍵、節點、啟動 GUID、世代、Int64 單調刻度、有效期與持久高水位。當次同機觀察仍由獨立來源提供，不從錨點推導。缺欄、重複、查詢不完整和錯節點均拒絕，SDK 例外原樣傳遞。合成父確認在 Claim 寫後讀回時注入缺錨點，確認交易替身完整回滾，輸出空白，原帳戶旗標與鄰教會保持原樣。

安全啟動器 Release 完整外掛專案 284／284，零失敗、零略過，其中 F12 145 項。TRX `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/f12-clock-sdk-20261212-final/tests_net48_20261212221313.trx`，SHA-256 `211914ECFB1ED3E0D5353A6C2EA16415B035CBEC44E3B444676FCFD506782386`。固定節點錨點格式及 Claim 回滾為離線契約，現場獨立錨點寫入、啟動身分、權限、實際交易及完整生產接線仍待證明。STOP-002 維持測試環境停寫及共享整合暫停。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 22:29 Asia/Taipei (UTC+08:00)｜彩排基準保留讀回

只新增 F12 基準保留欄候選，以同案伺服器授權、原始帳戶 GUID 及同一子 Create 讀回鎖定保留。合成檢查涵蓋額外標記、錯 GUID、錯清冊用途、缺欄，以及保留教會拒絕清理時零 CAS／LINE／刪除，同名其他帳戶仍可精確清理。外掛 297 通過，部署器 4,330 通過／44 略過，兩者零失敗，完整 TRX 雜湊見 F12 持久層接點報告。受控一般更新否決、權限、正式註冊及實際資料仍待驗證。外部雙模型審查因供應商額度不足未完成。

## 2026-12-12 22:41 Asia/Taipei (UTC+08:00)｜F12 核准原案獨立讀取

伺服器回合清冊與同一 SDK 原案列互證後，才交付最小建戶投影。16 項負例核對錯回合在 SDK 入場前停止，原案陳舊或不明查詢在首寫前停止，原保留、旗標及鄰教會不變。外掛完整 313／313，零失敗與略過，回執及雜湊見 F12 持久層接點報告。正式持久清冊與原核驗證據、有效權限和實機父交易仍待。外部雙模型審查因供應商額度不足未完成。

## 2026-12-16 11:24 Asia/Taipei (UTC+08:00)｜G3-0 Published 種子欄位閘門

- 已在 `Gs2SeedDeployment` 寫入前核對四張種子表每一個會被 Create 的欄位，避免只有表級 Audit／Owner／Concurrency／Active key 時仍因欄位漂移寫入。
- 合成 fault matrix 涵蓋欄位缺漏、型別、String 長度、Lookup target、Choice 值、RequiredLevel、DateOnly 與 Audit。每種 drift 都斷言交易計數為 0、無種子列與 in-flight 交易回執。
- `Invoke-Gs2ProjectTest.ps1` 定向 `Gs2Seed` Release：33 passed，0 failed，0 skipped；TRX `artifacts/test-results/g3-seed-all-20261216/tests_net10.0_20261216111828.trx`，SHA-256 `862111C264849DBA28D898BF3A5BD167B1B89C4C85191CB3B803F9767A88A390`。文件檢查 3,590 檔，0 失敗。
- 最新 Published 快照路徑與各欄鍵核對見 `wp-reports/GS2-C-G3-0-種子Published契約閘門離線驗證-20261216.md`。尚未跑 LiveGS2，不能宣稱 G3-0 完成。
- 外部雙模型審查因供應商額度不足未完成；本次使用本地檢查，不標記為外部審查通過。
