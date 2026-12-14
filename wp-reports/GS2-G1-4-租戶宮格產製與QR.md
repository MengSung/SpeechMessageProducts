# GS2-G1-4　租戶宮格產製與 QR（線 B）

2026-12-05 15:43 Asia/Taipei (UTC+08:00)｜已核對 GS2-C-CX007-AUTHORITY-001。權威鎖在 LENOVO-LEGION 的 C:/ProgramData/SpeechMessage/locks，D365APP01 同名目錄為另一套。沿用原集區、APPDATA 指標及受限 ACL 的部署方式仍待線 C。站內入口須和工作站持三鎖的同一輪作業綁定；目前保持關閉，F4 核定及同站 SQL 寫入驗證仍待補。證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-authority-20261205-1537/lock-authority.json，SHA-256 3893D31524D279F1D16475E81BA3E2D7D1777B92890FF6C1D2ADBBEEB08C8709。

- 狀態：進行中
- 開始：2026-12-04 01:39 Asia/Taipei (UTC+08:00)。完成時間待實機及審查。
- 本包起點 → 本次驗證：`89eb8c9870c5315c03e36ce6ac8feb8425f2df2a` → `589327a1ee875e97177d7d2bed3582a34d9d375d`。
- 時間盒：3 天，執行中。首日共用介面已於 `5f4b5c522` 合併。

## 驗收條件

| 測試 | 預期 | 結果 |
|---|---|---|
| `MenuBuild_Rerun_NoDuplicate` | 重跑不重複建立，實際宮格數與帳上相符 | 離線建置批次、工作階段通過。實際 LINE 數量待 T01 |
| `MenuBudget_Exceeded_FailClosed` | 預算不足即拒絕建整組 | Core 雙目標通過。正式 Channel 的容量初始化待補 |
| `Alias_ConflictWithOtherTenant_FailClosed` | 他教會占用 alias 時停止 | Core 雙目標通過 |
| `MenuSwap_UsersAlwaysHaveMenu` | 先建、後切、確認後才清理，失敗時保留舊版 | Core 雙目標通過。舊版引用實機確認待補 |
| `MenuBuild_ThreeChurches_RespectsHourlyLimit` | 以假時鐘驗證三教會每小時建立不超過上限 | Web 通過 |
| `MenuSet_DuplicateRoleInCandidate_FailsBeforePublish` | 候選有重複角色時拒絕發布 | Core 雙目標通過 |

上表以 2026-12-05 03:01 Asia/Taipei (UTC+08:00) 核對 `589327a1e` 的全方案 TRX。Core 固定案例在 net10.0 與 net48 各有通過回執。

## 閘門

- 2026-12-05 06:59 Asia/Taipei (UTC+08:00)｜換版在每批 LINE 寫入前重讀個人連結。仍指向原版才列入寫入，已指向新版會跳過，異宮格或解除連結時停止該批並保留原版。四個合成回歸案例及 Web Release 離線 954/954 通過。供應商寫入前後以讀回驗證，批次 API 沒有條件更新。日誌 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-swap-fresh-link-20261205-065658/web-release.log`，SHA-256 `A0D96667FC2FE45708F304A0E8881FDF59022B5CA264073302FC0C183060E297`。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 06:01 Asia/Taipei (UTC+08:00)｜隔離候選工作樹後，以 `f6d4d2ed9` 同批 Release 產物重跑全方案，32 組共 12,782 項通過、零失敗。匯出鎖定、LINE CLI 與 F5 架構掃描皆通過。回執為下述證據目錄的 `recheck.log`。

- 2026-12-05 05:49 Asia/Taipei (UTC+08:00)｜`f6d4d2ed9` 全方案 Release 離線首跑 32 組共 12,780 通過、2 失敗。13:16 匯出鎖定案例通過。舊版 LINE CLI 單項及同專案複驗通過。F5 架構掃描在移出兩份巢狀候選工作樹後定向 5/5。T01 與 C-036 生命週期定向 22/22。證據目錄 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-f6d4d2ed9-20261205-053648`。

