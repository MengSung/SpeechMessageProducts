# F3 Channel 名額池驗收報告

更新：2026-11-30 19:42 Asia/Taipei (UTC+08:00)。本包起點 `872be9cd1ae82bb56711914653bdde24027b05f4`；狀態：**完成**。線 A 的 Channel 配發／清理及 T02 Webhook/test 均有實機結果；線 B 已於 2026-11-30 18:53 Asia/Taipei (UTC+08:00) 驗收 T01 webhook/test 1/1，success=true／statusCode=200，最後端點精確且 active=true；收據 SHA-256 20D66150CD64DBF97102470B230B521D4434E93C00F1C3C6EA790C8730A1BA02（整合 3c1cb07e6）。此狀態不代表整體目標或 M1 完成。

已實作三產品共用純名額規則、同步交易 Plugin、分層 schema／精確三步註冊、獨立 net462 打包、固定產品目錄／健康／一次 token 輪替重解，以及好牧人真實 Webhook 接收器。既有 LineWebhook 與 2.0 委派同一接收器。未配置時拒絕，不保留 F2 的無條件 200。

| 01 Expected／測試 | 結果與證據 |
|---|---|
| Step1 四個 Choose 規則、精確 ID／同名不同 ID | `Choose_PrefersLowestPoolOrderThenLowestSlot`、`Choose_IgnoresNonOperatingChannels`、`Choose_OnlyOwnProductChannels`、`Choose_NoAvailable_ReturnsPoolFull` 及重複／同名正反例已 RED→GREEN。規則 GREEN SHA `F03C89426CA49F517EE7C2EC95542725F533077650A1E15E3F313B87C6499B9B` |
| Step1 二十並行、產品不符、最後名額、未知組織、非租戶、建立名額 | Plugin 62/62 離線通過；另驗首次鎖缺失二十競爭、原例外／rollback、A/B 重用、重試、釋放清理及精確 Update PreImage。SHA `98DC34BB9EE3D90475BA74D41F1466A0F2854C1389CB1D7750CFF9DF512B4E6C`。產品不符持久共用告警已補正，最終平台 Plugin 72/72；替身鎖不是實機 SQL 證據 |
| Step3 三產品 schema、平台組件與註冊 | 真正 repo manifest 的 Update 完整型別曾 RED，修復後 F3 註冊及 schema 59/59；SHA `DE194E436474387ADDBF9749E9EC9D08EE03606575B78E48127D3D609F95943D`。只公開兩個 IPlugin 入口的真組件檢查曾 RED，已將 helper internal。部署 plan／apply／verify 實機待補 |
| Step4 Directory／secret／refresh／空產品／health 401／輪替兩次 | 定向 Channels 26/26，另加 SDK metadata→密文、精確產品／版本 CAS、取消淘汰及歸還測試。真來源外產品固定告警已補正，最終目錄與接收器49/49、主機Channels45/45，已含於完整9194項 |
| Step5 好牧人 Webhook 接線 | 新 Channels 39 案加既有命中共42/42，SHA `E1DA12280B4316180738177EFD9FB061DB39FC922851BE9F4208BFF7A8DCCF1A`；真 Kestrel 錯 secret/T01→T02 401、raw bytes 正控制、queue0／合法事件、32並行、64 admission、缺錯設定與 drain/key清零。主機12/12 SHA `8BA4460F1A2CAB5C8554C8FAF178D7FE3286C94D984276E8083EB14B797FEFDA`；舊HTTP回歸56/56 SHA `12A1C3EF21FC0F2629E60F4EA95B1ED0664FF74B3E2DCAC6BA12A27ED62A59F8` |
| Step6 登錄、Webhook API、二十並行與 construction 配發清理 | 線A實機完成：goodshepherd20 c101–c120 配發 20/20 且名額不同、construction b101 配發 1/1，兩輪清理均回到資料基線；T02 webhook/test success=true 並完成最後端點讀回。線 B 的 T01 實機驗收亦已通過，見末節 |
| Step7 完整閘門、審查、提交與推送 | 修復後完整9205/9205及文件／編碼／進度守門通過；單模型ClaudeOnly修正複審無Critical／High；其他外部覆蓋限制見末節與task review。提交244e45960、b7844eee7、e09a4c86、8be872b2a；報告提交後依02 §5合併推送 |

## 前輪自動閘門（最終結果見末節）

- 全方案 Release 建置 exit0，65警告／0錯誤；完整一般27回合9,194/9,194、0失敗／0略過。文件2064/0、Changed編碼81/0、方案清單與進度頁32/32通過；同步後證據見末段。
- Access 精確共用層分類及正反例78/78，SHA `881AF37FA515D2C13055B2012B8342F2952A1B1DECDB1DA8B3418F5CDC1BE3DA`；不改線B實作。
- 02A進度狀態 renderer 2 RED→4 GREEN，SHA `26001791C5FD592140B8DC7F141656F951A4C86626CEB629307EB8B2A0F419E6`；待補不計入完成、非法值仍警告。歷史與共通層進度入口合計32/32通過。
- 正式審查為「單模型（使用者指定 ClaudeOnly）」；首輪及Channels補查成功，未讀範圍與額度限制見末節。前段代理仍呼叫過 Gemini 設計分析／側審且為503，沒有取得雙模型完成，不計為正式閘門；本輪已禁止後續外部代理呼叫，由主代理統一正式入口。

## 實機打通與回復

本輪尚未執行 D365／LINE 實機寫入。依02A順序與test-env鎖逐步做，使用repo外先flush原值與SHA側檔；新建項目故障保持停止，僅依正式ID及本輪所有權清理，不以顯示名刪資料。Plugin／schema／Channel 登錄／並行清理結果及原始log SHA將在本節追加。H1只有停用與驗收完成才寫「依02A §2結案」。

## 已知事件與限制

代理在09:06附近誤執行Deployment全套未排除Live3P，結果1866通過／48失敗，原始log SHA `8021AE8281C8B32705D19F040EF7AFB60B7BCE220EB807C8ED165E04B39DD474`；不可當通過證據。後續核對原始Exception.log SHA `69007EDAA03D5F7DA5FF5C0CA3A1C9D3F9A604A3954A814EBAABA842E8057D5A`：失敗於FS-LIVE-04。ThreeProductSchemaLiveTests第107行前已越過測試組織身分核對；第301行ReadOnlySchemaService拒絕所有CRUD／關聯，Execute只放行三種唯讀metadata訊息。程式路徑無轉送寫request入口；原始log沒有逐request網路稽核，不宣稱網路層零寫入已證明。後續一般測試一律完整列出五個排除類別；未發現正式環境連線證據。

## 手機待驗

本包先以T01／T02 webhook/test及伺服器結果驗證；手機畫面集中M1一次確認。尚未進行任何手機驗收。

## 停線紀錄

2026-11-27 10:42 Asia/Taipei (UTC+08:00)：整合工作樹的 `實作進度.html` 有他人未提交的頁首時間分流修改（10:27修改；HEAD仍16e1b3626），與本線必要02A狀態相容修正重疊，依02 §7第4項停線。沒有取得合併鎖、沒有stash／reset／覆寫、沒有提交或合併。等待現有修改先由其owner提交後，保留雙方內容正常同步。lane-A及需要你協助已記錄，指定即時更新腳本exit0；所有代理已要求安全停止並回報草稿。最終閘門仍未通過，本包與整體目標均未完成。

停線草稿補記：Channels foreign-product 探測補修只讀檔尚未實作；Live helper 仍為13案中12案 NotImplementedException 的TDD RED，不可提交或放行。所有原始草稿保留。

代理均已安全停止並關閉。ProductMismatch新10案初次5通過／5斷言失敗（SHA `B2CE5DDFCA0ABF91DB26092CF8E0B46E4DAF535BEADD20968771858ADC2B14B2`）；最後產品回歸71案68通過／3失敗（SHA `4EAB0767FD741526AE977BE06FE7052C4202D1F4607CB6F1C73D212564C717A5`，檔名含green仍不是通過）。UTC解析已保存但未重測，新測試檔LF待修；共用receiver仍缺，High未解除，不得放行。

## 2026-11-27 11:12 續跑結果

10:42停線已於10:48由使用者標記已處理：Claude自行備份還原當時頁首草稿，線A不再等待。後續整合新增的已提交進度頁改動將於正常rebase保留。以下為當前結果；前節失敗／停線記錄保留作歷史證據，不代表仍在停線。

| 驗證 | 本輪結果 | SHA-256 |
|---|---|---|
| Plugin 完整定向 | 72/72 | `9958504F6923CEB8000B7F0D183ACFA416ADAE6B0A1281752F8A8BACFFCFFFFD` |
| Host Channels | 45/45 | `8F15F18ADA9F2AEF558894DFC86D85BA6B7559076F976132B653D15C11DEF7CB` |
| ToolUtility Channels／receiver | 49/49（net10；net48無此類別） | `91F49E76CD4E5DD864699BDB6BED03DF35291A7C22B6F8EF300C24E1143011AB` |
| 方案 Release 建置 | exit 0，0錯誤、39既有警告 | `8F759A2C12C74C4DA9F1B555FC302E8BE24DEE3BE426E1FD7FF5A152B13AC5DD` |

ProductMismatch已補：Plugin隨申請單交易提交六欄安全封套，主機每分鐘以最多16筆、固定組織與正式RowVersion CAS領取，經共用ReportPersistedFailure先flush日誌再通知；保留incident及原UTC，明標Reconstructed，不假稱原沙箱堆疊或exactly-once。接收器12案、主機pump3案包含在上表。共用入口Debug／Release各50/50的原始SHA見下列證據。

- 共用入口RED：`86C0C820054925D4B60BC12180E1D07511C1D3146A19BD78E076439D18784EB3`。
- Debug：`1115120BBC9642F376A82840EA8B4DC47AE101B2BC99AACD6C2AD2D1C274177B`；Release：`7A7EFE312077A02860E126A7E2F52857AAF0A6ECE28893CE16240398C3C27413`。

真SDK來源完整刷新新增同一WhoAmI租約的外產品標記觀察：TopCount=1，只投影new_product；本產品metadata／秘密查詢仍精確過濾，外產品不讀路由或密文，同一owner只告警一次。主機真SDK替身同步驗證精確觀察條件，未放寬本產品查詢。

Live helper仍在完成離線RED→GREEN；完整方案一般測試、最終文件／編碼與ClaudeOnly尚待。因此本包仍進行中，尚未提交／合併／推送，沒有任何新增實機結果。

2026-11-27 11:27 Asia/Taipei (UTC+08:00)：schema新增名額／申請單樂觀並行前置契約，三組織預期true實際null先3 RED（SHA `31CE4646EF1B401341484D167CACCC7659769217C318D2C14F185943EC090E4C`），兩張F3自有新表明列optimisticConcurrency=true後，正式分層回歸42/42（SHA `3CA6F172BD0FC457C59A4D8FF17B90C00D53F458DFCF3E9250BF81EC4D722F3D`）。只要求建立後server回讀核對，不修改唯讀SDK欄位，不放寬未知／false。32項進度頁測試及方案清單通過；平台兩新專案各恰好一次。

## 2026-11-27 12:12 正式閘門失敗修復

首次完整守門建置成功，但一般測試有三項失敗，沒有放行：原子export遇Windows拒絕存取、三組件來源進舊切換路由、架構測試以短型別名誤驗精確公開契約。原始失敗log保留於本機；下列定向結果不能取代正在重跑的全方案閘門。

