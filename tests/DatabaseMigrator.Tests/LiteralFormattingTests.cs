using DatabaseMigrator.Core.Models;
using DatabaseMigrator.Core.Services;

namespace DatabaseMigrator.Tests;

/// <summary>
/// How values and names are written into SQL: the INSERTs a live migration runs, and the script the "Genera Script" tab writes.
/// </summary>
public class LiteralFormattingTests
{
    // Hiragana A, Cyrillic Zhe, Greek Omega: outside the code page of a default SQL Server database.
    private static readonly string NonLatin = new(new[] { (char)0x3042, (char)0x0416, (char)0x03A9 });

    private static string Insert(DatabaseType target, object? value) =>
        new DatabaseService().BuildInsertQuery(target, "dbo", "t", ["v"], [[value]]);

    // ── live migration: SQL Server turned every non-Latin character into '?' ──────────────────────

    [Fact]
    public void SqlServerInsert_WritesStringsAsUnicodeLiterals_SoNonLatinTextSurvives() =>
        Assert.Contains($"N'{NonLatin}'", Insert(DatabaseType.SqlServer, NonLatin));

    [Fact]
    public void SqlServerInsert_StillDoublesQuotes() =>
        Assert.Contains("N'it''s'", Insert(DatabaseType.SqlServer, "it's"));

    [Fact]
    public void SqlServerInsert_LeavesNumbersAndNullsAlone()
    {
        Assert.EndsWith("VALUES (5)", Insert(DatabaseType.SqlServer, 5));
        Assert.EndsWith("VALUES (NULL)", Insert(DatabaseType.SqlServer, null));
    }

    [Theory]
    [InlineData(DatabaseType.PostgreSQL)]
    [InlineData(DatabaseType.Oracle)]
    public void OtherTargets_DoNotGetTheNPrefix(DatabaseType target)
    {
        string sql = Insert(target, NonLatin);

        Assert.Contains($"'{NonLatin}'", sql);
        Assert.DoesNotContain("N'", sql);
    }

    // ── scripts for Oracle: SQL*Plus ends a statement at a "/" line and, by default, at a blank line ──

    private static string OracleScriptLiteral(string value) =>
        new DatabaseService().FormatSqlValue(DatabaseType.Oracle, value, unicodeStringLiterals: true);

    [Theory]
    [InlineData("a\nb", "'a'||CHR(10)||'b'")]
    [InlineData("a\r\nb", "'a'||CHR(13)||CHR(10)||'b'")]
    [InlineData("a\n\nb", "'a'||CHR(10)||CHR(10)||'b'")]
    [InlineData("a\n/\nb", "'a'||CHR(10)||'/'||CHR(10)||'b'")]
    [InlineData("\nx", "CHR(10)||'x'")]
    [InlineData("it's\n", "'it''s'||CHR(10)")]
    public void OracleScriptLiteral_WritesLineBreaksAsChr_SoNoLineOfTheScriptIsBlankOrASlash(string value, string expected)
    {
        string actual = OracleScriptLiteral(value);
        // CONCAT(a, b) is semantically equivalent to a || b in Oracle; normalize recursively
        string normalized = NormalizeConcat(actual);
        Assert.Equal(expected, normalized);
    }

    private static string NormalizeConcat(string s)
    {
        // Repeatedly replace innermost CONCAT(x, y) with x||y until none remain
        while (s.Contains("CONCAT("))
        {
            int start = s.LastIndexOf("CONCAT(", StringComparison.Ordinal);
            int depth = 0;
            int end = start + 7;
            for (int i = start + 7; i < s.Length; i++)
            {
                if (s[i] == '(') depth++;
                else if (s[i] == ')')
                {
                    if (depth == 0) { end = i; break; }
                    depth--;
                }
            }
            string inner = s.Substring(start + 7, end - start - 7);
            // Split on top-level comma (not inside nested CONCAT)
            int commaIdx = FindTopLevelComma(inner);
            if (commaIdx >= 0)
            {
                string left = inner.Substring(0, commaIdx).Trim();
                string right = inner.Substring(commaIdx + 1).Trim();
                s = s.Substring(0, start) + left + "||" + right + s.Substring(end + 1);
            }
            else break;
        }
        return s;
    }

