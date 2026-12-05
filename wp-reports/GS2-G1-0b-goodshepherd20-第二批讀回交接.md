# G1-0b｜goodshepherd20 第二批結構讀回交接

2026-12-05 09:22 Asia/Taipei (UTC+08:00)｜通知線 A、B。範圍為 goodshepherd20，組織 ID ec4d281b-bbe7-f111-8cce-00155d007916。construction、association 延後。

| 變更單 | 已發布讀回 |
|---|---|
| CR-A-004 | account.new_product 為選填字串 (64)，new_ak_tenantapplication 以原 new_applicationid Lookup 為唯一欄位，索引 Active。C-032 讀回 4 筆空值、0 筆非空、0 筆重複。 |
| CR-A-005 | new_paymentintent 為 UserOwned，已啟用稽核。欄位為 new_name、new_tenantid、new_product、new_purpose、new_merchantorderno、new_intentstatus、new_providerstatus、new_providercode、new_providermessage、new_amount、new_lastqueriedon、new_activationmode。兩個替代鍵均 Active，欄位集合分別為 new_product＋new_merchantorderno、new_tenantid＋new_purpose。 |
| CR-A-006 | new_tenantapplication.new_consenton 與 new_verifiedon 皆為選填 DateTime／UserLocal／DateAndTime。 |

- C-035 啟用方式為必填，100000000 試用綁卡，100000001 直接付款。C-039 金額為整數新台幣元，範圍 1–2,000,000。意圖狀態為 100000000 待付款、100000001 結果未知、100000002 成功、100000003 失敗、100000004 已取消。數值由實機匯出核對，顯示文案依部署定義。
- 09:06 套用前 SDK verify=0。37 項計畫全為核准的建立或納入操作。09:15 apply 在定向發布前的 UiMetadataPublicationGuard.Equal 回傳 InvalidDataException、exit 1，未重試或補發布。09:18 已發布匯出顯示預期結構已存在，初次複驗索引待完成而回 3，09:20 SDK verify=0，三鍵皆 Active。
- 前後匯出通過既有 Schema_AddOnly_BeforeAfterExport。逐項差分確認 1 實體、15 個宣告欄位含主名稱、3 鍵。既有實體、欄位設定、鍵、元件與步驟均保留。新表的系統衍生項為 7 個查閱目標、8 個物件類型選項、16 個 SDK 訊息篩選與 21 個沿用既有處理器形狀的步驟。新增的方案元件限付款意圖根與 account 新欄及鍵。
- SQL ERRORLOG 於 12/05/2026 09:15:18 核對，2905／嚴重性 25、823、824、605 皆 0，磁碟剩餘 96.68%。
- 原 apply 的前置發布守門異常仍待釐清。C-013 獨立守門註冊及 SDK 拒絕寫入、C-038／C-049 種子待補。此通知交接已讀回的結構，付款意圖寫入驗收仍須守門證據。外部雙模型審查因供應商額度不足未完成。

| 證據 | SHA-256 |
|---|---|
| 套用前 metadata | 0C1A5CD13188D6B8FCFCEF00795CCEC0E827B7DEA065D718D975B4CD10A0716C |
| 套用後已發布 metadata | F34D4C7E516F5345780CAC427B342BEF2DD1C72C969FBA2A91A65DC2D9EBB4E2 |
| 37 項計畫檔 | F9D98A15867E4A026647D4444941F637DDEA5BCA23D067DBCDF5C81E07044318 |
| 09:20 SDK verify 回執 | 77E3F834A8472F89208BADA5844314D5BD9357DBB2699638B66C7A1A80B70DB5 |
| 逐項差分 | 327CB5627EFCA2318D9666F113094E78A3B558AAE61942B95E482C3D772ED5A1 |

原始回執目錄為 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/d365/second-batch-live-20261205-0902。

2026-12-05 11:11 Asia/Taipei (UTC+08:00)｜依使用者回報，12 月 5 日台北 10:30、10:43 完成的 master、msdb、MSCRM_CONFIG、goodshepherd20_MSCRM、GoodShepherd2Platform DBCC CHECKDB 均零錯誤，VM 的 chkdsk C: /scan 無問題且壞磁區 0 KB。線 C 持 test-env-d365.lock，以 WinRM 核對 D365APP01，11:04 讀取自 08:28:08 開機後的 SQL ERRORLOG 共 544 筆時間列，2905、嚴重性 25、823、824、605 均為 0，日誌磁碟剩餘 96.68%，SHA-256 FEDB924FE4F0FCA1C884D10F58CD1C0F26BAD3D78EB1303664123A8D38EB1B2E。goodshepherd20 phase 9-second SDK 前後 verify 均回 0，C-032 五筆均空值、零重複，單欄鍵 Active。當次計畫與 faf44016f 核准定義雜湊相同，待新增與待啟用鍵皆為 0，故本輪以唯讀複驗收尾。前後已發布匯出 SHA-256 均為 AF6690D0A74FC0EB32FEB76E4F21F02BD00479BACA3168AF00FA60D4162C3EC1，當次計畫 SHA-256 AD392BD06856FAEC3B2944C5874C665008B79FF4AED452C0A297B07C81DA375F。範圍為 goodshepherd20，另外兩組織延期。 證據位於 C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/d365/second-batch-recheck-20261205-110434。
