# G2-6 奉獻 執行

1. 核對01A、規劃書段落、05、90、變更單、協助單與其他線最新通知。
2. 在本線最新整合SHA上重基。只讀盤點既有模型、鍵、權限、服務與測試。
3. 先寫具名失敗測試，確認預期失敗，再實作最小Core、Web、LIFF/F4變更。
4. 用真實Program.BuildApplication/Kestrel測端點；跨線依賴未到時使用隔離fake。
5. 跑該包雙目標、A/B隔離、具名測試與適用的LocalDB/LiveGS2，再跑02 §4全方案。
6. 檔案說明、編碼/CRLF、進度頁28測試、報告、90、線A JS、第二輪清冊。
7. 依02 §5.2鎖內rebase、快轉、推送、遠端SHA核對、釋鎖，然後開下一包。

## 本包執行重點

五項測試先紅，涵蓋付款重播、非財務403、報表等於收費總額、未知回應及敏感明細。實作Core OfferingService/Reconciliation/AnnualReceipt，Web核銷/API/Flex及LIFF。回歸F8撤權、跨教會及資源排空後結案。
