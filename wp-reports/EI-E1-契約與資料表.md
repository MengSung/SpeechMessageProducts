# EI E1 契約與資料表驗收

2026-12-02 12:58 Asia/Taipei (UTC+08:00)｜線 A。驗收程式提交 `b1cac17bc64ea67871fa643aa06f8ab9703ec7c5`，起點 `5ffe65ab4ae1e9d74cadecf5556a799120cc1065`。依計畫 1.0 的 E1 契約與十四張資料表完成離線驗收。

| 驗收 | 預期與結果 |
|---|---|
| `Schema_Apply_IsIdempotent` | LocalDB 套用兩次與同時套用，十四表、物件及索引數均不變。通過。 |
| `Schema_UniqueIndexes_RejectDuplicates` | 相同來源、相同通道訂單、相同賣方票號分別被對應唯一索引以 2601 或 2627 拒絕；合法的跨賣方同票號保留。通過。 |
| `Schema_EveryTable_HasSellerId` | `sys.columns` 證實十四表均有不可空的賣方識別。通過。 |
| `Contracts_NoProductWords` | 反射核對計畫明列的公開契約與成員名稱無產品用字。通過。 |
| 結果判定契約及後續測試清單 | 八條 [結果判定契約](../.trellis/spec/backend/invoice-outcome-classification-contract.md) 入 [backend index](../.trellis/spec/backend/index.md)。E2–E9 的規格測試名單列於下方。 |

補充離線證據：`Schema_DistinctSourceKeys_PreserveOrdinalIdentity` 保留大小寫與尾空白不同的來源，`Schema_CrossSellerForeignKey_RejectsInvoiceLine` 和 `Schema_AllForeignKeys_IncludeSellerId` 驗證賣方複合關聯，`Schema_Apply_WhenDependencyInvalid_RollsBackNewTables` 驗證失敗回滾。`Schema_SellerAddressUpgrade_PreservesExistingProfiles` 驗證舊列、地址及重套，`Fixture_UndrainedSession_ReportsFailureAndDropsOwnedDatabase` 驗證排空違規仍會清除本次合成資料並釋放同名資料庫鎖。

依 MIG 4.1 表 15-3，F0401 須帶賣方地址。共用 `SellerProfile.Address` 與 SQL 位於同一賣方設定，舊列允許未填；缺值須在 F0401 組成邊界拒絕。SqlClient 排空查詢逾時或失敗仍會嘗試清除本次擁有的合成庫，且保留原始失敗。

## 自動閘門與審查

- Release 建置 0 錯誤、68 個既有警告。SHA-256 `38C9CC114EE73AACD029F1F7DFFFB7D4D2F267674E436F641C62E9DFF281AFC4`。
- 全方案指定篩選（含 `EiSql`）11613 項通過、0 失敗、0 略過。SHA-256 `F4E9AA783BE7AFCCF5A376441E6D9472C846EA9508EDB61EDC4DBAC8C7F937E1`。
- 核心定向測試 10 項通過。SHA-256 `48E3118282DD88F23DE6339A2BD5115F0F5B95BA79915EFA2D8E7F7CDB1C4EF1`。
- 檔案說明、變更編碼、方案清單及進度頁資料回歸通過。開工登錄的六個發票專案在方案中各出現一次。
- 單模型（使用者指定 ClaudeOnly）。首輪 High 指出排空讀取可能跳過清理，已修正並重跑閘門。複審未發現 Critical／High。 回合證據 SHA-256 `55D361DDA322535E9EBBAD03F81013722E4DE4215ABCF75398FEE1D94DBBF4C8`。

建置與測試取自已驗收的程式快照 `40b46d4b1`。同步整合分支只納入計畫文件及提案附件，並比對檔案確認程式快照一致。

## E2–E9 驗收測試清單

以下抄錄計畫 01 的測試識別，供後續各包驗收登錄。

