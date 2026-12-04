/*
檔案整體說明
目的與定位：保護 G1-8 會友 CSV 的離線解析契約，供預覽與確認兩個入口共用。
主要功能與流程：對每案的合成 UTF-8 位元組注入違規資料，核對驗證失敗時不產生可寫入列，
並保留姓名相同而電話不同的兩筆候選，檔案識別以完整原始位元組的 SHA-256 為準。
邊界與生命週期：測試不借用主機、D365、檔案或真實會友資料。所有輸入與結果限當案記憶體，
無共享可變狀態或其他清理資源；結果僅證明離線解析，不代表交易或實機驗收。
*/
using System.Text;
using SpeechMessageProducts.GoodShepherd.Core.Import;
using Xunit;

namespace SpeechMessageProducts.GoodShepherd.Core.Tests.Import;

/// <summary>以合成範本鎖定可寫入候選的完整性、去識別錯誤及有界輸入。</summary>
public sealed class ImportValidatorTests
{
    /// <summary>同名不同電話保留兩筆；可選代碼留空時不需要讀取牧養資料。</summary>
    [Fact]
    public void Import_SameNameDifferentPhone_PreservesBothCandidates()
    {
        var result = Validate("同名,0900000001,\r\n同名,0900000002,\r\n");

        Assert.True(result.IsValid);
        Assert.Equal(2, result.AcceptedCount);
        Assert.Matches("^[A-F0-9]{64}$", result.FileSha256);
    }

    /// <summary>第二列有錯時丟棄第一列候選，錯誤僅含資料位置與固定代碼。</summary>
    [Fact]
    public void Import_AnyRowInvalid_NoWritableCandidate()
    {
        var result = Validate("甲,0900000001,\r\n乙,電話樣本,\r\n");
        var issue = Assert.Single(result.Issues);

        Assert.False(result.IsValid);
        Assert.Equal(0, result.AcceptedCount);
        Assert.Equal(3, issue.Line);
        Assert.Equal("invalid-phone", issue.Code);
    }

    /// <summary>同姓名、電話僅有格式分隔差異也屬檔內重複資料，整批拒絕。</summary>
    [Fact]
    public void Import_DuplicateNameAndCanonicalPhone_WithholdsEntireBatch()
    {
        var result = Validate("甲,0900000001,\r\n甲,0900-000-001,\r\n");

        Assert.False(result.IsValid);
        Assert.Equal(0, result.AcceptedCount);
        Assert.Equal("duplicate-member", Assert.Single(result.Issues).Code);
    }

    /// <summary>超過設定列數時第一列也不交付，錯誤指出首筆超額資料。</summary>
    [Fact]
    public void Import_RowLimitExceeded_RejectedWhole()
    {
        var result = ImportValidator.Validate(
            Encoding.UTF8.GetBytes(MemberImportTemplate.Header + "\r\n甲,0900000001,\r\n乙,0900000002,\r\n"), 1);

        Assert.False(result.IsValid);
        Assert.Equal(0, result.AcceptedCount);
        Assert.Equal("row-limit", Assert.Single(result.Issues).Code);
    }

    /// <summary>拒絕無效 UTF-8 與超額位元組。這兩種情況不進入逐列解析。</summary>
    [Fact]
    public void Import_InvalidBytesOrOversizedFile_IsRejected()
    {
        Assert.Equal("invalid-utf8", Assert.Single(ImportValidator.Validate([0xFF]).Issues).Code);
        Assert.Equal("file-size",
            Assert.Single(ImportValidator.Validate(new byte[MemberImportTemplate.MaximumBytes + 1]).Issues).Code);
    }

    /// <summary>Excel 引號長度、分隔符號與跳脫只採 CSV 語意，使用且只使用固定範本欄位。</summary>
    [Fact]
    public void Import_QuotedFieldsAndUtf8Bom_Validate()
    {
        var result = ImportValidator.Validate(
            Encoding.UTF8.GetBytes("\uFEFF" + MemberImportTemplate.Header + "\r\n\"林,\"\"小名\"\"\",\"0900000001\",\r\n"));

        Assert.True(result.IsValid);
        Assert.Equal(1, result.AcceptedCount);
    }

    /// <summary>未核定的教會欄位會改變標頭，檔案無法為匯入提供教會身分。</summary>
    [Fact]
    public void Import_TenantColumnInFile_IsRejected()
    {
        var result = ImportValidator.Validate(Encoding.UTF8.GetBytes(MemberImportTemplate.Header + ",教會"));

        Assert.Equal("invalid-header", Assert.Single(result.Issues).Code);
        Assert.Equal(0, result.AcceptedCount);
    }

    /// <summary>以當案固定標頭及指定合成資料列建立測試位元組。</summary>
    private static ImportPreview Validate(string rows) =>
        ImportValidator.Validate(Encoding.UTF8.GetBytes(MemberImportTemplate.Header + "\r\n" + rows));
}
