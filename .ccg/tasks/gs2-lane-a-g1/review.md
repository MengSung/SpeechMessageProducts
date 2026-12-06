# 線 A G1 審查紀錄

- 2026-12-06 08:31 Asia/Taipei (UTC+08:00)｜CX-024 接 GS2-B-CX024-REVIEW-001 與 GS2-C-CX026-030-HANDOFF-001。現有原邀請、範圍與原宮格的離線定向 36／36；原作業尚未由共用結果向下游傳遞，同 Channel 多教會且首次無 Contact、四項同事務及發布讀回仍待。證據 G1-5/cx024-lane-a-baseline-20261206-082610/summary.json，SHA-256 20B7D0621B6F1897B8E4994A201EBCD605AE5E485751BBD2F4BE7A4686914670。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 02:25 Asia/Taipei (UTC+08:00)｜G1-0a 已補齊 01A 對照，候選 cfb89aaa6 的定向 Web Release 12／12，含匿名例外方法及 Host 資源釋放。沿用 d0b861591 既有測試站部署及嚴格 HTTPS 200 回執。摘要 G1-0a/01a-criterion-reconciliation-20261206-022355/summary.json，SHA-256 3A919C7CADB9109D781130E8E4EEE59A9216CE8A90A84BFE58655C34B1BE0027。無新部署。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 02:20 Asia/Taipei (UTC+08:00)｜G1-2 以候選 359627700 重驗並補齊 01A 六項驗收。Core Release 雙目標各 5／5、Web 3／3，含兩個真實 Kestrel 合成案例。回執 G1-2/01a-criterion-reconciliation-20261206-021933/summary.json，SHA-256 `8C3A59C6B1B92E6EF6BBEC6A873ECBD3A696CCC81B8D3E57EFAC10FDF0D7AB1A`。T00、已發布父 Action、同輪 F12、正式簽章與清理仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 02:05 Asia/Taipei (UTC+08:00)｜線 C 的三線組合樹 `c00b4d58d3ae` 串行 Release 全方案 32 組、13,411 項通過，零失敗及略過。建置 0 錯誤、68 則警告，次要文件、編碼、方案、M2 基線及進度守門通過。原回執 `M2/cx013-combined-gate-20261206-014750/test-summary.json`，摘要 SHA-256 `7677CF692FB1ADCB9CC71E574D56E0502C29E9CB501BACD324507B9ADD737D86`，測試 SHA-256 `F751AF746793A008A935ACF4E2199D3A09A0B82FF217B4B811FD60F6E8F7E557`。線 A 五包另以固定測試產物列出 10 個 `LiveGS2` 案例，回執 `G1-5/integration-candidate-16bc2952f/all-g1-live-inventory.json`，SHA-256 `DBFA4DF4E995B70916C7D0B00681493365627F24C6C042036D4D971F8DD4F688`。G1-3 的永豐沙箱三種結果另待銀行權威回執。此次僅探索測試名稱，不新增實機證據。指定組合未推送，仍待整合工作樹清理及實際 HEAD 驗證。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:54 Asia/Taipei (UTC+08:00)｜整合候選 16bc2952f 的 Release 全方案串行 32 組，13,359 項通過、零失敗及略過。Web 離線 1,213 項。 建置 0 錯誤、68 則警告，檔案說明 2,784 份、異動編碼 36 檔、進度頁 28／28。兩個 G1-5 LiveGS2 只列出名稱。回執 `G1-5/integration-candidate-16bc2952f`，建置 SHA-256 `E0E40B740AB2B67D904D745FFBC0D4B4EF66309799839438C48D529D628214CA`、測試 `FAB03B4B920649C5E165CA94536C0E4BD1BC803D86992854D07C3BCC3038E3B3`。依 GS2-C-CX013-THREE-LANE-PREFLIGHT-002 與 GS2-A-CX013-THREE-LANE-RECONCILE-005，以 B 7cdfbe108、C 5f52237bc 做直接組合，與線 C 逐批疊加得到同一完整 Git 樹 c00b4d58d3ae，逐檔零差異。樹比對回執 SHA-256 `058C2F7A56453F3195D552DBD120C04BEC614947F5E5833EE0B57E44B627799C`。線 C 同一組合樹 Web 定向 792／792，三線全方案由線 C 續驗。本輪未合併或部署。實機仍待 T01 公開素材、T00、CX-017 持久交易與權限。整合待清理通知，再以實際基底核對。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:43 Asia/Taipei (UTC+08:00)｜前版獨立候選 `ab3ee557e` Release 建置 0 錯誤、68 則警告，全方案串行 32 組、13,358 項通過，零失敗與略過，G1-5 實機案例只探索名稱。回執 `G1-5/integration-candidate-ab3ee557e`，建置 SHA-256 `81C2932158EDE40237F8B125E1F356683854EEA4D81EDFB46558FFFE7A057BC9`、測試 `0B9468A82B24244F2A0F28A86596746C6BE34B3F76123226253C2A3F3411F021`。新版候選 `16bc2952f` 納入後置註冊修正，29 個程式與測試檔逐份核對線 A。依線 B `GS2-B-CX013-INTEGRATION-PREFLIGHT-001`，以新版獨立候選與 `7cdfbe108`、`2bae87b45` 作 Git 樹預檢，三線組合樹 `e81668aa21d6` 無衝突，各線進度與線 C 三列清冊相符。回執 `G1-5/integration-candidate-16bc2952f/merge-preflight.json`，SHA-256 `9C9F480710881784E395E0018E95740CE5AA7F13420259803297F26CB17F81D7`。合併預檢只涵蓋指定提交，正式整合與實機仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:34 Asia/Taipei (UTC+08:00)｜回 `GS2-A-CX009-T01-DESTINATION-002`。以真實 Program 組合及最終容器注入合成的後置持久服務，原版重現通知未註冊。更新後線 A 在三線登錄完、唯一依賴容器建立前核對服務描述子。確認首次通知及唯一管理員用途均可解析，缺 T00、持久服務或錯組織的案例維持停用。僅使用合成依賴，組合與解析零 SDK、排程、發碼與推播。定向 99／99，Web Release 離線 1,213／1,213。回執 `G1-5/cx009-lane-registration-20261206`。重現 SHA-256 `69A534B02F2AC3CE960E484B74D67AE34C23E96D67A3CB5522A9E37585E655E6`、定向 `93F1A908C186EEB7D24D5669C7BF82450B051F0847BDD91E60E443C74373985E`、Web `53C2084EFD14178387FB969F936EF93CD66326BE2D54AD4ADB4CF25F4F901FE3`。現有正式接點及資料仍需線 B、C 交接，未執行 LINE、D365 或 LiveGS2。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:25 Asia/Taipei (UTC+08:00)｜CX-009 接 `GS2-A-CX009-T01-QR-READBACK-001`。CX-009 已接部署核定的公開 QR 設定，以目前 F3 數字頻道與官方網址比對，並正反核對正式案件 Lookup。線 A Web Release 離線 1,212／1,212。測試 Host 確認資料完整才註冊首次通知，缺 T00、邀請／綁定接點或異組織則保留停用。合成案例核對同一案件申請人的一次發碼及交付，異公開頻道或映射零帳戶讀回，非測試帳戶、異組織、錯 Lookup 或反查不符均零發碼及推播，租約全數歸還。部署時須先用同一 T01 的兩張公開 PNG 和官方加好友網址通過具名讀回，才將數字鍵與對應 `OriginalUrl`、`PreviewUrl`、`FriendUrl` 放入 `GoodShepherd2:Onboarding:AdminInviteQr`，另核對線 B 的官方 URL 對應。本次只用合成服務，沒有下載素材、銀行、LINE 或 D365 操作。初次擴大定向篩選曾選到一個實機案例，因缺交接值在連線前停止。複驗明確排除 LiveGS2，定向 97／97。回執 `G1-5/cx009-configured-source-20261206`。重現 SHA-256 `E8BE1E99723B3126E335B6328D479AA197473BE9075650CAE979BE546F224824`，定向 SHA-256 `5884799AF79558D33AEA5C14256DDA06B2EF9EC3B28CED05423F87632EEA9FCA`，Web SHA-256 `89AB132230893B7F2D05EBF19DB8B8F15E7EE38B34706C0AC04E847F9F484307`。實際素材、T00、持久發碼與兌換、CX-017 及正式驗收皆待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:13 Asia/Taipei (UTC+08:00)｜接 `GS2-A-CX011-IIS-PREFLIGHT-001`。透過 WinRM 核對 D365APP01 後，以 IIS 管理 API 唯讀查 `GoodShepherd2Test`。已解析專用 AppPool 身分，maxProcesses=1，重疊回收允許。取樣時該 AppPool 沒有執行中 worker，固定共用目錄及容量檔未讀到，故 ACL 及工作程序的有效權限仍未確認。IIS 站台與 AppPool 的環境變數集合皆未設定共享容量就緒旗標。該取樣未讀應用程式的合併組態。回執 `G1-3/cx011-iis-readonly-20261206-011343/summary.json`，SHA-256 `488A9E0520CC19E41FD72ACD5A142DB7A3F88F965EB0197C102A5954715F63B6`。WinRM 已關閉，未喚醒或回收站台、未改設定，也無銀行或 D365 作業。待核定的部署輪次先由維運交付固定共用目錄、容量檔及權限讀回，再以實際站台身分與同輪重疊的兩程序驗證合成查詢。測試回跳保持關閉。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:08 Asia/Taipei (UTC+08:00)｜CX-011，接 GS2-A-CX011-IIS-PREFLIGHT-001。以候選 `2e36c7253` 與線 A 相同的 `ActivationBankQueryCapacity` 原始碼（Git blob `02e78bacfba979100a9f4214804c78c826e04511`）執行獨立合成探針。原容量 1 的回執保留，這次另驗容量 2。兩程序最初各佔一份，滿額時拒絕額外查單。一方取消但未排空，另一方仍受限。排空後另一方可持兩份；該程序異常退出後兩份標記仍保留，存活程序查單計數不增加。僅在本機探針已確認退出及無任何銀行傳輸後清理本輪標記，接續一次查詢並排空至零。24 輪全數通過，每輪以低於或高於共享容量的設定確認零查單。回執 `G1-3/cx011-multi-permit-20261206-010818`，執行紀錄 SHA-256 `8A46713B38F113A1105B356FE329DBDF0E6AAC9FC565E3DD927D9B6598B5A254`。IIS 尚待原 AppPool 身分、固定共用目錄與容量讀回，以及同輪兩個重疊工作程序的合成查詢回執。測試回跳保持關閉，本輪無銀行、IIS 或 D365 操作。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 01:01 Asia/Taipei (UTC+08:00)｜整合候選 eda0a53da 的 Release 全方案串行 32 組，13,345 項通過、零失敗及略過。Web 離線 1,199 項。 Release 建置 0 錯誤、68 則警告，Core net462／net10.0 均有建置輸出。27 個程式及測試檔逐一核對與線 A a12ffb286 一致，90 只動本線三列。01A 五包的 36 個驗收項已核對，31 項有同名離線測試，另有雙目標建置守門。雙教會名額、信用卡拒絕與取消留有合成結果，實機待補。信用卡成功待 CX-023 書面幣別證明。另執行 Web 29 項與 Core 兩個測試目標各 26 項全數通過，兩個 G1-5 LiveGS2 只探索名稱。回執 `G1-5/integration-candidate-eda0a53da`。建置 SHA-256 `EDEF0A6232DA2E24EEB8243A08938DDCFF37313F99249AD29E61D6308713C685`、串行測試 SHA-256 `906126BB66687D6C31ACA4DDE0013DF49A0A75D66F9D0ADCB670F7FBEC38D622`、逐項驗收 SHA-256 `FFFB08161500C9F5D0DA6293C315AF5FEFC0A4AC6CD2EDD5FD122D8FFD05E17A`、來源範圍 SHA-256 `936324101C943ED752140AFAC443111A73E925BE1409F70BF86F29C04C24C749`。整合仍待線 C 清理通知及合併前依基底重驗，G1-5 實機與手機尚待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 00:43 Asia/Taipei (UTC+08:00)｜CX-009，接 GS2-A-CX009-T01-QR-READBACK-001。合成 F5 回執查詢期間改派名額、改綁案件或更換正式 Messaging 數字鍵。修正前三案各已發碼一次，後續才攔下推播。發碼前與交付前現沿同一案件和原名額各重讀一次權威範圍。修正後三案皆零發碼、零推播，既有發碼期間異動仍零推播，所有 SDK 租約皆歸還。定向 67／67，線 A Web Release 離線 1,199／1,199，文件 2,783 份、兩個 C# 異動檔編碼及差異檢查通過。本輪只有合成 SDK 與 F5，正式發碼仍待 T01 公開素材、T00 與持久接點。此處重驗是呼叫前防護，CX-017 的正式同事務與並行驗收仍待。回執 G1-5/cx009-preissue-scope-20261206，重現 SHA-256 `E0CA74E41B4425B7165C1CE4B049AA8F4D92EB7D975E2A221D4393064DE76B5E`，定向 SHA-256 `BB7B35D9C1CE520E979736D8AEE56DCAD9E122F54ABDD40F36E92D42A9DF7FC2`，Web SHA-256 `C7D2B08DB1A047EEEEEA3B27E7C32D0157F27CD63D979BBD0C38A6FD64FC95CC`。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 00:29 Asia/Taipei (UTC+08:00)｜整合候選 eb4f64e12 的 Release 全方案串行 32 組，13,342 項通過、零失敗及略過。Web 離線 1,196 項。 在獨立工作樹以遠端 `88e109a23` 為基底，G1-3／G1-5 的 26 份程式及測試與線 A `8126bd399` 逐檔相同。Release 建置 0 錯誤、68 則警告。與上輪比較，多列一則既有共用檔案的 CS8632，該檔在遠端基底與候選的內容相同。另驗 65 個方案專案唯一、進度頁 28／28、LIFF Node 154／154、2,783 份檔案說明及 32 個異動檔編碼。總覽及線 A 頁均渲染並確認頁首無紅色警告。`AdminBinding_D365Readback` 與 `AdminInvite_PublicT01Qr_OriginalAndPreviewMatch` 只探索名稱。回執 `G1-5/integration-candidate-eb4f64e12`。建置 SHA-256 `35317935AB4E50E2287C76E8A6B6A74103052000864A498D3EAEA859AC87034F`，串行測試 SHA-256 `B7BF30FE966C9B0F8C67142D4443ED370FAC888CD54D2BB1A999242D4B828524`，來源範圍 SHA-256 `B41EA0D44F25D32C967228479D8B17B24F723E35200DB0B1B4BD401BE7E15D95`，瀏覽摘要 SHA-256 `2920B0C197E244974007756B18BA75E3EDC6B33B6883E2FAE0D9206C1C90C3ED`。本輪沒有實機操作、部署或合併。等線 C 清理通知及整合基底核對，CX-009 等核定素材，CX-017 等交易、權限、欄位發布及實機，之後再辦手機驗收。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 00:09 Asia/Taipei (UTC+08:00)｜CX-009 已對實機入口使用的同一讀取方法補 HTTP 替身驗證。轉址及非 PNG 在讀本文前拒絕。有長度的超限回應在緩衝前拒絕，無長度的超限內容在讀取過程拒絕，已收標頭後的等待可取消。所有出口都釋放 HTTP 內容。取圖只用指定 HTTPS GET，未帶 Cookie 或 Authorization。定向 18／18、Web Release 離線 1,196／1,196，兩個 G1-5 LiveGS2 入口只探索。回執 G1-5/cx009-qr-transport-20261206。定向 SHA-256 AE6FCDD376E8B917B5C6B5E13128A048BEBB0DE85980D965828B627D690608A8、Web SHA-256 E3F98A4CE04B089BBEBF569A240A638146F796AF68066EBDA0C82603A57B90D0。本輪沒有實機連線，T01 原圖、預覽與核定映射仍待部署者提供。外部雙模型審查因供應商額度不足未完成。

