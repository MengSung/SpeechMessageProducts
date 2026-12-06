# G4-1 月結出帳與扣款 執行

1. 核對01A、規劃書段落、05、90、變更單、協助單與其他線最新通知。
2. 在本線最新整合SHA上重基。只讀盤點既有模型、鍵、權限、服務與測試。
3. 先寫具名失敗測試，確認預期失敗，再實作最小Core、Web、LIFF/F4變更。
4. 用真實Program.BuildApplication/Kestrel測端點；跨線依賴未到時使用隔離fake。
5. 跑該包雙目標、A/B隔離、具名測試與適用的LocalDB/LiveGS2，再跑02 §4全方案。
6. 檔案說明、編碼/CRLF、進度頁28測試、報告、90、線A JS、第二輪清冊。
7. 依02 §5.2鎖內rebase、快轉、推送、遠端SHA核對、釋鎖，然後開下一包。

## 本包執行重點

首日TDD完成兩入場閘門並合併中立interface/fake。完成BillingCycle/Charge/PaymentAttempt/Delinquency/F4 timeline、web callback與補繳。必過八項具名測試，含未知查原單、最多兩次及帳務通知收件人隔離。
