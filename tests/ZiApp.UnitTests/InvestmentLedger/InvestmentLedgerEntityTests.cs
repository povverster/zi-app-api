using ZiApp.Domain.Accounts;
using ZiApp.Domain.Tax;
using ZiApp.Domain.TaxReports;
using ZiApp.Domain.Transactions;

namespace ZiApp.UnitTests.InvestmentLedger;

public sealed class InvestmentLedgerEntityTests
{
    [Fact]
    public void UserAccountNormalizesEmailAndStartsActive()
    {
        var account = new UserAccount(
            Guid.CreateVersion7(),
            "  Investor@Example.com ",
            "Investor",
            AccountRole.User,
            SupportedLanguage.Ukrainian,
            DateTimeOffset.UtcNow);

        Assert.Equal("Investor@Example.com", account.Email);
        Assert.Equal("INVESTOR@EXAMPLE.COM", account.NormalizedEmail);
        Assert.True(account.IsActive);
    }

    [Fact]
    public void PersonalSettingsAcceptOnlyKnownModesAndPlainThemeNames()
    {
        var saved = new Personalization(ColorMode.Dark, "blue", 359);
        Assert.Equal((ColorMode.Dark, "blue", 359), (saved.Mode!.Value, saved.Theme, saved.Hue!.Value));
        Assert.Equal(saved, new Personalization(ColorMode.Dark, "blue", 359));
        Assert.NotEqual(saved, new Personalization(null, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Personalization((ColorMode)3, null, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Personalization(null, null, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Personalization(null, null, 360));
        foreach (string theme in new[] { "", " ", "Blue", "blue\n", "a-b", "синя", new string('a', 33) })
        {
            Assert.Throws<ArgumentException>(() => new Personalization(null, theme, null));
        }
    }

    [Fact]
    public void UserAccountChangesKeepIdentityLanguageAndCreationTime()
    {
        Guid id = Guid.CreateVersion7();
        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        var account = new UserAccount(
            id, "old@example.com", "Old", AccountRole.User, SupportedLanguage.Russian, createdAt);

        account.UpdateProfile("  New Name ", " New@Example.com ");
        account.ChangeRole(AccountRole.SuperAdmin);
        account.Deactivate();
        Assert.False(account.IsActive);
        account.Activate();

        Assert.Equal(("New Name", "New@Example.com", "NEW@EXAMPLE.COM"),
            (account.DisplayName, account.Email, account.NormalizedEmail));
        Assert.Equal(AccountRole.SuperAdmin, account.Role);
        Assert.True(account.IsActive);
        Assert.Equal((id, SupportedLanguage.Russian, createdAt),
            (account.Id, account.PreferredLanguage, account.CreatedAtUtc));
    }

    [Theory]
    [InlineData("", "new@example.com")]
    [InlineData("New", " ")]
    public void UserAccountRejectsEmptyProfileWithoutChanges(string displayName, string email)
    {
        var account = new UserAccount(
            Guid.CreateVersion7(), "old@example.com", "Old", AccountRole.User, SupportedLanguage.English, DateTimeOffset.UtcNow);

        Assert.ThrowsAny<ArgumentException>(() => account.UpdateProfile(displayName, email));
        Assert.Throws<ArgumentOutOfRangeException>(() => account.ChangeRole(default));
        Assert.Equal(("Old", "old@example.com", AccountRole.User), (account.DisplayName, account.Email, account.Role));
    }

    [Fact]
    public void InvestmentTransactionRejectsNegativeFee()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InvestmentTransaction(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            TradeSide.Buy,
            DateTimeOffset.UtcNow,
            1m,
            100m,
            -0.01m));
    }

    [Fact]
    public void TaxLotMatchSnapshotCopiesVersionedCalculationResults()
    {
        var calculation = new RealizedTaxLotMatch(
            "buy-1",
            "sell-1",
            2m,
            200m,
            8000m,
            220m,
            9020m,
            2m,
            80m,
            1m,
            41m);

        var snapshot = new TaxLotMatchSnapshot(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            calculation);

        Assert.Equal(17m, snapshot.ProfitUsd);
        Assert.Equal(899m, snapshot.ProfitUah);
    }
}