- 2026-12-05 03:01 Asia/Taipei (UTC+08:00)｜線 B 同步線 A 的 G1-1 整合版 6eaa4edb1。候選 589327a1e 的 Release 建置零錯誤、68 警告，32 組離線共 12,699 通過、零失敗，Web 853/853。G1-4 六項指定離線案例及 13:16 匯出鎖定案例皆通過。
- 2026-12-05 03:47 Asia/Taipei (UTC+08:00)｜`559b094f0` 全方案 Release 離線 32 組共 12,723 項通過、零失敗，exit 0。13:16 的 Windows 匯出鎖定案例定向與全方案均通過。日誌 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-559b094f0-20261205-033244/release.log`，SHA-256 `404B2E841A2240FE8A09F8FD7AABC93924E03B7E3A7C370C2A598D2AC49C080F`。

- `6e876cb8a` 全方案 Release 離線共 32 份 TRX，12,310 項通過、2 項失敗。排程生命週期於開啟 LocalDB 觀察連線時逾時，舊版 LINE CLI 於首次轉檔返回 1。兩項各自重跑均通過。13:16 的 Windows 匯出鎖定案例通過，Web 736/736。
- 已同步線 C 的整合提交 `85ebdedad`。2026-12-05 00:36 Asia/Taipei (UTC+08:00)，`10a05c229` Release 建置完成，68 個警告、零錯誤。全方案以相同離線篩選逐專案複驗，32 份 TRX 共 12,446 項通過、零失敗。前述三個曾失敗的案例都通過。
- 文件說明 2,636 檔、文字編碼 115 檔及進度頁 28 項均通過。兩張進度頁無資料警告，方案清單可讀。
- 2026-12-05 00:46 Asia/Taipei (UTC+08:00) 單人 Contact 與教會選擇接入 Host，Web Release 離線 744/744。合成 SDK 證實異教會、Channel 改派或停用後仍有其他有效綁定均在借 LINE 租約前拒絕，切換逾時後租約歸還。
- 2026-12-05 00:53 Asia/Taipei (UTC+08:00) 單人切換讀取 C-012 活動原作業及張數，與 D365 整組已就緒版本相符才借用 LINE 租約。LocalDB 與合成 SDK 的 Web Release 離線複驗 750/750。F8 角色與正式 LINE 轉接待補。
- 2026-12-05 01:01 Asia/Taipei (UTC+08:00) 與線 C 的 G1-8 整合版 `f4003feab` 同步。LINE SDK 的 404 在建立、換版及清理讀回可明確判定缺席，其他錯誤維持原有處理。Web Release 離線 756/756。
- 2026-12-05 01:10 Asia/Taipei (UTC+08:00)，`dcd178c49` 全方案逐專案離線 12,519 項通過、零失敗。此輪程式版本在 SDK 404 修正之前，修正後另有 Web 756/756。
- 2026-12-05 01:27 Asia/Taipei (UTC+08:00)，線 B 同步線 C 的 G2-0 整合版 `db72f4027` 後，`f6e6640c7` 的 Release 建置零錯誤、68 警告，全方案逐專案離線 12,574 項通過、零失敗。
- 2026-12-05 01:39 Asia/Taipei (UTC+08:00)，C-012 初始化接上完整 D365 教會宮格、同 Channel 的 LINE 租約與平台 SQL 對帳。合成 SDK 及真實 LocalDB 證實異組織、異 Channel、無歸屬、未就緒、重複版本和錯指別名均不能建帳。合格盤點只建一次，重跑保存原帳。Web Release 離線 770/770。
- 2026-12-05 01:46 Asia/Taipei (UTC+08:00)，T01 前後基線可比較 D365 宮格列、LINE 宮格與別名、預設宮格及 C-012 活動作業。已離線驗證同張數替換、異作業、換版中與清理中可被辨識。Web Release 離線 772/772。
- 2026-12-05 01:59 Asia/Taipei (UTC+08:00)，T01 單張宮格權限探測在建立前保存意圖與基線，只清理當次建立且讀回吻合的宮格。5 項合成案例涵蓋成功、建立回覆逾時、他人既有 ID、缺刪除額度及基線漂移。Web Release 離線 777/777，未執行供應商寫入。測試站須先完成 Host 正式租約、C-012 初始化與實機入口接線。
- 2026-12-05 02:10 Asia/Taipei (UTC+08:00)｜全方案 Release 建置 67 警告、零錯誤。離線首輪 12,535 通過、60 失敗，60 項皆缺本機電子發票測試庫設定。補正兩組為 118/118 與 99/99，32 組各採有效回執合計 12,595 通過、零失敗。13:16 失敗的 Windows 匯出鎖定案例在本輪通過。
- 外部雙模型審查因供應商額度不足未完成。外部安全審查與交付驗收待補。
- 2026-12-05 02:16 Asia/Taipei (UTC+08:00)｜單張探測接入 D365、LINE 及 C-012 前後對帳。異組織及同 GUID 異 Messaging 鍵在 SDK 呼叫前拒絕，清理後既有宮格、預設、alias 及活動帳維持原基線。真 LocalDB 與合成 SDK 定向 31/31。LiveGS2 仍待正式 Host 轉接及實機窗口。

## 實機與讀回

測試僅使用 `goodshepherd20`。線 C 的 GS2-C-G1-0B-READBACK-001／002／003 已確認 `new_ak_menuset` 的 `new_channelid`、`new_menurole`、`new_templateversion`、`new_tenantid` 為 Active 替代鍵，六態建立中、已就緒、換版中、待清理、已清理、失敗與 Host 解析一致。線 B 只做唯讀複驗，驗證 1/1。測試站現行 G1-0a 版的 `/health/ready` 回 200。

| 證據路徑 | SHA-256 |
|---|---|
| 線 C 交接文件 `wp-reports/GS2-G1-0b-goodshepherd20-讀回交接.md` | `978EF8411999634D5BF3DB191A46D173EFDB673589A8AD64160677EC42633451` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-handoff-20261205-001105/release.log` | `3BAE477A7CCF9EAA232690C489F744E214ED6C17D9E53CB7DD4D09D84A7482A9` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-g1-0b-20261205-002300/release.log` | `03EEC590FCF3C4CB068E2561DA9A6A46C76A247CBB5FC7F4C87A6544D7FB0CB0` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-switch-member-20261205-004548/web-release.log` | `5F99DE97ECB143FF74414753E66528B54B95AB28090052F6C39C64142911F118` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-switch-version-20261205-005255/web-release.log` | `656A3BCEBCBDA1A1D8C4AB3B2ED602DAA1EEEF4D7655F6B1C3518AC0DD656ADC` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-sdk-404-20261205-010037/web-release.log` | `3D46D7B611ADCAAFD13ABB4C6420224586F7320152AA79660BC0C2E6398BDB0E` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-g1-8-20261205-005710/release.log` | `DDADEBECC312BD81F376A42A9C53B6C01982746264957A70646184A2C3355E14` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-g2-0-20261205-011257/release.log` | `0B51154CB14B1654BCAA4E7D5A6B414DFC41D519B4C1A0AF284A2DE61460BECB` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-capacity-initialize-20261205-013827/web-release.log` | `446492F3584CB0730EB6A806231670ACC4F386E0A403D05314304EDED91F7184` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-baseline-20261205-014557/web-release.log` | `9604F017BA2E6E88427A0D3478DF32BE6C10196581612C7C12467B4151343170` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-probe-20261205-015425/probe-release.log` | `18225FD83EDDC67E8DADAACE0D1706E3FF6016DDC8FD41B3B3073794AD06A4C7` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-probe-20261205-015425/web-release.log` | `75F03A2E4D516F801038126F17386B1CB6CB93125607C89790852185FC1C419C` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-probe-20261205-015425/solution-build.log` | `D3A25B9029ED8D59CD18A60AEEC6A35AC890E20986E7263F233BAE26FA0F784D` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-probe-20261205-015425/solution-release.log` | `E37E2A639C6E817CBB42B5AA451C12275EDAB27172C1E44D5F31786761DF9955` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-probe-20261205-015425/invoice-configured-release.log` | `7E1824143F3DD3F2018528F326C7BBB2FCCDAD0D7BE88A580630B29E1009DEEF` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-authority-20261205-021335/authority.log` | `33DD9E96CE9DA73155EF754E79FF78B4805C4FFAFEDF889FC22A46067BA3F09C` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-authority-20261205-021335/web-release.log` | `5E4EE96B401742FD1C2B31D42550A45985706E3E6EF4605640B1F6AACD318FA6` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-locks-20261205-022033/focused.log` | `49577EA9572BEBBAC8C97DA46D161D685C3FFBDC8D0F7D21BD1AF7959541671F` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-locks-20261205-022033/web-release.log` | `BA047E3FB2A182D2BC963FB43599FB995D111C84BEC82903B17BA0FCFC1F9C41` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-lifecycle-20261205-022711/focused.log` | `42BF0FD701AF051CD9D5F16D741A9F323B23278637AF9ABF4EA98C618D6CD0D1` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-lifecycle-20261205-022711/web-release.log` | `A76277EE2FF3AC4AE3E57ACD354718CAEBC18C09B68344E0C6463D6352D4D3F7` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-c012-recheck-20261205-023320/focused.log` | `F4E6F11CA5E91B379BDA53746290EA2C6354B57C3D5C168558C484D9ECB8B325` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-c012-recheck-20261205-023320/web-release.log` | `FF33C4516DEC0D38820CAF4546E94D0B4F860AF773C150C218B0FA0E1085E48A` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-c012-install-20261205-024057/web-release.log` | `EE83B04C9F291B5C52A83B024578FDC6355F4C90B9DE64F035DEB6257799C8CF` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-g1-1-20261205-024809/solution-build.log` | `DCEAAED1489A90BDC38B3346FED52662D735A2C787D967BBEA6E9D25354C6788` |
| `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-g1-1-20261205-024809/solution-release.log` | `1BC4592AC0F74A6DFA0C092FF08998577B4E85D3DDE2699C2209F558D0E29AC3` |

## 實機待補

- 2026-12-05 05:41 Asia/Taipei (UTC+08:00)｜重新核對線 C 交接文件 SHA-256 與 READBACK-001 一致，READBACK-002／003 已另驗已發布六態。Host 讀取已發布 metadata，要求四欄鍵 Active，並依六個繁中狀態建立值映射。測試範圍限 `goodshepherd20`。唯讀交接已齊，GS2-C-PHASE9-ENV-001 的 D365 停寫仍有效。下一步依 GS2-B-F3-RICHMENU-001、GS2-B-F3-RICHMENU-BATCH-002 和 CR-B-002 的權威核定接正式轉接，整合部署後以盤點初始化 C-012，停寫放行後持 D365、SQL、LINE 三鎖執行 T01 建立、換版及清理。

- 2026-12-05 03:40 Asia/Taipei (UTC+08:00)｜複核線 C 的 READBACK-001／002／003。交接文件雜湊符合通知。`new_ak_menuset` 由 `new_channelid`、`new_menurole`、`new_templateversion`、`new_tenantid` 組成，索引為 Active。已發布的六態與 `D365MenuSetStore` 一致。測試範圍限 `goodshepherd20`。GS2-C-PHASE9-ENV-001 仍停寫，待正式 F3 與 F8 權威及歷史 LINE 引用處理核定後接線，整合部署、C-012 測試站初始化及 T01 待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 02:45 Asia/Taipei (UTC+08:00)｜C-012 首次初始化在 D365 與 LINE 盤點一致後，交易安裝五張容量表及版本標記。並行安裝只完成一次，重跑保留原帳，部分結構拒絕。Web Release 離線 793/793。 測試站以專用 `GoodShepherd2Platform` 及具佈建權限的測試部署身分，在持鎖完成盤點後執行。若既有表缺版本標記或有部分結構，保留現況並查證其部署來源。LiveGS2 仍待正式 Host。

- 2026-12-05 02:36 Asia/Taipei (UTC+08:00)｜C-012 初始化重跑會按教會、作業與張數核對已存在的容量帳。同張數但作業 ID 不符時拒絕並保留原帳。定向 Release 38/38，Web Release 離線 791/791。 測試站初始化待正式 Host 轉接及權威共用宮格清單。

- 2026-12-05 02:30 Asia/Taipei (UTC+08:00)｜T01 整組讀回可驗證建立、原鍵重送、換版及精確清理。延期、重送漂移、路由錯配與清理基線不符均無法通過。定向 Release 39/39，Web Release 離線 790/790。正式 Host 的測試教會準備及受控實機執行待接。

- 2026-12-05 02:23 Asia/Taipei (UTC+08:00)｜兩項 T01 實機案例的持鎖前置已完成本機驗證。依 D365、SQL、LINE 順序核對線 B G1-4 的鎖。第三把缺失或無效時歸還前兩把。定向 Release 26/26，Web Release 離線 784/784。待接正式 Host，現場操作尚未執行。

- 線 B 接正式 F3 短期 LINE 租約、指定舊宮格引用解除及單人角色讀回。GS2-B-F3-RICHMENU-001、GS2-B-F3-RICHMENU-BATCH-002 待核定。首次缺 Logo 依 GS2-B-G1-4-INITIAL-BRAND-001 處理。
- 2026-12-05 01:06 Asia/Taipei (UTC+08:00)，線 C 以既有 `goodshepherd20` 匯出確認 F8 指派只有 Contact 與 role 查閱。小組及牧養節點的帶領人查閱缺少 F8 關聯。已登 `CR-B-002`，由線 C 評估只新增的好牧人關聯及穩定角色代碼，再依停寫狀態安排。
- 2026-12-05 01:33 Asia/Taipei (UTC+08:00)，線 C 確認 `list.new_pastoralnodeid` 可經牧養節點核對教會，已提 GS2-C-CR-B002-SCOPE-001 核定授權關聯與角色代碼。
- 整合版可用後，持部署鎖乾跑及部署，確認就緒與 SHA。持平台 SQL 鎖，以完整 LINE 和 D365 盤點初始化 C-012。GS2-C-PHASE9-ENV-001 解除 D365 停寫後才執行 T01 的建立、換版及清理。在適用鎖內驗證 `MenuLimit_Probe_T01`、`MenuBuild_OneTestChurch_T01_Readback`。手機項目留在 M2。實機排程依放行時間。

## 決策與資源基線

- C-003 的圖稿核定採 019 設計一的七張模板、設計二的 M0。01B 內 010 外層六張範例與兩個 Logo 被重複計數，按實際數量校正。C-004、C-011、C-012、C-020 見線 B 決策紀錄。
- 合成 SDK 驗證同 GUID 異 Messaging 鍵拒絕、D365 租約先歸還、LINE 清理工作重複關閉只歸還一次。T01 的宮格、alias、容量帳及 D365 筆數須於清理後回到現場基線，實際計數待執行。

2026-12-05 07:30 Asia/Taipei (UTC+08:00)｜原 13:16 匯出鎖定案例以 Release 定向重跑 1/1。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-wip-20261205-072714/export-lock.trx。goodshepherd20 讀回交接 READBACK-001／002／003 已核對。new_ak_menuset 由 new_channelid、new_menurole、new_templateversion、new_tenantid 組成且為 Active，六態與 Host 相符。正式 F3 租約、歷史連結解除、CR-B-002 及 D365 停寫解除仍待核定。正式轉接後從整合分支部署，盤點及初始化 C-012，持 D365、SQL、LINE 三鎖後執行 T01 建立、換版及清理。 外部雙模型審查因供應商額度不足未完成。

2026-12-05 07:36 Asia/Taipei (UTC+08:00)｜2c580bd4f 全方案 Release 依 02 §4 篩選並使用線 B 的 GS2 與電子發票 LocalDB，exit 0，32 組共 12,848 項通過、零失敗及零略過。Web 978/978，Dynamics Deployment 3,570/3,570，13:16 Windows 匯出鎖定案例另有定向 1/1。整合分支 d9d7d0153 的部署乾跑核對 GoodShepherd2Test、D365APP01、9443，遠端驗證待正式接線。外部雙模型審查因供應商額度不足未完成。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-wip-20261205-072714/solution-release.log，SHA-256 349BDDE282F535DDBD68A6113CA390917C3F99E3C9C485BA3D3F6B982C06E18A。

2026-12-05 07:41 Asia/Taipei (UTC+08:00)｜G1-4 在歷史連結查證結束後，重讀名單及目前 LINE 連結。同一會員在查證期間重掛舊宮格時，現行作業停止，保留原版、資料帳狀態與刪除額度。新增合成案例先重現舊版遭刪，修正後 Web Release 離線 979/979。正式供應商轉接與 T01 待補。外部雙模型審查因供應商額度不足未完成。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-swap-cleanup-recheck-20261205-073929/before.trx 與 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-swap-cleanup-recheck-20261205-073929/web-release.trx。

2026-12-05 08:00 Asia/Taipei (UTC+08:00)｜C-052 首次開通無 Logo 時以同教會名稱及預設色合成，已離線驗收缺設定、缺 Logo 和完整七張合成。之後的主題色換版仍待接入原作業。C-053／C-054 已核定，待共用鎖實作 F3 短期 SDK 與可恢復的指定宮格解除。C-037 已解除 goodshepherd20 停寫，C-038 已核定用同教會 list 帶領與 F8 指派交叉驗證，待線 C 小組角色及最新讀回。 Web Release 離線 984/984，回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-6/lane-b-role-intent-existing-20261205-075110/web-final.trx。外部雙模型審查因供應商額度不足未完成。

2026-12-05 08:48 Asia/Taipei (UTC+08:00)｜C-053 在平台 SQL 以組織、Channel、教會、原作業及正式宮格集合指紋登記。兩個 LocalDB store 競爭只准首個已提交的宣告發起批次。回執不明時保留舊版與容量，已確認的回執只能以原值接續。已驗證跨範圍拒絕及舊版容量列升版保留。C-012／C-053 LocalDB 20/20，初跑一項因舊測試仍預期 5 張表失敗，更新預期為 6 後全數通過。定向回執 unlink-ledger-v2.trx SHA-256 4086B9055BC3B33A6A0E4F79E2867152643113C2E07EAAB6C7104466CEBF4B41。C-054 31/31，C-053 SDK 41/41，既有 net48 LINE 96/96。共用候選 58cd3c993 的 Release 建置 0 錯誤、68 警告。共用候選及正式 Host 轉接待合併。外部雙模型審查因供應商額度不足未完成。證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-c054-20261205-081945。

C-048 至 C-054 的七列協助單均已核對為已處理。READBACK-001／002／003 已核對 goodshepherd20 四欄替代鍵 Active 及六態。C-037 已解除該組織停寫。線 C 第二批兩次 SDK verify 在連線階段失敗，待正式讀回與 C-038 小組角色代碼。

2026-12-05 09:02 Asia/Taipei (UTC+08:00)｜C-053／C-054 共用 SDK 依 02 §5.4 合併並推送 58cd3c99354723b9b1c43bb080ee2be5ad4d3e5c，已核對遠端 SHA 並以 GS2-B-F3-MERGE-001 通知 A、C 同步。該版全方案 Release 建置 0 錯誤、68 警告，離線測試 32 組 12,230 項通過、零失敗及零略過。batch-solution.log SHA-256 09046E6F766BC157713DCB063F7399B035984C383163F28021EA4E88F0836CF6。線 B 的 Host LINE 租約依 D365 現行配發取得 C-054 F3 憑證，C-053 只以平台 SQL 原回執續查，成功前保留舊版及額度。清理先核對目錄歸屬，並在批次前後重驗會員與連結。清理及換版定向 27/27，Web Release 離線 999/999，回執 web-unlink-offline.trx SHA-256 C7726607BE922F32E21AEFE48AD9073A3070B687047B48CBC024C702138C5455。Web 初跑只排除 LiveGS2，誤選 Live3P 測試。T01 Webhook 案在缺鎖檢查即遭拒，測試站 GET 逾時。已依 02 §4 完整篩選重跑。證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-c054-20261205-081945。外部雙模型審查因供應商額度不足未完成。

C-037 已解除 goodshepherd20 停寫。READBACK-001／002／003 的四欄 Active 鍵與六態已核對。線 C 09:00 通知 GS2-C-SECOND-REBOOT-001，重啟後 SDK 三項仍在建立連線時回 1，本機及公開 Organization.svc WSDL 逾時。待第二批讀回與 C-038 小組角色代碼。

2026-12-05 09:18 Asia/Taipei (UTC+08:00)｜線 B 的 Host 轉接提交 e0cc7a7ed 全方案 Release 離線 32 組 12,883 項通過，零失敗及零略過，13:16 Windows 匯出鎖定案例在本輪 TRX 通過。 exit 0。整合分支 58cd3c993 乾跑核對 D365APP01、GoodShepherd2Test、9443，實機未執行。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-c054-20261205-081945/host-solution.log，SHA-256 880347D4C96D5811235093E395E312BE048903AA6F79DF232A1CD5B6C5B419B3。線 C 09:17 回報驗證與當次匯出成功，09:15 於發布前遭 UiMetadataPublicationGuard 拒絕，停止再次寫入並比對實際狀態。待第二批正式讀回與 C-038 小組角色代碼。外部雙模型審查因供應商額度不足未完成。

2026-12-05 09:32 Asia/Taipei (UTC+08:00)｜C-052 主題色設定與同一作業識別一起提交，重送同表單只讀回原版本並續排 F4。新版可沿用已發布 Logo，缺 Logo 仍以教會名稱和新色合成。首次缺 Logo 保留中性預設。Web Release 離線 1,004 項、LIFF 157 項通過。 09:22 線 C 發出 GS2-C-SECOND-READBACK-001。已核對交接文件與後匯出雜湊、goodshepherd20 組織、new_ak_menuset 四欄 Active、六個狀態值及既有結構差分。C-038 實際角色代碼、有效指派與帶領人讀回待補。 外部雙模型審查因供應商額度不足未完成。 證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-c052-theme/theme-final.trx，SHA-256 5ABB6A34E3465C79ABF7433B71615A48ACAD7E66D03C0FB2C28BF69D8E95127D。

2026-12-05 09:41 Asia/Taipei (UTC+08:00)｜C-038 已接上同教會名單、牧養節點與 F8 有效指派讀取。帶領人衝突、不完整分頁、重複節點與跨教會資料均拒絕授權。Web Release 離線 1,015 項通過。 GS2-C-SECOND-READBACK-001 已核對。線 C 09:40 回報 C-013 只新增註冊與 verify 成功，SDK 驗收續辦。C-038 的角色代碼及 T01 指派待實際讀回。 外部雙模型審查因供應商額度不足未完成。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-c052-theme/c038-final.trx，SHA-256 72A9EBA726C778E74B7656A60FDE030BBD4810B4B65624A211F767B4A9DC1591。

2026-12-05 09:55 Asia/Taipei (UTC+08:00)｜C-038 的現行會員單人切換已接到 Host，工作在 LINE 異動前重驗角色、教會選擇及個人連結，事後讀回。停用會友只有在原連結屬本教會且 Channel 預設有效時才解除。定向 Release 40 項、Web Release 離線 1,028 項通過。 C-013 已由線 C 驗證 43/43。T01 的 C-038 角色及指派讀回仍待線 C。GoodShepherd2Test 與 IIS 集區均已啟動，D365APP01 本機 9443 與公開端點健康檢查均逾時，curl exit 28。 外部雙模型審查因供應商額度不足未完成。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-member-switch/switch-web.trx，SHA-256 E4FB3AE935DF49865D5CA6E31C55F88F9F4818872856D49B523A013212181F17，IIS 唯讀回執在同目錄。

2026-12-05 09:58 Asia/Taipei (UTC+08:00)｜GoodShepherd2Test 的 D365APP01 本機及公開 /health/ready 複查均回 200。先前同站 curl exit 28 的證據保留。部署紀錄仍指向 2026-12-04 00:34 G1-0a 的 d0b861591；線 B 候選待整合部署。已在協助單 GS2-B-G1-4-T01-FIXTURE-001 請線 C 協調 F12 專用測試教會、T01 配發及 C-038 有效角色指派。證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-member-switch/iis-timing-readonly.json 與 public-timing-readonly.json。外部雙模型審查因供應商額度不足未完成。

2026-12-05 10:19 Asia/Taipei (UTC+08:00)｜補上 G1-4 兩個 T01 LiveGS2 入口，使用固定 goodshepherd20、C-038 的 gs2.groupleader、Host 正式轉接及三鎖。單張探測結果與下一輪基線須一致，整組驗收使用原作業與已提交主題色。教會宮格作業不依賴 S-A 的申請 LIFF，補上該設定也不改變教會原作業的 LINE 名稱。Web Release 離線 1,029 項通過，13:16 Windows 匯出鎖定案例定向通過。F12 g201 在參數驗證回 2，未連線或寫入，線 C 已在 GS2-C-F12-FIXTURE-ALIGN-001 接手。待 g201 的清冊、T01 名額、C-038 指派、換版意圖與共用宮格清冊。外部雙模型審查因供應商額度不足未完成。 證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-live-entry/t01-final-web.trx、C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-live-entry/export-lock.trx 及 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-live-entry/apply-liff-red.trx。F12 參數拒絕證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-f12-20261205-100613/f12-g201.log。

實機依序執行 `Category=LiveGS2&WP=G1-4&FullyQualifiedName~MenuLimit_Probe_T01` 與
`Category=LiveGS2&WP=G1-4&FullyQualifiedName~MenuBuild_OneTestChurch_T01_Readback`，兩案共用已核對的驗收清冊。
線 C 與測試 Channel 維運的讀回確認後，把 `ChurchCode`、`ChurchId`、`ChannelId`、`LeaderContactId`、
`SwapOperation` 和 `SystemMenus`（各項為正式 `MenuId` 及可選 `AliasId`）
寫入 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/t01-live/fixture.json`。
首次建置與換版都使用同一專用試用教會，無 Logo，換版以該教會預先提交的不同主題色及原作業識別驗證。
驗收入口不啟動另一個網站或背景排程，直接解析產品 Host 登錄的 F4 工作，以同一測試部署的 D365、SQL 與 LINE 讀回驗收。
有原意圖而未完成時，先核對原作業與供應商回執，再進行維運續辦。

