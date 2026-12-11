# CR-A-013 G2-5 課程結構 Published 讀回

## 執行範圍與結論

2026-12-11 12:08–12:49 Asia/Taipei (UTC+08:00)｜只對 goodshepherd20 使用部署工具，以 `--phase cr-a-013` 完成 fresh export、plan、apply、verify 與 after export。核定工作樹分支 `gs2/lane-c`。不讀取或建立課程、報名、學籍業務列。

修正候選前的 fresh plan 因候選把三個 Integer 欄的應用層範圍誤當成已發布平台 min/max，依精確 metadata 比對拒絕。Published metadata 對 `new_capacity`、`new_reservedcount`、`new_feetwd` 均沒有自訂 min/max。已移除候選平台範圍值，正數容量、非負保留數與非負金額仍由正式 writer 輸入驗證；未改既有 Published schema。

Fresh plan 零操作，因此 apply 沒有新增或改寫 D365 元件。Apply、post-apply verify、after export 均成功，before／after metadata SHA-256 相同。這是結構已符合候選的 Published 讀回，不是課程功能資料端或交易驗收。

## Published 實體與 Active 鍵

| 實體 | Metadata ID | Primary ID／Name | Owner | Audit | Optimistic concurrency | Published 欄數 | Active Alternate Key |
|---|---|---|---|---|---|---:|---|
| `new_gs2courseauthority` | `b244334c-00f5-f111-8cd5-00155d007916` | `new_gs2courseauthorityid`／`new_name` | UserOwned | true | true | 44 | `new_ak_gs2courseauthority_create(new_createkey,new_tenantid)`、`new_ak_gs2courseauthority_scope(new_scopekey)` |
| `new_gs2courseenrollment` | `2146334c-00f5-f111-8cd5-00155d007916` | `new_gs2courseenrollmentid`／`new_name` | UserOwned | true | true | 56 | `new_ak_gs2courseenrollment_dedupe(new_dedupekey)` |
| `new_gs2studentauthority` | `b2c7ff52-00f5-f111-8cd5-00155d007916` | `new_gs2studentauthorityid`／`new_name` | UserOwned | true | true | 42 | `new_ak_gs2studentauthority_contact(new_studentkey)` |

四把 key 皆 Published Active。`new_ak_gs2courseauthority_create` 的伺服器 metadata 順序為 `(new_createkey,new_tenantid)`，與候選 schema 完整鍵集合相同。其他 key 欄序均如表列。

三表自訂欄位、型別、RequiredLevel、Lookup target、UserLocal／DateAndTime、Choice 整數值與繁中標籤均由 `SchemaDeploymentEngine.Verify` 和零操作 fresh plan 完整比對。課程狀態 choice 維持 `100000000=草稿`、`100000001=已上架`、`100000002=已結束`；報名狀態為 `100000000=未繳`、`100000001=已繳`、`100000002=待審核`、`100000003=已報名`、`100000004=已取消`；付款階段為 `100000000=未送出`、`100000001=結果未知`、`100000002=已確認`、`100000003=已拒絕`、`100000004=已取消`。本次未改變已發布元件。

## 操作與證據

- Fresh before export：632 實體，metadata SHA-256 `6C4D9EE9704A9F64A79B59E14A2290F905559AA378E7582128AF3C6B512FF436`。
- 修正後 CR-A-013 plan：0 操作，plan SHA-256 `46539D5AF321976D99335C880B92AFADB595C82D87A0C71A38ACE25A6C8F6656`。
- Apply：exit 0，工具回報 schema matches 且 Alternate Keys Active。
- Verify：exit 0，工具回報 schema matches 且 Alternate Keys Active。
- After export：632 實體，SHA-256 `6C4D9EE9704A9F64A79B59E14A2290F905559AA378E7582128AF3C6B512FF436`，與 before 相同。
- 整輪證據：`C:/ProgramData/SpeechMessage/evidence/gs2/CR-A-013/20261211-1208/`。原始 SDK snapshot 保存在工作樹 `d365/snapshots/goodshepherd20/` 各操作目錄。
- 兩次未執行的 apply 呼叫分別因證據複本路徑未在組織 artifacts 白名單、環境鎖用途不符而在連線前拒絕；安全例外堆疊確認鎖拒絕發生於 connector 前。改用工具原始 artifacts plan 並按 `G2-5 / CrA013Course` 建鎖後，正式 apply／verify 成功。失敗呼叫均未送出 D365 請求。
- 工具鎖已於本批完成後釋放。外部雙模型審查因供應商額度不足未完成，未標示通過。

## 尚未驗收

CR-A-013 的已發布結構與鍵已核對。正式課程 writer、同交易席次 CAS、付款未知結果查詢／原訂單重播、學生與學籍資料來源、教會權限及 LiveGS2 仍須由線 A 依本回執接續；本報告不宣稱 G2-5 功能包完成。


## 同版離線守門

2026-12-11 12:57 Asia/Taipei (UTC+08:00)｜Deployment.Tests Release/net10.0 共 4,218 通過、42 略過、0 失敗；TRX `SpeechMessage.Dynamics.Deployment.Tests/TestResults/cr-a-013-deployment-release.trx`。42 個略過是未提供實機證據的既有部署閘門，沒有計入通過。檔案說明檢查 3,347／0，`git diff --check` 通過。外部雙模型審查因供應商額度不足未完成。