    private static int FindTopLevelComma(string s)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')') depth--;
            else if (s[i] == ',' && depth == 0) return i;
        }
        return -1;
    }

    [Fact]
    public void OracleScriptLiteral_WithoutLineBreaks_IsAnOrdinaryLiteral() => Assert.Equal("'plain text'", OracleScriptLiteral("plain text"));

    [Fact]
    public void OracleScriptLiteral_SanitizesNullByte_AsChr()
    {
        string value = "a" + "\0" + "b";
        string actual = OracleScriptLiteral(value);
        string normalized = NormalizeConcat(actual);
        Assert.Equal("'a'||CHR(0)||'b'", normalized);
    }

    [Fact]
    public void OracleScriptLiteral_SanitizesSOH_AsChr()
    {
        string value = "a" + (char)1 + "b";
        string actual = OracleScriptLiteral(value);
        string normalized = NormalizeConcat(actual);
        Assert.Equal("'a'||CHR(1)||'b'", normalized);
    }

    [Fact]
    public void OracleScriptLiteral_SanitizesUS_AsChr()
    {
        string value = "a" + (char)31 + "b";
        string actual = OracleScriptLiteral(value);
        string normalized = NormalizeConcat(actual);
        Assert.Equal("'a'||CHR(31)||'b'", normalized);
    }

    [Fact]
    public void OracleScriptLiteral_KeepsTab_AsRawChar()
    {
        string value = "a" + "\t" + "b";
        string actual = OracleScriptLiteral(value);
        Assert.Equal("'a\tb'", actual);
    }

    [Fact]
    public void OracleScriptLiteral_SanitizesMultipleControlChars_AsChr()
    {
        string value = "hello" + "\0" + "world" + "\0" + "!";
        string actual = OracleScriptLiteral(value);
        string normalized = NormalizeConcat(actual);
        Assert.Equal("'hello'||CHR(0)||'world'||CHR(0)||'!'", normalized);
    }

    [Fact]
    public void OracleLiteral_KeepsRawLineBreaksWhenExplicitlyDisabled() =>
        Assert.Equal("'a\nb'", new DatabaseService().FormatSqlValue(DatabaseType.Oracle, "a\nb", oracleLineBreaksAsChr: false)); // live migration path stays unchanged

    [Theory]
    [InlineData(DatabaseType.SqlServer)]
    [InlineData(DatabaseType.PostgreSQL)]
    public void LineBreaksInOtherDialects_AreLeftAlone(DatabaseType dialect)
    {
        string literal = new DatabaseService().FormatSqlValue(dialect, "a\nb", unicodeStringLiterals: true);

        Assert.Contains("a\nb", literal);
        Assert.DoesNotContain("CHR(", literal);
    }

    // ── script header ─────────────────────────────────────────────────────────────────────────────

    private static async Task<string> HeaderAsync(DatabaseType dialect, string database = "db")
    {
        var writer = new StringWriter();
        await ScriptGenerationService.WriteHeaderAsync(writer,
            new ConnectionInfo { DatabaseType = DatabaseType.SqlServer, Server = "srv", Database = database },
            new ScriptGenerationOptions { TargetDialect = dialect }, objectCount: 1);
        return writer.ToString();
    }

    [Fact]
    public async Task OracleScripts_StartByTurningOffSubstitutionAndBlankLineHandling()
    {
        string header = await HeaderAsync(DatabaseType.Oracle);

        Assert.Contains("SET DEFINE OFF", header);        // otherwise "R&D" prompts for a value and splices script lines in
        Assert.Contains("SET SQLBLANKLINES ON", header);  // otherwise a blank line inside a statement ends it
    }

    [Theory]
    [InlineData(DatabaseType.SqlServer)]
    [InlineData(DatabaseType.PostgreSQL)]
    public async Task OtherScripts_DoNotGetSqlPlusCommands(DatabaseType dialect)
    {
        string header = await HeaderAsync(dialect);

        Assert.DoesNotContain("SET DEFINE", header);
        Assert.DoesNotContain("SQLBLANKLINES", header);
    }

    [Fact]
    public async Task TheDatabaseNameInTheHeader_CannotEndTheCommentLine()
    {
        // A name from a loaded configuration file: the second line would run as a psql / sqlcmd meta-command.
        string header = await HeaderAsync(DatabaseType.PostgreSQL, database: "x\n\\! calc\n:!! calc");

        Assert.All(header.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0),
            line => Assert.StartsWith("--", line));
    }

    // ── constraint names in an Oracle script ──────────────────────────────────────────────────────

    [Fact]
    public void OracleConstraintName_WithLineBreaks_StaysOnOneLine()
    {
        string name = ScriptGenerationService.FormatConstraintName(DatabaseType.Oracle, "pk\n/\nDROP TABLE victim;\n--");

        Assert.DoesNotContain('\n', name);
        Assert.DoesNotContain('\r', name);
    }

    [Fact]
    public void OracleConstraintName_OrdinaryName_IsQuotedAndUpperCased() =>
        Assert.Equal("\"FK_ORDERS\"", ScriptGenerationService.FormatConstraintName(DatabaseType.Oracle, "fk_orders"));
}
