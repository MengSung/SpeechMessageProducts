# G3-1 教會行事曆　本地檢查

2026-12-06 19:18 Asia/Taipei (UTC+08:00)｜外部雙模型審查因供應商額度不足未完成。已檢查正式擁有者、整批去重、UTC 轉換、過期來源版本及原回執。合成資料沒有跨教會、同名合併或逾時新送。

2026-12-07 12:08 Asia/Taipei (UTC+08:00)｜M4 步驟 1 離線覆蓋原教會活動、服事、課程與個人受眾，服事和課程的同時段提醒保留各自原事件。候選 b3f153fab 的 Release 32 組 15,272 項通過，零失敗、零略過，phase 11 已發布讀回仍待。 全方案來源 fb96c6638，與重基後 b3f153fab 的差異只含線 A 文件及進度。具名 Calendar_MonthSourcesKeepAudienceAndSameSlotReminders 在 net48 與 net10.0 各執行一次，依 02 §4 篩選未列出或執行 CX-037 十案。Windows 匯出讀鎖兩案通過。 各合成清冊由單案擁有，沒有掛載正式連線與外部發送。同 Channel、原權威與 F4／F5 的部署驗證待補。

2026-12-14 01:29 Asia/Taipei (UTC+08:00)｜本地檢查：AddLaneB 在核定 goodshepherd20 且有教會時鐘時註冊兩個 D365 writer。安全入口 CalendarCompositionTests 4／4 通過，缺 fence 時仍不註冊 F4，並由 writer 資料操作 fail closed。外部雙模型審查因供應商額度不足未完成，沒有記為通過。

2026-12-14 01:35 Asia/Taipei (UTC+08:00)｜新增投影負向回歸：事件及封鎖日無 commit fence 時各回 Forbidden，Strict IOrganizationService 零呼叫。CalendarCompositionTests 4／4 與 D365CalendarWriterTests 5／5 均通過。外部雙模型審查因供應商額度不足未完成，沒有標記通過。

2026-12-14 02:55 Asia/Taipei (UTC+08:00)｜goodshepherd20 Projection 1／1 通過；CalendarSources 在 new_reminderdispatch RetrieveEntity 回缺實體，未進資料列 I/O。TRX SHA-256 6D460302CEBDFBD262BE1F7C70D1C244DCBCC1DB9B9AF892AFF18B7C586E4B25。外部雙模型審查因供應商額度不足未完成。

2026-12-14 03:12 Asia/Taipei (UTC+08:00)｜以正式 -WorkPackage G3-1 執行唯讀閘門，Projection 1／1、CalendarSources 因 new_reminderdispatch 缺實體失敗，TRX SHA-256 E5F424AA4E49CE4E0BF970643C8C88C2EFFD557E8496D8C46563D70C82818BEE。


2026-12-14 12:59 Asia/Taipei (UTC+08:00)｜本地審查：新增 LiveGS2 測試只注入測試組件私有 fence，且以隨機 Contact、教會、來源 GUID 及主鍵全部吻合才清理；正式 Host 無此註冊。3／3 實機通過，intent／readback／cleanup 零殘留。外部雙模型審查因供應商額度不足未完成，沒有標成通過。下一步仍需補 reminder／dispatch 持久層及 F4 owner。

2026-12-14 13:07 Asia/Taipei (UTC+08:00)｜本地補驗新增 LiveGS2 測試會編譯且 Calendar 離線集合 52／52 通過。TRX C:/ProgramData/SpeechMessage/evidence/gs2/G3-1/owned-rows-live-20261214/offline-recheck/tests_net10.0_20261214130708.trx，SHA-256 DAB2190AB900E7E73BDDEFE41DDD3FE4B2893B6C12E7608925259D5DF18E455E。外部雙模型審查因供應商額度不足未完成。

## 2026-12-14 14:08 Asia/Taipei (UTC+08:00)｜G3-1 自有表讀回

正式事件、封鎖日與 D365ReminderDeliveryStore 完成四表建立、原鍵讀回及重送，派送終態 NotSent，含合成會友五列清理後均不存在。AddLaneB 依原事件提交權威註冊，F4／F5 原通道派送及取消讀回列第二輪。 安全入口 Release 離線 52/52、goodshepherd20 g201 LiveGS2 3/3。外部雙模型審查因供應商額度不足未完成。

- `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/b-1214-pm/calendar/tests_net10.0_20261214135617.trx` SHA-256 C502EED3F31B3E41BAC6C99DEA66AD71E73868CE5E37C2BDA605E01DBF16206B
- `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/b-1214-pm/g31/tests_net10.0_20261214140205.trx` SHA-256 85694257275B7AA2B0D7D5E2811600C5CA7C6F9A141EC75C5A5EF80C2AAFB23F
- `C:/ProgramData/SpeechMessage/evidence/gs2/G3-1/owned-rows-live-20261214-060155-142aa2f5e795468a918e9c097548cf8e/cleanup-readback.json` SHA-256 840E23BB9E6CE18BD3911AB264460D7DF64988922BCB5BBF3351FEAF928F0701
- `C:/ProgramData/SpeechMessage/evidence/gs2/G3-1/owned-rows-live-20261214-060155-142aa2f5e795468a918e9c097548cf8e/intent.json` SHA-256 542060A8D5BC83583B1C35DA5A526FA58C2527372F308CFDA4DEB83E78B78B15
- `C:/ProgramData/SpeechMessage/evidence/gs2/G3-1/owned-rows-live-20261214-060155-142aa2f5e795468a918e9c097548cf8e/readback.json` SHA-256 54439F31198BB1B4D665BEBBC2BB4A401DD4004AFF209EC979A1C4848FDE34DD
- `C:/ProgramData/SpeechMessage/evidence/gs2/G3-1/owned-rows-live-20261214-060155-142aa2f5e795468a918e9c097548cf8e/reminder-intent.json` SHA-256 1B0C2CEDC2B2F16E85682DDFB0C1C84D5FD5A3452D0947467BB4AD2776D02725
- `D:/音訊科技產品/系統平台/SpeechMessageProducts/.worktrees/gs2-lane-c/artifacts/d365/goodshepherd20/20261214-053949-8517353-2ddff237291a43f79c51746d82f47268/after-metadata.json` SHA-256 CAF8314672C3C342D13D15581D1B028B0E04941A2EFFD7182D44C91174CCFA56
