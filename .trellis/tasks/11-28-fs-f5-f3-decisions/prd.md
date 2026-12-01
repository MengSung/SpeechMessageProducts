# FS／F5 決策執行與 F3 承接需求

## 目的與授權
落實使用者指定的 2026-11-28 22:05 Asia/Taipei (UTC+08:00) 兩則 Claude 決策。唯一順序為 F5 離線守門與合併 → FS 修正與實機 → F3 實機。F7 歸線 B；F9 依 claim-F9.lock 原子認領。本計畫僅接續共通層 1.3，不啟動 G1，不接觸正式組織、正式 Channel 或金流。

## 已確認事實
- 決策來源：C:/ProgramData/SpeechMessage/lanes/需要你協助.md 第 1、2 列；02A §13、§14。
- 整合工作樹 HEAD a1eebc7b38142e33a5b2880dd475c40c370c4789；本輪開始有七份既有未提交修改，包含無關 Sol 6.2 任務及三份 1.3 規劃文件，保留原貌。
- cl/lane-a 位於 C:/ProgramData/SpeechMessage/worktrees/cl-lane-a-fs-rebase-20261128，HEAD a88f8c712473a5149b6dd38aade49d9f01df37ab。線 A 原有對話正在進行相同目標，21:57 狀態記錄修後 F5 全方案 session79929 尚待完成；不能使用更早的 10178 或 10202 結果冒充修後守門。
- 線 A 目前另有未提交 F5PushLiveJournal.cs 與測試；此處只讀，不接手或修改這些檔案。
- node-differences.json SHA256 396C976BF0576B9F62C97AC31AE4CE19E242B50815F960A84F0B90E47ED1F88F。四個 observation 分別為 Published／Unpublished × account 28／new_role 27，共 110 筆；全部歸屬 new_new_testinvite_new_tenant 與 new_new_testinvite_new_role。
- 110 筆涵蓋 28 種相對路徑。若白名單僅列 AssociatedMenuConfiguration 子樹、IsCustomizable 子樹、CascadeConfiguration.Merge，另有 40 筆／10 種路徑未涵蓋，必須逐一分類與精確限制，不可直接忽略整棵新關聯。
- 原完整 baseline 不存在；來源檔 fullOriginalBaselineAvailable=false、canAuthorizeThirdApply=false 為原診斷結論，保留原檔。22:05 新授權以「三表當前兩來源相等＋差異僅兩關聯」替代本次接續證據，不冒充恢復原基準。
- 目前工作階段指示固定規劃；本任務僅建立規劃與唯讀證據，不執行 task.py start、合併或 apply。

## 必要需求與驗收
1. F5：取得同一修後程式內容完整守門及外審證據，文件、編碼與進度測試通過，合併鎖內核對整合新提交後快轉、推送並讀回遠端 SHA；目視截圖不擋合併。離線完成與實機待補分開。
2. FS 差異歸屬：fixture SHA 先核對，四份 observation 的來源、父實體、正式關聯 ID、邏輯名稱與計畫一致；無非計畫關聯、欄位、表單或標籤混入。原證據只含型別與路徑，不能虛稱已驗 scalar 實值。
3. 新 lookup：分層清單／寫入候選明列 account（及 contact）主實體 Merge=Cascade。保持 legacy schema／原指令相容，不對既有關聯送通用更新。
4. Guard：僅本次計畫新建、原 baseline 不含且綁定 SDK 正式回應 ID 的關聯接受精確伺服器補值；保留其他舊節點逐值、型別、身份、兩端及容量驗證。已明列值遭改、未知屬性、非計畫關聯、舊標籤／表單漂移皆拒絕。
5. 完整 baseline：首個 SDK 寫入前 CreateNew 寫完整 guard baseline、flush(true)、關閉，重新讀回驗 SHA 及組織／計畫綁定。寫入／flush／重讀／SHA／容量／路徑任何失敗都必須零 SDK 寫入；不能以現有 before-metadata.json 的縮減投影替代。
6. TDD：真 fixture 重建合成 SDK 回應先 RED 再 GREEN；另包含既有關聯同路徑、額外節點、非預期 cascade、正式 ID 重複／替換、組織切換、兩來源同時漂移、基準保存故障、取消與資源排空。
7. FS 守門及新計畫完成後，唯一 owner 消耗特別第三次 goodshepherd20 apply；成功 verify 後依序 construction、association，每組先持鎖、認身分與保存完整 baseline，再 apply／verify。禁止重放舊計畫與重複消耗額度。
8. FS 成功後進入 F3 真機；以真 catalog、三測試組織與 T01／T02 驗身分、隔離、槽位／Channel 與清理。仍未實作的 F5 live 入口不得冒稱已驗。
9. 90、線 A 狀態與報告由原 owner 記錄可見台北時間、SHA、實機限制；F7 不由本任務改寫，F9 只在有空且成功原子認領後處理。

## 範圍外與待決策
不修改無關模型能力設定、既有未提交檔、線 B 所有檔、正式環境與封存計畫。產品需求已清楚，不重問既有授權；本對話尚需完成規劃審閱後才能進入執行，原線 A 仍可依它的既有執行狀態續跑。