- 原子export以真Windows讀鎖及唯讀屬性重現：先完整寫入／flush／關閉同目錄tmp，再發布；僅精確Windows暫態HRESULT有界等待一秒，失敗保留第一個原例外並清tmp，不改ACL／屬性、不先刪舊檔。11/11定向通過；RED SHA `6EDFAE2E248138F00746C09E3F38E4C85A6F27A9B6F46C86C5F6E420438F1BA3`，GREEN SHA `3137AA0BA8E866EFDC8BBE9C3D2646803B4E98769B0A913F1EEC8DDFA0EE612C`。歷史占用程序身分未知，沒有宣稱已找到外部owner。
- 完整來源先驗證再按組織投影：goodshepherdback／goodshepherd20／construction／association分別2／3／1／1組件；核心Plan／export仍拒不適用候選，legacy switch／shadow／live明確排除平台組件。四組件、重複、非法但將被投影排除的來源仍拒絕。
- 新增三組織真CLI合成生命週期：verify差異→export→plan→apply→verify一致→rollback，construction／association只提供平台DLL，避免意外讀取教會組件。首次apply真RED揭露平台設定沒有教會mode，修正為平台精確契約不解析mode、不解析秘密且禁止secure設定；教會原路徑保留。舊FS測試改成證明教會候選跨產品拒絕，平台正控制由新生命週期覆蓋；不是放寬產品檢查。定向74/74，SHA `44CC4D94772C23A50F01F0001A52214D9C0CA4D1FBDFE919CA34A1427703CB68`。
- 架構測試改用完整namespace驗證三個型別，原ArchitectureRules未放寬；先1 RED再1 GREEN。
- Live helper離線48/48，SHA `4937A85E00DCAA1D4350E0299C7A8EF8AC41A036FEF28C38A836715E106FBF11`。二十並行先排空，再按正式ID／本輪marker清理並CAS恢復基線；「好牧人」登錄中不配發、不要求池容量。真失敗走file-only共用診斷，不呼叫Channel作告警。

本節只有離線結果；F0、FS、F3實機及M1手機均未新增通過證據。

## 2026-11-27 12:25 一般測試身分案例補正

12:11完整一般測試最終exit 1，Deployment 21失敗、其餘回合無失敗；原始SHA `BEE75E9ECB4052F921832CE0DCD8347FC22B6948357D16C69752531ABB289A56`，未放行。根因為舊身分fixture對construction／association提供教會組件，現在被正確產品邊界拒絕，尚未進入指定身分故障注入。改為重用F3合法平台候選、映像及metadata服務，舊組織與好牧人保留原診斷候選；所有身分、雜湊、metadata前拒絕、零export／寫入及正常往返斷言保留。new_product合成metadata同步採schema的字串型別。身分與F3平台註冊定向118/118、exit 0，SHA `756E521FCA78A84C3D65F9E8BE2C808324EDF5C31F83EBFD0880FD1E560499B7`。同步整合後仍須完整守門及ClaudeOnly。

## 2026-11-27 12:43 Asia/Taipei (UTC+08:00) 同步後正式離線閘門

正常 rebase 至整合 `9485726e7`，保留雙方 JSON 伴隨說明與使用者已提交的進度頁修復；本包差異為 `git diff 9485726e7..HEAD`，未動整合工作樹原有其他工具狀態。

- Release 全方案建置 exit0，65警告／0錯誤；log SHA-256 `9183C89294A810620CDFE2F0A4BB1CFADCE68E5A58CBC2AC574BBBF3A59CACF6`。
- 02 §4 完整五類排除式一般測試 exit0，27回合、9,194/9,194、0失敗／0略過；Deployment1976、Hosting347、平台Plugin72、LineWebhook143；log SHA-256 `74512D3FE0CBBC6A5E01A09239D950983C2A86D4703F5B32C2C4C93A36AE002E`。均屬離線結果。
- 檔案說明2064/0；首次Changed編碼查出既有launchSettings.json缺少末尾CRLF，僅補換行並驗JSON值完全相同，提交 `e09a4c86`；再次編碼81/0。方案清單成功，平台兩新專案各一次；進度頁32/32。沒有放寬篩選或排除範圍。
- ClaudeOnly 正式入口已啟動，未取得結論前不宣稱審查或F3離線合併完成。本輪瀏覽器回覆本對話不支援本機存取，沒有取得目視畫面；進度頁32項實際renderer測試不冒充瀏覽器目視。
- 02A實機順序及欠債限制不變：F3離線合併後先quiesce，依唯讀診斷及同型別RED→GREEN修F0／FS，再三組織部署及F3實機；不先開F5。


## 2026-11-27 13:22 Asia/Taipei (UTC+08:00) 登錄契約修復與最終離線閘門

本地部署補查發現1 High：只登錄的音訊科技頻道被真Plugin強制讀容量，缺欄位拋錯、補齊又誤建20個名額，亦阻斷營運池配發。真Plugin測試11案先3 RED／8通過，RED SHA `3AB9520C4EDA837DD3CD7E12AD1C4801B93AD3E2A4C6DA8CB04EA75A602BA15C`。只允許精確音訊科技＋登錄中跳過池欄位及建池，既有slots仍完整驗正式ID、全可用／無租戶／used0，不加入配發候選；產品池保持全容量與宮格預算驗證。修復提交 `8be872b2a7af2d8a751e34e1fb97b4d6cf5af3b2`，受影響平台Plugin83/83，GREEN SHA `3474243EA233980B5D6F198557E7AB186297123F2BCE71D197ECA0CDECA0B64E`。

| 最終守門 | 實際結果 | 原始log SHA-256 |
|---|---|---|
| 全方案Release建置 | exit0；65警告／0錯誤 | `B691FA49B1C9474C2EBF2F961BBBDA1DA9AC1E146A52AE677AB96001F0325E74` |
| 完整五類排除式一般測試 | exit0；27回合9,205/9,205；0失敗／0略過；Plugin83、Deployment1976、Hosting347、LineWebhook143 | `53632E382A1F1F587ADE24740F7220879C482F5E01E27A61858701BB4889268E` |
| 文件／編碼／方案／進度 | 文件2064／0；Changed82／0（excluded1）；方案清單成功；renderer32/32 | 本輪工具exit0；報告更新後重驗適用文件／編碼／進度 |
| 修正複審 | 單模型（使用者指定ClaudeOnly）；未發現Critical／High | `F6C31E1B90DBA09F8CA673DAEBEF109CDCE44D138564B7D12A57468F8BADCC4A` |

外部審查覆蓋如實區分：首輪成功SHA `17C40D174E054A3E8D538BA816827132B3C6F24DEB68D3F4D95503B51C96CD45`；Channels七測試全文補查SHA `D42849796F6140D1D63166C3AD1D06D17321621979262204E3C4551BEE9464E7`；本次三個Plugin實作全文及兩測試變更段成功複審。contracts／deployment／config三組入口各兩次無可用輸出，probe為5小時額度，但runner仍報quotaBlocked=false／no-usable-output；這三組**未取得外部審查**。依02 §4以本地三個唯讀代理全文／完整diff補查，發現的1 High已修並複審，其餘無未修Critical／High；不能冒稱全部外部全文覆蓋。指定隔離自審guide不存在，依AGENTS永久隔離、正式ID、原子發布與資源所有權條款自審，限制交終點再涵蓋。詳見 `.ccg/tasks/f3-channel-pool/review.md`。

登錄型別／狀態後續被改動造成整池fail closed及精確故障案例覆蓋觀察，記入之後再說；不變更核定狀態／型別政策。未新增D365、LINE或手機實機通過證據。F3任務仍in_progress，實機結束前不歸檔。

## 2026-11-27 18:50 Asia/Taipei (UTC+08:00) 02A 前最終離線閘門與 ClaudeOnly 審查

本節補記 F3 離線閘門結果；本包仍為「自動測試通過（實機待補）」。此前首次完整一般測試的 lease trace 斷言失敗保留為失敗證據，後續綠燈不改寫該次結果，也不等於已修復。

| 驗證 | 結果 | 原始證據 SHA-256 |
|---|---|---|
| 定向 quiesce 離線政策 | 254/254 通過；只證明合成／離線政策，不是 D365 停用結果 | `9D82A3AFC43CB0FF153FB595CE7432647411D3B6DA270347683320C3D58975D0` |
| Release 全方案建置 | exit 0；0 警告／0 錯誤 | `E39EA84310843A3CACB1ED8C58912D62AA9EBA762990466F8F26182B26854737` |
| 02 §4 指定排除式一般測試 | exit 0；27 回合、9,218/9,218、0 失敗／0 略過；包含 DataverseTrace 專案 79/79 | `7E2AEF62E35B77861A5BB0858CFC6BA66AFC74F3762E3927A3FA0192B8116927` |
| 文件、編碼、方案清單 | 文件 2064/0；Changed 編碼 8 檔、0 問題（排除 1）；方案清單成功 | 各命令 exit 0；沒有獨立原始 log |
| ClaudeOnly 外部審查 | 使用者指定單模型審查；未發現未修 Critical／High。審查範圍為本輪變更，未冒稱逐行重審整個 F3 所有歷史程式 | run `20261127-183305-3p-f3-lane-a-reviewer`；summary `ok=true`、`reviewMode=claude-only` |

**lease trace 失敗處置與限制：**首次完整測試 log SHA-256 `ED0F666FC487424FA9233DA0B58306926C7A47EB9ED58240FF0872960871AD5A`，`DataverseTraceTests.End_to_end_trace_proves_pool_lease_isolation_and_fault_eviction` 曾以 `c-10` 的 acquire／return 記錄順序斷言失敗。只增加失敗索引訊息，沒有改 pool 行為；其後定向測試兩次及 20 次重複均通過，最終完整測試亦通過。ClaudeOnly 認為可能是 `Idle.Enqueue` 與 `pool.return` trace 入列順序造成觀測事件排序競態，但首次失敗沒有索引資料可驗證該推論；故不宣稱根因已確認、不宣稱 lease 缺陷已修復，也不把單次失敗描述成已證明的跨請求重疊。此項作為非阻擋觀察列入線 A「之後再說」。

**下一步固定順序（02A §5）：**F3 離線合併後，先取得測試環境鎖並對 goodshepherd20 依 §2 quiesce；再以唯讀診斷找 F0 inventory／FS plan 根因，符合 §1 的 RED→GREEN、回復準備與鎖條件後修正重試；接著三組織 plan/apply/verify、平台檢視表及 UI export/import，待 FS 實機完成後才開始 F3 Step 6。任何未完成實機項目仍標「實機待補」。

## 2026-11-27 19:32 Asia/Taipei (UTC+08:00) Rebase 後正式離線閘門

F3 兩個提交已正常重放於整合基線 `acf46fa5` 之上，90 衝突只保留線 A 的 F3 列並逐列保留整合分支各線 B 最新列。rebase 後依 02 §4 重跑離線守門；本節仍是自動測試證據，不代表 D365、Channel、手機或正式環境實測。本包狀態維持「自動測試通過（實機待補）」。

