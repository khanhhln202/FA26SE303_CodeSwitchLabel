using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class UploadRecoveryTests(DatabaseFixture fixture) : IntegrationTestBase(fixture)
{
    private const string Signature = "data:image/png;base64,iVBORw0KGgo=";

    [Theory]
    [InlineData("  ", "consent_document_missing")]
    [InlineData(" unknown ", "consent_version_unknown")]
    public async Task AllConsentWritesRejectInvalidVersionsBeforeUploading(string version, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var users = new Mock<IUserRepository>();
        users.Setup(u => u.GetByIdAsync(SpeakerUserId, ct)).ReturnsAsync(await Users.GetByIdAsync(SpeakerUserId, ct));
        var storage = new Mock<IObjectStorage>(MockBehavior.Strict);
        var auth = ActivatorUtilities.CreateInstance<AuthService>(Services, users.Object, storage.Object);
        var consent = ActivatorUtilities.CreateInstance<ConsentService>(Services, users.Object, storage.Object);
        var register = await Assert.ThrowsAsync<UnprocessableException>(() => auth.RegisterSpeakerAsync(
            new RegisterSpeakerRequest { Email = "test@example.test", ConsentAccepted = true,
                ConsentVersion = version, SignatureDataUrl = Signature }, ct));
        var accept = await Assert.ThrowsAsync<UnprocessableException>(() =>
            auth.AcceptConsentAsync(SpeakerUserId, version, Signature, null, null, null, ct));
        var record = await Assert.ThrowsAsync<UnprocessableException>(() => consent.RecordConsentAsync(
            SpeakerUserId, new RecordConsentRequest { ConsentAccepted = true,
                ConsentVersion = version, SignatureDataUrl = Signature }, ct));
        Assert.All(new[] { register, accept, record }, error => Assert.Equal(expected, error.Code));
        storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task FutureDocumentLeavesCurrentVersionActive()
    {
        var ct = TestContext.Current.CancellationToken;
        var consent = Services.GetRequiredService<IConsentService>();
        var current = await consent.GetActiveDocumentAsync(ct);
        var error = await Assert.ThrowsAsync<UnprocessableException>(() =>
            consent.PublishDocumentAsync(new PublishConsentDocumentRequest
            {
                Version = "future", Title = "Test", Body = "Terms",
                EffectiveFrom = VietnamTime.Today(DateTimeOffset.UtcNow).AddDays(1)
            }, AdminUserId, ct));
        Assert.Equal("consent_effective_date_future", error.Code);
        Assert.Equal(current, await consent.GetActiveDocumentAsync(ct));
    }

    [Fact]
    public async Task BatchIdsPreserveInputOrderAndPrefix()
    {
        var ids = await Scripts.GenerateIdsAsync([2, 1, 2], ["Education", "ItTechnology", "Education"],
            [2, 1, 2], TestContext.Current.CancellationToken);
        Assert.Equal(3, ids.Distinct().Count());
        Assert.Equal(["s_222", "s_111", "s_222"], ids.Select(id => id[..5]));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ImportCleanupChecksDurableJob(bool committed, bool rejected)
    {
        var ct = TestContext.Current.CancellationToken;
        await CommitTestTransactionAsync();
        var storage = new Mock<IObjectStorage>();
        var jobs = new ScriptImportJobService(Db, storage.Object, Services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System, Mock.Of<ILogger<ScriptImportJobService>>());
        if (committed) Db.SavedChanges += (_, _) => throw new IOException("Lost acknowledgement");
        else if (!rejected) Db.SavingChanges += (_, _) => throw new IOException("Write outcome unknown");
        using var file = new MemoryStream("[]"u8.ToArray());
        Task Enqueue() => jobs.EnqueueAsync(file, "input.json", rejected ? -1 : AdminUserId,
            null, null, null, null, ct);
        if (rejected) await Assert.ThrowsAsync<DbUpdateException>(Enqueue);
        else await Assert.ThrowsAsync<IOException>(Enqueue);
        var key = Db.ScriptImportJobs.Local.Single().FileKey;
        try
        {
            Assert.Equal(committed, await Db.ScriptImportJobs.AnyAsync(j => j.FileKey == key, ct));
            storage.Verify(x => x.DeleteAsync(key, CancellationToken.None), rejected ? Times.Once : Times.Never);
        }
        finally
        {
            await Db.ScriptImportJobs.Where(j => j.FileKey == key).ExecuteDeleteAsync(ct);
        }
    }

    [Fact]
    public async Task RegistrationKeepsSignatureWhenSaveAcknowledgementIsLost()
    {
        var ct = TestContext.Current.CancellationToken;
        await CommitTestTransactionAsync();
        var email = $"recover-{Guid.NewGuid():N}@example.test";
        var storage = Mock.Get(Services.GetRequiredService<IObjectStorage>());
        Db.SavedChanges += (_, _) => throw new IOException("Lost acknowledgement");
        await Assert.ThrowsAsync<IOException>(() => Auth.RegisterSpeakerAsync(new RegisterSpeakerRequest
        {
            Email = email, FullName = "Recovery Test", Password = "Test@123456",
            ConsentAccepted = true, SignatureDataUrl = Signature
        }, ct));
        var id = await Db.AppUsers.Where(u => u.Email == email).Select(u => u.UserId).SingleAsync(ct);
        var key = await Db.UserConsentSignatures.Where(s => s.UserId == id).Select(s => s.SignatureKey).SingleAsync(ct);
        storage.Verify(x => x.DeleteAsync(key, It.IsAny<CancellationToken>()), Times.Never);
        await Db.UserConsentSignatures.Where(s => s.UserId == id).ExecuteDeleteAsync(ct);
        await Db.AppUsers.Where(u => u.UserId == id).ExecuteDeleteAsync(ct);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ConsentCleanupChecksDurableEvidence(bool withPdf, bool committed)
    {
        var ct = TestContext.Current.CancellationToken;
        await CommitTestTransactionAsync();
        var account = await Auth.RegisterSpeakerAsync(new RegisterSpeakerRequest
        {
            Email = $"consent-{Guid.NewGuid():N}@example.test", FullName = "Consent Test", Password = "Test@123456"
        }, ct);
        var userId = account.User.UserId;
        var version = (await Users.GetActiveConsentVersionAsync(ct))!;
        var users = new Mock<IUserRepository>();
        users.Setup(u => u.GetByIdAsync(userId, ct)).ReturnsAsync(await Users.GetByIdAsync(userId, ct));
        users.Setup(u => u.ConsentVersionExistsAsync(version, ct)).ReturnsAsync(true);
        users.Setup(u => u.UpsertConsentAsync(userId, version, It.IsAny<DateTimeOffset>(),
            It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), ct))
            .Returns(async (long id, string v, DateTimeOffset at, string? key, string? name,
                string? signature, string? snapshot, CancellationToken token) =>
            {
                if (committed) await Users.UpsertConsentAsync(id, v, at, key, name, signature, snapshot, token);
                throw new IOException("Database connection lost");
            });
        var storage = new Mock<IObjectStorage>();
        using var pdf = new MemoryStream("%PDF"u8.ToArray());
        if (withPdf)
        {
            var auth = ActivatorUtilities.CreateInstance<AuthService>(Services, users.Object, storage.Object);
            await Assert.ThrowsAsync<IOException>(() =>
                auth.AcceptConsentAsync(userId, version, Signature, pdf, "test.pdf", "application/pdf", ct));
        }
        else
        {
            var consent = ActivatorUtilities.CreateInstance<ConsentService>(Services, users.Object, storage.Object);
            await Assert.ThrowsAsync<IOException>(() => consent.RecordConsentAsync(userId,
                new RecordConsentRequest { ConsentAccepted = true, ConsentVersion = version, SignatureDataUrl = Signature }, ct));
        }
        storage.Verify(x => x.DeleteAsync(It.IsAny<string>(), CancellationToken.None),
            Times.Never());
        await Db.UserConsentSignatures.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await Db.AppUsers.Where(u => u.UserId == userId).ExecuteDeleteAsync(ct);
    }
}
