using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public sealed class GoogleAuthServiceTests
{
    [Fact]
    public async Task GoogleLogin_MalformedCredential_ReturnsBadRequest()
    {
        var service = new AuthService(
            Mock.Of<IUserRepository>(),
            Mock.Of<IPasswordHasher>(),
            Mock.Of<IAccessTokenIssuer>(),
            Mock.Of<IObjectStorage>(),
            Mock.Of<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(), TimeProvider.System,
            Options.Create(new GoogleAuthOptions { ClientId = "test-client-id" }));

        var exception = await Assert.ThrowsAsync<BadRequestException>(() =>
            service.GoogleLoginAsync(new GoogleLoginRequest
            {
                Credential = "header.payload.signature",
                ConsentAccepted = true
            }, TestContext.Current.CancellationToken));

        Assert.Equal("invalid_google_credential", exception.Code);
    }
}
