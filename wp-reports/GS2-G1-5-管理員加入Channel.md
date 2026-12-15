# GS2 G1-5 管理員加入 Channel

## 2026-12-11 16:59 Asia/Taipei (UTC+08:00) 邀請失敗窗口併入管理員綁定交易

線 A 保全整合工作樹中 Greeting／Members 的七個 A-owned 程式與測試檔，提交 fc3a8d15537b0f06a20803c0922ca876383e315a 已推至 origin/gs2/lane-a-r1-integration，遠端讀回 SHA 相同。管理員邀請文字入口只交付已驗回執，邀請耗用、同 Channel／主體失敗摘要清除、Contact 綁定、角色指派、帳戶 RowVersion CAS 及唯一稽核由同一 ExecuteTransactionRequest 擁有；同一 scoped D365 邀請服務同時提供一般發碼與管理員分派介面。GreetingCompositionTests、D365AdminBindingStoreTests、InviteRedeemTextHandlerTests、Offering 離線測試定向合計 73／73 通過，無失敗或略過；文件守門 3,337 檔零失敗，修改 C# UTF-8 無 BOM／CRLF／檔尾 CRLF 與 git diff --check 通過。gs2-merge.lock 不存在。未連 D365、LINE、銀行，未執行 LiveGS2；管理員交易的 goodshepherd20 同案建置／讀回／併發／精確清理仍未完成，G1-5 維持進行中。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 00:41 Asia/Taipei (UTC+08:00) 續作驗證

完整 Web.Tests Release 2,347／2,347 通過，零失敗、零略過；其中 CompositionTests 31／31、`D365AdminBindingStoreTests` 8／8。新增 `LaneAProtectedRoutes_AnonymousRequestsAreRejectedBeforeUnavailableServices`，使用既有 `GoodShepherd2TestHost` 的完整 Program/Kestrel 管線，逐一請求課程、管理員邀請、奉獻、場地、帳務及試用生命週期入口，六個匿名請求皆回 401／403，且案例後 SDK 租約與推播呼叫皆為零。全套測試中的 `TestHostLifecycleTests` 另驗 Host 停止、loopback 埠釋放、租約收還相符及暫存目錄刪除。文件守門檢查 3,258 檔、零失敗；修改的 CompositionTests.cs 為 UTF-8 無 BOM、CRLF、檔尾 CRLF；`git diff --check` 通過。

此回執只證明真實 HTTP 路由在匿名邊界先拒絕請求，以及 Host 資源排空，不代表 G1-5 D365 交易、帳戶 CAS／更新管線、F3 改派競爭或 F12 精確清理已通過。未連 D365、LINE、銀行，未執行 LiveGS2 或部署。G1-5 仍進行中；F12 同輪原事件與清理清冊、LiveGS2 回執及外部雙模型審查仍待補，外部雙模型審查因供應商額度不足未完成。

## 2026-12-08 20:18 Asia/Taipei (UTC+08:00) 續作狀態

狀態：進行中。`D365AdminBindingStore` 僅在固定 `goodshepherd20`、Dataverse manager、F3 `MenuJobChannelAuthority` 與 F4 `SchedulingOptions` 可解析時註冊 `IAdminBindingStore`。資料端重驗原邀請、教會、Channel、用途、期限、原事件及主體摘要，依同教會 LINE 綁定鍵查 Contact 並核對 `admin` 角色與唯一稽核。交易首項現在以帳戶 `new_channelslot` 同值更新搭配帳戶 RowVersion CAS，與 Contact 建立／綁定、邀請 RowVersion 耗用、角色指派及稽核同處一筆 `ExecuteTransactionRequest`。F3 改派若先提交，版本衝突會回滾整筆兌換。成功兌換會推進帳戶 RowVersion 並觸發既有更新／稽核管線，這是跨程序序列化的明確副作用，仍待 LiveGS2 驗證。

新增 RowVersion guard 的離線測試，驗原 slot lookup、`IfRowVersionMatches` 與無效版本 fail closed。新一輪 Release 定向驗證尚未完成。首次重跑時 G2-6／G4-1 其他工作者的測試檔仍在編輯，編譯因 `FakeOfferingAuthorityStore` 與 `D365BillingAuthority` 尚未完成而停止；舊 42／42 為 CAS 變更前結果，不作此版通過證據。外部雙模型審查因供應商額度不足未完成。

2026-12-08 19:56 Asia/Taipei (UTC+08:00)｜嘗試既有唯讀 `LiveGS2` 測試 `AdminBinding_D365Readback`。測試在 4 毫秒內因 coordinated G1-5 test round 未提供完整輸入而停止，未取得 D365／LINE 鎖、未載入連線組態、未連線、未查詢或寫入資料。錯誤為固定訊息 `The coordinated G1-5 test round is incomplete.`，不列實機通過。

G1-5 仍未完成。F12 同輪原事件與清理資料尚缺；LiveGS2 `AdminBinding_D365Readback` 在連線前因測試回合輸入不完整而停止。帳戶 CAS 的 SDK request-shape 測試已新增，但測試專案目前尚未完成新一輪編譯與執行，也沒有 goodshepherd20 回執驗證帳戶 RowVersion、既有更新管線及 F3 改派競爭。未做 D365 寫入、LINE 連線、推播或手機操作。CX-024／CX-026 的既有結構回執不替代本輪交易讀回。

## 第一輪結案（05 §2）

2026-12-06 15:25 Asia/Taipei (UTC+08:00)｜狀態：自動測試通過（實機待補）。01A 六項具名邀請案例在 Core 雙目標各 6／6。同 Channel 兩教會以真實 Kestrel 與合成權威回執並行驗證，B 錯案讀回被拒，原邀請重播只接正確教會的原宮格。Web 定向 39／39。Release 完整方案 32 組 13,688 項全過，建置 0 錯誤、68 警告，兩個核定 LocalDB 零殘留。測試候選 396c692938b205b6376a241971ae2f4e3e702161；已整合程式提交 bce46d7786904fdcf7dde58efbf46128a511c912（程式與測試檔逐檔相同）；TRX 摘要 C:\ProgramData\SpeechMessage\evidence\gs2\G1-1\lane-a-resume-20261206-125348\g15-r1\cx033-synchronized\full-verification.json SHA-256 7FD2780DCCCAE89598E7151F5DC10385605CD5DA0867D1AA60A7BBBC92F944CB。

### D365 結構讀回

GS2-C-R1-CX026-READBACK-001。線 C 在 goodshepherd20 以已發布 SDK 核對 Contact 綁定鍵、邀請原 Channel Lookup、原作業、主體摘要、一個衍生欄、雙端 Lookup 關聯及 Active 唯一鍵。首次 apply 在顯式發布前回 1，線 C 保全原結果，隨後已發布與工作中來源等值，獨立 phase 驗證及舊批次複驗均回 0，前後只新增比對 1／1。讀回 `C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-cx034-20261206/cx026-live-apply-20261206-142333/readonly-verification.json`，SHA-256 `DEEFB185CE76F6136162DCB39F1D44872D587FFFF82627333449A5AE22C167D1`。

### 實機待補

第二輪追蹤 R2-A-008～012、016。待 T00、CX-009 兩張核定 T01 公開 PNG 與官方同一 Channel 映射、原站權限、CX-024 正式交易與三種手機情境。T01 素材由維運交付。正式交易驗原 webhook 事件、正式邀請、同 Channel 多教會歸屬、有效 F8 及唯一稽核，同一次提交須讀回邀請耗用、Contact、有效角色及一次稽核，再接原宮格。合成測試證明消費端守門，這次只取得已發布結構讀回。外部雙模型審查因供應商額度不足未完成。高風險授權、首次兌換及正式同交易仍待外部安全審查。

### 暫定

【暫定】已採 CX-024 的既有建議並以 GS2-A-R1-CX024-001 通知 B、C。線 A 消費端沿原案件、原事件、原邀請與同教會有效角色的權威回執，任一缺證時保持拒絕。正式交易確認與回覆遺失原案唯讀續查列第二輪。

## CX-024 管理員邀請兌換

- 2026-12-06 08:50 Asia/Taipei (UTC+08:00)｜CX-026 接線 C 08:47 的離線部署入口證據。重算計畫與 TRX 雜湊，核對 goodshepherd20 的四欄一鍵及各自方案納入，共 10 項，定向 128／128。新欄為 Contact 綁定鍵及邀請的正式 Channel Lookup、原兌換作業、LINE 主體摘要。正式入口仍待審查，之後須由線 C 以當輪匯出重產、確認 SDK 欄位預設值與 Lookup 衍生欄，並在發布後提供欄位稽核及鍵 Active 回執。本輪無 D365 連線或寫入。回執 G1-7/cx026-entry-review-20261206-0844/review-verification.json，SHA-256 1DA5FAC1B3317472A1E6CA573E56646411E2A9031122DC6B9D231DFFC7BD36C2。

- 2026-12-06 08:44 Asia/Taipei (UTC+08:00)｜CX-024 兩個讀回拒絕案例已納入隔離三線樹 75352834e16f。Web Release 1,732／1,732，零失敗及略過。回執 G1-5/cx024-three-lane-candidate-20261206-084250/summary.json，SHA-256 E94F2D9F0639D93F22FDCE6AD484BDBD8BA0F110B665FC23300302B1E7A7CF14。此次只有本機隔離驗證，臨時工作樹已移除。CX-024 共用交易核定、CX-026 結構發布及 G1-5 實機仍待。

- 2026-12-06 08:39 Asia/Taipei (UTC+08:00)｜CX-024 以同一正式 Channel 注入異教會邀請，另注入正式邀請由不同 Contact 兌換。兩案均拒絕，並在取得任何配發、Contact、角色或稽核前停止。Web Release 定向 38／38，回執 G1-5/cx024-readback-isolation-20261206-083820/summary.json，SHA-256 25D40308CB87BBC8EE8986D932652386D3C7708759AB81C26B398DC81EC06BE8。本輪驗證的是綁定後讀回守門。首次無 Contact 的教會定位、持久交易、回滾及實機仍待。外部雙模型審查因供應商額度不足未完成。

2026-12-06 08:31 Asia/Taipei (UTC+08:00)｜已核對 GS2-B-CX017-ADMIN-TXN-CR-001 的使用者採用紀錄，以及線 B 的 GS2-B-CX024-REVIEW-001。共用交易已登錄待 01 §3 審查與審後核定。線 C 的 GS2-C-CX026-030-HANDOFF-001 另確認 CX-026 的測試結構窗口，範圍為 goodshepherd20 的 CR-A-007／CR-B-003 四欄一鍵與方案納入。已發布欄位、Lookup、稽核、鍵 Active 與執行權限仍待回執。

