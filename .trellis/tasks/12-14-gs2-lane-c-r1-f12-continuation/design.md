# 技術設計

沿用現有 F12ParentActionDeployment、F12ParentWireV2Deployment、F12ParentDeploymentPreflight、F12ParentRegistration 與回滾證據模型。先檢查是否已有受支援且完整的正式 CLI 路徑，再決定可否接線。任何新增命令須固定 goodshepherd20、由共同 ProductionGuard、OrganizationWriteLock、單次 SDK 租約與正式身分驗證持有邊界。缺少完整核准、當輪 Plugin／Access／clock／transaction/readback 證據時必須拒絕於首寫之前。

當前只存在內部註冊器，沒有可由受控部署 CLI 載入完整強型別核准圖的路徑。新增入口前需先做 fault-injection 與測試證明拒絕、租約釋放與鎖釋放。若無足夠證據資料格式或權威來源，將結果明確記為未完成，不以空值建構正式授權。