2026-12-05 12:31 Asia/Taipei (UTC+08:00)｜使用者採用 Codex CX-007。固定程序限 `GoodShepherd2Test` 的既有集區身分、既有測試組態及 `goodshepherd20/g201/T01`。公開就緒仍為 200，已部署 `d26d21cfd` 的 Web 不含站內探測入口，既有部署工具會為新版寫入新 User Secrets，因此截至本次未部署、未初始化及未發送 LINE 建立請求。原探測目錄的意圖、正式 ID 及完成檔皆缺，先前 SQL 身分證據僅唯讀 7/7，無法判定寫入權限。續辦單一用途站內入口及沿用原組態的部署，持三鎖驗權限、初始化、單張及讀回。整組驗收另須 g201 同教會帶領關聯及已提交主題色原作業。

2026-12-05 10:41 Asia/Taipei (UTC+08:00)｜全方案 Release 離線複驗 exit 0，32 組 12,913 項通過、零失敗與零略過。13:16 的 Windows 匯出鎖定案例在全方案及定向回執均通過。G1-4 擷取為獨立候選 f61049db8，基底為線 C 已推送 da160a160。候選 Web Release 建置零警告、零錯誤，離線 911 項、文件 2,718 檔及進度頁 28 項通過。線 C 的 F12 對齊已通過 79 項定向測試，g201 的正式 T01 配發、C-038 指派、主題色換版意圖與共用宮格清冊仍待 GS2-B-G1-4-T01-RUN-001。外部雙模型審查因供應商額度不足未完成。 全方案回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-20261205-101421/solution.log，SHA-256 D8A9F40C25A042803ECA224FF4CBEC8F9ECAA043DC9F4AD6B410F5743B39F275。獨立候選回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-t01-live-entry/g14-isolated-web.trx。

