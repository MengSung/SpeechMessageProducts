# G1-0b goodshepherd20 唯讀交接｜線 A、線 B

2026-12-04 19:57 Asia/Taipei (UTC+08:00)｜依使用者 2026-12-04 19:50 核定發布。線 A、B 可依本次讀回接續實作。所有 D365 寫入依 GS2-C-PHASE9-ENV-001 繼續停。

- SDK verify 於 2026-12-04 19:22:08.490 至 19:24:10.047 Asia/Taipei (UTC+08:00) 完成，結束碼 0。回執 SHA-256 2877D3AB7717B08EE7D025B93FA780020AC2FB5F443538CD7819646781FBEC17。
- 下表以 15:22 的 metadata 匯出逐項核對，匯出 SHA-256 0C1A5CD13188D6B8FCFCEF00795CCEC0E827B7DEA065D718D975B4CD10A0716C。
- 覆蓋 8 個新增實體、88 個 phase 9 宣告欄位（含 8 個主名稱欄）、9 個 Active 替代鍵。new_importjob 已啟用稽核。

| 實體 | 狀態 | 清單與匯出相符的 phase 9 欄位 | 新增替代鍵及狀態 |
|---|---|---|---|
| account | 既有 | new_applicationid、new_plancode |  |
| list | 既有 | new_meetingplace、new_meetingtime、new_pastoralnodeid |  |
| new_bulletin | 新增 | new_audience、new_audiencelistid、new_body、new_bulletinstatus、new_code、new_expireson、new_name、new_publishon、new_tenantid | new_ak_bulletin（new_code、new_tenantid，Active） |
| new_importjob | 新增 | new_completedon、new_errorcount、new_filehash、new_importtype、new_jobstatus、new_name、new_requestedbycontactid、new_rowcount、new_summary、new_tenantid | new_ak_importjob（new_filehash、new_importtype、new_tenantid，Active） |
| new_linechannel | 既有 | new_suspendedadminrichmenuid |  |
| new_memberdraft | 新增 | new_approvalid、new_contactid、new_draftstatus、new_expireson、new_inviteid、new_lineuserid、new_name、new_payload、new_tenantid | new_ak_memberdraft（new_lineuserid、new_tenantid，Active） |
| new_memberinvite | 新增 | new_codehash、new_contactid、new_expireson、new_failedattempts、new_issuedbycontactid、new_name、new_purpose、new_revokedon、new_tenantid、new_usedbycontactid、new_usedon | new_ak_memberinvite_codehash（new_codehash，Active） |
| new_menuset | 新增 | new_aliasid、new_channelid、new_imagehash、new_lasterror、new_menurole、new_menustate、new_name、new_richmenuid、new_templateversion、new_tenantid | new_ak_menuset（new_channelid、new_menurole、new_templateversion、new_tenantid，Active） |
| new_pastoralnode | 新增 | new_code、new_isactive、new_leadercontactid、new_level、new_name、new_parentnodeid、new_sortorder、new_tenantid | new_ak_pastoralnode（new_code、new_tenantid，Active） |
| new_tenantapplication | 新增 | new_applicantlineid、new_appstatus、new_consentversion、new_contactemail、new_contactname、new_contactphone、new_correlationid、new_estimatedmembercount、new_name、new_openguard、new_orgaddress、new_orgname、new_product、new_registrationno、new_rejectreason、new_reviewversion、new_taxid、new_tenantid、new_verifiedby、new_verifychecklist | new_ak_tenantapplication_correlation（new_correlationid、new_product，Active）；new_ak_tenantapplication_openguard（new_openguard、new_product，Active） |
| new_tenantsetting | 新增 | new_name、new_settingkey、new_settingversion、new_tenantid、new_value | new_ak_tenantsetting（new_settingkey、new_tenantid，Active） |

## C-020 宮格六態

已從 metadata 匯出核對整數值。表中的標籤來自版控清單。19:22 verify 回執只列結構及索引結果，六態的實機標籤讀回另留驗證項。

| 值 | 版控標籤 |
|---|---|
| 100000000 | 建立中 |
| 100000001 | 已就緒 |
| 100000002 | 換版中 |
| 100000003 | 待清理 |
| 100000004 | 已清理 |
| 100000005 | 失敗 |

- 線 A 可用 account.new_applicationid 對 new_tenantapplication 的 Lookup 契約接續實作。CR-A-006 的 new_consenton、new_verifiedon 在 15:22 匯出缺席。第二批 CR-A-004／005 的鍵、付款意圖及啟用方式尚未套用。
- 線 B 可用 new_menuset 的四欄 Active 鍵與六態值接續實作。
- 證據為 G1-0b-health-20261204-191926/goodshepherd20-verify.log 及線 C 工作樹 d365/snapshots/goodshepherd20/20261204-072220-1348167-37d82b9196884ed0b8fbe30e5e1e8d0e/metadata.json。
