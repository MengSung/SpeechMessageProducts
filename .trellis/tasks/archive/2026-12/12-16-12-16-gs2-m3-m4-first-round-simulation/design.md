# 技術設計

以獨立線 B 工作樹作業，整合 SHA `520f20402e8c23a81a2457548c52ab54d8bc940f` 為起點。不得操作共享整合工作樹或更改遠端整合分支。

每個工作包先比對線 C 最新 Published metadata 快照，再透過 Deployment `test-tenant create` 建立本包分配區間中的一個教會，LiveGS2 僅在具備正式 adapter、Published 欄鍵一致且同交易範圍足以證明本輪所有權的案例中執行。清理使用原 CLI manifest，依回執確認 account 和所有子列屬於本輪，測後重讀為零。不同工作包分開建立與清理，避免跨包資料影響。

Host 使用 `Program.BuildApplication` 的正式組合根及本地 loopback Kestrel，將 goodshepherd20 的 Dataverse manager 注入 Host。排程以無外部持久化的單案替身避免 F4，LINE gateway 只允許本機合成回應且不得送出網路請求。F12、手機、跨包 F4／F9 均保留第二輪。必要的同交易 fence 只可由測試案例私有建立，且必須綁定本輪帳戶、Contact、來源、資料列主鍵及 RowVersion。

M3 關懷建立與自動結案在缺同交易來源／出席權威時維持拒絕。M4 行事曆若 Published metadata、提醒派送欄鍵或正式 authority fence 不符，則保留拒絕結果並記錄阻擋缺陷，不能透過放寬 schema gate 取得成功寫入。M4 F4／F9 同案 24／48／72 小時流程明確列第二輪。
