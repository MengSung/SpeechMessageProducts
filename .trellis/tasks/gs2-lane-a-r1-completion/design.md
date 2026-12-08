# 技術設計

## 邊界

本任務沿用 `Program.BuildApplication`、`AddLaneA`／`MapLaneA` 及各工作包既有 Core ports。正式資料轉接器只透過 Host 擁有的 `IDataverseConnectionManager` 借用短期 lease，固定檢查部署組織為 `goodshepherd20`，逐次確認 SDK 組織身分，並在每次操作結束時釋放 lease。不得將服務、租戶身分或 SDK entity 跨請求保留。

## 持久化及授權

各資料端先沿用已發布主表、正式主鍵及 Active 替代鍵。缺少可靠教會歸屬、同交易名額或冪等欄位時，只以協作目錄中的 D365 變更單提出旁表，程式在讀回前使用明確的合成 adapter 驗證行為。不得直接執行 D365 schema 寫入。每個建立／轉移交易須在伺服器端重新核對教會、Contact、原列 Lookup、RowVersion 及唯一鍵，未知提交只能用同一原鍵讀回。

## HTTP 與付款

所有 `/api/` 工作路由沿用 F6/F8/F3 的既有認證授權管線。`Program.BuildApplication` 組合測試使用 Host-local 假身份、時鐘、付款閘道及資料端，不重組簡化 middleware。付款 callback 僅驗簽後查同一商戶原單；完整 TWD 證據缺席時維持 Unknown。不得建立第二筆或提示重付，拒絕與取消實機只使用新建沙箱單。

## 整合及驗證

依序完成 G4-2 修正、G2-5、G2-6、G1-5、G3-2、G4-1、G4-2、G3-4，每包單獨跑定向測試、Release 建置、文件及位元組檢查，更新工作包報告與清冊，再按實作計畫同步合併。LiveGS2 測試限測試教會並逐列記錄原主鍵、前後讀回、併發結果和精確清理；外部資料或父 Action 尚未交付時列入第二輪待補，不以離線結果冒充實機驗收。
