# CR-B-005　CX-035 既有欄位與精確回收初判

承接線 B 2026-12-06 13:05 Asia/Taipei (UTC+08:00) 的 D365 變更單。組織、教會及 Channel 限 goodshepherd20／g201／T01。線 C 沿已發布匯出、候選來源與前一份唯讀交接核對，供線 B 的 01 §3 共用審查。尚無可執行的實機寫入或清理變更。

| 已證明的結構 | 能支持的用途 | 尚需證明 |
|---|---|---|
| new_ak_approval_event：new_subjectentity、new_subjectid、new_tenantid、new_type；new_approval 有 RowVersion、new_status、new_decidedby、new_decidedat | 同原草稿唯一 F9，CAS 保存原審核決定 | 原簽章事件、同案同版明選、決定與其他四筆結果是否同一交易 |
| new_ak_memberdraft：new_lineuserid、new_tenantid；草稿有 RowVersion、new_approvalid、new_contactid、new_draftstatus 與已啟用稽核的 new_payload | 同教會本人草稿、雙向 F9、Contact 和終態；候選 v1 有原 ChannelId 和 OperationId | 已部署 writer 的權威、受限寫入者／稽核來源、已審選擇版次的保存與碰撞重播 |
| Contact 有 RowVersion、new_lineid 及 parentcustomerid | 以正式 Contact 主鍵與教會、LINE 橫向核對 | 明選既有／明示新建的同交易建綁與唯一性 |
| new_ak_auditevent：new_eventid、new_tenantid | 原事件唯一的業務稽核列 | 稽核由同一提交建立，讀回原 F9／草稿／決定／人、回收是否可留 |
| new_ak_menuset：new_channelid、new_menurole、new_templateversion、new_tenantid | 同一正式目標版本與 Channel | 四欄鍵只識別版本，仍需證明原 F9 至同一可恢復意圖的持久關聯及確認；供應商讀回另驗 |

已有確定四個鍵 Active，且可鏡像兩個精確回收主鍵。目前沒有證據指向必須加欄。先請線 B 在權威交易候選提供原案明選版次、續作意圖持久來源及唯一性，驗 CAS、回滾及未知結果對帳。若現有寫入權威不能可靠落同提交或精確讀回，列出缺少的資料與既有欄型後，另提只新增方案。原 Channel 由 G1-9 唯讀投影及原 writer／稽核對帳，現行配發不作歷史來源。

草稿／原 F9 逐鍵清理需要原操作、雙向 Lookup 與列版本，由擁有者核定同交易分離及刪除順序，事後雙主鍵及原作業鍵零殘留。現行 F12 不涵蓋草稿原 F9，C-050 例行到期只標記；精確回收入口、owner、稽核留存尚待線 B 與線 C 依變更單補上。邀請同交易另沿原單。外部雙模型審查因供應商額度不足未完成。

資料來源 C:/ProgramData/SpeechMessage/evidence/gs2/G1-7/cx035-f9-line-c-preflight-20261206-120332/verification.json，SHA-256 D9B6549B4EC7F5B1D3C6D38FFE506AA75A914BD9C486B052E3AB48B3A981DC12。G1-7／G1-9 條件及收退鍵順序見同目錄的 GS2-C-20261206-G17-G19-權威讀回交接.md。
