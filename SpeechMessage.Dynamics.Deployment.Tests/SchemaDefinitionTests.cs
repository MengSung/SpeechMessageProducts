/*
 * 檔案整體說明
 *
 * 目的與定位：本檔用獨立於產品清單的附錄A期望，驗結構schema解析／hash契約；它保護正式結構內容，而不只是檔案存在。
 * 測試範圍：九個受管實體、四新表／唯一鍵、Account與Contact欄位、phase 1至10邊界及後期key欄、P8奉獻lookup、日期UserLocal/DateAndTime與加密欄位安全。
 * 故障注入：未知及重複JSON屬性、重複表／欄、null欄位／鍵集合、非法名稱／型別、錯phase、
 * 缺key欄與錯日期行為；任何錯誤必須以受控資料錯誤拒絕整個候選。
 * 決定性斷言：P4永豐欄不能參與P1、key順序與choice正式值精確符合附錄；phase 9／10主名稱與key欄可驗證，11拒絕；完整同檔hash穩定。
 * 依賴與生命週期：只讀本worktree正式schema，各案獨立暫存JSON由WithFile建立並在finally刪除；不連D365、不讀憑證、不持有背景資源。
 * 維護要求：新增結構須先更新獨立業務期望及失敗樣本；不能從被測清單反推自身oracle，也不能把本離線契約稱為P1-12實機通過。
 */
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using SpeechMessage.Dynamics.Deployment.Schema;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests;

/// <summary>以附錄A的獨立欄位期望保護唯一結構清單；只讀repo定義與操作專屬暫存檔，不連D365或取得憑證。</summary>
public sealed class SchemaDefinitionTests
{
    /// <summary>附錄A.2獨立核對的正式語言來源數值，不從產品定義反推期望。</summary>
    private static readonly int[] LanguageSourceValues = { 100000000, 100000001, 100000002 };
    /// <summary>附錄A.6正式唯一鍵順序，不能由被測清單生成自身oracle。</summary>
    private static readonly string[] LocalizedKeyFields = { "new_accountid", "new_key", "new_culture" };
    /// <summary>正式清單須含九個受管實體、四新表、四十一欄與四唯一鍵；既有P1／P4／P5斷言不因P8欄位成長而放寬。</summary>
    [Fact]
    public void Load_FormalSchema_MatchesAppendixAAndPhaseBoundaries()
    {
        var schema = SchemaFiles.Load(SchemaPath());
        Assert.Equal("SpeechMessageCore", schema.Solution);
        Assert.Equal("new", schema.Prefix);
        Assert.Equal(8, schema.ActivePhase);
        var withoutActivePhase = JsonNode.Parse(File.ReadAllText(SchemaPath(), Encoding.UTF8))!.AsObject();
        withoutActivePhase.Remove("activePhase");
        WithFile(withoutActivePhase.ToJsonString(), path => Assert.Equal(1, SchemaFiles.Load(path).ActivePhase));
        Assert.Equal(9, schema.Entities.Count);
        Assert.Equal(41, schema.Entities.Sum(entity => entity.Fields.Count));
        Assert.Equal(4, schema.Entities.Count(entity => entity.IsNew));
        Assert.Equal(4, schema.Entities.Sum(entity => entity.Keys.Count));
        var account = schema.Entities.Single(entity => entity.LogicalName == "account");
        Assert.Equal(6, account.Fields.Count(field => field.Phase == 1));
        Assert.Equal(4, account.Fields.Single(field => field.LogicalName == "new_sinopacprofile").Phase);
        Assert.Equal("new_linechannel", account.Fields.Single(field => field.LogicalName == "new_linechannelid").Target);
        var profile = account.Fields.Single(field => field.LogicalName == "new_lessonprogressionprofile");
        Assert.Equal(5, profile.Phase);
        Assert.Equal("string", profile.Type);
        Assert.Equal(64, profile.MaxLength);
        Assert.False(profile.Required);
        var lessonRecord = schema.Entities.Single(entity => entity.LogicalName == "new_stor_lessons");
        Assert.False(lessonRecord.IsNew);
        var saveFlag = Assert.Single(lessonRecord.Fields);
        Assert.Equal("new_saved_flag", saveFlag.LogicalName);
        Assert.Equal(5, saveFlag.Phase);
        Assert.Equal("string", saveFlag.Type);
        Assert.Equal(2000, saveFlag.MaxLength);
        Assert.False(saveFlag.Required);
        var contact = schema.Entities.Single(entity => entity.LogicalName == "contact");
        Assert.Equal(2, contact.Fields.Count);
        Assert.Equal(LanguageSourceValues, contact.Fields.Single(field => field.LogicalName == "new_languagesource").Options.Select(option => option.Value));
        var localized = schema.Entities.Single(entity => entity.LogicalName == "new_localizedtext");
        Assert.True(localized.Audit);
        Assert.Equal(LocalizedKeyFields, Assert.Single(localized.Keys).Attributes);
        Assert.Equal(2000, localized.Fields.Single(field => field.LogicalName == "new_text").MaxLength);
        var channel = schema.Entities.Single(entity => entity.LogicalName == "new_linechannel");
        Assert.All(channel.Fields.Where(field => field.LogicalName.EndsWith("encrypted", StringComparison.Ordinal)), field => Assert.True(field.Secured));
        var outbound = schema.Entities.Single(entity => entity.LogicalName == "new_outboundtask");
        Assert.True(outbound.OptimisticConcurrency);
        var dates = schema.Entities.SelectMany(entity => entity.Fields).Where(field => field.Type == "datetime").ToArray();
        Assert.Equal(4, dates.Length);
        Assert.All(dates, field => { Assert.Equal("UserLocal", field.Behavior); Assert.Equal("DateAndTime", field.Format); });
    }

