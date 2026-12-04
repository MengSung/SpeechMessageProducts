/*
檔案整體說明

目的與定位：保護線 C 新實體主表單 FormXml 產生器的確定性、欄位白名單與既有實體拒絕契約。
主要功能與流程：使用單一測試擁有的合成 SchemaDefinition、SchemaEntity、SchemaField 與 FormManifest 呼叫純產生器，解析輸出 XML，注入未知欄位、重複欄位、未啟用欄位、既有實體及無效語言代碼等故障。
依賴與隔離：只使用記憶體合成資料、System.Xml.Linq 與正式 FormXmlGenerator，不連接 D365、不讀 User Secrets、不建立 SDK 替身、檔案、連線、timer 或背景工作；每個案例自有區域資料，結束即由測試程序回收。
決定性斷言：相同 schema／manifest／LCID 必須產生相同 UTF-8 位元組；主名稱欄置於首列；每個控制項只綁定已列欄位；錯誤輸入整體拒絕；FormXml 位元組數小於讀取端 1 MiB 上限。
驗證限制：這些測試只證明離線 XML 產生契約，不代表 D365 9.1 接受、建立、發布或讀回表單；實機驗收另由 G1-0b LiveGS2 負責。
*/
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using SpeechMessage.Dynamics.Deployment.Schema;
using SpeechMessage.Dynamics.Deployment.Ui;
using Xunit;

namespace SpeechMessage.Dynamics.Deployment.Tests.Ui;

/// <summary>以合成 schema 驗證純 FormXml 產生器的穩定輸出與 fail-closed 行為。</summary>
public sealed class FormXmlGeneratorTests
{
    /// <summary>同一輸入必須產生相同位元組，並依 manifest 明列順序輸出主要名稱與其他欄位。</summary>
    [Fact]
    public void FormGenerator_SameManifest_SameBytes()
    {
        var schema = CreateSchema();
        var manifest = CreateForm("new_name", "new_email");

        var first = FormXmlGenerator.Generate(schema, manifest, 1028);
        var second = FormXmlGenerator.Generate(schema, manifest, 1028);

        Assert.Equal(Encoding.UTF8.GetBytes(first), Encoding.UTF8.GetBytes(second));
        var xml = XDocument.Parse(first);
        var attributes = xml.Descendants("control")
            .Select(control => (string?)control.Attribute("datafieldname")).ToArray();
        Assert.Collection(attributes,
            attribute => Assert.Equal("new_name", attribute),
            attribute => Assert.Equal("new_email", attribute));
        Assert.Equal("general", (string?)Assert.Single(xml.Descendants("tab")).Attribute("name"));
        Assert.Equal("details", (string?)Assert.Single(xml.Descendants("section")).Attribute("name"));
        Assert.All(xml.Descendants("label"), label => Assert.Equal(1028, (int?)label.Attribute("languagecode")));
    }

    /// <summary>多個 section 必須保留各自欄數與欄位順序，控制項不得跨 section 移動。</summary>
    [Fact]
    public void Generate_MultipleSectionsPreserveLayoutAndAttributeOrder()
    {
        var schema = CreateSchema(fields:
        [
            new SchemaField { LogicalName = "new_name", DisplayName = "名稱", Type = "string", Phase = 1 },
            new SchemaField { LogicalName = "new_email", DisplayName = "電子郵件", Type = "string", Phase = 1 },
            new SchemaField { LogicalName = "new_phone", DisplayName = "電話", Type = "string", Phase = 1 }
        ]);
        var manifest = new FormManifest
        {
            Entity = "new_example",
            Name = "一般資料",
            Tabs =
            [
                new FormTabManifest
                {
                    Name = "general",
                    Label = "一般",
                    Sections =
                    [
                        new FormSectionManifest
                        {
                            Name = "identity",
                            Label = "基本資料",
                            Columns = 2,
                            Attributes = ["new_name", "new_email"]
                        },
                        new FormSectionManifest
                        {
                            Name = "contact",
                            Label = "聯絡資料",
                            Columns = 1,
                            Attributes = ["new_phone"]
                        }
                    ]
                }
            ]
        };

        var xml = XDocument.Parse(FormXmlGenerator.Generate(schema, manifest, 1028));
        var sections = xml.Descendants("section").ToArray();

        Assert.Collection(sections,
            section => Assert.Equal("identity", (string?)section.Attribute("name")),
            section => Assert.Equal("contact", (string?)section.Attribute("name")));
        Assert.Collection(sections[0].Elements("rows").Elements("row").Single().Elements("cell"),
            _ => { }, _ => { });
        Assert.Single(sections[1].Elements("rows").Elements("row").Single().Elements("cell"));
        Assert.Equal("new_name", (string?)sections[0].Descendants("control").First().Attribute("datafieldname"));
        Assert.Equal("new_email", (string?)sections[0].Descendants("control").Last().Attribute("datafieldname"));
        Assert.Equal("new_phone", (string?)sections[1].Descendants("control").Single().Attribute("datafieldname"));
    }

    /// <summary>manifest 引用的欄位不在目標實體 schema 時必須整份拒絕，不能產生局部 XML。</summary>
    [Fact]
    public void FormGenerator_UnknownAttribute_Rejected()
    {
        Assert.Throws<InvalidDataException>(() => FormXmlGenerator.Generate(
            CreateSchema(), CreateForm("new_missing"), 1028));
    }