- **原事件**：線 B 候選 `e72d2c7f4` 的文字入口以已驗 Webhook 的 Channel、教會和原 `webhookEventId` 等資料導出伺服器作業 ID。`InviteRedeemRequest` 帶作業 ID，現行 `InviteRedemption` 無此欄位。受審契約須讓同一作業連回原事件，回覆遺失時以原範圍唯讀查證。
- **正式邀請與同 Channel 多教會**：現行入口先以 Channel 與 LINE 主體定位教會，解析器此時尚未收到邀請。首次無 Contact 時，單靠 Channel 無法判定教會。依線 B 交接，待審方案以正式邀請的唯一雜湊讀回原教會與原 Channel，再驗目前有效配發、LINE 主體、授權與邀請列版本。核對其中任一項失敗時，驗收要求零兌換、綁定、角色或稽核寫入。
- **本地已驗證**：隔離候選 `32c8c1b99` 的 Web Release 定向 36／36。合成 SDK 核對原邀請 GUID、作業識別、同教會及 Channel、已耗用邀請、Contact、有效管理員指派與唯一稽核。宮格案例驗證同回執重送沿用原作業、無有效綁定時零派工。回執 `G1-5/cx024-lane-a-baseline-20261206-082610/summary.json`，SHA-256 `20B7D0621B6F1897B8E4994A201EBCD605AE5E485751BBD2F4BE7A4686914670`。
- **待審查及實機**：按線 B、C 的核定介面接線後，以同 Channel 兩教會且首次無 Contact 驗正確歸屬及異範圍拒絕，再驗同事件重送、回覆遺失唯讀續查、交易中斷四項一起回滾。邀請耗用、Contact 綁定、有效管理員指派與唯一稽核四項讀回齊全，才接續原宮格。本輪未執行 D365／LINE 或正式交易。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 02:05 Asia/Taipei (UTC+08:00)｜線 C 的三線組合樹 `c00b4d58d3ae` 串行 Release 全方案 32 組、13,411 項通過，零失敗及略過。建置 0 錯誤、68 則警告，次要文件、編碼、方案、M2 基線及進度守門通過。原回執 `M2/cx013-combined-gate-20261206-014750/test-summary.json`，摘要 SHA-256 `7677CF692FB1ADCB9CC71E574D56E0502C29E9CB501BACD324507B9ADD737D86`，測試 SHA-256 `F751AF746793A008A935ACF4E2199D3A09A0B82FF217B4B811FD60F6E8F7E557`。線 A 五包另以固定測試產物列出 10 個 `LiveGS2` 案例，回執 `G1-5/integration-candidate-16bc2952f/all-g1-live-inventory.json`，SHA-256 `DBFA4DF4E995B70916C7D0B00681493365627F24C6C042036D4D971F8DD4F688`。G1-3 的永豐沙箱三種結果另待銀行權威回執。此次僅探索測試名稱，不新增實機證據。指定組合未推送，仍待整合工作樹清理及實際 HEAD 驗證。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:54 Asia/Taipei (UTC+08:00)｜整合候選 16bc2952f 的 Release 全方案串行 32 組，13,359 項通過、零失敗及略過。Web 離線 1,213 項。 建置 0 錯誤、68 則警告，檔案說明 2,784 份、異動編碼 36 檔、進度頁 28／28。兩個 G1-5 LiveGS2 只列出名稱。回執 `G1-5/integration-candidate-16bc2952f`，建置 SHA-256 `E0E40B740AB2B67D904D745FFBC0D4B4EF66309799839438C48D529D628214CA`、測試 `FAB03B4B920649C5E165CA94536C0E4BD1BC803D86992854D07C3BCC3038E3B3`。依 GS2-C-CX013-THREE-LANE-PREFLIGHT-002 與 GS2-A-CX013-THREE-LANE-RECONCILE-005，以 B 7cdfbe108、C 5f52237bc 做直接組合，與線 C 逐批疊加得到同一完整 Git 樹 c00b4d58d3ae，逐檔零差異。樹比對回執 SHA-256 `058C2F7A56453F3195D552DBD120C04BEC614947F5E5833EE0B57E44B627799C`。線 C 同一組合樹 Web 定向 792／792，三線全方案由線 C 續驗。本輪未合併或部署。實機仍待 T01 公開素材、T00、CX-017 持久交易與權限。整合待清理通知，再以實際基底核對。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:43 Asia/Taipei (UTC+08:00)｜前版獨立候選 `ab3ee557e` Release 建置 0 錯誤、68 則警告，全方案串行 32 組、13,358 項通過，零失敗與略過，G1-5 實機案例只探索名稱。回執 `G1-5/integration-candidate-ab3ee557e`，建置 SHA-256 `81C2932158EDE40237F8B125E1F356683854EEA4D81EDFB46558FFFE7A057BC9`、測試 `0B9468A82B24244F2A0F28A86596746C6BE34B3F76123226253C2A3F3411F021`。新版候選 `16bc2952f` 納入後置註冊修正，29 個程式與測試檔逐份核對線 A。依線 B `GS2-B-CX013-INTEGRATION-PREFLIGHT-001`，以新版獨立候選與 `7cdfbe108`、`2bae87b45` 作 Git 樹預檢，三線組合樹 `e81668aa21d6` 無衝突，各線進度與線 C 三列清冊相符。回執 `G1-5/integration-candidate-16bc2952f/merge-preflight.json`，SHA-256 `9C9F480710881784E395E0018E95740CE5AA7F13420259803297F26CB17F81D7`。合併預檢只涵蓋指定提交，正式整合與實機仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:34 Asia/Taipei (UTC+08:00)｜回 `GS2-A-CX009-T01-DESTINATION-002`。以真實 Program 組合及最終容器注入合成的後置持久服務，原版重現通知未註冊。更新後線 A 在三線登錄完、唯一依賴容器建立前核對服務描述子。確認首次通知及唯一管理員用途均可解析，缺 T00、持久服務或錯組織的案例維持停用。僅使用合成依賴，組合與解析零 SDK、排程、發碼與推播。定向 99／99，Web Release 離線 1,213／1,213。回執 `G1-5/cx009-lane-registration-20261206`。重現 SHA-256 `69A534B02F2AC3CE960E484B74D67AE34C23E96D67A3CB5522A9E37585E655E6`、定向 `93F1A908C186EEB7D24D5669C7BF82450B051F0847BDD91E60E443C74373985E`、Web `53C2084EFD14178387FB969F936EF93CD66326BE2D54AD4ADB4CF25F4F901FE3`。現有正式接點及資料仍需線 B、C 交接，未執行 LINE、D365 或 LiveGS2。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:25 Asia/Taipei (UTC+08:00)｜CX-009 接 `GS2-A-CX009-T01-QR-READBACK-001`。CX-009 已接部署核定的公開 QR 設定，以目前 F3 數字頻道與官方網址比對，並正反核對正式案件 Lookup。線 A Web Release 離線 1,212／1,212。測試 Host 確認資料完整才註冊首次通知，缺 T00、邀請／綁定接點或異組織則保留停用。合成案例核對同一案件申請人的一次發碼及交付，異公開頻道或映射零帳戶讀回，非測試帳戶、異組織、錯 Lookup 或反查不符均零發碼及推播，租約全數歸還。部署時須先用同一 T01 的兩張公開 PNG 和官方加好友網址通過具名讀回，才將數字鍵與對應 `OriginalUrl`、`PreviewUrl`、`FriendUrl` 放入 `GoodShepherd2:Onboarding:AdminInviteQr`，另核對線 B 的官方 URL 對應。本次只用合成服務，沒有下載素材、銀行、LINE 或 D365 操作。初次擴大定向篩選曾選到一個實機案例，因缺交接值在連線前停止。複驗明確排除 LiveGS2，定向 97／97。回執 `G1-5/cx009-configured-source-20261206`。重現 SHA-256 `E8BE1E99723B3126E335B6328D479AA197473BE9075650CAE979BE546F224824`，定向 SHA-256 `5884799AF79558D33AEA5C14256DDA06B2EF9EC3B28CED05423F87632EEA9FCA`，Web SHA-256 `89AB132230893B7F2D05EBF19DB8B8F15E7EE38B34706C0AC04E847F9F484307`。實際素材、T00、持久發碼與兌換、CX-017 及正式驗收皆待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:01 Asia/Taipei (UTC+08:00)｜整合候選 eda0a53da 的 Release 全方案串行 32 組，13,345 項通過、零失敗及略過。Web 離線 1,199 項。 Release 建置 0 錯誤、68 則警告，Core net462／net10.0 均有建置輸出。27 個程式及測試檔逐一核對與線 A a12ffb286 一致，90 只動本線三列。01A 五包的 36 個驗收項已核對，31 項有同名離線測試，另有雙目標建置守門。雙教會名額、信用卡拒絕與取消留有合成結果，實機待補。信用卡成功待 CX-023 書面幣別證明。另執行 Web 29 項與 Core 兩個測試目標各 26 項全數通過，兩個 G1-5 LiveGS2 只探索名稱。回執 `G1-5/integration-candidate-eda0a53da`。建置 SHA-256 `EDEF0A6232DA2E24EEB8243A08938DDCFF37313F99249AD29E61D6308713C685`、串行測試 SHA-256 `906126BB66687D6C31ACA4DDE0013DF49A0A75D66F9D0ADCB670F7FBEC38D622`、逐項驗收 SHA-256 `FFFB08161500C9F5D0DA6293C315AF5FEFC0A4AC6CD2EDD5FD122D8FFD05E17A`、來源範圍 SHA-256 `936324101C943ED752140AFAC443111A73E925BE1409F70BF86F29C04C24C749`。整合仍待線 C 清理通知及合併前依基底重驗，G1-5 實機與手機尚待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 00:43 Asia/Taipei (UTC+08:00)｜CX-009，接 GS2-A-CX009-T01-QR-READBACK-001。合成 F5 回執查詢期間改派名額、改綁案件或更換正式 Messaging 數字鍵。修正前三案各已發碼一次，後續才攔下推播。發碼前與交付前現沿同一案件和原名額各重讀一次權威範圍。修正後三案皆零發碼、零推播，既有發碼期間異動仍零推播，所有 SDK 租約皆歸還。定向 67／67，線 A Web Release 離線 1,199／1,199，文件 2,783 份、兩個 C# 異動檔編碼及差異檢查通過。本輪只有合成 SDK 與 F5，正式發碼仍待 T01 公開素材、T00 與持久接點。此處重驗是呼叫前防護，CX-017 的正式同事務與並行驗收仍待。回執 G1-5/cx009-preissue-scope-20261206，重現 SHA-256 `E0CA74E41B4425B7165C1CE4B049AA8F4D92EB7D975E2A221D4393064DE76B5E`，定向 SHA-256 `BB7B35D9C1CE520E979736D8AEE56DCAD9E122F54ABDD40F36E92D42A9DF7FC2`，Web SHA-256 `C7D2B08DB1A047EEEEEA3B27E7C32D0157F27CD63D979BBD0C38A6FD64FC95CC`。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 00:29 Asia/Taipei (UTC+08:00)｜整合候選 eb4f64e12 的 Release 全方案串行 32 組，13,342 項通過、零失敗及略過。Web 離線 1,196 項。 在獨立工作樹以遠端 `88e109a23` 為基底，G1-3／G1-5 的 26 份程式及測試與線 A `8126bd399` 逐檔相同。Release 建置 0 錯誤、68 則警告。與上輪比較，多列一則既有共用檔案的 CS8632，該檔在遠端基底與候選的內容相同。另驗 65 個方案專案唯一、進度頁 28／28、LIFF Node 154／154、2,783 份檔案說明及 32 個異動檔編碼。總覽及線 A 頁均渲染並確認頁首無紅色警告。`AdminBinding_D365Readback` 與 `AdminInvite_PublicT01Qr_OriginalAndPreviewMatch` 只探索名稱。回執 `G1-5/integration-candidate-eb4f64e12`。建置 SHA-256 `35317935AB4E50E2287C76E8A6B6A74103052000864A498D3EAEA859AC87034F`，串行測試 SHA-256 `B7BF30FE966C9B0F8C67142D4443ED370FAC888CD54D2BB1A999242D4B828524`，來源範圍 SHA-256 `B41EA0D44F25D32C967228479D8B17B24F723E35200DB0B1B4BD401BE7E15D95`，瀏覽摘要 SHA-256 `2920B0C197E244974007756B18BA75E3EDC6B33B6883E2FAE0D9206C1C90C3ED`。本輪沒有實機操作、部署或合併。等線 C 清理通知及整合基底核對，CX-009 等核定素材，CX-017 等交易、權限、欄位發布及實機，之後再辦手機驗收。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 00:09 Asia/Taipei (UTC+08:00)｜CX-009 已對實機入口使用的同一讀取方法補 HTTP 替身驗證。轉址及非 PNG 在讀本文前拒絕。有長度的超限回應在緩衝前拒絕，無長度的超限內容在讀取過程拒絕，已收標頭後的等待可取消。所有出口都釋放 HTTP 內容。取圖只用指定 HTTPS GET，未帶 Cookie 或 Authorization。定向 18／18、Web Release 離線 1,196／1,196，兩個 G1-5 LiveGS2 入口只探索。回執 G1-5/cx009-qr-transport-20261206。定向 SHA-256 AE6FCDD376E8B917B5C6B5E13128A048BEBB0DE85980D965828B627D690608A8、Web SHA-256 E3F98A4CE04B089BBEBF569A240A638146F796AF68066EBDA0C82603A57B90D0。本輪沒有實機連線，T01 原圖、預覽與核定映射仍待部署者提供。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 00:04 Asia/Taipei (UTC+08:00)｜CX-009 補齊 T01 公開 PNG 靜態內容驗證與具名實機讀回入口。已重現一般解碼只讀 APNG 首幀，修正後先檢查 PNG 區塊，拒絕動畫、截斷、錯尺寸或超限。兩張圖各自解碼後只接受完全相同的核定 LINE 加好友網址。合成定向 12／12、Web Release 離線 1,190／1,190，LiveGS2 只探索。回執 G1-5/cx009-qr-content-20261205。定向 SHA-256 5F11D90AC864A60A464B560DCBBF2BEAB893AF3B1E8F73049F3E6C1445BC607C、Web SHA-256 A7832A3ECAD07A29E81269540640C0D9C26978C98AD52E9EF000DA51B61989D8。實機等交接 GS2-A-CX009-T01-PNG-001 的兩個 HTTPS 取圖位置與官方映射。屆時以同輪測試鎖和匿名不轉址的 GET 驗 PNG，原圖及預覽各受獨立的下載上限，通過後只寫檔案雜湊。此輪沒有下載、公播或實機結果。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:54 Asia/Taipei (UTC+08:00)｜接續線 C GS2-C-CX017-TXN-PREFLIGHT-001。重算回執 SHA-256 AEB379E5EE74D574FB75287914FAFF0B46D56670081412FC9A3E9B1657589BCF，確認六個既有鍵 Active、八張表並行能力。已補唯讀與交易寫入所需權限及 Lookup 檢核，列出 F3 改派、角色停用、Contact 轉籍及原邀請異動的同步屏障驗收。此批為提案及已發布匯出核對，實際權限、交易邊界、結構窗口與同輪驗收仍待核定。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:50 Asia/Taipei (UTC+08:00)｜接線 B GS2-B-CX017-ROUTE-RECOVERY-001。已核對 F0 在入列前註冊去重，D365 回覆遺失後同 LINE HTTP 重送可能無法再次分派。共用提案已補上首次無 Contact 的同 Channel 教會定位，以及交易前保存最小原作業以便重啟後受限續查，並按當前權威重驗。GS2-B-CX017-ADMIN-TXN-CR-001 與線 C GS2-C-CX017-SCHEMA-WINDOW-001 仍待核定。

