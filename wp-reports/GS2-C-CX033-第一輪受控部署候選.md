# CX-033 第一輪受控部署候選

2026-12-06 Asia/Taipei (UTC+08:00)｜依 05 §5 第 2 點，GoodShepherd2Test 的既有 PreserveConfiguration 模式保留完全等值比對。新增顯式 ApplyCx033TrialValues 測試站選項，只接受既有公開檔的核定空配置或同一已核定候選，以及候選精確三欄值。固定版控 SHA 與站台 identity 必須由原部署工具核對。

僅 appsettings.GS2LaneA.json 可由已裝 SHA-256 E3566B3A06430868D71E9287DFD6C6C520A3DA027AABEA01951D407EE131DC2F 轉為候選 2F3791CA46AC52F2BDFD96933C2974F3CD9506AB73B9893798EC9A5B3844BF74。後者是核定 GoodShepherd2:Onboarding:Activation 的 TrialDays=30、RequireCardBinding=true、TrialAmountTwd=1。位元組釘選拒絕重複鍵、錯誤型別、其他值及多餘鍵。同一已裝候選允許重入，其他組態仍依原指紋相等。部署工具在切換前保全原 release 與 IIS 回復資訊，重讀完整前後指紋，保留原站集區、身分、憑證及私有 profile，回復後以原 SHA、Liveness、Readiness 三項驗證。原站公開檔不覆寫。

離線部署測試 44／44，包括精確 SHA、額外組態差異、缺檔、值與型別變造、回復指紋／Readiness 及原模式。回執 C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-cx034-20261206/cx033-checked.log。已完成整合守門、持鎖乾跑及部署讀回，證據附於下節。外部雙模型審查因供應商額度不足未完成，列第二輪。

## 受控部署讀回

2026-12-06 14:52 Asia/Taipei (UTC+08:00)｜正式整合 625db877035fa12e53b67fff34fd3585a651485e。在 420d93f8a 的同程式樹驗 Release 全方案 32 組 13,687 項，零失敗與略過；後續差異限進度及文件，文件、編碼、進度測試與 Chrome 渲染無紅色警告。

乾跑與部署皆啟用 PreserveConfiguration，已確認原站、原集區及身分、TLS 綁定與 profile 保全。公開設定指紋由 E3566B3A06430868D71E9287DFD6C6C520A3DA027AABEA01951D407EE131DC2F 變為 2F3791CA46AC52F2BDFD96933C2974F3CD9506AB73B9893798EC9A5B3844BF74。讀回 TrialDays=30、RequireCardBinding=true、TrialAmountTwd=1；Liveness／Readiness 通過，公開 Readiness=200。原 release 已由部署工具保全，deployed.txt 已更新，測試環境鎖已釋放。C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-cx034-20261206/cx033-live-deployment/readback.json，SHA-256 976D73600DF8392D7E36769FED5041A05539B951E1FB387F5C5D4FC69E292A2D。已通知線 A、B。
