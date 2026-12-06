# CX-033 第一輪受控部署候選

2026-12-06 Asia/Taipei (UTC+08:00)｜依 05 §5 第 2 點，GoodShepherd2Test 的既有 PreserveConfiguration 模式保留完全等值比對。新增顯式 ApplyCx033TrialValues 測試站選項，只接受既有公開檔的核定空配置或同一已核定候選，以及候選精確三欄值。固定版控 SHA 與站台 identity 必須由原部署工具核對。

僅 appsettings.GS2LaneA.json 可由已裝 SHA-256 E3566B3A06430868D71E9287DFD6C6C520A3DA027AABEA01951D407EE131DC2F 轉為候選 2F3791CA46AC52F2BDFD96933C2974F3CD9506AB73B9893798EC9A5B3844BF74。後者是核定 GoodShepherd2:Onboarding:Activation 的 TrialDays=30、RequireCardBinding=true、TrialAmountTwd=1。位元組釘選拒絕重複鍵、錯誤型別、其他值及多餘鍵。同一已裝候選允許重入，其他組態仍依原指紋相等。部署工具在切換前保全原 release 與 IIS 回復資訊，重讀完整前後指紋，保留原站集區、身分、憑證及私有 profile，回復後以原 SHA、Liveness、Readiness 三項驗證。原站公開檔不覆寫。

離線部署測試 44／44，包括精確 SHA、額外組態差異、缺檔、值與型別變造、回復指紋／Readiness 及原模式。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-cx034-20261206/cx033-checked.log。尚待同一整合版守門、持鎖乾跑及部署讀回。外部雙模型審查因供應商額度不足未完成，列第二輪。