- 2026-12-06 00:04 Asia/Taipei (UTC+08:00)｜CX-009 補齊 T01 公開 PNG 靜態內容驗證與具名實機讀回入口。已重現一般解碼只讀 APNG 首幀，修正後先檢查 PNG 區塊，拒絕動畫、截斷、錯尺寸或超限。兩張圖各自解碼後只接受完全相同的核定 LINE 加好友網址。合成定向 12／12、Web Release 離線 1,190／1,190，LiveGS2 只探索。回執 G1-5/cx009-qr-content-20261205。定向 SHA-256 5F11D90AC864A60A464B560DCBBF2BEAB893AF3B1E8F73049F3E6C1445BC607C、Web SHA-256 A7832A3ECAD07A29E81269540640C0D9C26978C98AD52E9EF000DA51B61989D8。實機等交接 GS2-A-CX009-T01-PNG-001 的兩個 HTTPS 取圖位置與官方映射。屆時以同輪測試鎖和匿名不轉址的 GET 驗 PNG，原圖及預覽各受獨立的下載上限，通過後只寫檔案雜湊。此輪沒有下載、公播或實機結果。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:48 Asia/Taipei (UTC+08:00)｜01A G1-3 拒絕與取消的狀態／訊息已補 Host-local 驗證。兩個真正 Kestrel 案例只由合成已驗原單證據觸發，各一筆原單查詢與一次付款結果保存，第二次查詢只讀既有終態。非本人零 SDK、零查單。沒有建單、配發、D365 寫入或銀行連線，Host 停止後釋放埠及暫存。Node 確認 declined 及 cancelled 各顯示固定訊息並關閉查詢，兩個付款選項不會重開。定向 2／2、Web Release 離線 1,178／1,178、LIFF Node 154／154。證據 G1-3/host-local-terminal-outcomes-20261205；Web SHA-256 859759A94B48953B9895B083B77BD49B56C13FE3924311740A810BBCB5D738C9；Node SHA-256 6D3B2E6A51F15158BA4F327A0090776D88987CC3C3FC2F391A53843E94FB954A。沙箱三路仍待，其中成功缺銀行書面可驗幣別，拒絕缺同原單且明示銀行已知拒絕代碼的權威回執，取消缺同原單的銀行終態回執。現行 §8.4 共用結果沒有可把查詢錯誤判為已知交易拒絕的證據；沿 CX-010 等共用審查與銀行資料，保留未知規則。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:38 Asia/Taipei (UTC+08:00)｜CX-017 線 C 修訂只新增計畫 2182de5cc 已重算檔案雜湊及驗證 10 項精確範圍。確認需要三個字串、一個 Lookup、一個替代鍵與五項方案納入。線 C 定向 102／102、部署離線 3,635／3,635。線 A 共用交易提案完成草稿，指出首次管理員尚無 Contact 時須核定共用頻道的權威教會定位，再傳原事件給同事務交易。稽核目標映射待 B、C 確認，發布、權限、正式交易、讀回及外審仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:32 Asia/Taipei (UTC+08:00)｜接續 CX-017 原事件回執。AdminBinding_D365Readback 在核對邀請、配發、Contact 及有效指派後，以同教會與原事件讀一筆當輪稽核。測試候選沿既有稽核欄位慣例，以 new_entity／new_recordid 指向正式邀請，實際寫入映射待線 B、C 共用契約確認。離線重現 7 案未檢查原稽核。補驗缺失、異事件／教會／實體／邀請、歷史、重複、截斷及回覆遺失後同案唯讀續查。定向 66／66，Web Release 離線 1,176／1,176，具名 LiveGS2 只探索。回執 G1-5/cx017-original-event-audit-20261205，定向 SHA-256 71032003472E25B0372F8AA5D1B68CB394786AD7E1D14FCA244630224AF6A7CE，Web SHA-256 DEB85DF336C7260819732B52096EF1C7C89D4006281B6626CEBE60E62A3241DD。未執行 D365 實機或正式同事務。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:25 Asia/Taipei (UTC+08:00)｜接線驗收及線 A 文件候選 c1bcde450e4a9bbbe89baaef68dfe0d38d4a95e9 已從遠端 88e109a23 重建。Release 全方案串行 32 組 13,198 項通過，零失敗、零略過，建置 0 錯誤及 67 則警告。Web 離線 1,094／1,094，具名部署案例只探索，進度頁 28／28，兩個頁面已實際渲染；65 個方案專案唯一、檔案說明及異動編碼通過。回執 G1-0a/integration-candidate-c1bcde450，建置 SHA-256 4B6639E08AD49A1C6C4C59B0940D47DF06B61DF26D08F189A55FCC608751689A、測試 SHA-256 AC28FF30001CA5B8307BE637A1F0F29A405F704FC1CD04EF792EF3025F3FF672。整合工作樹仍待原修改者清理及線 C 通知。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:23 Asia/Taipei (UTC+08:00)｜CX-017 接續 GS2-C-CX017-FIELD-AUDIT-001。依線 C 的離線回執核對 CR-A-007 稽核缺口。AdminBinding_D365Readback 現在先查已發布的 Contact 資料表稽核與 Active 單欄鍵，再查同一綁定欄長度及稽核，結構不合格即停止驗收。兩輪合成重現涵蓋停用或缺少欄位／資料表稽核、欄位錯配及長度不符；修正後定向 57／57、Web Release 離線 1,167／1,167，LiveGS2 名稱可探索。Web SHA-256 10CD9A3EBBBA9C58CC36F4BF5ED0F7EF846B507AC30B719C6699BADC16E95F33。回執 G1-5/cx017-admin-field-audit-20261205，定向 SHA-256 BC61E6885D3B877E21746F10192F3BCC3CA7EC93F08D82ED9877F35E5F087259。線 B 已用 GS2-B-CX017-ADMIN-TXN-ACK-001 核對同原事件的權威讀回方向，正式同事務入口及部署回執待交接。此輪零 D365／LINE 寫入、零實機執行。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:15 Asia/Taipei (UTC+08:00)｜CX-017 已沿現行 InviteRedeemRequest、InviteRedemption、AdminInvitePurposeHandler 與 IAdminBindingStore 核對管理員續接。發碼、兌換及管理員用途已有合成契約，正式入口仍需證明同一原事件的一次邀請使用、Contact 綁定、有效角色及稽核。已以 GS2-A-CX017-ADMIN-TXN-001 向線 B、C 交接現行缺口及同事務作法，並請確認原事件回執由何處重讀。核對後沿既有六組向量補驗回覆遺失及重播。此次僅核對程式與交接，未做 D365 或 LINE 寫入。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:04 Asia/Taipei (UTC+08:00)｜補齊 01A 的具名 `Deploy_Skeleton_ReadyOk`。借用線 A 的 G1-0a D365 鎖，只讀固定測試站就緒與 LIFF 首頁。Web Release 離線 1,161／1,161，`LiveGS2&WP=G1-0a` 探索列出此案。本輪只建置、跑離線及探索具名入口。部署及 HTTPS 200 實機沿用原回執 `d0b861591`，已知該輪工作站直連逾時，當時於 D365APP01 以固定 SNI 完成讀回。新回執 G1-0a/readiness-discovery-20261205-230419，Web SHA-256 9F99F430BB6DC7B8DAA9DD6F0498B0F78BAE3202CB3527D22D5D4C2C6C9334DE，探索 SHA-256 C5A282E6D67911C48932487E623AC74DA2E8FC3C89878EB85A49FC0EBF556E2A。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 23:04 Asia/Taipei (UTC+08:00)｜線 A 候選 `3a633b12914aa0d8907d2b16f4befeb3e5e70d95` 確認 Release 建置 0 錯誤、68 則警告。依 02 §4 以核定的本機測試庫串行完成 32 組，13,307 項通過、0 失敗、0 略過。本輪 LiveGS2 僅探索。回執 G1-5/g15-3a633b129-serial-20261205-224654，建置 SHA-256 BBA5573AC81A717EDA176B2E96954BDCE2D7A7C69571B8F186889EC9A876AE90，測試 SHA-256 F0492D9A2332ABAA324F7F6A90DEFE61CCD66FA4C3D12595928D110405CF36AC。G1-5 仍待整合、正式綁定與手機驗收。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 22:43 Asia/Taipei (UTC+08:00)｜01A G1-5 具名 LiveGS2 入口 AdminBinding_D365Readback 已可探索。核對 CR-A-007 發布鍵 Active、CR-B-003 原邀請／Channel／同輪兌換事件與主體摘要、F3 正反向配發、同教會 Contact 綁定鍵與歷史列拒重、F8 唯一有效 admin 角色及本輪指派。18 項合成檢查，定向 47／47，Web Release 離線 1,161／1,161，未執行實機。回執 G1-5/admin-binding-final-20261205-224117，定向 SHA-256 17C3D063BDACD579295099DBC91F88339BF0DCD89DAF51E0C00C3090ECD1788C，Web SHA-256 7BA6A944E936886E2B227E3CE23A1533BF5AE172927A4B9AAB2C366CBE313427，探索 SHA-256 4EE8DCBA95130294883ECFD7AE65F11B7D43068688B8D81992684AF660C8A131。線 B 六組共用兌換向量 GS2-B-CX017-REDEEM-VECTORS-001 已讀且雜湊相符，管理員適用同一原事件／範圍契約。兩執行程序的單次持久交易／稽核、已部署欄位與 Active 鍵、貼附原簽章事件回執、清理和三項手機案例仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 22:21 Asia/Taipei (UTC+08:00)｜CX-010 共用 F10 診斷提案登 GS2-A-CX010-REVIEW-001，合成基線 10／10，待共用外審。CX-011 限好牧人 Web 的候選通過本機兩程序 12 輪、定向 45／45、Web Release 離線 1,143／1,143，IIS 共享額度目錄未部署。CX-012 只以測試組態驗每月一次、總兩期，缺幣別仍未知。未連銀行或啟用回跳。外部雙模型審查因供應商額度不足未完成。高風險外部安全審查及最終驗收待補。

