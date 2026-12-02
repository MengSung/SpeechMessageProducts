# EI E9 直連介面與合成傳輸驗收

2026-12-02 15:09 Asia/Taipei (UTC+08:00)｜線 B。驗收程式提交 `c082ca0f19269e30f5d77c679576ad5c4feb427d`，整合驗收基準 `dcc71d40141a98dedad0a452a1beeb3d6e501405`。

| 自動驗收 | 結果 |
|---|---|
| `MofDirect_ProcessResultSuccess_Issued` | 合成回執的來源、賣方、訊息種類與關聯相符時，回傳已驗證受理及原 F0401 開立材料，只提交一次。 |
| `MofDirect_ProcessResultKnownError_NeedsFix` | 只有來源與原提交皆相符的已知拒絕碼映射為拒絕，交由核心分類為 NeedsFix。未知碼、來源未驗證、錯賣方、回執錯關聯或錯訊息類型保持 Unknown。 |
| `MofDirect_NoResult_Unknown` | 缺回執或格式不符保持 Unknown，且釋放已接收串流。 |
| `MofDirect_NotAuthoritative_NeverAutoResends` | 通道能力為不可權威查詢，查詢回傳 Unknown 且不使用傳輸。E3 的 UnknownResolver 只在有權威查詢能力時查詢，而且必須先取得已驗證原操作的查無證據及 SQL 重送保留才可再送。 |
| `MofDirect_TenantSeller_Refused` | 租戶與正式環境的設定均在呼叫傳輸前拒絕。 |
| `MofDirect_FakeTransport_DrainOnShutdown` | 在途合成傳輸遇呼叫端停止後結束，傳輸等待與接收串流計數回到零。 |
| `MofDirect_OutboundDocumentMismatch_RefusedBeforeTransport` | 候選的發票 ID 或通道訂單錯置時，在送件前拒絕。 |
| `MofDirect_CancelThenReissue_PreservesOriginalAndReportsPartialResult` | F0701 成功後以原發票號碼、日期與隨機碼重開。F0401 拒絕或缺回執時，整組結果維持 Unknown。 |

## 自動閘門與審查

- Release 方案建置通過。SHA-256 `91516A8396BC7F4412D573E83A8AE8BE17D64FDEB84D3BBEB871CB5EE1B6B03C`。
- 全方案指定篩選（含 EiSql）11764 項通過、0 失敗、0 略過。SHA-256 `947F35DFD5ECFE83E3B6839A9A2F5BFD2FD642AE9227F7D110550570B9B22291`。
- 本包定向測試 18 項通過。SHA-256 `90568748240B446650B2CF27285EEC58413DC8F995EADCF5DCC42601E9F313B5`。
- 檔案說明、變更編碼、方案清單均通過。SHA-256 依序 `02095B017CDEBD01051FE17AAF69A777C6811CE9992867D0A07BC573A7B643DA`、`196D10F0A13ABAEB005AC1721B5D4AA228FC660F691BFC41A9356075D91328EB`、`EC329CBCFCBC9CF3D5026412FE7BFD5CD9206FCEFFB4106770345DDAAAD114E6`。
- 單模型（使用者指定 ClaudeOnly）。未解 Critical／High 為 0。SHA-256 `722AEF2C5690FF65213F15F4995110C61B06F6969A8E67E13D306D7595260630`。

## 實機待補

E0 尚待官方直連介面、測試網址、測試 IP 開通與憑證。本包依 01 結案為「完成（縮減）」。程式僅有內部傳輸介面與測試替身，合成代碼不是正式代碼表。

| 測試 | 結果 |
|---|---|
| `LiveEI_F0401_TestPlatform_Deposited` | 實機待補：待規格 |
| `LiveEI_F0501_VoidIssued_TestPlatform` | 實機待補：待規格 |
| `LiveEI_F0701_CancelThenReissue_TestPlatform` | 實機待補：待規格 |
| `LiveEI_G0401_Allowance_TestPlatform` | 實機待補：待規格 |
| `LiveEI_G0501_VoidAllowance_TestPlatform` | 實機待補：待規格 |
| `LiveEI_DeliberateError_KnownCodeIsNeedsFix` | 實機待補：待規格 |
| `LiveEI_E0501_Download_Parsed` | 實機待補：待規格 |
| `LiveEI_E0504_Download_Parsed` | 實機待補：待規格 |