- 2026-12-05 23:40 Asia/Taipei (UTC+08:00)｜線 B 已登錄 GS2-B-CX017-ADMIN-TXN-CR-001 待核定。正式邀請、原事件、Contact、有效指派及唯一稽核需同一交易；線 A 的讀回驗收已可先用於核對提案。正式方向待核定、發布與外審。

- 2026-12-05 23:38 Asia/Taipei (UTC+08:00)｜CX-017 線 C 修訂只新增計畫 2182de5cc 已重算檔案雜湊及驗證 10 項精確範圍。確認需要三個字串、一個 Lookup、一個替代鍵與五項方案納入。線 C 定向 102／102、部署離線 3,635／3,635。線 A 共用交易提案完成草稿，指出首次管理員尚無 Contact 時須核定共用頻道的權威教會定位，再傳原事件給同事務交易。稽核目標映射待 B、C 確認，發布、權限、正式交易、讀回及外審仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:32 Asia/Taipei (UTC+08:00)｜接續 CX-017 原事件回執。AdminBinding_D365Readback 在核對邀請、配發、Contact 及有效指派後，以同教會與原事件讀一筆當輪稽核。測試候選沿既有稽核欄位慣例，以 new_entity／new_recordid 指向正式邀請，實際寫入映射待線 B、C 共用契約確認。離線重現 7 案未檢查原稽核。補驗缺失、異事件／教會／實體／邀請、歷史、重複、截斷及回覆遺失後同案唯讀續查。定向 66／66，Web Release 離線 1,176／1,176，具名 LiveGS2 只探索。回執 G1-5/cx017-original-event-audit-20261205，定向 SHA-256 71032003472E25B0372F8AA5D1B68CB394786AD7E1D14FCA244630224AF6A7CE，Web SHA-256 DEB85DF336C7260819732B52096EF1C7C89D4006281B6626CEBE60E62A3241DD。未執行 D365 實機或正式同事務。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:25 Asia/Taipei (UTC+08:00)｜線 C 以 GS2-C-CX017-ADMIN-TXN-REPLY-001 核對現行三線版本、邀請／角色／稽核三個 Active 鍵及待發布的新欄位。正式 D365 同事務入口待接線。線 A 接續以原事件與原範圍驗證已提交 Contact、有效指派與唯一稽核，再接原宮格。保留六組共用向量，另驗回覆遺失與回執不完整；共用契約外審及發布讀回仍待。

- 2026-12-05 23:23 Asia/Taipei (UTC+08:00)｜CX-017 接續 GS2-C-CX017-FIELD-AUDIT-001。依線 C 的離線回執核對 CR-A-007 稽核缺口。AdminBinding_D365Readback 現在先查已發布的 Contact 資料表稽核與 Active 單欄鍵，再查同一綁定欄長度及稽核，結構不合格即停止驗收。兩輪合成重現涵蓋停用或缺少欄位／資料表稽核、欄位錯配及長度不符；修正後定向 57／57、Web Release 離線 1,167／1,167，LiveGS2 名稱可探索。Web SHA-256 10CD9A3EBBBA9C58CC36F4BF5ED0F7EF846B507AC30B719C6699BADC16E95F33。回執 G1-5/cx017-admin-field-audit-20261205，定向 SHA-256 BC61E6885D3B877E21746F10192F3BCC3CA7EC93F08D82ED9877F35E5F087259。線 B 已用 GS2-B-CX017-ADMIN-TXN-ACK-001 核對同原事件的權威讀回方向，正式同事務入口及部署回執待交接。此輪零 D365／LINE 寫入、零實機執行。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:15 Asia/Taipei (UTC+08:00)｜CX-017 已沿現行 InviteRedeemRequest、InviteRedemption、AdminInvitePurposeHandler 與 IAdminBindingStore 核對管理員續接。發碼、兌換及管理員用途已有合成契約，正式入口仍需證明同一原事件的一次邀請使用、Contact 綁定、有效角色及稽核。已以 GS2-A-CX017-ADMIN-TXN-001 向線 B、C 交接現行缺口及同事務作法，並請確認原事件回執由何處重讀。核對後沿既有六組向量補驗回覆遺失及重播。此次僅核對程式與交接，未做 D365 或 LINE 寫入。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:04 Asia/Taipei (UTC+08:00)｜線 A 候選 `3a633b12914aa0d8907d2b16f4befeb3e5e70d95` 確認 Release 建置 0 錯誤、68 則警告。依 02 §4 以核定的本機測試庫串行完成 32 組，13,307 項通過、0 失敗、0 略過。本輪 LiveGS2 僅探索。回執 G1-5/g15-3a633b129-serial-20261205-224654，建置 SHA-256 BBA5573AC81A717EDA176B2E96954BDCE2D7A7C69571B8F186889EC9A876AE90，測試 SHA-256 F0492D9A2332ABAA324F7F6A90DEFE61CCD66FA4C3D12595928D110405CF36AC。G1-5 仍待整合、正式綁定與手機驗收。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 22:43 Asia/Taipei (UTC+08:00)｜01A G1-5 具名 LiveGS2 入口 AdminBinding_D365Readback 已可探索。核對 CR-A-007 發布鍵 Active、CR-B-003 原邀請／Channel／同輪兌換事件與主體摘要、F3 正反向配發、同教會 Contact 綁定鍵與歷史列拒重、F8 唯一有效 admin 角色及本輪指派。18 項合成檢查，定向 47／47，Web Release 離線 1,161／1,161，未執行實機。回執 G1-5/admin-binding-final-20261205-224117，定向 SHA-256 17C3D063BDACD579295099DBC91F88339BF0DCD89DAF51E0C00C3090ECD1788C，Web SHA-256 7BA6A944E936886E2B227E3CE23A1533BF5AE172927A4B9AAB2C366CBE313427，探索 SHA-256 4EE8DCBA95130294883ECFD7AE65F11B7D43068688B8D81992684AF660C8A131。線 B 六組共用兌換向量 GS2-B-CX017-REDEEM-VECTORS-001 已讀且雜湊相符，管理員適用同一原事件／範圍契約。兩執行程序的單次持久交易／稽核、已部署欄位與 Active 鍵、貼附原簽章事件回執、清理和三項手機案例仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 22:30 Asia/Taipei (UTC+08:00)｜CX-017 已核對 GS2-B-CX017-VECTORS-ACK-001 的受限回執，SHA-256 E3C8D342EA351721012E0ACADDE54CD3374A81C76648C2B08C76C79733772B63。線 B 獨立重算同一合成主體的兩個跨教會鍵均相符，三項非法輸入均拒絕。共用兌換交易向量及 Active 鍵與欄位 SDK 讀回仍待。

