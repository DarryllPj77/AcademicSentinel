using AcademicSentinel.Server.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AcademicSentinel.Tests;

public sealed class TestAccountPolicyTests
{
    [Theory]
    [InlineData("teacher1@feutech.edu.ph", true)]
    [InlineData("teacher99999@feutech.edu.ph", true)]
    [InlineData("TEACHER_2@FEUTECH.EDU.PH", true)]
    [InlineData("instructor-12@feutech.edu.ph", true)]
    [InlineData("student1@fit.edu.ph", true)]
    [InlineData("student.25@fit.edu.ph", true)]
    [InlineData("special.cloudtest@fit.edu.ph", true)]
    [InlineData("real.person@feutech.edu.ph", false)]
    [InlineData("teacher1@gmail.com", false)]
    [InlineData("student1@gmail.com", false)]
    [InlineData("teacher1@fit.edu.ph", false)]
    [InlineData("student1@feutech.edu.ph", false)]
    [InlineData("teacher1@feutech.edu.ph.evil.example", false)]
    [InlineData("teacher1+alias@feutech.edu.ph", false)]
    [InlineData("myteacher1@feutech.edu.ph", false)]
    [InlineData("teacherjane@feutech.edu.ph", false)]
    [InlineData("student@fit.edu.ph\nattacker", false)]
    public void Only_reserved_names_and_explicit_exceptions_qualify(string email, bool allowed)
    {
        var config = Configuration();
        Assert.Equal(allowed, new TestAccountPolicy(config).Allows(email));
        config["Deployment:Mode"] = "Production";
        Assert.False(new TestAccountPolicy(config).Allows(email));
        config["Deployment:Mode"] = "Testing"; config["TestAccounts:Enabled"] = "false";
        Assert.False(new TestAccountPolicy(config).Allows(email));
    }

    private static IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Deployment:Mode"] = "Testing", ["TestAccounts:Enabled"] = "true",
        ["TestAccounts:AllowedEmails"] = "special.cloudtest@fit.edu.ph"
    }).Build();
}
