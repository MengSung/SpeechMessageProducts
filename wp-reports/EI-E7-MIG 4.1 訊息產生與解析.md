# EI E7 MIG 4.1 訊息產生、驗證與解析

2026-12-02 13:42 Asia/Taipei (UTC+08:00)｜線 B。驗收程式提交 `ed79ebba593cb191e92ee810b09cc706a6203935`，本包起點 `8a719c88c6eb306df8121ae96b7a833ea9e12b16`。依計畫指定的 MIG 4.1（本地 5340.pdf）執行離線驗收。

| 自動驗收 | 結果 |
|---|---|
| `F0401_Golden_B2CMobileBarcode`、`F0401_Golden_B2BWithBan`、`F0401_Golden_Donate`、`F0401_Golden_PaperPrint` | 第拾伍章四種交付方式均與預期 UTF-8 位元組相同。手機條碼由測試當場填入合成值。 |
| `F0401_Validate_NegativeAmount_Fails`、`F0401_Validate_ElementOrder_Fails`、`F0401_Validate_Over9999Lines_Fails` | 負彙總、錯序及超過 9999 筆均拒絕。 |
| `G0401_AllowanceTypeAlways2`、`G0401_OriginalPartyIds_EmittedWhenProvided` | 第拾捌章固定 Type 2；提供原賣方與買方識別時按規定寫入，未提供時略過選填。 |
| `F0501_F0701_G0501_E0402_Golden` | 第拾陸、拾柒、拾玖、貳拾壹章的四種輸出與樣本逐位元相同，日期保持各自語意。 |
| `ProcessResult_Parse_GoodAndFailedInfos`、`SummaryResult_Parse_Counts` | 第貳拾陸、貳拾柒章。前者解析 Result／Info 的原代碼，後者解析計數並核對恆等式；解析本身不把回覆當成業務拒絕。 |
| `E0501_Parse_AssignedRanges`、`E0504_Parse_AwardListTypes_AYZX` | 第貳拾貳、貳拾伍章。配號含起迄與營業人關聯；四種中獎清冊形狀都可讀。 |
| `Mig_NamespaceMissing_FailsClosed`、`Parser_UnknownShape_IsUnknownNotRejected` | 無配置立即拒絕；錯命名空間、錯欄、損壞 XML 與外部實體不產生業務拒絕。 |

同名且序號不同之明細完整保留，重複序號與重複清冊身份拒絕發布。解析只保留呼叫端後續核對所需欄位；來源驗證、原操作關聯與業務代碼到狀態的映射屬 E9。

## 自動閘門與審查

- Release 方案建置通過。SHA-256 `EF68BFCE45501EFC0185069E55AC95A4667573E35FAAAA537FFAB73AB126AE34`。
- 全方案指定篩選（含 EiSql）11722 項通過、0 失敗、0 略過。SHA-256 `F563A5EE090B08B3FCC057BE88DEAC0DC8EDCE35794D69D87B3F8A07198971B4`。
- 本包定向測試 27 項通過。SHA-256 `E2E5D94A366AB474714863B6FFB42F251491D2210252768004D2CCAB77D06121`。
- 檔案說明、變更編碼、方案清單均通過。SHA-256 依序 `6ED5A51D5EB3070E23488F1C3AF3BCB1A27075F3B5A8A5552E9086B7C93C0962`、`06AF75D9021C90BAC597C28B90D0832B3971433F98B660E384A20DD424BD3D98`、`EC329CBCFCBC9CF3D5026412FE7BFD5CD9206FCEFFB4106770345DDAAAD114E6`。
- 單模型（使用者指定 ClaudeOnly）。未解 Critical／High 為 0。SHA-256 `8F63C136BD55EB76453CF9627B0EBD85367D0A3D16E2415D6030759E6675A850`。

## 實機待補

待財政部提供各訊息的官方命名空間及 XSD。所有樣本均為離線合成，設定缺漏不會推測或改用預設。E7 的清冊驗收沒有 `LiveEI` 測試，傳輸與平台結果由 E9 另行驗收。
