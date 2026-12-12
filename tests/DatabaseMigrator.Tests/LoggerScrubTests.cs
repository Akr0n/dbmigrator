using DatabaseMigrator.Core.Services;
using Xunit;

namespace DatabaseMigrator.Tests;

/// <summary>
/// Raw exception messages written to debug.log / error.log may contain connection strings
/// (Password=...) or Oracle DDL (IDENTIFIED BY ...). ScrubSecrets must mask every credential
/// value so logs never hold readable passwords (SECURITY.md rule #7).
/// </summary>
public class LoggerScrubTests
{
    [Fact]
    public void ScrubMasksSqlPasswordAssignment()
    {
        const string input = "Login failed for user 'sa'. Password=Sup3rS3cret!; Trusted_Connection=no";
        var result = LoggerService.ScrubSecrets(input);

        Assert.DoesNotContain("Sup3rS3cret!", result);
        Assert.Contains("Password=***", result);
    }

    [Fact]
    public void ScrubMasksQuotedOraclePassword()
    {
        const string input = "Password=\"p@ss;word\";User Id=scott";
        var result = LoggerService.ScrubSecrets(input);

        Assert.DoesNotContain("p@ss", result);
        Assert.Contains("Password=***", result);
        Assert.Contains("User Id=scott", result); // non-secret parts stay intact
    }

    [Fact]
    public void ScrubMasksPwdAliasCaseInsensitive()
    {
        const string input = "connect string: PWD=hunter2;";
        var result = LoggerService.ScrubSecrets(input);

        Assert.DoesNotContain("hunter2", result);
        Assert.Contains("PWD=***", result);
    }

    [Fact]
    public void ScrubMasksOracleIdentifiedByQuoted()
    {
        const string input = "CREATE USER MIGR IDENTIFIED BY \"S3cr3t!\" failed";
        var result = LoggerService.ScrubSecrets(input);

        Assert.DoesNotContain("S3cr3t!", result);
        Assert.Contains("IDENTIFIED BY ***", result);
        Assert.Contains("CREATE USER MIGR", result);
    }

    [Fact]
    public void ScrubMasksOracleIdentifiedByBare()
    {
        const string input = "CREATE USER MIGR IDENTIFIED BY plainpass1";
        var result = LoggerService.ScrubSecrets(input);

        Assert.DoesNotContain("plainpass1", result);
        Assert.Contains("IDENTIFIED BY ***", result);
    }

    [Fact]
    public void ScrubMasksMultiplePasswordsInOneLine()
    {
        const string input = "src Password=alpha1; target Password=beta2;";
        var result = LoggerService.ScrubSecrets(input);

        Assert.DoesNotContain("alpha1", result);
        Assert.DoesNotContain("beta2", result);
    }

    [Fact]
    public void ScrubLeavesNonSecretTextUntouched()
    {
        const string input = "Connecting to server localhost, database FREEPDB1, port 1521";
        var result = LoggerService.ScrubSecrets(input);

        Assert.Equal(input, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ScrubHandlesNullOrEmpty(string? input)
    {
        var result = LoggerService.ScrubSecrets(input);
        Assert.Equal(string.Empty, result);
    }
}