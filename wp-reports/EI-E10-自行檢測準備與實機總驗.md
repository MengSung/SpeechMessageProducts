# EI E10 自行檢測準備與離線端到端驗收

2026-12-02 17:44 Asia/Taipei (UTC+08:00)｜線 B。驗收程式提交 `3797e6928b44856c0da8b3d4a7a7d580b8c992de`，整合驗收基準 `34be2997235add032f6016b0d7d8892cf70f6eae`。

## 自動驗收

| 驗收項目 | 結果 |
|---|---|
| 自行檢測對照表 | 已建立 `docs/電子發票/自行檢測對照表.md`，逐列標示作業要點來源、工程證據、目前結果與執行界線；區分第四點系統功能、營業人自行檢測及 Turnkey 檢測。列印證明聯功能明確列為缺口，不以下載檔案測試替代。 |
| `EndToEnd_FakeTransport_IssueReachesIssued` | LocalDB 開立流程經 `RequestIssueAsync`、`InvoiceOutboxWorker`、MIG 與假傳輸到 `Issued`；同來源再呼叫讀回原發票，只有一次 F0401。 |
| `EndToEnd_FakeTransport_RefundRoutesToVoidAndAllowance` | 全額退款走 F0501 作廢，部分退款走 G0401 折讓；未知證據不推進狀態，回覆重播冪等，每種業務訊息只送一次。 |
| `EndToEnd_FakeTransport_UnknownNeverAutoResent` | 無權威查詢且處理結果缺檔時狀態保持 `Unknown`；沿用原通道訂單與原工作，不自動重送。 |
| `EndToEnd_Shutdown_DrainReturnsToBaseline` | 在途工作停機後完成排空；租約、計時器、傳輸與結果串流回到零，發票狀態按已驗證回執更新。 |

## 自動閘門與審查

- Release 方案建置通過，0 錯誤。SHA-256 `DB02B01D6CA55E92149176088C6078E7D660214A390B4E26FD9342065BF550BA`。
- 全方案指定篩選（含 EiSql）11,788 項通過、0 失敗、0 略過。SHA-256 `A4A124123AE7DE423049C4A076AD85E9B8E6160B0269F2577A9539CEAAE1A48F`。
- E10 四項定向 EiSql 案例通過。SHA-256 `06D1A9B6215738F9BA2AB953A708A916388B9941938FE1C03D549221855E45B8`。
- 檔案說明 2,467 個檔案通過；變更檔案 UTF-8／CRLF 檢查通過，5 個檔案；方案清單通過。SHA-256 依序 `98CC168E6703A03132F1764D80510671E8B2F58196440B2BC86006FC58E34178`、`46F95853C3046504B2CC41E2B278CA37CE2E364A382D840C396BDFA1E1FF5CCB`、`EC329CBCFCBC9CF3D5026412FE7BFD5CD9206FCEFFB4106770345DDAAAD114E6`。
- 單模型（使用者指定 ClaudeOnly）複審無 Critical／High。SHA-256 `29A6A71C7E208EA2792BFAF6F08C1AE4576640F6FAD5347FD379076213C5E560`。
- 進度頁回歸測試與 E10 資料渲染驗證通過；詳見 `artifacts/ei-logs/EI-E10-progress-regression.log`。

## 實機待補

E0 尚未提供財政部「電子發票開立系統自行檢測表」與書面檢測規定、官方 XSD/命名空間、直連傳輸與簽章規格及測試平台條件。因此本包未執行任何 `LiveEI`、Turnkey 或正式平台操作，也未建立需依官方規定編製的 `送檢清單.md`。工程對照表不是官方表單或送檢完成證明。

兩項端到端 `LiveEI` 測試 `LiveEI_EndToEnd_IssueThroughOutbox_Deposited`、`LiveEI_EndToEnd_RefundVoidAndAllowance` 均為「實機待補：E0 官方規格與測試平台條件」。列印電子發票證明聯仍是明確功能缺口，不由 E10 補做。
# EI E10 自行檢測準備與離線端到端驗收

