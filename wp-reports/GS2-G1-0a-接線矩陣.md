# GS2 G1-0a 接線矩陣

更新：2026-12-03 22:55 Asia/Taipei (UTC+08:00)
工作包：G1-0a
狀態：接線盤點完成；尚未部署至 LiveGS2。

| 能力 | 1.5 位置 | 2.0 端點／入口 | 負責包 | 缺口與界線 |
|---|---|---|---|---|
| 出席 | `SpeechMessageProducts.GoodShepherd.Core/Attendance/`；好牧人 1.5 Webhook／LINE handler 位於 `SpeechMessageProducts.GoodShepherd.Hosting/Webhooks/` | 尚無 G1 路由；由線 B 的 `IAttendanceQuery` 與後續出席包提供固定入口 | 線 B G2-1、G2-3；線 C G2-2 結構 | G1-0a 僅建立三線 map 入口；2.0 尚未接出席查詢或寫入端點。正式路徑依負責包公布，不在本包猜定。 |
| 課程 | `SpeechMessageProducts.GoodShepherd.Core/Lessons/` | 規劃中的 `CourseAdminEndpoints`、`CourseEnrollEndpoints`，HTTP 固定路徑尚未在工作包條文指定 | 線 A G2-5；線 C G2-0 結構 | 2.0 尚無課程 API 或 LIFF 頁面；課程定義、報名、併發名額與付款流程留待 G2-5。 |
| 收費 | `SpeechMessageProducts.GoodShepherd.Core/Fees/`；共用付款核心在 `SpeechMessage.Payments/` | 尚無 G1 收費 endpoint；G2-5 課程付款回呼與 G2-6 奉獻付款回呼將接既有付款介面 | 線 A G2-5、G2-6；線 C G2-0 結構 | 2.0 尚無產品收費 API、訂單或回呼 handler；任何未知結果處置須沿用永久付款結果判定契約。 |
| 奉獻 | `SpeechMessageProducts.GoodShepherd.Core/Fees/` 與奉獻領域資料模型；既有產品流程由 `SpeechMessageProducts.GoodShepherd.Hosting/` 組裝 | 規劃中的 `OfferingEndpoints`、`OfferingCallbackHandler`、`ReconcileEndpoints`、`ReceiptEndpoints`，固定 HTTP 路徑尚未指定 | 線 A G2-6；線 C G2-0 結構 | 尚無 2.0 奉獻入口、核銷及年度收據流程；不得將舊費用資料直接視為平台訂閱資料。 |
| QR 產製 | `SpeechMessageProducts.GoodShepherd.Core/QrCodes/`；Host renderer／worker 位於 `SpeechMessageProducts.GoodShepherd.Hosting/QrImages/` 與 `Webhooks/` | 目前 2.0 只有 F7 公開 Logo 路由 `/assets`；業務 QR 入口尚未接入 | 線 A 依引用功能包處理；G1-0a 無業務行為 | F7 Logo 代管不是 QR 產製。舊 QR handler、儲存與佇列尚未接到 2.0，不在本骨架啟動 1.5 worker。 |
| Webhook 訊息處理 | `SpeechMessageProducts.GoodShepherd.Hosting/Webhooks/`；共用原始本文驗簽、queue 位於 `LineMessagingProcessor.AspNetCore/` | 教會 Channel 固定入口 `/webhook`；音訊科技 OA 固定入口 `/webhook/speechmessage` | G1-0a 建 dispatcher；G1-1 建 `/webhook/speechmessage`；其他教會訊息由各線註冊 handler | G1-0a 接入依優先序與前綴分派的 queue dispatcher，保留 F9 scoped fallback。尚未加入教會業務 handler；空 queue 不回覆或推播。產品識別名依 C-018 使用 SpeechMessage。 |

盤點依 01A G1-0a 指定能力清單及方案現有 1.5 Core／Hosting 目錄。目錄存在只證明程式落點，不代表部署資料或實機行為已驗收。G1-0a 沒有新增 D365 結構或存取 D365、SQL、LINE、金流。
