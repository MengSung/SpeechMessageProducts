# CR-A-012 G3-4 部分套用與失敗對帳

2026-12-11 04:19–04:35 Asia/Taipei (UTC+08:00)

## 套用前證據

- 持有 `test-env-d365.lock`，owner 為 `lane=C wp=G3-4 purpose=CrA012Leave`，結束已釋放。鎖 owner、起訖時間與釋放狀態見 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cr-a-012-rollout-20261211-0419/lock-owner.txt`。
- goodshepherd20 組織 ID 為 `ec4d281b-bbe7-f111-8cce-00155d007916`。套用前 metadata 為 625 個實體，SHA-256 `B3B676CD13B708A69C8567E4382668320B6E8152905470880208CE7C8AA187BC`。
- fresh plan 的內部 SHA-256 為 `373B2F3396B39641EC34D2D5ECADA68336F3DEA3842CA8F312548F58CDB3C01E`，計畫檔 SHA-256 `26A7A53DAA957A1D0252E47D94FB20201135193C93D2D8D3BD1FB6F06D4B97F0`。93 項均為 Create／Include，0 個待建索引鍵。候選只新增 `new_blockeddate` 的鍵欄、`new_leaverequest` 欄位及三張新 UserOwned 表。

## Apply 與讀回

- Apply於 2026-12-11 04:24 執行，exit 1。工具輸出三個 Dataverse fault code，`0x80040203`、`0x80040203`、`0x80040216`。IncidentId `c369ae73c9ad4a608ef9ead1998278f2` 的安全日誌只記錄 `System.ServiceModel.FaultException` 與 ServiceChannel 位置，沒有原始 fault 內容或具體 SDK request。
- 依 02 §7.2 先執行只讀 verify，exit 1，表示結構仍有差異。之後 fresh export 回 0，metadata SHA-256 為 `BB101A9BE9970EA811289C8725B051B63C53A0E1F391723B289D3B42938F66CD`，實體數由 625 增至 628。
- 套用後快照讀回三張新實體 `new_leavef9receipt`、`new_leaveoutbox`、`new_leaveattachment`，皆為 UserOwned、Audit=true、樂觀並行=true。`new_blockeddate.new_blockeddatekey` 與 `new_leaverequest.new_startdate`、`new_leaverequest.new_enddate` 也已新增。新實體目前只有系統建立的主名稱欄，這三表及 `new_blockeddate` 均沒有 Active key。沒有建立業務資料列。
- 依套用後新快照重產的唯讀 plan 為 78 項 Create／Include、0 個待建索引鍵，內部 SHA-256 `8C4253C50FD315402CDD0EB51A8D4EEFA9FE549F9809EA50C8AEE297E2C73E8B`，計畫檔 SHA-256 `59A08CD04037FC7DBECEBDC8410FFA0C1D87C24D01A8F24841C0CE13F5EED559`。已成功項目保留，沒有重試 Apply 或刪除元件。
- 目前差異顯示 `new_blockeddate.new_blockeddatekey`、`new_leaverequest.new_startdate` 與 `new_leaverequest.new_enddate` 已建立。計畫次序的下一個 CreateAttribute 是 `new_leaverequest.new_businessversion`，但安全日誌未記錄 request stage；將失敗定位到此操作仍屬依剩餘差異作出的推論，根因尚未確認。

完整命令輸出、鎖紀錄與對帳材料位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/cr-a-012-rollout-20261211-0419/`；Apply 寫前 metadata 與 UI metadata baseline 位於該次部署 operation directory。所有完整匯出與計畫仍在線 C 工作樹 `d365/snapshots/goodshepherd20/` 與 `artifacts/d365/goodshepherd20/`。本回合沒有完成 LiveGS2，沒有標記 CR-A-012 已套用或 G3-4 已接 D365。

下一步以離線故障注入精確重現及定位此 Dataverse fault，修正後重跑受影響測試並確認回復路徑。符合 02 §7.2 條件前不再次 Apply；其餘不依賴此故障的工作繼續推進。外部雙模型審查因供應商額度不足未完成，沒有標記為通過。


2026-12-11 06:08 Asia/Taipei (UTC+08:00)｜CR-A-012 BigInt 失敗原因修正候選：Microsoft D365 Customer Engagement on-premises 9.1 AttributeMetadata 文件標示 BigInt 僅供內部使用；部分 apply 後剩餘 plan 第一個 CreateAttribute 為 new_leaverequest.new_businessversion，和 apply faults 順序一致。原安全事件未保留 request 詳細內容，故將 BigInt 根因標為高可信推論而非原 fault 直接證明。把尚未建立的 new_businessversion 與 new_requestversion 改為 String(19)，以正 Int64 固定 19 位十進位補零格式保存；不改既有欄位及已完成部分。CR-A-016 不併入 CR-A-012。新 schema hash／fresh plan 尚待定向測試及下一輪驗證。


