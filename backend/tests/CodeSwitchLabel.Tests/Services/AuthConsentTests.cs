using Microsoft.Extensions.DependencyInjection;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public sealed class AuthConsentTests
{
    [Fact]
    public async Task AcceptConsent_PdfUploadFails_DeletesUploadedSignature()
    {
        const long userId = 1;
        const string version = "v1";
        const string signature = "data:image/png;base64,iVBORw0KGgo=";
        var ct = TestContext.Current.CancellationToken;
        var users = new Mock<IUserRepository>();
        users.Setup(repo => repo.GetByIdAsync(userId, ct)).ReturnsAsync(new AppUser
        {
            UserId = userId,
            FullName = "Test Speaker",
            Email = "speaker@example.test"
        });
        users.Setup(repo => repo.ConsentVersionExistsAsync(version, ct)).ReturnsAsync(true);

        var storage = new Mock<IObjectStorage>();
        string? signatureKey = null;
        storage.Setup(store => store.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), "image/png", ct))
            .Callback<string, string, string, CancellationToken>((key, _, _, _) => signatureKey = key)
            .Returns(Task.CompletedTask);
        storage.Setup(store => store.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), "application/pdf", ct))
            .ThrowsAsync(new IOException("PDF upload failed"));
        await using var provider = new ServiceCollection().AddLogging().BuildServiceProvider();
        var service = new AuthService(users.Object, Mock.Of<IPasswordHasher>(), Mock.Of<IAccessTokenIssuer>(),
            storage.Object, provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, Options.Create(new GoogleAuthOptions()));

        using var pdf = new MemoryStream("%PDF"u8.ToArray());
        storage.Setup(store => store.DeleteAsync(It.Is<string>(k => k.EndsWith(".pdf")), CancellationToken.None))
            .ThrowsAsync(new IOException("PDF cleanup failed"));
        var error = await Assert.ThrowsAsync<IOException>(() =>
            service.AcceptConsentAsync(userId, version, signature, pdf, "consent.pdf", "application/pdf", ct));

        Assert.Equal("PDF upload failed", error.Message);
        Assert.NotNull(signatureKey);
        storage.Verify(store => store.DeleteAsync(signatureKey, CancellationToken.None), Times.Once);
    }
}
