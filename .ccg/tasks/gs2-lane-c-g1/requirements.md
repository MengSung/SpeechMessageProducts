# 好牧人 2.0 線 C G1 階段需求

## 目標

在 `gs2/lane-c` 依核定好牧人 2.0 計畫完成 G1-0b、G1-8、G2-0，準備 M2 彩排，並使線 C 狀態到達 G1 階段完成。

## 硬性限制

- 線 C 是唯一可寫 D365 結構的線；唯一入口為 `SpeechMessage.Dynamics.Deployment`。
- D365 只新增，只允許 `goodshepherd20`、`construction`、`association`，正式環境、`goodshepherdback`、直接 SQL、畫面手改、PublishAllXml 與 Plugin Registration Tool 均禁止。
- 依使用者 2026-12-04 核定，G1-0b phase 9 驗收、交接及第二批只在 `goodshepherd20`。`construction` 保留部分套用及其剩餘 130 項計畫，平台結構與 `association` 按各產品開工安排補齊。G2-0 phase 10 限 `goodshepherd20`。
- 依 19:50 核定，GS2-C-PHASE9-ENV-001 限制所有 D365 寫入。goodshepherd20 的唯讀讀回已交接 A、B。
- 每批依 02 §7 十步取得鎖、前後匯出與 SHA-256、plan/apply/verify/LiveGS2、差異檢查、紀錄與放鎖。
- 匯入全批驗證再交易寫入，限 2 MB 與預設 1,000 列，原始檔處理後釋放；跨教會參照拒絕；同名不同穩定 ID 保留。
- G2 legacy 回填只能補空值、不刪除、不改寫既有非空資料並記錄筆數。
- 所有 C# 檔案繁中檔首說明與 XML 文件；UTF-8 無 BOM、CRLF、末尾 CRLF。
- 不把離線驗證寫成實機驗證；不記錄連線字串、帳號、權杖或完整個資。

## 驗收

- 三個工作包按序合併，每包報告、90、線 C 進度資料與 D365 操作紀錄齊全。
- 計畫具名測試、全方案守門、隔離、文件說明、編碼檢查與所需雙模型審查通過，無未處理 Critical／High。
- M2 依 03 §6 完成部署、備份、測試教會、範本資料、資源基線與彩排腳本。
- `lane-C.md` 寫「狀態：階段完成（G1）」。

## 未決範圍

已依變更單完成 CR-A-004、CR-A-006 的快照規劃。CR-A-005 的取消狀態與 TWD 持久精度待 GS2-C-CR-A005-PERSISTENCE-001 核定。外部雙模型審查因供應商額度不足未完成。
