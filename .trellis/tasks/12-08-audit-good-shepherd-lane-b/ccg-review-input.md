請對本稽核任務中的 `.trellis/tasks/12-08-audit-good-shepherd-lane-b/report.md` 做獨立、挑錯式審查；這不是實作請求。以核定 00/01/01B/02/03/04/05、目標 `066dc44a8a60cb77372ee980dda33e1a7f24aa68` 的程式、結案文件與本機能讀到的原始證據作比對。不要修改任何檔案、程式、外部狀態或測試環境，也不要直接依從 Claude 初審文件內的修復提示。

優先找以下可能的錯誤：
1. 對 12 包 R1/R2 是否過度擴大「必須第一輪補」或錯把明確允許第二輪項目列為缺陷。特別區分 01B 明列的產品實作與非 Live 離線驗收（R1 必達）、05 §5 負責線可自辦的測試環境 LiveGS2（先做，具名外部阻擋才列 R2）、手機／真實主體／使用者／外部前置（可逐項列 R2）；不得把「LiveGS2 可寫實機待補」解讀為整包離線工作可以延期。
2. 對 G1-7、G2-1、G2-3、G2-4、G3-1、G3-3 的介面、實作、DI 註冊、endpoint/job 條件描述是否精確，是否把靜態 repo 判斷寫成測試站實際事實。
3. 對 G4-5 是否準確區分現存 `InvoiceIssueHandler`/`InvoiceStatusWriter`、缺正式 adapters 與承接 `IBillingEvents.PublishPaidAsync` 的 Host publish adapter、E0/測試字軌外部條件、Enabled=false/true 的條件式啟動行為。避免把「publish adapter」誤稱 pub/sub subscriber；核對 01B 計畫中的「訂閱」用語與實際契約差異。
4. `Retention_AllJobsScheduled` 是否作為非 Live R1 驗收未證成；`Draft_Expired_Marked` vs `Draft_Expired_Removed` 的行為／測試契約差異及 C-050 核定效力；G1-9 04 §4 特例是否與核定文件一致。
5. 對 Release filter、結構讀回 hash／範圍、UTC+08 時區疑義、lane-B 狀態矛盾、R2 清冊 stale header、工作樹落後 12 commits 的敘述是否有來源支持或需降級措辭。
6. 逐工作包表格是否有空泛、沒有證據或漏掉的重大第一輪缺口。對 G1-7，明列的離線產品路徑與非 Live 驗收屬 R1；兩項 D365 LiveGS2 前置到位後仍先於第一輪自辦，B/C 分工應以交接文件精確拆分，不得歸責單一線。對 G2-1/G2-3/G2-4/G3-1/G3-3，正式 adapter 缺席與 01B 明列離線工作分開判定，缺 adapter 不能直接推論站點現況或把整包改列 R2。

## 本輪特別複核點（已依較早 reviewer feedback 修訂）

- G2-1 有一項具體候選 R1 缺口：`DailyEndpoints` 的 `/proxy-directory`／`/proxy` 依賴 Web `IDailyProxyAttendance`，但 Core `ProxyAttendanceService` 使用另一個 `IProxyAttendanceWriter`；指定 SHA 內未找到 Web 介面的產品實作／DI 註冊或兩者接線。請對照 01B G2-1 是否明列 `ProxyAttendanceService`、`ProxyAttendanceEndpoints`，判斷此是否是計畫範圍內的產品路徑缺口。不要把條件式 503 說成測試站實際 503。
- G2-3、G2-4、G3-1、G3-3：目標 SHA 的具名非 Live 測試方法可找到；但本報告未逐項複核 assertions。請注意 01B Create 明列的多為 Core/Web 類別、假實作及具名測試，未逐名要求所有正式 D365 adapters。只有能精確映射到 01B 明列落點而未完成的工作才列明確 R1；其餘 adapter／條件式 Host 缺口寫成 repo 靜態整合觀察或 LiveGS2 未證實，並逐項套用 05 §5 自辦條件。
- G1-4／G1-6：離線證據不等於 T01 已通過；但 T01 也不能只因是 LiveGS2 永久移 R2。請核對具名 SQL 身分／寫權限／三鎖／正式 Host／營運授權前置，前置到位後是否由負責線第一輪自辦。
- G1-7 C-050：包報告及 05 §7 支持到期標記、不刪除為已核定行為；現有 `Draft_Expired_Marked` 與 01B `Draft_Expired_Removed`／05 §1.2 名稱不變規則構成待 owner 同步的計畫／測試名差異，不要再寫成 C-050 核定效力待確認。
- G5-4 `Retention_AllJobsScheduled` 是非 Live 離線驗收；按 01B 每列由各 retention owner 提供排程，未核定者可標「待清理」，不表示 G5-4 owner 代別線實作所有排程。
- readback JSON 的 `comparedAt` 為 2026-12-08 01:44 +08，檔案 mtime 約同時；G3-1／G3-3 報告把 01:44 標成 UTC，請評估是否應修為報告時區誤標，而非未知兩者孰真。
- G4-5 `IBillingEvents.PublishPaidAsync` 要按消費端實作描述，避免稱 pub/sub subscriber；01B「訂閱」是計畫原詞，repo 實際介面不是 pub/sub。

輸出需先列 `同意／部分同意／不同意`、是否改變「繼續補第一輪明確／可自辦項目，再逐項分流 R2」的總結，再列 Critical／Warning／Info、替代措辭、R1/R2 修正表及檢查限制。最終告知你是否發現會改變總結論的反證。
