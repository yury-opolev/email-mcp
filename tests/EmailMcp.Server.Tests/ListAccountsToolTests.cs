using EmailMcp.Abstractions;
using EmailMcp.Server.Tools;
using FluentAssertions;
using Moq;

namespace EmailMcp.Server.Tests;

public class ListAccountsToolTests
{
    private const string ClientId = "123456789-abc.apps.googleusercontent.com";

    private static Mock<IAccountRegistry> NewRegistry(IReadOnlyList<EmailAccount> accounts, string? clientId)
    {
        var registry = new Mock<IAccountRegistry>();
        registry
            .Setup(r => r.ListAccountsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(accounts);
        registry
            .Setup(r => r.ResolveAliasAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(accounts.Count > 0 ? accounts[0].Alias : "default");
        registry
            .Setup(r => r.GetSharedClientIdAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(clientId);
        return registry;
    }

    [Fact]
    public async Task WithAccounts_ShowsTheSharedClientId()
    {
        var accounts = new[] { new EmailAccount("studio", null, DateTimeOffset.UtcNow) };
        var registry = NewRegistry(accounts, ClientId);

        var response = await ListAccountsTool.ListAccounts(registry.Object);

        response.Should().Contain("\"ClientId\"").And.Contain(ClientId);
    }

    [Fact]
    public async Task WithNoAccounts_StillShowsTheSharedClientId()
    {
        var registry = NewRegistry([], ClientId);

        var response = await ListAccountsTool.ListAccounts(registry.Object);

        response.Should().Contain(ClientId);
    }

    [Fact]
    public async Task WithNoClientConfigured_ShowsNoClientId()
    {
        var accounts = new[] { new EmailAccount("studio", null, DateTimeOffset.UtcNow) };
        var registry = NewRegistry(accounts, null);

        var response = await ListAccountsTool.ListAccounts(registry.Object);

        response.Should().NotContain("googleusercontent");
    }
}