- 2026-12-05 21:33 Asia/Taipei (UTC+08:00)｜已補 G1-3 具名 LiveGS2 入口 `Activation_TwoChurchesConcurrent_DistinctSlots`。限 goodshepherd20 與線 A 原 F12 的兩組代碼／帳戶／意圖，本輪 UTC 內核對原付款意圖、F3 完整配發鍵、帳戶及名額雙向歸屬與產品 Channel。不同教會可共用 Channel，但必須取得不同正式名額。15 案合成覆蓋，定向 55／55，Web Release 離線 1,140／1,140，具名探索通過。回執 allocation-readback-20261205-213248，定向 SHA-256 BB2679AFDF6DC686F0A91F24302D9FC48C1C8B2E2D14F69A060CB214BC2918B7，Web SHA-256 BC122A845F8685F9600DD8A91E60A2C6D8B7B4E0BB320FF59EC286FE2C13C696，探索 SHA-256 635FF5EE51D766C081B53DE9B1CB09408B7C5C1294068A0DC21EE1CE58D560DB。只做離線測試與探索。實機仍待兩份 F12 原清冊、零配發寫前基線、付款及同輪並行回執、實際讀回和原清冊回收。CX-004 缺銀行幣別時維持未知、原單不重建，付款成功、配發和後續啟用不得據此通過。CX-003 手動續配仍等線 C 正式入口。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 21:24 Asia/Taipei (UTC+08:00)｜G1-2 補上 Review_SignedPostbackSimulation_Readback。外部受控回呼完成後，本入口按同案、版本、營運 Contact 與本輪 UTC 核對 F9 核准及產品案件，並讀回同一案件 Lookup 的唯一 F12 帳戶與測試旗標。合成驗收 9 案，含舊版、錯案、錯審核人、舊裁決、重複帳戶及非測試帳戶。定向 56／56、Web Release 離線 1,125／1,125，兩個 G1-2 具名實機測試均可探索。本輪未送簽章事件，也未執行 LINE 或 D365 實機。待 CX-006 的 T00、CX-001 的 F12 正式保留與確認、回呼及精確清理回執。外部雙模型審查因供應商額度不足未完成。回執 G1-2/review-decision-readback-20261205-212308。focused.log SHA-256 19C77A9FA43F4B7CC66F2169DAA98D9F96E341A52155BDDD7C7F490ADF11377F，discovery.log SHA-256 C4C998FD7D17C98B14E163570CB49AF4C961712AA6428BB410974C7FC1E53184，web-offline.log SHA-256 613855D6D3EDEAD7727A1242C8B1B193096C60E32DA8FF4675E8E6E0DA6928D7。

- 2026-12-05 21:18 Asia/Taipei (UTC+08:00)｜G1-2 補上具名 LiveGS2 入口 ReviewFlex_PushedToOperator。由正式送件流程推送，不由測試補送。測試依本輪案件、版本、UTC 起點、平台、測試 T00 與手機 B，只讀 goodshepherd20 同一受理批次。先借線 A 的 D365／LINE 鎖，再核對正式案件版本與 F5 唯一鍵、收件人摘要、已接受終態及時間。合成驗收涵蓋舊版、錯收件人、不確定、舊批次、重複及查無，零寫入。定向 50／50、Web Release 離線 1,116／1,116；LiveGS2&WP=G1-2 探索列出該入口。CX-006 獨立 T00、測試平台及手機 B 信任資料待使用者交接；本輪零 LINE、D365 操作。Review_SignedPostbackSimulation_Readback 及 CX-001 仍待正式交接。外部雙模型審查因供應商額度不足未完成。 回執 G1-2/review-flex-receipt-20261205-211536，定向 SHA-256 28C54AD0E9672572FB65DB3C973368C187857E14313F42248F5963082FF1539A，Web SHA-256 D84C4CCC04FDC45F61F9F9E8D84B777092C083FE8D67AB0567E8CFA53C51E5A5，探勘 SHA-256 B633BB54BF35F8F534032B57C951328FAA8602560E4B520568ED7AC3D584F9F1。

- 2026-12-05 21:09 Asia/Taipei (UTC+08:00)｜候選以已發布報告同步到 b5f5ff9f9，完整合併樹比對一致，.NET 與 PowerShell 來源保持同一受測內容。G1-5 六項具名案例兩目標各 6／6，AdminBinding_D365Readback 尚無實機入口。高風險安全審查及交付驗收待補。外部雙模型審查因供應商額度不足未完成。六項測試日誌 SHA-256 A66371D7143B59ECDAC80419C8D003F7FA0B22F245D3CA5191AE9A344F57CAB7。 回執 g1-acceptance-preflight-20261205-210809，Web LiveGS2 探索 SHA-256 0413462DF8E2E1DBA793F31C038FC13B5A33FF0702D8BEB76EE0C05839D9F0F6。本次只做本地探索。

- 2026-12-05 20:59 Asia/Taipei (UTC+08:00)｜線 A 候選 b55ed2bed150f188a9ad25969e102adbac672822 的 Release 全方案串行守門。建置 68 則警告、0 錯誤，依 02 §4 離線篩選在核定 LocalDB 跑完 32 組，13,237 項通過、0 失敗、0 略過。包含上一版並行曾失敗的 Windows 匯出讀者鎖與 M1 手機交接合成測試。回執 g15-b55ed2bed-serial-20261205-204629，建置 SHA-256 3E846AE55C1A742378FBA1CA1B71C05551A13E008EAF8622F92410E671F5F448，測試 SHA-256 3136F8EA7077A4699F4158E742FFD3535647F38897C72BABD1F57D3A969638D3。正式邀請持久化、QR、T00、手機與 G1-5 正式合併仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 20:45 Asia/Taipei (UTC+08:00)｜G1-5 首次管理員邀請以 F3 正式數字 Messaging 鍵核對 QR。原版重現發布資料同時帶入異頻道數字鍵、權威 Channel 已停用、發碼間數字鍵改變，三案都未拒絕。修正後發碼前讀回組織、名額反向教會、正式 Channel Lookup、產品池、營運狀態與公開數字鍵；前兩案零發碼，發碼中鍵異動保留原作業且零推播。組織錯配與原有名額移轉／案件改綁案例均通過，租約全部歸還。Web 定向 56／56，Release 離線 1,109／1,109。只用合成 SDK 與推播替身，公開 QR 來源仍待 GS2-A-G15-QR-PUBLICATION-002。外部雙模型審查因供應商額度不足未完成。 回執 initial-invite-f3-messaging-20261205-204222。重現 SHA-256 0CE9AA25CB53EE1CABA984A33E2D1D0E8CF507D0D85347AF9CC0B3B2B735C1BF，修正定向 SHA-256 EA94B22167A224F2B8838AF990DE139FBF2CA2B1DE6ABEFAF0218096E8E2948B，Web SHA-256 B9F5EF1DD450FCBEDDE3D6A3A17EF6424C1290A835D46223125F46C4D70396B4。

- 2026-12-05 20:37 Asia/Taipei (UTC+08:00)｜線 A c9c89e021 全方案 Release 建置 0 錯誤、68 警告。全方案單輪 32 組，13,231 項通過、2 項失敗、0 略過。失敗是部署測試的 Windows 讀者鎖釋放時序及 M1 手機交接的合成逾時。相同編譯產物定向 10／10，部署專案依同離線篩選重跑 3,610／3,610。其他 31 組皆在首輪通過；尚無全方案單輪全綠回執。檔案說明 2,771 檔、異動編碼 23 檔、方案 65 專案唯一、進度頁測試 28／28。基底同步至 69fd41fa4 時執行來源無異動。外部雙模型審查因供應商額度不足未完成。 回執 g15-c9c89e021-solution-20261205-202652。建置 SHA-256 9645FACE8FCEA9CBEE041E4D61811A6BFDFB95766ECCCEC6F4EBCE99ED277373，首輪測試 SHA-256 5F778E6AB362396E91FC4D0DC5F12F06EE8C58BB07408C5915466A9835A5AE10，部署複驗 SHA-256 12FF33EBC9A06F5F13FB6CD6177050B55E0932D4A9FA8350C2E94C77C39EC764。 90 與線 A 進度資料已推送 69fd41fa4e94b80e61c3a74dd66ad00e17f11f22，遠端 SHA 相符，總覽與線 A 分頁無頁首紅色警告。瀏覽回執 SHA-256 898D8B411BA176F43F018D76FC23D571AC58B5985B75EE939F09640A900AA9AA。

- 2026-12-05 20:24 Asia/Taipei (UTC+08:00)｜G1-5 首次管理員邀請的 F5 同案回執。先重現 6 種不完整紀錄仍被視為已交付。修正後驗正式批次名稱、整案與訊息摘要的小寫 SHA-256 形狀，以及 F5 的安全 sender 註記。批次名稱錯誤、摘要缺失或格式錯誤、註記不符均拒絕視為已交付，零重新發碼、零 LINE 傳送，租約全數歸還。完整回執的已接受重送仍跳過發碼，未查到回執時仍保留原配發鍵。41 項定向、1,105 項 Web Release 離線與 F5 資料層兩目標各 20 項通過。無 D365 或 LINE 實機寫入。外部雙模型審查因供應商額度不足未完成。 回執 f5-receipt-contract-20261205-202054。重現 SHA-256 CB853466BA35812F7931BA3DAF108FDCF9FFEF591027545717255D36D6A68A1B，修正 SHA-256 9B0BE71212B855C733F0B922780689ACA8761FD659DA380D4C95025C6BACABC4，Web 離線 SHA-256 F046C52B6F76D56C6D00EEE9F76A1DFC856212500B6127D6CD17812D8677D7D4，F5 SHA-256 BFD8B154E996B7F1105AD84E37ACFF3D23F93811012CFE09AC6829F8158F4F12。

- 2026-12-05 20:15 Asia/Taipei (UTC+08:00)｜CX-004／CX-005 以真實 Kestrel 和合成銀行應答驗證正常回跳的第二段原單查詢。§8.5 和 §8.4 收到同一取消權杖。§8.4 收到期限取消但尚未排空時，第二筆立即回通用 429，零追加銀行查詢或儲存操作。排空後可再查原單，缺幣別維持通用 202，無效簽章回通用 403，兩者皆零付款、D365、排程與宮格寫入。定向 37／37，Web Release 離線 1,099／1,099，回跳 12 案連跑五輪共 60／60。只證明單一 Host；共用站跨程序上限等 GS2-A-CX005-SITE-QUERY-LIMIT-001，信用卡成功實機仍待銀行幣別證明。外部雙模型審查因供應商額度不足未完成。 回執 cx005-original-query-drain-20261205-201057。定向 SHA-256 E1EF04E74B667E57109CB66EDF81C5547EDF66AEA3D9488B5588D5643037FEDE，Web 離線 SHA-256 C7834E22AF0EE99AF8BA15DF15B0B144DDF036E289CE4E52C53B269DF37F68D3。 首輪 Web 篩選未排除 Live3P，三案失敗。T01 寫入在鎖／交接前置被拒絕，另兩案為 F11 就緒與 F6 設定欄位數的唯讀探針。首輪 SHA-256 C276C239BB260F615F9B9CE15BADE8785F13CE928C2D085BFBC3952B73DE6BB9。以 Category!=LiveGS2 與 Category!=Live3P 重跑 1,099 案皆通過。

- 2026-12-05 20:00 Asia/Taipei (UTC+08:00)｜CX-004 GS2-A-G13-CX004-DIAGNOSTIC-001。§8.4 合成回應已驗簽且商店、原訂單、信用卡類型與金額相符。幣別缺席時，F10 目前回未驗證與空 ProviderStatus，啟用服務仍維持未知、零建單、零啟用，但同時遺失銀行已回報的非機密原狀態。 F10 10／10、產品原單轉接 22／22。回執 cx004-bank-status-preflight-20261205-195935，F10 SHA-256 8372E0229DF0F56A0E23807C5B0D7DACAC5682623FD122E1C18A65DDFCAFF344，產品 SHA-256 7710E94EBDBA4B7EBBB9D8E18D4C3D4493DB6F18D55CAE0814E4B3A7C1D874B5。 已依 02 §8 提共用 F10 變更單。建議只傳已驗同筆的非機密銀行診斷，幣別不足維持 Verified=false，授權的原單查詢沿既有欄位記錄，匿名回跳未有可驗幣別時零付款、名額與入帳寫入。無效簽章、錯商店、錯單、錯金額或錯付款類型皆不帶交易診斷。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 19:56 Asia/Taipei (UTC+08:00)｜核對線 B 指定的 goodshepherd20／g201／T01。F12 清冊的正式帳戶與 Channel 讀回和 CX-008 的角色範圍相符。保存的 SDK 讀回有一個啟用 admin，當時有效管理員會友指派為零。F12 測試租戶和邀請 139 項、F6 測試邀請 59 項離線通過，包含由已存 admin 邀請一次性建立角色指派。 本輪只讀保存證據，沒有信任歷史指派作即時授權，未作 D365 或 LINE 寫入。外部雙模型審查因供應商額度不足未完成。 回執 SHA-256 DE55A79F883081F43AC6F68C8438DE61A0EE0C93E3DD57560551FC81B85A7126。

- 2026-12-05 19:48 Asia/Taipei (UTC+08:00)｜C-047 線 B 6e137909c 管理中心與線 A 05fe99d6a 真實 Kestrel 的本機配對 2／2。落地頁 200，伺服器回傳的 controller 與線 B 版控一致。第一次 POST 成功後丟棄回覆，重送同一操作。在原 Channel 仍有效時只保一筆合成邀請；改派時舊操作回 403，零新增寫入。無權限時只收到 GET 403，零 POST。離頁清除明碼、監聽與計時器，Host 釋放埠與租約。 測試 SHA-256 C285FA369B8F27A41830BB9C46D0D2D6BCDA9990427222ADDB8F7A30970EF4C7。使用合成身分與 Host-local 邀請儲存。正式管理中心合併、CR-A-007／CR-B-003、F8、QR、T00、D365 持久讀回與手機仍待。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 19:38 Asia/Taipei (UTC+08:00)｜線 A 候選 74eacc4d5 的 Release 全方案建置 0 錯誤、68 則警告，32 組合計 13,226 項離線測試通過，零失敗、零略過。方案 65 專案、檔案說明 2,771 檔及異動編碼 20 檔通過。回執 g15-74eacc4d5-integration-20261205-192653。建置 SHA-256 DD97FBD538F8CA25BAC1ED03EB3A79FD906517C7FEE51FB595AA0D6E24576E7E，測試 SHA-256 24EA40BEE5ECCC8CDC8BB7AB51FF73173C904B53BDAC5479368C7BE2B07E9A16。 實機待補 CR-A-007／CR-B-003、F8 管理員種子、管理中心、正式 QR、T00、持久發碼兌換及手機。外部雙模型審查因供應商額度不足未完成。高風險安全審查及最終驗收待補。

