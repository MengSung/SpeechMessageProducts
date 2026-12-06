/*
 * 檔案整體說明
 *
 * 目的與定位：驗 CX-034 父 Action 部署清冊與 F12 請求、分派契約相符，證據不足仍限唯讀。
 * 主要流程：使用獨立固定清單核對五個動詞、型別、可缺輸出、主要操作管線與組織。突變
 * 白名單、正式身分、交易、參數與已存在別名，核對固定拒絕結果並驗證來源雜湊鎖定。
 * 信任邊界與生命週期：合成清冊由單案持有；歷史回執由明示的本機路徑讀取有界檔案，
 * 使用完成同步關閉。沒有 SDK 呼叫、實機權限、付款資料、共用快取或背景工作。
 * 驗證：只有提供原回執時才做取證重播。欄位形狀與測試通過不能證明有效登錄或交易。
 */
using System;
using System.IO;
using System.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;
using Kind = SpeechMessage.Dynamics.Deployment.Schema.F12ParentActionDeployment.ValueKind;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>以獨立資料驗父 Action 清冊和取證邊界，無 SDK、寫入或網路。</summary>
public sealed class F12ParentActionDeploymentTests
{
    /// <summary>完整核對五動詞的精確輸入、輸出型別、條件欄位和原申請查閱目標。</summary>
    [Theory]
    [InlineData("new_F12ReserveAccount", "ApplicationId:Guid,ApplicationVersion:String,TenantCode:String,OperationId:Guid", false)]
    [InlineData("new_F12CreateReservedAccount", "ApplicationId:Guid,ApplicationVersion:String,TenantCode:String,OperationId:Guid,ReservationId:Guid,Generation:Integer", false)]
    [InlineData("new_F12ConfirmReservedAccount", "ApplicationId:Guid,ApplicationVersion:String,TenantCode:String,OperationId:Guid,ReservationId:Guid,Generation:Integer,AccountId:Guid,AccountVersion:String", true)]
    [InlineData("new_F12BeginReservedCleanup", "ApplicationId:Guid,ApplicationVersion:String,TenantCode:String,OperationId:Guid,ReservationId:Guid,Generation:Integer,AccountId:Guid", false)]
    [InlineData("new_F12FinishReservedCleanup", "ApplicationId:Guid,ApplicationVersion:String,TenantCode:String,OperationId:Guid,ReservationId:Guid,Generation:Integer,AccountId:Guid", false)]
    public void Manifests_Match_All_Five_Parent_Action_Contracts(string name, string request, bool confirmation)
    {
        const string receipt = "OrganizationId:Guid,RoundId:Guid,ApplicationId:Guid,ApplicationVersion:String,TenantCode:String,ReservationId:Guid,Generation:Integer,OperationId:Guid,ObservedUtc:DateTime";
        const string account = "AccountId:Guid,AccountVersion:String,ApplicationLookup:EntityReference,TestTenant:Boolean";
        var manifest = F12ParentActionDeployment.Candidate();
        F12ParentActionDeployment.Validate(manifest);
        var action = Assert.Single(manifest.Actions, row => row.Name == name);
        Assert.Equal(request, string.Join(',', action.Request.Select(parameter => parameter.Name + ":" + parameter.Kind)));
        var actual = string.Join(',', action.Response.Select(parameter => parameter.Name + ":" + parameter.Kind));
        Assert.Equal(receipt + (confirmation ? ",ConfirmationId:Guid," : ",ExpiresUtc:DateTime,State:Integer,") + account, actual);
        Assert.Equal(confirmation ? 0 : 4, action.Response.Count(parameter => parameter.MayBeAbsent));
        Assert.Equal("new_tenantapplication", Assert.Single(action.Response, parameter => parameter.ReferenceTarget is not null).ReferenceTarget);
    }

