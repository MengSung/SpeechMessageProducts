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
