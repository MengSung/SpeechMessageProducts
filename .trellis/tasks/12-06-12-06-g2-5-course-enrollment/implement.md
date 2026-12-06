# G2-5 課程管理與報名 執行

1. 核對01A、規劃書段落、05、90、變更單、協助單與其他線最新通知。
2. 在本線最新整合SHA上重基。只讀盤點既有模型、鍵、權限、服務與測試。
3. 先寫具名失敗測試，確認預期失敗，再實作最小Core、Web、LIFF/F4變更。
4. 用真實Program.BuildApplication/Kestrel測端點；跨線依賴未到時使用隔離fake。
5. 跑該包雙目標、A/B隔離、具名測試與適用的LocalDB/LiveGS2，再跑02 §4全方案。
6. 檔案說明、編碼/CRLF、進度頁28測試、報告、90、線A JS、第二輪清冊。
7. 依02 §5.2鎖內rebase、快轉、推送、遠端SHA核對、釋鎖，然後開下一包。

## 本包執行重點

先新增六個具名Core與A/B Host失敗測試，再實作。Core CourseCatalog/Enrollment/Payment/Expiry、Web CourseAdmin/Enroll/Callback/Flex、LIFF courses、F4。驗兩個Core target、同Channel雙教會、最後席位、重送、逾期與缺幣別未知。最後跑02§4及合併。
