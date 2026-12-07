# CX-033 A　GoodShepherd2Test 受控部署提案

2026-12-06 12:50 Asia/Taipei (UTC+08:00) 核定只准提案。承接 GS2-A-CX007-LANEA-DEPLOY-001。原站繼續運作，試用回跳關閉。實作、實作審查、正式窗口及實際部署另循原流程。

| 唯一允許的公開組態差異 | JSON 型別 | 精確值 |
|---|---|---|
| GoodShepherd2:Onboarding:Activation:TrialDays | 整數數字 | 30 |
| GoodShepherd2:Onboarding:Activation:RequireCardBinding | 布林 | true |
| GoodShepherd2:Onboarding:Activation:TrialAmountTwd | 整數數字 | 1 |

只接受唯一 D365APP01 測試站 GoodShepherd2Test 與站根之 appsettings.GS2LaneA.json。以原站已驗空物件為可核定基線，候選只准 GoodShepherd2 → Onboarding → Activation 三層固定物件與上表三個葉欄。逐層按大小寫精確比對，拒絕扁平別名、字串化數字或布林、非整數數字表示、大小寫變體、重複與額外節點或檔案路徑漂移。對已達到同一核定候選位元組且其餘基線一致的重跑只回讀回結果。

## 候選流程與拒絕條件

1. 依 02 §6 登記擁有者、受審 Release SHA、實際部署窗口及鎖。先以唯讀方式確認原站、原站根、主機、原 IIS 集區與原執行身分、憑證 thumbprint 與繫結，以及私有 profile 的現場檔案／ACL／所有者與指紋。比較實際使用的所有設定供應者，確認這三鍵的有效值僅由核定公開檔提供，回跳保持關閉。回執只交私有設定相符與否，私有內容及相關指紋保存在既有受限位置。
2. 核對前版套件與原站公開組態 SHA-256、現場讀回及可回復路徑。建立原站快照及封存備份，驗證可解包且可讀回。候選包 SHA-256 與審查產物相符，再以同一清單逐檔核對。其他公開與私有設定均須逐位元組相符。站台、集區、執行身分、憑證繫結與 ACL 接受同一份原基線。
3. 保留現行 PreserveConfiguration 的逐位元組嚴格拒絕。另審的受控路徑須在正式檔案操作前證明固定站名、原站指紋、原備份與候選指紋、唯一檔名及上表三鍵，才能受控安置核定公開檔。其餘差異一律拒絕。操作持鎖並在儲存前重核實際目標指紋，確保候選審查後沒有漂移。此路徑及回復程序須另審。
4. 完成後核對實際檔案及有效值、所有保護基線、站台與 Readiness，再唯讀檢查原公開入口和相關試用入口。保留前後 SHA、檢查時間、使用的套件 SHA 與具名同一測試站讀回。成功前保持回跳關閉。額外差異、未能證明指紋或 Readiness 不符合即停止，按核定回復流程處理。
5. 受控窗口內用核定前版套件及原公開檔備份回復。重新檢查原公開檔、其他組態、集區、身分、憑證、私有 profile、ACL 與重啟後 Readiness 逐項回到原基線。若有任何差異、功能基線或回復路徑不明，保留備份與實際讀回並寫要停。依原鎖順序收尾。

線 A 確認基底 2ecacbab034cf486540a5567cbb89982d62278bc 的公開檔 blob 為 b0352c580b0adbcf88f2d5c0dacdb60f87df613d。已安裝檔 SHA-256 E3566B3A06430868D71E9287DFD6C6C520A3DA027AABEA01951D407EE131DC2F；候選檔 SHA-256 2F3791CA46AC52F2BDFD96933C2974F3CD9506AB73B9893798EC9A5B3844BF74。原回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-1/lane-a-resume-20261206-125348/cx033-public-config-handoff.json。

對應唯讀回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-3/cx007-public-config-identity-20261206-092119/public-config-identity.json，SHA-256 DF5E3779B69AADED4DDDEB6FCE727DEC7CC34C9FCADD5D3CBECAB9E9C5832DE7；守門回執 C:/ProgramData/SpeechMessage/evidence/gs2/G1-4/cx007-public-config-20261206-0912/preserve-guard-verification.json。外部雙模型審查因供應商額度不足未完成。
