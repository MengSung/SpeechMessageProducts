# 線 C 第五批合批 Published 讀回

- 時間：2026-12-13 10:13 Asia/Taipei (UTC+08:00)
- 組織：goodshepherd20（ec4d281b-bbe7-f111-8cce-00155d007916），D365 9.1.49.13
- 提交：7b53cb9d5
- 範圍：CR-B-011、CR-B-015、CR-A-010、CR-A-015、CR-A-017 的新表及非查閱欄位，只新增。
- Fresh export：d365\snapshots\goodshepherd20\20261213-014449-6005927-a05663a0f22046c5ae48dc88feea94cc\metadata.json，SHA-256 3140EFC3F2B67454D0B20751D050D72F6295612ACCD9C39F9049DFDBB4A5392F
- 線上計畫：artifacts\d365\goodshepherd20\20261213-014631-4748658-583a733bc94a4e34a1e55b2eaad4f6cd\schema-change-order-batch-plan.json，計畫 SHA-256 AD8E744EA57AED918B8BDCD6485A80AC52E53AD540A751932599429C90999CAD，操作前快照 SHA-256 3140EFC3F2B67454D0B20751D050D72F6295612ACCD9C39F9049DFDBB4A5392F。計畫 188 項，無 Update／Delete。來源單分布 B-011 16、B-015 11、A-010 32、A-015 99、A-017 30。
- Apply：artifacts\d365\goodshepherd20\20261213-014842-2781035-36856d32107d45e2af6344eaaedd3989。首次 182 Published、6 PendingIndex、missing=0，退出碼 3。原 apply 僅因首次讀回尚有 6 項 PendingIndex 回非零，未出現 SDK fault，故未重送 apply。
- 獨立唯讀 verify：artifacts\d365\goodshepherd20\20261213-015905-7496938-0f1e8c7548574ebc827b4326edba76dc，讀回 188/188 Published、missing=0、pending=0。逐項來源、欄名與 Metadata ID 在 artifacts\d365\goodshepherd20\20261213-015905-7496938-0f1e8c7548574ebc827b4326edba76dc\schema-change-order-batch-readback.json，檔案 SHA-256 68B8B8BD0947562289AA4A7F3B1F10288F665F6A9A4362F904A5D24D496D8CD8，回執內容 SHA-256 1A0B7CD32E087D067F1B68AF39ED53996F73AAB6881D9A59E681231B8A4161CB。
- After export：artifacts\d365\goodshepherd20\20261213-015905-7496938-0f1e8c7548574ebc827b4326edba76dc\after-metadata.json，SHA-256 D98E1A1E61C012060D8431013C9A863BABD0F0DA174E7C07DCDFDDEF7B1B1913。Active 鍵：A-010 new_ak_gs2offeringintent_business、new_ak_gs2offeringintent_merchant，B-011 new_ak_gs2versereceipt_operation。
- LiveGS2：artifacts\gs2-batch-resume-20261213\published-delta-fifth-final\tests_net10.0_20261213100227.trx，1/1 通過，零失敗／略過，TRX SHA-256 35B006509581EF66A948822AA3A78762372C8365FD2A0FAD7B040334AB99A21F。
- 方案封存：C:\ProgramData\SpeechMessage\evidence\gs2\solutions\2026-12-13\20261213-015455-6729299-4887315d7a5749568fe5306a85fd13f9。Core/UI 非受控方案及 metadata snapshot 已封存，Published metadata 前後相同。Receipt SHA-256 2198D8AFFBE7D45ACA9C553A7FB1AC1B789F84947D430835357FB0316D55C727，metadata SHA-256 D98E1A1E61C012060D8431013C9A863BABD0F0DA174E7C07DCDFDDEF7B1B1913。
- 排除 38 個不在固定補開白名單的 Lookup，未做 UpdateAttribute。相依鍵不建立。各單仍有 Lookup、Active 鍵或 adapter 契約待處理，不能標成整單完成。
- 測試：SchemaEngineTests 22/22；F12 外掛 269/269；文件守門 3,393/0。外部雙模型審查因供應商額度不足未完成。