    /// <summary>保護P8只為兩個核定舊實體規劃optional奉獻類別lookup；synthetic schema test不代表D365已存在或已發布欄位。</summary>
    [Fact]
    public void Schema_OfferingLookups_PlannedForFeeAndDedicationBooking()
    {
        var schema = SchemaFiles.Load(SchemaPath());
        Assert.Equal(8, schema.ActivePhase);

        foreach (var entityName in new[] { "new_fee", "new_dedication_booking" })
        {
            var entity = Assert.Single(schema.Entities.Where(candidate => candidate.LogicalName == entityName));
            Assert.False(entity.IsNew);
            var lookup = Assert.Single(entity.Fields.Where(field => field.LogicalName == "new_offeringcategoryid"));
            Assert.Equal("lookup", lookup.Type);
            Assert.Equal("new_offeringcategory", lookup.Target);
            Assert.Equal(8, lookup.Phase);
            Assert.False(lookup.Required);
        }
    }

    /// <summary>未知／重複欄位或JSON屬性、非法識別、錯phase、缺key欄及變更日期行為都須在SDK之前拒絕，不能靜默略過。</summary>
    /// <param name="fault">獨立注入的清單錯誤種類。</param>
    [Theory]
    [InlineData("unknown-property")]
    [InlineData("duplicate-property")]
    [InlineData("duplicate-entity")]
    [InlineData("duplicate-field")]
    [InlineData("invalid-name")]
    [InlineData("unknown-type")]
    [InlineData("invalid-phase")]
    [InlineData("active-phase-low")]
    [InlineData("active-phase-high")]
    [InlineData("missing-key-field")]
    [InlineData("wrong-date")]
    [InlineData("unknown-existing-entity")]
    [InlineData("extra-existing-field")]
    [InlineData("wrong-existing-lookup-target")]
    public void Load_InvalidDefinition_RejectsEntireCandidate(string fault)
    {
        var text = File.ReadAllText(SchemaPath(), Encoding.UTF8);
        var candidate = JsonNode.Parse(text)!.AsObject();
        var entity = candidate["entities"]![0]!.AsObject();
        var field = entity["fields"]![0]!.AsObject();
        switch (fault)
        {
            case "unknown-property": candidate["password"] = "synthetic-not-a-secret"; break;
            case "duplicate-property": text = text.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1", StringComparison.Ordinal); break;
            case "duplicate-entity": candidate["entities"]!.AsArray().Add(entity.DeepClone()); break;
            case "duplicate-field": entity["fields"]!.AsArray().Add(field.DeepClone()); break;
            case "invalid-name": field["logicalName"] = "new_field</xml>"; break;
            case "unknown-type": field["type"] = "unsupported"; break;
            case "invalid-phase": field["phase"] = 0; break;
            case "active-phase-low": candidate["activePhase"] = 0; break;
            case "active-phase-high": candidate["activePhase"] = 11; break;
            case "missing-key-field": candidate["entities"]![2]!["keys"]![0]!["attributes"]![0] = "new_missing"; break;
            case "wrong-date": entity["fields"]![4]!["behavior"] = "DateOnly"; break;
            case "unknown-existing-entity":
                candidate["entities"]!.AsArray().Single(item => item!["logicalName"]!.GetValue<string>() == "new_fee")!["logicalName"] = "new_unapproved_table";
                break;
            case "extra-existing-field":
                candidate["entities"]!.AsArray().Single(item => item!["logicalName"]!.GetValue<string>() == "new_fee")!["fields"]!.AsArray()
                    .Add(candidate["entities"]!.AsArray()[0]!["fields"]![0]!.DeepClone());
                break;
            case "wrong-existing-lookup-target":
                candidate["entities"]!.AsArray().Single(item => item!["logicalName"]!.GetValue<string>() == "new_fee")!["fields"]![0]!["target"] = "account";
                break;
        }
        if (fault != "duplicate-property") text = candidate.ToJsonString();
        WithFile(text, path => Assert.ThrowsAny<Exception>(() => SchemaFiles.Load(path)));
    }

