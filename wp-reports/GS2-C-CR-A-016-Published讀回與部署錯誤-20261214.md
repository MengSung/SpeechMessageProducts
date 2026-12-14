# CR-A-016 goodshepherd20 Published 讀回與 apply 錯誤紀錄

更新時間：2026-12-14 18:50 Asia/Taipei (UTC+08:00)

## 結論

2026-12-14 19:27 Asia/Taipei (UTC+08:00) 更正。CR-A-016 已送出 SDK 寫入請求，UI 守門在逐項處理後、定向 PublishXml 前失敗。逐請求完成數缺日誌，前後差異確認新增 12 欄，獨立 Published 24／24。保留原件，禁止重送本批。

CR-A-016 的 12 個 `new_leaveoutbox` 欄位已在 goodshepherd20 Published metadata 讀回，部署工具獨立 verify 為 24／24，`missing=0`、`pending=0`。Fresh before 與 after 比對顯示目標實體僅增加這 12 欄，沒有移除欄位。依「讀回成功才算已套用」規則，D365變更單.md 登記為「已套用 B2B864E49EA9CA2456C61FD160C56228A35342F2A41F2F6117B7D3D4FAE76A28」。

apply 命令曾因 UI metadata publication guard 拋出 InvalidDataException。此紀錄保留該錯誤，不把 apply 命令本身記成成功，也沒有再次送出 apply。欄位讀回已完整，該 schema 項目不重做。例外發生在部署工具比較 UI metadata 時，位於定向 `PublishXmlRequest` 之前；現有日誌未保存造成差異的路徑，也未保存 SDK request failure。未能用現存證據唯一判明 UI metadata 哪一項造成守門失敗，原因列為尚未確認。

## 計畫、快照與讀回

- 組織：`goodshepherd20`，OrganizationId `ec4d281b-bbe7-f111-8cce-00155d007916`。
- 合批 plan SHA-256：`57BA803231E3297DAAF1798610A8E6851012646032572300AD672250FEB1549E`。
- Plan 檔案 SHA-256：`FCB8DD9420F77ED5BEC030DCA32226D16C88D8B6FE85FA108D9CE5CBE3787B21`。完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-102316-1062331-626f5ac059034992a5c973599c7b457c\schema-change-order-batch-plan.json`。
- Fresh before metadata SHA-256：`4CBE89CE0A85A0E01161DED2B66CDF762EECFE281393F0BE1291E717D61473BF`。完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-103126-7565354-e695770eb8b94f69add6fa57fd2dbd3e\before-metadata.json`。
- 獨立 Published verify 完成時間為 `2026-12-14 18:45:18 Asia/Taipei (UTC+08:00)`。24 項均 Published，missing=0、pending=0。讀回 JSON SHA-256：`0BBF4E6A51473DA7920E6881086F6F2D8012665D010D5761BA7D5A0256E15C1E`。完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-104242-7691622-182c14deaf4f4d32952dfe156919d439\schema-change-order-batch-readback.json`。
- After metadata SHA-256：`B2B864E49EA9CA2456C61FD160C56228A35342F2A41F2F6117B7D3D4FAE76A28`。完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-104242-7691622-182c14deaf4f4d32952dfe156919d439\after-metadata.json`。
- 後續 Published export SHA-256 同為 `B2B864E49EA9CA2456C61FD160C56228A35342F2A41F2F6117B7D3D4FAE76A28`。完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\post-apply-20261214-1837\published-metadata.json`。

## 欄位讀回

以下各欄均屬來源變更單 CR-A-016，RequiredLevel 為 Optional，Audit=true。沒有新增鍵或關聯，既有欄位與既有鍵未變。

| 實體 | 欄位 | Published 型別 | 長度／行為 | RequiredLevel | Audit | Metadata ID |
|---|---|---|---|---|---|---|
| new_leaveoutbox | new_blockedeventid | String | 36 | Optional | true | a5354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_blockedpayload | Memo | 4000 | Optional | true | a8354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_blockeddeliverystate | String | 16 | Optional | true | a4354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_blockedleaseid | String | 36 | Optional | true | a6354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_blockedleaseuntil | DateTime | UserLocal／DateAndTime | Optional | true | a7354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_blockedretryon | DateTime | UserLocal／DateAndTime | Optional | true | a9354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_calendareventid | String | 36 | Optional | true | ab354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_calendarpayload | Memo | 4000 | Optional | true | ae354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_calendardeliverystate | String | 16 | Optional | true | aa354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_calendarleaseid | String | 36 | Optional | true | ac354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_calendarleaseuntil | DateTime | UserLocal／DateAndTime | Optional | true | ad354dde-a9f7-f111-8cd5-00155d007916 |
| new_leaveoutbox | new_calendarretryon | DateTime | UserLocal／DateAndTime | Optional | true | af354dde-a9f7-f111-8cd5-00155d007916 |

## apply fault

- Local time：2026-12-14 18:34:04 Asia/Taipei (UTC+08:00)。Exception.log UTC：`2026-12-14T10:34:04.8437398+00:00`。
- IncidentId：`bd01f0e984d043f899fe03702fd4dfce`。
- Exception type：`System.IO.InvalidDataException`。HResult：`-2146233087`。
- Location／stack：`UiMetadataPublicationGuard.Equal:770` → `UiMetadataPublicationGuard.Check:77` → `SchemaDeploymentEngine.ApplyCore:1239` → `ApplyChangeOrderBatch:158` → `SchemaDeploymentCli.RunLiveChangeOrderB:504`。
- Guard source's fixed message is `UI publication metadata is incomplete, pending, changed or exceeds its bounded budget.` The JSON exception log records type、location、HResult 與 stack，沒有保存更精確的 mismatch path。故障點在 `SchemaDeploymentEngine.ApplyCore` 的 UI metadata comparison guard。該程式位置早於本次定向 `PublishXmlRequest` 呼叫。沒有證據顯示錯誤由 SQL 或資料庫 fault 引起。
- 此例外不是 SDK `OrganizationServiceFault`，因此沒有可歸屬的失敗 SDK request type。計畫含 12 個 `CreateAttribute` 與 12 個 `IncludeAttribute` 操作；獨立讀回顯示 24 項已 Published。沒有重送 apply。
- Exception.log 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\SpeechMessage.Dynamics.Deployment\bin\Release\net10.0\Logs\Exception.log`，檔案 SHA-256 `1FE196730A4B7F9AFA29CFA53B6C51B92E40C99280B9C26FFB8A20ABC8BDEB32`。受限 JSON 日誌刻意不保存 metadata 原值，現有證據不足以補出精確差異路徑。