- E2（13 項）　`Issue_SameSource_Concurrent20_CreatesOneInvoice`、`Issue_DifferentSourceSameContent_CreatesTwoInvoices`、`StateMachine_IllegalTransitions_AllRejected`、`Fake_Accepted_MarksIssued`、`Fake_KnownRejection_MarksNeedsFix`、`Fake_Timeout_MarksUnknown`、`Fake_Malformed_MarksUnknown`、`Fake_LostReplyAfterAccept_MarksUnknown`、`Fake_DuplicateOutOfOrderCallbacks_SameFinalState`、`Validation_NegativeTotals_Rejected`、`Validation_LineSumMismatch_Rejected`、`Validation_CarrierDonatePrint_Rules`、`Fake_NotRegisteredInProduction`
- E3（11 項）　`Outbox_TwoWorkersConcurrent_EachOperationSentOnce`、`Outbox_LeaseExpired_OtherWorkerTakesOver`、`Unknown_AuthoritativeQueryFinds_BackfillsWithoutSecondSend`、`Unknown_AuthoritativeQueryNotFound_ResendsWithSameOrderNo`、`Unknown_QueryFails_StaysUnknownWithBackoff`、`Unknown_NonAuthoritativeChannel_NeverAutoResends`、`Backoff_Schedule_Is_1_2_4_8_16_30Minutes`、`Retry_ExceedsLimit_ManualReviewAndAlertOnce`、`Deadline_Yellow24h_Red6h_AlertOnce`、`CallerCancellation_AfterSend_IsUnknownNotFailed`、`Shutdown_Drain_ReturnsToBaseline`
- E4（13 項）　`Refund_FullBeforeCutoff_RoutesToVoid`、`Refund_AfterCutoff_RoutesToAllowance`、`Refund_Partial_RoutesToAllowance`、`Refund_DataFixOnly_RoutesToCancelReissue`、`Void_AfterCutoff_Rejected`、`Allowance_WithoutConsent_CannotSend`、`Allowance_ConcurrentCumulative_CannotExceedOriginal`、`Allowance_TypeIsAlways2`、`CancelReissue_KeepsNumberAndDate`、`TrackRange_Concurrent50_NoDuplicateNumbers`、`TrackRange_WrongPeriod_Rejected`、`BlankTrack_UnusedRanges_IncludeSkipped`、`Period_YearMonth_IsRocEvenMonth`
- E5（9 項）　`Isolation_TwoSellersConcurrent_NoCrossRead`、`Isolation_OutboxClaim_NeverReturnsOtherSellersWork`、`Resolver_CallerSuppliedSellerId_Ignored`、`Resolver_UnknownScope_FailsClosed`、`CredentialRotation_OldEpochWork_NotSentWithOldSecret`、`ModeD_RequestIssue_CreatesNothing`、`ModeC_RegisterExternal_DuplicateNumber_Rejected`、`ModeA_TenantSeller_TransmissionDisabled`、`Diagnostics_NoSecretsOrFullPersonalDataInLogs`
- E6（11 項）　`List_DuplicateStableId_FailsClosedAndAlerts`、`List_SameNameDifferentIds_BothReturned`、`List_OtherSeller_NotVisible`、`Timeline_ShowsEveryStepWithEvidence`、`Health_Lights_FromFakeClock`、`BuyerPreference_PlatformUnavailable_SavedAsPending`、`BuyerPreference_PlatformSaysNotExist_Rejected`、`Award_E0504_MatchesOwnInvoicesOnly_PaperTypeFlagged`、`Recon_MissingAndExtra_CreateDifferences`、`Endpoints_WithoutScope_Return401_NoData`、`Endpoints_ResponseContainsNoSecrets`
- E7（16 項）　`F0401_Golden_B2CMobileBarcode`、`F0401_Golden_B2BWithBan`、`F0401_Golden_Donate`、`F0401_Golden_PaperPrint`、`F0401_Validate_NegativeAmount_Fails`、`F0401_Validate_ElementOrder_Fails`、`F0401_Validate_Over9999Lines_Fails`、`G0401_AllowanceTypeAlways2`、`G0401_OriginalPartyIds_EmittedWhenProvided`、`F0501_F0701_G0501_E0402_Golden`、`ProcessResult_Parse_GoodAndFailedInfos`、`SummaryResult_Parse_Counts`、`E0501_Parse_AssignedRanges`、`E0504_Parse_AwardListTypes_AYZX`、`Mig_NamespaceMissing_FailsClosed`、`Parser_UnknownShape_IsUnknownNotRejected`
- E8（11 項）　`Signature_SortedAsciiHmacSha256Base64`、`Serial_ConcurrentRequests_UniqueAndMonotonic`、`Timestamp_Within10To180Seconds`、`ResponseCodes_MappedPerSpec`、`HashSerial_Mismatch_IsUnknownAndAlerts`、`ProductionHost_RefusedOutsideProduction`、`PlatformApi_NoSecretsInLogs`、`LiveEI_MobileBarcode_TestPlatform`、`LiveEI_DonateCode_TestPlatform`、`LiveEI_BanUnitType_TestPlatform`、`LiveEI_ReceiveRoute_TestPlatform`
- E9（14 項）　`MofDirect_ProcessResultSuccess_Issued`、`MofDirect_ProcessResultKnownError_NeedsFix`、`MofDirect_NoResult_Unknown`、`MofDirect_NotAuthoritative_NeverAutoResends`、`MofDirect_TenantSeller_Refused`、`MofDirect_FakeTransport_DrainOnShutdown`、`LiveEI_F0401_TestPlatform_Deposited`、`LiveEI_F0501_VoidIssued_TestPlatform`、`LiveEI_F0701_CancelThenReissue_TestPlatform`、`LiveEI_G0401_Allowance_TestPlatform`、`LiveEI_G0501_VoidAllowance_TestPlatform`、`LiveEI_DeliberateError_KnownCodeIsNeedsFix`、`LiveEI_E0501_Download_Parsed`、`LiveEI_E0504_Download_Parsed`

## 實機待補

本包驗收使用合成測試資料與本機 LocalDB。E1 沒有對外通道、財政部測試平台或 D365 驗收項目。
