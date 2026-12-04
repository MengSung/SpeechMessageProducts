# 基線研究

## 工作樹與協作狀態

- 工作樹：`gs2-lane-c`，分支：`gs2/lane-c`，目前產品程式尚未修改。
- 線 A 的 `lane-A.md` 在 2026-12-04 01:30 Asia/Taipei (UTC+08:00) 明確寫有「開工完成」，目前轉入 G1-1。
- `C:\ProgramData\SpeechMessage\locks\test-env-d365.lock` 與 `gs2-merge.lock` 在查核時不存在；未取得或建立任何鎖。
- `d365-locks` 目錄有四個組織名稱鎖檔。其存在不代表 OS 寫鎖正在持有，部署工具仍負責按組織互斥。
- D365 變更單 `CR-A-001` 由線 A 提出，新增 `new_tenantapplication`、兩個替代鍵及「待審核開通申請」檢視表。狀態仍是待處理。

## 核定規劃來源

- 規劃書 v1.2 §4.6.1 定義 G1 的平台實體 `new_tenantapplication`、`new_memberinvite`、`new_menuset`、`new_importjob`、`new_tenantsetting`，產品實體 `new_pastoralnode`、`new_memberdraft`、`new_bulletin`。
- G1 擴充 `account.new_applicationid`、`account.new_plancode`、`new_linechannel.new_suspendedadminrichmenuid` 與 `list.new_pastoralnodeid/new_meetingtime/new_meetingplace`。
- 規劃書 §4.7 列八個 G1 檢視表。§4.8 限定新增的新實體表單，不碰 account、contact、list 或既有 1.5 實體表單。
- `new_verifiedon`、`new_consenton` 沒有 schema 型別；地址與預估會友數在 10.1 的 LIFF 業務需求出現，但 §4.6.1 schema 列表沒有對應欄位。CR-A-001 的這兩個欄位選擇已向使用者詢問。在得到決定前不猜型別、不加入欄位。
- G2-0 依 §4.6.2 建四個產品實體及既有出席、小組週報、課程、報名、收費、奉獻結構擴充；必先盤點 `goodshepherd20` 的實際 metadata。

## 現有程式邊界

- `SchemaFiles.LoadForOrganization` 依 `layers.json` 組合平台／產品清單，拒絕未知 layer 屬性及重複 schema 身份。現行 `SchemaDefinition` 只有 `Entities` 與 `Views`，沒有 forms。
- `UiViewDeployment` 已對 `systemform` 做已發布／未發布 metadata 盤點及原始 XML 讀回，但建立、規劃與套用定義只涵蓋 `SchemaView` 公用檢視。
- `UiSolutionArchive` 對 UI 方案匯入採元件白名單、唯讀檔案邊界及 metadata 發布守門；這是 §4.8 所列的替代方案，不代表已有可直接新增新實體表單的結構 loader。
- schema 部署引擎會在首次 SDK 寫入前保存 metadata 基線，重算 plan，檢查只新增，最後只定向發布受影響實體。這些共用不變條件不得因新 forms 定義繞過。
- `SpeechMessage.Dynamics.Deployment.Tests` 的 `SchemaDefinitionTests`、`SchemaPlannerTests`、`SchemaCliTests`、`UiViewDeploymentTests` 與 `UiSolutionDeploymentTests` 可作離線基線測試群。
- `SchemaFiles` 的分層 manifest 目前只接受 `schemaVersion`、`organizations`、`views`，在新增 `forms` 時須維持嚴格未知欄位拒絕；空 `forms` 應像空 `views` 一樣不參與舊定義 canonical hash。`UiFormXmlReader` 僅供有界唯讀讀回，不能當表單建立器；新增實體表單部署需接入同一 `SchemaDeploymentEngine` UI 基線、pending guard、精確實體發布與讀回流程。
- 00 §2 第 15 項第 9 款把白名單 `ui-import` 列為 G1-0b 表單產生器的已核定延後替代方案；01C 仍要求先實作產生器，約 1.5 天未完成才切換。兩者可按時間盒觸發條件並行解讀，沒有觸發前先依 01C 做 deterministic generator；一旦達到 1.5 倍時間盒，寫決策紀錄後改走核定替代方案。
- 表單部署的離線測試可延伸 `SchemaLayerTests`、`UiFormXmlReaderTests`、`UiViewDeploymentTests`、`SchemaOnlyUiPublicationTests`、`SchemaUiPublicationBoundaryTests`、`SchemaUiFullMetadataBoundaryTests` 與 `UiSolutionArchiveTests`。現有覆蓋的是 UI 讀回、檢視表或方案封裝邊界，尚沒有 manifest 產生與新 systemform 建立／重播測試。