2026-12-02 17:44 Asia/Taipei (UTC+08:00)｜線 B。驗收程式提交 `3797e6928b44856c0da8b3d4a7a7d580b8c992de`，整合驗收基準 `34be2997235add032f6016b0d7d8892cf70f6eae`。

## 自動驗收

| 驗收項目 | 結果 |
|---|---|
| 自行檢測對照表 | 已建立 `docs/電子發票/自行檢測對照表.md`，逐列標示作業要點來源、工程證據、目前結果與執行界線；區分第四點系統功能、營業人自行檢測及 Turnkey 檢測。列印證明聯功能明確列為缺口，不以下載檔案測試替代。 |
| `EndToEnd_FakeTransport_IssueReachesIssued` | LocalDB 開立流程經 `RequestIssueAsync`、`InvoiceOutboxWorker`、MIG 與假傳輸到 `Issued`；同來源再呼叫讀回原發票，只有一次 F0401。 |
| `EndToEnd_FakeTransport_RefundRoutesToVoidAndAllowance` | 全額退款走 F0501 作廢，部分退款走 G0401 折讓；未知證據不推進狀態，回覆重播冪等，每種業務訊息只送一次。 |
| `EndToEnd_FakeTransport_UnknownNeverAutoResent` | 無權威查詢且處理結果缺檔時狀態保持 `Unknown`；沿用原通道訂單與原工作，不自動重送。 |
| `EndToEnd_Shutdown_DrainReturnsToBaseline` | 在途工作停機後完成排空；租約、計時器、傳輸與結果串流回到零，發票狀態按已驗證回執更新。 |

## 自動閘門與審查

- Release 方案建置通過，0 錯誤。SHA-256 `DB02B01D6CA55E92149176088C6078E7D660214A390B4E26FD9342065BF550BA`。
- 全方案指定篩選（含 EiSql）11,788 項通過、0 失敗、0 略過。SHA-256 `A4A124123AE7DE423049C4A076AD85E9B8E6160B0269F2577A9539CEAAE1A48F`。
- E10 四項定向 EiSql 案例通過。SHA-256 `06D1A9B6215738F9BA2AB953A708A916388B9941938FE1C03D549221855E45B8`。
- 檔案說明 2,467 個檔案通過；變更檔案 UTF-8／CRLF 檢查通過，5 個檔案；方案清單通過。SHA-256 依序 `98CC168E6703A03132F1764D80510671E8B2F58196440B2BC86006FC58E34178`、`46F95853C3046504B2CC41E2B278CA37CE2E364A382D840C396BDFA1E1FF5CCB`、`EC329CBCFCBC9CF3D5026412FE7BFD5CD9206FCEFFB4106770345DDAAAD114E6`。
- 單模型（使用者指定 ClaudeOnly）複審無 Critical／High。SHA-256 `29A6A71C7E208EA2792BFAF6F08C1AE4576640F6FAD5347FD379076213C5E560`。
- 進度頁回歸測試與 E10 資料渲染驗證通過；詳見 `artifacts/ei-logs/EI-E10-progress-regression.log`。

## 實機待補

E0 尚未提供財政部「電子發票開立系統自行檢測表」與書面檢測規定、官方 XSD/命名空間、直連傳輸與簽章規格及測試平台條件。因此本包未執行任何 `LiveEI`、Turnkey 或正式平台操作，也未建立需依官方規定編製的 `送檢清單.md`。工程對照表不是官方表單或送檢完成證明。

兩項端到端 `LiveEI` 測試 `LiveEI_EndToEnd_IssueThroughOutbox_Deposited`、`LiveEI_EndToEnd_RefundVoidAndAllowance` 均為「實機待補：E0 官方規格與測試平台條件」。列印電子發票證明聯仍是明確功能缺口，不由 E10 補做。
