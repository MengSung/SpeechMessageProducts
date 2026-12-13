# 線 B 第一輪 Release 全方案守門

2026-12-14 06:27 Asia/Taipei (UTC+08:00)｜以線 B 提交 `aff5b64fd87344d16622e66026ae3a71b79d7098` 執行 Release 全方案建置與 27 個測試專案安全入口篩選。32 份成功 TRX，總計 16,877 通過、42 略過、0 失敗。彙總證據 `C:/ProgramData/SpeechMessage/evidence/gs2/first-round/lane-b-release-aff5b64f-20261214-final-summary.json`，SHA-256 `243E13326B497431EE147AF0C9A9D4F1F992A79A5DA5057AD6FD5A42020D8CF1`。

Release 建置 0 錯誤、71 警告。警告包括既有 `Microsoft.AspNetCore.Mvc.NewtonsoftJson 10.0.0` 的 NU1903 高嚴重性弱點提示，未在本次範圍內變更相依套件。`SpeechMessage.Invoicing.MofGateway.Tests` 首次因未提供核准的測試資料庫設定，在建立資料庫前有 6 項初始化失敗；改用 `EInvoice_LaneB_Test` 後 99／99 通過。測試完成後 LocalDB 回到停止狀態，摘要記錄無測試資料庫殘留。PluginPackaging 首次指定錯誤測試路徑時由安全入口在測試啟動前拒絕，改用核准 `tools` 路徑後通過。

文件說明檢查 3,420 檔、0 失敗；本次差異編碼檢查 2 檔、0 問題；方案清冊核對 65 個專案、27 個測試專案、無重複。這是本機 Release 守門，不代表外部雙模型審查、LiveGS2 或各包業務實機全部完成。外部雙模型審查因供應商額度不足未完成，未標記為通過。第一輪仍進行中。