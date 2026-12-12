# G3-4 同工差勤 設計

## 邊界與資料流

沿G3-0七實體和GS-D7/D8預設，假別版本與唯一key冪等。請求/F9/audit與逐筆ledger同交易，附件置於wwwroot以外並限定簽核時段。線B blocked-date及calendar介面未合併先fake。

## 隔離與生命週期

所有請求資料限單次scope。穩定資料庫主鍵、唯一鍵及RowVersion提供權威與併發保證。集合完全驗證後才發布。假時鐘/fake/Host由單一測試案例擁有並確定Dispose；外部交易、附件及背景工作不得由request狀態逃逸。

## 故障策略

未知、逾時及取消不推論付款結果。未知保留原案並查原鍵。資料層未就緒時拒絕產品寫入；清理失敗保留可查異常，不跨教會補償。

## 2026-12-11 跨程序交易序列化補充（【暫定】）

CR-A-012 部分套用回執顯示三個新旁表已建立，但沒有任何 Active key 讀回，也沒有業務列寫入。現有 `ILeaveTransaction` 要先查重疊案單及同人假別額度，再於交易結束時送出異動。單靠最後的 `ExecuteTransactionRequest` 無法保護兩台主機各自查無資料後同時新增的 phantom race。

新增 CR-A-016 候選 `new_leavescopefence` 作為同一 D365 交易中的跨程序序列化記錄。最新候選採兩類 scope key。`tenant-month:<yyyy-MM>` 由教會及年月隔離，保護同月份申請、F9 決定與停班候選免於 phantom race。`balance:<SHA-256>` 以教會、Contact canonical GUID 與假別代碼產生，保護同一人同假別額度。申請及 F9 決定取得原案起訖涵蓋的每個月份 fence 與申請人額度 fence，停班取得相同教會年月 fence。資料端先讀每個 fence 與 RowVersion，再將排序後的 `IfRowVersionMatches` 更新、原案 CAS、明細／分錄及唯一 outbox intents 放在同一原子交易。任一競爭即全案回滾，重算沿原 request key 或 F9 approval ID。月份 fence 會序列化同教會同月的差勤寫入，需量測負載與同月 A/B 併發結果。

在 Active key、RequiredLevel、RowVersion、交易呼叫上限及 Published 欄位完整讀回以前，不得將 CR-A-012 placeholder 改為可寫 D365 authority。還須驗證 366 日最大請假範圍下，每一項明細、分錄、fence、通知及行事曆 intent 都可在產品承諾的同一交易邊界內提交；不能把超限拆成會留下部分業務結果的多次提交。

## 2026-12-12 10:15 Asia/Taipei (UTC+08:00)｜下一次線 C 預檢的差勤契約草案【暫定】

CR-A-012 延續線 C 已採用的 new_leavef9receipt.new_f9approvalid Lookup、new_requestversion String(19)、new_decidingcontactid Lookup，以及 new_leaveattachment 的 new_ownercontactid、new_storagekey、new_mime。定位兩項待同批核對的差異。其一，new_leaveoutbox 需選填 new_payload Memo(4000)，用途限有版本的任務投影，沒有附件內容、憑證與請假理由。其二，new_eventkind 保留 100000000／100000001／100000002 的既有語意，暫定只新增 100000003 無法服事日期投影、100000004 行事曆投影、100000005 結案通知。等線 C 下一次預檢時集中提交這份差異。

派送重播驗收：同次回呼兩次相同 operation、target、kind、原案及 payload，只允許一個 Create。相同鍵不同案或 payload 時必須在送出 ExecuteTransaction 前拒絕。既有 outbox 回傳錯教會、錯主鍵、錯 target 或 kind 時同樣零寫入。不同事件保留各自識別；測試取消、故障及回覆遺失時，原鍵可核對且租約已釋放。

F9 建卡仍需可恢復的教會級發行契約。既有 CreateOrRecoverAsync 限平台案件。先補可離線驗證的介面向量，指定穩定原 intent、原 F9 主鍵、核發權威、請假版次 CAS 與已核發但回覆遺失讀回，再依共用變更流程接資料端；憑證留在 F9 與核定發送端。第二關應有明確教會指派資料及權限，缺指派時不得由第一關代簽。
