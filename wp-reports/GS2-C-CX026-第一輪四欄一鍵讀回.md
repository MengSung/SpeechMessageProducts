# CX-026 第一輪四欄一鍵讀回

2026-12-06 14:40 Asia/Taipei (UTC+08:00)｜goodshepherd20，CR-A-007／CR-B-003。當輪十項計畫通過，只新增四欄、一鍵及將它們納入原方案。C-037 鎖內前置 9-trial-stage verify=0，磁碟 96.67%，SQL errorlog／Windows 的 823、824、605 皆為零。套用來源 cfa1267e362186c25fcfaa8ebb6bb024c11d08ab，計畫內 SHA-256 59DC80336E4D86962043BBE5922DF38BA754C8A05427F0009E149005552BCB9E。

| 已發布結構 | 主鍵或精確語意 |
|---|---|
| contact.new_gs2linebindingkey | 7d40c75a-3ef1-f111-8cd3-00155d007916，字串 64，啟用欄位稽核 |
| contact.new_ak_gs2linebinding | 8940c75a-3ef1-f111-8cd3-00155d007916，Active，唯一一欄 new_gs2linebindingkey |
| new_memberinvite.new_redeemoperationid | 7f40c75a-3ef1-f111-8cd3-00155d007916，字串 36 |
| new_memberinvite.new_redeemersubjectdigest | 8040c75a-3ef1-f111-8cd3-00155d007916，字串 64 |
| new_memberinvite.new_channelid | ee936132-7f95-49d3-92e7-72975f54e3a9，Lookup 精確目標 new_linechannel |
| new_memberinvite.new_channelidname | afdbb6c2-1771-42e4-a9fa-5bcd1eb6bbf1，D365 產生的唯讀顯示欄，字串 100 |
| Lookup 雙端關聯 | 8240c75a-3ef1-f111-8cd3-00155d007916，正反投影同一正式 ID |

套用於 14:29 在顯式 PublishXml 前以 InvalidDataException 回 1，首輪唯讀 verify 回 1。SDK 14:35 的已發布與工作中投影隨後相同，14:40 的 9-binding-invite、9-trial-stage verify 皆回 0，Active 鍵及原方案納入由現行定義精確核對。前後通用只新增測試通過 1／1。三關聯端點原基準的既有元件零移除、零修改，只有五組集合計數新增。完整組織匯出沒有新增實體；明列四欄、一個衍生欄、雙端 Lookup 及一鍵。Contact 兩個新增的顯式方案元件，其餘邀請欄由既有原表方案根包含。readback 記錄 C:/ProgramData/SpeechMessage/evidence/gs2/M2/r1-cx034-20261206/cx026-live-apply-20261206-142333/readonly-verification.json，SHA-256 DEEFB185CE76F6136162DCB39F1D44872D587FFFF82627333449A5AE22C167D1。

兩份完整匯出 SHA-256 分別為 DBE85FA7BB01A9197FF4B02869F1163C8A46FD0A01190529036132BDA3C298A5、B230867722540151C6DAD53F7C58E27581C3605DDF01055D0A0A7758756DEE36。三端點兩種 wire SHA-256 都為 DDEBC3A8107A306211F7F127D5183B8828C0C84C6E341FA2DAB5B9D51B4A868F。例外位於護欄驗證新欄序號。邀請表原最高 52，建立順序實際為 53、54、55 及衍生 56，原護欄把首三欄視為 10000 起的欄型。離線重播與修正獨立於實機讀回。本輪沒有重試 apply、沒有送顯式 PublishXml、沒有登入 D365 SQL，另兩組織未操作。

結構證據已通知線 A、B。CX-024 原事件四項同交易、有效角色及一次稽核尚無具名實機。外部雙模型審查因供應商額度不足未完成。

## 發布護欄回歸與整合守門

2026-12-06 15:23 Asia/Taipei (UTC+08:00)｜以首次實機取得的精簡純值重播原 InvalidDataException，修正固定 CX-026 四欄按寫前最大欄序號推進，Lookup 恰可有一個長度 100 的名稱欄並驗兩來源正式 ID。五項回歸同時驗合法增量、跳號、衍生長度、既有稽核及關聯設定漂移。正式資料未重試套用。並行部署套件歷史 Windows 檔案鎖測試兩次時序失敗，單案通過；以完整類別串行重新驗部署套件 3,645／3,645，TRX SHA-256 49FEDDBC5BF9794F214A2FDE5DC0ACAE589BBF53C79189FADDC39936D575D1F1。整合候選 ebf3dae3a 的全方案 Release 32 組 13,702／13,702，Python 28／28，計數回執 SHA-256 9B645C284B32C52DC900F540F1EDB1FE9E119CA3F260223A9846D8F1C98AC370。外部雙模型審查因供應商額度不足未完成。
