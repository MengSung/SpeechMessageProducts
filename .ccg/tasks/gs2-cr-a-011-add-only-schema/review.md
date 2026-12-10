# 本機審查記錄

## 2026-12-10 18:14 Asia/Taipei (UTC+08:00)

- 第一輪 CLI plan 因完整組織快照含無 option-set 子樹的 Boolean 系統欄位，在 `SchemaMetadata.ProjectField` 拋出 `InvalidDataException`。投影已改成不完整的無關 Boolean 欄保留型別但不虛構 options；CR-A-011 欄位的 exact type/options 仍由 scope 與 planner 比對。
- Release 定向測試 `G3BookingChangeOrder` 通過 9／9。包含 scope extra entity/field/type/key rejection、型別 builder 正向案例與只允許 goodshepherd20 的 CLI route。
- CLI 對當輪 goodshepherd20 重新連線及重算 plan 成功。47 operations、0 pending keys、organization ID `ec4d281b-bbe7-f111-8cce-00155d007916`；plan SHA-256 `AA7C00BE85F987D0F754E27326206BBD8BAB5A4E37E40709301A6BF8DF4C9E20`、schema hash `6592D724E5A481535ECA8062391504C469C9710C42FBD0D3544E9F32CB423308`、metadata fingerprint `253DCEB9CB6D8DB84B5E43AC05846825A37C147EA365A1ED0FE4ACCB4B1148A3`。
- 產品資料端契約需要線 A 同步確認 `new_originalrequestid` GUID 的 canonical string wire conversion 與 `new_needsapproval` Boolean value mapping。已列協作通知，尚未收到修正 SHA。
- apply 尚未執行。需先完成全套離線守門，並由本線按 02 §5.1 取得結構批次環境鎖，再 fresh export/replan 後執行。F12/LiveGS2 與 D365 Published after-read 尚未驗證。
- 外部雙模型審查因使用者先前指示暫停，未完成，未標示為通過。

2026-12-10 19:56 Asia/Taipei (UTC+08:00)｜CR-A-011 G3-2 部署結果

19:39:48 至 19:44:38 持有 `test-env-d365.lock`，用途為 `CrA011VenueBooking`，45 分鐘上限，結束已釋放。Fresh export metadata.json SHA-256 為 `7EAA1092E5DDB1A6FCEF81048773BEFC5F2EEF84FA353C92066CC38C5FEA6C1B`。受限 `cr-a-011` plan 綁定 goodshepherd20 組織 ID `ec4d281b-bbe7-f111-8cce-00155d007916`，schema hash `82A7C2136D74186F9B40CF95DF6D8C497D09E46C621E90AADB966FB268CB6C73`，metadata fingerprint `253DCEB9CB6D8DB84B5E43AC05846825A37C147EA365A1ED0FE4ACCB4B1148A3`。計畫 47 項、0 pending keys，操作集合與核對過的候選一致，plan SHA-256 `C0045FC729F2D5022F7B094CC0781BEE88D341E3F38D24F708A23AA65464C607`。

Apply exit 1，診斷為 `System.IO.FileNotFoundException`，安全事件位置 `SafeFileHandle.CreateFile`，IncidentId `13e2288999274dd58c857bf0b333584e`。未重試 apply。其後 CR-A-011 verify exit 1。只讀 after export 的完整 metadata.json SHA-256 與 before 相同。前後均為 625 實體、25,226 個投影欄位，實體名稱集合相同，`new_venueintent` 不存在，new_venue／new_venuebooking／new_venueslotlock 的欄位數及 Active 鍵維持原值。鎖外另作 CR-A-011 只讀 plan，仍為 47 項、0 pending keys、相同操作集合，plan SHA-256 `AD948B3EEABD49A24CA25EBE60E4E5DED66BD3DE5D194B45F8E223F5E2763D70`。本次讀回確認沒有結構變更。FileNotFoundException 的檔案路徑未由安全診斷保留，部署工具根因待查。

證據目錄 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cr-a-011-rollout-20261210-193947/`，含鎖 owner、起訖時間、before／after metadata、plan、apply／verify／export logs、incident 及 Release TRX。Deployment.Tests 完整串行 Release 回歸 4,246／4,246 通過、0 失敗、0 略過，TRX SHA-256 `32EEB09C8E02BC000AACC9C212A7AE5C3F88782465DC90DD01DBDA805D03A47F`。CR-A-011 專項 11／11 通過，檔案說明 3,329／3,329 通過。外部雙模型審查因供應商額度不足未完成。
