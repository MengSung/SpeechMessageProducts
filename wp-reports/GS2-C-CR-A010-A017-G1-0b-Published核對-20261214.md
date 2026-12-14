# 線 C｜CR-A-010／CR-A-017 Published 核對與 G1-0b 狀態自評

2026-12-14 10:40 Asia/Taipei (UTC+08:00)

## D365 只讀預檢

- 組織：`goodshepherd20`，Published metadata 共 657 個實體。
- 前置 fresh export：`d365/snapshots/goodshepherd20/20261214-022247-2102817-f7e3ddecf1e444289201df8b38d6d9ed/metadata.json`，SHA-256 `B0C2D580ED02961299AE924AF6DE05C3772140307970F70A8A4A6CD453EA39BB`。
- 後置獨立 export：`d365/snapshots/goodshepherd20/20261214-022802-1075181-a68742c7738649a788113782f0e91670/metadata.json`，SHA-256 同為 `B0C2D580ED02961299AE924AF6DE05C3772140307970F70A8A4A6CD453EA39BB`。
- 合併 plan 來源為 CR-A-010 與 CR-A-017，操作數 0、Pending key 0。plan 檔 `artifacts/d365/goodshepherd20/20261214-022504-2295843-acc5cdd1496f428593cedb30027ba038/schema-change-order-batch-plan.json`，檔案 SHA-256 `32A1E7F32E6B9D5F99B00E69ED84029210AAD9D1636E74BE52943F39C641C0BE`，內含 plan SHA-256 `B8683B7456FEFA3A1152CE604DF067C90D80FAD6786532A131F8EE21374495C8`。
- 線上 plan 後新鮮匯出與 plan before 位元相同，Published 離線重播為 operations=0、missing=0、pending=0。讀回檔 `artifacts/d365/goodshepherd20/20261214-023002-1812337-0bdffb82497b49ab986c2e758dbee53a/schema-change-order-batch-readback.json`，SHA-256 `B1E3D150E85A5F9BB1BA6A27E5BED204AFC13BDA55B1EE8BDB8301ABEE284C17`。
- 本輪沒有 apply、UpdateAttributeRequest 或其他 D365 寫入。零差異項目不重套。

## 來源逐項結果

- CR-A-010 清冊列出的 9 個 Lookup 全部存在且 Audit=true。`new_gs2offeringintent` 的 `new_ak_gs2offeringintent_business` 與 `new_ak_gs2offeringintent_merchant` 均 Active。`new_gs2offeringcashdraft` 的 `new_ak_gs2offeringcashdraft_operation` Active。
- CR-A-017 清冊列出的 3 個 Lookup 全部存在且 Audit=true。`new_quotaoutbox` 的 `new_ak_quotaoutbox_threshold` Active，欄位集合為 `new_monthid`、`new_tenantid`、`new_threshold`。`new_gs2operationssnapshot` 的 `new_ak_gs2operationssnapshot_platform` Active，欄位為 `new_platformaccountid`。
- 現有來源支持的是 CR-A-010 九個 Lookup、CR-A-017 三個 Lookup，不支持「CR-A-010 尚缺 38 個」的欄位歸屬。過往協作記錄中的 38 是多張來源單合計的待辦／非舊白名單數，不能直接當作 CR-A-010 的新增清冊。這次未將其他來源單的欄位挪入 A-010／A-017。

## G1-0b 狀態判定

