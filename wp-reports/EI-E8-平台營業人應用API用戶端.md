# EI E8 平台營業人應用 API 用戶端驗收

2026-12-02 13:11 Asia/Taipei (UTC+08:00)｜線 B。驗收程式提交 `cc9188a19ea550f78df0198f143bc96b6729bcc1`，本包起點 `386084a290c3d1e0b17d3d90064d72a45cfa628f`；整合驗收起點 `db66d276f2f2f220b40173f05aa8d4ff48171eab`。四支 API 使用部署明確設定的測試 HTTPS 端點；對外驗收尚待 E0。

| 自動驗收 | 結果 |
|---|---|
| `Signature_SortedAsciiHmacSha256Base64` | 四步驟組簽，依獨立已知答案比對 ASCII 排序、原值 UTF-8、HMAC-SHA256、Base64。通過。 |
| `Serial_ConcurrentRequests_UniqueAndMonotonic` [EiSql] | LocalDB 並行 100 筆恰為 1–100，重建 store 續從 101，應用分區獨立。重套遷移、取消未配置序號與十位數上限均驗證。通過。 |
| `Timestamp_Within10To180Seconds` | 固定時鐘核對預設 60 秒、合法上下界及超界拒絕。通過。 |
| `ResponseCodes_MappedPerSpec` | 每個代碼／不存在旗標各有理論測試資料，非已知成功不得發布查詢結論。通過。 |
| `HashSerial_Mismatch_IsUnknownAndAlerts` | 結果回未知並交共用告警。通過。 |
| `ProductionHost_RefusedOutsideProduction` | 正式主機與其大小寫、尾點形式阻擋；不送出請求。通過。 |
| `PlatformApi_NoSecretsInLogs` | 擷取診斷，合成秘密、原查詢值與回應原文均未出現。通過。 |

四支 API 的已知協定、回覆關聯、有限大小與讀取取消、HTTP 無重導及生命週期另以合成傳輸驗證。查詢介面只有部署核定的完整測試賣方範圍可以動用 AppID，錯範圍不使用序號或傳輸。SQL 序號依部署執行 `SpeechMessage.Invoicing.MofGateway/Database/010_PlatformApiSerial.sql`，多執行個體必須使用同一個 AppID 的權威序號資料庫。

## 自動閘門與審查

- Release 方案建置通過。SHA-256 `629CD45D293258AB4A701D880424C7DC0A62C8B151F545814A0839EA7D7520C7`。
- 全方案指定篩選（含 EiSql）11662 項通過、0 失敗、0 略過。SHA-256 `B53411D5160BC9AA3FDFAEC0752C31E496A5B20F25046986EE9CF249F18DD8C6`。
- E8 定向測試 49 項通過、0 失敗、0 略過。SHA-256 `9B2C6BA50623DBF772B21DA6604A20AC41C60E36EE2841341F2318709118602A`。
- 檔案說明、變更編碼、方案清單均通過。SHA-256 依序 `03DE83AB3416F3F272145E9100B9C23FAC5AB1E05CFC308E16FF9F33095D7C67`、`09476A3E665590B603367149BA6FE6D7C82D66DE678D486EC241528DC95AFDD4`、`EC329CBCFCBC9CF3D5026412FE7BFD5CD9206FCEFFB4106770345DDAAAD114E6`。
- 單模型（使用者指定 ClaudeOnly）。原 E8 實作預審與整合契約後的正式審查均無未解 Critical／High。SHA-256 依序 `23860BA0C0DD75ADCE3EC2571F83C6B14C73556DAB6442457580A558C195CF01`、`81C07245878A3D06D9590826CFD886260F1972C8E03AD1C99C28D527CD0B76F9`。

## 實機待補

| 名稱 | 所需資料或環境 |
|---|---|
| `LiveEI_MobileBarcode_TestPlatform` | 測試網址、營業人註冊、固定 IP、測試 AppID／APIKey、合成存在／不存在條碼。 |
| `LiveEI_DonateCode_TestPlatform` | 同一測試環境及測試身分、合成存在／不存在捐贈碼。 |
| `LiveEI_BanUnitType_TestPlatform` | 同一測試環境及測試身分、合成存在／不存在統編；待確認 hashSerial 金鑰與長度。 |
| `LiveEI_ReceiveRoute_TestPlatform` | 同一測試環境及測試身分、可查接收方式的合成統編；待確認 hashSerial 金鑰與長度。 |

API 1.8 明文宣告 hashSerial 為 HMAC-SHA256，印刷範例 Base64 解碼後為 20 位元組。離線驗證使用完整 32 位元組及固定時間比對。差異已登記 E0，等書面確認後以測試平台證據核對。未執行上述四項實機。