## 第二批 CX 核定與證據

更新於 2026-12-05 22:19 Asia/Taipei (UTC+08:00)。

| 原提問／決議 | 已核定 | 本地驗證 | 待審查或缺外部資料 | 實機已驗證 |
|---|---|---|---|---|
| GS2-A-G15-QR-PUBLICATION-002／CX-009 | 採部署者核定的 T01 公開 HTTPS 原圖和預覽 PNG。 | 檢查協作紀錄、線 A 證據及接線，未取得兩個核定的公開素材。現有邀請已驗正式 F3 Messaging 數字鍵與案件 Lookup。 | GS2-A-CX009-T01-PNG-001 等部署者提供原圖、預覽及官方加好友映射；取得後兩張各從匿名來源讀回解碼，並核對同一 T01。缺素材時另評估 F7 專用發布。CX-006 未就緒前無 T00 推播。 | 本輪公開 PNG 下載與解碼皆零。 |
| GS2-C-CR-A007-CRB003-PLAN-001／CX-017 | 只在 goodshepherd20 採共同綁定鍵、原 Channel 與兌換事件的同交易方案。 | 沿用 G1-5 六項離線驗收及 A／B 既有接線回執。以 GS2-A-CX015-017-ACK-001 跟線 C、B 確認下一次交接。 | 已核對線 C GS2-C-CX017-PLAN-001 的 10 項只新增候選及 SHA-256 F1595499C20428B2F8E2487397B23BD45EDB9B66D70F1CA2A63657CC8FF1B6DF。A 提議共用合成編碼向量 GS2-A-CX017-VECTORS-001；兩個教會同一 LINE 主體各得不同 64 字元鍵。待 A／B 確認固定格式、線 C 部署與 Contact 鍵 Active、邀請欄位 SDK 讀回。 | 本輪無 Contact 或角色寫入，AdminBinding_D365Readback 與手機待補。 |

盤點回執 G1-5/cx009-qr-inventory-20261205-221137，SHA-256 747C8C0914530274FA2FDDDAFAE0C5D50F8662E5A0E9DD8B9C21F55970973EC0。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 21:09 Asia/Taipei (UTC+08:00)｜在同步 b5f5ff9f9 的候選 929b60a0e，01A 的六項具名管理員邀請離線測試 net10.0 與 net48 各 6／6。產品及測試檔與 b55ed2bed 的全方案驗證內容一致。AdminBinding_D365Readback 尚無 LiveGS2 入口，等待 CR-A-007／CR-B-003 已發布讀回及正式兌換、角色、清理接點；手機驗收等伺服器讀回後排程。六項測試日誌 SHA-256 A66371D7143B59ECDAC80419C8D003F7FA0B22F245D3CA5191AE9A344F57CAB7。 回執 g1-acceptance-preflight-20261205-210809，Web LiveGS2 探索 SHA-256 0413462DF8E2E1DBA793F31C038FC13B5A33FF0702D8BEB76EE0C05839D9F0F6。本次只做本地探索。

- 2026-12-05 20:59 Asia/Taipei (UTC+08:00)｜線 A 候選 b55ed2bed150f188a9ad25969e102adbac672822 的 Release 全方案串行守門。建置 68 則警告、0 錯誤，依 02 §4 離線篩選在核定 LocalDB 跑完 32 組，13,237 項通過、0 失敗、0 略過。包含上一版並行曾失敗的 Windows 匯出讀者鎖與 M1 手機交接合成測試。回執 g15-b55ed2bed-serial-20261205-204629，建置 SHA-256 3E846AE55C1A742378FBA1CA1B71C05551A13E008EAF8622F92410E671F5F448，測試 SHA-256 3136F8EA7077A4699F4158E742FFD3535647F38897C72BABD1F57D3A969638D3。正式邀請持久化、QR、T00、手機與 G1-5 正式合併仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 20:45 Asia/Taipei (UTC+08:00)｜G1-5 首次管理員邀請以 F3 正式數字 Messaging 鍵核對 QR。原版重現發布資料同時帶入異頻道數字鍵、權威 Channel 已停用、發碼間數字鍵改變，三案都未拒絕。修正後發碼前讀回組織、名額反向教會、正式 Channel Lookup、產品池、營運狀態與公開數字鍵；前兩案零發碼，發碼中鍵異動保留原作業且零推播。組織錯配與原有名額移轉／案件改綁案例均通過，租約全部歸還。Web 定向 56／56，Release 離線 1,109／1,109。只用合成 SDK 與推播替身，公開 QR 來源仍待 GS2-A-G15-QR-PUBLICATION-002。外部雙模型審查因供應商額度不足未完成。 回執 initial-invite-f3-messaging-20261205-204222。重現 SHA-256 0CE9AA25CB53EE1CABA984A33E2D1D0E8CF507D0D85347AF9CC0B3B2B735C1BF，修正定向 SHA-256 EA94B22167A224F2B8838AF990DE139FBF2CA2B1DE6ABEFAF0218096E8E2948B，Web SHA-256 B9F5EF1DD450FCBEDDE3D6A3A17EF6424C1290A835D46223125F46C4D70396B4。

- 2026-12-05 20:37 Asia/Taipei (UTC+08:00)｜線 A c9c89e021 全方案 Release 建置 0 錯誤、68 警告。全方案單輪 32 組，13,231 項通過、2 項失敗、0 略過。失敗是部署測試的 Windows 讀者鎖釋放時序及 M1 手機交接的合成逾時。相同編譯產物定向 10／10，部署專案依同離線篩選重跑 3,610／3,610。其他 31 組皆在首輪通過；尚無全方案單輪全綠回執。檔案說明 2,771 檔、異動編碼 23 檔、方案 65 專案唯一、進度頁測試 28／28。基底同步至 69fd41fa4 時執行來源無異動。外部雙模型審查因供應商額度不足未完成。 回執 g15-c9c89e021-solution-20261205-202652。建置 SHA-256 9645FACE8FCEA9CBEE041E4D61811A6BFDFB95766ECCCEC6F4EBCE99ED277373，首輪測試 SHA-256 5F778E6AB362396E91FC4D0DC5F12F06EE8C58BB07408C5915466A9835A5AE10，部署複驗 SHA-256 12FF33EBC9A06F5F13FB6CD6177050B55E0932D4A9FA8350C2E94C77C39EC764。 90 與線 A 進度資料已推送 69fd41fa4e94b80e61c3a74dd66ad00e17f11f22，遠端 SHA 相符，總覽與線 A 分頁無頁首紅色警告。瀏覽回執 SHA-256 898D8B411BA176F43F018D76FC23D571AC58B5985B75EE939F09640A900AA9AA。

- 2026-12-05 20:29 Asia/Taipei (UTC+08:00)｜GS2-A-G15-QR-PUBLICATION-002 已提出。線 B 的加好友 QR 海報由 LIFF 保護，F7 公開介面目前只發布 Logo 並中心裁切。待核定同一 T01 的既有公開 HTTPS PNG 原圖與預覽圖，或核准專用 QR 擴充。恢復後先由核定可達位置讀回 PNG、解碼比對該 Channel 的官方加好友 URL，並在發碼前核對當前 F3 配發、正式案件與 QR 範圍。圖片不得攜帶邀請碼或個資。

- 2026-12-05 20:24 Asia/Taipei (UTC+08:00)｜G1-5 首次管理員邀請的 F5 同案回執。先重現 6 種不完整紀錄仍被視為已交付。修正後驗正式批次名稱、整案與訊息摘要的小寫 SHA-256 形狀，以及 F5 的安全 sender 註記。批次名稱錯誤、摘要缺失或格式錯誤、註記不符均拒絕視為已交付，零重新發碼、零 LINE 傳送，租約全數歸還。完整回執的已接受重送仍跳過發碼，未查到回執時仍保留原配發鍵。41 項定向、1,105 項 Web Release 離線與 F5 資料層兩目標各 20 項通過。無 D365 或 LINE 實機寫入。外部雙模型審查因供應商額度不足未完成。 回執 f5-receipt-contract-20261205-202054。重現 SHA-256 CB853466BA35812F7931BA3DAF108FDCF9FFEF591027545717255D36D6A68A1B，修正 SHA-256 9B0BE71212B855C733F0B922780689ACA8761FD659DA380D4C95025C6BACABC4，Web 離線 SHA-256 F046C52B6F76D56C6D00EEE9F76A1DFC856212500B6127D6CD17812D8677D7D4，F5 SHA-256 BFD8B154E996B7F1105AD84E37ACFF3D23F93811012CFE09AC6829F8158F4F12。

- 2026-12-05 20:15 Asia/Taipei (UTC+08:00)｜C-047 接續 GS2-C-C047-G201-READBACK-002 與 GS2-B-C047-G201-F6-PREFLIGHT-001。沿用 g201 原 F12 清冊。線 C 在 goodshepherd20 持鎖讀回同教會的 T01 配發及唯一啟用 admin，有效管理員會友指派仍為零。線 B 同站讀回就緒 200，F6 登錄入口 /liff/enroll 回 404，靜態頁 200。待線 B 交接可用的測試 F6 登錄入口及已核定 T01 操作者，線 C 再續 C-047 教會級 Create 種子。線 A 的 AdminBinding_D365Readback 沿自己的 F12 範圍。線 C 讀回 SHA-256 443FDCE68D6508C2EFC57246EA09F8322DC8F947E01CE40552E2A6AF8303B5BB，線 B 回執 SHA-256 AD69AC5949BC75D9D78498F70982970F18AD925948A5059EFF2B01A046D0CC7E。 線 C 20:16 再確認測試站開發登錄未啟用，保留原組態的部署模式會拒絕變更該旗標。GS2-C-C047-F6-DEPLOY-001 等指定測試入口和操作者。唯讀回執 SHA-256 82CB80DD1E88FE3E9AFF46673C267628CCA0B6A1867183118FE11D6F14E663B8。