    /// <summary>正式組織 GUID、主要操作階段、同步模式、根事務及伺服器身分皆獨立核對。</summary>
    [Fact]
    public void Pipeline_Matches_The_Organization_And_Authoritative_Service_Identity()
    {
        var manifest = F12ParentActionDeployment.Candidate();
        Assert.Equal("goodshepherd20", manifest.Organization);
        Assert.Equal(new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"), manifest.OrganizationId);
        Assert.Equal(new F12ParentActionDeployment.Pipeline(30, 0, 1, true, true, true, true, "Context.UserId", "Context.InitiatingUserId"),
            manifest.Pipeline);
        Assert.True(manifest.ReadOnly);
        Assert.Equal("Global", manifest.Binding);
        Assert.False(manifest.IsFunction);
        Assert.Equal("None", manifest.AdditionalProcessing);
        Assert.Null(manifest.PluginType);
        Assert.Null(manifest.ExecutePrivilege);
        Assert.Equal(5, manifest.Actions.Count);
        Assert.Contains("F12CreateReservedAccount", F12ParentActionDeployment.NamesToInspect());
        Assert.DoesNotContain(manifest.Actions, action => action.Name == "F12CreateReservedAccount");
    }

    /// <summary>拒絕未知元件、別名、猜測的角色與登錄，並驗證各層可獨立拒絕漂移。</summary>
    [Theory]
    [InlineData("wrong-org")]
    [InlineData("wrong-org-id")]
    [InlineData("writable")]
    [InlineData("stage")]
    [InlineData("async")]
    [InlineData("depth")]
    [InlineData("parent")]
    [InlineData("transaction")]
    [InlineData("correlation")]
    [InlineData("round")]
    [InlineData("caller-service")]
    [InlineData("operator")]
    [InlineData("function")]
    [InlineData("bound")]
    [InlineData("additional-steps")]
    [InlineData("foreign-component")]
    [InlineData("duplicate-component")]
    [InlineData("legacy-alias")]
    [InlineData("message-case")]
    [InlineData("duplicate-message")]
    [InlineData("request-kind")]
    [InlineData("extra-request")]
    [InlineData("optional-output")]
    [InlineData("lookup-target")]
    [InlineData("guessed-privilege")]
    [InlineData("guessed-type")]
    public void Rejects_Manifest_Drift(string fault)
    {
        var valid = F12ParentActionDeployment.Candidate();
        var reserve = valid.Actions[0];
        var changed = fault switch
        {
            "wrong-org" => valid with { Organization = "association" },
            "wrong-org-id" => valid with { OrganizationId = Guid.NewGuid() },
            "writable" => valid with { ReadOnly = false },
            "stage" => valid with { Pipeline = valid.Pipeline with { Stage = 20 } },
            "async" => valid with { Pipeline = valid.Pipeline with { Mode = 1 } },
            "depth" => valid with { Pipeline = valid.Pipeline with { Depth = 2 } },
            "parent" => valid with { Pipeline = valid.Pipeline with { RequiresRoot = false } },
            "transaction" => valid with { Pipeline = valid.Pipeline with { RequiresTransaction = false } },
            "correlation" => valid with { Pipeline = valid.Pipeline with { RequiresCorrelation = false } },
            "round" => valid with { Pipeline = valid.Pipeline with { RequiresAuthorizedRound = false } },
            "caller-service" => valid with { Pipeline = valid.Pipeline with { ExecutorIdentity = "Request.UserId" } },
            "operator" => valid with { Pipeline = valid.Pipeline with { OperatorIdentity = "Context.UserId" } },
            "function" => valid with { IsFunction = true },
            "bound" => valid with { Binding = "Entity" },
            "additional-steps" => valid with { AdditionalProcessing = "AsyncOnly" },
            "foreign-component" => valid with { ComponentTables = ["workflow", .. valid.ComponentTables.Skip(1)] },
            "duplicate-component" => valid with { ComponentTables = [valid.ComponentTables[1], .. valid.ComponentTables.Skip(1)] },
            "legacy-alias" => Replace(reserve with { Name = "F12CreateReservedAccount" }),
            "message-case" => Replace(reserve with { Name = "new_f12ReserveAccount" }),
            "duplicate-message" => Replace(valid.Actions[1]),
            "request-kind" => Replace(reserve with { Request = [new("ApplicationId", Kind.String), .. reserve.Request.Skip(1)] }),
            "extra-request" => Replace(reserve with { Request = [.. reserve.Request, new("UserId", Kind.Guid)] }),
            "optional-output" => Replace(reserve with { Response = [new("OrganizationId", Kind.Guid, true), .. reserve.Response.Skip(1)] }),
            "lookup-target" => Replace(reserve with { Response = reserve.Response.Select(parameter => parameter.Name == "ApplicationLookup"
                ? parameter with { ReferenceTarget = "account" } : parameter).ToArray() }),
            "guessed-privilege" => valid with { ExecutePrivilege = "prvCreateAccount" },
            "guessed-type" => valid with { PluginType = "UnprovenType" },
            _ => throw new InvalidOperationException()
        };
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.Validate(changed));

        F12ParentActionDeployment.Manifest Replace(F12ParentActionDeployment.Action action) =>
            valid with { Actions = [action, .. valid.Actions.Skip(1)] };
    }

