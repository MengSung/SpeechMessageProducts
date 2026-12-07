/*
檔案整體說明
目的與定位：唯讀核對 goodshepherd20 對 CX-034 F12 父 Action 的中繼資料與訊息表。
主要流程：從固定部署組織及線 C 環境鎖取得唯讀 SDK 租約。用 RetrieveAttribute 單欄查四份
已發布 OptionMetadata，再搜尋五個父訊息及舊建戶別名，只追查精確命中的 Custom API 指定權限和外掛類型。
只輸出核定名稱、正式識別、欄位選項證據和狀態，不輸出未核對標籤、權限原名、外掛設定、
使用者或角色、業務資料及 SDK 錯誤本文。
使用邊界與維護：找到權限或外掛列仍不能證明可有效執行、同步事務或同一服務身分。
新版回執引用舊欄位能力快照的 SHA-256，以單欄選項和精確組件讀回補足歷史回執。
單次案例同步執行並由通用部署讀回 owner 釋放連線、組態與鎖，不修改、啟用、發布或嘗試呼叫目標訊息。
第三版獨立保存正式組織識別和七類名稱。SDK 訊息／流程／Custom API 直接核對正式名，子元件
沿固定外鍵驗證父名及父 ID。查詢單頁且有界，故障、錯關聯或尚有後頁追加固定診斷與未知計數。
既有 owner 的單次租約、協作鎖及時限保護 V2/V3 固定測試複本，執行後由 owner 釋放 SDK、組態和鎖。
結果只含正式組織 ID、版本、核定名稱、計數和安全錯誤分類，無背景工作、重試寫入或權限擴張。
單欄案例另在同一租約重新核對複本名稱、兩份組織 ID 和完整版本，再只讀已發布回應欄。
可讀與可建立旗標保留 SDK 的三態，僅精確字串欄及正式 ID 的雙 true 可表示欄位能力已核對。
單欄證據以一次觀察專屬目錄原子發布，故障只保留固定分類與具型別錯誤代碼，並由既有 owner
在取消、逾時或完成後釋放連線與鎖。離線合成案例驗證錯欄身分與旗標三態，無外部資源。
*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Organization;
using Microsoft.Xrm.Sdk.Query;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;

/// <summary>針對固定專用 F12 註冊形狀取證。報告只能用於區分已知與待驗能力。</summary>
[Trait("Category", "LiveGS2")]
[Trait("Category", "Live3P")]
[Trait("Kind", "D365Readback")]
[Trait("WP", "G1-7")]
public sealed class Cx034ActionCapabilityTests
{
    /// <summary>只執行測試組織的核准 metadata 與 SDK 登錄讀回。</summary>
    [Fact]
    public void CaptureF12RegistrationCapability() =>
        Gs2ReadbackTestBase.Run("goodshepherd20", owner => Console.WriteLine(owner.CaptureF12RegistrationCapability()), "G1-7");

    /// <summary>在同一固定組織與既有 G1-7 owner 的鎖內保存第三版七類占名唯讀證據。</summary>
    [Fact]
    public void CaptureF12ComponentInventory() =>
        Gs2ReadbackTestBase.Run("goodshepherd20", owner => Console.WriteLine(owner.CaptureF12ComponentInventory()), "G1-7");

    /// <summary>沿既有 G1-7 owner 查固定測試組織的單一已發布回應欄。此案例不進入註冊或業務路徑。</summary>
    [Fact]
    public void CaptureF12ResponseEntityLogicalName() =>
        Gs2ReadbackTestBase.Run("goodshepherd20", owner => Console.WriteLine(owner.CaptureF12ResponseEntityLogicalName()), "G1-7");
}

internal sealed partial class Gs2ReadbackTestBase
{
    private const string F12ResponseTable = "customapiresponseproperty";
    private const string F12ResponseField = "entitylogicalname";
    private static readonly Guid F12ResponseMetadataId = new("8868d801-67ee-4531-b0bd-2e900b471e81");

    /// <summary>
    /// 在既有 G1-7 SDK 租約確認固定複本，再由同一租約只讀單欄已發布形狀。
    /// 取證僅證欄位旗標，執行權限及父交易須各自取證。證據由單次觀察的目錄擁有。
    /// </summary>
    internal string CaptureF12ResponseEntityLogicalName()
    {
        var target = ReadF12InventoryTarget();
        var field = ReadF12ResponseEntityLogicalName();
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.Combine(artifactRoot, "cx034-response-field-" + target.ObservationId.ToString("N"));
        return SchemaFiles.WriteNew(directory, "response-entity-logical-name.json", new
        {
            EvidenceVersion = 1,
            Target = target,
            ObservedUtc = DateTimeOffset.UtcNow,
            Table = F12ResponseTable,
            Column = F12ResponseField,
            RetrieveAsIfPublished = false,
            Field = field,
        });
    }

    /// <summary>範圍固定單一正式欄。取消向外傳播，SDK 故障只投影固定狀態及可用的數字代碼。</summary>
    private F12ResponseFieldEvidence ReadF12ResponseEntityLogicalName()
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var response = service.Execute(new RetrieveAttributeRequest
            {
                EntityLogicalName = F12ResponseTable,
                LogicalName = F12ResponseField,
                RetrieveAsIfPublished = false,
            }) as RetrieveAttributeResponse;
            cancellationToken.ThrowIfCancellationRequested();
            return ProjectF12ResponseEntityLogicalName(response is not null &&
                response.Results.TryGetValue("AttributeMetadata", out var raw) ? raw as AttributeMetadata : null);
        }
        catch (FaultException<OrganizationServiceFault> failure) when (failure.Detail is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var code = FormattableString.Invariant($"{unchecked((uint)failure.Detail.ErrorCode):X8}");
            return new("SdkFault", SdkFaultCode: code);
        }
        catch (FaultException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new("SdkFaultUnclassified");
        }
        catch (Exception failure) when (failure is CommunicationException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new("TransportFailure");
        }
    }

    /// <summary>
    /// 用伺服器的精確字串欄身分確認旗標歸屬。未知值保持 null，錯身分的資料一律不進證據。
    /// 此純投影只取允許欄位，回傳結果不持有 SDK metadata。
    /// </summary>
    internal static F12ResponseFieldEvidence ProjectF12ResponseEntityLogicalName(AttributeMetadata? metadata)
    {
        if (metadata is not StringAttributeMetadata
            {
                EntityLogicalName: F12ResponseTable, LogicalName: F12ResponseField, MetadataId: { } id
            } field || id != F12ResponseMetadataId)
            return new("MissingOrInvalidMetadata");

        var readable = field.IsValidForRead;
        var creatable = field.IsValidForCreate;
        var state = (readable, creatable) switch
        {
            (true, true) => "VerifiedReadCreate",
            (false, _) or (_, false) => "CapabilityNotSupported",
            _ => "CapabilityUnknown",
        };
        return new(state, id, "String", readable, creatable);
    }

    /// <summary>保存一次觀察的正式欄 ID、欄型、三態旗標及安全診斷。型別或身分不符時旗標保持未知。</summary>
    internal sealed record F12ResponseFieldEvidence(string State, Guid? MetadataId = null, string? Kind = null,
        bool? IsValidForRead = null, bool? IsValidForCreate = null, string? SdkFaultCode = null);

    /// <summary>
    /// 保存第三版七類名稱查核。先在同一 SDK 租約核對目標，再以 42 個有界的獨立查詢建立一次性快照。
    /// 只有表內六筆都有完整計數才標為完整，無法判明的計數以 null 保存。
    /// </summary>
    internal string CaptureF12ComponentInventory()
    {
        var target = ReadF12InventoryTarget();
        var names = F12ParentActionDeployment.NamesToInspect();
        F12ComponentScope[] scopes =
        [
            new("sdkmessage", "name"),
            new("sdkmessagefilter", "name", "sdkmessage", "sdkmessageid"),
            new("sdkmessageprocessingstep", "name", "sdkmessage", "sdkmessageid"),
            new("workflow", "uniquename"),
            new("customapi", "uniquename"),
            new("customapirequestparameter", "uniquename", "customapi", "customapiid"),
            new("customapiresponseproperty", "uniquename", "customapi", "customapiid")
        ];

        var components = scopes.Select(scope =>
        {
            var results = names.Select(name => ReadF12ComponentCount(scope, name)).ToArray();
            var counts = results.ToDictionary(result => result.Name, result => result.Count, StringComparer.Ordinal);
            return new
            {
                scope.Table,
                Complete = results.All(result => result.Count.HasValue),
                Counts = counts,
                Issues = results.Where(result => !result.Count.HasValue).Select(result =>
                    new { result.Name, result.State, result.SdkFaultCode }).ToArray()
            };
        }).ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.Combine(artifactRoot, "cx034-component-inventory-" + target.ObservationId.ToString("N"));
        Directory.CreateDirectory(directory);
        return SchemaFiles.WriteNew(directory, "component-inventory.json", new
        {
            EvidenceVersion = 3,
            Target = target,
            ObservedUtc = DateTimeOffset.UtcNow,
            Components = components,
            AllNamesUnoccupied = components.All(component => component.Complete && component.Counts.Values.All(count => count == 0)),
            ExecutePrivilegeProven = false,
            SynchronousTransactionProven = false,
        });
    }

    /// <summary>
    /// 先比對伺服器正式名稱、組織 GUID、獨立 WhoAmI 組織 GUID 與完整 9.1 版號。
    /// 任何缺值或不一致都在查元件前停止，WhoAmI 的使用者及營業單位不進入投影。
    /// </summary>
    private F12InventoryTarget ReadF12InventoryTarget()
    {
        const string invalidTarget = "F12 component inventory target identity";
        var expectedId = F12ParentActionDeployment.Candidate().OrganizationId;
        cancellationToken.ThrowIfCancellationRequested();
        var current = service.Execute(new RetrieveCurrentOrganizationRequest()) as RetrieveCurrentOrganizationResponse;
        cancellationToken.ThrowIfCancellationRequested();
        if (current is null || !current.Results.TryGetValue("Detail", out var detail) ||
            detail is not OrganizationDetail { UniqueName: OrganizationName, OrganizationId: var organizationId } ||
            organizationId != expectedId)
            throw new ReadbackFailure(invalidTarget);

        var who = service.Execute(new WhoAmIRequest()) as WhoAmIResponse;
        cancellationToken.ThrowIfCancellationRequested();
        if (who is null || !who.Results.TryGetValue("OrganizationId", out var whoValue) ||
            whoValue is not Guid whoId || whoId != organizationId)
            throw new ReadbackFailure(invalidTarget);

        var server = service.Execute(new RetrieveVersionRequest()) as RetrieveVersionResponse;
        cancellationToken.ThrowIfCancellationRequested();
        if (server is null || !server.Results.TryGetValue("Version", out var versionValue) ||
            versionValue is not string { Length: <= 32 } rawVersion || !Version.TryParse(rawVersion, out var version) ||
            version is not { Major: 9, Minor: 1, Build: >= 0, Revision: >= 0 })
            throw new ReadbackFailure(invalidTarget);

        return new(OrganizationName, organizationId, whoId, version.ToString(), Guid.NewGuid());
    }

    /// <summary>
    /// 本表用正式名稱作等值條件，從屬表只沿指定的正式父 lookup。固定取第一頁，
    /// 超出上限、尚有後頁、回應不完整或伺服器回傳錯關聯時一律保留未知。
    /// </summary>
    private F12ComponentCount ReadF12ComponentCount(F12ComponentScope scope, string name)
    {
        const int pageSize = 100;
        const string parentAlias = "parent";
        var primaryId = scope.Table + "id";
        var query = new QueryExpression(scope.Table)
        {
            ColumnSet = new ColumnSet(primaryId, scope.ParentKey ?? scope.NameField),
            PageInfo = new PagingInfo { PageNumber = 1, Count = pageSize },
        };
        query.AddOrder(primaryId, OrderType.Ascending);
        if (scope.ParentTable is { } parentTable && scope.ParentKey is { } parentKey)
        {
            var link = query.AddLink(parentTable, parentKey, parentKey, JoinOperator.Inner);
            link.EntityAlias = parentAlias;
            link.Columns = new ColumnSet(parentKey, scope.NameField);
            link.LinkCriteria.AddCondition(scope.NameField, ConditionOperator.Equal, name);
        }
        else
        {
            query.Criteria.AddCondition(scope.NameField, ConditionOperator.Equal, name);
        }

        cancellationToken.ThrowIfCancellationRequested();
        EntityCollection? rows;
        try
        {
            rows = service.RetrieveMultiple(query);
        }
        catch (FaultException<OrganizationServiceFault> failure) when (failure.Detail is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var code = FormattableString.Invariant($"{unchecked((uint)failure.Detail.ErrorCode):X8}");
            return new(name, null, "SdkFault", code);
        }
        catch (FaultException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(name, null, "SdkFaultUnclassified");
        }
        catch (Exception failure) when (failure is CommunicationException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(name, null, "TransportFailure");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (rows?.Entities is not { } entities)
            return new(name, null, "MissingCollection");
        if (rows.MoreRecords || !string.IsNullOrEmpty(rows.PagingCookie) || entities.Count > pageSize)
            return new(name, null, "PageIncomplete");
        if (!string.IsNullOrEmpty(rows.EntityName) && rows.EntityName != scope.Table)
            return new(name, null, "InvalidCollection");

        var seen = new HashSet<Guid>();
        foreach (var row in entities)
        {
            if (row is null || row.LogicalName != scope.Table || row.Id == Guid.Empty || !seen.Add(row.Id) ||
                !MatchesF12ComponentScope(row, scope, name, parentAlias))
                return new(name, null, "InvalidOrDuplicateRow");
        }

        return new(name, entities.Count, "Observed");
    }

    /// <summary>
    /// 以大小寫精確的名稱核對 SDK 的等值結果。從屬列還須核對父別名的欄位身分，
    /// 並確認父正式鍵等於子列 lookup，避免把錯父或顯示名稱當作占名。
    /// </summary>
    private static bool MatchesF12ComponentScope(Entity row, F12ComponentScope scope, string name, string parentAlias)
    {
        if (scope.ParentTable is not { } table || scope.ParentKey is not { } key)
            return row.Attributes.TryGetValue(scope.NameField, out var directName) && directName is string text && text == name;

        return row.Attributes.TryGetValue(key, out var rawReference) &&
            rawReference is EntityReference { Id: var targetId, LogicalName: var targetTable } &&
            targetId != Guid.Empty && targetTable == table &&
            row.Attributes.TryGetValue(parentAlias + "." + key, out var rawParentId) &&
            rawParentId is AliasedValue { EntityLogicalName: var idTable, AttributeLogicalName: var idField, Value: Guid parentId } &&
            idTable == table && idField == key && parentId == targetId &&
            row.Attributes.TryGetValue(parentAlias + "." + scope.NameField, out var rawParentName) &&
            rawParentName is AliasedValue { EntityLogicalName: var nameTable, AttributeLogicalName: var nameField, Value: string parentName } &&
            nameTable == table && nameField == scope.NameField && parentName == name;
    }

    /// <summary>只保存三個 SDK 回覆核對過的固定複本、完整版本和本次取證識別。</summary>
    private sealed record F12InventoryTarget(string Organization, Guid OrganizationId, Guid WhoAmIOrganizationId,
        string ServerVersion, Guid ObservationId);

    /// <summary>固定組件的表身分和名稱欄位，只有子表才提供正式父表與 lookup 欄位。</summary>
    private sealed record F12ComponentScope(string Table, string NameField, string? ParentTable = null, string? ParentKey = null);

    /// <summary>只有足以核對整頁的已知結果公開計數。診斷僅保留固定名稱、狀態和 SDK 數字代碼。</summary>
    private sealed record F12ComponentCount(string Name, int? Count, string State, string? SdkFaultCode = null);

    /// <summary>保存正式欄位選項及已登錄 Action 識別，執行權限、外掛能力和寫入保持待驗。</summary>
    internal string CaptureF12RegistrationCapability()
    {
        var options = Cx034ActionCapabilityProjection.Fields().Select(ReadF12OptionField).ToArray();
        var registrations = F12ParentActionDeployment.NamesToInspect().Select(ReadF12Action).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.Combine(artifactRoot, "cx034-capability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return SchemaFiles.WriteNew(directory, "capability.json", new
        {
            EvidenceVersion = 2,
            Organization = OrganizationName,
            OrganizationId = F12ParentActionDeployment.Candidate().OrganizationId,
            ObservedUtc = DateTimeOffset.UtcNow,
            HistoricalCapabilitySha256 = F12ParentActionDeployment.HistoricalSha256,
            Options = options,
            Messages = registrations,
            ExecutePrivilegeProven = false,
            SynchronousTransactionProven = false,
        });
    }

    /// <summary>只讀四個核定欄的正式發佈版本。有型別的 SDK 故障僅輸出數字，取消仍向外傳播。</summary>
    private Cx034ActionCapabilityProjection.ChoiceEvidence ReadF12OptionField(Cx034ActionCapabilityProjection.ChoiceField field)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var response = service.Execute(new RetrieveAttributeRequest
            {
                EntityLogicalName = field.Entity,
                LogicalName = field.Attribute,
                RetrieveAsIfPublished = false
            }) as RetrieveAttributeResponse;
            cancellationToken.ThrowIfCancellationRequested();
            return Cx034ActionCapabilityProjection.Project(field, response?.AttributeMetadata);
        }
        catch (FaultException<OrganizationServiceFault> failure) when (failure.Detail is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Cx034ActionCapabilityProjection.SdkFault(field, failure.Detail.ErrorCode);
        }
    }

    /// <summary>分別查精確 SDK 訊息和 Custom API。函數、舊別名、錯名或歧義列不追查額外身分。</summary>
    private F12ActionEvidence ReadF12Action(string name)
    {
        var messages = QueryF12Evidence("sdkmessage", "name", name, new ColumnSet("name"));
        var apiRows = QueryF12Evidence("customapi", "uniquename", name,
            new ColumnSet("uniquename", "isfunction", "executeprivilegename", "plugintypeid"));
        var message = Cx034ActionCapabilityProjection.Identity(messages, "sdkmessage", "name", name);
        var api = Cx034ActionCapabilityProjection.Identity(apiRows, "customapi", "uniquename", name);
        const string oldAlias = "F12CreateReservedAccount";
        if (api.Id is null || name == oldAlias)
            return new(name, name == oldAlias, message, api, null, new("NotInspected"), new("NotInspected"));
        var row = apiRows.Entities[0];
        var isFunction = row.GetAttributeValue<bool?>("isfunction");
        if (isFunction is not false)
            return new(name, false, message, api, isFunction, new("NotInspected"), new("NotInspected"));
        return new(name, false, message, api, false, ReadF12Privilege(row), ReadF12PluginType(row));
    }

    /// <summary>只跟進同一 Action 已設定的精確權限名，證據省略原名，也不查角色或使用者。</summary>
    private F12ReferenceEvidence ReadF12Privilege(Entity row)
    {
        if (!row.Attributes.TryGetValue("executeprivilegename", out var value) || value is null)
            return new("NotConfigured");
        if (value is not string name || name.Length > 256 || name.Any(char.IsControl))
            return new("InvalidReference");
        if (string.IsNullOrWhiteSpace(name))
            return new("NotConfigured");
        var match = Cx034ActionCapabilityProjection.Identity(
            QueryF12Evidence("privilege", "name", name, new ColumnSet("name")), "privilege", "name", name);
        return new(match.State, match.Id);
    }

    /// <summary>只用同一 Action 的正式 plugintype 參照查存在性，不讀類型、方案本文或設定。</summary>
    private F12ReferenceEvidence ReadF12PluginType(Entity row)
    {
        if (!row.Attributes.TryGetValue("plugintypeid", out var value) || value is null)
            return new("NotConfigured");
        if (value is not EntityReference { LogicalName: "plugintype" } type || type.Id == Guid.Empty)
            return new("InvalidReference");
        var rows = QueryF12Evidence("plugintype", "plugintypeid", type.Id, new ColumnSet("plugintypeid"));
        if (rows.MoreRecords || rows.Entities.Count > 1) return new("Ambiguous");
        if (rows.Entities.Count == 0) return new("NotFound");
        var found = rows.Entities[0];
        return found.LogicalName == "plugintype" && found.Id == type.Id ? new("ExactIdentity", found.Id) : new("InvalidIdentity");
    }

    /// <summary>等值查詢與兩列上限固定，沒有分頁或寫入。取消時不回傳部分 SDK 集合。</summary>
    private EntityCollection QueryF12Evidence(string table, string key, object value, ColumnSet columns)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = new QueryExpression(table) { TopCount = 2, ColumnSet = columns };
        query.Criteria.AddCondition(key, ConditionOperator.Equal, value);
        var rows = service.RetrieveMultiple(query);
        cancellationToken.ThrowIfCancellationRequested();
        return rows;
    }

    /// <summary>只保存已核對的正式關聯 ID 和診斷狀態。</summary>
    private sealed record F12ReferenceEvidence(string State, Guid? Id = null);

    /// <summary>五個正式名稱和舊別名的獨立唯讀結果，訊息與 Custom API 同名不代表兩者已連接。</summary>
    private sealed record F12ActionEvidence(string Name, bool IsLegacyAlias, Cx034ActionCapabilityProjection.RegistrationIdentity Message,
        Cx034ActionCapabilityProjection.RegistrationIdentity CustomApi, bool? IsFunction,
        F12ReferenceEvidence ExecutePrivilege, F12ReferenceEvidence PluginType);
}

/// <summary>以操作局部的合成欄位證據驗證單欄投影，無 SDK 租約、暫存檔或背景資源。</summary>
public sealed class Cx034ResponseEntityLogicalNameProjectionTests
{
    /// <summary>確切欄位只有在雙旗標明確為 true 時已核對能力，false 及未知旗標保留原值。</summary>
    [Theory]
    [InlineData(true, true, "VerifiedReadCreate")]
    [InlineData(false, true, "CapabilityNotSupported")]
    [InlineData(true, false, "CapabilityNotSupported")]
    [InlineData(true, null, "CapabilityUnknown")]
    [InlineData(null, true, "CapabilityUnknown")]
    [InlineData(null, false, "CapabilityNotSupported")]
    public void Preserves_Scoped_Read_And_Create_Flags(bool? readable, bool? creatable, string state)
    {
        var id = new Guid("8868d801-67ee-4531-b0bd-2e900b471e81");
        var metadata = PublishedMetadata(id, "entitylogicalname");
        if (readable is { } read) SchemaMetadataTests.MetadataService.SetResponse(metadata, "IsValidForRead", read);
        if (creatable is { } create) SchemaMetadataTests.MetadataService.SetResponse(metadata, "IsValidForCreate", create);

        var result = Gs2ReadbackTestBase.ProjectF12ResponseEntityLogicalName(metadata);

        Assert.Equal(state, result.State);
        Assert.Equal(id, result.MetadataId);
        Assert.Equal("String", result.Kind);
        Assert.Equal(readable, result.IsValidForRead);
        Assert.Equal(creatable, result.IsValidForCreate);
    }

    /// <summary>注入舊拼法或非核定正式 ID，觀察結果應隱去不屬本案的欄位和旗標。</summary>
    [Theory]
    [InlineData("logicalentityname", "8868d801-67ee-4531-b0bd-2e900b471e81")]
    [InlineData("entitylogicalname", "77361f4e-4efb-4bdb-93a4-d9fb1af62209")]
    public void Rejects_Unapproved_Field_Identity(string name, string id)
    {
        var result = Gs2ReadbackTestBase.ProjectF12ResponseEntityLogicalName(PublishedMetadata(Guid.Parse(id), name));

        Assert.Equal("MissingOrInvalidMetadata", result.State);
        Assert.Null(result.MetadataId);
        Assert.Null(result.IsValidForRead);
        Assert.Null(result.IsValidForCreate);
    }

    /// <summary>沒有欄位回覆或欄型不符時保持未知，避免錯把缺資料當成已驗旗標。</summary>
    [Fact]
    public void Missing_Or_Wrong_Metadata_Type_Is_Unknown()
    {
        Assert.Equal("MissingOrInvalidMetadata", Gs2ReadbackTestBase.ProjectF12ResponseEntityLogicalName(null).State);
        Assert.Equal("MissingOrInvalidMetadata",
            Gs2ReadbackTestBase.ProjectF12ResponseEntityLogicalName(new PicklistAttributeMetadata()).State);
    }

    /// <summary>在本案獨占的合成物件上指定表名及正式欄身分，測試結束後由呼叫者自然釋放。</summary>
    private static StringAttributeMetadata PublishedMetadata(Guid id, string name)
    {
        var metadata = new StringAttributeMetadata { MetadataId = id, LogicalName = name };
        SchemaMetadataTests.MetadataService.SetResponse(metadata, "EntityLogicalName", "customapiresponseproperty");
        return metadata;
    }
}