- 2026-12-05 19:56 Asia/Taipei (UTC+08:00)｜GS2-A-G15-C047-OPERATOR-PREFLIGHT-001。核對線 B 指定的 goodshepherd20／g201／T01。F12 清冊的正式帳戶與 Channel 讀回和 CX-008 的角色範圍相符。保存的 SDK 讀回有一個啟用 admin，當時有效管理員會友指派為零。F12 測試租戶和邀請 139 項、F6 測試邀請 59 項離線通過，包含由已存 admin 邀請一次性建立角色指派。 由線 B、C 在同輪回讀當前名額及角色。若尚無有效管理員，使用既有 F12 私密 admin 邀請，由已核定的 T01 操作者在測試站 F6 兌換。由線 C 讀回同教會的有效會友及管理員指派，再按 C-047 交接教會級發碼 Create 種子。協作文件不記錄邀請明碼或 LINE 身分。g201 用於第二位管理員發碼，線 A 的 AdminBinding_D365Readback 仍用線 A 範圍的 F12 教會和產品兌換入口。 本輪只讀保存證據，沒有信任歷史指派作即時授權，未作 D365 或 LINE 寫入。外部雙模型審查因供應商額度不足未完成。 回執 G1-5/c047-operator-preflight-20261205-195247/receipt.json，SHA-256 DE55A79F883081F43AC6F68C8438DE61A0EE0C93E3DD57560551FC81B85A7126。

- 2026-12-05 19:48 Asia/Taipei (UTC+08:00)｜C-047 線 B 6e137909c 管理中心與線 A 05fe99d6a 真實 Kestrel 的本機配對 2／2。落地頁 200，伺服器回傳的 controller 與線 B 版控一致。第一次 POST 成功後丟棄回覆，重送同一操作。在原 Channel 仍有效時只保一筆合成邀請；改派時舊操作回 403，零新增寫入。無權限時只收到 GET 403，零 POST。離頁清除明碼、監聽與計時器，Host 釋放埠與租約。 線 B 交接 GS2-B-C047-ADMIN-INVITE-UI-001。回執目錄 c047-paired-20261205-194504，測試 SHA-256 C285FA369B8F27A41830BB9C46D0D2D6BCDA9990427222ADDB8F7A30970EF4C7，receipt.json SHA-256 8F779ACA165D1467A7D63DC3871B992D18F1EAF2BCDA492820A563084C9B9F23。使用合成身分與 Host-local 邀請儲存。正式管理中心合併、CR-A-007／CR-B-003、F8、QR、T00、D365 持久讀回與手機仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 19:38 Asia/Taipei (UTC+08:00)｜線 A 候選 74eacc4d5 的 Release 全方案建置 0 錯誤、68 則警告，32 組合計 13,226 項離線測試通過，零失敗、零略過。方案 65 專案、檔案說明 2,771 檔及異動編碼 20 檔通過。回執 g15-74eacc4d5-integration-20261205-192653。建置 SHA-256 DD97FBD538F8CA25BAC1ED03EB3A79FD906517C7FEE51FB595AA0D6E24576E7E，測試 SHA-256 24EA40BEE5ECCC8CDC8BB7AB51FF73173C904B53BDAC5479368C7BE2B07E9A16。 實機待補 CR-A-007／CR-B-003、F8 管理員種子、管理中心、正式 QR、T00、持久發碼兌換及手機。外部雙模型審查因供應商額度不足未完成。高風險安全審查及最終驗收待補。

- 2026-12-05 19:26 Asia/Taipei (UTC+08:00)｜C-047 第二位管理員發碼入口接上線 B 現有 F3 唯讀查核。F8 教會級 Create 通過後，以固定 goodshepherd20 的當前配發重驗名額反向歸屬與 LINE Messaging Channel。合成 SDK 經真實 Kestrel，正確配發只回短效操作憑據，異教會或錯 Channel 回 403，三案均零發碼與零 SDK 寫入，租約均歸還。新增 3 案修正前皆重現 503，定向 69 項及 Web Release 離線 1,098 項通過。通過回執 SHA-256 27F2D7D0FC83586609662ECF7694A8859BDF3C4CAAF4DD64555290E4D71FE9E6 及 86D643EC735FB2CBEFC834D179FBCCAAD619260AC2F5BAF0A95394C2337EBC8D。 受限記錄 g15-f3-authority-green-20261205-192428.log 與 g15-f3-authority-web-20261205-192455.log。正式管理中心、F8 種子、持久邀請與 CR-A-007／CR-B-003、QR、T00 及手機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 19:20 Asia/Taipei (UTC+08:00)｜G1-5 候選 52c914423 同步已推送的 dcc34b268 後，Web Release 離線 1,095 項、Core net10.0／net48 各 624 項通過，均零失敗與略過。管理員用途、第二管理員發碼及信用卡回跳的 15 項隔離與資源案例連跑五輪共 75 項通過。 位於 g15-52c914423-post-integration。Web SHA-256 355464D13AB5ECA144DBC722996CAAA2764122BB9DC530195E1908ED6613F302，Core SHA-256 4005123132523B5D6011959E3A1576CE8AD9E4E5A2BDF4BC456EBE94EDF4D5B7，重跑 SHA-256 631A4F3C761A456284238E20352BD4CA277A064A235A9781ECAFA114135789A0。文件 2,771 檔及變更編碼 16 檔通過。CR-A-007／CR-B-003、F8 與線 B 管理中心等權威接點待交接。依 03 §5 在 LiveGS2 及伺服器讀回通過後才排真手機。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 19:01 Asia/Taipei (UTC+08:00)｜G1-5 的隔離候選 8dea6bbe3 已套上 CX-005 修正。Web 定向 72 項、Core net10.0／net48 各 21 項通過。已驗空／異教會及異 Channel、C-047 即時重驗、重送與用途隔離。 Web 回執 SHA-256 DCC975F06F8D39F60941645CC0507F32B9CBC156A1B84940782FC2D7EDD1DA83，Core 回執 SHA-256 C9451ECD785FF53FCAD47C8E052E111D6E61281508087FF5D623A4405DC88E9F，位於 G1-5 證據目錄 g15-cx005-base-8dea6bbe3-20261205-185859。正式寫入接點待 CR-A-007／CR-B-003、F8 種子與管理中心，LINE 與手機驗收待 CX-006。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 18:26 Asia/Taipei (UTC+08:00)｜G1-5 候選 55faf613b 同步 G1-3 查單及回跳後，Web 定向 58 項、Core 雙目標各 21 項通過。測試於管理員綁定接點注入宮格替身，保留線 B 無權威環境時的拒絕。 Web 及 Core 回執 SHA-256 6604873CA9B90D804309BDD224BA9069663C8CE636E7BA4112F0AC822946A164、4ABAEE692F6317375E3AF8D0D07671EF792BF03A14FECDE23084B84415C2E6A5。實機待持久邀請、正式管理中心、綁定讀回、T00 與手機情境。外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

- 2026-12-05 18:11 Asia/Taipei (UTC+08:00)｜線 C 提供 GS2-C-CR-A007-INVENTORY-001。goodshepherd20 的 SDK 唯讀盤點限已標示本產品及教會旗標的資料，共 1 間教會、1 筆會友、LINE 身分空值 1 筆、同教會重複 0 筆。回執 SHA-256 2ADDDFF4DA2CB843719168F1661943E1022F641D56B405D6723A2E1B22FA8D09。歷史未標示帳戶不在此證據範圍。CR-A-007／CR-B-003 與管理員交接同一正式兌換回執待核定。

- 2026-12-05 17:44 Asia/Taipei (UTC+08:00)｜G1-5／G1-7：線 C 已核對 Contact 尚無核定唯一鍵、邀請表缺發碼 Channel、原兌換事件和主體摘要欄。CR-A-007／CR-B-003 與舊資料接續規則待核定。 GS2-C-G1-7-BINDINVITE-CONTRACT-001，published-contract.json SHA-256 0DE09DDC6F8C1446337E0748EA3C1830234DC0665DA27BDDD61935E6EFC47CC9。保留現行離線證據，缺發碼 Channel 的舊列不可兌換。

- 2026-12-05 12:27 Asia/Taipei (UTC+08:00)｜使用者採用 Codex CX-006。T00 首次邀請推播及三種手機情境待 U1。既有邀請與綁定合成證據保留。CX-004 的信用卡幣別證明也影響從 G1-3 付款成功到首次管理員邀請的串接實機。

