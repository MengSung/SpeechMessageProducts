# 本地驗證與審查狀態

2026-12-08 19:31 Asia/Taipei (UTC+08:00)｜外部雙模型審查因供應商額度不足未完成。依目前工作指示未呼叫 Gemini、Claude 或外部模型入口，亦未標記為已通過雙模型審查。

2026-12-08 20:28 Asia/Taipei (UTC+08:00)｜G1-6 `AdminHandoverEndpoints` 變更未經外部審查；外部雙模型審查因供應商額度不足未完成，不得視為通過。本地 Release 定向 `SecondAdminEndpointsTests`／`AdminInvitePurposeHandlerTests` 9／9 通過，覆蓋交接與一般管理員發碼憑據隔離、七天交接命令、同作業重送及 F6／F8／F3 既有授權路徑。文件守門 3,254 檔零失敗，新增與修改 C# 檔 UTF-8 無 BOM／CRLF／檔尾 CRLF，`git diff --check` 通過。離線測試不代表 D365 權威交易、測試站讀回或 T01 實機驗收；CX-025 營運找回仍未實作。

2026-12-09 19:01 Asia/Taipei (UTC+08:00)｜G2-1 出席週列查詢 adapter 提交 `272a6a083` 已作本地檢視。合成 SDK 定向 Release 42／42、Web.Tests 全套 Release 2,425／2,425、檔案說明 3,278 檔零失敗、ProgressPage 28／28、變更 C# UTF-8 無 BOM／CRLF／檔尾 CRLF 與 `git diff --check` 均通過。測試使用合成 SDK 與 DI，未連 D365／LINE，不證明新鮮 metadata、F12 權限或實機交易。外部雙模型審查因供應商額度不足未完成，未呼叫 Gemini、Claude 或外部模型入口，本次不得標記為雙模型審查通過。

本地驗證：Release 全方案建置 0 錯誤、67 警告；完整 Release 篩選在 `GS2_TEST_DB` 與 `EINVOICE_TEST_DB` 均設為核准測試資料庫 `EInvoice_LaneB_Test` 後完成。Web 專案 2,315／2,315、Hosting 架構及資源生命週期 458／458，發票及其餘已回報測試專案通過。Invite 組合回歸定向 4／4。文件守門 3,253 檔零失敗，變更檔編碼檢查 15 檔零問題，方案清單檢查通過。

已知未完成：Care phase 10 `new_carelog` 未提供原操作識別欄與唯一鍵，正式交易能力仍 fail closed。完整測試的詳細 TRX 未集中保存，本次以各測試專案控制台摘要驗證結果。未做部署、D365 結構發布、D365 寫入或 LINE 實機操作。

2026-12-09 19:24 Asia/Taipei (UTC+08:00)｜G1-7 Core 離線隔離回歸。代理註冊同教會／Channel／LINE 主體但不同 InviteId 時產生不同 OperationId，同 InviteId 重送仍沿用原鍵；net10.0 與 net48 定向各 5／5。TRX SHA-256 `F7055C6FE663146089D88307FE38D6EE7F0B2AAF8055C9916DC50F66BADAFD47`、`D0E17C894245AD1A4C3EF7B5DAB4EBD49A872C37B61C7A52972B6190792E0813`。此回歸未驗 D365 owner、F9 同交易或 Host／F4 接線。外部雙模型審查因供應商額度不足未完成。

2026-12-09 19:49 Asia/Taipei (UTC+08:00)｜G2-3【暫定】schema candidate gate 新增原小組 Lookup RequiredLevel、Delete／Merge 行為、outbox 欄型／主鍵／versionnumber／併發與 Active key 檢查。Release 定向 17／17、CareHostComposition 7／7，未連 D365／LINE，沒有 plan／apply 或資料列寫入。只代表合成候選檢核；現有 Care transaction、outbox owner 及 F4 工作仍未實作，外部雙模型審查因供應商額度不足未完成。

2026-12-09 19:58 Asia/Taipei (UTC+08:00)｜本地複核 G2-3 CR-B-015【暫定】gate。Release 定向 24／24、Web.Tests 全套 Release 2,434／2,434 通過，零失敗、零略過。TRX SHA-256 分別為 `A6D9DF60AF067E6D35DD7F56A33BB75F0686F11B64347969BE7FC3CFD9FFE6AA` 與 `7D2524FC0A54B91BA494692C5DEC1A72AC4566AAAB8C49A4D5AA7A95832DF944`。確認 gate 只表示合成候選欄型及 DI 形狀，不能授權資料交易或 F4；Care writer／排程仍 fail closed。外部雙模型審查因供應商額度不足未完成。

