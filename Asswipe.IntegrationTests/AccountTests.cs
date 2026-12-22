using Asswipe.Shared.Network.Accounts;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class AccountTests
{
    [Fact]
    public void TheSameKeyIsTheSameAccountAndAdminRightsAreKept()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string key = Path.Combine(folder.FullName, "account.json");
            var me = AccountIdentity.LoadOrCreate(key);
            var again = AccountIdentity.LoadOrCreate(key);
            byte[] challenge = [1, 2, 3];
            Assert.Equal(me.Id, again.Id);
            Assert.True(AccountIdentity.Verify(me.PublicKey, challenge, again.Sign(challenge)));
            Assert.False(AccountIdentity.Verify(me.PublicKey, [4], me.Sign(challenge)));

            string accounts = Path.Combine(folder.FullName, "accounts.json");
            var store = new AccountStore(accounts);
            var first = store.Login(me.Id, "Cheese", DateTime.UtcNow);
            var other = store.Login("key:0123456789abcdef", "cheese", DateTime.UtcNow);
            Assert.Equal("cheese-2", other.Name);
            store.SetAdmin(first, true);

            var reloaded = new AccountStore(accounts).Login(me.Id, "", DateTime.UtcNow);
            Assert.True(reloaded.Admin);
            Assert.Equal("Cheese", reloaded.Name);
        }
        finally { folder.Delete(recursive: true); }
    }
}