- 2026-12-05 10:47 Asia/Taipei (UTC+08:00)｜獨立候選 `1fd28be2c` 的 Release 全方案建置 0 錯誤、68 則警告，依 02 §4 離線篩選共 32 組、12,712 項通過，零失敗及跳過。同步新基底後的候選 `c4aa45a5e`，Web 54 項及 Core 兩個目標框架各 21 項定向複驗通過。
- 回執位於 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-5`。`1fd28be2c` 建置及測試 SHA-256 分別為 `68D807C2F9D48B0C849B2B4970D4AAB5ADEF23F7F688E563D8CC19C85335B94D`、`063CDE4A7CD092D7184D8ED35E0C44E7F5C4FB39A11AE86469562A179F3F939D`。`c4aa45a5e` Web 與 Core 回執 SHA-256 分別為 `96355EC4E4900BD4164AC3B06726D05C6B9C88697467A9976B6D13B632BCC195`、`8BD1F70232B8492A8F7569515C039A14EFC50677BD7CD22ACDAD91AF04328A99`。實機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 10:15 Asia/Taipei (UTC+08:00)｜C-047 發碼儲存完成後再驗即時 F8 和正式 Channel。先重現等待儲存中撤權仍得到 200，修正後撤權及改派均回 403、無明碼；正常續辦仍只有同一邀請。Web 定向及全匿名路由清冊 54 項通過。重現 SHA-256 7FAA60608F742D6EFA6F5807E5B41779844495F56C1023CF13AB1F21FB31C657，修正後 SHA-256 3831C734D81C75984D3419D4C5CF915C9450BF4FEE98ED0EF16D755EB8167ABB。持久發碼和兌換仍須同交易驗配發。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 10:01 Asia/Taipei (UTC+08:00)｜沿 G1-3 候選獨立保全 G1-5。Core net10.0／net48 各 21 項通過，包含 01A 的一次性、到期、跨教會、五次失敗鎖定、並行只一人得碼及既有好友六項具名案例。Web 53 項通過，涵蓋管理員用途、即時撤權、發碼後續以及名額回呼。Core SHA-256 2C375A06AEEE74D6729BA558E9418EAA1B31DCD47A1A87B264969F529C81D1F3，Web SHA-256 1BB01FDAD33578BA5FAFCA563DA8ACE18D67845CF0F5B38E1C7942367D1A1BB1。持久發碼、正式 Channel／管理中心、F8 種子、CR-A-007 及實機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 09:22 Asia/Taipei (UTC+08:00)｜C-047 第二位管理員發碼 HTTP 已接 F6 與即時 F8 教會級 Create。伺服器發出十分鐘操作憑據，綁發碼人、教會及目前正式 Channel。同憑據重送只用原發碼作業。以 Kestrel、Host-local 組態及合成權威來源驗證撤權、跨教會與 Channel 改派後舊操作均被拒，定向含匿名清冊共 2 項通過。SHA-256 `6F3075C5BC58F2BE365B02D9118CA4DD203E3AFDEB4739A24FFE141920F07E2C`。管理中心及正式 F3 範圍裝配、持久發碼／兌換之改派失效與 F8 種子仍待線 B、C。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 07:56 Asia/Taipei (UTC+08:00)｜C-047 核定第二位管理員發碼使用 F8 教會級 Create 權限 `onboarding.admininvite`，每次即時重驗。種子只授予有效管理員，接線 B 管理中心與目前正式 F3 Channel 的唯讀解析。接續驗證撤權、跨教會、改派後舊碼失效與同作業不重複發碼；仍待正式入口與實機。

- 狀態：進行中
- 2026-12-04 17:22 Asia/Taipei (UTC+08:00)｜通知內容的離線草稿已備。

## 本地驗證

- 通知包含同教會、同 Channel 的 QR 圖片和八碼邀請文字。加入網址及快速回覆皆無輸出，已是好友者可直接在聊天室輸入邀請碼。
- QR 圖片位置及邀請碼由伺服器的已驗名額配發流程提供。組裝器要求公開 HTTPS 媒體位置並拒絕攜帶認證資訊、查詢或片段的 URI。離線測試只驗候選的範圍與內容。
- 邀請訊息專項 12 項及 Web Release 一般測試 532 項通過。
- 2026-12-04 23:33 Asia/Taipei (UTC+08:00)｜管理員綁定 Core 服務以當次已驗事件核對兌換教會、Channel 與 LINE 帳號。空教會或任一範圍不符時零綁定、零宮格提交。資料層拒絕或讀回不符時不切換宮格。已是好友者在已驗兌換後可直接接續，重送沿用正式邀請主鍵與同一宮格作業。新增 9 項合成案例，Core Release 雙目標各 508 項通過。
- 2026-12-05 04:41 Asia/Taipei (UTC+08:00)｜收到線 B 的 GS2-B-G1-7-INTERFACE-001。以已合併的 IInvitePurposeHandler 接續未指定會友的管理員邀請。真實主機的事件範圍解析處理器，使用合成邀請儲存、綁定資料層及宮格服務驗證跨教會與跨 Channel 拒絕、原事件重送沿用邀請主鍵、其他事件不可重用，以及缺少綁定資料層時不註冊。
- 線 A `552bd7641`。Web 定向 43 項、Release 離線 656 項及 Core 兩個目標框架定向各 13 項通過。2,596 檔整體說明與三個 C# 檔編碼通過。Web 證據 `g15-admin-purpose-web-20261205-044102.log` SHA-256 `0288336DAA05CD9403B63A7053A3D2F4F4B2627C5BB31180AD811F3084A3F447`。
- 2026-12-05 05:13 Asia/Taipei (UTC+08:00)｜線 A `5abfc30d7`。首次管理員邀請以 F3 正式名額申請主鍵交線 B 的發碼服務。合成儲存確認交付未確認時以同一作業識別續辦，可取得原邀請。重送改用其他教會或 Channel 時不交付。空教會、空 Channel、空申請主鍵及已取消皆在發碼前拒絕。
- 邀請與綁定定向測試兩個目標框架各 20 項，Core Release 離線全套各 542 項通過。文件 2,598 檔、兩個新 C# 檔均驗證 UTF-8 無 BOM、CRLF 及末尾 CRLF。證據 `g15-initial-admin-invite-core-20261205-051200.log` SHA-256 `69D3E1AD59C28D82EF875742CF6BADAF77AB5145A6144C8984B5781E55CD02AC`。送件後實際 F3 交接、QR 及 T00 輸送仍待補。
- 2026-12-05 05:23 Asia/Taipei (UTC+08:00)｜線 A `334466718`。以合成發布來源與 SDK 驗證 T00 邀請交付層。QR、案件 Lookup 與當前 F3 配發均相符才發碼。發碼後若名額轉移或案件改綁，交付停止。F5 重查同案申請人，具 F8 營運權限的其他帳號也不會收到通知。未知傳送結果沿同一配發主鍵續辦，租約於推播前歸還。
- 定向 36 項、Web Release 離線 667 項通過。文件 2,600 檔與五個 C# 檔的 UTF-8 無 BOM、CRLF 及末尾 CRLF 通過。測試證據 `g15-admin-delivery-web-20261205-052210.log` SHA-256 `E312DC1057A94074D0739FD6CC07ED9665045B386EF2AFCA2DBBCBADE6F53419`。實際 QR 讀回來源、F3 觸發及邀請已兌換後的發送結果讀回仍待接續。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 05:29 Asia/Taipei (UTC+08:00)｜線 A `a13d2b73d`。原配發重送可唯讀查證 F5 是否已接受同組織、同案、同機器人頻道與同申請人的通知。已接受時無須取回邀請明碼或再次推播。未知、重複、異組織或收件人不符時停止處理，查無紀錄時才沿原作業進入發碼。
- 定向 14 項、Web Release 離線 672 項通過。文件 2,601 檔及三個 C# 檔的 UTF-8 無 BOM、CRLF 與末尾 CRLF 驗證通過。證據 `g15-admin-receipt-web-20261205-052903.log` SHA-256 `D73A7AD3FDA2649792076B32C890C8D58387E45F43B60A98AD940C8ECF7C111C`。實際 QR 來源、F3 觸發與測試組織的 F5 讀回待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 05:40 Asia/Taipei (UTC+08:00)｜線 A `3db2a0bc6`。付款回呼與原單查詢共用的啟用流程，在名額確認與首次宮格作業受理後接續管理員邀請。池滿或歸屬失效時不觸發。合成通知逾時後沿用原付款意圖、配發主鍵及宮格作業，付款確認與名額建立各一次。主機只在提供權威 QR 讀取服務時啟用交付。
- 定向 22 項、Web Release 離線 675 項通過。2,601 檔整體說明及五個 C# 檔編碼通過。Web 證據 `g15-activation-trigger-web-20261205-053858.log` SHA-256 `EFEB602B04C936E8F276BEE894B54B6544A6F51A1C05983E62A875493EBB0CDB`。實際 QR 讀回、測試環境交付及外部安全審查待補。

## 01A 驗收對照

| 驗收 | 目前證據 |
|---|---|
| `AdminInvite_SingleUse` | 離線通過。合成邀請儲存拒絕第二個事件再次兌換同一邀請。 |
| `AdminInvite_Expired_Rejected` | 離線通過。假時鐘越過有效期限後拒絕兌換。 |
| `AdminInvite_OtherChurchCode_Rejected` | 離線通過。不同教會或 Channel 均拒絕，回覆不揭露邀請的正式範圍。 |
| `AdminInvite_FiveFailures_Locked15Min` | 離線通過。假時鐘證實第五次錯誤觸發十五分鐘鎖定。 |
| `AdminInvite_ConcurrentRedeem_OneWins` | 離線通過。合成邀請儲存只允許一個平行事件兌換。 |
| `AdminInvite_AlreadyFriend_NoFollowNeeded` | 離線通過。管理員綁定使用已驗聊天事件接續，無須先發送 follow 事件。 |
| `AdminBinding_D365Readback` | 具名入口已建置、探索通過。實機待 CR-A-007 Contact 鍵啟用、CR-B-003 已發布欄位、C-047 權限種子及核定的簽章模擬兌換。持線 A 的 D365／LINE 鎖，沿兩線 F12 原清冊用本輪 GS2_G1_5_BINDING_ 前綴交接：F12_CODE、ACCOUNT、CHANNEL、INVITE、CONTACT、OPERATION、SUBJECT_DIGEST、BINDING_KEY 及 STARTED_UTC（ISO UTC 秒精度）。後兩個摘要須由同一受限回執提供，只在測試程序交接。簽章事件、單次交易及精確回收各自留回執。 |

## 接線與實機待補

- 線 B 的邀請介面已合併。待 G1-3 名額配發、G1-4 宮格與 G1-7 正式發碼及單一文字入口，再驗證 F3 配發後 T00 邀請推播、正式綁定與第二位管理員。
- 實際 Contact 及管理角色的交易式綁定仍須接上。23:31 依 `goodshepherd20` 匯出提出 CR-A-007，請線 C 評估同教會與 LINE 帳號的資料庫唯一性。F8 既有角色指派鍵已 Active。G1-7 與 G1-5 的寫入端須遵循同一綁定規則。
- 線 B 的 QR 海報入口要求 LIFF 登入。LINE 圖片代抓需要伺服器核定、可由 LINE 讀取的原圖及預覽圖位置。需確認實際發布來源與同教會及 Channel 的關聯。
- 2026-12-05 05:48 Asia/Taipei (UTC+08:00)｜第二位管理員發碼依 01A 由管理中心呼叫。F8 結構已有管理員旗標，共用授權入口依功能、操作及範圍判定。目前未確認專用發碼權限或種子，已在 GS2-A-G1-5-SECOND-ADMIN-AUTH-001 請線 B、C 核對。接線須能即時拒絕撤權及跨教會呼叫，並在目前正式 Channel 改派時停止沿原範圍發碼。
- 外部雙模型審查因供應商額度不足未完成。管理員綁定、角色授權及跨教會隔離的外部安全審查待補。

## 手機驗收草稿

先執行 `AdminBinding_D365Readback` 並確認伺服器證據，再依 03 §5 登錄手機驗收。每個情境使用獨立的合成邀請及正確的教會測試頻道。

| 情境 | 操作 | 預期與讀回 |
|---|---|---|
| 申請人本人 | 手機 A 從 T00 開通訊息掃描教會 QR，加好友後在聊天室輸入邀請碼。 | 一分鐘內顯示試用版管理宮格，讀回該教會的 Contact、管理員角色及一次性兌換紀錄。 |
| 申請人轉給他人 | 手機 A 將測試開通訊息轉給手機 B。手機 B 掃描同一教會的 QR，加入後輸入邀請碼。 | 管理員角色與宮格只配給手機 B 在該教會的 Contact，邀請紀錄只兌換一次。 |
| 已是好友 | 使用已加入該教會測試頻道的手機，在原聊天室直接輸入新邀請碼。 | 無須再次觸發加好友事件即完成綁定，讀回正確 Contact、角色及宮格。 |

## CX-032 合併前複驗

2026-12-06 09:15 Asia/Taipei (UTC+08:00)｜CX-032 線 A 單線守門。線 C 依 GS2-C-CX032-CLEAN-BASE-001 複驗 0b1f3f09f。線 A 在該基底的候選 92e27d52f，Git 樹 c8c98903d31805fee2b598d20d833e9ee13bbe48，Release 建置 0 錯誤、68 警告。完整離線測試 32 組 13,361 項通過，零失敗及略過。檔案說明、異動編碼、方案清冊及進度測試通過。

CX-024 待共用原事件交易審查、採用與正式接線。CX-026 已核對離線證據，待發布、正式讀回及有效權限。T00、T01 原圖／預覽／官方加好友映射、有效 F8、簽章兌換及手機驗收待補。 外部雙模型審查因供應商額度不足未完成。

回執 `G1-5/cx032-lane-a-gate-20261206-085847/verification.json`，SHA-256 `E7730C2694C812FD0B1EBDA3EB6ABB33AA3014DB0B31EAAA9A895B0A9928772C`。

- 2026-12-06 09:24 Asia/Taipei (UTC+08:00)｜CX-033／GS2-A-CX007-LANEA-DEPLOY-001。接線 C GS2-C-CX007-CONFIG-READBACK-001，已證實現行 Release 的線 A 公開組態差異會觸發原部署守門。待核定測試部署方向。CX-024 共用交易、CX-026 結構讀回及有效權限、T01 公開素材與 T00 前置分別沿原單。 回執 `G1-3/cx007-public-config-identity-20261206-092119/public-config-identity.json`，SHA-256 `DF5E3779B69AADED4DDDEB6FCE727DEC7CC34C9FCADD5D3CBECAB9E9C5832DE7`。

- 2026-12-06 11:06 Asia/Taipei (UTC+08:00)｜以最新整合 f8c877ff3 核對線 C 實際受測候選 b4ec53336 及 32 組 TRX。受測候選與整合的差異只有文件及進度，13,683 項全數通過，零失敗及略過。01A 六項管理員邀請測試在兩個目標各通過一次；G1-6 的七日交接用途透過獨立工廠建立，未被線 A 開通及第二位管理員發碼使用。CX-024 的持久交易與 CX-026 發布讀回仍待。回執 G1-5/g16-regression-reconciliation-20261206-1105/verification.json，SHA-256 1326836F17EF55C6115732BEEE52D8887A6317F5E28693FDA100298BED822BE4。

- 2026-12-06 11:14 Asia/Taipei (UTC+08:00)｜CX-009／GS2-A-CX009-T01-PNG-001。核對新版 F7：既有 QR 路由仍需 LIFF，Logo 正規化仍會裁切，固定測試站維運工具範圍為合成 Logo。已在原協助單請維運確認是否有核定 T01 原圖／預覽與官方映射。若確認無素材，再依 CX-009 提出保留像素及留白的專用 QR 變更單。未取用、發布或推送圖片。回執 G1-5/cx009-f7-source-20261206-111328/verification.json，SHA-256 A5FD68D5B36E1D193765ACFEA8662046AA9E9D7E29ECCF48306F9BC1632B44CF。

## 2026-12-08 補做離線複驗

2026-12-08 21:51 Asia/Taipei (UTC+08:00)｜`D365AdminBindingStoreTests` Release 定向 8／8 通過，涵蓋固定測試組織、錯誤主體與預先取消不取得 lease、F3 account 同值 `new_channelslot` 的原 `RowVersion` 首項 CAS request-shape、`IfRowVersionMatches` 及缺失／錯誤版本拒絕。此結果只證 SDK 請求形狀，不證明 F3 改派與邀請兌換的跨程序原子性；LiveGS2 `AdminBinding_D365Readback` 因缺少 coordinated G1-5 round 輸入在連線前停止，未取得 lease 或連 D365。GS2-A-R1-G15-F3-GUARD-001 仍待線 C 的權威答覆。

2026-12-08 22:34 Asia/Taipei (UTC+08:00)｜重新追跑新增的 F3 改派競爭案例時，確認現行呼叫鏈的交易邊界尚不能支援該測試：`InviteRedeemTextHandler` 先完成 `IInviteCodeService.RedeemAsync`，再把不含 OperationId／原 webhookEventId 的 `InviteRedemption` 交給用途 handler；G1-5 資料端要求的 `new_redeemoperationid` 與 subject digest 因而在邀請讀回時已存在，而邀請耗用元件把它視為已耗用狀態，拒絕產生耗用 CAS。這會使 CX-024 要求的邀請耗用、Contact、角色與唯一稽核同一 `ExecuteTransactionRequest` 無法成立。已移除未能到達交易邊界的合成競爭案例，保留原 8／8 request-shape 證據；已在協作目錄通知線 B、C 提供由權威交易擁有者承接已驗 webhookEventId／穩定 operationId、同交易完成兌換與綁定及回覆遺失原事件讀回的正式契約。未收到接線前，不宣稱跨程序原子性，不執行 LiveGS2 寫入。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 原事件與 F3 兌換 CAS 離線補強

2026-12-09 01:21 Asia/Taipei (UTC+08:00)｜依線 C 2026-12-08 21:30 的 F3 權威契約，將已驗 Webhook 導出的伺服器 `OperationId` 與原 `WebhookEventId` 由 `InviteRedeemTextHandler` 經 `InviteRedemption` 傳至 G1-5 綁定入口。入口拒絕缺失識別；同一原事件重送沿用相同 OperationId，異事件或來源識別漂移不能被假服務當作同一兌換讀回。`new_memberinvite.new_redeemoperationid` 與主體摘要只在首次兌換交易中由 `D365AdminInviteConsumption` 準備同一列的 RowVersion CAS 寫入；此前兩欄皆空才允許新增，部分狀態、異事件或異主體 fail closed。

新增的 `EnsureBinding_F3ReassignmentVersionConflict_RollsBackEntireRedemptionTransaction` 走完整 `D365AdminBindingStore` 確認／交易組裝路徑，驗證 F3 當次配發重驗兩次，兌換交易首項對相同 account 主鍵使用讀回的 RowVersion 41 和原 slot Lookup、`IfRowVersionMatches`。注入 F3 先改派同一 account 至 RowVersion 42 後的首項 CAS 衝突，確認整筆五項交易被平台拒絕、沒有 Contact／邀請／角色／稽核提交、衝突租約標記 fault，所有三次 lease 均 Dispose。Web 定向 G1-5／邀請分派案例 25／25 通過；結果是離線 SDK request／回滾故障模擬，不代表 D365 實機競態。

本次變更亦新增 Core 跨目標資料契約欄位。驗證結果為 Web 定向邀請分派／G1-5 25／25；完整 Web.Tests Release 2,348／2,348；Core Tests Release net10.0、net48 各 1,083／1,083；`check_file_documentation.py` 檢查 3,258 檔零失敗；所有變更 C# 檔 UTF-8 無 BOM、CRLF、末尾 CRLF；`git diff --check` 通過。沒有連線 D365、LINE、銀行或測試站，沒有部署、資料寫入或 LiveGS2。F12 父 Action V2、六個實機證據閘門與精確測試清理前置仍未就緒，故本包不得標示實機通過。外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 03:05 G1-5 成功交易與回覆遺失讀回

`D365AdminBindingStoreTests` 加入完整合成 SDK 成功路徑，逐項套用 F3 帳戶同值 RowVersion CAS、Contact 建立、原邀請耗用、管理員指派及唯一 audit 五項交易結果，並依交易後權威列讀回完整 `AdminBindingReceipt`。另一案例在五項交易已提交後故意丟失 SDK 回覆，驗證資料端使用同一邀請與 OperationId 做唯讀恢復；原事件重送返回同一 Contact／角色，不再次提交交易。錯誤回覆路徑共釋放六個短期租約，其中交易不確定的租約標記 fault。此為合成 SDK 交易／資源生命週期驗證，不等同 Dataverse 實機交易或跨程序測試。

G1-5、InviteRedeemTextHandler、AdminInvitePurposeHandler 與 Composition 定向 Release 58／58；`D365AdminBindingStoreTests` Release 11／11；完整 Web.Tests Release 2,355／2,355，零失敗、零略過。文件守門 3,258 檔零失敗；變更 C# 檔 UTF-8 無 BOM、純 CRLF、末尾 CRLF；`git diff --check` 通過。測試僅使用合成 Entity／SDK 與固定測試組態，沒有呼叫 D365、LINE、銀行或 SQL，沒有部署、推播或 LiveGS2。F12 父 Action V2、正式執行身分、測試教會原事件回執與精確清理仍待線 C，G1-5 保持進行中；外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 03:05 G1-5 成功交易與回覆遺失讀回

`D365AdminBindingStoreTests` 加入完整合成 SDK 成功路徑，逐項套用 F3 帳戶同值 RowVersion CAS、Contact 建立、原邀請耗用、管理員指派及唯一 audit 五項交易結果，並依交易後權威列讀回完整 `AdminBindingReceipt`。另一案例在五項交易已提交後故意丟失 SDK 回覆，驗證資料端使用同一邀請與 OperationId 做唯讀恢復；原事件重送返回同一 Contact／角色，不再次提交交易。錯誤回覆路徑共釋放六個短期租約，其中交易不確定的租約標記 fault。此為合成 SDK 交易／資源生命週期驗證，不等同 Dataverse 實機交易或跨程序測試。

G1-5、InviteRedeemTextHandler、AdminInvitePurposeHandler 與 Composition 定向 Release 58／58；`D365AdminBindingStoreTests` Release 11／11；完整 Web.Tests Release 2,355／2,355，零失敗、零略過。文件守門 3,258 檔零失敗；變更 C# 檔 UTF-8 無 BOM、純 CRLF、末尾 CRLF；`git diff --check` 通過。測試僅使用合成 Entity／SDK 與固定測試組態，沒有呼叫 D365、LINE、銀行或 SQL，沒有部署、推播或 LiveGS2。F12 父 Action V2、正式執行身分、測試教會原事件回執與精確清理仍待線 C，G1-5 保持進行中；外部雙模型審查因供應商額度不足未完成。

## 2026-12-09 19:05 重基後 G1-5 交易與組合複驗

在整合遠端 `f1cd65850` 基底的線 A 候選重跑 G1-5 定向測試。`D365AdminBindingStoreTests` 驗證 F3 account RowVersion 同值 CAS 與 Contact、邀請耗用、admin assignment、audit 同一 `ExecuteTransactionRequest`；模擬交易成功與交易提交後回覆遺失，依原 OperationId／原事件讀回完整結果且不再次提交；另注入 F3 改派版本衝突，整筆兌換交易回滾。連同 `AdminInvitePurposeHandler` 與完整 `Program.BuildApplication` 組合解析／Kestrel 授權端點案例，Release 定向 46／46 通過。合成 SDK 不等同 D365 實機併發證據。

G1-5 生產 adapter 在固定 goodshepherd20 組合下可解析；完整 Host 的匿名邀請入口依授權回 401／403，不回 503。F12 父 Action V2 apply／發布條件、核定 F12 測試教會與同輪邀請事件回執尚未提供，因此未執行 `AdminBinding_D365Readback`、未取得 D365 lease、未連線或寫入 D365，亦未觸發 LINE 邀請或宮格操作。需具備實際邀請的清理清冊後再驗 LiveGS2。

此外，`D365AdminBindingStoreTests` 成功與回覆遺失案例可讀回完整 `AdminBindingReceipt`，沒有邀請主鍵／來源 webhook event 形狀的 Core 欄位遺漏；既有 `InviteRedeemTextHandler` 只在一般 router 已收妥回執後派發，G1-5 adapter 的重播依教會與 OperationId 及邀請列版本讀回。此離線結果不證明跨 router 入口會使用同一交易，現有 CX-024 協作事項仍須以線 B／C 已採用契約與其讀回證據結清。

本次沒有呼叫 LINE、D365、銀行或 SQL，沒有部署或操作測試資料。外部雙模型審查因供應商額度不足未完成。


## 2026-12-10 03:46 Asia/Taipei (UTC+08:00) 重基後管理員綁定離線複驗

重基至整合基底 `3b84e7bdf` 後，`D365AdminBindingStoreTests`、`AdminBindingReadbackTests` 與 `CompositionTests` 的 Release 定向測試合計 77／77 通過，零失敗、零略過。覆蓋合成 SDK 的 F3 account 同值 RowVersion CAS、Contact／原邀請／admin assignment／audit 原子交易路徑、回覆遺失原 OperationId 讀回，以及 Host 服務解析與匿名拒絕。這不是 D365 跨程序 CAS 或 LiveGS2 實機證據。

F12 父 Action V2、核定測試教會、正式原事件與權限讀回及精確清理仍未交付，故未執行 `AdminBinding_D365Readback`，未取得 D365 lease，未呼叫 LINE 或寫入 D365。外部雙模型審查仍未完成。

## 2026-12-10 14:42 Asia/Taipei (UTC+08:00) 發布結構與唯讀角色複核

依線 C goodshepherd20 metadata-only 匯出重新核對 G1-5 資料端所需結構。625 個實體快照 SHA-256 `A5474AA08C53B30DF95AB4756D40491F81345C74C51D0F311F0CF5746DC2B568` 顯示 `contact.new_gs2linebindingkey` Active 唯一鍵、`new_memberinvite`、`new_role`、`new_roleassignment`、`new_auditentry`、`account` 與 `new_channelslot` 均存在，相關邀請、角色指派、稽核及帳戶／Channel Active keys 可讀回。這證明發布 metadata 形狀，不證明本輪邀請兌換已執行。

線 C 2026-12-10 14:26 Asia/Taipei (UTC+08:00) goodshepherd20 唯讀回執 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/c047-role-readback-20261210/cx008-scope.json` SHA-256 `C82B4CF5BBF4AAB6F52C96DAAD92E3006E6C7E9B7FA19716CD04C2932E760BFB` 顯示一個符合清冊的有效 admin role、同教會有效管理員指派為 0、matching／active permission 各 1；本輪沒有建立綁定或調整權限。這是唯讀權限現況，不是邀請兌換的 LiveGS2 結果。