- 2026-12-05 19:26 Asia/Taipei (UTC+08:00)｜C-047 第二位管理員發碼入口接上線 B 現有 F3 唯讀查核。F8 教會級 Create 通過後，以固定 goodshepherd20 的當前配發重驗名額反向歸屬與 LINE Messaging Channel。合成 SDK 經真實 Kestrel，正確配發只回短效操作憑據，異教會或錯 Channel 回 403，三案均零發碼與零 SDK 寫入，租約均歸還。新增 3 案修正前皆重現 503，定向 69 項及 Web Release 離線 1,098 項通過。通過回執 SHA-256 27F2D7D0FC83586609662ECF7694A8859BDF3C4CAAF4DD64555290E4D71FE9E6 及 86D643EC735FB2CBEFC834D179FBCCAAD619260AC2F5BAF0A95394C2337EBC8D。 正式管理中心、F8 種子、持久邀請與 CR-A-007／CR-B-003、QR、T00 及手機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 19:20 Asia/Taipei (UTC+08:00)｜G1-5 候選 52c914423 同步已推送的 dcc34b268 後，Web Release 離線 1,095 項、Core net10.0／net48 各 624 項通過，均零失敗與略過。管理員用途、第二管理員發碼及信用卡回跳的 15 項隔離與資源案例連跑五輪共 75 項通過。 外部雙模型審查因供應商額度不足未完成。管理員授權與綁定的外部安全審查及最終實機驗收待補。

- 2026-12-05 19:11 Asia/Taipei (UTC+08:00)｜整合基底 5278c016d，候選 5884c62e2 Release 0 錯誤、68 則警告，32 組 13,148 項離線通過，零失敗、零略過。 單獨前輪缺 EINVOICE_TEST_DB 造成電子發票 LocalDB 測試錯誤，已以核可本機測試資料庫組態重跑完整現行基底。信用卡付款成功實機待補，等銀行幣別證明。測試站回跳待全站限額核定，REGULAR 待排程，CX-003 正式 F3 入口與兩教會實機配發待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 19:01 Asia/Taipei (UTC+08:00)｜CX-005 回跳的 §8.4 原單查詢若驗簽失敗，現在由原 HTTP 入口回 403、通用訊息、零付款及名額寫入。缺幣別及逾時維持結果未知。修正前定向三案中驗簽失敗案例重現回跳接受。修正後原單驗證、Kestrel 回跳、試用及付款意圖資料層共 55 項通過。 G1-5 的隔離候選 8dea6bbe3 已套上 CX-005 修正。Web 定向 72 項、Core net10.0／net48 各 21 項通過。已驗空／異教會及異 Channel、C-047 即時重驗、重送與用途隔離。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 18:52 Asia/Taipei (UTC+08:00)｜C-013 的 Host 付款意圖資料層 19 項通過。新增 4 案驗空教會、錯帳戶主鍵、缺教會 Lookup 或讀回異教會時，建立、結果更新、試用階段更新皆零 SDK Create／Update，租約全數歸還。 回執 g13-c013-host-payment-intent-20261205-184952.log，SHA-256 27C71D1B8EBC7FC6C4D72B58B7D0E9E6839A97FA74C42C61076BB6D5C0F671BD。C-043／CX-004／CX-005 候選 418472c56 的 Release 建置 0 錯誤、68 則警告，32 組 13,120 項離線通過，零失敗與略過。 合併候選含後續變更，另跑同版守門。外部雙模型審查因供應商額度不足未完成。

## 2026-12-05 18:46 Asia/Taipei (UTC+08:00)｜續配後的生命週期

- CX-003 續配接續使用正式 F3 原配發結果，重驗當前名額及 Channel 後，沿同一付款事件接續生命週期與宮格。合成驗已付款等待轉正式啟用，零銀行呼叫、零舊配發申請重建，兩次 SDK 借用均歸還。定向 39 項通過。
- 正式 F3、站內營運入口及權威讀回待線 C。外部雙模型審查因供應商額度不足未完成。

## 2026-12-05 18:40 Asia/Taipei (UTC+08:00)｜F12 測試帳戶及 g102 回收

- CX-001 產品接點先重驗同一組織、產品、案件、預留代碼與效期。測試沿現有 C-041 Create 及 Lookup 鍵，併發由原鍵裁決，回覆遺失沿相同案件及代碼讀回，既有帳戶零更新、零設定測試旗標。 40 項定向合成通過，正式 F12 入口與實機待補。
- CX-002：g102 已由線 C 沿原清冊精確回收，清冊移除，三鎖釋放，回收前後 CR-A-008 核對皆回 0 且輸出雜湊相同。
- 外部雙模型審查因供應商額度不足未完成。

## 2026-12-05 18:34 Asia/Taipei (UTC+08:00)｜CX-005 全站容量與付款接線

- CX-005 測試站 GoodShepherd2Test 確認單一常駐工作程序，IIS 允許重疊回收。全站限額須等核定單程序回收設定，或等跨程序限額驗證，才可啟用回跳。協助單 GS2-A-CX005-SITE-QUERY-LIMIT-001 待決。
- C-043／REGULAR 的候選 418472c56 已將固定測試站、原單查證、定期排程及付款後接續接入 Host。缺核定排程只提供查詢，未填入銀行扣款頻率，定向 60 項通過。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查及最終驗收待補。

## 2026-12-05 18:26 Asia/Taipei (UTC+08:00)｜CR-A-008 實機資料驗收及 G1-5 同步

- CX-002／CR-A-008 在 goodshepherd20 專用 g102 通過 LiveGS2 1／1。固定兩筆爭用試用意圖，驗四個持久階段、同一原單、舊版本拒絕、UTC 查詢時間、付款意圖零殘留。銀行前置以合成證據替代，本輪沒有銀行請求。
- 固定線 A f04fcdc8c 的 Release 建置 0 錯誤、68 則警告。32 組 13,085 項通過、零失敗與略過。
- G1-5 候選 55faf613b 同步 G1-3 查單及回跳後，Web 定向 58 項、Core 雙目標各 21 項通過。測試於管理員綁定接點注入宮格替身，保留線 B 無權威環境時的拒絕。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

## 2026-12-05 18:11 Asia/Taipei (UTC+08:00)｜信用卡回跳與原單候選

- CX-004／005 的 C-043 候選 515825339：固定商店的回跳查詢先核對原單及金額，再由原單查詢核驗幣別。已簽但缺幣別維持未知，錯金額拒絕，兩者均不交付寫入；只有完整證據才交付同一付款意圖。 定向 35 項合成驗證通過。
- 候選 65afa08d9 以合成期數、週期、頻率驗證 REGULAR 原單及銀行頁受理。正式測試排程列 GS2-A-G1-3-REGULAR-TERMS-001 待核定。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查及最終驗收待補。

## 2026-12-05 18:01 Asia/Taipei (UTC+08:00)｜試用本人入口

- 真實 Kestrel Host 按核定測試組態註冊。本人從正式案件 Lookup 按伺服器報價取得首次綁卡頁，其他申請人沒有資料庫或銀行呼叫，重送只顯示處理中。兩次 SDK 借用均歸還。 所有金流及目錄依賴均是案內合成替身。
- 外部雙模型審查因供應商額度不足未完成。

## 2026-12-05 17:55 Asia/Taipei (UTC+08:00)｜試用綁卡及原單提交候選

- CX-002／CX-005 的試用流程以原意圖衍生 BindNo。固定測試商店在原匿名 POST 查 F10 後，只有驗簽及原綁卡關聯相符且取得條件保留者可送同一原單。綁卡、受理與付款分開，未核驗幣別保持未知。 合成驗錯 BindNo、簽章拒絕零寫入、超限不查銀行、未知不重送、並行回跳只有一次建單、只保存已核對的非秘密診斷。定向 14 項通過。
- 尚待原單查詢候選整合、正式測試站固定組態和單 Host 容量、銀行回跳與新 F12 清冊實機讀回。CX-004 信用卡成功實機待銀行幣別證明，CX-006 待 T00。 外部雙模型審查因供應商額度不足未完成。外部安全審查及最終驗收待補。

## 2026-12-05 17:44 Asia/Taipei (UTC+08:00)｜同步後全方案及跨線回執

- 整合基底 b4236d316 上的線 A 候選 a2c3b47ac，Release 建置零錯誤、68 則警告。依 02 §4 原測試篩選以程序內 LocalDB 設定逐組執行，32 組共 13,079 項通過，零失敗及略過。 初次執行缺電子發票程序設定且一項 LocalDB 預先登入逾時，重跑已補齊程序設定並保留 SQL 測試。
- CX-002／C-043 獨立候選 bb5ace2e1 只在持久階段確認已保留原訂單時查該原單。歷史空值與較早階段皆零原訂單查詢，未驗幣別或僅已授權仍未知。定向 16 項通過。
- CX-001 三個合成案件已在線 C 核對唯一主鍵、組織、產品及帳戶 Lookup。尚無 D365 資料列或預留代碼，正式共用入口交接後才驗 F12 保留與清理。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查及最終驗收待補。

## 2026-12-05 16:05 Asia/Taipei (UTC+08:00)｜CX-003 續配邊界

- CX-003 線 A 續配服務先重驗 F8 及同教會原付款意圖，再依原配發鍵請求 F3。合成驗證池滿、跨教會、原結果回覆遺失及重送，續配無銀行依賴，付款零改寫。Web 離線 1,013 項通過。 Web 回執 g13-cx003-product-check-20261205-160208.log，SHA-256 75E6FB7AEB6DF71B14034E3E08297EC122E69CCDC9D5A0CF8B31B19D9FD3B099。
- 正式 F3 權威介面、站內營運入口、配發後接續生命週期及實機讀回待線 C 交接。外部雙模型審查因供應商額度不足未完成。

## 2026-12-05 15:49 Asia/Taipei (UTC+08:00)｜CX-002 試用持久階段

- CX-002 已核對 CR-A-008 發布讀回。SDK 轉接以原意圖、原商戶訂單及資料列版本條件推進試用階段，歷史空值不推定。Web 離線 999 項，Core net10.0／net48 各 603 項通過。 確認存取只按原意圖推進。合成測試包含歷史空值、跳段、回覆遺失、重啟後讀回和並行保留，測試租約回到基線。
- 綁卡與原訂單銀行接線、重啟後的端對端續辦及實機讀回待補。信用卡付款成功實機待銀行幣別證明。外部雙模型審查因供應商額度不足未完成。

## 2026-12-05 12:56 Asia/Taipei (UTC+08:00)｜CX-005 全方案離線守門

- `c729657fe` Release 建置零錯誤、68 則警告。全方案離線 32 組、13,039 項通過，零失敗及跳過。回執索引見 G1-3 報告。
- CX-002 獨立 C-043 候選 `f7e44e41e` 查單定向 10 項通過。試用缺權威階段維持未知且零銀行查詢。CX-003 已取得線 C 候選讀回契約，CX-001 預留代碼差異已再次交接。
- 外部雙模型審查因供應商額度不足未完成。銀行幣別證明與高風險安全審查仍待補。

## 2026-12-05 12:42 Asia/Taipei (UTC+08:00)｜CX-001 至 CX-006 接續與回跳離線驗證

- 已向線 C 交接 F12、CR-A-008 與 F3 原交易鍵；回執及待補證據見工作包報告。CX-004 缺銀行幣別證據及 CX-006 待 U1。
- C-045／CX-005 唯一匿名信用卡 POST 已加入來源上限、全 Host 併發上限與查詢期限。合成 Web 驗錯商店、簽章、交易類型、超限零查詢、逾時還原額度及事件重送零寫入。完整 Web 996 項通過。外部雙模型審查因供應商額度不足未完成。最終安全審查及實機待補。

## 2026-12-05 12:23 Asia/Taipei (UTC+08:00)｜C-043 候選同步後驗證

- C-043 兩筆提交重放到線 A 76e236c41，差異核對等價。候選 73459c316 Release 建置 0 錯誤、68 則警告，依 02 §4 共 32 組、13,049 項離線通過，零失敗及跳過。測試提交 12cd75669 新增 F10 查單轉接與啟用付款服務的串接案例。缺幣別時改選方案與手動查詢都只查原單，兩次均維持未知，零建單、零付款頁及零成功意圖。定向 10 項與 Web 全套 997 項通過。回執索引見 G1-3 報告。
- 實機探索已確認可選取 G1-1 Webhook／送件及 G1-3 付款意圖讀回。G1-2 審核、G1-3 沙箱及兩教會配發、G1-5 綁定實機案例待補。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

## 2026-12-05 12:06 Asia/Taipei (UTC+08:00)｜同步 G1-4 與共用 F4 後的全方案驗證

