/*
檔案整體說明
目的與定位：G3-0 的場地時段鎖從父場地取得範圍。ApplicationRequired 仍可能讓 SDK 建立無場地的鎖，
主要流程：本獨立外掛在 goodshepherd20 同步建立前驗證固定複本、管線、目標及必要的 new_venueid 正式參照。
信任與隔離：只接受部署清冊指定的新時段鎖步驟。參照必須為 new_venue 且含正式主鍵；參照存在性由平台驗證，
操作者的教會權限由 Host 另驗。錯誤僅提供固定訊息，不回顯識別或業務內容。
資源與失敗處理：只借用本次事件的 SDK 上下文，不接管交易、連線或保留任何呼叫資料。例外同步拒絕整次建立。
合成案例涵蓋錯誤複本、管線與缺值，另由階段實機案例核對缺場地的拒絕位置及候選主鍵回收。
*/
using System;
using Microsoft.Xrm.Sdk;

namespace SpeechMessage.Dynamics.Venue.Guards;

/// <summary>獨立註冊的場地鎖建立守門，固定只驗一種同步事件，不使用可變實例欄位。</summary>
public sealed class VenueSlotGuardPlugin : IPlugin
{
    /// <summary>拒絕其他清冊配置，以免同一類型被誤用於一般教會或其他組織的資料列。</summary>
    public VenueSlotGuardPlugin(string unsecureConfig)
    {
        if (unsecureConfig != "{\"entity\":\"new_venueslotlock\"}")
            throw new InvalidPluginExecutionException("Invalid venue slot configuration.");
    }

    /// <summary>在同步 PreValidation 驗證平台與場地參照，拒絕缺少範圍的列進入新增流程。</summary>
    public void Execute(IServiceProvider serviceProvider)
    {
        if (serviceProvider?.GetService(typeof(IPluginExecutionContext)) is not IPluginExecutionContext context ||
            context.OrganizationName != "goodshepherd20" ||
            context.OrganizationId != new Guid("ec4d281b-bbe7-f111-8cce-00155d007916") ||
            context.Stage != 10 || context.Mode != 0 || context.MessageName != "Create" ||
            context.PrimaryEntityName != "new_venueslotlock" ||
            !context.InputParameters.TryGetValue("Target", out var raw) ||
            raw is not Entity { LogicalName: "new_venueslotlock" } target)
            throw new InvalidPluginExecutionException("Invalid venue slot pipeline.");
        if (!target.Attributes.TryGetValue("new_venueid", out var value) ||
            value is not EntityReference { LogicalName: "new_venue" } venue || venue.Id == Guid.Empty)
            throw new InvalidPluginExecutionException("new_venueid is required.");
    }
}
