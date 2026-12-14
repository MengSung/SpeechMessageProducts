# G3-3 服事排班　本地檢查

2026-12-06 19:36 Asia/Taipei (UTC+08:00)｜外部雙模型審查因供應商額度不足未完成。已驗原名單不擴張、同案同版並行、順位不對外、拒絕異教會、逾時不派送與未知原鍵。真實 CAS、F4／F5 與手機不在本回執。

2026-12-07 11:40 Asia/Taipei (UTC+08:00)｜01B Service_OnLeave_NotScheduled 串接核准日期清冊及同教會排班判定，雙目標各 71／71。候選 c9ff844ba 全方案 Release 32 組 15,270 通過，零失敗、零略過。M4 步驟 7 合成回執已交 GS2-B-R1-M4-LEAVE-SERVICE-001，已發布結構與正式同輪仍待。 甲教會原案重送無新增，硬拒只產生原名額缺口；同一 Contact 的乙教會名額仍可安排。撤除保留原主鍵，遲到舊核准不得復活。02 §4 全排除篩選及 32 組 TRX 已核對，CX-037 案例 0／10 執行。外部雙模型審查因供應商額度不足未完成。 全方案摘要 SHA-256 6317E0C8F63E4772192454685DFB3EFF64EA0D6837F5F647ACC3157B96198466。

2026-12-14 01:46 Asia/Taipei (UTC+08:00)｜本地複核：AddLaneB 服事預設資料端組合測試 Release 2／2 通過，TRX SHA-256 `DCE0591E929F0BDE128C1893927B6D545431B0D8F3ECEE8E15D2A354B005CF8E`。確認 goodshepherd20 可解析、其他組織不註冊、解析零 SDK 呼叫。G3-3 的正式 slot CAS 交易及 CR-B-008 同交易 owner 仍缺，沒有宣稱本包或整體交付完成。外部雙模型審查因供應商額度不足未完成，依指示沒有呼叫外部模型。

2026-12-14 02:45 Asia/Taipei (UTC+08:00)｜提交 161d250fc 新增 D365ServiceSlotStore、固定 goodshepherd20 AddLaneB 註冊與 D365ServiceSlotStoreCompositionTests 3／3。Service 篩選 113／113 通過；缺原操作／Channel 及同交易 receipt/outbox 權威時零資料列 I/O 並 fail closed。外部雙模型審查因供應商額度不足未完成。

2026-12-14 11:31 Asia/Taipei (UTC+08:00)｜本地檢查發現並修正 Published Active key 欄序漂移：fresh goodshepherd20 snapshot 的職分與互斥群組鍵欄序為 `(new_code,new_tenantid)`，正式 gate 先前要求相反順序。服務端 gate 與合成 metadata fixture 已同步，LiveGS2 案例也改用正式內嵌 61 職分／5 群組／20 關聯種子，並保留同名不同 D365 ID、並行重播與反序 RowVersion 清理斷言。安全入口定向 Release 9／9 通過，TRX 完整路徑與 SHA 已記在 G3-3 工作包報告。新增 LiveGS2 案例只完成編譯與具名列舉，沒有執行寫入；線 C D365 LiveGS2 窗口仍待結束通知。外部雙模型審查因供應商額度不足未完成，依使用者指示沒有呼叫外部模型。尚未取得 LiveGS2 寫入／讀回／清理回執，G3-3 不標已接 D365。

## 2026-12-14 14:14 Asia/Taipei (UTC+08:00)｜G3-3 自有表讀回

正式 D365ServiceSlotStore 六表草稿讀回、婉拒與 24 小時逾期遞補、並行接受一勝一敗，含前置共十二列清除且查無殘留。另三表種子回執 C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/service-defaults-live-20261214-1223/tests_net10.0_20261214122416.trx、C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/service-defaults-live-61e89f9d18fe4df4947da25908966552/cleanup-readback.json。班表正式發布、原邀請權威、F4／F5 派送列第二輪。 安全入口 Release 離線 131/131、goodshepherd20 g201 LiveGS2 1/1。外部雙模型審查因供應商額度不足未完成。

- `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/b-1214-pm/service/tests_net10.0_20261214140040.trx` SHA-256 E357FEFC88D0255D53CA5D896A3B5A0479EDC299CBA50C463C1E3047D0BDDB64
- `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/b-1214-pm/g33/tests_net10.0_20261214141253.trx` SHA-256 1A4189E32962126A6992690D01A26FCFBF68D2C66C1B99C1C80FEE5F627D01DE
- `C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/slots-live-B33Sb1682d249a584a399cc2d6b062deca4d/cleanup-readback.json` SHA-256 F591973898A44FF6EFAFB7B83B726ADA1F2C96862A387B8169D4EA06814F2718
- `C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/slots-live-B33Sb1682d249a584a399cc2d6b062deca4d/intent.json` SHA-256 5EDF06BBDE53C66C7FBB7E7136CB3FD35A408ECDB627D20E1909F3E0214BE09C
- `C:/ProgramData/SpeechMessage/evidence/gs2/G3-3/slots-live-B33Sb1682d249a584a399cc2d6b062deca4d/readback.json` SHA-256 B7284002236AA0B88D0D60FF45E9AFFDEA8C6FEEA91BF15D0CF1FBAB39E85B04
- `D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/d365/goodshepherd20/20261214-053949-8517353-2ddff237291a43f79c51746d82f47268/after-metadata.json` SHA-256 CAF8314672C3C342D13D15581D1B028B0E04941A2EFFD7182D44C91174CCFA56

2026-12-14 14:48 Asia/Taipei (UTC+08:00)｜AddLaneB 以固定測試組織與 F8／LIFF 限定管理讀取，核對教會層級讀取及種子建立權。首次建立若讀回不完整，重新核對。原事件 Reply 依 CR-B-008 來源與當前 Channel 登記。原邀請收據、發布交易及派送權威未到時拒絕。 安全入口 Release 140/140。C:/ProgramData/SpeechMessage/evidence/gs2/first-round/b-1214-pm/service-host/tests_net10.0_20261214144236.trx SHA-256 00A807F2E5167D0523EC1BDF7354C4EF061A9964C73691525F8015234AA3711E。外部雙模型審查因供應商額度不足未完成。
