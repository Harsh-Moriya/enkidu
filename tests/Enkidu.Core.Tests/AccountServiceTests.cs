using Enkidu.Core.Accounts;

namespace Enkidu.Core.Tests;

public sealed class AccountServiceTests
{
    // Microsoft names a right with or without the address of Graph before it, and in either case.
    [Theory]
    [InlineData("Mail.ReadWrite Mail.Send", true)]
    [InlineData("openid https://graph.microsoft.com/Mail.ReadWrite https://graph.microsoft.com/mail.send", true)]
    [InlineData("Mail.ReadWrite", false)]
    [InlineData(null, false)]
    public void A_part_is_granted_only_with_all_its_rights(string? scope, bool granted) =>
        Assert.Equal(granted, AccountService.OfServer("outlook")!.GrantedBy(scope));
}