## 離線基線驗證

首次使用 `--no-restore` 時因新工作樹沒有 `obj/project.assets.json` 而未能啟動測試。以一般 `dotnet test` 還原後，以下五個測試群通過 147 項、0 失敗、0 略過，耗時 3 秒：

```powershell
dotnet test SpeechMessage.Dynamics.Deployment.Tests -c Release --filter "FullyQualifiedName~SchemaDefinitionTests|FullyQualifiedName~SchemaPlannerTests|FullyQualifiedName~SchemaCliTests|FullyQualifiedName~UiViewDeploymentTests|FullyQualifiedName~UiSolutionDeploymentTests" --logger "console;verbosity=minimal"
```

建置輸出另有一筆 `ToolUtility\Channels\ChannelCredentialExecutor.cs` 的既有 CS8632 警告，與本任務無關，未修改該檔。

在 lane C 從 `25aa562` rebase 到整合分支 `89eb8c9`（已含 G1-0a）後，依 02 §4 重跑整方案 `Release` build，exit 0、68 warnings、0 errors。第一輪一般測試未設定 `EINVOICE_TEST_DB`，電子發票測試夾具依契約拒絕啟動；第二輪使用 `GS2_TEST_DB=GS2_LaneC_Test` 與核准的 `EINVOICE_TEST_DB=EInvoice_Audit_Test`，相同一般測試 filter 完成且 exit 0，沒有排除 `Gs2Sql` 或 `EiSql`。`SpeechMessage.Dynamics.Deployment.Tests` 本次 3,397 項、0 失敗；`SpeechMessage.Invoicing.Tests` 118 項及 `SpeechMessage.Invoicing.MofGateway.Tests` 99 項均通過；其餘測試組件亦通過。這是 G1-0b 實作前的分支基線，不可代替含本包變更的合併前驗證。

## D365 唯讀基線

三個組織均以部署工具 `export-metadata --org <組織>` 建立 snapshot，接著以 `verify --org <組織>` 驗證。三次 verify 均回 0，訊息為 `Schema metadata matches the definition and all alternate keys are Active.`，未發現既有 schema 漂移。以下輸出是 metadata snapshot 的 SHA-256 與純 metadata 計數，不含連線設定、業務資料或記錄值。

| 組織 | D365 版本 | 基礎語言 | 實體數 | metadata.json 位元組 | SHA-256 |
|---|---|---:|---:|---:|---|
| goodshepherd20 | 9.1.49.13 | 1028 | 580 | 13,757,015 | `6790136E4C429358287AB458BBDEDFDBD98B723F135C0331084414C2B3E99DF1` |
| construction | 9.1.49.13 | 1028 | 563 | 12,548,788 | `D7C4D87E270A241241B8673425857747DB704067CE76665D98D98BC53ECEE44A` |
| association | 9.1.49.13 | 1028 | 563 | 12,548,786 | `25ED35DA219834EFF6BE6F80C96717D445955CDFB5F9B19BBB9889732B43F6FD` |

G1 八個預定新實體均未出現在三個組織的 snapshot。`goodshepherd20` 現有 account、contact、list、`new_linechannel` 以及所有 G2 要擴充的出席、週報、課程、報名、收費與奉獻實體。該組織的 account 既有 `new_ak_tenant` 與 `new_linechannel.new_ak_linechannel` 均為 Active。G2 的四個新產品實體 `new_caretask`、`new_carelog`、`new_greetinglog`、`new_verse` 目前不存在。這些結果確認預定建立／擴充對象，仍需在 G2-0 開工時重新匯出並逐欄比對。