- 線 A 以 a5c71673a 同步 G1-4／共用 F4，八筆提交逐一核對等價。候選 da4bba859 的 Release 全方案建置 0 錯誤、68 則警告，32 組共 13,030 項離線通過，零失敗及跳過。C-043 的共用 F10 查單仍在獨立候選。
- 共用 Hosting 的四筆固定合成 QR 以實際 PNG 4／4 重現預設掃描回 null。純 QR 解碼 4／4 還原原內容，逐筆配置回基線，已登 GS2-A-G1-3-HOSTING-QR-002。共用測試修正待維護端處理。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

## 2026-12-05 11:52 Asia/Taipei (UTC+08:00)｜G1-3 名額拒重與並行隔離

- D365 9.1 名額申請兩種已知重複回覆只依教會、操作、原付款事件讀回勝者，查無勝者保留原始錯誤。合成並行兩教會各建立一張申請，名額、Channel 與宮格作業各自相符，六個短期租約均歸還。修正前重現 D365 9.1 回覆失敗，修正後 Web Release 離線 700 項、名額定向 24 項與兩教會並行額外 8 次通過。兩教會實機配發待補。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

## 2026-12-05 11:43 Asia/Taipei (UTC+08:00)｜C-043 全方案守門未通過

- `dd83473e2` 的 Release 全方案建置 0 錯誤、68 則警告。全方案離線 32 組共 12,677 項通過、1 項失敗、0 項跳過。唯一失敗為 Hosting QR 解碼空值。候選定向 1／1 通過，以付款變更前版本再跑 12 次重現同一失敗 1 次。已登協助單 GS2-A-G1-3-HOSTING-QR-001，證據索引見 G1-3 報告。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

## 2026-12-05 11:28 Asia/Taipei (UTC+08:00)｜G1-3 全方案驗證與 C-043 候選

- `78036565e` Release 全方案建置 0 錯誤、68 則警告，依 02 §4 離線篩選共 32 組、12,659 項通過，零失敗及跳過。證據索引見 G1-3 工作包報告。
- C-043 候選 `9ee040b48` 與 `dd83473e2` 的 Payments 227 項與好牧人 Web 9 項已通過。永豐既有沙箱原單未回明示幣別，付款仍為結果未知。候選全方案驗證與各項實機待補。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

## 2026-12-05 11:08 Asia/Taipei (UTC+08:00)｜G1-3 F12 清理、生命週期與 G1-2 續辦

- 線 C 已依原 F12 清冊回收 g101，核對名額、測試資料與清冊，精確清理回 0。 回執 SHA-256 75BB8D048431A8E6FF2FD52CE6F2CF8E78023AE4C7F8DFEFFD61714C607C04AB。
- G1-3 生命週期轉接以單一 D365 交易寫入帳戶狀態及來源事件。合成測試核對試用期限、跨教會／錯付款方式／錯名額拒絕、帳戶版本競爭與提交回應遺失後讀回。Web 定向 100 項通過。生命週期產品實機及銀行接線待補。 證據 SHA-256 706B16989CD93153E5138CA6E0D40DDF8636FC7306C6FE4EE90143C63939F5A7。
- G1-2 原案件帳戶讀回新增 D365 9.1 重複記錄回覆的回歸驗證。兩種 SDK 重複資料錯誤皆以原案件 Lookup 讀回勝者，既有帳戶零更新。線 A 20 項定向通過，已準備獨立修正候選。 證據 SHA-256 04EA1BDEAF490D14BF13F2FD85DB5582AD1D35AF03BDFE844A9656B502584D79。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

## 2026-12-05 10:52 Asia/Taipei (UTC+08:00)｜G1-3 付款意圖讀回

- G1-3 付款意圖在 goodshepherd20 g101 實機 1／1。D365 9.1 併發 Create 返回 0x80040237，修正後與 0x80060892 均只以原教會＋用途鍵讀回勝者。兩筆並行保留同一原單及原啟用方式，列版本及 UTC 查單時間正確，付款意圖清理至零。未連銀行，已通知線 C 回收 F12 教會。 實機 SHA-256 97EFF26716C5DD20DF38797FB4A66E8A7E1AFF78569797F11776E8DB8DDB5437。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查、金流實機與最終驗收待補。

## 2026-12-05 10:47 Asia/Taipei (UTC+08:00)｜G1-3 SDK 實機與 G1-5 續作

- 線 A 已將 G1-3 同步線 C 整合 da160a160。前一候選 8726110b6 全方案 Release 32 組 12,642 項離線通過。同步後試用期滿清理修正定向 65 項通過。 測試 SHA-256 DA87036EEACAEBE4B9B51221BDA56C2E24BA66D083A3E6C27E3F176799F30DF6。
- 線 C 的 F12 g101 交接已核對清冊雜湊。實機首輪在寫入／讀回收到 SDK FaultException，精確清理完成，未連銀行。已新增分階段及 SDK 錯誤碼，待 D365 鎖釋放後定位。 首輪 SHA-256 981C7E97CBC7EA9C3513D04221D17FBBE64B1BD337A7E0C1C8C10B5D02EAF2E1。
- G1-5 獨立候選 1fd28be2c 的 Release 全方案 32 組 12,712 項離線通過。已同步新基底成 c4aa45a5e，定向 Web 54 項、Core 雙目標各 21 項重跑通過。 前一候選測試 SHA-256 063CDE4A7CD092D7184D8ED35E0C44E7F5C4FB39A11AE86469562A179F3F939D。
- 外部雙模型審查因供應商額度不足未完成。高風險安全審查與最終驗收待補。

## 2026-12-05 10:04 Asia/Taipei (UTC+08:00)｜付款診斷隔離與管理員邀請候選

- G1-3 確認原單前不保存供應商診斷，疑似卡號、憑據或付款網址不寫入。新增五個合成案例，修正前四項失敗，修正後 Web 定向 91 項通過。付款意圖 goodshepherd20 實機案例已可選取，待線 C 的 F12 專用教會，再持鎖執行。 修正後 SHA-256 5F1AEECF73C132CF7D5323928DB59D9E13418933B5729A6AC68B4F6263E4AC43。
- G1-5 獨立候選 f5edc6971 Web 53 項、Core 兩目標各 21 項離線通過，含 01A 六項具名驗收。正式 Channel、管理中心、持久發碼與兌換、F8 種子、CR-A-007 及實機待補。
- 外部雙模型審查因供應商額度不足未完成。高風險外部安全審查及最終驗收待補。

## 2026-12-05 09:50 Asia/Taipei (UTC+08:00)｜G1-3 付款持久層與沙箱讀回

- G1-3 付款意圖轉接器以合成 SDK 驗證兩種替代鍵、先保留原單、只按原列版本更新、錯產品及錯組織拒絕，原單查詢逾時仍標記 UTC 嘗試，取消只接受相符查單。Web 定向 86 項、Core net10.0／net48 各 63 項通過。未接入 Host 真實付款，未寫 D365 付款資料。
- C-043 已對 JesusTest 的既有延後原單發出一次唯讀 §8.4 查詢。HTTP 200，已驗簽並核對商店、原單、信用卡與金額，銀行狀態 1C400。交易列缺 CurrencyID、Currency、CurrencyCode，依 C-043 產品判定仍為結果未知，禁止重建或提示重付。待 GS2-A-G1-3-C043-CURRENCY-002 取得權威幣別依據。未建單、未扣款、未入帳。
- 第一次 Host 重跑 11 項失敗，因嚴格替身仍接受無查詢標記的舊證據。已分別檢查建單、查單逾時及查單成功的儲存輸入，改為先斷言 HTTP 狀態，重跑同批 86 項通過。外部雙模型審查因供應商額度不足未完成，高風險外部安全審查及最終驗收待補。

## 2026-12-05 09:30 Asia/Taipei (UTC+08:00)｜G1-1 送件實機與 G1-2 本地審查

- G1-1 的 goodshepherd20 實機送件通過。兩人並行只建立一筆，另一人只取得末四碼且無法讀回案件。已核對同意時間、已發布欄位、兩個 Active 鍵及兩次直接拒重，測試申請清理至零，測試鎖已釋放。T00 與 A0 仍待 U1 及測試站部署。
- 線 C 第二批發布讀回已核對。CR-A-004 保留案件 Lookup，單欄鍵 Active；CR-A-006 的同意及最終核驗時間欄均已發布。CR-A-005 結構與兩鍵已讀回，付款資料實機寫入待 C-013 守門。
- G1-2 整合候選 77356dce3 的 32 組 Release 離線測試共 12,455 項通過。外部雙模型審查因供應商額度不足未完成。高風險外部安全審查與最終驗收待補。

## 2026-12-04 13:00 Asia/Taipei (UTC+08:00)｜目前狀態

外部雙模型審查因供應商額度不足未完成。依使用者指示，外部分析與審查目前暫停，待額度恢復或另行通知後依原提示補做。前次只有 Claude 產出，最近一次兩個後端均無可用輸出。

- 高風險 F9 平台授權的外部安全審查仍待補。現有草稿的 F9 決定尚未要求 F8 Tenant 範圍，建卡版本與一次性憑證也尚待綁定。同步核對 F9 已決定但案件 CAS 未完成時的恢復，並在共用檔合併前驗證平台與教會隔離。
- G1-1 在本機通過申請人 A/B 隔離與重送驗證。仍等線 C G1-0b 結構讀回。線 C 06:56 已通知清理，線 A 再次確認整合工作樹乾淨。G1-2 核驗寫入和建卡版本綁定兩項裁定仍待回覆。

### 本地檢查

- 2026-12-04 13:13 Asia/Taipei (UTC+08:00)｜Core.Tests Release 在 net48、net10.0 各通過 448 項，Web.Tests 484 項，Approvals.Tests 68 項。另跑 Web 21 項隔離、角色、資料存取及 Host 排空案例，與 Approvals 46 項租約及狀態案例，均通過。
- 2026-12-04 13:13 Asia/Taipei (UTC+08:00)｜申請頁新增未登入與初始化失敗兩項資源清理測試，先重現頁面範圍未釋放，再確認修正後兩條路徑均中止在途請求、移除監聽器並重置表單。LIFF JavaScript 全套 136/136，進度頁既有守門 28/28。
- 2026-12-04 13:13 Asia/Taipei (UTC+08:00)｜全方案 Release 建置成功。一般測試第一輪有電子發票 60 項、排程 1 項失敗，後段有 CLR 子程序中止。線 A 核心本地檢查與方案一般測試的結果分開記錄。
- 2026-12-04 13:19 Asia/Taipei (UTC+08:00)｜依同一方案篩選逐組件重跑，前一輪失敗的排程案例通過。電子發票兩個測試專案仍各有 54 項與 6 項因缺少 `EINVOICE_TEST_DB` 核定本機測試資料庫設定而失敗，整體測試結束碼為 1。線 A Web.Tests 在申請頁清理修正後重建並重跑 Release，484/484 通過。檔案說明檢查 2,545 份零失敗，進度資料語法、兩份頁面引用與報告路徑均經本機程式檢查。

## 2026-12-04 14:24 Asia/Taipei (UTC+08:00)｜G1-2 本地閘門

- Core 核驗服務與並行測試已實作，ReviewServiceTests net10.0／net48 專項各 19 項通過；代理報告 Core.Tests 全套雙目標各 454 項通過，並行不同核驗項目測試另重複 20 次全通過。
- F9 typed-dispatch 擴充與 Approval.Tests 70/70、Web 核驗卡 parser 13/13、D365 review store 10/10、Web.Tests 全套 496/496 通過；檔案說明 2,547 份零失敗、`git diff --check` 通過。
- 外部雙模型審查因供應商額度不足未完成。沒有將未完成的外部安全審查標記為通過。
- G1-2 尚未完成，F9 processor／DI 與 F5 平台案件、營運名單或案件申請人收件人權威驗證尚未接妥；尚未有適用的整合閘門，因此沒有合併或交付驗收結論。G1-1、G1-2 待線 C G1-0b 結構讀回後再合併。

- 2026-12-04 15:07 Asia/Taipei (UTC+08:00)｜C-027 一般審核事件解析專項 22 項通過。核驗按鈕的權威事件識別待 GS2-A-G1-2-TYPED-DISPATCH-002 裁定。
- 2026-12-04 15:36 Asia/Taipei (UTC+08:00)｜以命令程序內的 `EINVOICE_TEST_DB=EInvoice_LaneA_Test` 跑原定全方案 Release 篩選。32 個測試回合共通過 12,034 項，含兩個電子發票測試專案，結束碼 0。此結果對應平台 F5 名單檢查新增前的工作樹。證據 SHA-256 為 `D88C26E51E0F0E5A05DC33A65B0A3DBFFDCA31FEBE9A535C5EB44C0E756F0537`。
- 2026-12-04 15:39 Asia/Taipei (UTC+08:00)｜平台審核範圍、C-027 版本解析與 F5 平台收件資格專項 33 項通過。Web Host、F5 單一出口與 F9 分派接線仍待完成。外部安全審查待補。

## 2026-12-04 16:25 Asia/Taipei (UTC+08:00)｜C-029 與 C-030 本地驗證

- 核驗簽章、已驗事件分派、版本與即時角色檢查、同事件重送、設定與取消以及資源釋放已通過。F5 發卡與 F9 最終決定接線待補。
- 付款意圖及原單查詢通過 Host-local fake。程序診斷只允許單一 Host 同時啟動。測試以兩個依序啟停的真實 Host 驗證 DI 隔離與動態埠釋放，Core 測試同教會並行提交只建立一次。Web Release 513 項、Core Release 雙目標各 473 項通過。
- 外部雙模型審查因供應商額度不足未完成。平台審核授權及付款結果高風險變更的外部安全審查待補。
- 確認 CR-A-004、CR-A-005 各自列於線 C 第二批。等線 C 正式發出 goodshepherd20 交接後優先接 G1-1。CR-A-005 讀回後再接永豐沙箱。
- 2026-12-04 16:44 Asia/Taipei (UTC+08:00)｜C-029 補驗真實 HTTP Webhook、簽章、有界 queue 與 Host-local 去重。C-030 補驗無法解析的回覆仍查原單，以及兩教會付款並行。Web Release 513 項、Core Release 雙目標各 474 項。CR-A-006 的申請同意時間及最終審核時間已送線 C 確認。

