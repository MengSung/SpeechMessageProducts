# 第一輪剩餘包技術設計

## 架構邊界

Core 負責不可變領域值、驗證與業務介面。Web 組合根負責真實 ASP.NET Host、F6 身分、F8 權限、路由及 LIFF。D365 存取綁固定產品、組織及權威教會。線 A 不改 D365 schema，缺口交線 C 以只新增結構與讀回處理。

未合併的線 B 介面依 01 §4 用同簽章 fake。測試仍經 Program.BuildApplication、真實 Kestrel、每實例獨立 DI。跨程序唯一性依資料庫唯一索引及 transaction，不依賴 process-local lock。

## 隔離與資源

教會、Channel、Contact、角色由伺服器核驗。重複列按穩定主鍵判定，同名異 ID 保留，重複 ID fail closed，完整驗證後再發布。每包測 A/B 同 Channel 並行。

付款必須驗簽、商店、原單、金額及明示幣別。未知只查原單。F4 工作鍵由伺服器穩定產生，工作執行時重驗產品、組織、教會與原資料。HttpClient、SDK lease、附件串流、timer、task 與取消註冊均有界、唯一 owner 並確定排空。

敏感附件置於 wwwroot 外。G4-1 綁定卡背景扣款維持 interface 不實作。G4-2 依 2.5-D12 預設不做正式動作。G5-2 不連正式環境。

## 跨包順序

G2-5 課程和原收費單；G2-6 奉獻；G3-4 差勤；G3-2 場地；G4-1 帳務與 IBillingEvents fake；G4-2 試用生命週期；G5-2 準備文件。每包獨立報告與 SHA，所有缺外部證據列第二輪清冊。階段間持續做離線包，不等待 M2 判定。