| 驗證 | 結果 | 原始證據 SHA-256 |
|---|---|---|
| Release 全方案建置 | exit 0；65 警告／0 錯誤 | `08479FC653BE8E6A2EF5F8E1195DA72DACFBB9F5FCE656FB30DC6EF45332B707` |
| 02 §4 指定排除式完整一般測試 | exit 0；9,471/9,471 通過、0 失敗／0 略過 | `32ECBD2E7E196B2A9B18AAC43053D44A9ACF11E8F35488D2EC02BA9D5F453ADC` |
| 檔案說明 | 2,086 檢查／0 失敗 | `11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5` |
| Changed 編碼（Base `dc4175e98`） | 修正後 40 檔／0 問題／0 排除；初次結果曾因 90 的手動合併行尾及同步帶入 task.json 缺最終 CRLF 失敗。90 僅改為 CRLF；task.json 僅追加最終 CRLF，JSON 解析值前後相同；沒有放寬檢查 | `1504D904B0F55C405BBAC7605FC36CEAEFABC241A575C41D70231AE752D4CCDB` |
| 方案清單 | exit 0；完整清單輸出 | `91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D` |
| 重基線後 ClaudeOnly | 沿用 18:50 對 F3 程式差異的審查（無未修 Critical／High）；rebase 解衝突及本次僅換行修正未改程式行為；不進行雙模型審核 | 原 run `20261127-183305-3p-f3-lane-a-reviewer`；本輪沒有冒稱重新審查 |

首次 Changed 編碼失敗與修正均如實保留。全方案測試 log 為離線結果，不能當成 Live3P。沒有新增 D365、LINE、手機或金流操作；lease trace 首次失敗的根因仍未確認，維持原報告與「之後再說」紀錄。下一步依 02A §5：先在合併後取得 `test-env.lock` 並對 goodshepherd20 執行 quiesce；再唯讀診斷 F0 inventory／FS plan 根因，依 §1 修正後重試；完成 FS 三組織 plan/apply/verify 與檢視表／UI 實機後才開始 F3 Step 6。F5 尚未開始。


#### 2026-11-27 19:35 Asia/Taipei (UTC+08:00) 進度頁檢查

`node --test tools/RepoQuality/Tests/Test-ProgressPage.cjs` 通過 28/28，原始 log SHA-256 `6A2CEDF108099C84221B4788834578A8E1EFE31E61E68353B927C661C1C2154B`；含狀態白名單與渲染輸出檢查。此 Codex 工作階段的瀏覽器清單為空，`open_in_codex` 對本機頁面的開啟請求只回報排隊，沒有取得可觀察的瀏覽器畫面；因此不宣稱已完成瀏覽器目視或頁首檢查。


## 2026-11-27 20:05 Asia/Taipei (UTC+08:00) 02 §5.2 合併前離線閘門再驗

在重基線 F3 離線差異、尚未執行任何 D365／LINE／手機／金流實機操作前，依 02 §4 指定順序重新驗證。完整一般測試 exit 0；本次仍只代表自動測試，不代表 Live3P 或實機完成。

| 驗證 | 結果 | 原始 log SHA-256 |
|---|---|---|
| Release 全方案建置 | exit 0；0 警告／0 錯誤 | `9D96086AF12B4E897EF6EDB58E7B549713C77ACDFBCC078056EB92833019FE4E` |
| 02 §4 指定排除式一般測試 | exit 0；9,471/9,471 通過、0 失敗／0 略過 | `6E63C2AC026215F370240286CB316DBDB1706014C83706C0E34FC8B2F976C6F4` |
| 檔案說明 | exit 0；2,086 檢查／0 失敗 | `11C97668DE9964485C4A64B1D0E50220C652BF435F7E1C6F7FBC16555658EBF5` |
| Changed 編碼（Base `dc4175e98`） | exit 0；40 檔／0 問題／0 排除 | `1504D904B0F55C405BBAC7605FC36CEAEFABC241A575C41D70231AE752D4CCDB` |
| 方案清單 | exit 0 | `91B4F1D249BD45625A6A146C3D01E51705E6A0D7AEAF644A763E70B0A514BA2D` |
| 進度頁 Node renderer | exit 0；28/28 | `E09B967886D44D84448980E61473080020AC5D93396A80C3AE6D45BC90507BB0` |
| `git diff --check` | exit 0；無 whitespace error | 空輸出 |

一般測試中的 `SpeechMessage.Hosting.Tests` 347/347 通過；其測試回合耗時 10 分 20 秒，等待期間沒有終止或略過測試。ClaudeOnly 延續既有 F3 審查結論，無未修 Critical／High；不進行雙模型審核。此節及上述 log 全是離線證據。依 02A §5，合併推送後才取得 `test-env.lock`，依序做 goodshepherd20 quiesce、F0 inventory／FS plan 唯讀根因診斷與符合 §1 的修正重試、FS 三組織 plan/apply/verify 及平台檢視表／UI 實機，FS 實機完成後才開始 F3 Step 6.

### 2026-11-29 18:53 Asia/Taipei (UTC+08:00) FS 結案後開始 F3 實機

- FS 已合併推送 `c0dc536fb0e914c78479c6b9e818df23766263e7`（結構 Live3P 3/3；畫面延至 G1），本節不等待 FS UI。
- F3 平台 Plugin Release 簽章打包成功，log SHA `C5D298F2AD83ADF2DADD57B66434C067B5426A5CC74790B64F108961D390ED89`，DLL SHA `FC1979EB67FBE1CDB061DD88114E1DD41CA414A579188D78270AEC30B9851AC8`。隔離清冊僅收與 repo 逐欄一致的 Platform 組件，不包含教會 Plugins／Workflows，以免改動既有停用決策。三組織 plan 各 7 項，唯讀收據 `39720F0D0FF181EDDAA5828FED4B8EED11EFACF09A69EC8DD7DEF19B7D8FC7A7`；單模型（使用者指定 ClaudeOnly）Critical 0／High 0，證據 `27426F13482192231A4696A63A821176DFF4DA6E16FE4DD57AA8B1FBBD7DE4B3`。
- 首個窗口在正式 apply 之前即停止，因協調器要求 v2 rollback 匯出不提供的 OrganizationId；有獨立回復匯出、沒有送任何 apply，原收據 SHA `884EC607AF1B2F6214EF740622FEC5B592B815983A4FCCEEBFFE7B09AF00139B`。修正後明確綁原計畫的正式 OrganizationId、同一 verified CLI 及新匯出完全相同的 canonical 組織和精確指紋。離線檢核原匯出通過、改指紋反例拒絕；原 SDK 身分 guard 不變。
- 持 D365 鎖後取得三組織各自有 SHA 的首寫前零元件回復匯出。逐案執行 **goodshepherd20 0／0、construction 0／0、association 0／0**（Platform Plugin apply／verify exit code），已釋鎖。實機窗口收據 `AA353D72732EFF307CDE79E77EE8B95F1CDCC2CF5869DD64F3F5A115C1878E1C`。受控 rollback 只允許同一測試組織、相同隔離清冊與本輪首寫前匯出；本次未觸發 rollback、未動舊教會組件。
- T01／T02 只對獨立允許的測試憑據做 GET：bot/info 均 200；T01 endpoint 回 200、已是核定網址但 active=false；T02 endpoint 404。只存布林與狀態碼不存 userId 或秘密，SHA `1040FD245566B75B35C3925C28BA08DD9CB91F34F199E68E55B40F9612D2187C`。好牧人交接 ID 與使用者指定相符，未載入或呼叫舊複製 Channel，也沒有動 LINE Webhook。登錄、主機目錄、20 並行、另一產品隔離及清理仍待補。

### 2026-11-29 19:28 Asia/Taipei (UTC+08:00) F3 固定 Channel 唯讀盤點

- 盤點入口持 02A §8 的 D365 資源鎖，核正式組織身分、只讀四個交接鍵的產品及狀態欄位。Live3P 2/2，T01、T02、好牧人、好管家四筆皆尚未登錄在各自核定的測試組織。log SHA-256 `D2E1D6187BF08DB36A5FC355C23DD0125337442080B1A1262572B5DA73080352`。這次盤點沒有讀密文或送 D365 寫入。
- 只用舊單鎖或新舊並存時，原測試入口都誤放行。離線兩案重現（SHA-256 `25995AA571B97AF88B9D3FB0F0DD612773DC790A0D954F8C4C9BDE16065C5161`），改用 D365 資源鎖並於 SDK Connect 前拒絕並存後 37/37。加測固定別名狀態、重複 Channel ID 拒絕及讀回欄位上限後 39/39（SHA-256 `04E398DE3572A9B67417B8854B668BA39E0F25709FF5BF22C38F2E44D4858343`）。
- 既有 protect-token 若建立新記錄，只送兩個加密欄位與名稱，缺少 ChannelCreatedPlugin 在同一交易要求的產品、型別及狀態。四筆尚未登錄，應以一次 Create 提出完整同產品欄位，並核對外掛建名額和正式 ID，之後才跑配發、隔離與清理。

### 2026-11-29 19:47 Asia/Taipei (UTC+08:00) 登錄與測試站前置

- 登錄工具以固定組織與 Handoff 別名產生 Create 候選。已存在的正式列只核對設定及兩項解密值。全組候選在任何 Create 前落檔，記錄正式 ID、池基線與鎖列；不含憑證、密文或租戶資訊。成功後讀回正式 ID 與全部名額。首輪唯讀計畫兩組織在 30 秒 WCF 上限收到 TimeoutException，D365 尚無 Channel 寫入。日誌 SHA-256 `391BA99637749349F213A74CBADD760161DDCD83E91C644A7FD98D59D178E88B`。參照已驗的 F8 讀取方式，僅完整發布結構讀回使用三分鐘有界預算，恢復較短的資料寫入 timeout。失敗則保留清冊並停止，不自動重送。
- IFD 根因重現為 Channel 目錄在 WhoAmI 前拒絕 OnPremiseClient。新增僅 F3 使用的可中斷轉接；Abort 後等待同步 WCF 返回及解除註冊，再由既有 lease owner 汰換。合成 RED SHA-256 `0AEEF8F6B3D904F9125EDF72A530AFD15E838BCDB781D9C001BC22710829AAD5`。聚焦 35/35 的 SHA-256 `B9C58DAB090ABB5EF52B175A8DE57864DCE6E2AFDE8B4D271CBF5C0AC0954A21`，登錄與環境契約 45/45 的 SHA-256 `4F801F3AF6353DF1A449A86FE669B2F11F90EBA64FA72BBB4BB509EC899DD285`。
- D365APP01 唯讀確認只看指定測試站及專用集區，兩個 Channel 目錄配置鍵皆缺。檢查 SHA-256 `13BC1E11607E3F4E2F42BCAEE876B846C61B877D7FD8E7D3460036CD939C6222`。已使用本機 User Secrets 為 goodshepherd20、construction 各建立不同的 64-byte 測試金鑰，核對所有既有欄位未被覆寫。兩組織與舊組織 key 互異。仍待配置測試站、登錄 Channel、Webhook、分配及清理驗收。宮格配額 45 與保留 0 僅作 F3 測試池初值，G1-4 再計算實際容量。

### 2026-11-29 19:57 Asia/Taipei (UTC+08:00) 登錄結構差異與修正

- 三分鐘期限已在兩組織完成已發布結構讀取；第二輪在結構規劃拒絕，沒有 Channel Create（SHA 7A0018CAF02E1A06DE336AE26F8B1605352B3538F0D969BBE1CE8D9D97728D2F）。按 02A §1 拆成唯讀差異診斷，兩組織各 29 項、7 種結構操作皆屬 `new_approval`，沒有其他表或待就緒索引。證據 SHA E21916C2279452DA7E6B7546C43C26BA9DDAD1FCB93B0E7BC0C97EA29EC26331。
- F9 審核表由線 B 另行部署，未納入已通過的 FS 結構清冊。F3 登錄與配發共用同一檢查，僅將這張表移出 F3 前置比對。其餘表、欄位、方案元件、Active keys 及 F0 不可變擁有權仍由原規劃器驗證。配發及登錄都要求名額與申請單具樂觀並行能力。兩案移除合成 F9 表後原樣 RED（SHA FEAC2E5316D181A85925CEEC8CBEDF773C4C028CB31B95B168B14FEADE685DFF），修正後 48/48，含 F3 索引缺少／待就緒、FS 租戶索引待就緒仍在首寫前拒絕。GREEN SHA CBCF190DA1CEC615988BF41331AA4A883DEFE1EFC00395E8C894A7748687E3BA。
- 本次修正後先做唯讀計畫，無回復寫入。後續登錄若送出後結果未知，保留首寫前落檔中的正式 ID，先依固定組織、替代鍵及 ID 讀回，核對有無部分成功，避免重送或未經核對刪除。測試站部署由線 B 負責。線 A 交付本機固定 User Secrets 的金鑰可用性與核對過的組織識別，不複製秘密值。