## 2026-12-04 16:55 Asia/Taipei (UTC+08:00)｜G1-1 實機驗收準備

- 2026-12-04 16:55 Asia/Taipei (UTC+08:00)｜G1-1 新增 D365 實機送件／雙鍵／清理案例。一般 Web Release 516 項通過，含實機清理合成驗證 3 項。明確 `LiveGS2` 可選到該案例。外部雙模型審查因供應商額度不足未完成。驗收等待線 C 交接與 CR-A-006 讀回。

- 2026-12-04 17:03 Asia/Taipei (UTC+08:00)｜T00／T01 探測專項 17 項及一般 Web Release 518 項通過。明確 `LiveGS2` 篩選列出兩個 G1-1 實機案例。T00 仍等 U1、測試站部署與資源鎖。

## 2026-12-04 17:36 Asia/Taipei (UTC+08:00)｜G1-2 平台推播資格

- 平台推播名單新增有效測試帳戶的即時驗證。停用、取消測試旗標、回傳其他帳戶三例先重現放行，修正後均在案件與名單查詢前拒絕。依 02 §4 完整排除實機類別，Web Release 通過 535 項。
- 初次篩選只排除 `LiveGS2`，另選入六項共通層實機檢查，其中五項失敗。T01 寫入入口要求線 B 的 F2 專用鎖，線 A 未取得或建立該鎖，T01 證據目錄無本輪新紀錄。初次輸出未列入離線或實機驗收證據。
- 外部雙模型審查因供應商額度不足未完成。F5 出口及 F9 最終決定尚待接線，外部安全審查與實機驗收待補。

## 2026-12-04 17:43 Asia/Taipei (UTC+08:00)｜G1-3 付款讀回隔離

- 付款提交與查詢後各注入錯教會、錯訂單與錯狀態的讀回，六項案例先重現錯誤採信，修正後均拒絕且查詢僅使用原單。Core Release 雙目標各通過 480 項，Web Release 一般測試 535 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 17:51 Asia/Taipei (UTC+08:00)｜F3 名額申請合成 SDK 專項通過 5 項，覆蓋唯一鍵競爭、租借釋放、重播、跨教會隔離及池滿。Web Release 一般測試 540 項通過，付款成功回呼及兩間教會實機讀回仍待補。
- 2026-12-04 17:58 Asia/Taipei (UTC+08:00)｜付款成功回呼的 Core 邊界通過五項證據與重送測試。隔離 Host 驗證外部於本主機的訂單無法採信，並確認埠與暫存根清理。Core Release 雙目標各 485 項、Web 540 項通過。F10 HTTP 入口尚待接線，外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 18:17 Asia/Taipei (UTC+08:00)｜全方案 Release 在 `c7b1295c4` 完成 32 個離線測試回合，共 12,109 通過、0 失敗。G1-1 兩項實機案例仍可單獨選取，待線 C 正式交接。線 A 無殘留測試程序及合成電子發票資料庫。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 18:31 Asia/Taipei (UTC+08:00)｜G1-3 啟用資格的 Kestrel 測試覆蓋匿名、教會 audience、不同申請人、未核准及本人完整核准。Web Release 541 項通過。外部雙模型審查因供應商額度不足未完成，付款寫入接線與最終安全驗收待補。
- 2026-12-04 18:43 Asia/Taipei (UTC+08:00)｜`497eef49b` 的核驗 Webhook、啟用資格、原單回呼及名額轉接專項重複 8 輪，每輪 8 項全通過。測試使用本機替身，包含 Kestrel 停止後的埠與暫存目錄清理。證據 `497eef49-web-isolation-repeat.log` 的 SHA-256 為 `7F018196B46A5B722BA0F875AA12481F2447AD7AA4A37351B24F774754CF54C7`。
- 2026-12-04 18:52 Asia/Taipei (UTC+08:00)｜付款方式改選與原報價查詢通過本機驗證。Core Release 雙目標各 489 項，Web Release 545 項通過。外部雙模型審查因供應商額度不足未完成，永豐沙箱仍待 CR-A-005 讀回。
- 2026-12-04 18:59 Asia/Taipei (UTC+08:00)｜G1-2 合成案件在預檢後取消核驗，舊快照拒絕核准且配發為零。補齊同版後再試只寫一次核准及配發。Core Release 雙目標各通過 490 項，外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 19:09 Asia/Taipei (UTC+08:00)｜G1-2 產品端 F9 預檢及最終決定映射新增 11 項合成案例。核准後配發中斷的重試只保存一次審核。Web Release 離線 556 項通過。共用 F9 與實機驗證待接，外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 19:15 Asia/Taipei (UTC+08:00)｜已核對 C-029、C-030、C-032、C-033、C-035 並更新協作單、CR-A-004、CR-A-005。實機只限 goodshepherd20。Lookup 鍵、付款方式欄位與 G1-1 申請結構仍待線 C 交接及讀回。C-033 收錄於 G2-5 待辦。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 19:40 Asia/Taipei (UTC+08:00)｜G1-1 獨立候選 `259d068a` 的 Web 481 項、Core 兩目標各 435 項、LIFF 136 項通過。C-035 的兩種方式重建服務及回呼重送案例已驗，線 A Core 兩目標各 492 項通過。SQL 嚴重性 25／2905 阻擋正式讀回交接，實機及外部安全審查待補。
- 2026-12-04 19:52 Asia/Taipei (UTC+08:00)｜C-032 教會帳戶唯讀查找以正式案件 EntityReference 組成既有 Lookup 的替代鍵。六項合成 SDK 案例覆蓋鍵形狀、跨案件／產品讀回拒絕及租約歸還。Web Release 離線 562 項通過。帳戶寫入和 F9 接線待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 20:01 Asia/Taipei (UTC+08:00)｜線 C 19:57 唯讀交接已核對 SHA-256 及原 metadata 匯出。G1-1 兩個申請鍵 Active，缺 CR-A-006 的 `new_consenton`。寫入仍暫停。候選 `259d068a` 全方案建置 0 錯誤、重跑本機離線與 LocalDB 共 11,943 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 20:11 Asia/Taipei (UTC+08:00)｜G1-3 成功回呼交付已保存的原意圖，未確認或不符關聯時回空。兩種 C-035 恢復案例在修正前失敗，修正後均通過。並行回呼交付同一成功版本，兩個隔離 Kestrel Host 保持各自訂單、付款方式與停機資源基線。Core Release 雙目標各 492 項、Web Release 562 項離線通過。F10 HTTP、名額配發與生命週期待接。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 20:18 Asia/Taipei (UTC+08:00)｜G1-3 已確認付款的內部回呼可用原意圖主鍵接 F3。合成測試涵蓋拒絕未驗回呼、重送、寫入後遺失回應、錯意圖讀回與租約淘汰。Core Release 兩目標各 494 項、Web Release 563 項通過。F10 HTTP、生命週期及實機未驗。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 20:25 Asia/Taipei (UTC+08:00)｜G1-3 回呼至生命週期資料層的合成驗收涵蓋試用、直接付款、池滿、等待名額轉入與歸屬衝突。回呼重送沿用原意圖事件。Core Release 兩目標各 494 項、Web Release 離線 566 項通過。D365 原子寫入及 F10 HTTP 尚待接線驗證，外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 20:31 Asia/Taipei (UTC+08:00)｜G1-3 試用回呼串接 F4 單次排程，以合成 SDK 讀回權威期限及試用名額，SDK 租約於排程前歸還。重送及處理器重建沿用原期限和同教會工作鍵。Web Release 離線 571 項通過。期限原子寫入及實機讀回待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 20:38 Asia/Taipei (UTC+08:00)｜G1-3 已確認啟用才依最新名額與 Channel 提交宮格操作，使用線 B 離線替身驗證重送作業 ID，並驗證異教會、異 Channel 和已釋放名額均被拒。Web Release 離線 574 項通過。線 B 實際宮格服務與實機待補。外部雙模型審查因供應商額度不足未完成。

## G1-0a 歷史審查

Updated: 2026-12-03 22:55 Asia/Taipei (UTC+08:00)

## External Review Status

- The successful Claude-only reviewer output reported no Critical findings and verified the 421-test Web suite and 122 Node tests at that revision.
- Review warnings about dead AddLaneA repeat protection, missing route-verb coverage, route literal discovery, test-host failure cleanup, and untested lane JSON parsing were fixed and rerun.
- The review also identified that broad lane `CanHandle` implementations could intercept F9 approval postbacks. The dispatcher now reserves `ap=` in startup prefix validation and routes matching postbacks directly to the native F9 fallback. Tests cover both reserved-prefix rejection and broad-handler bypass, and the configured Program test resolves the scoped `ApprovalPostbackHandler` wrapper.
- Equal-priority overlap that depends on runtime `CanHandle` remains a fail-closed execution-time check. The exception propagates to the existing Webhook queue error owner. The startup validator cannot determine arbitrary handler runtime predicates without executing business code.
- The configuration loader only fills keys with no existing effective value. `IConfigurationManager` assignment broadcasts defaults through current providers, so a source comment records this behavior. Only non-secret lane defaults are loaded.

## Final Dual-Model Attempt

The final `Start-CcgDualModelRun.ps1` invocation did not complete either backend. Gemini returned 403／503. Claude reported the monthly spend limit. `dualModelComplete=false`; this is not a successful dual-model review. No model output was available for the final F9 changes.

## Local Verification

- `dotnet test SpeechMessageProducts.GoodShepherd2.Web.Tests -c Release`: 428 passed, 0 failed.
- `node --test SpeechMessageProducts.GoodShepherd2.Web.Tests/js/*.test.cjs`: 122 passed, 0 failed.
- `dotnet build SpeechMessageProducts.GoodShepherd2.Web -c Release`: 0 warnings, 0 errors.
- `dotnet build SpeechMessageProducts.GoodShepherd.Core -c Release -f net462` and `-f net10.0`: both passed with 0 warnings and 0 errors.
- Core.Tests: 413 passed for `net48` and 413 passed for `net10.0`.
- Dynamics.Plugins.Tests: 621 passed for `net48`.
- `python tools/RepoQuality/check_file_documentation.py`: 2,506 checked, 0 failures.
- LiveGS2 deployment and `/health/ready` remain pending integration-branch merge.

## 2026-12-04 22:33 Asia/Taipei (UTC+08:00)｜G1-1 實機清理護欄

- 候選 `9ab9a8cf3` 以本次驗收讀回的 RowVersion 條件刪除，缺版本先拒絕整批，逾時或版本競爭不續刪。候選清理及前置 9 項與線 A Web Release 離線 596 項通過。線 C 維持停寫，測試組織尚待 CR-A-006 發布讀回。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 22:43 Asia/Taipei (UTC+08:00)｜G1-1 候選全方案執行後補設電子發票 LocalDB 名稱，補跑兩個發票專案 118 項及 99 項通過。同一候選的兩次執行合併檢視共 11,945 項通過。單次全方案守門列為合併前待驗。
- 2026-12-04 22:54 Asia/Taipei (UTC+08:00)｜`9ab9a8cf3` 單次全方案 11,945 項通過。新候選 `bec8100bf` 在寫前拒絕未啟用或缺 Optimistic Concurrency 的發布 metadata。兩種故障先重現，修正後線 A 前置及清理 11 項，候選 Web 485 項與線 A Web 598 項離線通過。線 C 的唯讀匯出顯示該表目前已啟用，實機送件仍待 `new_consenton` 發布讀回及停寫解除。外部雙模型審查因供應商額度不足未完成。

## G1-3 共用付款後流程

