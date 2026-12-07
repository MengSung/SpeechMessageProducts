# CX-024／CR-B-005 第一輪讀回差距

2026-12-07 18:16 Asia/Taipei (UTC+08:00)｜線 C 以整合基底 9aecf224d 核對版控與本機封存證據。兩案第一輪已具離線接點，正式同提交與逐鍵回收待原責任線交證。

## 已發布結構

- **CX-026／CR-A-007／CR-B-003。** goodshepherd20 已發布 Contact 綁定鍵欄 `contact.new_gs2linebindingkey`，及其稽核與單欄 Active 唯一鍵 `new_ak_gs2linebinding`。邀請的 `new_channelid`、`new_redeemoperationid`、`new_redeemersubjectdigest`、衍生顯示欄與雙端 Lookup 已讀回。2026-12-06 14:40 的 `9-binding-invite`、`9-trial-stage`、只新增前後差分均回 0，18:21 的 `9-binding-invite` 再驗回 0。原 apply 回 1 後已依原程序驗證，四欄一鍵沒有尚待套用的新增項。[CX-026 結構讀回](GS2-C-CX026-第一輪四欄一鍵讀回.md)
- **CR-B-005。** 已發布的原 F9、草稿、事件稽核、宮格版本替代鍵 `new_ak_approval_event`、`new_ak_memberdraft`、`new_ak_auditevent`、`new_ak_menuset` 均為 Active。既有 `new_memberdraft.new_payload` 可保存版本化明選，容量上限 4,000 字元。原變更單只有證實既有結構缺欄時才另交只新增方案。目前批准範圍內尚未找到需新增欄位的缺口，宮格版本鍵與原 F9 續作鍵各自查回。[線 C 結構與回收評估](GS2-C-R1-CX024-CR-B-005-權威回執與逐鍵回收.md) · [CR-B-005 原變更單](<C:/ProgramData/SpeechMessage/lanes/gs2/D365變更單.md:12>)

## 產品接線及下一個離線測試

- **CX-024 管理員邀請。** 線 B 的 `MenuJobChannelAuthority.ReadInviteOrigin` 已可由原邀請雜湊及已驗 Channel 定位教會，`D365AdminInviteConsumption.PrepareTransaction` 和 `PrepareExistingContactTransaction` 已組裝四項交易請求。整合樹中這三個接點只有測試呼叫，現行 `InviteRedeemTextHandler` 也未傳邀請碼給範圍解析器。查到的核定是共用交易契約，未查到已核定且可執行的獨立 D365 Action、外掛或 CLI 登錄入口。線 B 應先接上原事件、原邀請及具名 Dataverse 交易擁有者，與線 C 核對執行權限、配發及角色的同提交守門。以 `D365InviteOriginTests` 和 `D365AdminInviteConsumptionTests` 為基礎，沿正常入口驗首次、既有 Contact、讀後撤權／改派／換綁、最後一寫失敗，以及提交後回覆遺失。原四項齊全時由線 A 經 `AdminBindingService` 消費同範圍回執並沿同一宮格作業續辦。[CX-024 核定契約](<C:/ProgramData/SpeechMessage/lanes/gs2/Codex答覆.md:273>) · [管理員加入回執](GS2-G1-5-管理員加入Channel.md)
- **CR-B-005 原 F9 確認。** `D365RegistrationDraftStore.PrepareSelectionWrite` 與 `ReadDecisionSelection` 已有原草稿 CAS 及三列版本讀回。整合樹中 `IRegistrationReviewSelectionStore` 和 `IRegistrationReviewDecisionStore` 尚無正式註冊或實作者。線 B 先接明選 writer，沿 `RegistrationApprovalSelectionTests` 驗舊 payload 邊界、同人同選擇重送零更新、撤權或原 Channel 改派停止提交。原卡和人工續辦再共用同一具名交易擁有者，驗原 F9 決定 UTC、Contact 綁定、草稿終態、唯一稽核與宮格原意圖同提交，駁回無綁定，未知只回查原作業。線 C 沿本輪清冊與該 writer 證據驗精確讀回及逐鍵回收。線 A 依同一範圍契約核對共用 Channel 的消費邊界。[線 B 同案交易交接](GS2-G1-7-會友註冊與綁定.md:234)

## 本機封存證據

以下路徑相對於 `C:/ProgramData/SpeechMessage/evidence/gs2/`。具名實機預檢記錄為 0 次實機操作，兩份 TRX 為離線案例。

| 原件路徑 | SHA-256 |
| --- | --- |
| `M2/r1-cx034-20261206/cx026-live-apply-20261206-142333/readonly-verification.json` | `DEEFB185CE76F6136162DCB39F1D44872D587FFFF82627333449A5AE22C167D1` |
| `M2/r1-cx024-crb005-readonly-20261206-1814/verification.json` | `5E138478958B17305A2B65A972505225F764FBD8C6233A1A8B636F703E13C21E` |
| `G1-7/cx017-additions-20261205-220541/metadata.json` | `DBE85FA7BB01A9197FF4B02869F1163C8A46FD0A01190529036132BDA3C298A5` |
| `G1-7/r1-invite-origin-20261206/origin-green.trx`，89／89 | `6AD5BAA2A27AA5E4434E3D87078429C0A5909B6C16DCEEC91FBEDD03E635E419` |
| `G1-7/r1-selection-endpoint-20261206/manual-endpoint.trx`，36／36 | `72E02365D6A797BF1B66AFC8473E35C06E169EA8A17111D0677F70D8A3B33D17` |
| `G1-7/named-live-readiness-20261206-121210/verification.json` | `4C2A0E5C3B9B339F7901D535BF58FA1A23B992F21E80FE40BE6F3DBE01E80877` |