    /// <summary>重複欄位或 phase 高於 ActivePhase 的欄位均不可進入主表單候選。</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("inactive")]
    public void Generate_DuplicateOrInactiveAttributeIsRejected(string fault)
    {
        var schema = CreateSchema(activePhase: 1, emailPhase: fault == "inactive" ? 2 : 1);
        var manifest = fault == "duplicate"
            ? CreateForm("new_email", "new_email")
            : CreateForm("new_email");

        Assert.Throws<InvalidDataException>(() => FormXmlGenerator.Generate(schema, manifest, 1028));
    }

    /// <summary>既有表單不得由新實體主表單產生器修改或重建。</summary>
    [Fact]
    public void FormGenerator_ExistingEntity_Refused()
    {
        var schema = CreateSchema(entityName: "account", isNew: false);

        Assert.Throws<InvalidDataException>(() => FormXmlGenerator.Generate(
            schema, CreateForm(["new_name"], "account"), 1028));
    }

    /// <summary>無效 LCID 必須 fail closed，避免 XML 標籤被寫入不受支援的語言識別。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(99999)]
    public void Generate_InvalidLanguageCodeIsRejected(int languageCode)
    {
        Assert.Throws<InvalidDataException>(() => FormXmlGenerator.Generate(
            CreateSchema(), CreateForm("new_name", "new_email"), languageCode));
    }

    /// <summary>最大的受支援欄位集合仍須產生低於讀取上限的完整主表單節點與控制項。</summary>
    [Fact]
    public void Generate_ProducesBoundedMainFormShape()
    {
        var fields = Enumerable.Range(0, 127)
            .Select(index => new SchemaField
            {
                LogicalName = $"new_field{index:D3}",
                DisplayName = $"欄位 {index:D3}",
                Type = "string",
                Phase = 1
            })
            .Prepend(new SchemaField
            {
                LogicalName = "new_name",
                DisplayName = "名稱",
                Type = "string",
                Phase = 1
            }).ToArray();
        var schema = CreateSchema(fields: fields);
        var manifest = new FormManifest
        {
            Entity = "new_example",
            Name = "一般資料",
            Tabs =
            [
                new FormTabManifest
                {
                    Name = "general",
                    Label = "一般資料",
                    Sections =
                    [
                        new FormSectionManifest
                        {
                            Name = "details_a",
                            Label = "詳細資料 A",
                            Columns = 4,
                            Attributes = fields.Take(64).Select(field => field.LogicalName).ToArray()
                        },
                        new FormSectionManifest
                        {
                            Name = "details_b",
                            Label = "詳細資料 B",
                            Columns = 4,
                            Attributes = fields.Skip(64).Select(field => field.LogicalName).ToArray()
                        }
                    ]
                }
            ]
        };

        var xmlText = FormXmlGenerator.Generate(schema, manifest, 1028);

        Assert.True(Encoding.UTF8.GetByteCount(xmlText) < 1_048_576);
        var xml = XDocument.Parse(xmlText);
        Assert.Equal("form", xml.Root?.Name.LocalName);
        Assert.Single(xml.Descendants("tab"));
        Assert.Collection(xml.Descendants("section"),
            section => Assert.Equal("details_a", (string?)section.Attribute("name")),
            section => Assert.Equal("details_b", (string?)section.Attribute("name")));
        Assert.Equal(fields.Length, xml.Descendants("cell").Count());
        Assert.Equal(fields.Length, xml.Descendants("control").Count());
        Assert.All(xml.Descendants("control"), control =>
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)control.Attribute("classid")));
            Assert.Equal((string?)control.Attribute("id"), (string?)control.Attribute("datafieldname"));
        });
        Assert.All(xml.Descendants("label"), label => Assert.Equal(1028, (int?)label.Attribute("languagecode")));
    }

    /// <summary>建立每案獨占的純 schema 候選；不建立 SDK、檔案或可變全域狀態。</summary>
    private static SchemaDefinition CreateSchema(string entityName = "new_example", bool isNew = true,
        int activePhase = 2, int emailPhase = 1, SchemaField[]? fields = null)
    {
        fields ??=
        [
            new SchemaField { LogicalName = "new_name", DisplayName = "名稱", Type = "string", Phase = 1 },
            new SchemaField { LogicalName = "new_email", DisplayName = "電子郵件", Type = "string", Phase = emailPhase }
        ];

        return new SchemaDefinition
        {
            ActivePhase = activePhase,
            Entities =
            [
                new SchemaEntity
                {
                    LogicalName = entityName,
                    DisplayName = "範例",
                    PluralName = "範例",
                    IsNew = isNew,
                    PrimaryName = "new_name",
                    Fields = fields
                }
            ]
        };
    }

    /// <summary>建立本案例專屬 manifest，保留呼叫端指定的欄位順序。</summary>
    private static FormManifest CreateForm(params string[] attributes) =>
        CreateForm(attributes, "new_example");

    /// <summary>建立指定實體的 manifest，其他身份固定為合成值且不跨案例共用。</summary>
    private static FormManifest CreateForm(string[] attributes, string entity) => new()
    {
        Entity = entity,
        Name = "一般資料",
        Tabs =
        [
            new FormTabManifest
            {
                Name = "general",
                Label = "一般資料",
                Sections =
                [
                    new FormSectionManifest
                    {
                        Name = "details",
                        Label = "詳細資料",
                        Columns = 2,
                        Attributes = attributes
                    }
                ]
            }
        ]
    };
}