- 2026-12-04 20:46 Asia/Taipei (UTC+08:00)｜G1-3 共用 F10 掛勾離線驗證，查找後換教會在 CAS 前拒絕，正常重送保留原付款身分並接續同一 F3 申請。Core 雙目標各 494 項、Web 576 項通過。HTTP 路由待裁定，外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 20:55 Asia/Taipei (UTC+08:00)｜啟用選項以 Host 快照提供，沿用已核准申請人驗證。真實 Kestrel 覆蓋匿名、非本人、設定金額、未設定金額及分以下金額。Web Release 離線 579 項通過，付款提交及外部安全審查待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 21:04 Asia/Taipei (UTC+08:00)｜G1-3 報價解析在捨入前拒絕分以下非零尾數。原缺陷測試先失敗，修正後 Web Release 離線 583 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 21:19 Asia/Taipei (UTC+08:00)｜G1-3 啟用方案頁經固定 SpeechMessage LIFF 查詢。離頁清除報價的測試先失敗，修正後確認釋放請求、監聽及計時器。Web Release 584 項、前端 141 項離線通過。LINE 手機及付款提交待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 21:26 Asia/Taipei (UTC+08:00)｜G1-3 付款提交重新核身、依案件 Lookup 驗證教會並使用 Host 定價。兩種付款方式均驗證逾時及改選後仍查原單，回應只交付有限狀態。Kestrel 驗證 SDK 租約與主機動態埠均釋放，匿名清單守門與 Web Release 586 項離線通過。銀行付款頁、查單成功後的啟用接續與實機待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 21:32 Asia/Taipei (UTC+08:00)｜兩種付款方式的 Kestrel 查單成功案例在修正前皆缺少 F3 名額申請。修正後，查單及回呼接續同一已保存意圖，改選與重送各只保留一筆 F3 申請。未知案例零配發，租約與動態埠已釋放。Web Release 588 項、Core Release 雙目標各 494 項離線通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 21:40 Asia/Taipei (UTC+08:00)｜銀行付款頁交付維持當次請求範圍。Kestrel 已檢查固定 HTTPS 來源、證據關聯、付款頁不進持久層及重送只查原單，Web Release 離線 594 項通過。實機與高風險安全審查待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 21:44 Asia/Taipei (UTC+08:00)｜啟用頁提交及 HTTPS 付款頁導向已接線。Node 合成測試證明快速點擊只發一次、未知狀態停用兩個選項、離頁後不跳轉且監聽與計時器歸零。前端 144 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 21:52 Asia/Taipei (UTC+08:00)｜重開頁面時唯讀本人教會的付款意圖，已提交者只顯示付款狀態。Kestrel 驗證跨申請人拒絕、零額外銀行呼叫及 SDK 租約釋放。Web 594 項、Core 雙目標各 494 項通過。3a 路徑與實機仍待驗。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 21:58 Asia/Taipei (UTC+08:00)｜手動查原單端點與前端按鈕已驗證。查無意圖時零建單，未知時僅查同一筆，確認後沿原意圖接續名額。Web Release 594 項、Core 雙目標各 495 項、前端 146 項與進度頁 28 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 22:10 Asia/Taipei (UTC+08:00)｜G1-2 首次核准須比對實際保存的審核人與 UTC 時間才配發帳戶。兩種不符均先重現，修正後 Core 雙目標各 497 項與 Web 594 項離線通過。平台 F9 最終決定須經產品預檢及冪等分派，既有教會 fallback 不能消耗平台案件。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 22:24 Asia/Taipei (UTC+08:00)｜G1-2 已驗 LINE 核驗後即時回覆。真實 Kestrel 搭配合成 LINE 傳輸，確認同一事件的回覆 token、更新後的簽章按鈕、拒絕時零回覆及主機排空。首次廣泛測試的自訂篩選漏排 Live3P 類別，誤啟動既有測試站案例，T01 Webhook 設定案例失敗。改用 02 §4 原樣篩選，Web Release 594 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 23:04 Asia/Taipei (UTC+08:00)｜G1-3 池滿只表示付款已確認而名額待配發。Kestrel 驗證兩種付款方式皆沿用原意圖及同一張名額單，跨申請人仍拒絕，Node 驗證無再次付款入口。Web Release 離線 598 項、前端 147 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 23:20 Asia/Taipei (UTC+08:00)｜G1-2 只允許相符的原核准決定接續配發。已獲授權但非原審核人，以及同案不同決定內容均驗證回已處理且零配發。Core 雙目標各 499 項、Web 離線 598 項通過。共用 F9 原決定重播及外部安全審查待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 23:33 Asia/Taipei (UTC+08:00)｜G1-5 Core 新增 9 項離線案例，拒絕空教會、跨範圍或錯配讀回，並核對同一正式兌換重播同一宮格作業。Core 雙目標各 508 項通過。CR-A-007 已提交線 C 唯讀評估。實際 Contact 與 F8 角色交易、線 B 目的分派及手機待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 23:39 Asia/Taipei (UTC+08:00)｜重驗 G1-1 的 Release 離線證據與線 C 的 READBACK-003 回執雜湊均相符。已將離線 11,947 項及尚缺 `new_consenton` 的交接記入候選報告 `e1ccdab84`。寫入仍受 GS2-C-PHASE9-ENV-001 限制。外部雙模型審查因供應商額度不足未完成。
- 2026-12-04 23:50 Asia/Taipei (UTC+08:00)｜G1-1 獨立候選 Onboarding 28 項重跑通過。G1-2 先重現舊核驗覆寫其後的取消，再以 C-029 簽章綁定單項版次，驗證重建服務後只能保留目前核驗狀態。兩目標 Core 各 509 項及 Web 離線 598 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 00:20 Asia/Taipei (UTC+08:00)｜G1-1 候選 `a76e0310d` 已同步 G1-0b 合併版 `85ebdedad`。實機案例新增兩筆並行送件、只成立一筆、另一筆只回末四碼、勝出列讀回及原關聯重送。兩筆操作均結束才以原資料列版本條件清理。全方案 Release 建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,081 項通過，文件 2,566 檔、編碼 40 檔通過。實機並行及零殘留須等停寫解除與 `new_consenton` 發布讀回。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 00:28 Asia/Taipei (UTC+08:00)｜G1-1 以合成 SDK 讓兩筆送件都先讀到空清單，確認資料庫替身只允許一筆寫入；另模擬提交後回覆遺失，保留原逾時並以版本條件清理。兩種結果均零殘留、全部租約歸還。並行啟動兩工作樹 Web 全套時，既有 LIFF fixture 競用本機 5000 埠。逐一重跑後，候選 487 項、線 A 600 項均通過。實機待解除停寫與同意時間欄位發布讀回。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 00:41 Asia/Taipei (UTC+08:00)｜候選 `64e29f593` 的 Release 全方案建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,083 項通過。包含本次新增的合成並行送件與回覆遺失清理測試。 外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 00:46 Asia/Taipei (UTC+08:00)｜合成金流重現查單與成功回呼競爭時，查單回報未知。修正後，條件寫入遇到衝突即用原商戶訂單讀回，完整比對意圖主鍵、教會、金額、幣別、付款方式與資料列版本。已保存的成功可沿同一意圖接續啟用，沒有額外建立付款或改寫終態。查單回報未知與取消兩種案例均通過。Core Release 雙目標各 511 項、Web Release 離線 600 項通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 00:55 Asia/Taipei (UTC+08:00)｜合成金流重現首次建立在途時，重送查原單先更新版本，首次請求因此丟失付款頁或已保存終態。修正後首次請求只讀回同一筆較新意圖，已保存成功或取消優先，仍未知時才交付當次已驗付款頁。三個案例均確認重送只查原單、建立只執行一次，付款頁只回首次請求。Core Release 雙目標各 514 項、Web 600 項離線通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 01:00 Asia/Taipei (UTC+08:00)｜G1-1 候選 `2494212c3`（基線 `f4003feab`）Release 建置 0 錯誤、68 則警告，依 02 §4 排除實機後 32 回合共 12,142 項通過。建置紀錄 `2494212c3-build-20261205-005144.log` SHA-256 `410E43CF4C57C548B70E0F64BA484513AFB47BE571DCC54C9C7B5D2F4F9EFDCC`，測試紀錄 `2494212c3-offline-20261205-005144.log` SHA-256 `9836ECAC533BA4441D5D04453B3B86B16521DF2DEF3B03C0CEDFDDDD3927FC76`。 外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 01:07 Asia/Taipei (UTC+08:00)｜G1-3 補強生命週期入口。試用與正式啟用在缺少 F3 名額時一律在資料層前拒絕，正常待配發與已附名額的重送仍沿原流程。六個合成案例涵蓋缺值與全零名額，Core Release 雙目標各 520 項、Web 600 項離線通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 01:23 Asia/Taipei (UTC+08:00)｜G1-2 合成 SDK 驗證收件人查詢租約先歸還再查 F8，逾時淘汰租約，歸還時取消保留原 token 且 F8 零呼叫。取消案例先失敗，修正後 Web 定向 10 項通過。平台 F5 出口接線、發送讀回與外部安全審查待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 01:25 Asia/Taipei (UTC+08:00)｜線 A Web Release 602 項離線通過。G1-1 候選 `9ef9b9161` 首輪全方案離線 32 回合、12,195 項通過。相同候選第二輪全跑的匯出鎖定案例失敗，單獨複驗 3 項通過，已通知線 C（GS2-A-G1-1-EXPORT-PUBLICATION-001）。G1-1 仍須待停寫解除、`new_consenton` 發布讀回及最終基線驗證。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 01:29 Asia/Taipei (UTC+08:00)｜第二輪全方案最終結果為 12,194 項通過、1 項失敗。進度頁既有 28 項測試通過，另以本地 Node 執行總覽與線 A 兩頁的渲染腳本，均產生新紀錄且無紅色警告。瀏覽器政策封鎖本機檔案，目視檢查待補。
- 2026-12-05 01:39 Asia/Taipei (UTC+08:00)｜G1-1 以兩個合成申請人重跑真實送件服務及 SDK 轉接。確認落敗者只取得末四碼、以勝出關聯也查無案件。交叉配對拒絕全部刪除，正常與回覆遺失均版本條件清理歸零。Web Release 603 項離線通過。以既有匯出核對樂觀並行及兩個 Active 鍵，實機仍待停寫解除及 `new_consenton` 發布讀回。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 01:44 Asia/Taipei (UTC+08:00)｜G1-1 候選 `94f6b7f5f` 的 Release 全方案守門 32 組、12,196 項離線通過。文件 2,593 檔與編碼 40 檔通過，兩項實機案例可探索。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 01:54 Asia/Taipei (UTC+08:00)｜G1-2 增加駁回提交讀回與原決定續作確認。兩項合成故障先失敗，修正後通過。G1-1 修正併發測試固定假定特定勝出序號，加入雙建單及真實勝出案件比對。Core Release 雙目標各 525 項及 Web 603 項離線通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 02:10 Asia/Taipei (UTC+08:00)｜G1-1 候選 `f8198abf9` 首跑有 6 項在本機 LocalDB 啟動或連線時失敗。確認 LocalDB 已可接受連線後，同一候選全方案複驗 32 組共 12,196 項通過，文件與編碼檢查通過。實機送件仍待停寫解除及 `new_consenton` 發布讀回。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 02:18 Asia/Taipei (UTC+08:00)｜G1-2 駁回續作以當案已保存申請人及固定發送鍵通知，確認合成 F5 接受且資料列未改變後才指派 A0。Web Release 606 項離線通過。正式 F5 轉接、F9 分派及測試 Channel 待補。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 02:24 Asia/Taipei (UTC+08:00)｜G1-2 離線驗證初次發卡的營運名單只包含固定測試平台、通過即時 F8 的收件人。跨教會、重複或不完整候選停止整批。Web Release 613 項離線通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 02:31 Asia/Taipei (UTC+08:00)｜G1-2 初次審核 Flex 已驗同案三個簽章核驗動作與 F9 核准／駁回動作，真 F9 以合成 SDK 驗單次建單及租約歸還。Web Release 614 項離線通過。外部雙模型審查因供應商額度不足未完成。
- 2026-12-05 02:46 Asia/Taipei (UTC+08:00)｜G1-1 以 `6eaa4edb13383588e9e68341540e5db0e09038b4` 快轉並核對遠端 SHA，新提交為報告與進度。沿用 `f8198abf9` 全方案 12,196 項離線證據，狀態為進行中，實機待解除停寫、CR-A-006 欄位讀回、U1 與部署。
- 2026-12-05 02:46 Asia/Taipei (UTC+08:00)｜G1-2 無效 T00 設定注入先重現三個漏擋案例。修正後 F9 三處平台入口及 F5 平台收件人驗證均在取得資料前拒絕。Web Release 離線 618 項及四個 C# 檔位元組檢查通過。外部雙模型審查因供應商額度不足未完成。

## G1-2 首次決定讀回

