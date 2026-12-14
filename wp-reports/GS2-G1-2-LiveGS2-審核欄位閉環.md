# G1-2 LiveGS2 自有資料閉環

2026-12-14 09:48 Asia/Taipei (UTC+08:00) 執行安全入口 G1-2-D365，只選取核驗欄位案例。使用正式 D365TenantApplicationStore 建立合成申請，更新身分核驗 audit，使用同一舊 RowVersion 重送並確認拒絕，重讀原案件確認版本遞增及核驗修訂仍為 1。finally 依兩個隨機關聯、申請人及登記號清理，清冊回零。未呼叫簽章／F9、F4、F5、LINE、銀行或外部通知。

- 結果：1／1 通過。
- 完整回執：C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-a-lock-20261214/refresh/G1-2-D365/tests_net10.0_20261214092558.trx
- SHA-256：D5283922AA7CC073521DBD84DFB0722FA29A189CDB361F058847A9966C0787DF
- 分類：依 2026-12-13 15:57 定義，本包對 new_tenantapplication 完成正式 adapter 寫入、讀回及精確清理，狀態可改為「實機待補（已接 D365）」。跨包 F9 與手機流程仍依第二輪清單處理。