2026-12-05 11:09 Asia/Taipei (UTC+08:00)｜核對 GS2-C-G201-SCOPE-READBACK-001 的正式配發、測試旗標及指派，兩份線 C 回執雜湊相符。持三把測試鎖執行 T01 唯讀盤點 1/1，D365 宮格、LINE 宮格與 alias 各 0 筆。C-012 單張探測在平台 SQL 連線階段回 SqlException，獨立唯讀身分診斷回 1326、狀態 0、嚴重性 20。沒有建立 LINE 意圖或執行 LINE 建立。D365APP01 WinRM 識別、SQL 服務與 1433 監聽已確認，IIS 集區唯讀身分證明回 InvalidOperationException。已釋放線 B 鎖。外部雙模型審查因供應商額度不足未完成。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/t01-live/inventory-preflight.trx、C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/t01-live/probe-20261205-110334.trx、C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/t01-live/sql-identity-local.log、C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/t01-live/sql-app-pool-readonly.json。獨立候選 f61049db8 全方案離線 32 組 12,828 項通過，0 失敗、0 略過。含唯讀盤點及部署角色預設的 6cd1e65ff 已起跑全方案。

2026-12-05 11:14 Asia/Taipei (UTC+08:00)｜D365APP01 的 GoodShepherd2Test 使用固定 9443 及有效 TLS 回 /health/ready 200。由已核對唯一集區工作程序執行既有唯讀身分證明，GoodShepherd2Platform Strict pin 回 7/7。同 VM 的 WinRM 預設身分查同一資料庫回 18456，工作站回 1326。可用身分已定位至測試站集區，C-012 的寫入權限與初始化仍待實機驗證。外部雙模型審查因供應商額度不足未完成。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/t01-live/sql-app-pool-worker-readonly.json，SHA-256 3A0F289F8E6E8D2DC270EE8C30B60BAB97A67735FEBE4A049D4C25AA2C43E973。
## 2026-12-05 12:48 Asia/Taipei (UTC+08:00) CX-007 候選驗證

2026-12-05 12:48 Asia/Taipei (UTC+08:00)｜CX-007 站內候選定向 Release 20/20，涵蓋控制檔解析、鎖及單張探測。候選未部署，未初始化 C-012 或執行 LINE 寫入。現行測試站停用排程，原 F4 啟動可觸發結構更新，已提出 GS2-B-CX007-F4-001，限既有預算帳且停用結構安裝及 worker。沿用原設定的部署待 GS2-B-CX007-DEPLOY-001。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-candidate/probe-candidate-current.trx，SHA-256 F34DF23A27D6D9316CA55B2B4A1D77963131225820C18EF16E56018400A1FB57。外部雙模型審查因供應商額度不足未完成。

2026-12-05 12:50 Asia/Taipei (UTC+08:00)｜候選 Web Release 離線完整套件 922/922，進度頁既有測試 28/28。Web 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-candidate/probe-candidate-web-offline.trx。

2026-12-05 12:52 Asia/Taipei (UTC+08:00)｜校正兩個候選 C# 檔的 CRLF 後，定向 Release 20/20，文件說明檢查 2,720 檔零失敗。線 B 工作站與測試站為不同主機，站內本機鎖路徑仍須以 GS2-B-CX007-LOCK-001 確認指向三線共同使用的權威鎖。

