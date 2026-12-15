# GS2-C-G4-4 goodshepherd20 平台 Account／DataBindingId 唯讀查核

查核區間：2026-12-15 07:56–08:04 Asia/Taipei (UTC+08:00)  
範圍：僅 goodshepherd20 D365 Account、GoodShepherd2Test Host 設定與既有平台快照。全程唯讀，未寫入測試站設定或 D365。

## 結果

未找到可證明代表音訊科技平台營運方的 goodshepherd20 Account，也未找到 Host 既有 DataBindingId。因而無法建立唯一且同一平台範圍的配對。本次沒有修改 GoodShepherd2:Onboarding:PlatformAccountId 或 Dashboard:DataBindingId，G4-4 LiveGS2 前置未交付線 A。

## D365 Account 與既有快照

以既有部署連線器的單次 goodshepherd20 SDK 租約執行唯讀 QueryExpression(account)，讀取所有頁及 accountid、name、new_product、new_tenantcode、statecode。共 6 筆，均為啟用中。完整受限讀回含查詢時間及欄值，路徑如下。

C:\ProgramData\SpeechMessage\lanes\gs2\restricted-g44-20261215\account-readback.json  
SHA-256 892AE14B76B63999B4332881DDD3FA300263F50B5037182B24F31A6300958979（D365 回讀時間 2026-12-15T00:03:57Z）

| Account | accountid | 讀回分類 |
|---|---|---|
| 聖谷行道會 | 7a9ff0fc-2609-f011-8143-00155d006608 | new_product、new_tenantcode 未設定，沒有證據可判為平台營運方 |
| 測試教會A | f58ad69e-6cdd-f111-8ccb-00155d007916 | new_product、new_tenantcode 未設定，沒有證據可判為平台營運方 |
| 測試教會B | f7eb5db0-6cdd-f111-8ccb-00155d007916 | new_product、new_tenantcode 未設定，沒有證據可判為平台營運方 |
| 測試教會C | e3718abd-6cdd-f111-8ccb-00155d007916 | new_product、new_tenantcode 未設定，沒有證據可判為平台營運方 |
| 測試G1-4小組長 | be12a8a0-b59d-44cd-af7d-919eb0da6bfb | new_product=GoodShepherd2、new_tenantcode=g201，依指示排除，不作平台帳戶 |
| 測試G3-0種子測試教會 | e4568203-3f15-45b0-962a-dc1eaadb325d | new_product=GoodShepherd2、new_tenantcode=g301，為測試教會，排除 |

唯讀查詢 new_gs2operationssnapshot 共 0 列，沒有現存平台帳戶 Lookup 可作為配對來源。上述清冊只證明本次查詢到的現有資料狀態，不代表前三個未分類 Account 可被推定為平台帳戶。

## Host 設定來源

遠端唯讀連線確認主機 D365APP01、IIS site GoodShepherd2Test，實體版本目錄為 C:\inetpub\GoodShepherd2Test\releases\20261207T174029Z-7141306b0ac84843ab1a1f8a1014390c。設定檔中沒有兩個設定名稱；IIS applicationHost.config 的 site 環境變數清單也沒有這兩個設定名稱，private profile 檔亦未提供配對。applicationHost.config SHA-256 89FEB8E7607D77026DFAA5170D21F7F3B0BE617B4EEE47D3A1C367CE19DD38DD。

- C:\inetpub\GoodShepherd2Test\releases\20261207T174029Z-7141306b0ac84843ab1a1f8a1014390c\appsettings.json SHA-256 F4F2503FD90B41B51CB90D7E11DEA0A8B8104D893908728E15ACCF6609AADCB5
- C:\inetpub\GoodShepherd2Test\releases\20261207T174029Z-7141306b0ac84843ab1a1f8a1014390c\appsettings.GS2LaneC.json SHA-256 E3566B3A06430868D71E9287DFD6C6C520A3DA027AABEA01951D407EE131DC2F
- C:\inetpub\GoodShepherd2Test\releases\20261207T174029Z-7141306b0ac84843ab1a1f8a1014390c\web.config SHA-256 7F6F9E2AAD492BF2AB66FA8F2E4DCC90F465FAF24E781C2EF2FE89AA28D23879

## 待交付

請設定 owner 提供兩項既有權威來源，讓線 C 唯讀核對後補齊同一配對：

1. goodshepherd20 中代表音訊科技平台營運方的既有 Account 識別與來源依據。
2. GoodShepherd2Test Host 上 Dashboard:DataBindingId 的既有值來源，以及它與該 Account 的平台範圍對應依據。

收到可核對來源後，線 C 只在唯一配對成立時寫入兩個核准設定並讀回，再通知線 A。未收到前不建立帳戶、不使用 g201、不寫單邊設定。