- 2026-12-05 02:55 Asia/Taipei (UTC+08:00)｜四項故障注入先重現讀回清單或核驗稽核不符仍接受。修正後異常讀回不配發帳戶或確認駁回。Core 雙目標各 531 項、Web 618 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 03:10 Asia/Taipei (UTC+08:00)｜G1-2 獨立候選 `e95dc6df8` 基於已合併的 G1-1。全方案建置 0 錯誤，32 組共 12,354 項離線通過。平台 F9 最終分派與正式 F5 仍待接線。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 03:23 Asia/Taipei (UTC+08:00)｜G1-2 的 F9 最終決定分派先預檢後提交，以權威 F9 理由駁回並只讓原決定續作。Approval 71 項與候選 Web 570 項離線通過。Host Webhook、F5 與帳戶配發仍待接線；外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 03:37 Asia/Taipei (UTC+08:00)｜固定 T00 平台分流與 Program 註冊以合成 F5／產品依賴驗證，線 A Web 631 項、候選 Web 582 項、Approval 71 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 03:51 Asia/Taipei (UTC+08:00)｜F5 平台分流以合成 SDK、HTTP 驗證權威收件人、同鍵不重送及資源歸零。線 A Web 637 項、候選 Web 588 項、LINE 雙目標 209 與 134 項、F8 253 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 04:01 Asia/Taipei (UTC+08:00)｜首張簽核卡定向 10 項、線 A Web Release 641 項、獨立候選 `b7db5a6d5` Web Release 592 項離線通過。合成測試核對同一案件資料列版本變更時零發送、空名單零建卡，以及非營運申請人零 HTTP 且資源歸零。送件後自動觸發仍待 F9 建卡中斷續送裁定。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 04:14 Asia/Taipei (UTC+08:00)｜C-032 帳戶查找的合成 SDK 測試先重現次要清理故障覆蓋原始逾時及取消。修正後保留原失敗、各嘗試一次標記及歸還，只有清理故障時拒絕發布結果。定向 9 項、線 A Web 644 項、獨立候選 `34dd78ce4` Web 595 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 04:21 Asia/Taipei (UTC+08:00)｜G1-3 `ef703a6ce`。兩種付款方式均驗證歷史 F3 名額失效時不進入生命週期轉換，轉換後查到異動也不排程或建宮格。已確認付款重送不重新建單，租約全數歸還。定向 45 項、線 A Web Release 648 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 04:28 Asia/Taipei (UTC+08:00)｜G1-2 以真實 Program 與合成配發驗證固定 T00 的產品審核處理器註冊。缺 F3 或配發時維持停用。隊列保有原教會 F9 路徑，事件 scope 各自解析。定向 23 項、線 A Web 651 項、候選 `490ee6362` Web 598 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 04:33 Asia/Taipei (UTC+08:00)｜G1-2 駁回通知的 F5 收件範圍限當案申請人。已通過 F8 的其他營運者零傳送，原發送鍵沿用，租約及傳輸資源歸零。定向 47 項、線 A Web 653 項、候選 `3909a68a6` Web 600 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 04:41 Asia/Taipei (UTC+08:00)｜線 B 的 G1-7 邀請介面已合併。原事件重送、跨教會及 Channel 拒絕、缺資料層停用已在 G1-5 真主機透過合成依賴驗證。Web 定向 43 項、Release 離線 656 項、Core 兩個目標框架各 13 項通過。CR-A-007、正式邀請分派與實機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 05:06 Asia/Taipei (UTC+08:00)｜G1-2 候選 `9fa7e1a6e` 同步線 B 的 G1-7 介面基底 `0e804f4b2`。全方案建置 0 錯誤、68 則警告。首輪填錯電子發票測試庫變數，修正後同一候選 32 組共 12,394 項通過。另驗文件 2,627 檔、編碼 47 檔與方案 65 個專案。最新整合基底仍待合併前複驗。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 05:13 Asia/Taipei (UTC+08:00)｜G1-5 `5abfc30d7`。首次邀請依已確認的 F3 請求主鍵發碼，通知未確認沿原邀請重試，異教會或異 Channel 不交付，空範圍零發碼。Core 雙目標定向各 20 項，離線各 542 項。F3 接續與真實 QR、T00 交付仍待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 05:23 Asia/Taipei (UTC+08:00)｜G1-5 `334466718`。以合成 SDK 及 QR 發布來源驗證首次管理員邀請。歸屬或案件改綁停止交付，F5 只送當案申請人，原作業鍵用於續辦。Web 定向 36 項、Release 離線 667 項通過。實際 QR 來源、F3 觸發及實機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 05:29 Asia/Taipei (UTC+08:00)｜G1-5 `a13d2b73d`。原配發事件重送以 F5 已接受的同案紀錄完成，零發碼與推播。未知、重複或範圍不符時停止，租約已歸還。定向 14 項、Web Release 離線 672 項通過，實機讀回仍待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 05:40 Asia/Taipei (UTC+08:00)｜G1-5 `3db2a0bc6` 將首次邀請接至付款確認、配發及宮格受理後。合成回呼逾時續辦沿用原付款意圖及名額，不重複建立。定向 22 項、Web Release 675 項離線通過。實際 QR 來源及測試環境交付待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 05:59 Asia/Taipei (UTC+08:00)｜獨立候選 `285bcd7f4` 已同步 G1-6 整合基底 `d9d7d0153`，12 筆提交逐一核對等價。全方案 Release 建置 0 錯誤、68 則警告。依 02 §4 的離線篩選，32 組共 12,406 項通過，零失敗及跳過。文件 2,636 檔、編碼 47 檔、方案 65 專案通過，整合版進度頁 28 項通過。`Application_D365_CreateReadbackCleanup` 已由 G1-1 實機篩選找到，僅探索，等停寫解除及 `new_consenton` 發布讀回。首次審核卡中斷續送、教會帳戶原子建立、3a 正式入口及外部安全審查待補。外部雙模型審查因供應商額度不足未完成。
- 證據 `g12-sync-20261205-054617-build.log` SHA-256 `4B9FFD7915324C19239F768941AA4B43C8B33085CFD70EA2C3D5AA90D14B5AEF`，`g12-sync-20261205-054617-test.log` SHA-256 `F35033930AD1D5FE646AD2CD0EEA8DBD5E91A08684A524B9ABEEE31DC75C1B0D`。

- 2026-12-05 06:08 Asia/Taipei (UTC+08:00)｜線 A `a9acaf18f`。同一原單的並行查詢以權威儲存的終態為準。若先更新的版本仍未知，較晚取得的已驗終態可用同一筆較新版本再做一次條件寫入。合成測試先重現五案回傳未知，修正後六個競爭情境皆通過，包括遲到的成功不能改寫已保存的取消。兩個查詢各只查原單一次，零新增付款。Core Release `net10.0`、`net48` 各 548 項，Web Release 675 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 06:13 Asia/Taipei (UTC+08:00)｜線 A `747e38c9d`。離線重現已驗成功回呼失去原資料列版本時，若並行查單只保存未知，回呼會留在未知。查單與回呼改用同一原單結果寫入規則。重驗同一意圖及較新版本後，只再做一次條件寫入。並行已保存取消時維持原終態。兩案均驗證回呼重送沿用同一付款方式與原單，且回呼側沒有建立或查單請求。Core Release `net10.0`、`net48` 各 550 項，Web Release 675 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 06:20 Asia/Taipei (UTC+08:00)｜獨立候選 `0691e4e34`、線 A `694ad2a13`。合成測試在最終決定首次條件寫入前插入同版核驗操作，原核准與駁回原會誤回舊版。修正後重驗 F8、原內容版次與目前清單，最多多做一次條件寫入。兩案只保存一次決定並保留最後核驗稽核；補件舊版、核驗不足及相反決定仍依既有規則處理。候選 Core 雙目標各 504 項、Web 600 項通過；線 A Core 雙目標各 552 項、Web 675 項通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 06:28 Asia/Taipei (UTC+08:00)｜獨立候選 `f295bd605`、線 A `15f27d932`。F5 平台案件的收件人讀取使用 Host 既有診斷。注入查詢逾時及兩次清理故障，確認先嘗試標記再歸還、保留原始逾時；注入呼叫端取消與歸還故障，保留原取消權杖。只有歸還失敗時也停止驗權。候選 Web 603 項、線 A Web 678 項離線通過。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 06:37 Asia/Taipei (UTC+08:00)｜獨立候選 `707abca46`、線 A `1707b31fe`。首張卡服務已接入主機組合。只有固定平台、組織及 T00，以及 F9 最終決定、核驗簽章與 F5 依賴可用時才註冊。使用主機的 F8 營運名單讀取及同一 F5 傳送出口；解析不建立審核單、不傳送卡片。七種合成主機組態通過，涵蓋缺 F3、缺配發與完整組合。同一 scope 重用服務，另一 scope 各自解析。候選 Web 603 項、線 A Web 678 項離線通過。送件後自動發卡仍待續送裁定，實機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 06:53 Asia/Taipei (UTC+08:00)｜線 A `0063abfa1`、候選 `3a53fd4e9`。真實 Kestrel、LINE HMAC 驗證、佇列與 F9 分派使用同一主機。合成 SDK 及產品儲存確認竄改憑證、核驗未完整及撤權都無寫入。已驗事件重送只保有一次 F9 決定、一次當案 CAS 及一次配發呼叫，停機後資源回到基線。定向 2 項、線 A Web 679 項、候選 Web 604 項離線通過。配發及推播使用合成依賴，實機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 07:07 Asia/Taipei (UTC+08:00)｜候選 `3a53fd4e9` 全方案 Release 建置通過。32 組離線測試 12,413 項通過、1 項失敗，失敗為未異動的 net48 SDK 釋放測試 `CompletedTask_DoesNotRetainBorrowedSdk`。單案三次及整組 1,324 項複驗通過，全方案守門仍待整批通過。先前 45 秒診斷門檻曾中止架構掃描，最新 Hosting 組 457 項均通過。候選整體說明 2,636 檔、異動 C# 編碼 46 檔、方案 65 專案通過。線 A 進度資料的自動檢查 28 項通過，瀏覽器頁首目視待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 07:16 Asia/Taipei (UTC+08:00)｜本地驗證發現 C-022、C-027 舊卡提示差異。真實主機的合成案件在預檢後補件，第二次權威版本查核拒絕，F9、案件及帳戶配發均零寫入。共用 F9 將這項差異回為一般禁止，因此已驗、仍具權限的營運者未收到舊卡提示。重現測試差異與原始紀錄存 G1-2 證據目錄，程式維持原版。依 02 §5.4 於能持鎖立即整合時修正，且須先重驗平台與營運權限才可回覆提示。兩個進度頁原始渲染程式已另以實際資料驗證最新紀錄、正常無紅色警告及缺資料時警告。瀏覽器目視待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 07:21 Asia/Taipei (UTC+08:00)｜候選 `3a53fd4e9` 使用原離線篩選與測試庫，限制為兩個 MSBuild 節點重跑。全方案 32 組共 12,414 項通過、零失敗及跳過。補件競爭的重現測試與修正仍須一併納入後續候選。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 07:30 Asia/Taipei (UTC+08:00)｜線 A `3793ada01`、候選 `67d200d53`。C-029 核驗 Contact 租約的次要清理錯誤不再遮蔽原始逾時或取消，歸還單獨失敗則無 F8 驗權或案件讀取。定向主機五項、線 A Web 682 項、候選 Web 607 項通過。全方案 12,414 項仍屬上一版 `3a53fd4e9`。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 07:40 Asia/Taipei (UTC+08:00)｜G1-3 `505795d08`。合成 SDK 先重現名額申請回應遺失及配發查詢逾時被清理錯誤遮蔽，修正後各保留原始例外。已提交的名額申請重送沿原三欄鍵查回，確認只建立一次。付款、名額及首次邀請定向 57 項、線 A Web 684 項通過，實機待 CR-A-005 讀回。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 07:56 Asia/Taipei (UTC+08:00)｜使用者解除 goodshepherd20 停寫，第二批 CR-A-004／005／006 等待線 C 讀回。C-040 至 C-047 的八列協助單均已處理，各工作包報告已登裁定。G1-1 測試 `c36ba03eb` 使用經組織網址固定的既有部署測試設定補足本機缺項，定向 20 項、Web 690 項通過。C-046 的 `b7e4f695c` 將兩案例動態埠放在記憶體組態之後，定向 75 項通過。尚未觸發實機。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 08:04 Asia/Taipei (UTC+08:00)｜C-046 線 A 與候選同時執行，各 75 項通過。未納入後續兩筆 G1-1 測試提交的 G1-2 候選 `67d200d53` 已通過全方案 Release 建置及離線 12,417 項。待線 C 完成第二批前置 SDK 連線及發布讀回後，先執行 G1-1 實機送件。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 08:42 Asia/Taipei (UTC+08:00)｜C-041 依案件 Lookup 原子建帳戶，重複只讀回，不更新。補齊 G1-2 獨立 Host 註冊後候選 d93dde9b7 Web 619 項通過。C-044 以固定 LIFF ID 提供 3a 與核准通知，本人互換案件提示均遭拒；切換與通知以原案件及版次接續。線 A Web 701 項、LIFF Node 80 項，獨立候選 8c6e9f8ab Web 624 項離線通過。C-040 首張卡續送與舊卡提示待完成。CR-A-004／006、F12 與 T00 實機待補。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 09:05 Asia/Taipei (UTC+08:00)｜C-040 以 Host 專用金鑰重建原 F9 憑證，先核對既有摘要、同案同版、待決及未到期，再沿原 F5 事件鍵續送。補件舊卡重驗目前 F8 授權，無權限不回覆。F9 77 項、線 A Web 702 項離線通過；新版整合候選 77356dce3 Release 建置通過，全方案測試中。C-039 整數新台幣 1 至 2,000,000 及固定 TWD 驗證已接 Core、報價和頁面。Core 雙目標各 63 項、Web 定向 25 項、頁面 11 項通過。線 C 09:00 通知重啟後 CRM WSDL 仍逾時，CR-A-004／005／006 尚未套用。CR-A-006 的 new_consenton 發布讀回後，先持鎖驗 G1-1 送件、雙鍵拒重及清理。G1-2 待 F12、T00 及 CR-A-004／006；G1-3 的 F3 續配接點與銀行回呼驗簽待協助單，C-043 原單查詢仍待。G1-5 待管理中心、F8 種子與 CR-A-007。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 09:19 Asia/Taipei (UTC+08:00)｜G1-2 候選 77356dce3 全方案離線 12,455 項、文件 2,643 檔及變更編碼 62 檔通過。C-043 依原商戶單號查詢，Payments 227 項離線通過，明示幣別依沙箱回應驗證。外部雙模型審查因供應商額度不足未完成。

- 2026-12-05 09:24 Asia/Taipei (UTC+08:00)｜G1-5 C-047 的 API 合成測試已驗即時撤權、跨教會拒絕、舊 Channel 操作拒絕及同作業重送。正式管理中心、F3 範圍、F8 種子、實際邀請與 CR-A-007 仍待。本機瀏覽器經 loopback 查驗總覽與線 A 頁，兩頁顯示最新版工作包及 12,455 項證據，無進度資料警告。HTTP 預覽不載入各線的 file: 即時資料，頁面顯示缺即時資料提示。外部雙模型審查因供應商額度不足未完成。
