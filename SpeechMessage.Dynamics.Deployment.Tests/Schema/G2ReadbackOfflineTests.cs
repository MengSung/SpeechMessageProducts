/*
 * 檔案整體說明
 * 目的與定位：在沒有實機連線時驗證 G2-0 驗收程式的差分判定與自清理交易形狀。
 * 主要情境：以獨立純值組成同組織的前後快照，注入鍵狀態、選項、既有欄位及額外實體差異；
 * 十一組交易逐筆核對目標鍵的對照值、依賴列、清理順序、錯誤位置及請求上限，包含 G2-2 快照教會／週鍵與 CR-B-012 CareLog 原操作鍵。
 * 使用邊界與維護：來源為版控清單與合成資料，測試沒有 SDK 租約、測試組織、業務資料或檔案輸出。
 * 每個案例的候選與資料只存活於目前測試，不把合成交易的成功當成已發布索引拒絕證據。
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Tests.Live.Gs2;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Schema;

/// <summary>獨立複驗 G2-0 的離線輸入與實機驗收斷言，不借用測試組織。</summary>
public sealed class G2ReadbackOfflineTests
{
    /// <summary>每組唯一鍵都必須有不同值對照、各自的正式主鍵，以及反序精確刪除。</summary>
    [Fact]
    public void ElevenKeyFixturesPreserveControlsAndReverseOwnedCleanup()
    {
        var definition = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot());
        var keys = definition.Entities.SelectMany(entity => entity.Keys.Select(key => (entity.LogicalName, Key: key))).ToArray();
        Assert.Equal(11, keys.Length);
        foreach (var (entity, key) in keys)
        {
            var varying = entity switch
            {
                "new_caretask" => "new_triggerweek",
                "new_greetinglog" => "new_year",
                "new_carelog" => "new_operationid",
                "new_gs2weeklysnapshot" => "new_weekkey",
                _ => Assert.Single(key.Attributes)
            };
            var (rows, transaction, failureIndex) =
                G2ReadbackTests.BuildKeyTransaction(entity, entity == "new_verse" ? null : "g301", key, varying);
            Assert.InRange(rows.Count, 3, 6);
            Assert.Equal(rows.Count, rows.Select(row => row.Id).Distinct().Count());
            Assert.Equal(rows.Count - 1, failureIndex);
            Assert.Equal(rows.Count * 2, transaction.Requests.Count);
            var control = rows[^3];
            var first = rows[^2];
            var duplicate = rows[^1];
            Assert.NotEqual(first[varying], control[varying]);
            foreach (var column in key.Attributes)
            {
                Assert.Equal(first[column], duplicate[column]);
                if (column != varying) Assert.Equal(first[column], control[column]);
            }
            var created = new HashSet<Guid>();
            for (int index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                var request = Assert.IsType<CreateRequest>(transaction.Requests[index]);
                Assert.Equal(row.Id, request.Target.Id);
                Assert.All(row.Attributes.Values.OfType<EntityReference>(), reference => Assert.Contains(reference.Id, created));
                created.Add(row.Id);
                var deletion = Assert.IsType<DeleteRequest>(transaction.Requests[^(index + 1)]);
                Assert.Equal(row.ToEntityReference(), deletion.Target);
            }
        }
    }

    /// <summary>只有目標請求的正式重複錯誤可視為正常回滾，其他請求位置或錯誤一律失敗。</summary>
    [Fact]
    public void KeyRejectionRequiresTheDuplicateCandidateAndDocumentedFault()
    {
        const int duplicateCode = unchecked((int)0x80060892);
        Assert.True(G2ReadbackTests.IsDuplicateFault(Fault(duplicateCode, 3), 3));
        Assert.True(G2ReadbackTests.IsDuplicateFault(Fault(unchecked((int)0x80040237), 3), 3));
        Assert.False(G2ReadbackTests.IsDuplicateFault(Fault(duplicateCode, 2), 3));
        Assert.False(G2ReadbackTests.IsDuplicateFault(Fault(unchecked((int)0x80040216), 3), 3));
        Assert.False(G2ReadbackTests.IsDuplicateFault(new TimeoutException(), 3));

        static FaultException<OrganizationServiceFault> Fault(int errorCode, int request) =>
            new(new ExecuteTransactionFault { ErrorCode = errorCode, FaultedRequestIndex = request });
    }

    /// <summary>正案例須完成真正的 phase 10 定義比較，負案例只變更一種獨立約束。</summary>
    /// <param name="fault">待注入的集合漂移或無故障。</param>
    [Theory]
    [InlineData("none")]
    [InlineData("inactive key")]
    [InlineData("extra choice")]
    [InlineData("extra entity")]
    [InlineData("lost table")]
    [InlineData("wrong identity")]
    public void ExportAcceptanceRequiresAddOnlyAndExactG2Changes(string fault)
    {
        var definition = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot());
        var complete = SchemaPlannerTests.CompleteSnapshot(definition with
        {
            Entities = [.. definition.Entities.Select(entity => entity with
            {
                Fields = entity.Fields.Select(field => field with { Phase = 1 }).ToArray()
            }), new SchemaEntity { LogicalName = "account" }, new SchemaEntity { LogicalName = "contact" }]
        });
        var after = complete with
        {
            Organization = "goodshepherd20",
            OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Entities = complete.Entities.Select(entity => entity with
            {
                Fields = entity.Fields.Select(field => field.Type == "choice" ? field with { ChoiceIsGlobal = false } : field).ToArray()
            }).ToArray()
        };
        var newTables = definition.Entities.Where(entity => entity.IsNew).Select(entity => entity.LogicalName).ToHashSet();
        var before = after with
        {
            Entities = after.Entities.Where(entity => !newTables.Contains(entity.LogicalName))
                .Select(entity => entity with { Fields = [], Keys = [] }).ToArray(),
            Components = []
        };

        if (fault == "none")
        {
            G2ReadbackTests.VerifyExport(definition, before, after);
            return;
        }

        var verse = after.Entities.Single(entity => entity.LogicalName == "new_verse");
        var changed = fault switch
        {
            "inactive key" => after with { Entities = after.Entities.Select(entity => entity == verse
                ? entity with { Keys = [verse.Keys[0] with { Status = "InProgress" }] } : entity).ToArray() },
            "extra choice" => after with { Entities = after.Entities.Select(entity => entity == verse
                ? entity with { Fields = verse.Fields.Select(field => field.Type == "choice"
                    ? field with { Options = [.. field.Options, 100000042] } : field).ToArray() } : entity).ToArray() },
            "extra entity" => after with { Entities = [.. after.Entities, verse with { Id = Guid.NewGuid(), LogicalName = "new_unapproved" }] },
            "lost table" => after with { Entities = after.Entities.Where(entity => entity.LogicalName != "new_dedication").ToArray() },
            "wrong identity" => after with { OrganizationId = Guid.NewGuid() },
            _ => throw new ArgumentOutOfRangeException(nameof(fault))
        };
        Assert.Throws<InvalidDataException>(() => G2ReadbackTests.VerifyExport(definition, before, changed));
    }

    /// <summary>只允許 CR-B-012 的 CareLog 原操作欄鍵新增，且拒絕任何同批未核准鍵。</summary>
    [Fact]
    public void CRB012_CareLog_Readback_AllowsItsSingleNewKeyAndRejectsExtraKeys()
    {
        var definition = SchemaFiles.LoadG2ProductPhase(DeploymentCli.FindRepositoryRoot());
        var complete = SchemaPlannerTests.CompleteSnapshot(definition with
        {
            Entities = [.. definition.Entities.Select(entity => entity with
            {
                Fields = entity.Fields.Select(field => field with { Phase = 1 }).ToArray()
            }), new SchemaEntity { LogicalName = "account" }, new SchemaEntity { LogicalName = "contact" }]
        });
        var after = complete with
        {
            Organization = "goodshepherd20",
            OrganizationId = new Guid("ec4d281b-bbe7-f111-8cce-00155d007916"),
            Entities = complete.Entities.Select(entity => entity.LogicalName == "new_carelog"
                ? entity with { OptimisticConcurrency = true }
                : entity).ToArray()
        };
        var completeCareLog = after.Entities.Single(entity => entity.LogicalName == "new_carelog");
        var operationField = Assert.Single(completeCareLog.Fields, field => field.LogicalName == "new_operationid");
        var operationKey = Assert.Single(completeCareLog.Keys, key => key.LogicalName == "new_ak_carelog_operation");
        var before = after with
        {
            Entities = after.Entities.Select(entity => entity.LogicalName == "new_carelog"
                ? entity with
                {
                    Fields = entity.Fields.Where(field => field.LogicalName != "new_operationid").ToArray(),
                    Keys = []
                }
                : entity).ToArray(),
            Components = after.Components.Where(component => component.ObjectId != operationField.Id &&
                component.ObjectId != operationKey.Id).ToArray()
        };

        G2ReadbackTests.VerifyCareLogOperationAddOnly(before, after);

        var extraKeyAfter = after with
        {
            Entities = after.Entities.Select(entity => entity.LogicalName == "new_carelog"
                ? entity with
                {
                    Keys = [.. entity.Keys, new SchemaKeyState(Guid.NewGuid(), "new_ak_carelog_unapproved",
                        ["new_tenantid"], "Active")]
                }
                : entity).ToArray()
        };
        Assert.Throws<InvalidDataException>(() => G2ReadbackTests.VerifyCareLogOperationAddOnly(before, extraKeyAfter));
    }
}
