# 線 B 第一輪補完續作

依 `C:\ProgramData\SpeechMessage\lanes\gs2\線B-第一輪補完-目標提示詞.md`，完成 G1-7、G1-6、G2-1、G2-3、G2-4、G3-1、G3-3、G4-5、G5-4 的產品資料層、Host／F4、AddLaneB 組合測試、可自辦 LiveGS2 與結案更新。每次續作先核對 lane-B 歷程、協助單、第二輪清冊、git status 與提交紀錄，按已提交 SHA 及測試／讀回證據續做。

只操作 `gs2/lane-b` 工作樹。不得接觸正式環境，不得發布 D365 結構，不得停用 `PushSafety:TestTenantsOnly`，不得使用外部 Gemini／Claude 審查。測試站 D365 與 LINE 動作須持各自核定鎖並以本輪清冊及自有前綴驗證、清理。遇缺失 owner 或契約依 05 §7 提【暫定】方案並繼續可行工作，只有 05 §6 不可逆動作才停止該步。

已知續作起點是 `3f9dcd1307656bf1f60e815930304fa6fc9b8272`，工作樹乾淨且與 `origin/gs2/lane-b` 相同。G1-7 仍為首個未完成包。最新報告顯示正式邀請兌換在單獨交易先耗用，後續用途 owner 尚未提供 MemberBinding 持久交易及 ProxyRegistration 的邀請綁定 LIFF 續作。不得用空處理器或部分 DI 測試宣稱完成。