    /// <summary>schema phase 9 與 10 必須可解析且納入操作候選，11 則由同組拒絕矩陣 fail closed。</summary>
    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    public void Load_PhaseNineAndTen_AreSupported(int phase)
    {
        var candidate = JsonNode.Parse(File.ReadAllText(SchemaPath(), Encoding.UTF8))!.AsObject();
        candidate["activePhase"] = phase;
        var offering = candidate["entities"]!.AsArray()
            .Single(item => item!["logicalName"]!.GetValue<string>() == "new_offeringcategory")!;
        var phaseField = new JsonObject
        {
            ["logicalName"] = $"new_phase{phase}field",
            ["displayName"] = "階段欄位",
            ["type"] = "string",
            ["phase"] = phase,
            ["maxLength"] = 32
        };
        offering["fields"]!.AsArray().Add(phaseField);
        offering["fields"]!.AsArray().Single(field => field!["logicalName"]!.GetValue<string>() == "new_name")!["phase"] = phase;
        offering["keys"]!.AsArray().Add(new JsonObject
        {
            ["logicalName"] = $"new_phase{phase}key",
            ["attributes"] = new JsonArray("new_accountid", $"new_phase{phase}field")
        });

        WithFile(candidate.ToJsonString(), path =>
        {
            var schema = SchemaFiles.Load(path);
            Assert.Equal(phase, schema.ActivePhase);
            Assert.Equal(phase, Assert.Single(schema.Entities.Single(entity => entity.LogicalName == "new_offeringcategory").Fields,
                field => field.LogicalName == $"new_phase{phase}field").Phase);
            var phaseKey = Assert.Single(schema.Entities.Single(entity => entity.LogicalName == "new_offeringcategory").Keys,
                key => key.LogicalName == $"new_phase{phase}key");
            Assert.Collection(phaseKey.Attributes,
                attribute => Assert.Equal("new_accountid", attribute),
                attribute => Assert.Equal($"new_phase{phase}field", attribute));
        });
    }

    /// <summary>既有表白名單驗證在欄位集合為null時必須回受控資料錯誤，不得以NullReferenceException洩漏實作細節。</summary>
    /// <param name="collection">注入為null的結構集合。</param>
    [Theory]
    [InlineData("fields")]
    [InlineData("keys")]
    public void Load_ExistingEntityNullCollections_RejectsWithInvalidData(string collection)
    {
        var candidate = JsonNode.Parse(File.ReadAllText(SchemaPath(), Encoding.UTF8))!.AsObject();
        var entity = candidate["entities"]!.AsArray()
            .Single(item => item!["logicalName"]!.GetValue<string>() == "new_fee")!.AsObject();
        entity[collection] = null;

        WithFile(candidate.ToJsonString(), path =>
            Assert.Throws<InvalidDataException>(() => SchemaFiles.Load(path)));
    }

    /// <summary>讀取及hash只有結構定義；同檔兩次hash一致，任一正式欄位異動必須改hash，不把不可辨識的未知值納入計畫。</summary>
    [Fact]
    public void Hash_DefinitionChanges_InvalidateReviewedPlan()
    {
        var schema = SchemaFiles.Load(SchemaPath());
        var original = SchemaFiles.Hash(schema);
        Assert.Equal(64, original.Length);
        Assert.Equal(original, SchemaFiles.Hash(SchemaFiles.Load(SchemaPath())));
        var candidate = JsonNode.Parse(File.ReadAllText(SchemaPath(), Encoding.UTF8))!;
        candidate["entities"]![0]!["fields"]![0]!["maxLength"] = 17;
        WithFile(candidate.ToJsonString(), path => Assert.NotEqual(original, SchemaFiles.Hash(SchemaFiles.Load(path))));
    }

    /// <summary>固定找本worktree的方案根，不能回退到父worktree或讀其他分支的清單。</summary>
    internal static string SchemaPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SpeechMessageProducts.sln"))) directory = directory.Parent;
        return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException(), "d365", "schema", "speechmessagecore.schema.json");
    }

    /// <summary>每案唯一暫存檔由本方法擁有；寫入、驗證與故障皆在finally移除，不保留設定或開啟stream。</summary>
    private static void WithFile(string content, Action<string> action)
    {
        var path = Path.Combine(Path.GetTempPath(), "p111-schema-" + Guid.NewGuid().ToString("N") + ".json");
        try { File.WriteAllText(path, content, new UTF8Encoding(false)); action(path); }
        finally { File.Delete(path); }
    }
}