- 依 2026-12-13 15:57 定義，本包 goodshepherd20 自有範圍有 C-020 `new_menuset` 四欄替代鍵寫入、讀回與精確清理回執，SDK 矩陣 43／43；證據 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/lane-c-closure-evidence-20261206-045057/verification.json`，SHA-256 `F4E1B7A9DF0933222F61B686853FC8589656B888F7B4152FDEA2DA6823747BBB`。其中 C-020 子回執 `C:/ProgramData/SpeechMessage/evidence/gs2/G1-0b/d365/phase9-cr-reconciliation-20261205-184158/receipt.json`，SHA-256 `FE42A543D13A952A1289A964DB87B889BB15E9FB16FF60386835EC0ED60D0CEB`。
- G1-0b 維持「實機待補（已接 D365）」。construction／association 同步、Host 歷史純值缺檔及外部審查依既有範圍列第二輪 R2-C-001～003，不阻擋此狀態。

## 結論

CR-A-010／017 本輪沒有可新增操作，未寫入 D365。請線 A 對照實際阻擋 G2-6 的 38 欄原始清冊，補上來源單號、實體、欄位、型別、目標及必要鍵；確認正確來源後再安排合批。線 C 續做 F12 父 Action V2 與 CR-A-016 的離線工作，並保留 18:00 時限及外部雙模型審查未完成狀態。

## 2026-12-14 11:37 Asia/Taipei (UTC+08:00)｜新鮮合批 Published verify

- 依部署 CLI 對 CR-A-010、CR-A-017 重新執行 goodshepherd20 線上合批 plan，來源 2、操作 0、Pending key 0。Plan SHA-256 `9525C966FC1209071322F46A3BE7E2148BC89EFA6DCBD961187F0E820B333B7F`，計畫檔 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-033212-3732675-3a6c89d8d0a64c7f85c10861256b7e0d\schema-change-order-batch-plan.json`，檔案 SHA-256 `1B94C5E597F3D46C007964F4B152F15915DEFD220B057C0620DE0EB8DE0ECE14`。
- 同一計畫 Published verify 0 operations、missing=0、pending=0。讀回檔 `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-033528-6175673-7b1f7a7917cb4474b0f7d86dff58e617\schema-change-order-batch-readback.json`，檔案 SHA-256 `806D21FC9F5314005E5679C7F9912C79B5AD61D12E80C79C9EFE807A5A336C8F`，內含 ReadbackSha256 `9FDF9DAED170DC60E4261F52ACC34C548B41180258811F86A2C504E85D869AB2`。After metadata `D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\artifacts\d365\goodshepherd20\20261214-033528-6175673-7b1f7a7917cb4474b0f7d86dff58e617\after-metadata.json` SHA-256 與 before 相同，皆為 `B0C2D580ED02961299AE924AF6DE05C3772140307970F70A8A4A6CD453EA39BB`。
- 本批沒有 apply 或 Lookup 稽核更新。CR-A-010 候選清冊具名 9 個 Lookup、CR-A-017 具名 3 個 Lookup，均 Published 且 Audit=true。A-010／A-017 所列五把 Active key 已由前一份同 SHA Published 逐欄核對。線 A 的 07:51 離線提示「A-010 缺 9 個 Lookup」與本次同 SHA Published 結果不一致，請線 A 對照原 gate 欄名。
- 「CR-A-010 尚缺 38 個 Lookup」仍無逐項來源清冊；目前 A-010 schema 只定義上述 9 個 Lookup。這 38 項不能歸入 A-010／A-017，需線 A 提供來源 CR、實體、欄名、型別、目標、RequiredLevel 及相依鍵後，再排下一批。未收到清冊前不新增臆測欄位、不 apply。
- G1-0b 自評不變。goodshepherd20 自有結構寫入、讀回與精確清理證據已在 10:40 回執核對，狀態維持「實機待補（已接 D365）」。construction／association 依 12/06 決定留第二輪 R2-C-001～003。

2026-12-14 14:11 Asia/Taipei (UTC+08:00)｜更正。38 個 Lookup 的來源為線 C 12/13 10:17 第五批通知。線 C 已按原始合批清冊逐一核對，18 個原已建，20 個由 CR-A-015、CR-B-011 完成補建。38/38 Published Audit=true，解除向線 A 索取清冊的請求。完整回執 D:\音訊科技產品\系統平台\SpeechMessageProducts\.worktrees\gs2-lane-c\wp-reports\GS2-C-12-13合批38個Lookup現況與下一批清冊-20261214.md SHA-256 87D7362B86FA2829FC5117C37DB264B23882924FA56B0B94D71977C46DEB1D69。