快照路徑以 `d365/snapshots/<organization>/<operation>/metadata.json` 保存。這是 schema metadata 證據，不是 `GoodShepherd2Platform` 資料庫備份，也不證明 VM 可復原。

逐欄唯讀比較也確認 G1 的 account、new_linechannel、list 擴充欄位均不存在。G2 的 `new_present_record`、`new_group_present_weekly_report`、`new_disciple_lessons`、`new_stor_lessons`、`new_registration_form`、`new_fee`、`new_dedication`、`new_dedication_booking` 現有 schema 中的待新增欄位均不存在，八個實體目前沒有 alternate key。這些是按核定計畫預期新增的候選；G2 實作時必須重匯 metadata，並在部署前再核對完整 schema 和 plan。

G1-8 與 M2 資料要求存在明確衝突。唯讀盤點確認 `SpeechMessage.Dynamics.Deployment\TestTenants\TestTenantCli.cs` 的 F12 CLI 只支援 `create`、`invite`、`cleanup`；`TestTenantService` 建立 account、角色、合成 contact、角色指派與名額申請，沒有建立小組或課程資料。G1-8 的 CSV 範本、匯入器與 `Import-Gs2RehearsalData.ps1` 目前均不存在；`tools\GoodShepherd2Test` 也沒有 `RehearsalData` 目錄。01C 明文只做會友匯入並排除小組、課程，00 §2 第 15 項第 7 款亦規定小組與節點由教會設定建立；03 §6 要求透過 G1-8 引擎載入會友、小組、課程。不得把小組／課程併入 G1-8 或 F12。依 00 §2 第 13 條的範圍凍結程序，M2 前需由 Claude 起草補充並經使用者核准，或由核定計畫負責者修正不一致條文；在此之前 M2 對小組／課程資料的準備條件未解除。

## 外部分析狀態

專案雙模型自癒入口已重試三輪、共三次啟動。最新 run `20261204-024746-gs2-lane-c-g1-analysis-retry-analyzer` 的兩個 attempt 都無可用輸出：Gemini adapter 回報 503／403，Claude probe 顯示月用量上限與每週重設時間 2026-12-05 16:00 Asia/Taipei。summary 的 `dualModelComplete`、`ok`、`degradedFallback` 均為 false，不能視為外部分析完成或單模型分析。保留原 prompt 與所有 runner 證據；依 AGENTS 的恢復條件，在無可用模型輸出期間以本機研究、測試與自審推進，配額恢復後用同一自癒入口與同一分析提示重試，審查狀態仍未完成。

## 離線實作決策

- 2026-12-04 依 02 §10，4.6.1 未明列新實體 `new_name` 最大長度時採既有 Deployment 清單常用的 100 字元；Choice 數值採本 repo 已用的 `100000000` 起始空間並逐欄固定，不以顯示順序作執行期身份。
- 2026-12-04 新增 SchemaDefinition phase 上限 10，主名稱及替代鍵可引用任何不高於 activePhase 的欄位，因 G1 phase 9 與 G2 phase 10 都須在新／既有實體加入唯一鍵欄位。
- 2026-12-04 `new_verifiedon`、`new_consenton` 型別及地址／預估會友數欄位仍未核定，全部排除於 schema、表單與 D365 plan 候選；已向使用者請求決定。
- 2026-12-04 M2 小組／課程範本載入與 01C 僅允許 G1-8 會友匯入的衝突未解除；不得把小組／課程範圍併入 G1-8。
- 2026-12-04 05:49 Asia/Taipei (UTC+08:00) 線 A 更新 CR-A-001，提案以 phase 9 新增選填 `new_orgaddress` string(500)、`new_estimatedmembercount` integer。由線 C 在 schema plan 核對唯一性及 metadata 限制後納入候選，仍只新增；既有 `new_verifiedon`／`new_consenton` 因缺型別繼續排除。