2026-12-11 06:08 Asia/Taipei (UTC+08:00)｜離線故障診斷及只新增欄型修正：93項原計畫排序顯示，Create new_blockeddatekey、new_leaverequest.new_startdate/new_enddate 成功後，第一個未完成 CreateAttribute 為 new_leaverequest.new_businessversion BigInt。after export 讀回前三欄已存在，BigInt 欄及其後計畫尚未建立。Microsoft Learn 的 D365 Customer Engagement on-premises 9.1 AttributeMetadata 文件將 BigIntAttributeMetadata 標記為 internal use only；原安全 fault log 未保存 request detail，故以已部署順序及官方限制將 BigInt 判為高度可信根因推論，並保留「非原始 fault 直接證明」界線。CR-A-012 專用 schema 已把尚未部署之 new_businessversion 與 new_requestversion 改成 String(19)，表達層為正 Int64 固定 19 位補零十進位，RowVersion CAS 分離不變；未改已成功項。離線相容測試 2／2 通過，含 BigInt 候選被 CR-A-012 scope gate 拒絕。後續以變更後 schema fresh plan 重驗只新增後，才依 02 §7.2 續 apply。

## 2026-12-11 06:25–06:35 第二次只新增套用與讀回更正

- 06:25 由線 C 延用 D365 鎖標記開始本次 CR-A-012 接續；corrected fresh plan 建立於 06:27，plan 檔 SHA-256 `C425DC876C6729ACF6899495B421231FC86163A432FA18ED806939D7D5C3235B`。此 plan 已把兩個版次候選改為 String(19)，未更動 04:19 已成功新增的元件。
- 06:33 執行該 corrected plan，exit 1，IncidentId `79b53fa6dc43434bbfd6c3ce3d33e0bc`。隨後只讀 verify exit 1，IncidentId `9ae83d94c89b43bbb701420e9d8b3c56`。安全診斷未保留原 FaultException 內容與具體 request，沒有以錯誤碼推定已完成項，也沒有原樣重試。
- 06:35 fresh after export 成功，metadata 有 628 個實體，SHA-256 `B6D5CE4591190A3581B27E5E81C79DE0CAD3998749EE36EA6B8E6A6EA321E10A`。讀回 `new_leaverequest.new_businessversion` 與 `new_leavef9receipt.new_requestversion` 均為必填 String(19)；`new_leavef9receipt`、`new_leaveoutbox` 先前序列的欄位也已讀回。`new_leaveattachment` 仍僅有系統主鍵與 `new_name`，沒有自訂欄或 Active key。
- corrected plan 第 16 個 CreateAttribute 是 `new_leaveattachment.new_attachmentid`，候選原型別為 UniqueIdentifier；此欄及其後附件欄位未出現在 after metadata。依操作順序與讀回差異，將 UniqueIdentifier CreateAttribute 視為高度可信失敗邊界推論，原始 fault 內容仍未知，不能記為直接證明。保留所有已新增元件，不刪除、不重播舊 plan。
- 本次已將未部署的 `new_attachmentid` 改為必填 String(36)，值契約為 canonical GUID 字串；同樣檢查並修正 CR-A-011 原操作識別與版次候選、G2 snapshot version、CR-A-015 世代／fence 候選，避免後續 fresh plan 再送已知失敗欄型。所有相關 D365 欄位目前均未在最新 after metadata 讀回，尚未套用新候選。
- 影響範圍離線驗證：相關定向 60／60；Deployment.Tests Release 4,193 通過、42 略過、0 失敗；全方案 Release 建置 0 警告、0 錯誤；檔案說明 3,338／0。完整測試與 TRX 位於 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/schema-type-compatibility-20261211-071859/`，全方案建置記錄位於 `.../schema-type-compatibility-20261211-072237/`。上述略過項未計為通過。
- 下一步依目標順序 fresh export／plan／apply／verify／讀回 CR-A-011，再以新的 after metadata 及最終 schema 重新規劃 CR-A-012；任何舊 plan 都不再使用。外部雙模型審查因供應商額度不足未完成，未標記通過。
補充測試證據：Deployment.Tests TRX SHA-256 `7A318CEC481AE34C5FE0F4C7659A54096111ADE1AA2804C8AED2B4CF900D7319`；測試日誌 SHA-256 `88D970D82A5A7D91822D013FC2AFBDBB9C4A8D506CB854E8E494AD3EEE4AE5FB`。全方案 Release 建置日誌 SHA-256 `A9EF50B851EA060EF62BD0A1F21CDD24A57E481FB8F7782D344B63D74E43C1CB`。
2026-12-11 08:21 Asia/Taipei (UTC+08:00)｜單張變更單診斷結論：06:33 corrected apply IncidentId `79b53fa6dc43434bbfd6c3ce3d33e0bc` 的原始 FaultException 與具體 SDK request 未保留。06:35 after export 證實兩個版次欄已發布為 String(19)，`new_leaveattachment.new_attachmentid` 尚未建立；依計畫次序可定位下一個未完成 CreateAttribute 為原 UniqueIdentifier 候選，但不能把此推論當原始 fault 證明。`G3LeaveVersionCompatibilityTests` 2／2 及 Deployment.Tests Release 4,193 通過、42 略過、0 失敗，驗證 String(19)／canonical String(36) builder 與拒絕舊 BigInt／UniqueIdentifier scope；未重現原 Dataverse fault。於失敗後兩小時內結束診斷，停止 CR-A-012 後續 apply；保留所有成功新增元件，不刪除、不重播舊 plan。復辦條件為取得原 fault／request 證據或同錯離線重現及可驗證回復路徑，再重新 export／plan。本單停止不構成線 C 全面停寫，轉續 CR-A-013。
