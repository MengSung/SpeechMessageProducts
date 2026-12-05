# GS2-G1-4　租戶宮格產製與 QR（線 B）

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

2026-12-05 11:47 Asia/Taipei (UTC+08:00)｜已持合併鎖快轉並核對遠端 SHA `d26d21cfdcfd2a6affc05beafea2a1fb61170e36`，依 GS2-B-F4-MERGE-001 通知線 A、C 同步。相同程式樹的全方案 Release 建置零警告、零錯誤，32 組 12,830 項通過、零失敗及略過。文件說明 2,718 檔、編碼 86 檔、進度頁 28 項及部署腳本 38 項通過。持 D365 測試鎖從整合 HEAD 乾跑再部署，測試站公開 `/health/ready` 回 200，排程仍停用。證據位於 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/lane-b-g14-isolated-d26d21cfd`，全方案測試紀錄 SHA-256 `3F7F27AB447688B091B2ACCD71B103F270CD0DA739A4E07630F95AB6AD03DD07`，部署紀錄 SHA-256 `14E711616A579E73AACC9C3BF004418B0936E50F2C9A2D4B8674FA90F3CBBD23`。

實機待補：T01 唯讀盤點 1/1，D365 宮格、LINE 宮格及 alias 各 0。最近一輪單張探測在 SQL 登入停止，工作站錯誤 1326、VM WinRM 預設身分 18456，沒有 LINE 建立意圖。測試站集區的固定 SQL 身分和憑證釘選已以唯讀入口證明 7/7。C-012 須核定的完整寫入執行路徑。整組驗收另須 g201 同教會的 C-038 帶領關聯及原主題色作業。瀏覽器封鎖本機 HTML 預覽，進度頁自動檢查已通過。外部雙模型審查因供應商額度不足未完成，高風險安全審查待補。
