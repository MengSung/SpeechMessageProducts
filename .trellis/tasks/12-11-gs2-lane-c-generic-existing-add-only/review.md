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
