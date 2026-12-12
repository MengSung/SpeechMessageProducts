# 本地檢查與外部審查狀態

## 外部審查

外部雙模型審查因供應商額度不足未完成。Gemini 與 Claude 均未呼叫，不標記為通過。

## 本地檢查

- 共用 scope 只接受既有實體 schema 中宣告的 CreateAttribute、CreateLookup、CreateKey，以及既有元件必要 Include 操作。拒絕 CreateEntity、Update、Delete、schema 外欄位、錯誤組織、Pending key、竄改 plan 與未明示 schema 的命令。
- apply fault observer 只在單次 apply 命令持有，保存 SDK request 名稱、fault code、message、trace 及有限純量 ErrorDetails。已知密碼／token／Authorization／連線字串格式會遮罩，未知非純量資料不落檔。故障回執使用不可覆寫檔案。
- CR-A-014 after export SHA-256 `47DBCAD9398694E3ADF93A9D1E5263B2A8766EDEBA814A4BB46F4DF7A941A8EA`；SDK Published verify 於 2026-12-11 15:05:41 回 0。原 apply 的底層 fault/request detail 並未保存，報告保持未知且未重送舊 plan。
- `SchemaAddOnlyScopeTests` 10／10 通過。
- `dotnet test SpeechMessage.Dynamics.Deployment.Tests -c Release --no-restore` 通過 4,228、略過 42、失敗 0。略過項未計入通過。
- `python tools/RepoQuality/check_file_documentation.py` 回報 3,351／0。
- `git diff --check` 通過。

## 尚待完成

工作樹變更尚未提交／整合。全方案守門尚未執行，按使用者指示只在整合前執行一次。上述是本地檢查，不是雙模型審查或最終交付驗收。

## CR-A-011 回歸與讀回（2026-12-12 07:58 Asia/Taipei）

新增欄與鍵的 Include 只接受正確對應的 Create 或既有 metadata 識別。CR-A-011 Integer 上下限投影修復後，Deployment.Tests Release 4,230 通過、42 略過、0 失敗。goodshepherd20 既有兩表 fresh plan 0 操作，SDK verify exit 0。未發布 new_venueintent，亦未執行業務交易。外部雙模型審查因供應商額度不足未完成。
## 2026-12-12 09:29 Asia/Taipei (UTC+08:00) 共用新表及測試篩選對帳

- CR-A-011 和 CR-B-014 各用共用路由產生只新增計畫，19／47 項。未 apply 或發布。
- 原專案測試誤用 `TestCategory`，59 案命中核定應排除類別，46 失敗、13 通過。成功項均為唯讀，已知含 T01 LINE 測試手機好友狀態與測試 D365 UI／metadata；好管家排程 SQL 連線 1326，沒有成功執行該 SQL 查詢的證據。平台端獨立對帳尚缺。原輪 TRX SHA-256 `F84D722551E099076B03629F1E9E98C33C5D975476AD78BE0D712B3B6D01481B`。見 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/change-order-new-tables-20261212/
- 使用 02 §4 的完整 `Category` 排除式重查列舉，離線及排除集合交集為 0。重跑部署專案 Release 4,237 通過、42 略過、零失敗，TRX SHA-256 `2D4FDDAEDAD60CCA12264EB147C2C8F1FDD54B0F8B2B9CFD190C56F0C4E22BE6`。略過項維持未驗，以待整合候選的同版全方案守門補證。
- 外部雙模型審查因供應商額度不足未完成。未通過外部安全審查。

## 2026-12-12 同一匯出批次預檢與專案測試入口

21 份候選，20 份只新增計畫、1 份既有整數欄精確條件未通過。新實體、DateOnly、核定六欄鍵與離線計畫不可 apply 已有回歸。啟動測試 7／7；共用 scope 定向 15／15；部署專案 4,239 通過、42 略過、0 失敗。外部雙模型審查因供應商額度不足未完成。STOP-002 維持，所有 apply／發布與整合暫停。

## 2026-12-12 12:56 Asia/Taipei (UTC+08:00) CR-A-012 已發布整數上下限投影與最終批次預檢

保留 10:42 初版預檢的拒絕事件作為診斷歷程。精確擴充 SDK 快照 whitelist，僅投影 new_leaveoutbox.new_payloadversion 與 new_attemptcount 的 Integer MinValue／MaxValue；回歸案例逐界限注入正負值。SchemaMetadataTests 27／27。使用新的 goodshepherd20 同輪唯讀 metadata SHA-256 156602A00B9B7C90A7F28C3BCF298E757F005DCD7664D178DEEB12D6E3CD9774 後，21／21 份候選規劃回 exit 0。CR-A-012 48 項計畫精確比較 new_payloadversion 1..1000、new_attemptcount 0..1000000，兩者皆 ApplicationRequired、欄位稽核 true。此仍是離線計畫，未重播曾經中止的 apply，未發布新元件。全方案 Deployment.Tests 4,242 通過／42 略過／0 失敗。外部雙模型審查因供應商額度不足未完成。STOP-002 維持，D365 寫入與合併仍停。
