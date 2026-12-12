# CR-B-014 G2-1 代禱原事件與十分鐘滑動去重結構審查

## 2026-12-09 09:53 Asia/Taipei (UTC+08:00)

本次唯讀核對線 B 提出的【暫定】`new_gs2prayersubmission`／`new_gs2prayerwindow` 候選、目前已發布 `new_auditentry` 快照及 G2-1 原事件重試責任。未修改線 B 工作樹，未產生 schema plan，未連線或寫入 D365。外部雙模型審查仍暫停且未完成。

2026-12-09 10:19 Asia/Taipei (UTC+08:00) 補記：下述 `new_auditentry` 結構來自本機最新可用的 goodshepherd20 封存 metadata（2026-12-07 19:38，`metadata.json` SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568`），不是 2026-12-09 的新鮮 SDK 讀回。故結論只描述最新已知基線；不得據此宣稱當前環境已重新讀回或允許 schema apply。

2026-12-09 10:25 Asia/Taipei (UTC+08:00) 補記：封存 metadata 的 Active key 欄序是 `(new_eventid,new_tenantid)`，而 `d365/schema/platform/f8-access.schema.json` 的規劃欄序是 `(new_tenantid,new_eventid)`。此為 plan／已發布快照的精確欄序差異；本審查以已發布快照描述最新已知結構，之後任何 gate 仍須以新鮮 SDK metadata 核實實際 key 欄序。

2026-12-09 10:37 Asia/Taipei (UTC+08:00) 補記（記錄時間；本輪 export 命令的精確起訖時間未另行保存）：依 02 §7.1 使用部署工具執行唯讀 `dotnet run --project SpeechMessage.Dynamics.Deployment -c Release -- export-metadata --org goodshepherd20`。命令 exit 1，輸出僅為 `Schema command failed (Exception). Sensitive details are not shown.`；同次編譯輸出另列 `ChannelCredentialExecutor.cs(30,78)` 的 CS8632 警告，沒有證據可將該警告歸因為匯出失敗原因。工具安全診斷日誌補出本次事件 `2026-12-09 10:34:23 Asia/Taipei`、IncidentId `92ca58186ef34aa69bad2124da2415f8`，失敗位置為 `CrmConnectionService.CreateOnPremiseClient`，尚未進入 metadata 讀取；Exception.log SHA-256 `ABADDD549F0A40212C2ED86B5E222F459644F36BEA622F68834E227A06A66D9E`。端點／認證／其他連線根因仍未知，例外本文不可取用。快照目錄未新增匯出，最新可用快照仍為 2026-12-07 19:38。故本日發布 key 欄序仍未新鮮驗證，不能宣稱當前環境同快照或允許 schema apply。此次為只讀操作，未持寫鎖，未寫入 D365，也不重試同一讀取命令。無秘密摘要證據位於 `C:/ProgramData/SpeechMessage/evidence/gs2/G2-1/cr-b-014-readback-failure-20261209.json`，SHA-256 `E1BD4BCD9EDD9342BD32D35C6C19F6B0312AE34707DE3B05C52035BC07A80FD6`。

## 候選結構判讀

- 將代禱提交原事件與每位 Contact 的滑動視窗分成兩個實體，方向合理。Submission 全組織唯一 OperationId 可供未知結果依原鍵讀回；Window 以 `(new_tenantid,new_contactid)` 唯一列及 RowVersion CAS 作跨主機序列化點。兩者在同一 `ExecuteTransactionRequest` 內提交，CAS 競爭後重新讀取並重規劃，可避免同一教會、同一 Contact 的並行請求各自通過十分鐘去重。
- 已發布快照 `d365/snapshots/goodshepherd20/20261207-193838-1820587-104c4cf241134960af54636c1977238a/metadata.json` 顯示 `new_auditentry` 為 `OrganizationOwned`、`audit=false`，主鍵為 `new_auditentryid`，主名稱為 `new_name`，且只有 Active 鍵 `(new_eventid,new_tenantid)`。它按事件追加記錄，沒有 Contact 範圍唯一鍵與每 Contact 可變 CAS 視窗，不能替代 `new_gs2prayerwindow`。可用的系統 `versionnumber` 不會補足缺失的 scope 唯一性或視窗狀態。
- Submission 與 Window 均提議 `UserOwned`、`Audit=true`，符合按使用者／Contact 隔離與持久操作歷程的方向，但尚非核准或已發布結構。必須由 fresh metadata gate 精確核 Primary ID、`PrimaryNameAttribute=new_name`、各欄位型別／長度／RequiredLevel、Owner、Audit、樂觀並行、Active key 欄序，以及 Account／Contact Lookup 的 Delete 行為。候選目前沒有逐欄 RequiredLevel、主鍵名稱與關聯刪除行為定義。
- `new_generation` 應為必填正 BigInt 的業務世代，首次建立及每次 CAS 成功的增量規則須固定；RowVersion 是獨立的 CAS 版本，不能互相代替。當 Window 首次 Create 發生唯一鍵競爭時，整筆交易回滾後須按原 Contact scope 讀回並重規劃。
- 十分鐘判定應使用伺服器權威 UTC 時鐘及 `new_submittedon` 的正規化 UTC 值，明定邊界條件與重試時鐘快照。查重必須限定同一已驗 Tenant／Contact，且原文字比較要沿用固定正規化規則；跨台北日期、週期或 DST 不應改變十分鐘範圍。

## 尚待補齊的契約

- `new_body` 保存祈禱正文。提案未定義資料列與 `Audit=true` 稽核副本的權限、保存期限及清理授權，也未說明原事件長期重送時所需的冪等資料如何與正文刪除協調。GS-D15 若未涵蓋此類資料，需由資料擁有者提供權威期限；期限未決前不設 TTL、不啟動清理，也不註冊正式 writer。
- OperationId 的權威來源與格式需同時涵蓋 LINE Webhook 與 LIFF，明定伺服器如何將原事件／提交意圖映射成 canonical GUID，並保證重送固定沿用、不接受客戶端任意鍵作為授權。原鍵命中時須核對 Tenant、Contact、正文、提交時間與結果；任何 scope 不符均 fail closed。
- F6 原 Channel／Contact 綁定與有效操作者須在提交時由權威來源 fencing。交易前唯讀查詢不足以阻止查詢後撤權的競爭。現有 CR-B-014 未提供可證明與 D365 寫入原子化的 Host 入口；線 C 尚未確認可用的提交時 F6 權威入口，需線 A／C 另交具名介面、交易序列及撤權競爭回執。結構候選不能自行授權。
- `new_body` 長度 2000、所有新欄位必填性、Primary Name 值格式、四個 Account／Contact 關聯的 Restrict／刪除政策、OperationId 全組織唯一性與未知結果恢復上限，需在變更單及離線 metadata／交易矩陣中明文固定。

## 結論與邊界

CR-B-014 可依上述條件繼續離線 SDK 合成矩陣；現階段不核准欄鍵，不以 `new_auditentry` 取代 Window CAS。權威保存期限、原始操作鍵契約、RequiredLevel／主鍵／Lookup 關聯及提交時 F6 fencing 未補前，正式 Prayer writer、AddLaneB 註冊與資料列寫入保持關閉。此次沒有 D365 plan、apply、發布讀回或外部模型審查。完整結論已登錄《需要你協助.md》及 `GS2-D365變更紀錄.md`。

## 2026-12-12 07:58 Asia/Taipei (UTC+08:00)｜當輪 Published 基線及交易條件

沿用 12/11 欄型核定，new_generation 採必填 String(19) 固定 D19、初建 1、成功 CAS 遞增 1；new_operationid 採必填 canonical GUID String(36)。Dataverse RowVersion 仍獨立比較。以 goodshepherd20 fresh SDK export SHA-256 6BBD7D537927A4EBC293CF7761DD1CBCCDDD287705F6AFF3DE96B0A84B1C7341 查得三個新表均未發布。兩表的既有暫定提案繼續依 05 §5 第 3 點準備只新增清冊，代登稽核表另核對 B 端具名欄鍵。既有表共用 scope 不接受 CreateEntity。

提交端需用同一固定組織租約取得原 F6、F8、Channel、Contact、Group 的權威識別與有效世代，驗證所有可撤銷資料的變更皆經同一個交易權威，再與業務異動、唯一稽核及冪等收據同交易提交。現有 runtime 讀回未證明上述條件，且對已稽核業務表做無語意 CAS 會產生不需要的稽核。候選方向為專用世代列，只在真實權限異動時遞增世代，由受限交易 owner 持相同權威列的 RowVersion 做提交時守門。啟用前須證明所有撤權 writer 都會推進世代，並驗證撤權競爭、任一寫入失敗的整筆回滾與未知結果原鍵查回。祈禱正文與稽核副本的保留依 GS-D15 暫定設定，期滿先標待清理。

這份基線未執行 CR-B-014 apply 或 LiveGS2。外部雙模型審查因供應商額度不足未完成。
