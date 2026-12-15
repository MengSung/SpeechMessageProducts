# CR-A-012 離線 Published 基線投影

本 JSON 是部署測試用的唯讀中繼資料投影，供 `G3LeaveChangeOrderSchemaTests` 驗證 CR-A-012 的只新增基線、既有欄位型別、Lookup 自動名稱投影與合批來源一致性。它不含 Dataverse 業務資料、憑證、連線設定或可用於部署的完整 Published metadata。

來源為線 C 工作樹的 goodshepherd20 新鮮 Published 匯出檔：

`D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\d365\snapshots\goodshepherd20\20261215-073544-3926560-df6cd26991de4f349bb77956c66204d8\metadata.json`

來源檔 SHA-256 為 `0D720D679FAF98CF9EEA114E6664F6F98B36A1F77D08AB072F0A38EB72F9C705`。投影保留 goodshepherd20 組織、SpeechMessageCore solution 與 publisher 身分、G3 的 22 個實體身分、G2 基線依賴表與 Active 鍵、六個已發布 G2 欄位，以及 CR-A-012 五個目標實體的完整欄鍵投影和五個 solution root component；並保留 CR-A-016 併存於 new_leaveoutbox 的 12 個獨立派送子欄及三個 new_eventkind 擴充值供精確基線核對。其他中繼資料刻意省略，讓此 fixture 只服務上述具名離線基線測試。

測試會在每次使用時重新執行 `G3LeaveChangeOrder.RequireBaseline`，並對型別、長度、RequiredLevel、Audit、未知欄位及鍵漂移注入負例。此投影不能代替當輪 D365 Published 讀回、LiveGS2 或正式 plan。更新時必須以新的 goodshepherd20 Published 匯出重新產生並核對來源 SHA、組織身分、22 表範圍與所有測例，不得以舊投影推定目前環境狀態。