### 2026-11-29 20:58 Asia/Taipei (UTC+08:00) Channel 獨立讀回與首次配發拒絕

- 已持 D365 鎖完成四筆 Channel 登錄，收據 SHA-256 `C800D003574D6540ABE06A72B7718D67E749084CC6E4CF45591ED3A730D1BFCC`。好牧人實際登錄的是核定 ID `1548216924`；本輪只有 T01、T02 與好管家是測試產品池，音訊科技好牧人不加入配發。好管家登錄與配發只使用已核定的 D365 測試組織，沒有呼叫好管家 LINE。其他通道未重送登錄。
- 首次獨立讀回拒絕 SDK 在唯讀投影中附帶的正式主鍵。唯讀逐列確認 4 個 Channel 與 60 個名額的隱含 GUID 都等於 `Entity.Id`。修正 `b84d87344` 僅允許非空且相等的隱含主鍵作為重複身分投影，未知欄仍拒絕；配發首寫前落檔另加入 Channel 基線。離線 RED 2 案，定向 GREEN 116/116，完整 Release 一般 11,022/11,022，單模型（使用者指定 ClaudeOnly）複審 Critical 0、High 0。獨立唯讀 2/2、四筆已核對，SHA-256 `D5D989148CDDCEE2573A0BF0B325B364E66CE3F3FD3057C808DD1772A9E36C04`。
- 首次配發 0/2，請求階段收到 D365 `OrganizationServiceFault`。兩輪已完成清理並用完整摘要證明回復原基線：construction 1 個測試帳戶、20 個池名額，清冊 SHA-256 `B62162F99ABB35185A190C118DDADDD3341B4B8A04C02A3F6B522E318E63F2CA`；goodshepherd20 20 個測試帳戶、40 個池名額，清冊 SHA-256 `6F0CBE08264220C4162FDB375C3771F036CE8DC0E027BE552B8452B3C11AF15F`。兩輪申請單都回到零，沒有 `allocated-confirmed`。配發日誌 SHA-256 `4354F22EBD4316E076FA48957FF9B17A2E7CDF21296D1096D69741FDC7615366`。
- 用方案內唯讀入口查固定時間窗，兩案均讀回。construction 追蹤設定為關閉，無追蹤記錄；goodshepherd20 20 筆都經產品映射進入 `SlotRequestPlugin.Process`，遇到同一固定驗證例外。唯讀 SHA-256 `31292C7448FB72F600642AD5347201AC8A266096C6A59D9E7BB5ADD45613FED6`。為區分 Target 與平台時間，增加固定診斷分類，保持原欄位／時間驗證、原例外與回復路徑。四案 RED SHA-256 `E99E7F4399F3CA4870927C185A1D6C55B0420C4C1ED520F0C05565142CD3FE1F`，外掛 86/86 與部署定向 62/62。
- 剩餘實機項目為兩組織配發成功及獨立清理，以及 T01／T02 Webhook。測試站可用已核對的 goodshepherd20 正式組織身分及專用本機金鑰。由線 B 接續測試站及 T01，線 A 接續 T02。

### 2026-11-29 21:23 Asia/Taipei (UTC+08:00) 診斷外掛更新與唯讀回復確認

- 診斷版 f193dffd9 僅補固定分類與文件契約。完整 Release 一般測試 11,031/11,031，7 項守門 exit 0，測試 SHA-256 BCA6E228CAA9435DB05EEF43595D8355B47E68B26E822B1CFEEFE054DFD2FE32。單模型（使用者指定 ClaudeOnly）Critical 0／High 0，summary SHA-256 4333D236A98456D78F4037E58AB4ADFDC14226CF24549B9E0D45E28D3253497B。
- 好牧人測試組織的診斷部署計畫僅一個 UpdateAssembly。更新前匯出 SHA-256 AF569C3B3935841EF9A8E41CC12652EFC990E48EE6BF8F0DBC26CAC23A53C9F8，回復路徑為同一隔離註冊清冊與核定組織的 export rollback。唯一一次套用收到 FaultException，三層 Dataverse 錯誤均為 0x8004852E，log SHA-256 4849EBFF3EE9B5E0C832CEB65D3B8466504157CE6783E87BAE43C8A5B6CE8441；未送新的配發申請或 Channel 登錄。
- 新的唯讀匯出與先前計畫備份、apply 首寫前備份相比，組織與指紋、完整組件、類型、步驟及影像均相等，SHA-256 B34B02DC1A739BB49E214215F830FD6879920069471C202B81A516AEAD626390。沒有觸發回復寫入。Microsoft 將該碼列為組態資料庫缺少對稱加密金鑰密碼。這是更新遭拒的伺服器錯誤，原配發守門根因仍待確認。[Microsoft Dataverse 錯誤碼](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/reference/web-service-error-codes)
- 測試站部署所需的 goodshepherd20 固定組織身分、四筆 Channel 讀回及獨立本機 TokenKey 可用性已確認。線 B 可據此部署測試站並驗 T01，線 A 接 T02。配發重驗不和測試站接線共用結果，持續追查唯讀加密狀態。全程未讀取 D365 加密金鑰。

### 2026-11-29 21:34 Asia/Taipei (UTC+08:00) 與 21:40 兩個測試組織的加密狀態

