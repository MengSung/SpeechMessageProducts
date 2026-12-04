# C-031 SQL 一致性檢查

2026-12-04 16:03 Asia/Taipei (UTC+08:00)｜WIP `5267b958d820e3f7a4f0bec3d69a734740141f48` 保全 Git 列出的 56 個逐檔路徑。驗證 D365APP01 主機身分後，持 `test-env-d365.lock` 及三組織的部署互斥檔案控制權，確認無部署寫入進行中。四次連線依序送至主機本地 SQL Server。

| 資料庫 | 開始（Asia/Taipei） | 結束（Asia/Taipei） | 結果 |
|---|---|---|---|
| goodshepherd20_MSCRM | 15:57:48.828 | 15:57:48.906 | 登入拒絕，DBCC 未開始 |
| construction_MSCRM | 15:57:48.938 | 15:57:48.985 | 登入拒絕，DBCC 未開始 |
| association_MSCRM | 15:57:49.000 | 15:57:49.031 | 登入拒絕，DBCC 未開始 |
| MSCRM_CONFIG | 15:57:49.047 | 15:57:49.094 | 登入拒絕，DBCC 未開始 |

SQL errorlog 對四次嘗試均記錄 `18456`、嚴重性 14、狀態 5，找不到所提供名稱的登入。四庫一致性結果仍待驗。操作鎖已釋放，GS2-C-PHASE9-ENV-001 繼續有效，登入途徑記於 GS2-C-C031-SQL-001。

四份完整命令輸出及起訖時間保存在 `C-031-20261204-155748`。SQL errorlog 從 D365APP01 以唯讀共享檔案控制代碼取完整快照，解壓驗得 704,167,460 bytes。壓縮檔 SHA-256 為 `A78983F931B3BF16B1F8B0D67025D113852ACC39717372A93558859E63C15084`。各檔雜湊列於同目錄的 `SHA256SUMS.txt`。

C-030 依使用者選 A。第一批以現有內容執行，三組織等值讀回仍待完成。通過後再啟動第二批，新增 CR-A-005 的付款意圖與 CR-A-004 的 account 欄位和替代鍵。CR-A-004 的同名 Lookup／字串差異由 GS2-C-CR-A004-TYPE-001 待決。

2026-12-04 18:25 Asia/Taipei (UTC+08:00)｜重新查閱協助單及 Claude答覆.md，C-031 仍為最新回覆，未取得 SQL 維護身分。重新驗證四份登入嘗試及 SQL errorlog 完整快照的 SHA-256 均相符。D365 寫入繼續維持要停，正式讀回交接仍以四庫零一致性錯誤為前置。

2026-12-04 19:25 Asia/Taipei (UTC+08:00)｜使用者取消 C-031 的 DBCC CHECKDB 與 SQL 登入，改為唯讀 Windows 事件及 SQL errorlog，接著透過 SDK verify。G1-0b 與第二批只限 goodshepherd20。construction 的部分套用及剩 130 項計畫保留，association 維持原狀，兩組織的同步延至各自產品開工前。 2026-12-04 15:46–19:19:26 台北時間。本機唯讀證據顯示 Application 記錄 9,022 筆嚴重性 25，System 為 0 筆。SQL errorlog 記錄 18,044 筆相符行，錯誤碼皆為 2905，最新為 19:19:25.680。goodshepherd20 的 SDK verify 19:22:08–19:24:10 回 0。環境檢查有嚴重性 25，故維持要停。 證據 G1-0b-health-20261204-191926/D365APP01-log-window.json，SHA-256 0EF4684657CF4EAE9015A61280B443076181D9A0D37FC59297B9DEEE67EA1769。G1-0b-health-20261204-191926/goodshepherd20-verify.log，SHA-256 2877D3AB7717B08EE7D025B93FA780020AC2FB5F443538CD7819646781FBEC17。