2026-12-05 15:34 Asia/Taipei (UTC+08:00)｜CX-007 候選 bc459c1c3 在 C-012 寫入前核對 LINE 預設宮格歸屬。6a1fbe9f4 分別保存建立回覆、權威歸屬、刪除回覆及完整基線。合成 LINE 注入讀回逾時、刪除回覆遺失與錯誤 ID，確認保留已知回執且原目錄拒絕重送。候選 Web Release 離線 924/924、文件檢查 2,720 檔零失敗。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-candidate/cx007-receipt-web.trx，SHA-256 3DD20AEEC821045CB4771E26FF62C2CC0B86B5CFBB1C7CEFC6842BCED2EB3092。待原組態部署、共用鎖與 F4 核定。外部雙模型審查因供應商額度不足未完成。

2026-12-05 18:06 Asia/Taipei (UTC+08:00)｜CX-007 限 GoodShepherd2Test 原執行身分、原組態及 goodshepherd20/g201/T01。部署紀錄最新仍為 d26d21cfd，6a1fbe9f4 站內候選重跑定向 Release 16/16，尚未部署。線 C 原組態部署離線由 38/40 轉為 40/40，待整合提交、站台切換及原身分與原組態讀回。站內尚未與工作站同一輪三鎖作業繫結，GS2-B-CX007-F4-001 仍待核定。同站 SQL 回執 7/7 為唯讀，寫入權限尚無站內判定，沒有本輪 C-012 首寫或 LINE 建立、刪除及基線回執。整組另待 g201 的 C-038 同教會帶領關聯及已提交主題色的原換版作業。 定向回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-candidate/cx007-recheck-trusted-site.trx，SHA-256 AB5A6F93971AFEA701CA921675E470E656322443FF1FD84A2E25734006237C5F。部署離線回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-preserve-deployment/green.log，SHA-256 A5DFE46F54F5568CE5CE86FFE04FF686334637F6CE44C0AE0F9E0531209C3F40。外部雙模型審查因供應商額度不足未完成。

2026-12-05 18:15 Asia/Taipei (UTC+08:00)｜已核對 GS2-C-CX007-PRESERVE-001。線 C 原組態部署候選 1fce88e56 的部署離線 42/42、F7 2/2，待精確版本全方案、整合及原集區部署。現行部署仍為 d26d21cfd。線 B 續接工作站權威三鎖與單輪站內作業，GS2-B-CX007-F4-001 待核定。

2026-12-05 18:40 Asia/Taipei (UTC+08:00)｜已核對 GS2-C-CX007-GATE-001，原組態部署候選 1fce88e56 的 Release 全方案 32 組 12,863 項通過、零失敗及略過。至本次查核，測試站部署仍為 d26d21cfd，CX-007 待整合部署、工作站三鎖繫結及 GS2-B-CX007-F4-001 核定。

2026-12-05 19:06 Asia/Taipei (UTC+08:00)｜已核對 GS2-C-CX007-INTEGRATED-001。線 C 保留原組態部署工具已合併及推送 5278c016d，測試站讀回仍為 d26d21cfd。線 B 在獨立候選將原探測三筆提交同步到 5278c016d，原提交保存在 codex/gs2-b-cx007-before-integrated-20261205。同步後定向 22/22。候選 c72b4d1f1 新增用原站內 SQL 登入讀回 C-012 第二版結構及必要物件權限的守門，在權限缺失時固定記錄缺少的結構與操作。單次入口只會初始化既有 Channel 容量帳，結構安裝仍由原部署入口負責。權限守門定向 5/5，候選 Web Release 離線 929/929，文件 2,726 檔零失敗。待同輪三鎖繫結、F4 核定、候選整合及原組態站台部署。實際同站 SQL 首寫、C-012、LINE 單張及基線仍待實機。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-candidate/cx007-integrated-capacity.trx，SHA-256 8D0214B89831298993EF804B50CD71FD747722A28BD74907B09B1A233C8C94AA。外部雙模型審查因供應商額度不足未完成。

2026-12-05 19:20 Asia/Taipei (UTC+08:00)｜重讀 Codex CX-007。GoodShepherd2Test 最近部署紀錄為 d26d21cfd，19:17 台北時間公開 liveness 與 readiness 均逾時。站內候選目前讀取 D365APP01 本機的鎖目錄，三線權威鎖在 LENOVO-LEGION。待繫結相同作業的權威三鎖、F4 專用預算核定 GS2-B-CX007-F4-001 及原組態部署就緒。現有同站 SQL 7/7 為唯讀，C-012 寫入權限尚未由站內讀回。本輪尚未開啟入口、初始化 C-012 或向 LINE 送出建立與刪除。整組另待 g201 的 C-038 同教會帶領關聯，以及已提交的主題色與原換版作業。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-6/lane-b-sync-20261205/test-site-public-health.json。外部雙模型審查因供應商額度不足未完成，高風險安全審查待補。

2026-12-05 19:23 Asia/Taipei (UTC+08:00)｜19:22 台北時間，以正式測試站主機名、原 TLS 憑證及測試 VM 內網路徑重讀 /health/live、/health/ready，兩者皆為 HTTP 200。19:17 公開路徑逾時保留原回執。 直連回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-6/lane-b-sync-20261205/test-site-vm-local-health.json。

2026-12-05 19:29 Asia/Taipei (UTC+08:00)｜獨立工作樹同步 5278c016d 與線 B ee6d87f49，離線驗證樹保全於 54f0b2739。Release 建置零錯誤、68 警告。依 02 §4 重跑全方案，32 組 13,244 項通過、零失敗及略過。12 月 4 日 13:16 曾失敗的 Windows 匯出鎖定及同組另一回歸皆通過。Web 1,222 項通過。同步候選的兩份相同模板伴隨說明已去重，文件 2,783 檔及 C# 編碼 66 檔通過。線 B 進度與 LIFF JavaScript 187 項通過。CX-007 候選 c72b4d1f1 獨立重跑 27 項通過。整合 dcc34b268 原組態部署乾跑通過，實機部署待補。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-6/lane-b-sync-20261205/solution-summary.json。外部雙模型審查因供應商額度不足未完成。

2026-12-05 19:46 Asia/Taipei (UTC+08:00)｜CX-007 站內候選 8dd859241 已將啟用檔綁定同輪工作站權威三鎖交接。候選核對 LENOVO-LEGION、原作業 ID、回執雜湊、D365／SQL／LINE 順序和十五分鐘窗口。當輪工作返回並釋放 LINE 租約與資料範圍後才寫入終止回執。定向 36/36，Web Release 離線 938/938，文件 2,726 檔及兩檔編碼通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-lock-handoff-20261205。工作站實際持鎖、受限交付、終止與入口關閉讀回仍待線 C 維運接線。待 F4 核定及原組態部署後，由原站台身分驗 SQL 權限。外部雙模型審查因供應商額度不足未完成。

2026-12-05 20:05 Asia/Taipei (UTC+08:00)｜CX-007 候選 6c9be8520，以整合 673010a1c 為基底。同步後首次未還原相依套件的建置缺 Payments Workflows 參考，重新還原後建置零警告、零錯誤。全方案 Release 離線 32 組 13,173 項全數通過，原 13:16 Windows 匯出鎖定及另一項回歸均通過。文件 2,760 檔、九檔 C# 編碼及進度頁 28 項通過。線 C GS2-C-CX007-WIRE-ACK-001 的解析器與合成控制檔 3/3 已核對，VM 尚無控制檔與回執目錄。實際交付、F4 核定及原組態部署仍待驗。外部雙模型審查因供應商額度不足未完成。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-integration-673010a1c/summary.json。

2026-12-05 20:18 Asia/Taipei (UTC+08:00)｜G1-4 CX-007 站內候選 d660ba6ea 在申領 F4 建立與刪除額度前先落盤原作業、UTC 小時與權威基線。兩種額度確認後另寫 menu-probe-budget.json 才可送出 LINE 建立。額度拒絕或回覆遺失時，保留原意圖並拒絕重送，合成案例證明零 LINE 建立與刪除。Release 定向 37/37，Web 離線 1,088/1,088，文件 2,760 檔及兩份 C# 編碼檢查通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-budget-intent-20261205。待 F4 核定、原組態部署及同輪三鎖交付。外部雙模型審查因供應商額度不足未完成。

2026-12-05 20:28 Asia/Taipei (UTC+08:00)｜CX-007 候選 37b9a199b 補齊 C-012 初始化前後回執。站內在首寫前保存當輪 D365 與 LINE 已對帳的清冊摘要，SQL 完成後逐筆讀回活動帳，再標記新建或既有。LocalDB 合成回執落盤失敗證明零初始化，順利執行後讀回與寫前摘要相符，重讀沿用既有容量帳。Release 定向 59/59，Web 離線 1,089/1,089，文件 2,760 檔及三份 C# 編碼通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-capacity-baseline-20261205。站內 SQL 權限及初始化實機待 F4 核定、原組態部署及同輪三鎖交付。外部雙模型審查因供應商額度不足未完成。

