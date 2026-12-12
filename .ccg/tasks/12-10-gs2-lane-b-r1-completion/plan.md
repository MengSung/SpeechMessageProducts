# 執行計畫

1. 以 `lane-B.md`、協助單、第二輪清冊、分支狀態及已提交回執確認第一個未完成項。
2. 續作 G1-7，先補齊可離線證明且不削弱交易、授權、原事件重送及 Host fail-closed 的工作；記錄尚缺的權威接點與暫定方案。
3. 按目標順序檢查 G1-6、G2-1、G2-3、G2-4、G3-1、G3-3、G4-5、G5-4。可安全完成的資料層、Host／F4 與組合驗收逐包實作、測試、記錄及提交；無權威 owner 的寫入保持關閉。
4. 每包完成後同步報告、90、線 B 進度資料及第二輪待補清冊，使用繁體中文提交訊息並讀回遠端 SHA。
5. 最終以同一版執行要求的 Release、檔案說明、編碼及方案守門。全包條件未滿前，lane-B 維持進行中，不宣稱第一輪結案。

## 2026-12-11 執行檢查點

- G1-7 依 05 §7 登錄用途同交易續作【暫定】提案，維持邀請入口 fail closed。
- G1-6 本輪 F8 曾通過，但 `new_tenantsetting` 執行期 metadata 缺 Active key；已精確清理臨時 assignment，等待線 C 對帳，不重試牧養寫入。
- G2-4 更新年度 Active key 欄序 gate，Release 8／8。
- G3-1 新增三實體 UserOwned／Audit／RowVersion 負向驗收，Release 13／13。
- 外部雙模型審查因供應商額度不足未完成，按既有指示不呼叫、不標通過。
## 2026-12-12 G2-1 代登

- proxy_authority 僅建立 Web/Daily/D365ProxyAttendanceAuthorityFenceReader.cs 與 Web.Tests/Daily/D365ProxyAttendanceAuthorityFenceReaderTests.cs。建構子採 IHttpContextAccessor、LiffOptions、IChurchClock、Func<LiffActor,LiffIdentity?>。主線負責 F6 resolver 與 DI，新增 Tenant、ChannelSlot、Channel、LeaderRole、PastoralNode 五種 fence，共十種。授權不足拋出 ProxyAttendanceDeniedException。
- proxy_tests 僅建立 Web.Tests/Daily/D365ProxyAttendanceWriterTests.cs，十種 fence 以 Enum.GetValues<D365ProxyFenceKind>() 產生，audit 回讀含 statecode 0。proxy_schema 負責稽核結構與測試。
- 主線負責週列與代登稽核同交易，測試集中由主線安全入口執行，各分工均只離線編輯，外部審查暫停。