線 A 重新執行 `D365AdminBindingStoreTests`、`D365AdminInviteConsumptionTests`、`InviteRedeemTextHandlerTests` 與完整 `CompositionTests` 的 Release 定向組合，121／121 通過，零失敗、零略過。覆蓋原事件／OperationId 原子兌換、F3 RowVersion 衝突整筆回滾、回覆遺失原鍵讀回、Host DI 與匿名端點拒絕。測試使用合成 SDK；沒有連 D365 或 LINE。F12 父 Action V2、核定 F12 測試邀請與精確清理仍未交付，未執行 LiveGS2，G1-5 未完成實機結案。外部雙模型審查因供應商額度不足未完成。

## 2026-12-11 02:17 Asia/Taipei (UTC+08:00) 整合後管理員綁定資料端複驗

整合分支 `f139e1d3235c4e0bdec160ecac39b0e7127abffb` 含 `D365AdminBindingStore`、`D365AdminInviteCurrentScope` 與 `AddLaneA` 的 goodshepherd20 條件式註冊。Release 定向 `D365AdminBindingStoreTests`、current-scope、purpose handler、second-admin endpoints 與完整 Composition 合計 89／89 通過；Host 可解析正式資料端，匿名入口授權拒絕不回 503。此為合成 SDK／Host 組合驗證。

