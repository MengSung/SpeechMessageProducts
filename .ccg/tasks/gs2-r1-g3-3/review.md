# G3-3 服事排班　本地檢查

2026-12-06 19:36 Asia/Taipei (UTC+08:00)｜外部雙模型審查因供應商額度不足未完成。已驗原名單不擴張、同案同版並行、順位不對外、拒絕異教會、逾時不派送與未知原鍵。真實 CAS、F4／F5 與手機不在本回執。

2026-12-07 11:40 Asia/Taipei (UTC+08:00)｜01B Service_OnLeave_NotScheduled 串接核准日期清冊及同教會排班判定，雙目標各 71／71。候選 c9ff844ba 全方案 Release 32 組 15,270 通過，零失敗、零略過。M4 步驟 7 合成回執已交 GS2-B-R1-M4-LEAVE-SERVICE-001，已發布結構與正式同輪仍待。 甲教會原案重送無新增，硬拒只產生原名額缺口；同一 Contact 的乙教會名額仍可安排。撤除保留原主鍵，遲到舊核准不得復活。02 §4 全排除篩選及 32 組 TRX 已核對，CX-037 案例 0／10 執行。外部雙模型審查因供應商額度不足未完成。 全方案摘要 SHA-256 6317E0C8F63E4772192454685DFB3EFF64EA0D6837F5F647ACC3157B96198466。

2026-12-14 01:46 Asia/Taipei (UTC+08:00)｜本地複核：AddLaneB 服事預設資料端組合測試 Release 2／2 通過，TRX SHA-256 `DCE0591E929F0BDE128C1893927B6D545431B0D8F3ECEE8E15D2A354B005CF8E`。確認 goodshepherd20 可解析、其他組織不註冊、解析零 SDK 呼叫。G3-3 的正式 slot CAS 交易及 CR-B-008 同交易 owner 仍缺，沒有宣稱本包或整體交付完成。外部雙模型審查因供應商額度不足未完成，依指示沒有呼叫外部模型。

2026-12-14 02:45 Asia/Taipei (UTC+08:00)｜提交 161d250fc 新增 D365ServiceSlotStore、固定 goodshepherd20 AddLaneB 註冊與 D365ServiceSlotStoreCompositionTests 3／3。Service 篩選 113／113 通過；缺原操作／Channel 及同交易 receipt/outbox 權威時零資料列 I/O 並 fail closed。外部雙模型審查因供應商額度不足未完成。

2026-12-14 11:31 Asia/Taipei (UTC+08:00)｜本地檢查發現並修正 Published Active key 欄序漂移：fresh goodshepherd20 snapshot 的職分與互斥群組鍵欄序為 `(new_code,new_tenantid)`，正式 gate 先前要求相反順序。服務端 gate 與合成 metadata fixture 已同步，LiveGS2 案例也改用正式內嵌 61 職分／5 群組／20 關聯種子，並保留同名不同 D365 ID、並行重播與反序 RowVersion 清理斷言。安全入口定向 Release 9／9 通過，TRX 完整路徑與 SHA 已記在 G3-3 工作包報告。新增 LiveGS2 案例只完成編譯與具名列舉，沒有執行寫入；線 C D365 LiveGS2 窗口仍待結束通知。外部雙模型審查因供應商額度不足未完成，依使用者指示沒有呼叫外部模型。尚未取得 LiveGS2 寫入／讀回／清理回執，G3-3 不標已接 D365。