2026-12-05 20:44 Asia/Taipei (UTC+08:00)｜CX-007 限 GoodShepherd2Test 原站內身分與原組態。部署紀錄仍為 d26d21cfd，站內 SQL 7/7 為唯讀，寫入權限尚無站內判定。單次入口本輪未啟用，C-012 未初始化，LINE 未建立或刪除宮格。實機待補 GS2-B-CX007-F4-001 專用預算核定、候選整合與保留原組態部署、同輪三鎖交付。站內先讀回必要 SQL 權限，再對帳並執行單張。整組驗收另外待 G1-6 在 g201 建立同教會 C-038 帶領關聯，核對正式 list、牧養節點及有效指派，並備妥已提交的主題色及原換版作業識別。保留原 F12 清冊供後續驗收。候選 3025bca0f 已完成 Release 建置，0 錯誤、68 警告。13:16 曾失敗的 Windows 匯出鎖定案例於同候選重跑 1/1。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-integration-bcda2d409/windows-export-regression.trx。外部雙模型審查因供應商額度不足未完成。

2026-12-05 20:49 Asia/Taipei (UTC+08:00)｜3025bca0f 全方案 Release 離線 32 組 13,175 項全數通過，零失敗、零略過。13:16 匯出鎖定案例在全方案及定向測試皆通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-integration-bcda2d409/summary.json。站內實機仍待核定、原組態部署與三鎖交付。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:05 Asia/Taipei (UTC+08:00)｜CX-007 單張驗收入口改為唯讀驗證 GoodShepherd2Test 的同輪領取、終止與正式基線回執。整組驗收在開啟測試 Host 前先查回執，持鎖後仍重新比對權威基線。修正前 6 件合成回執錯配未遭拒絕，修正後 8/8。線 B 96a6e3292 Web Release 離線 1,096/1,096，整合候選 999f97d1e 站內探測與回執定向 31/31。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-live-receipt-handoff。實機待 F4 核定、原組態部署、三鎖作業及入口關閉讀回。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:21 Asia/Taipei (UTC+08:00)｜CX-007 候選 884499720 同步整合基底 b5f5ff9f9。全方案 Release 建置零錯誤、68 項警告，離線 32 組 13,183 項通過、零失敗與零略過。01B 六項具名條件、八項回執回歸及 13:16 匯出鎖定案例均通過。保留原組態部署乾跑通過，測試站實機部署、F4 核定與同輪三鎖交付待補。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-integration-b5f5ff9f9/summary.json。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:36 Asia/Taipei (UTC+08:00)｜CX-007 候選 5f462721e 已在申領刪除額度返回後重新檢查 UTC 小時。合成時鐘重現跨整點後還申領一筆建立額度。修正後保留原意圖，停止於下一筆額度前，LINE 建立及刪除皆零。Web Release 離線 1,098/1,098。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-budget-hour-rollover。站內實機待 F4 核定、原組態部署及同輪三鎖交付。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:53 Asia/Taipei (UTC+08:00)｜G1-4 候選 c62d8c59e 同步整合基底 23c3f7b6d，Release 建置 0 錯誤及 68 警告。全方案離線 32 組 13,202 項通過、零失敗與零略過。01B 六項具名條件、UTC 整點回歸、13:16 匯出鎖定及保留原組態部署乾跑通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-integration-23c3f7b6d/summary.json。站內探測仍待 F4 核定、原組態部署及同輪三鎖。外部雙模型審查因供應商額度不足未完成。

2026-12-05 21:59 Asia/Taipei (UTC+08:00)｜讀取 Codex答覆.md 第二批。CX-013 對應 GS2-B-CX007-F4-001，CX-014 對應 GS2-B-G1-7-F9-MANUAL-001。兩項仍待使用者採用，原待處理狀態照錄。已用獨立 LocalDB 驗證 CX-013 提議的 Hangfire 1.8.25 儲存選項。缺結構時 SQL 208，未建立 schema。使用既有儲存時計數沿用同一 F4 鍵，達限額即拒絕，刪除與其他 Channel 各自獨立。前後資料表與 Schema 版本相同，worker、SQL session、合成庫及檔案殘留均為零。此為本機儲存行為驗證。站內寫入權限、DI 註冊及 T01 實測仍待接續。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx013-localdb-20261205-215811/final.log。外部雙模型審查因供應商額度不足未完成。

2026-12-05 22:16 Asia/Taipei (UTC+08:00)｜CX-013／GS2-B-CX007-F4-001 經使用者採用，Claude 提案審查有條件同意。專用 F4 只註冊既有 SQL 計數，兩種模式互斥，保留既有分區與 Host 限額，停用 SQL 結構準備、自動偵測及一般排程。最新定向 Release 21/21，含缺結構 SQL 208、鎖逾時無半寫、UTC 整點與建立／刪除分區，LocalDB 資源排空已驗。全方案複驗與實作複審另行記錄。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx013-budget-di-20261205/scheduling-rate-budget-final.trx。CX-007 實機仍等原組態部署及 D365、SQL、LINE 三鎖同輪交接，須用同一 GoodShepherd2Test 程序身分驗權限與清冊，初始化 C-012，建立並清理一張後讀回基線及入口關閉。整組另待 g201 同教會帶領關聯、已提交主題色及原換版作業。

2026-12-05 22:23 Asia/Taipei (UTC+08:00)｜CX-013 的 F4 候選 5e86e5447 完成 Claude 單模型實作審查，Critical、High 各零。測試站核對原組態時要確認一般 Scheduling 區段未啟用。若控制檔存在時組織、SQL 或額度設定不符，主機啟動即拒絕，應讀啟動診斷及恢復原配置。實機仍待原集區身分對既有 Hash 與應用程式鎖的權限，以及單張建立、歸屬清理、基線與關閉讀回。 審查證據 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx013-budget-di-20261205/claude/20261205-221938-gs2-b-cx013-implementation-budget-di-reviewer/claude-reviewer-attempt-1.stdout.md。

2026-12-05 22:36 Asia/Taipei (UTC+08:00)｜候選 5e86e5447 全方案 Release 建置 0 錯誤、67 警告。更正 EINVOICE_TEST_DB 並以 -m:1 重跑，32 組 13,242 通過、0 失敗、0 略過。13:16 的匯出鎖定案例於第一輪並行重現，串行與定向複驗通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx013-budget-di-20261205/summary-final.json。 CX-013／CX-007 待整合與保留原組態部署，同輪三鎖後由原站內程序確認 SQL Hash 讀寫與分散鎖，再初始化容量帳及實機單張探測。CX-014 高風險授權與稽核待修及複審，CX-017 待新鍵 Active 與正式 SDK 讀回，CX-018 待核定 F6 入口、手機操作者與時段。

2026-12-05 22:46 Asia/Taipei (UTC+08:00)｜CX-013／CX-007。以獨立 LocalDB 及 Hangfire 1.8.25 測兩個無登入合成使用者。只有 Hash SELECT 時回 SQL 229，零計數列。具 Hash SELECT、INSERT、UPDATE 時，沿既有應用程式鎖同鍵建立並遞增，達限額拒絕，刪除額度另桶。資料表、Schema 版本與 worker 數維持原基線，測試庫、檔與 SQL session 殘留零。正式站內身分的有效權限待 CX-007 實機回執。日誌 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx013-localdb-permissions-20261205/permissions.log，SHA-256 057FAB048B56D60DC088BF0E344A21EF03481079157684C5A3BB7A9A1FE9362A。

2026-12-06 01:51 Asia/Taipei (UTC+08:00)｜CX-013／CX-007 在隔離工作樹將已審 5e86e5447 接到整合基底 9f137a474，候選 7cdfbe108，十筆變更比對一致。全方案 Release 建置 0 錯誤、68 警告，串行 32 組 13,242 通過、零失敗與略過。13:16 的匯出鎖定案例及持續鎖定案例均通過。三線組合使用 A eda0a53da 與 C 2bae87b45，Git 樹 a6b8d3b62e 無衝突。A 最新 b4cd20ed5 對原整合基底及新候選各有相同六處衝突，已通知 A、C GS2-B-CX013-INTEGRATION-PREFLIGHT-001。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx013-integration-9f137a474-20261206/summary.json。正式整合工作樹仍有既有修改與未推送提交，T01 仍待操作者與時段、原組態部署及三鎖。外部雙模型審查因供應商額度不足未完成。

2026-12-06 01:55 Asia/Taipei (UTC+08:00)｜CX-007／CX-013。對已審程式差異一致的候選 7cdfbe108 使用固定 SHA 執行保留原組態乾跑。GoodShepherd2Test、PreserveConfiguration 及 ExpectedCommit 相符，遠端驗證待執行。部署離線 42/42，站內探測與三鎖交接、權限和回執案例 46/46，F4 專用額度 8/8。未啟用測試站或接觸秘密。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx013-integration-9f137a474-20261206/cx007-handoff-summary.json，SHA-256 5997C8D9EED3FD10DFF2A9FD4F46F203098E400794234394D1021A2AFF9C68EF。採用 A 16bc2952f／B 7cdfbe108／C 5f52237bc 的相同組合樹 c00b4d58d3ae 已由 A、C 確認，線 C 全方案守門另行追蹤。正式整合待進度頁擁有者處理，實機待原站台及同輪三鎖、操作者與時段。外部雙模型審查因供應商額度不足未完成。