    /// <summary>參數和輸出是具有穩定名稱的集合，SDK 回傳排序改變時仍可比對。</summary>
    [Fact]
    public void Allows_Reordering_But_Preserves_The_Complete_Contract()
    {
        var valid = F12ParentActionDeployment.Candidate();
        F12ParentActionDeployment.Validate(valid with
        {
            ComponentTables = valid.ComponentTables.Reverse().ToArray(),
            Actions = valid.Actions.Reverse().Select(action => action with
                { Request = action.Request.Reverse().ToArray(), Response = action.Response.Reverse().ToArray() }).ToArray()
        });
    }

    /// <summary>任何已存在元件都阻擋首輪候選，包括舊名、同名及未知的元件。</summary>
    [Theory]
    [InlineData("F12CreateReservedAccount")]
    [InlineData("new_F12CreateReservedAccount")]
    [InlineData("new_F12UnexpectedAction")]
    public void Existing_Scoped_Components_Are_Rejected(string name)
    {
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.ValidateUnoccupiedScope(
            EmptyInventory() with { ExistingComponentNames = [name] }));
    }

    /// <summary>掃描了部分範圍或名稱吻合但組織不符時，零列不能當成乾淨環境。</summary>
    [Fact]
    public void Scope_Requires_A_Complete_Inventory_In_The_Approved_Organization()
    {
        var valid = EmptyInventory();
        F12ParentActionDeployment.ValidateUnoccupiedScope(valid);
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.ValidateUnoccupiedScope(
            valid with { ComponentInventoryComplete = false }));
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.ValidateUnoccupiedScope(
            valid with { Organization = "construction" }));
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.ValidateUnoccupiedScope(
            valid with { OrganizationId = Guid.NewGuid() }));
    }

    /// <summary>SDK 訊息盤點不能省略舊別名、用大小寫變體取代正式名，或吞掉已登錄的筆數。</summary>
    [Theory]
    [InlineData("absent-alias")]
    [InlineData("different-case")]
    [InlineData("existing")]
    public void Scope_Inspects_All_Five_Exact_Names_And_The_Known_Alias(string fault)
    {
        const string alias = "F12CreateReservedAccount";
        var inventory = EmptyInventory();
        var counts = inventory.SdkMessageCounts.ToDictionary(StringComparer.OrdinalIgnoreCase);
        switch (fault)
        {
            case "absent-alias": counts.Remove(alias); break;
            case "different-case": counts.Remove(alias); counts.Add(alias.ToLowerInvariant(), 0); break;
            case "existing": counts[alias] = 1; break;
        }
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.ValidateUnoccupiedScope(
            inventory with { SdkMessageCounts = counts }));
    }

    /// <summary>建立零筆的合成盤點，原組織身分及六個訊息名稱仍需各自由產品驗證。</summary>
    private static F12ParentActionDeployment.Inventory EmptyInventory() =>
        new("goodshepherd20", new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            F12ParentActionDeployment.NamesToInspect().ToDictionary(name => name, _ => 0, StringComparer.Ordinal), true, []);

    /// <summary>即使合成本文看似有效，沒有原封存 SHA-256 也不得作為能力證據。</summary>
    [Fact]
    public void Unpinned_And_Oversize_Capability_Inputs_Are_Rejected()
    {
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.InspectHistoricalCapability(
            "{\"organization\":\"goodshepherd20\"}"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.InspectHistoricalCapability(new byte[32 * 1024 + 1]));
    }

    /// <summary>依明示本機檔重播真實 9.1 取證，欄型皆存在仍不能作為交易和權限通過的證據。</summary>
    [F12HistoricalCapabilityFact]
    public void Reads_The_Historical_9_1_Capability_Without_Inferring_Execution_Proof()
    {
        var path = Environment.GetEnvironmentVariable("GS2_CX034_REGISTRATION_EVIDENCE")!;
        using var stream = File.OpenRead(path);
        Assert.InRange(stream.Length, 1L, 32L * 1024);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        var result = F12ParentActionDeployment.InspectHistoricalCapability(bytes);
        Assert.Equal("B5E6FE94EB645A8DFB4F4322BAC60E3BC115C5D3CBF03748094A9F2E93DD3301", result.SourceSha256);
        Assert.False(result.ExecutePrivilegeProven);
        Assert.False(result.TransactionProven);
        bytes[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => F12ParentActionDeployment.InspectHistoricalCapability(bytes));
    }

    /// <summary>環境未提供已封存的中繼資料證據時，明確略過歷史回放，其他測試照常執行。</summary>
    public sealed class F12HistoricalCapabilityFactAttribute : FactAttribute
    {
        /// <summary>判定 opt-in，不在測試探索期間開檔。</summary>
        public F12HistoricalCapabilityFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GS2_CX034_REGISTRATION_EVIDENCE")))
                Skip = "The CX-034 historical 9.1 capability evidence was not provided.";
        }
    }
}
