# G1-0b goodshepherd20 讀回交接草稿

2026-12-04 16:53 Asia/Taipei (UTC+08:00)｜整理自 2026-12-04 15:22 Asia/Taipei (UTC+08:00) 的既有匯出，供線 A、B 後續交接。依 C-031，正式交接須填四庫一致性結果、當次 verify 與重新匯出的時間及 SHA-256。

套用前 metadata SHA-256 為 6790136E4C429358287AB458BBDEDFDBD98B723F135C0331084414C2B3E99DF1。
既有套用後 metadata SHA-256 為 0C1A5CD13188D6B8FCFCEF00795CCEC0E827B7DEA065D718D975B4CD10A0716C。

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

## C-020 宮格換版

既有匯出已核對 new_menustate 六個選項值。標籤依版本清單列示，正式交接時再讀回實際標籤。

| 值 | 清單標籤 |
|---|---|
| 100000000 | 建立中 |
| 100000001 | 已就緒 |
| 100000002 | 換版中 |
| 100000003 | 待清理 |
| 100000004 | 已清理 |
| 100000005 | 失敗 |

CR-A-004 的 account.new_applicationid 已於既有匯出確認為指向 new_tenantapplication 的 Lookup。CR-A-006 的 new_consenton 與 new_verifiedon 皆未出現在該次匯出。

## 正式交接欄位

- C-031 四庫檢查證據、起訖時間及四庫錯誤數，待取得。
- goodshepherd20 當次 verify 結束碼、完成時間、完整匯出 SHA-256、六態實際標籤及 CR-A-006 欄位讀回，待取得。

2026-12-04 19:25 Asia/Taipei (UTC+08:00)｜本草稿的四庫檢查前置依使用者最新決定取消。2026-12-04 15:46–19:19:26 台北時間。本機唯讀證據顯示 Application 記錄 9,022 筆嚴重性 25，System 為 0 筆。SQL errorlog 記錄 18,044 筆相符行，錯誤碼皆為 2905，最新為 19:19:25.680。goodshepherd20 的 SDK verify 19:22:08–19:24:10 回 0。環境檢查有嚴重性 25，故維持要停。 證據 G1-0b-health-20261204-191926/D365APP01-log-window.json，SHA-256 0EF4684657CF4EAE9015A61280B443076181D9A0D37FC59297B9DEEE67EA1769。G1-0b-health-20261204-191926/goodshepherd20-verify.log，SHA-256 2877D3AB7717B08EE7D025B93FA780020AC2FB5F443538CD7819646781FBEC17。 仍是草稿，線 A、B 的正式交接待停寫解除。