2026-12-09 20:14 Asia/Taipei (UTC+08:00)｜依線 C CR-B-011 20:01 通知補上四條 Account／Contact parent relationship 的 `Merge=Cascade` 精確檢查，負向測試逐條注入 NoCascade。測試在 gate 修正前先得到預期 RED，修正後 Release 定向 29／29 通過，TRX SHA-256 `90DFB5806AFB1D7A3BE3424EDE7D1893113E606B4F78898AFBF3262471D4D238`。能力結果仍只是【暫定】候選驗收，沒有新鮮 D365 metadata 或 schema 核准。外部雙模型審查因供應商額度不足未完成。

2026-12-09 20:18 Asia/Taipei (UTC+08:00)｜完整 Web.Tests Release 2,438／2,438 通過，零失敗、零略過，TRX SHA-256 `F20A5CC10B71C394ECD813322F310498327457557E0638F27C91328E158CFC4D`。文件說明 3,278 檔、ProgressPage 28／28、JS 語法與 C# 位元組檢查均通過。外部雙模型審查因供應商額度不足未完成，未標記為已審查。

2026-12-09 20:26 Asia/Taipei (UTC+08:00)｜G1-7 離線矩陣複驗：明選／原卡 Web Release 44／44，TRX SHA-256 `5CB4014267D77D0EA8A129C128C1916BBF5EB504EDD085F136724B42FFDE92B8`；Core Invite isolation net10.0／net48 各 10／10，TRX SHA-256 `2704195F2B728FC9AE8140BF9B316031275E0C9164705852EA8E8882262A9699`、`D17AEE690CB4D30C049D69345316483222254DC0EEE5353E503039AFE68E2E54`。F9 同交易 owner、兩用途 owner 與核准 T01 媒體交接仍缺；正式兌換入口維持未註冊，相關 LiveGS2 未執行。外部雙模型審查因供應商額度不足未完成。
2026-12-10 03:44 Asia/Taipei (UTC+08:00)｜G1-6 新增 `TenantSettingsPastoralLiveTests`，Release 建置成功；LiveGS2 在第一個 F8 `new_pastoralnode` Read 權限檢查收到 `NoPermission` 後安全停止，未讀基線、未寫 D365。測試由固定 goodshepherd20 連線池建立正式 `DataverseAccessPolicy`，D365 鎖已釋放。失敗 TRX SHA-256 `6E986015AA6F28EE28E9CC8BCEB0B5889D7D5FDA52E926F62525D6B10F8A9BA2`。程式碼文件守門 3,284 檔零失敗、`git diff --check` 通過、測試檔 UTF-8 無 BOM／CRLF／檔尾 CRLF 通過。來源提交 `e210edb19`。外部雙模型審查因供應商額度不足未完成，未作外審通過宣稱。
2026-12-10 07:57 Asia/Taipei (UTC+08:00)｜本地 Release 守門：`dotnet build SpeechMessageProducts.sln -c Release` exit 0，0 錯誤、68 警告；02 §4 核定 filter 32 TRX 共 16,127 案，16,085 通過、42 略過、0 失敗。`check_file_documentation.py` checked 3,284／0 failures；TextEncoding Changed 5／0 issues，ProgressPage 28／28，線 B progress JS `node --check` 通過，方案清單 65 項且唯一，MSSQLLocalDB 測試後讀回 Stopped。證據摘要 SHA-256 `AED1527A084EB710C7F7D24197BE3FBE544FE014A8F90555782F44F9E43532C5`。G1-6 LiveGS2 專項仍在 F8 `new_pastoralnode` Read 回 NoPermission 後 fail closed，未讀資料基線或寫入 D365。外部雙模型審查依使用者指示未執行，未標記為通過。
2026-12-10 13:38 Asia/Taipei (UTC+08:00)｜G1-7 F4 續作本地複核。核准結果只在原 F9 交易／同案唯讀對帳確認後，使用原 OperationId 排入 `MenuRole.Member` 工作；原卡重送沿同鍵恢復，退回不排工作，F4 未配置時不提交核准。F4 工作逾時使用獨立且限 30 秒的取消來源，排程失敗傳回原事件上層以同鍵重試。定向 59／59、Web.Tests Release 2,517／2,517 通過；文件說明 3,300／0、Changed 編碼 15／0、`git diff --check` 通過。此為合成 F4／SDK 驗證，未連 D365／LINE，未部署或發布結構；外部雙模型審查因供應商額度不足未完成，未標記通過。尚待新鮮 goodshepherd20 欄鍵讀回、兩個具名 LiveGS2 與 T01 媒體交接。
2026-12-10 13:53 Asia/Taipei (UTC+08:00)｜G2-1 VerseReply AddLaneB 接線本地複核：只在固定 goodshepherd20、D365 manager、LIFF 及排程組態具備時解析 scoped adapter；adapter 每次呼叫仍先核對暫定 metadata gate，未就緒即不讀寫資料列。`VerseSeedCompositionTests` 3／3、Web.Tests Release 2,517／2,517，文件說明 3,300／0、Changed 編碼 2／0。這只證明合成 DI／SDK 路徑，不是 D365 欄鍵讀回或 LiveGS2。外部雙模型審查因供應商額度不足未完成，未標記為通過。
