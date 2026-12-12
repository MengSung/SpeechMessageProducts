# GS2-C G3-4 GS-D8 v2 parser 修正

更新時間：2026-12-12 18:30 Asia/Taipei (UTC+08:00)

## 結果

內嵌 `d365/seed/goodshepherd/leave-types.json` 為 templateVersion 2、九筆暫定假別，Core parser 仍只接受 v1 且測試預期六筆。修正前經共用測試入口重現，net10.0 與 net48 各有一項內嵌 GS-D8 測試失敗。

Parser 現在保留 v1 清冊既有不同資料版次行為，並支援 v2 的來源欄位、規則欄位白名單、版次一致性、日期格式、員工選取條件、工作日單位與有界法規來源清單。解析的 v2 規則仍投影為 `PendingChurchConfirmation`。範本中的法定數值未在本次驗證法律正確性，也不會因 parser 支援而成為已生效的教會政策。

## 驗證

- `Invoke-Gs2ProjectTest.ps1` 全跑 `SpeechMessageProducts.GoodShepherd.Core.Tests`，net10.0 1,092／1,092、net48 1,092／1,092，零失敗、零略過。
- `check_file_documentation.py` 檢查 3,359 檔，零失敗。
- `git diff --check` 通過。兩個修改的 C# 檔均為 UTF-8 無 BOM、CRLF 並以 CRLF 結尾。
- 無 D365 連線、寫入、發布或整合操作。

## 合批規則補記

已依使用者 2026-12-12 18:15 決定更新協作目錄 `D365變更單.md`。新增條件明定合批 plan 每項結構操作及讀回證據均須標來源變更單編號，且此簡化只適用 goodshepherd20。現行部署工具仍以單一 `SchemaDefinition.ChangeOrderId` 表示一份 plan，尚未支援多張變更單合批的逐操作來源標記，因此列為解除停線後 apply 前的離線工具缺口。正式組織仍依 02 §7 逐張完整流程。

STOP-002 對帳已發現 goodshepherd20 兩筆 `new_linechannel` 舊列 ModifiedOn 變動，因 Audit=false 無法驗證欄位差異與操作者，依既有使用者決定維持待決，不做 D365 寫入或整合。外部雙模型審查依使用者先前指示暫停，未完成且未標示通過。