目前 G1-5 尚未完成 LiveGS2。F12 父 Action V2、核定 F12 測試教會的正式邀請事件及同輪 Contact／有效角色／稽核讀回、精確清理證據仍未交付，故沒有建立邀請、寫入 D365、呼叫 LINE 或執行 AdminBinding_D365Readback。G1-5 狀態維持進行中；外部雙模型審查因供應商額度不足未完成。

## 2026-12-14 14:15 Asia/Taipei (UTC+08:00)｜G1-5-D365 獨立案例

D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\SpeechMessageProducts.GoodShepherd2.Web.Tests\Onboarding\AdminBindingStoreLiveTests.cs 已用安全入口編譯與列舉，僅一案。尚未執行。線 B 的 D365InviteCodeService 欄位讀取修正 ee0a2c887 及 19a7e1c51 尚未整合。正式交易會對 g201 的原 Channel 槽執行同值 CAS，推進 Account 版本，並使合成身分暫有管理員指派。執行前須確認測試範圍與原配發，測後按原鍵與版本清除稽核、指派、邀請與 Contact。未授予任何角色，未發出 LINE 訊息。外部雙模型審查因供應商額度不足未完成。

## 管理員綁定自有表讀回

2026-12-14 21:04 Asia/Taipei (UTC+08:00)｜G1-5 正式 D365AdminBindingStore 在 goodshepherd20／g201 自有表 LiveGS2 Debug 1／1。原事件重播版本不變、異事件拒絕，四列精確清理零殘留。D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g15-20261214210449/tests_net10.0_20261214210459.trx，C:/ProgramData/SpeechMessage/evidence/gs2/G1-5/binding-157e1112a6c14273850b9b374bc49c4a/readback.json，C:/ProgramData/SpeechMessage/evidence/gs2/G1-5/binding-157e1112a6c14273850b9b374bc49c4a/cleanup.json。手機簽收、F12 父交易與跨包權威另驗。外部雙模型審查因供應商額度不足未完成。
2026-12-14 21:07 Asia/Taipei (UTC+08:00)｜G1-5 實機待補（已接 D365）。首次 Release 在發碼前檢查 Contact 鍵失敗，未建立業務列。回執 D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g15-20261214210320/tests_net10.0_20261214210325.trx。1b5e0bb4c 調整 SDK 要求為 Entity 與 Attributes，保留原 Active 鍵及稽核斷言。離線 10／10，D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-a/TestResults/gs2/g15-key-1214/tests_net10.0_20261214210420.trx。只重跑失敗案例，兩次均依安全入口取得並釋放共用鎖、公告窗口。進度單檔 4c28abaad 已快轉整合 0657f85da4c2a2be2c45db7c34c8dd3f174cb205 並讀回遠端。程式待整合。

## 2026-12-15 10:30 Asia/Taipei (UTC+08:00)｜G1-5 跨包實機補驗阻擋
安全入口以 G1-5 篩選執行 3 案，結果失敗 3、通過 0。`AdminBindingStoreLiveTests` 在正式發碼前因 TimeoutException 阻擋；`AdminBinding_D365Readback` 缺完整協作測試回合；T01 QR 讀回缺有效維運素材。TRX 完整路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g15-admin-live-20261215\tests_net10.0_20261215081146.trx`，SHA-256 `BE06A37B2C649B5F5DBE5FB1C9D968F745ADFB6F10949D3FB47C4B2043D293B2`。本次未建立業務列、未發 LINE；既有 G1-5 自有 `IAdminBindingStore` 四列 LiveGS2 成功回執仍有效，第一輪自有表狀態維持「實機待補（已接 D365）」。F12、手機及 QR 素材列第二輪，外部雙模型審查因供應商額度不足未完成。


## 2026-12-15 12:16 Asia/Taipei (UTC+08:00)｜G1-5 LiveGS2 複驗狀態說明

10:30 安全入口執行的三個案例全部失敗。正式 `AdminBindingStoreLiveTests` 在 D365 SDK 操作逾時，沒有完成本次新的 LiveGS2 閉環；另兩個案例因協作測試回合不完整及 T01 QR 維運素材缺漏而停止。完整 TRX 路徑 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g15-admin-live-20261215\tests_net10.0_20261215081146.trx`，SHA-256 `BE06A37B2C649B5F5DBE5FB1C9D968F745ADFB6F10949D3FB47C4B2043D293B2`。本次未建立業務列、未發 LINE。

較早的 G1-5 自有表回執仍有效，因 10:30 複驗在發碼前逾時，沒有改動舊成功資料。該回執只證明本包 `IAdminBindingStore` 自有表的建立、重播、讀回及精確清理，不證明 F12 父交易、手機簽收或 QR 流程。成功證據為 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-a\TestResults\gs2\g15-20261214210449\tests_net10.0_20261214210459.trx`、`C:\ProgramData\SpeechMessage\evidence\gs2\G1-5\binding-157e1112a6c14273850b9b374bc49c4a\readback.json` 與 `C:\ProgramData\SpeechMessage\evidence\gs2\G1-5\binding-157e1112a6c14273850b9b374bc49c4a\cleanup.json`。本次沒有發現程式錯誤；狀態仍為「實機待補（已接 D365）」。
