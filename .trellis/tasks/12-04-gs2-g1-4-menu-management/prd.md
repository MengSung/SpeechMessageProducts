# G1-4 租戶宮格產製與 QR

依 01B G1-4 完成租戶宮格組、QR 與共用介面。首日先合併 `IMenuSetService`、`MenuSetModels` 與記憶體假實作，提供 A 線 G1-3／G1-5 及 B 線 G1-6／G1-7 使用。之後完成 G1-4 的預算、穩定資料列發布、換版、alias、同步、分批工作、共用宮格、QR 與 D365 狀態讀回。

驗收測試照 01B 原名完整通過：`MenuBuild_Rerun_NoDuplicate`、`MenuBudget_Exceeded_FailClosed`、`Alias_ConflictWithOtherTenant_FailClosed`、`MenuSwap_UsersAlwaysHaveMenu`、`MenuBuild_ThreeChurches_RespectsHourlyLimit`、`MenuSet_DuplicateRoleInCandidate_FailsBeforePublish`。所有共通隔離、資源及自動閘門也須滿足 00、01。D365 欄位由線 C 提供，線 B 不改結構。