2026-12-06 02:06 Asia/Taipei (UTC+08:00)｜CX-013／CX-007。核對線 C 三線組合快照 c690c0646 的 Git 樹 c00b4d58d3ae、建置及測試日誌雜湊與 32 份 TRX。全方案離線 Release 13,411/13,411，零失敗、零略過。原 Windows 匯出鎖定與持續鎖定回歸均通過。原站內 SQL 寫入、容量初始化、單張建立、清理與基線仍待實機回執。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/cx013-combined-gate-20261206-014750/test-summary.json，SHA-256 7677CF692FB1ADCB9CC71E574D56E0502C29E9CB501BACD324507B9ADD737D86。外部雙模型審查因供應商額度不足未完成。

2026-12-06 03:05 Asia/Taipei (UTC+08:00)｜CX-007（GS2-B-G1-4-T01-SQL-RUNNER-001）／CX-013（GS2-B-CX007-F4-001）。用線 C 原讀回交接與較新匯出重新交叉核對 goodshepherd20 的四欄鍵 Active、六態數值、標籤與候選程式對映 6/6。CX-013 的候選 7cdfbe108 四份實作／測試檔與 Claude 已審 5e86e5447 的 Git blob 逐檔相同，另有原組態乾跑與合成核對回執。站台最近部署紀錄仍為 d26d21cfd，已保存 7/7 僅證明既有集區的唯讀身分。線 B 受限回執位置沒有 claimed、settled、menu-probe-final 的本輪結果，因此沒有實際單張建立、清理或基線證明。離線回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-20261206-025407/cx007-preflight-receipt-audit.json，SHA-256 31898DED351AB349EEEA795BB98549DC58A3D896113DC28278F61D05E92BB322。

測試窗口先確認原組態及操作者，持 D365 → SQL → LINE 三鎖，由站內原程序確認 SQL 權限及原清冊，再初始化 C-012。單張只刪本輪有歸屬證明的正式 ID。權限缺項或未知結果保留原意圖與回執，先對帳。工作返回且讀回入口關閉後反序放鎖。整組換版另待 g201 同教會帶領關聯、已提交主題色及原換版作業識別。外部雙模型審查因供應商額度不足未完成。

2026-12-06 03:12 Asia/Taipei (UTC+08:00)｜線 B 原 HEAD 1265d5d85 全方案 Release 串行重跑。排除需連線的七類測試，建置 0 錯誤、68 警告，32 組 13,155/13,155，0 失敗、0 略過。13:16 曾失敗的 Windows 讀鎖釋放案例及持續鎖定案例均通過。電子發票合成庫排空後為零。CX-013 專用預算候選仍以已審 7cdfbe108 的專屬測試和三線組合離線回執判定。此輪無實機探測。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-release-20261206-025407/summary.json，SHA-256 471E4120BA28697AA4AB9614AB2502110A5F8B61B3C924CDAC611A23CB821EC8。外部雙模型審查因供應商額度不足未完成。

2026-12-06 03:23 Asia/Taipei (UTC+08:00)｜GS2-B-M2-MENUSET-CLEANUP-001 回線 C。T01 整組驗收新增三份單次受限回執 operation-versions-built.json、operation-versions-swapped.json、operation-versions-cleaned.json，保存組織、g201、正式教會及 Channel、三個原作業、取樣時間和本輪正式主鍵、角色、範本版、狀態及 LINE 資源識別。建立回執在同鍵重送前保存，換版回執在啟動清理前保存。回執寫入故障立即停止，已有回執保留。終態只在同一批列已清理、歷史整組未變及 Channel 回到基線後保存。

官方作業以 MenuSetService.CleanupChurchAsync 排入 F4 MenuBuildJobs；C-012 先綁定精確活動作業，再由已發布 D365 和 LINE 核對同組後標記已清理及歸還容量。SDK 唯讀採 MenuJobChannelAuthority.ReadPublished 的完整教會快照，或 WithPublishedStore 內的 D365MenuSetStore.ReadOperationVersion 讀原版，並確認正式主鍵、四欄鍵與狀態。M2 使用同份清冊另作實際不存在證據。線 C f08b08bb1 核對了 Account 關聯 Restrict，F12 既有流程不刪宮格列；已清理列仍報 present=true，M2 須待核定精確實體清理再辦測試帳戶回收。

未接回執的合成案例 7 失敗、2 通過；補齊後宮格及清理定向 Release 117/117，Web 整組離線 1,246/1,246，均零失敗與略過。此輪未執行 LiveGS2、未改動 D365 結構或增加刪資料入口。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/t01-m2-version-readback-20261206/verification.json，SHA-256 8DA9625097E03609C0D1AAF6D166C8A13F865537A1967F83485AB34244171D17。外部雙模型審查因供應商額度不足未完成。

2026-12-06 03:30 Asia/Taipei (UTC+08:00)｜CX-013／GS2-B-M2-MENUSET-RECEIPTS-001。在已審 F4 候選 7cdfbe108 的隔離索引只納入 414fb7091 的三份 T01 測試，核對原檔與確切 Git 樹 cacef74dd103f12ae93ebac46e9e6e44e1eda9fe。已保全為本機候選 d52f8be43，從該樹匯出來源建置並執行 Release，F4 8/8、G1-4 定向 121/121、Web 全離線 1,133/1,133，皆零失敗與略過。此候選未納入線 B 後續工作包，未正式合併、部署或執行 T01。外部雙模型審查因供應商額度不足未完成。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/t01-m2-version-readback-20261206/exact-candidate-verification.json，SHA-256 C1A127181F57147247521F72D650988C8BAA1E20704F26C8700D17281D184252。

2026-12-06 03:57 Asia/Taipei (UTC+08:00)｜CX-013／GS2-B-CX007-F4-001 回線 C 的 GS2-C-M2-COMBINED-EXACT-001。線 C 候選 34e636fa3 的四份已審 F4 檔案與 5e86e5447 同一 Git blob，三份 T01 逐版回執測試也與 d52f8be43 相同。線 C 同樹先跑全方案，發票設定漏傳後使用原樹補跑兩組，32 組共 13,414 項通過。比對回執含 22 處與目前線 B 分支直接組合時的衝突。正式候選應保持已審 F4 程式與逐版讀回，依包序套用線 B 後續差異，再以同一 HEAD 串行重驗。CX-007 待整合、原組態部署、操作者、時段、同輪三鎖及站內權威寫入。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx013-cx014-candidate-audit-20261206/candidate-audit.json，SHA-256 CA220C0FD7CD2C4464A7C38A47F55A358C65004602572772EF826D22AEED3562。外部雙模型審查因供應商額度不足未完成。

2026-12-06 04:22 Asia/Taipei (UTC+08:00)｜CX-013／GS2-B-CX007-F4-001。以線 C 34e636fa3 和線 B 55999e72e 組合離線候選 096845cc7，22 個衝突按檔案歸屬逐一處理。保留已審 F4、盤點預設宮格與既有 C-012 的寫前／寫後回執，線 B 後續接線保留教會設定、會友註冊與佈告。首次建置抓到兩份舊測試輔助類別遮蔽站內實作，文件守門抓到一筆完全相同的模板伴隨說明。候選移除重複項後，全方案 Release 32 組 13,965/13,965，原匯出讀鎖及持續鎖定案例均通過。F4 專用預算 8/8、Web 1,709/1,709、部署離線 42/42，保留原組態乾跑未進遠端驗證。發票合成庫殘留 0。正式整合依 02 §5.2 逐包重驗，CX-007 待原站台執行身分、同輪三鎖、操作者及時段。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/three-lane-reconcile-20261206/verification.json，SHA-256 849A8A5AE10715BC280CC1D2AC322B53EB2DEFDDA17986DBD6868F0CC89DD7B5。外部雙模型審查因供應商額度不足未完成。

2026-12-06 04:32 Asia/Taipei (UTC+08:00)｜GS2-B-CX007-CLOSURE-RECEIPT-001。補 CX-007 在維運撤除 enable.json 並讀回不存在後的同輪 closed.json。兩個驗收入口同用一個讀取器，須有同輪權威雜湊、原終止檔雜湊、固定站名、啟用檔不存在及權威期限內的 UTC 讀回。只讀交付檔案，單檔上限 8 KiB，原終止檔同一份位元組同時驗雜湊及解析。缺關閉、異作業、未關閉、異站、兩種雜湊錯配及超時七案修正前均未被拒絕，修正後定向 35/35。兩份測試檔已套入離線候選 748aadb76，Web Release 1,716/1,716、排程離線 69/69。保留前次較早候選的全方案證據。維運須在原三鎖下實際讀回，實機仍待原組態部署、時段及操作者。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-closure-receipt-20261206/verification.json，SHA-256 9FBC0C00CDE92EECBD70932BF333A7890118064E80F27D466BFA0A6B414F1B82。外部雙模型審查因供應商額度不足未完成。