- 以 D365 9.1 的唯讀狀態請求，在已驗組織身分的獨立 SDK 租約中確認 2/2。goodshepherd20 為 false，construction 為 true。唯讀證據 SHA-256 4BF52905667C38E5D33CEA3D048D5E901D9498C65EFAA52A3BAD1F78103E53DB。兩邊首輪配發都失敗，仍需取得申請單守門的精確分類。此診斷只使用加密布林狀態。[Microsoft D365 9.1 欄位加密](https://learn.microsoft.com/en-us/dynamics365/customerengagement/on-premises/developer/field-level-data-encryption?view=op-9-1)

- 離線兩案先重現原唯讀轉接拒絕精確狀態訊息，SHA-256 8075E4E6A7194C8807FD5329BEB1A961CC39C3A1F906140D89D41EF1C79AF052。只接受名稱、SDK 型別及空參數相符的唯讀要求。通用同名、變更及金鑰讀取繼續拒絕，定向結果 56/56，SHA-256 797A4BE398CE5904D43007BC47BF7DC7EFC4BF3E07F966B42F4F4266D00F3C7F。

- 好管家測試組織可作對照。單一 UpdateAssembly 唯讀計畫 SHA-256 DFB025E12BC880D418DC192627E3542E2705F6DFAB93B061426F4656AEC56CF5，預備回復匯出 SHA-256 D1D4C28F5E579ADFA579EE9E2FE55D8BC351598CDA237B569D0C0862F4A691EB。已核對前次計畫的同一正式組織 ID，且新計畫與備份指紋相等。候選只供 b101 配發診斷，須在 D365 鎖內核對組件回復、正式記錄清理及固定故障分類。

- 程式 067f9deff，2026-11-29 21:40 Asia/Taipei (UTC+08:00) 完整一般 11,033/11,033，全部七項守門通過。測試 SHA-256 7A2142B9F9C06AE515CE12305719868744A749ED81442971B77AAE656091617C。

### 2026-11-29 21:48 Asia/Taipei (UTC+08:00) 好管家 b101 診斷與獨立回復讀回

- 好管家單一診斷組件 apply／verify 均 exit 0。呼叫端建立 new_slotrequest 時只使用租戶、操作、correlation 與正式 ID。實機 PreOperation 拒絕的固定分類為 0x80040265 invariant,scope-resolved,target-modifiedby。這筆證據直接來自 construction。goodshepherd20 初輪也在 SlotRequestPlugin.Process 拒絕，但尚未讀到相同細分類。全程沒有 LINE 寫入。實機日誌 SHA-256 436BABB7C7F584E39FD209AA282BD6A717068628E13E5E865871E63182668AF2。
- 回復 CLI 回 0x80040216。在原 D365 鎖內另作唯讀匯出，完整組件、類型、步驟、影像、組織身分與指紋均等於首寫前基線。獨立匯出 SHA-256 2DBD295BAD2CBEB1110A75AA5A49213A1D03F0AA65012034264447B70E23FB08。配發清理清冊末筆為 baseline-restored，帳戶 10、申請 0、池名額 20，SHA-256 0DDC75F71FA7A05F168FE103B609D6FF333D3ACD4B116500DE6E01F353E801CE。證據保留 CLI 失敗與獨立復原結論。本窗口已釋放 D365 鎖。
- 外部協調腳本三案 RED→GREEN 後，單模型（使用者指定 ClaudeOnly）複審 Critical 0、High 0，summary SHA-256 56951EAB22423161A64F054BAF83ACB294B0BCA7E4C0FC63496DB092B4BFD2CE。後續須先讀已發布稽核欄位契約，重現固定拒絕，再針對平台附帶欄位修正及重驗。兩組織配發結果與 T01／T02 Webhook 仍待補。

### 2026-11-29 22:00 Asia/Taipei (UTC+08:00) 唯讀欄位契約與離線回歸

- 兩個測試組織已發布 metadata 實機 2/2。四欄 IsCustomAttribute、IsValidForCreate、IsValidForUpdate 均為 false，兩個 by 欄為 systemuser lookup，兩個 on 欄為 DateTime。證據 SHA-256 D0DCB3A7C12AD5272A91A73C8C3AE45CB3C295415FA0164FB5B5E82082BF8630。此次沒有讀申請、使用者資料或金鑰，沒有寫入。Microsoft 9.1 的實體參考也將同名欄位定義為唯讀。[Microsoft D365 9.1 實體參考](https://learn.microsoft.com/en-us/dynamics365/customerengagement/on-premises/developer/entities/connection?view=op-9-1)
- 兩案重現原 InvalidPluginExecutionException，含只帶 modifiedby 及四欄同時帶入，RED SHA-256 142BD5CC24B0CFD37696275F32243EAC63B9F4B1489911288620DFC36A8CB0D2。修正限已證實的四個唯讀稽核欄位。使用者 lookup 必須為當次平台執行的 systemuser ID，無替代鍵；稽核時間須符合 SDK 型別及 SQL 日期下限。這些值保留在平台 Target，授權、租戶、配置及時間仍各走原權威來源。錯誤身分、型別、日期或 caller 自填結果仍拒絕。外掛完整 95/95，GREEN SHA-256 B1273BF6210E7060333BF8AC7FCC6CEC886E8EC53F9D9688079E8BD351E12482。
- 配發重驗限定 b101 與 c101–c120，須先完成各組織同一組件套用計畫、完整守門、單模型審查與回復匯出；持 D365 鎖核對測試組織、方案指紋後才寫。配發以既有首寫前資料清冊、每列正式 ID 和獨立基線讀回復原。好牧人先解決測試組織的部署拒絕，未授權共用組態或金鑰操作。

### 2026-11-29 22:21 Asia/Taipei (UTC+08:00) 好管家首次修正後重試

- 候選 f81e3fbd0。一般測試 11,052/11,052，SHA-256 387C3F431B54D3F4567074A16CEA7BEF721CC02FFAE17DD6454FAA9F8733AA74。重基線只傳入文件差異並重跑文件守門。封裝日誌 SHA-256 081F7D47B0BFACC9AEDF9A10C4DB8986265FB65C155F3FD79480EF676AFA1DBC，部署 DLL SHA-256 A31FF92DA8844D4D7EF230F732B4F4278A4F02CCA054BC257A50ADFB3C185335。單模型（使用者指定 ClaudeOnly）核准一次受控重試，提出兩項實機觀察（當次寫入身分與復原能力），summary SHA-256 3A0A0E25155708CFCA5AD88B63183CA2247D7675D926BE9428A9F3899DA100CA。
- 原回復匯出與新備份組件等七項完全一致，鎖內讀回基線 SHA-256 B209CD96F6A32B8A4E0C1672FB131C2834F258E4CC75BA7F6A4DD36FFFDEDD9B。唯一 UpdateAssembly 套用及 verify 均 exit 0。b101 配發結果 0/1，固定拒絕由 target-modifiedby 轉成 target-unexpected（0x80040265）；未確認是哪個欄位。回復 CLI exit 1，另以鎖內讀回核對組件、類型、步驟、影像與指紋全部回原值，證據 SHA-256 573AE768E6EC56568C1E147DC352A695FD3EE490ADD82CC2B3648513D4C11230。清理基線 SHA-256 29EC75358B3EC7C698A736B754779633E90306C302B07B15052C1B4F30BC510A。執行日誌 SHA-256 AF8A9880B3D0DBDE1C502BEDDEBE8162B669B2403AA67A69747D10F5CCF1B4C1。
- construction 修正後重試額度已用 1/2。鎖已釋放。後續先唯讀辨認平台欄位來源。好牧人稽核修正尚未部署，原 0x8004852E、c101–c120 配發及 T01／T02 Webhook 仍待補。此輪未重送 Channel 登錄、未改加密狀態或 LINE。

### 2026-11-29 22:25 Asia/Taipei (UTC+08:00) 申請單管線唯讀比對

- Test 2/2。兩組織的 Create 同步步驟均含 Stage 20／rank 1／啟用／Calling User，以及兩個 Stage 30／rank 0。只記步驟執行模式、不記任何使用者或步驟 ID。兩邊已發布的 26 個平台欄位及其可寫旗標相同，含可寫的時區欄位及匯入欄位。證據 SHA-256 8BEF0DE1B70C8080351F5D3D0CFD7CE9DE1F5D3C5E0BD45A2BCD68A386CE5DB0。
- 中繼資料只能排除組織形狀與指定執行身分差異。尚需觀察本次 Target 的精確欄位及來源，才能決定是否修正；可寫欄位目前仍拒絕。沒有再對測試組織送出 Create 或改寫外掛。

### 2026-11-29 22:34 Asia/Taipei (UTC+08:00) 離線診斷改善

- 既有查詢讀回的 construction 追蹤設定是 0。前兩次固定標籤均來自同步 SDK 故障的 TraceText 投影，來源與 plugintracelog 無關。已查原配發 Create，只送 new_tenant、new_operation、new_correlationid 與明確主鍵。唯讀路徑未取得實際 Target 欄位名；架構分析 SHA-256 4F44C9B38946ADB86E8514725D00169E1D34B364FA48C83F4BE1383D7CA2EDBD。
- 只補多欄拒絕的固定診斷。最多八筆細節及截斷標籤，錯型別、可寫平台欄位、caller 自填結果及未知欄位沿原判定拒絕；SDK 投影比對完整固定標籤。外掛多欄與限額 2 真紅（5E21B01E…），投影 3 真紅（EF3C7260…），修正後外掛 97/97（7F581188…）、部署定向 52/52（B84AD57D…）。
- 保留 construction 第 2 次修正後重試，因目前只有診斷改善，未知實機欄位尚無證據支援允許。好牧人加密部署的受控回復路徑另待，無本輪實機寫入。

### 2026-11-29 22:50 Asia/Taipei (UTC+08:00) F3 診斷守門及審查

- d9aeedf52 的 Release 建置及一般 11,057/11,057 通過。建置 SHA-256 FA5BBA1E634A3681E988EC11B53015A7C328F68B6C1E071F442C3A8605B481EE，一般測試 SHA-256 99D0BFFFAC07AC2F4E60D43AB5448688EDE464B81094CF3D4B2E08F4BA7291BE。文件、編碼、方案與進度守門皆 exit 0。單模型（使用者指定 ClaudeOnly）Critical 0／High 0，summary SHA-256 160B7DA0E4D482F1C80DFBCFB616C81815BA156971A8960CC33B08CD2C6DD130。
- 已保全這輪診斷及 F0 文件核對。F3 實機仍缺，好管家最後一次修正重試保留給有證據的修正。線 B 依 02 §7 等待永豐沙箱憑據處置，測試站、T01 與 M1 的共同驗收仍待其接續。

### 2026-11-29 23:17 Asia/Taipei (UTC+08:00) 好管家主機日誌唯讀核對

- WinRM 先確認 D365APP01，只讀前次 b101 配發視窗的 Windows Application 事件。依 construction 正式 GUID 或名稱、CRM provider 以及固定故障標籤篩選後為零筆，當下讀回 CRM 主機追蹤為關閉。SHA-256 8F8B6D2000FA43C2B93C4CD8648F6AA3C5F4E843CD4AC9E591BC0B8676808784。
- 日誌並未包含這次 Target 的未辨識欄位，因此實機仍停在 0x80040265。好管家最後一次修正後重試保留，本輪無設定、組件、資料或 LINE 寫入。

### 2026-11-29 23:39 Asia/Taipei (UTC+08:00) 配發欄位候選與測試站唯讀就緒檢查

- 比對 FS 已發布結構快照與 F3 欄位守門。好牧人與好管家的 new_slotrequest 各有 43 個欄位。先前讀回的 26 個平台欄位均已對應守門分類。另有六個尚未對應的 metadata 候選：new_channelname、new_operationname、new_resultname、new_slotname、new_tenantname、new_tenantyominame。好牧人快照 SHA-256 834494BD243200BA7A610553EB3C0C47288EF3C5D1D20EFC0C6721CAD24CC7E0，好管家快照 SHA-256 A0BE2C33D5E50C079ABA53598C2178C31BBF79C795D797F7564AE88410BE92A8。六欄是相對於 d9aeedf52 新版多欄診斷的未分類項。b101 當時使用的 f81e3fbd0 只有 10 個固定欄位分類，新版另一批具名欄位在舊版也會一律記為 target-unexpected。這次仍未取得實際 Target 的欄位身分，保留好管家最後一次修正後重試。
- 固定測試站的 /health/live 回 200，/health/ready 回 503。就緒回應只投影固定失敗名稱 channels，證據 SHA-256 EECB3B06CEB1D119A8E3D7A72CDFA50AC888FD3467598DCBD8D42F73F12B5EE9、E6CA6F775DBE55984DC99DF4FA29CB33FA6DA76C0AE71D5D042E4D852F436E57。測試站目錄接線由線 B 接續，這次僅發出只讀健康檢查。
- 好牧人組件更新仍因 0x8004852E 阻擋。Microsoft 的 D365 9.1 文件指出，匯入組織後啟用欄位加密需原金鑰。維護者的測試組織回復路徑仍待確認，現有還原證據及部署額度保留。[Microsoft D365 9.1 匯入組織](https://learn.microsoft.com/en-us/dynamics365/customerengagement/on-premises/deploy/import-an-organization?view=op-9-1)

- 2026-11-29 23:42 Asia/Taipei (UTC+08:00) 主機唯讀確認固定 D365APP01、測試站 HTTPS 9443、專用集區及發布組件。現行測試站 DLL 的提交為 581abce418aa74ff239b979359bf442b8fabbb26，早於 F3 的 IFD／Channel 目錄修正 06bccebb5。集區設定未列 APPDATA 或兩個目錄鍵名。這只核對鍵名、組件版本及測試站身分。證據 SHA-256 BC15D4837A3B76C4E7306DED1004C833A09A45EEDEB5253182A4A12B0B8AE980。線 B 恢復後使用包含目錄修正的新版本，依既有部署守門接線及讀回。

### 2026-11-30 00:03 Asia/Taipei (UTC+08:00) 好管家既有故障證據複核

- 共用本機例外日誌有 23 筆配發故障，未出現 InputParameters、TraceText 或已發布六個欄位候選的技術名。本次只計算固定標籤出現次數，未擷取日誌原文。唯讀收據 SHA-256 A527F8DC59568F10B60ADE2137EB21755735E93063D7D671E53255AF49A8BE66。
- 專案 ClaudeOnly 診斷以既有收據核對，沒有可用的唯讀來源還原 b101 失敗當次的 Target。summary SHA-256 2F8554951ACA8947D09152E457134805EB042B7FDACA4D6920B907D7A78FA3B9。保留 02A §1 的最後一次修正後重試。只改善診斷輸出尚不能補足配發的實機驗收。
- 固定測試站複查 live 200、ready 503，唯讀 HTTP 收據 SHA-256 70E397F90C35BE083157948BA535F6671389B8092C6D06AD9C21B9458B3AE51E。好牧人加密回復、兩組織配發和 T01／T02 Webhook 實機仍待補。
- 這次僅更新文件。依 02A §10.3 沿用相同程式的 2026-11-29 23:50 Asia/Taipei (UTC+08:00) Release 建置 SHA-256 4352EFFB65C27282311CE9AF0595C5B632C9D791F16FF434F4FCF43639030068，以及一般 30 回合 11,076/11,076 的 SHA-256 74E790D8E225E7F905C97F221B2F79D1E2A314E4C182CA558C736D6F7720FA44。

### 2026-11-30 00:46 Asia/Taipei (UTC+08:00) T02 Webhook 驗收入口

- `b98b5b68d` 的 `Category=Live3P&WP=F3Webhook` 為線 A 專用 T02 入口。持 D365、LINE 鎖並確認固定測試站 ready 200 後，才驗 LINE token 的官方 Channel ID。只為缺網址的 T02 設定固定測試網址。讀回網址與 `active=true`、LINE `success=true` 並再次讀回端點，才算通過。
- 合成 11/11，涵蓋錯 Channel、身分重複、測試站未就緒、錯網址、未啟用、首次設定、短暫讀回 404 和 LINE 回報失敗。定向 SHA-256 283E6E201AEEB29140F5AA9D73222247E5FFC472AB92EF4322549D3B9E4D1CB9。全方案 Release 建置 0 警告／0 錯誤，SHA-256 2865B03383FFC9BC332D68515EEC277ACEC99324EF1B9B3F669C53EA3C28214A；2026-11-30 00:43 Asia/Taipei (UTC+08:00) 一般測試 30 回合 11,087/11,087，SHA-256 BFC6F141150210DEBAA680AFEFB68E22E45065579354C8CED7940D037CA8BA58。文件、編碼、方案與進度 32/32 均通過。
- 單模型（使用者指定 ClaudeOnly）Critical 0、High 0，summary SHA-256 511BAD97ECA3D26EA74B91420C902F90843FAA165A90210366915C7D4758C674。審查範圍是本次新增的兩個測試檔。只用 `Category=Live3P` 仍符合標記，執行契約要求操作端使用 `WP=F3Webhook` 並持兩把專屬鎖。回應延遲的合成測試等待四秒。
- 2026-11-30 00:35 Asia/Taipei (UTC+08:00) 固定測試站複查 live 200、ready 503，收據 SHA-256 F8C43235A720FAC2F9DEC6110D8F3ADAD87DB5C37314F68432DB59BEE1E7E4B1。本輪沒有呼叫 LINE Webhook API。T02 待測試站部署與就緒，T01 仍由線 B 負責。好牧人加密回復與兩組織配發維持原實機待補。

### 2026-11-30 01:13 Asia/Taipei (UTC+08:00) 新版 Channel 目錄的 IFD 唯讀驗收

- `9d563744b46c50f7e505629c485a018f3c14c130` 的 `Category=Live3P&WP=F3DirectoryMetadata` 在兩個核定測試組織通過 2/2。網站共用的目錄來源以 IFD 讀回好牧人營運 2／登錄 1，以及好管家營運 1／登錄 0。精確核對產品、公開 Channel 鍵、列狀態與重複 ID，僅投影筆數。證據 SHA-256 `F729C1A155AF7490AA623593D004437D785CF36E9C3861B6974C82AB93E99EF5`。
- 此輪沒有讀 Channel 密文、呼叫 LINE 或寫入 D365。目錄租約排空並歸還後，才處置獨占連線。共用診斷接收原始例外物件，檔案只寫型別、操作、程式符號等投影，不讀例外訊息。完整網站就緒、Webhook、並行配發與清理維持實機待補。
- 合成測試先有一項決定性 RED（SHA-256 `6890B41C297ED076417B046A56FF9800CC92277B45538E426A13BC65DD0B9B88`），最終 8/8（SHA-256 `01A035748273C663A0D1AA2CD928EAFFC622BEEA3B73F96166B074D54F0D0D6A`）。Release 65 警告／0 錯誤，SHA-256 `428614E566CA753CA5A330B81C882114E44A44CEC76E18E80EF199720FFE2D1D`。2026-11-30 01:12 Asia/Taipei (UTC+08:00) 完整一般 30 回合 11,095/11,095，0 失敗、0 略過，SHA-256 `4214C3D043A213654121F7C7484480B844D8E430E0C9A056A18FFC3B9E688841`。單模型（使用者指定 ClaudeOnly）Critical 0／High 0，summary SHA-256 `E6D20D25142243B3C1CEF60FC28041A68C73FD98B24D825CD9651DA87FCFDEDD`。
- 全方案守門完成後的單模型複核 Critical 0／High 0，summary SHA-256 E9A127AA2682598149986E698702F95CCF5E0F400031587B9E467218A327138D。未改程式，依 02A §10.3 沿用本節的 Release 與一般測試結果。
- 2026-11-30 01:14 Asia/Taipei (UTC+08:00) 固定測試站唯讀複查 live 200、ready 503，收據 SHA-256 E05A484A09881DB4F3BF52FC260CA5D63FA8B7C650A1B0820A70957254B45FBD。未重送配發或 Webhook，保留好管家最後一次修正後重試。

### 2026-11-30 02:06 Asia/Taipei (UTC+08:00) D365 Create 的稽核 lookup 投影診斷

- 在 D365APP01 只讀現行安裝元件的版本與 SHA，複製簽章元件到本機證據目錄。Platform Server、Platform SDK、Extensibility 與 Object Model 均為 9.1.49.24119。分析沿用本機 IL，沒有查詢或寫入任何 D365 組織、變更主機、讀取金鑰或呼叫 LINE。
- 已逐步核對 D365 內部 Create 路徑：平台先執行 PreCreate，才轉入已定義的管線。AuditingExtension 在稽核 lookup 存在且無代理使用者的分支，會設定 modifiedonbehalfby=DBNull。EntityReference 轉換保留這個鍵並以 null 填入 SDK Entity，已定義管線的 dispatcher 再把 Entity 放入 Target。先前兩組織已發布中繼資料均證明該欄為不可建立、不可更新的 systemuser lookup。若該形狀進到 f81e3fbd0，原分類會是 target-unexpected。
- 兩份組織快照中，AddDefaultsPlugin 支援的欄位型別只對應 new_operation、new_result。此配發呼叫已送 new_operation，舊診斷對 new_result 有獨立分類。查閱到的局部預設值路徑沒有解釋當次未知分類。
- 順序核對四項及已發布資料 2/2 的收據 SHA-256 `A5069D393B5ADD4EEFFCD27FAC3CA782EE52694D405D5E82899399898F14CAD3`。目前已確認可產生候選形狀的內部路徑，b101 當次外部 SOAP 請求是否走同一分支仍無證據。保留所有欄位驗證與最後一次修正後重試，等能綁定實際拒絕欄位的證據後，才按 02A §1 驗證修正。本輪未執行配發或清理。
- 本次程式樹維持已整合 c8e92666d。依 02A §10.3 沿用 2026-11-30 01:43 Asia/Taipei (UTC+08:00) 的 Release 建置 SHA-256 `A32FF4D933E6328DC24AEF19ED9623AE7E53C8BFEFA977F4B964D3C30CFB4B53` 與一般 11,099/11,099 測試 SHA-256 `283AE2C91A1A6AD3AF2B6385F3238B1AC173CA8648966E1BC593615F9869E2F2`。

### 2026-11-30 02:15 Asia/Taipei (UTC+08:00) 比對已登錄的 Create 全域步驟

- 以 F0 唯讀盤點的 Create 正式 ID、外掛型別 ID 及 FS 三組織結構驗收中兩份相關快照作精確對照。goodshepherd20 和 construction 的 Create／new_slotrequest 篩選各唯一命中。兩份快照在 F3 註冊前取得，未讀目前組織或當次請求。
- 兩份快照的 Stage 20 前均有七筆啟用的全域同步步驟。Stage 5 包含各兩筆 AutoNumberPlugin、AddDefaultsPlugin、TargetAttributeValidationPlugin，Stage 15 各有一筆 OfflineQueuePrimaryKeyPlugin。已登錄的全域 AuditCreateUpdatePlugin 在 Stage 25。已核對的 D365 MessageProcessor 順序為 15 → 20 → 25 → 30。F3 在 Stage 20，不能把 Stage 25 的稽核工作歸為 F3 收到的 Target 來源。
- 快照與供應商順序收據 SHA-256 `7A106844721254109C56F4DF406FBFE6B8C8E68B98D6F3E168DD4D2BEF513AB9`。此結果縮小外層管線候選，未證明 b101 當次走先前發現的內部 Create 路徑。最後一次修正後重試仍保留，欄位驗證維持原契約。全程無新組織資料讀寫或 LINE 呼叫。依 02A §10.3 沿用本報告前節的同程式建置與一般測試。

### 2026-11-30 02:31 Asia/Taipei (UTC+08:00) 核對早期 Create 預設值與自動編號

- 同版 D365 的 AddDefaultsPlugin 在 Stage 5 巡覽欄位。Boolean、Choice、多選 Choice 有各自的預設值處理，AutoNumberPlugin 另使用自動編號格式挑欄位。FS 結構快照只記錄 Choice 選項與欄位型別，故用原 F3 測試組織身分及唯讀介面取得 new_slotrequest 已發布中繼資料。
- 指定 Category=Live3P、WP=F3SlotRequestCreateDefaults，construction 與 goodshepherd20 均通過，兩邊回傳的預設值欄位及自動編號欄位清單均空。收據 SHA-256 97AFD6CAD1EF2ED1C87CCCDE8EC32696EFA017984A39E3340B9C1BD4F0C50A0B。這是已發布中繼資料的讀回，未送 Create、未擷取 b101 當時的 Target，未呼叫 LINE。兩組織配發、獨立清理與 Webhook 仍列實機待補。
- 合成投影先紅 3 案，涵蓋含預設值的安全摘要、錯誤名稱與重複欄位。RED SHA-256 E173B82183D05140A8200EE0FD7F6E0712B0E771E799E0996E31FE7478A423CB；F3 定向離線 87/87，SHA-256 3BD67264FB4B17E7E83D532FA94986305E81C6B4E850204F6DA6976BD5E1939D。
- 2026-11-30 02:42 Asia/Taipei (UTC+08:00)｜全方案 Release 建置 65 警告／0 錯誤，SHA-256 B7394730BA99898137854747408958CD52436B4E374453A42A97DDA636E306E3；一般測試 30 回合 11,102/11,102，SHA-256 AEF11F9C5A585BE1A690E0AAFE229869A59FD4D4F39C28D0E9D82F63FEF77974。文件 2,289/0、編碼 0 問題、方案清單 58、進度 32/32 全過。單模型 Critical 0／High 0，摘要 SHA-256 637CC39928B97DD6DC52175401ED511123ECB1ED8D0225F620B00FE184C25914。
- 固定測試站於 02:41 仍為 live 200、ready 503。第二份唯讀收據依端點公開欄位 failed 分類，唯一失敗為 channels，SHA-256 D5E098DE62A6631F1E94C0D69B536F1BCB7D75162D48E5EB7B63D850430E40A2。T01／T02 尚未驗收。

### 2026-11-30 03:12 Asia/Taipei (UTC+08:00) 部署回復離線檢查點

- 合成 SDK 先重現只還原組件時仍重寫等值映像（RED 1 案，SHA-256 8CC35E8C6722BC5C5C43817F39D51ED1A588ED93C0BF638D79119EA9C72ECFCD）。候選以同一父步驟、正式映像 ID 與完整備份投影判斷，保留實際有差異的原 ID 回復。部署專案 2,997/2,997，SHA-256 12B94A734519C605223CE19A4DA220BE3F6283A20C4246F79DF808A3949CEF30；全方案一般 11,103/11,103，SHA-256 85EEC91CF1B38257A3A8C538B0D343BB7BB08734AC032CB7920AD55C2286D649。
- 通用部署回復的兩個來源檔依 02 §5.4 保存在本機分支 cl/lane-a-f3-rollback-checkpoint-20261130，提交 9edf859df。好管家實機 0x80040216 的直接來源仍未知，這份離線記錄只證明可避免等值更新。b101 的 Target 尚待直接證據，最後一次修正後重試保留。好牧人加密回復亦待補。
- 固定測試站 2026-11-30 03:03 Asia/Taipei (UTC+08:00) 的唯讀 HTTP 回應為 live 200、ready 503，收據 SHA-256 7B3655033A812A5053CEEB53DC703346963E686016E3E3FF4E6A0E215270723D。T01／T02 Webhook 仍待驗。

### 2026-11-30 03:21 Asia/Taipei (UTC+08:00) 外層 Create 稽核條件唯讀複核

- SOAP Create 將呼叫端實體放入 Target，再交給外部派送器。內部稽核投影依 IsAudited 判定，與公開中繼資料 IsAuditEnabled 是兩個分開映射的欄位。現有的公開值 false 無法判定內部投影是否執行。b101 當次被拒欄位仍未知。唯讀收據 SHA-256 687088DC8F92A9AD7E106B6452B450E4F3987D788729378FEE0ADF2B01D8C1F0。保留好管家最後一次修正後重試。
- 固定測試站 live 200、ready 503，channels 仍在失敗清單。HTTP 唯讀收據 SHA-256 D2D2BFD924D6F33E39417EFE2890DE47A5594DE5483CB701A69C407D65A93CFC。本輪只讀本機證據及測試站健康檢查。
- 本次合併內容只有文件及進度資料。依 02A §10.3 沿用 a0c613d3c 的程式守門。2026-11-30 02:42 Asia/Taipei (UTC+08:00) Release SHA-256 B7394730BA99898137854747408958CD52436B4E374453A42A97DDA636E306E3；一般 11,102/11,102，SHA-256 AEF11F9C5A585BE1A690E0AAFE229869A59FD4D4F39C28D0E9D82F63FEF77974。

### 2026-11-30 03:35 Asia/Taipei (UTC+08:00) 好牧人外掛更新的加密依賴

- 唯讀確認 D365APP01 的 Microsoft 簽章 ObjectModel 版本為 9.1.49.24119，在本機比對組件更新流程。部署 CLI 只送 version、content 與既有正式 ID。服務端更新校驗仍會進到 RetrieveExistingPluginAssembly，用 AddAllColumns 讀現有組件。另核對服務端的組件描述查詢會在特定 SKU 與加密啟用條件下納入 password。唯讀收據 SHA-256 `734F939BDF25AD5E1EF2BE86529850FFEAED5CEBF59C737C8497490E18E153D1`。
- SQL 查詢投影若含加密屬性，服務端以當次組織 ID 取開啟加密所需的設定，缺該設定時會拋出 0x8004852E。這與既有好牧人組件更新故障及加密未啟用的讀回一致。前次沒有伺服器堆疊，無法確認是哪個欄位觸發。維護者需依核定測試組織的原加密金鑰回復程序處理，回復後先用既有唯讀入口核對加密狀態，再重產組件更新計畫及回復匯出。[Microsoft D365 9.1 匯入組織](https://learn.microsoft.com/en-us/dynamics365/customerengagement/on-premises/deploy/import-an-organization?view=op-9-1)
- 本輪無組織連線、實機寫入、金鑰讀取、配發或 LINE 呼叫。好管家 b101 的當次欄位仍待證據，最後一次修正後重試保留。依 02A §10.3 沿用 a0c613d3c 的程式守門。2026-11-30 02:42 Asia/Taipei (UTC+08:00) Release SHA-256 B7394730BA99898137854747408958CD52436B4E374453A42A97DDA636E306E3，一般 11,102/11,102，SHA-256 AEF11F9C5A585BE1A690E0AAFE229869A59FD4D4F39C28D0E9D82F63FEF77974。

### 2026-11-30 07:44 Asia/Taipei (UTC+08:00)｜F3 測試站 Channel 組態唯讀複查

- 核對 D365APP01 的專用 GoodShepherd2Test 站台及 IIS 集區。現行版 `20261128T173333Z-a2cac32a89924d38805e40086062cb3f` 的網站發行設定及 web.config 皆未配置 Channel 組織或加密鍵，該版的專用 User Secrets 檔也不存在。集區僅有兩個既有 CRM 設定，未設定專用 APPDATA 或 Channel 組態。唯讀收據 SHA-256 `A6B02FF34E07B9B9B2484E5638D2531C27F02DE8010D461535E09FA6585A24F5`、`06FC0AED79EB99C21BA655A875AEF8D141F3AB49CFF66A2B92205F428182D413`。
- 公開測試端點 live 200、ready 503，唯一失敗為 `channels`。本輪只查設定欄位是否存在，沒有讀取秘密值、變更站台、寫入組織或呼叫 LINE。待 F3 配發確認後，依 F2 既有專用組態部署流程處理，並在固定站台 ready 200 後分別執行 T01 與 T02 Webhook 驗收。好管家最後一次修正後重試仍保留。
- 本次只有文件差異。依 02A §10.3 沿用 fa54ea37b 同程式樹已通過的 2026-11-30 06:30 Asia/Taipei (UTC+08:00) 全方案守門。Release 66 警告、0 錯誤，SHA-256 `98A3029DB71C441EF14FD2C6F5589FC46A67C782C1D06A17588F941A81164806`。一般 11,106/11,106，SHA-256 `524C79D5400D3F3237CC18F74410C300789D4B903CE800E5C7282C49E289643F`。

### 2026-11-30 08:54 Asia/Taipei (UTC+08:00)｜好牧人加密恢復後，外掛更新通過、配發仍拒絕

- 使用者已在核定測試組織啟用原加密，並回報好管家與好學會也已啟用。線 A 先比對核定端點、正式名稱與 WhoAmI 組織 ID，再用 IsDataEncryptionActiveRequest 唯讀讀回 goodshepherd20、construction 均為 true，2/2。收據 SHA-256 A89FD14601BED0D3AD9FE446FDAEF31E866A982186F57443B2F6A4CD64376324。好學會是使用者回報，非本輪 Live3P 結果；不讀取或要求任何加密金鑰。
- 不使用包含教會組件的完整部署來源。復用原核定單一平台組件清冊與 f81e3fbd0 的簽章候選，重產唯一 UpdateAssembly 計畫及回復匯出，比對同組織正式 ID、指紋與唯一組件。計畫 SHA-256 D78F5F84D403624FF54DE0A6E62C7723AF03CC459EE4173D55FF24039251C699；回復匯出 SHA-256 B6430D3BC1810541BE344243499F90E273FFF43EB4CE9A8D3029D7C83EB2CD03。先前全清冊方案缺非本窗口的組件檔，只做唯讀 plan，沒有寫入。
- D365 鎖內再匯出比對首寫前基線；apply／verify 均 exit 0，組件內容也由獨立匯出確認。apply SHA-256 D8FF8985D957B10381B325AAE0951D553EAE0367D8B8AF464AA678026A8FC972，verify SHA-256 CA0262DCC68601A726404BA0BC102910C4B70A1FDCF432A80B1A447FB2E3A4DD。先前的加密更新阻塞已解除，不能據此視為配發成功。
- c101–c120 的 20 筆申請均回 0x80040265、invariant／scope-resolved／target-unexpected，實機配發未通過。配發 log SHA-256 1B82A1D056B54F001D264BA864E8B76AB3F9AD760DA2CE3303590DEE1417BB89；獨立核對資料基線已復原，清冊 SHA-256 CD0E34765464290F51645CC566EB0462BBB30274F247C6A6676ABCCBBB01FB27。外掛回復 CLI 另回 0x80040216，log SHA-256 80C9B91517F9B33BFA15892797DC692BC5898C74789D84DE643E6DCA1B4E595B；同鎖獨立讀回證實管理組件的內容、正式 ID、類型、步驟、影像與指紋完全回到首寫前，匯出 SHA-256 43696AFB38F425387D0D271ED371103E6F90824B4B3F93E670A446A1C27C4ACA。鎖已釋放。
- 這是好牧人第一次修正後配發重試。沒有證據證明兩個組織被拒的是同一欄位；保留好管家 b101 最後一次修正後重試。後續先以本輪時段和既有管線紀錄追查欄位，取得證據且滿足 02A §1 才重試；不擴張欄位白名單、不觸碰正式組織、不呼叫 LINE。本次文檔變更沿用 10eb9cb54 同程式的 Release 建置 SHA-256 DA36DE07D49C86A7049EDF214863B6AAA26261980C3EDFD91FC8085C36AC6678、一般 30 回合 11,119/11,119，SHA-256 A1905B036E16C9986516DEA85E8BE588E49573F6F3D81207A2EEA5A664FA69AE。
- 2026-11-30 08:57 Asia/Taipei (UTC+08:00) 唯讀核對 D365APP01 本輪 UTC 時段的 Application 記錄，一筆 CRM 事件、零筆對應 goodshepherd20，沒有更精確欄位標籤。收據 SHA-256 26A7E805D24BADA1C68E62B2CF67335178DE3D6A7D20F102B46DD9CC172C8C45；沒有變更主機設定、外掛或組織資料。

### 2026-11-30 09:39 Asia/Taipei (UTC+08:00)｜三個測試組織的資料加密皆已啟用

- 好牧人 `goodshepherd20`、好管家 `construction`、好學會 `association` 均在核對核定測試端點、精確正式名稱與 WhoAmI 組織 ID 後，以 `IsDataEncryptionActiveRequest` 讀回 `true`。`Category=Live3P&WP=F3EncryptionStatus` 通過 3/3，收據 SHA-256 `EA91B922F322C0EDD4A5030515B2025889CAF098B6BEB7C28BB0438216415AD1`。確認的是加密啟用狀態，不是金鑰內容或配發結果。
- 好學會只加入加密的唯讀檢查；不開放配發、清理或其他 F3 入口。離線先有 1 案因好學會不在唯讀清單而失敗（SHA-256 `1C0314DE12D508842CA3CABC6B206262381A7CD1AB45847D0001664FAA9E5B67`），修正後受影響測試 98/98（SHA-256 `4BDAF73F1875174CE9FCBCEAC8F5E331829AC48715D77B559D5BEDDB6404953A`）。
- 未取用加密金鑰、未呼叫 LINE、未寫入 D365。兩個配發案例最後一次修正後重試均保留；待有當次欄位證據再按 02A §1 執行。測試站、Webhook、配發與成功後的清理仍為實機待補。
- 全方案 Release 建置 65 警告／0 錯誤（SHA-256 `4A04C7C4A3E59003AECF8A7A23D4BD2305AB561D9A9198937675D7D0065162B3`）；一般測試 30 回合 11,126/11,126，0 失敗、0 略過（SHA-256 `16306705CDB09E8682A01F1D67E7DE711E4161D548F73FED03F4B2DBF98F58A4`）。獨立慢測診斷以 90 秒診斷上限中止（SHA-256 `21934861D32473CE0A8AAB7B60A01F81BC2789C01360F1E4ED3C9E59A366A1C7`）；這不是必跑的全方案閘門，也未用來取代全方案結果。文件、編碼、方案清單及進度頁檢查均通過。單模型（使用者指定 ClaudeOnly）Critical 0／High 0，摘要 SHA-256 `64E68D4CCDAFD0A911164394C7F914EE04662F8E2448B394C8DBD9DB46A168E1`。

### 2026-11-30 11:43 Asia/Taipei (UTC+08:00)｜F3 單筆 Target 診斷與最後重試前置

- 依 02A §15，在好牧人 `goodshepherd20` 的 c121 與好管家 `construction` 的 b101 各觸發一筆申請，從 `plugintracelog` 獨立取得同一組四個平台建檔欄位。欄位值及正式 ID 僅留 repo 外的證據。c121 清冊 SHA-256 `AFAA0A63085DFA9EA31A99CE0BB4C35672849D86BF64C7F04502CFEB88BFCA1A`；b101 清冊 `F41CCF189B2D0204609AD3BF35B88FC3FD5E072CD327417F6616332F557DF63B`。
- 兩輪皆以獨立讀回核對資料基線、組織追蹤原值與平台外掛。回復命令各回 exit 1／`0x80040216`，後續獨立匯出證明外掛完整內容、指紋、類型、步驟與映像全等。好牧人匯出 SHA-256 `AED7CF64F316E5B866148B1D75C712DBD3568108CFEE06C5765B3C9DCB4541B5`；好管家匯出 `5B186E19EB90A48D64F9F3D0780C4981F61A02974368C4176398920013437EF6`。兩輪皆為拒絕診斷，保留各自一次修正後配發重試。
- 兩組織的出站申請使用相同三個業務欄及預先存證的正式主鍵。兩組織追蹤與已發布中繼資料吻合，並由同版 D365 9.1 `InjectDefaultsExtension` 建檔分支及 `AuditingExtension` 投影佐證。平台組件唯讀分析 SHA-256 `E7BFF2FFD874CF03E8AD4DA075DEE3AF67044EA590DFBCE9EC9E59D18327FC20`。守門只接受完整、無代理、同組織且為 Active 預設配對的 SDK 型別組合；任何偏離、部分同名欄位、未核定 caller 欄位及自填業務結果仍拒絕。值不參與租戶身分、權限或配發。
- 複現外掛誤拒的兩案先紅，原例外 `InvalidPluginExecutionException`，SHA-256 `57ED0F102EF245A0427D86F8BF6E3F26CCA0E178671630C4AD60BFBB9EA3FF71`。外掛定向 108/108 轉綠，SHA-256 `3C63D3C6D81CCF1BBCA1F7B44A641A09053317C4174A491E0C9E45AEB32745FD`。實機工具新增既有正式 ID 與首寫前 SHA-256，兩個合成案例先紅，F3 部署定向 94/94 轉綠。每輪正式重試持 D365 鎖，重產精確單組件計畫與完整組件基準匯出、保存 SHA-256，先 apply／verify 並比對簽章內容，再執行一次原 F3 Live3P。失敗就對帳資料與外掛、只回復精確候選，最後獨立讀回基線。

### 2026-11-30 12:11 Asia/Taipei (UTC+08:00)｜兩組織最後一次修正後配發與清理

- 依 02A §1 使用各自最後一次修正後重試。候選 4a7eed728538d60085ff48755c6eff79c1412575 的簽章套件 SHA-256 745D07BABE29CCB0620B06EA946C4ECA6BA68FB36433389582DC0F9492E49C16。各組織持 D365 鎖、先保存新單組件計畫及完整回復匯出，apply／verify 和精確簽章讀回皆通過。
- 好牧人 goodshepherd20 於 2026-11-30 12:08 Asia/Taipei (UTC+08:00) 驗得 c101–c120 共 20/20 筆、正式名額皆不同。清理後租戶、申請單、Channel 與 40 個名額回到基線。計畫 `E5E103578AAAEB1274B5736512EB500DC3BC0FA8D342FA231DD3E17660054D13`，首寫前匯出 `8BCE25D8B0BA5C0CD3D3BB80D538F04C40D49BD9D1EEBC250802F6BF56C391C8`，配發測試 `2DEA1015EF660C34C1AC500B23277E06F59F40019692B3FF9908DB6C57C8E87C`，資料清冊 `0F66C4DF8BDB0994D901BABAABAF992266F22DF41EFE3E04633194141373A145`，外掛獨立讀回 `A7A362F2D7AD396EB4C09AB602A0C6F288129EC65194A8D98BB9E00638E1EC9E`，驗收收據 `8E189BEA0CC743CA1D9F969B9E8893458011FAA88A49F2E0ABA0C29BDE04826B`。
- 好管家 construction 於 2026-11-30 12:10 Asia/Taipei (UTC+08:00) 驗得 b101 配發 1/1，只用 GoodButler。清理後租戶、申請單、Channel 與 20 個名額回到基線。計畫 `F5552D7C052A3825360D8309AA49D1BE8456FE9714BB2CDF2B625726EB3137C0`，首寫前匯出 `5EAA71CDC622D997AF790F88B9869D5E850049EC3F2E14AC11D573F72E357701`，配發測試 `1AE41A7835BD3C8D11E0F761A5C17DBB700EB114EE3DFEA1C66475A0616C205B`，資料清冊 `0647C0F9033E9DC6D74DE51F34D25C3FFF93FB4043E9B3E659D2BA4714CED72E`，外掛獨立讀回 `083EC5F5547A9D1509CC230A45A00F6BE2EBBDE0E4138F8647E3486530F4DDE8`，驗收收據 `853B13312DA8BCF63737797FA12CE0C48E8499C21EDD1E646B3DE17C91EA8EF6`。
- 與整合 1a23e9774 同步後，Release 66 警告／0 錯誤，SHA-256 CB930E0133BE294F9A1BDAD9C88418395152C948FBFFBA0AFFF3212489E1C800。一般 30 回合 11,142/11,142，0 失敗／0 略過，SHA-256 C0AABCB3EEBE428F0A8C9DE46785958E234FDF5754F06CA3F92C5E0EE1602F96。文件、Changed 編碼、方案與進度 32/32 皆通過。單模型（使用者指定 ClaudeOnly）Critical 0／High 0，摘要 223F7E02CBF42861C4722ED5665051C4B768D7DBF20CD0113F1E83D4EB1F377A。本次送合併的純文件變更依 02A §10.3 沿用上述同程式樹建置與一般測試。
- 兩輪資料鎖均釋放，未呼叫 LINE。兩組織配發與精確清理可交接 F8。F3 待補項為測試站就緒、線 B 的 T01 與線 A 的 T02 Webhook。兩輪測試使用的清冊及欄位診斷值留在 repo 外。

### 2026-11-30 13:44 Asia/Taipei (UTC+08:00)｜斷電重啟後讀回

- 持 D365 鎖，先依固定測試目錄及 WhoAmI 核對三個組織，再以既有 F3EncryptionStatus 唯讀查加密。Live3P 3/3，goodshepherd20、construction、association 全為 true；日誌 SHA-256 9D9565FFD6A4C3D1D0DC260A685067B7D610A20D8D73B7B90E21A1013DAF088E。未取得或讀取金鑰，未寫入組織；本次不重跑配發、外掛更新或清理。
- 固定站 live 200；13:44 的獨立 ready GET 為 503、no-store、僅 channels，分類收據 SHA-256 2A1F93D7F694544D79F81BDB4E51FC7FBB1C1E237B6F0F09092647F4E8A7FDFF。T01／T02 Webhook 未驗，仍待固定測試站就緒。

### 2026-11-30 15:01 Asia/Taipei (UTC+08:00)｜固定站就緒後的 T02 讀回

- 線 B 部署固定測試站後，線 A 獨立 HTTPS GET 兩端均 200，收據 SHA-256 539DF13A0BCFB8D1B57A3D23A0B8A6304EC087A4A2342FA78983057816A39BEA。線 B 的 T01 讀回網址正確但未啟用，沒有送 T01 Webhook 測試。
- 14:56 持 D365／LINE 鎖跑原 F3Webhook，測試站就緒及 T02 身分已通過，入口在 endpoint-state 停止、未送 webhook/test。原收據 SHA-256 6AC40F269854ACA6769A5B73E322066AA829F77995B62D37974A024FCD4DB676；鎖已反序釋放。此錯誤類別本身不能區分首次設定後讀回或原有配置，沒有用它推定網址是否在該輪寫入。
- 15:01 增設獨立唯讀診斷，只核對固定測試站、T02 token 身分與 LINE 端點配置，不設定網址、不送 Webhook 測試或推播。實機 1/1，exists=true、exact-endpoint=true、active=false，SHA-256 6552A67E2492672379798D2467B2B0F08C0BA6A3DEEC3ED72AE2DCB8798D6839。兩處缺入口先 RED（A7EB4CA5882D1F6FD649769CB2079E08360D70A1BEDCEE2BEE98F22A72398882）；原協議與唯讀定向共 17/17，SHA-256 B2724BBA4BB5263A7A92C7340FDA396BFD40FC5AF144B86F9F2B9F32541CC8FB。
- 實機待補：由有權限者只在核定 T02 的 LINE Developers Console → Messaging API 開啟 Use webhook（網址已正確，不改網址、不重新發憑證、不操作正式 Channel）。依 02 §6 記在需要你協助；啟用後先唯讀確認 active=true，再由線 A 持鎖跑原 F3Webhook，要求官方測試 success=true 及最終讀回。T01 仍由線 B 驗收。先前配發及兩輪清理不重跑。

### 2026-11-30 15:22 Asia/Taipei (UTC+08:00)｜T02 唯讀診斷審查及本輪自動閘門

- 單模型（使用者核准 ClaudeOnly）：Critical 0、High 1。High 認為唯讀診斷需持 D365／LINE 資源鎖。經對照核定 02A §8 第 1 點，唯讀不需鎖，且明列 LINE GET；本診斷只做測試站 health GET、核定 T02 的權杖歸屬確認 POST、T02 endpoint GET，不變更資源，故此 High 不成立。未為通過審查而擴大互斥。審查摘要留於本機 .ccg/dual-model-runs。
- 審查的低風險觀察指出此診斷測試只要成功輸出 active=false 也算測試案例通過。這是狀態讀取，不是功能驗收；輸出明列 exists、exact-endpoint、active，90 仍維持實機待補，只有 active=true 才執行原 F3Webhook，故不將測試程序綠燈當成產品通過。
- 全方案 Release build exit 0，SHA-256 B9B4470C4C5F3AC4BEF99BDB51C51093C19C520B62C8CFDCD29367D556885CB3。一般測試首次平行 MSBuild 子節點 MSB4166 中止（log 9B082C70…）；改用單節點完整重跑 exit 0、各套件 0 失敗／略過，SHA-256 D6B21467715D6669A6D43601A017972825D878C5234B18C1264A2F911020C88E。文件、編碼、方案清單、進度 32/32、JavaScript 語法及差異檢查皆 exit 0；詳細 log 在 repo 外 evidence/f3-t02-readonly-gate-20261130-150341。
- 實機仍待 T02 Use webhook 啟用與原 Webhook success=true。T01 由線 B 負責；F5 SQL 寫前條件未通；不把本輪唯讀結果寫成 Webhook／推播／手機驗收。

## 2026-11-30 17:47 Asia/Taipei (UTC+08:00)｜T02 Webhook 實機驗收完成

- 在已確認的核定測試站與 T02 Channel 上，唯讀 Live3P 核實固定端點相符且 `active=true`，T02 token 歸屬與 `/health/ready` 前置通過。唯讀 log SHA-256 `8BA7952DFF73DDDF4520FBD495E3318170EC125A2D27B565B6A5644142E5353F`。
- 依 D365→LINE 取得兩把 F3 鎖後執行 `Category=Live3P&WP=F3Webhook`，測試 1/1 通過；該入口只有在讀回固定端點及啟用狀態後才送 LINE `webhook/test`，要求 `success=true` 並於成功後最後讀回端點。log SHA-256 `30B13A13F04431D2584810070C2DB6A0EA6BE1C12FEABFED33DD89E647303F65`。
- LINE 與 D365 鎖已反序釋放。未送一般推播、未操作正式 Channel；T01 webhook/test 仍由線 B 驗收。Channel 名額配發／清理不重跑。

### 2026-11-30 18:33 Asia/Taipei (UTC+08:00)｜F3 線A實機範圍結案

- 好牧人 c101–c120 並行配發 20/20、好管家 b101 配發 1/1 及兩輪精確清理均已於 12:08／12:10 完成並讀回資料基線；T02 的唯讀前置、webhook/test success=true 及最後端點讀回於 17:47 完成。沿用原報告中的各自驗收收據，沒有重做配發或清理。
- 依使用者本輪指示結案線A的 F3 實機範圍；02A §5 將 T01 webhook/test 分派線B，本次只記為「線B待驗」，不宣稱已通過。此為當時的線 A 結案範圍（T01 最終結果見下節）；整體目標仍進行中，M1 與其餘工作包未結案。

## 2026-11-30 19:42 Asia/Taipei (UTC+08:00)｜F3 全項實機結案

- 線 B 已於 2026-11-30 18:53 Asia/Taipei (UTC+08:00) 驗收 T01 webhook/test 1/1，success=true／statusCode=200，最後端點精確且 active=true；收據 SHA-256 20D66150CD64DBF97102470B230B521D4434E93C00F1C3C6EA790C8730A1BA02（整合 3c1cb07e6）。 線 A 不重跑 T01；引用線 B 已整合的 F2 報告。
- 此證據與本報告已通過的 T02、兩組織配發及清理、三測試組織平台外掛部署、四筆 Channel 讀回一起完成 F3 Step 6。手機畫面仍屬 M1，未在本包宣稱已驗收。