## 邊界與後續

CR-A-016 的本次 12 欄結構已讀回。這不驗收 G3-4 writer、F9／F4／F5 同交易、月份與額度 fence 或 366 日整體 LiveGS2。線 A／B 可依讀回結果續做程式。線 C 暫停寫入與 G3-0 LiveGS2。UI publication guard 的 mismatch path 尚未確認，保留為工具故障調查項，不以再次 apply 探查。

外部雙模型審查因供應商額度不足未完成，未標示為通過。

## CR-A-016 新增請假範圍鎖

2026-12-14 21:20 Asia/Taipei (UTC+08:00)｜CR-A-016 new_leavescopefence 結構已套用 5BD01D164F0170AD789E16957E211A89966ABEC7E47220B42825894A7438CB83。表與四欄 Published，new_tenantid 必填 Lookup → account 稽核已補開，new_ak_leavescopefence_scope Active。11／11，交易容量另驗。D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-131854-5946221-695d2b43a2994f219663732ef8bae653\schema-change-order-batch-readback.json

本輪只套用新表。首次 apply 及第一次 verify 均 exit 3，鍵的建立及納入兩項等待同一索引。原計畫只讀重驗 exit 0。UserOwned、Audit=true、OptimisticConcurrency=true，必要 new_name String(100)、new_scopekey String(160)、new_touchtoken String(36)。唯一鍵請求順序 new_tenantid、new_scopekey，快照按名稱排序，僅證明欄位集合。366 日容量、競爭與回滾另驗。

- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-130712-9555594-4e28ebaaf2fa43ae9c21b2c093c4c967\schema-change-order-batch-plan.json SHA-256 CD8218B4EC4C03BE3BBD7A2AA9C84309045160402ACC7F770240A1C549680C87
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-130712-9555594-4e28ebaaf2fa43ae9c21b2c093c4c967\schema-change-order-batch-before.json SHA-256 B2B864E49EA9CA2456C61FD160C56228A35342F2A41F2F6117B7D3D4FAE76A28
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-130831-9122813-6d7280442ab1478f83526c176174b064\lookup-1e34076796f249009e6a16cd4a1d05e1-after.json SHA-256 F454D76034C94B51BE587A2871C564FD9F4B9040A9A64B71B101A2A333205ECE
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-130831-9122813-6d7280442ab1478f83526c176174b064\lookup-1e34076796f249009e6a16cd4a1d05e1-before.json SHA-256 19F71972280C019A981F9CACC6B3371D1A14BB1A01E94F93B7804E0428115E61
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-130831-9122813-6d7280442ab1478f83526c176174b064\schema-change-order-batch-readback.json SHA-256 B5177B07544B0A0A8023746F5684917A4BA87F31B92B5DCD82BD3BAA017CE349
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-131854-5946221-695d2b43a2994f219663732ef8bae653\schema-change-order-batch-readback.json SHA-256 8A1FD05197E038F9BBC7E56F15C87BBC178D8D507A68D25B71120371D764D2DD
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-131854-5946221-695d2b43a2994f219663732ef8bae653\after-metadata.json SHA-256 5BD01D164F0170AD789E16957E211A89966ABEC7E47220B42825894A7438CB83
- D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-131854-5946221-695d2b43a2994f219663732ef8bae653\g3-precheck.json SHA-256 ED72B02186F8898475CEF9DC60DEC9A058CB4B52399DC2AF4CA0A3131BF7E93D