2026-12-06 04:40 Asia/Taipei (UTC+08:00)｜GS2-B-CX007-PROBE-CHAIN-001。單張與整組驗收讀原站已產生的六份宮格回執，連同領取、終止與關閉回執核對同輪。從原意圖至基線復原須為相同正式操作，建立／刪除額度在同一 UTC 小時，建立回覆、本輪歸屬及刪除回覆須為同一有效 LINE ID。定向新增九種缺件或錯配，修改前九案皆未遭拒絕，修正後 44/44。離線候選 c60866a05 Web Release 1,725/1,725，文件 2,884 檔通過。保留已審的 F4 與站內探測程式，兩輪驗收測試差異可沿線 C 795eaa86a 的相同基底套入。尚待站內實機回執。驗證 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-probe-chain-20261206/verification.json，SHA-256 4CC1C5C955A6BA350EDD3427F9275D686D40C70A93026549BA87773C6F571BC0。外部雙模型審查因供應商額度不足未完成。

2026-12-06 09:02 Asia/Taipei (UTC+08:00)｜GS2-B-CX032-G14-PREFLIGHT-001。三線離線候選 2d3aa4c69 的 Release 建置 0 錯誤、68 警告，32 組 13,988／13,988，零失敗與略過，含原 Windows 匯出讀鎖、線 A 管理員歸屬及 CX-028 原事件 Reply。全方案回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-9/cx024-cx028-combined-20261206/verification.json，SHA-256 E0673082A0B5DBCF6209555BDC050E6C0BD0F1B2F31473328BD5EDE7B9DA984E。後續線 B 406df8fe4 的六項具名 Core 測試另有雙目標回執；其變更不在三線候選的全方案結果內。

2026-12-06 09:02 Asia/Taipei (UTC+08:00)｜CX-032 已核對共享工作樹乾淨、本機及遠端同為 0b1f3f09f，線 C 已解除保全阻擋。G1-4 依 02 §5.2 在隔離樹疊入同輪逐版、關閉與單張回執，候選 9a32324bc；Claude 已審四份 F4 檔均同 Git blob，G1-6、G1-7、G1-9 後續程式及 D365 結構未納入此單包。合併前全方案守門執行中，尚未更新 90。CX-007 的原站台身分、原組態與同輪三鎖只在實機窗口使用。CX-031 待核定，A 已確認 T00 審核政策不能證明歷史 Channel。外部雙模型審查因供應商額度不足未完成。

2026-12-06 09:06 Asia/Taipei (UTC+08:00)｜GS2-B-CX007-CONFIG-DELTA-001。G1-4 候選 9a32324bc 的 PreserveConfiguration 離線乾跑正確鎖定 GoodShepherd2Test、原設定、遠端驗證 Pending。比對已部署登錄 d26d21cfd 的 Git 來源，五份公開 appsettings 有四份同 blob，appsettings.GS2LaneA.json 有差異。Release MSBuild Content 複製規則為 PreserveNewest，會納入發布。既有部署模式比對站內原發布與新發布的全部設定指紋，實際指紋待線 C 在核定窗口讀回。若指紋確有差異，保留原設定並停止套用。未讀私密設定值、未部署或連線。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx032-formal-base-20261206/public-config-source-delta.json，SHA-256 6D74C58B38D715FD9345B16E5E1B4396E52134F8541FAEABA12B3FE7C8704F24。

2026-12-06 09:21 Asia/Taipei (UTC+08:00)｜G1-4 單包候選 9a32324bc（共享基底 0b1f3f09f）完整 Release 離線守門已通過：建置 0 錯誤、68 警告，32 組 13,261／13,261，六項具名通過，檔案說明 2,769 項、編碼 17 檔、方案清單通過。回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx032-formal-base-20261206/verification.json，SHA-256 ACA132C982E6BCC6DCE49DDDD52E83BAD833265AE249EC074ECB0602EA4DE756。站內程序與原組態指紋仍待交接，CX-007 未部署、未做單張探測或換版。外部雙模型審查因供應商額度不足未完成。

2026-12-06 09:30 Asia/Taipei (UTC+08:00)｜線 C GS2-C-CX007-CONFIG-READBACK-001 已證實站台公開 Lane A 檔與候選 SHA-256 不同，PreserveConfiguration 套用須停止。已核對回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-public-config-20261206-0912/preserve-guard-verification.json。線 A／C 正式整合已推進至 12f9f50bb，G1-4 單包無衝突重基為 2ed06369f，正在重跑全方案守門。既有原設定與三鎖依舊適用。

2026-12-06 09:42 Asia/Taipei (UTC+08:00)｜G1-4 單包候選 2ed06369f 在 12f9f50bb 通過本輪離線 Release，32 組 13,424／13,424，0 失敗及略過。六項具名、兩項 Windows 匯出讀鎖、文件說明 2,788 檔、編碼 17 檔及方案清單通過。正式基底 a85a7d9e9 只帶入線 A 紀錄與進度；重基內容 e74b3d968。實機待補：公開設定指紋差異已由線 C 證實，CX-007 待核定部署版本、原站台身分寫入權限與同輪三鎖；單張探測未執行。整組另待 g201 帶領關聯、已提交主題色與原換版作業。外部安全審查仍待補。 回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx032-formal-12f9f50bb-20261206/verification.json，SHA-256 CB14D03BEC9F1E163D06DD0F5C71F5271A61B9F0AA547EEF44E579A8DEE07647。外部雙模型審查因供應商額度不足未完成。

## 第一輪結案

2026-12-06 13:25 Asia/Taipei (UTC+08:00)｜依 05 §2 記為「自動測試通過（實機待補）」。整合提交 7ee422718，六項具名、全方案 Release 32 組 13,424／13,424。線 C 的 G1-0b 結構回執已核對 C-020 四欄 Active 鍵。並行隔離及資源檢查沿本報告合併回執。

### 實機待補

CX-007 原站程序 SQL 寫入權限、同輪 D365／SQL／LINE 鎖、C-012 容量帳、T01 單張探測、整組建立與換版清理及 M2 手機，依第二輪待補清冊追蹤。當驗收前置齊備，依 05 §5 執行可自辦測試。外部雙模型審查因供應商額度不足未完成，列第二輪外審。

### 暫定

本工作包沿用原核定的 CX-007、CX-013 與 C-012；第一輪暫無新增暫定方案。

## CX-007 現站預檢

2026-12-07 13:14 Asia/Taipei (UTC+08:00)｜GoodShepherd2Test 的公開 /health/live 與 /health/ready 各回 HTTP 200。部署登錄 dac8643a4 的版控來源已有站內探測入口。兩份探測檔、F4 額度及啟用呼叫與 7a8fa0a77 相符。維運依 GS2-B-CX007-DEPLOYED-PREFLIGHT-001 接續核對站內實際版本、公開組態指紋、原 SQL 有效權限與同輪三鎖，再核對 g201／T01 清冊。T01 單張探測、清理、容量及原基線、作業終止與入口關閉讀回仍待補。健康回執 SHA-256 DDE3BB9ADC8B69086F1C824D9ED6C80D0518630D3073195B0818CAEE369F2869，版控回執 SHA-256 B1CABF98C8D9D3182BC06B72479F6FA7A23A9191EE2BA27B601AC9ACAB8A8E9B。 [健康預檢](<C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-existing-site-preflight-20261207-131401/preflight.json>) · [版控來源核對](<C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-existing-site-preflight-20261207-131401/source-correction.json>)

## 2026-12-13 16:02 Asia/Taipei (UTC+08:00)｜依第一輪「已接 D365」新定義重核

使用者於 2026-12-13 15:57 核定：狀態「實機待補（已接 D365）」須有本包正式 adapter 在 goodshepherd20 對本包自有表完成寫入、讀回及精確清理的 LiveGS2 回執。G1-4 的自有表為 `new_menuset`。目前可核對的 `new_ak_menuset` 四欄 Active 鍵與六態讀回只證明 Published 結構；本報告及受限證據未見 `new_menuset` 資料列的 LiveGS2 寫入、讀回、清理閉環。既有 T01 執行停在鎖、站內 SQL 權限、C-012 及 F12 前置，不能由離線合成測試或唯讀清冊替代。因此線 B 進度資料已依新定義將 G1-4 改為「實機待補（資料端未接）」。完成正式資料列閉環後再據實更新。外部雙模型審查因供應商額度不足未完成。

2026-12-14 09:20 Asia/Taipei (UTC+08:00)｜215c223e4，09:15 goodshepherd20 g201 宮格四欄鍵同版重送命中原主鍵，精確清理 1，殘留 0。C:/ProgramData/SpeechMessage/evidence/gs2/first-round/b-positive-20261214/G1-4-Rows/tests_net10.0_20261214091542.trx。CX-007 站內權限與換版列第二輪。 離線 44／44 C:/ProgramData/SpeechMessage/evidence/gs2/first-round/b-positive-20261214/D365MenuSetStoreTests/tests_net10.0_20261214091508.trx。外部雙模型審查因供應商額度不足未完成。
